using System.Diagnostics;
using System.Numerics;

namespace ControleVentoinhas;

// Arquivo compartilhado com o aplicativo do celular. Sem WinForms nem MAUI.

// Física do ar numa linha (thread) separada: a tela só desenha o último "retrato" da simulação e adianta
// cada lufada pela velocidade dela até o instante do quadro. Assim a fumaça anda lisa a 60/120 quadros por
// segundo sem a física pesar na tela (e sem travar ao abrir: a montagem e o aquecimento rodam aqui também).
public sealed partial class ChassisScene3D
{
    /// <summary>Roda a física aqui mesmo, sem linha separada (prévias e testes).</summary>
    public bool Synchronous { get; init; }

    // ---------- Pedido de montagem (vem da tela) ----------
    sealed class FluidRequest
    {
        public AirflowResult Air = null!;
        public float CpuW, GpuW, OtherW;
        public float? CpuRpm, GpuRpm;
        public bool HasGpu;
        public int Density = 1;      // bicos por fresta (2 = estilo fios: o dobro de linhas)
    }

    /// <summary>O que a tela precisa da simulação para desenhar (uma cópia: a física continua andando).</summary>
    sealed class Snap
    {
        public bool Ready;
        public float SimTime;
        public long Stamp;
        public float Ambient = 26, InteriorC, ExhaustC;
        public int N;
        public Vector3[] Pos = Array.Empty<Vector3>(), Vel = Array.Empty<Vector3>();
        public float[] Temp = Array.Empty<float>(), Rad = Array.Empty<float>(), Fade = Array.Empty<float>(), Out = Array.Empty<float>();
        public byte[] Phase = Array.Empty<byte>();
        public bool[] Leak = Array.Empty<bool>();
        public int[] Seq = Array.Empty<int>();
        // Fios: lufadas de cada bico em ordem de saída (índices acima); −1 = quebra do fio
        public int NRun;
        public int[] Run = Array.Empty<int>();
        // Redemoinhos
        public int NV;
        public readonly Vector3[] VAt = new Vector3[5], VAxis = new Vector3[5];
        public readonly float[] VStr = new float[5];
        // Mapas da bandeja (uma média por coluna) e as células de ar quente
        public int NX, NY; public float HX, HY;
        public float[] Heat = Array.Empty<float>(), Press = Array.Empty<float>();
        public int NHot;
        public Vector3[] HotAt = Array.Empty<Vector3>();
        public float[] HotT = Array.Empty<float>();
        public int Density = 1;
    }

    // Só a física mexe nestes:
    CaseFluid? _fluid;
    FluidRequest? _applied;
    int _density = 1;
    float _gapScale = 1;
    int[] _nzOf = Array.Empty<int>();
    long[] _runKey = Array.Empty<long>();
    int[] _runIdx = Array.Empty<int>();
    // A tela escreve este:
    FluidRequest? _req;
    // Três retratos em rodízio, sem trava: a física escreve um, a tela lê outro, o do meio é o mais novo
    readonly Snap[] _snaps = { new(), new(), new() };
    int _mid = 1, _back = 2, _front;
    const int Fresh = 4;
    Thread? _worker;
    readonly AutoResetEvent _wake = new(false);
    volatile bool _stop;
    long _activeAt;

    /// <summary>Para a física (a tela saiu). Pode voltar a desenhar depois: ela recomeça sozinha.</summary>
    public void Dispose()
    {
        StopAirJob();
        _stop = true;
        _wake.Set();
        _worker?.Join(500);
        _worker = null;
        _stop = false;
    }

    void EnsureWorker()
    {
        if (Synchronous || _worker != null) return;
        _worker = new Thread(Loop) { IsBackground = true, Name = "Gabinete 3D (física)", Priority = ThreadPriority.BelowNormal };
        _worker.Start();
    }

    /// <summary>A tela está desenhando: a física anda (sem ninguém olhando, ela para).</summary>
    void MarkActive()
    {
        long now = Stopwatch.GetTimestamp();
        bool wasIdle = now - Volatile.Read(ref _activeAt) > Stopwatch.Frequency / 4;
        Volatile.Write(ref _activeAt, now);
        if (wasIdle) _wake.Set();
    }

    Snap LatestSnap()
    {
        if ((Volatile.Read(ref _mid) & Fresh) != 0) _front = Interlocked.Exchange(ref _mid, _front) & 3;
        return _snaps[_front];
    }

    void Loop()
    {
        long last = Stopwatch.GetTimestamp();
        const double tick = 1.0 / 30;          // 30 passos por segundo; a tela adianta o movimento entre eles
        while (!_stop)
        {
            long now = Stopwatch.GetTimestamp();
            if (now - Volatile.Read(ref _activeAt) > Stopwatch.Frequency / 3)
            {
                _wake.WaitOne(250);
                last = Stopwatch.GetTimestamp();
                continue;
            }
            try
            {
                var r = Volatile.Read(ref _req);
                if (r != null && r != _applied)
                {
                    Apply(r);
                    last = Stopwatch.GetTimestamp();
                }
                else
                {
                    float real = (float)Math.Min(0.1, (now - last) / (double)Stopwatch.Frequency);
                    last = now;
                    Advance(real);
                }
                Publish();
            }
            catch (Exception)
            {
                // A física nunca derruba a tela
                Thread.Sleep(200);
            }
            double spent = (Stopwatch.GetTimestamp() - now) / (double)Stopwatch.Frequency;
            int wait = (int)((tick - spent) * 1000);
            if (wait > 1) _wake.WaitOne(wait);
        }
    }

    const float MaxStep = 0.0036f;

    void Advance(float realDt)
    {
        var fl = _fluid;
        if (fl is not { Ready: true } || realDt <= 0) return;
        float sim = realDt * Slow;
        int n = Math.Clamp((int)MathF.Ceiling(sim / MaxStep), 1, 4);
        float h = Math.Min(sim, MaxStep * 4) / n;
        for (int i = 0; i < n; i++) { fl.Step(h); StepSmoke(fl, h); }
    }

    void Apply(FluidRequest r)
    {
        _fluid ??= new CaseFluid(CellMm);
        _fluid.Configure(r.Air, r.CpuW, r.GpuW, r.OtherW, r.CpuRpm, r.GpuRpm, r.HasGpu);
        if (r.Density != _density)
        {
            _density = r.Density;
            _smokeKey = "";
            for (int i = 0; i < _puffs.Length; i++) _puffs[i].Alive = false;
        }
        _applied = r;
        StepSmoke(_fluid, 0);          // monta os bicos se as entradas mudaram
        PrimeSmoke(_fluid);
    }

    /// <summary>Pedido da tela: monta o gabinete com estas leituras (a física faz isso na linha dela).</summary>
    void Request(AirflowResult air, ChassisData d)
    {
        float cpuW = d.CpuW ?? 0, gpuW = d.HasGpu ? d.GpuW ?? 0 : 0;
        int dens = Style == AirStyle.Fios ? 2 : 1;
        var cur = _req;
        if (cur != null && cur.Air == air && cur.CpuW == cpuW && cur.GpuW == gpuW && cur.CpuRpm == d.CpuRpm && cur.GpuRpm == d.GpuRpm
            && cur.HasGpu == d.HasGpu && cur.Density == dens) return;
        Volatile.Write(ref _req, new FluidRequest
        {
            Air = air, CpuW = cpuW, GpuW = gpuW, OtherW = Math.Max(0, air.Watts - cpuW - gpuW),
            CpuRpm = d.CpuRpm, GpuRpm = d.GpuRpm, HasGpu = d.HasGpu, Density = dens,
        });
        _wake.Set();
    }

    // ---------- Retrato ----------

    static float Fade(in Puff q)
    {
        float a = Math.Min(1, q.Age / 0.05f);
        if (q.Phase == 2) a *= Math.Clamp(1 - q.Out / 380, 0, 1);
        if (q.Phase == 1 && q.Age > PuffLife * 2) a *= Math.Clamp(1 - (q.Age - PuffLife * 2) / (PuffLife * 0.4f), 0, 1);
        if (q.Phase == 0) a *= Math.Clamp(q.Age / 0.25f, 0, 1);
        return a;
    }

    void Publish()
    {
        var s = _snaps[_back];
        var fl = _fluid;
        s.Stamp = Stopwatch.GetTimestamp();
        s.SimTime = _simT;
        s.Density = _density;
        s.Ready = fl is { Ready: true } && _puffs.Length > 0;
        s.N = 0; s.NRun = 0; s.NV = 0; s.NHot = 0;
        if (fl != null)
        {
            s.Ambient = fl.Ambient; s.InteriorC = fl.InteriorC; s.ExhaustC = fl.ExhaustC;
            CopyPuffs(s);
            for (int i = 0; i < _vortices.Count && i < 5; i++) { s.VAt[i] = _vortices[i].at; s.VAxis[i] = _vortices[i].axis; s.VStr[i] = _vortices[i].strength; s.NV++; }
            CopyFields(fl, s);
        }
        _back = Interlocked.Exchange(ref _mid, _back | Fresh) & 3;
    }

    void CopyPuffs(Snap s)
    {
        int cap = _puffs.Length;
        if (s.Pos.Length < cap)
        {
            s.Pos = new Vector3[cap]; s.Vel = new Vector3[cap];
            s.Temp = new float[cap]; s.Rad = new float[cap]; s.Fade = new float[cap]; s.Out = new float[cap];
            s.Phase = new byte[cap]; s.Leak = new bool[cap]; s.Seq = new int[cap];
            s.Run = new int[cap * 2 + 8];
        }
        if (_nzOf.Length < cap) { _nzOf = new int[cap]; _runKey = new long[cap]; _runIdx = new int[cap]; }
        int n = 0;
        for (int i = 0; i < cap; i++)
        {
            ref var q = ref _puffs[i];
            if (!q.Alive) continue;
            float a = Fade(q);
            if (a <= 0.01f) continue;
            s.Pos[n] = q.Pos; s.Vel[n] = q.Vel; s.Temp[n] = q.Temp; s.Rad[n] = q.Radius; s.Fade[n] = a; s.Out[n] = q.Out;
            s.Phase[n] = q.Phase; s.Leak[n] = q.Leak; s.Seq[n] = q.Seq;
            _nzOf[n] = q.Nozzle;
            // Ordem dos fios: por bico, do mais novo (Seq maior) para o mais velho
            _runKey[n] = ((long)q.Nozzle << 32) | (uint)(int.MaxValue - q.Seq);
            _runIdx[n] = n;
            n++;
        }
        s.N = n;
        Array.Sort(_runKey, _runIdx, 0, n);
        int w = 0, prev = -1;
        for (int k = 0; k < n; k++)
        {
            int cur = _runIdx[k];
            if (prev >= 0)
            {
                // Quebra o fio onde faltam lufadas, onde ele "pula" (fresta → ventoinha), muda de fase ou de bico
                float gap = (s.Phase[prev] == 0 ? 12 + 2.2f * s.Rad[prev] : 9 + 1.1f * s.Rad[prev]) * _gapScale;
                bool brk = _nzOf[prev] != _nzOf[cur] || s.Seq[prev] - s.Seq[cur] > 2 || s.Phase[prev] != s.Phase[cur]
                    || Vector3.DistanceSquared(s.Pos[prev], s.Pos[cur]) > gap * gap;
                if (brk && w > 0 && s.Run[w - 1] != -1) s.Run[w++] = -1;
            }
            s.Run[w++] = cur;
            prev = cur;
        }
        if (w > 0 && s.Run[w - 1] != -1) s.Run[w++] = -1;
        s.NRun = w;
    }

    void CopyFields(CaseFluid fl, Snap s)
    {
        int nx = fl.NX, ny = fl.NY, nz = fl.NZ;
        s.NX = nx; s.NY = ny; s.HX = fl.HX; s.HY = fl.HY;
        if (s.Heat.Length != nx * ny) { s.Heat = new float[nx * ny]; s.Press = new float[nx * ny]; }
        fl.RefreshPressureMean();
        for (int j = 0; j < ny; j++)
            for (int i = 0; i < nx; i++)
            {
                float sum = 0, mx = 0, ps = 0; int cnt = 0;
                for (int k = 0; k < nz; k++)
                {
                    if (fl.IsSolid(i, j, k)) continue;
                    float t = fl.TempAt(i, j, k);
                    sum += t; cnt++; if (t > mx) mx = t;
                    ps += fl.PressureAt(i, j, k);
                }
                s.Heat[j * nx + i] = cnt == 0 ? float.NaN : sum / cnt * 0.6f + mx * 0.4f;
                s.Press[j * nx + i] = cnt == 0 ? float.NaN : ps / cnt;
            }
        FillHoles(s.Heat, nx, ny); FillHoles(s.Press, nx, ny);
        // Ar quente em volume: células bem acima do ambiente (uma sim, uma não, em xadrez)
        int cap = nx * ny * nz / 4 + 8;
        if (s.HotAt.Length < cap) { s.HotAt = new Vector3[cap]; s.HotT = new float[cap]; }
        int h = 0;
        for (int k = 0; k < nz; k += 2)
            for (int j = 0; j < ny; j++)
                for (int i = (j + k / 2) % 2; i < nx; i += 2)
                {
                    if (fl.IsSolid(i, j, k)) continue;
                    float t = fl.TempAt(i, j, k);
                    if (t - fl.Ambient < 1.5f || h >= cap) continue;
                    s.HotAt[h] = new Vector3((i + 0.5f) * fl.HX, (j + 0.5f) * fl.HY, (k + 0.5f) * fl.HZ);
                    s.HotT[h] = t;
                    h++;
                }
        s.NHot = h;
    }

    /// <summary>Colunas tampadas por peça: pega a média das vizinhas (3 passadas).</summary>
    static void FillHoles(float[] f, int nx, int ny)
    {
        for (int pass = 0; pass < 3; pass++)
            for (int j = 0; j < ny; j++)
                for (int i = 0; i < nx; i++)
                {
                    if (!float.IsNaN(f[j * nx + i])) continue;
                    float sum = 0; int n = 0;
                    for (int dj = -1; dj <= 1; dj++)
                        for (int di = -1; di <= 1; di++)
                        {
                            int ii = i + di, jj = j + dj;
                            if (ii < 0 || jj < 0 || ii >= nx || jj >= ny) continue;
                            float v = f[jj * nx + ii];
                            if (!float.IsNaN(v)) { sum += v; n++; }
                        }
                    if (n > 0) f[j * nx + i] = sum / n;
                }
    }

    // ---------- Túnel de vento: fumaça volumétrica ----------
    // Lufadas de fumaça (partículas grandes e translúcidas que se somam numa nuvem):
    //  • fora, antes de entrar: escoamento de sumidouro (potencial) em direção às frestas da frente: v = Q / (2π r²);
    //  • dentro: levadas pelo vento calculado (Navier-Stokes); a cor é a temperatura do ar onde estão;
    //  • fora, depois de sair: jato livre turbulento (a velocidade cai aos poucos, flutua ~25% e o ar quente sobe),
    //    então a fumaça abre numa nuvem como no túnel de vento.
    struct Puff
    {
        public Vector3 Pos, Vel, Dir;
        public float Age, Temp, Radius, Out, Speed0;
        public short Nozzle;
        public int Seq;             // ordem de saída do bico (lufadas seguidas viram um fio contínuo)
        public byte Phase;          // 0 = chegando por fora, 1 = dentro, 2 = saiu
        public bool Leak, Alive;
    }
    sealed class SmokeSource
    {
        public Vector3 Center, Inward, U, V;   // centro da abertura (na chapa), normal para dentro e eixos do disco
        public float Radius, Flux; public bool Leak;
        public List<Vector3> Faces = new();    // pontos da abertura na grade
    }
    /// <summary>Bico de fumaça: solta lufadas sempre do mesmo ponto (vira um "tubo" de fumaça, como no túnel de vento).</summary>
    sealed class Nozzle
    {
        public SmokeSource Src = null!;
        public Vector3 Start, Target, Entry;
        public float Rate, Acc, Flux;
        public int Seq;
    }
    /// <summary>Máximo de lufadas de fumaça.</summary>
    public int PuffMax { get; init; } = 2800;
    Puff[] _puffs = Array.Empty<Puff>();
    int _free;
    readonly List<SmokeSource> _sources = new();
    readonly List<Nozzle> _nozzles = new();
    string _smokeKey = "";
    readonly Random _rnd = new(7);
    readonly List<(Vector3 at, Vector3 axis, float strength)> _vortices = new();
    float _vortexAge = 99, _simT;
    const float PuffLife = 2.6f;           // segundos de tempo simulado (dentro)
    float Rnd() => (float)_rnd.NextDouble();
    Vector3 RndDir() { float z = Rnd() * 2 - 1, a = Rnd() * MathF.Tau, r = MathF.Sqrt(1 - z * z); return new(r * MathF.Cos(a), r * MathF.Sin(a), z); }

    // Turbulência sintética de Kraichnan (soma de ondas com divergência zero e espectro de Kolmogorov):
    // é o que dá as "couves-flor" da nuvem que sai do gabinete. Dentro, os redemoinhos vêm da própria simulação.
    static readonly (Vector3 k, Vector3 a, float w, float ph)[] Modes = BuildModes();
    static (Vector3, Vector3, float, float)[] BuildModes()
    {
        var r = new Random(11);
        var l = new List<(Vector3, Vector3, float, float)>();
        float sum = 0;
        for (int m = 0; m < 12; m++)
        {
            float lambda = 40 + 200 * MathF.Pow(m / 11f, 1.3f);                  // 40 a 240 mm
            float z = (float)r.NextDouble() * 2 - 1, an = (float)r.NextDouble() * MathF.Tau, rr = MathF.Sqrt(1 - z * z);
            var kd = new Vector3(rr * MathF.Cos(an), rr * MathF.Sin(an), z);
            var t = Vector3.Normalize(Vector3.Cross(kd, Math.Abs(kd.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX));
            float rot = (float)r.NextDouble() * MathF.Tau;
            var aDir = t * MathF.Cos(rot) + Vector3.Cross(kd, t) * MathF.Sin(rot);    // perpendicular a k: divergência zero
            float amp = MathF.Pow(lambda, 1f / 3f);                                    // Kolmogorov: u(λ) ∝ λ^(1/3)
            sum += amp * amp / 2;
            l.Add((kd * (MathF.Tau / lambda), aDir * amp, MathF.Tau * 160 / lambda, (float)r.NextDouble() * MathF.Tau));
        }
        float norm = 1 / MathF.Sqrt(sum / 3);   // RMS por componente ≈ 1
        return l.Select(q => (q.Item1, q.Item2 * norm, q.Item3, q.Item4)).ToArray();
    }
    static Vector3 Turb(Vector3 p, float t)
    {
        var v = Vector3.Zero;
        foreach (var (k, a, w, ph) in Modes) v += a * MathF.Cos(Vector3.Dot(k, p) + w * t + ph);
        return v;
    }

    void BuildSources(CaseFluid fl)
    {
        _sources.Clear(); _nozzles.Clear();
        foreach (var grp in fl.Inlets.GroupBy(i => (i.leak, side: Side(i.pos), cell: (int)(i.pos.X / 150) * 1000 + (int)(i.pos.Y / 150) * 10 + (int)(i.pos.Z / 150))))
        {
            var l = grp.ToList();
            float flux = l.Sum(q => q.flux);
            if (flux < 1e5f) continue;
            var c = l.Aggregate(Vector3.Zero, (acc, q) => acc + q.pos) / l.Count;
            var n = grp.Key.side switch { 0 => Vector3.UnitX, 1 => -Vector3.UnitX, 2 => Vector3.UnitY, _ => -Vector3.UnitY };
            var (u, v) = Basis(n);
            float r = Math.Max(14, l.Max(q => Vector3.Distance(q.pos, c)));
            _sources.Add(new SmokeSource { Center = c, Inward = n, U = u, V = v, Radius = r, Flux = flux, Leak = grp.Key.leak, Faces = l.Select(q => q.pos).ToList() });
        }
        for (int i = 0; i < _sources.Count; i++)
            for (int j = _sources.Count - 1; j > i; j--)
                if (_sources[i].Leak == _sources[j].Leak && _sources[i].Inward == _sources[j].Inward && Vector3.Distance(_sources[i].Center, _sources[j].Center) < 130)
                {
                    var a = _sources[i]; var b = _sources[j];
                    a.Faces.AddRange(b.Faces);
                    a.Center = (a.Center * a.Flux + b.Center * b.Flux) / (a.Flux + b.Flux);
                    a.Flux += b.Flux;
                    a.Radius = Math.Max(14, a.Faces.Max(q => Vector3.Distance(q, a.Center)));
                    _sources.RemoveAt(j);
                }
        // Bicos: na frente fechada do Hayom o ar entra pelas fendas dos dois lados do painel (mais pela do vidro, que dá para ver).
        // Estilo fios: o dobro de bicos (cortina de linhas na entrada).
        int d = Math.Clamp(_density, 1, 3);
        var rr = new Random(5);
        foreach (var src in _sources)
        {
            Vector3 Face(Vector3 near) => src.Faces.OrderBy(f => Vector3.DistanceSquared(f, near)).First();
            if (!src.Leak && src.Inward.X < -0.5f)
            {
                foreach (var (glass, count) in new[] { (true, 9 * d), (false, 3 * d) })
                {
                    var outward = Vector3.Normalize(new Vector3(1, -0.08f, glass ? 0.6f : -0.6f));
                    for (int k = 0; k < count; k++)
                    {
                        float f = count == 1 ? 0.5f : k / (count - 1f);
                        float y = src.Center.Y + (f - 0.5f) * 1.6f * src.Radius;
                        var target = V(CX + 8, y, glass ? CZ + 4 : -4);
                        var (u, v) = Basis(outward);
                        float dist = 230 + (float)rr.NextDouble() * 50;
                        var start = target + outward * dist + v * ((f - 0.5f) * dist * 0.55f) + u * (((float)rr.NextDouble() - 0.5f) * dist * 0.25f);
                        var entry = Face(V(CaseFluid.LX, y, glass ? src.Center.Z + src.Radius * 0.55f : src.Center.Z - src.Radius * 0.55f));
                        _nozzles.Add(new Nozzle { Src = src, Start = start, Target = target, Entry = entry, Flux = src.Flux * 0.5f / count });
                    }
                }
            }
            else
            {
                int count = src.Leak ? d : 8 + 4 * (d - 1);
                var outward = -src.Inward;
                for (int k = 0; k < count; k++)
                {
                    float an = k * MathF.Tau / count;
                    var off = (src.U * MathF.Cos(an) + src.V * MathF.Sin(an)) * (count == 1 ? 0 : src.Radius * (src.Leak ? 0.4f : 0.6f));
                    var target = src.Center + off;
                    float dist = (src.Leak ? 70 : 220) + (float)rr.NextDouble() * 40;
                    var start = target + outward * dist + off * 1.2f;
                    _nozzles.Add(new Nozzle { Src = src, Start = start, Target = target, Entry = Face(target), Flux = src.Flux / count });
                }
            }
        }
        // Lufadas por segundo (simulado) de cada bico: cada tubo de fumaça fica contínuo. Com mais bicos que
        // lufadas disponíveis, cada bico solta menos (os fios ficam mais espaçados e o desenho liga os pontos).
        float units = _nozzles.Sum(n => n.Src.Leak ? 0.6f : 1f);
        float rate = units > 0 ? Math.Clamp(PuffMax / (units * 1.75f), 28, 105) : 105;
        _gapScale = 105 / rate;
        foreach (var nz in _nozzles) nz.Rate = nz.Src.Leak ? rate * 0.6f : rate;
        static int Side(Vector3 q) => q.X < 1 ? 0 : q.X > CaseFluid.LX - 1 ? 1 : q.Y < 1 ? 2 : 3;
    }

    void SpawnPuff(int nzId, CaseFluid fl)
    {
        int slot = -1;
        for (int n = 0; n < _puffs.Length; n++) { int i = (_free + n) % _puffs.Length; if (!_puffs[i].Alive) { slot = i; break; } }
        if (slot < 0) return;
        _free = slot + 1;
        var nz = _nozzles[nzId];
        var jitter = RndDir() * 1.5f;
        _puffs[slot] = new Puff
        {
            Pos = nz.Start + jitter, Nozzle = (short)nzId, Seq = nz.Seq++, Phase = 0, Leak = nz.Src.Leak, Alive = true,
            Age = 0, Temp = fl.Ambient, Radius = 6, Out = 0,
        };
    }

    void StepSmoke(CaseFluid fl, float dt)
    {
        if (_puffs.Length != PuffMax) _puffs = new Puff[PuffMax];
        string key = $"{fl.Inlets.Count}:{(fl.Inlets.Count > 0 ? fl.Inlets[0].pos : Vector3.Zero)}:{fl.Inlets.Sum(i => i.flux):0}:{_density}";
        if (key != _smokeKey) { _smokeKey = key; BuildSources(fl); }
        if (dt <= 0 || _nozzles.Count == 0) return;
        _simT += dt;
        float amb = fl.Ambient, beta = 1f / (273.15f + amb);
        var lo = new Vector3(1); var hi = new Vector3(CaseFluid.LX - 1, CaseFluid.LY - 1, CaseFluid.LZ - 1);
        for (int i = 0; i < _puffs.Length; i++)
        {
            ref var q = ref _puffs[i];
            if (!q.Alive) continue;
            q.Age += dt;
            var nz = _nozzles[Math.Min(q.Nozzle, _nozzles.Count - 1)];
            switch (q.Phase)
            {
                case 0:
                {
                    // Sumidouro em linha (fresta de comprimento L): v = Q / (π·r·L) — o ar acelera chegando na fresta
                    var d = nz.Target - q.Pos; float r = d.Length();
                    float len = Math.Max(20, 2 * nz.Src.Radius);
                    float sp = Math.Min(nz.Src.Flux * 0.5f / (MathF.PI * Math.Max(r, 10) * len), 2400);
                    q.Vel = r > 0.01f ? d / r * sp : Vector3.Zero;
                    q.Pos += q.Vel * dt;
                    // O tubo afina chegando (o ar converge) e treme um pouco
                    q.Radius = (q.Leak ? 7 : 3) + Math.Min(r, 280) * 0.045f;
                    q.Pos += Turb(q.Pos * 1.3f, _simT * 1.5f) * (dt * (q.Leak ? 4 : 12 + Math.Min(r, 200) * 0.14f));
                    if (r < Math.Max(5, sp * dt * 1.5f)) { q.Phase = 1; q.Pos = nz.Entry + nz.Src.Inward * 3 + RndDir() * 3; q.Radius = 7; }
                    break;
                }
                case 1:
                {
                    var v1 = fl.Velocity(q.Pos);
                    var v2 = fl.Velocity(q.Pos + v1 * (dt * 0.5f));
                    var np = q.Pos + v2 * dt;
                    q.Vel = v2;
                    q.Temp = fl.Temperature(q.Pos);
                    q.Radius = Math.Min(12, q.Radius + dt * (40 / q.Radius + 0.015f * v2.Length()));
                    if (v2.LengthSquared() < 3600) q.Age += dt * 3;    // ar parado: a fumaça se dilui mais rápido (não acumula)
                    bool outside = np.X < 0 || np.Y < 0 || np.Z < 0 || np.X > CaseFluid.LX || np.Y > CaseFluid.LY || np.Z > CaseFluid.LZ;
                    if (outside)
                    {
                        // Saiu por uma abertura de saída: vira jato livre
                        var n = new Vector3(np.X < 0 ? -1 : np.X > CaseFluid.LX ? 1 : 0, np.Y < 0 ? -1 : np.Y > CaseFluid.LY ? 1 : 0, np.Z < 0 ? -1 : np.Z > CaseFluid.LZ ? 1 : 0);
                        float vn = Vector3.Dot(v2, n);
                        if (vn > 30)
                        {
                            q.Phase = 2; q.Pos = np; q.Out = 0;
                            q.Speed0 = Math.Max(vn, 200);
                            q.Dir = Vector3.Normalize(n * 0.9f + (v2 / v2.Length()) * 0.1f);
                        }
                        else q.Pos = Vector3.Clamp(np, lo, hi);
                    }
                    else if (!fl.IsSolidAt(np)) q.Pos = np;
                    else
                    {
                        // Encostou numa peça: escorrega pela superfície (anda só nas direções livres)
                        var tp = q.Pos;
                        var cx = new Vector3(np.X, tp.Y, tp.Z); if (!fl.IsSolidAt(cx)) tp = cx;
                        var cy = new Vector3(tp.X, np.Y, tp.Z); if (!fl.IsSolidAt(cy)) tp = cy;
                        var cz = new Vector3(tp.X, tp.Y, np.Z); if (!fl.IsSolidAt(cz)) tp = cz;
                        if (Vector3.DistanceSquared(tp, q.Pos) < 0.01f) q.Age += dt * 8;
                        q.Vel = (tp - q.Pos) / dt;
                        q.Pos = tp;
                    }
                    if (q.Age > PuffLife * 2.4f) q.Alive = false;
                    break;
                }
                default:
                {
                    // Jato livre turbulento: velocidade média cai com a distância (u ∝ 1/(1 + x/x0)),
                    // turbulência ~30% (Kraichnan, com redemoinhos coerentes) e empuxo do ar quente
                    float um = q.Speed0 / (1 + q.Out / 160);
                    var vel = q.Dir * um + Turb(q.Pos * 0.8f, _simT * 1.4f) * (0.32f * um + 40);
                    vel.Y += 9810f * beta * (q.Temp - amb) * 0.05f;
                    q.Pos += vel * dt;
                    q.Vel = vel;
                    q.Out += vel.Length() * dt;
                    q.Radius += (q.Out < 60 ? 0.04f : 0.085f) * vel.Length() * dt + dt * 30 / q.Radius;
                    q.Temp += (amb - q.Temp) * Math.Min(1, dt * 1.5f);
                    if (q.Out > 380 || q.Age > PuffLife * 3f) q.Alive = false;
                    break;
                }
            }
        }
        // Solta fumaça nova em cada bico
        for (int n = 0; n < _nozzles.Count; n++)
        {
            var nz = _nozzles[n];
            nz.Acc += nz.Rate * dt;
            while (nz.Acc >= 1) { nz.Acc -= 1; SpawnPuff(n, fl); }
        }
        _vortexAge += dt / Slow;
        if (_vortexAge > 0.5f && !_priming) { _vortexAge = 0; FindVortices(fl); }
    }

    /// <summary>Contagem das lufadas (testes; só com <see cref="Synchronous"/>).</summary>
    internal string SmokeStats()
    {
        int[] n = new int[3]; int leak = 0;
        foreach (var q in _puffs) if (q.Alive) { n[q.Phase]++; if (q.Leak) leak++; }
        return $"puffs fora-chegando {n[0]} dentro {n[1]} saindo {n[2]} (frestas {leak}) de {_puffs.Length} · bicos {_nozzles.Count} fontes {_sources.Count} · {(_nozzles.Count > 0 ? _nozzles[0].Rate : 0):0}/s";
    }

    /// <summary>Enche a fumaça de uma vez (para não começar vazio).</summary>
    void PrimeSmoke(CaseFluid fl)
    {
        if (_puffs.Length == PuffMax && _puffs.Any(q => q.Alive)) return;
        _priming = true;
        for (int n = 0; n < (int)(PuffLife * 1.5f / 0.006f); n++) StepSmoke(fl, 0.006f);
        _priming = false;
        _vortexAge = 99;
    }
    bool _priming;

    /// <summary>
    /// Acha os redemoinhos (critério Q: onde a rotação do ar vence a deformação, Q = ½(|Ω|² − |S|²) &gt; 0)
    /// e guarda os mais fortes para desenhar.
    /// </summary>
    void FindVortices(CaseFluid fl)
    {
        var cand = new List<(Vector3 at, Vector3 w, float q)>();
        const float e = 8;
        for (int k = 1; k < fl.NZ - 1; k++)
            for (int j = 1; j < fl.NY - 1; j++)
                for (int i = 1; i < fl.NX - 1; i++)
                {
                    if (fl.IsSolid(i, j, k)) continue;
                    var p = new Vector3((i + 0.5f) * fl.HX, (j + 0.5f) * fl.HY, (k + 0.5f) * fl.HZ);
                    var gx = (fl.Velocity(p + new Vector3(e, 0, 0)) - fl.Velocity(p - new Vector3(e, 0, 0))) / (2 * e);
                    var gy = (fl.Velocity(p + new Vector3(0, e, 0)) - fl.Velocity(p - new Vector3(0, e, 0))) / (2 * e);
                    var gz = (fl.Velocity(p + new Vector3(0, 0, e)) - fl.Velocity(p - new Vector3(0, 0, e))) / (2 * e);
                    // gx = ∂v/∂x (as 3 componentes), etc.
                    var w = new Vector3(gy.Z - gz.Y, gz.X - gx.Z, gx.Y - gy.X);
                    float sxx = gx.X, syy = gy.Y, szz = gz.Z;
                    float sxy = 0.5f * (gy.X + gx.Y), sxz = 0.5f * (gz.X + gx.Z), syz = 0.5f * (gz.Y + gy.Z);
                    float s2 = sxx * sxx + syy * syy + szz * szz + 2 * (sxy * sxy + sxz * sxz + syz * syz);
                    float o2 = 0.5f * w.LengthSquared();
                    float q = 0.5f * (o2 - s2);
                    if (q > 0 && w.Length() > 12) cand.Add((p, w, q));
                }
        _vortices.Clear();
        foreach (var c in cand.OrderByDescending(c => c.w.Length()))
        {
            if (_vortices.Count >= 5) break;
            if (_vortices.Any(v => Vector3.Distance(v.at, c.at) < 80)) continue;
            _vortices.Add((c.at, Vector3.Normalize(c.w), c.w.Length()));
        }
    }
}
