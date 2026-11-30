using System.Numerics;

namespace ControleVentoinhas;

// Arquivo compartilhado com o aplicativo do celular (mesmo desenho nos dois). Não usar WinForms nem MAUI aqui.

/// <summary>Camadas que se ligam por cima do gabinete 3D (dá para ligar várias juntas).</summary>
[Flags]
public enum CaseLayer { Nenhuma = 0, Fluxo = 1, Termico = 2, Pressao = 4, Cfm = 8 }

/// <summary>
/// Gabinete em 3D (Hayom: frente preta com faixa RGB, lateral de vidro, filtro em cima), com as peças de verdade
/// e as ventoinhas girando. A câmera passeia sozinha e dá para girar arrastando (<see cref="Orbit"/>).
/// Fluxo de ar, mapa térmico, pressão e CFM são camadas (<see cref="Layers"/>). Os números vêm do <see cref="AirflowModel"/>.
/// Projeção feita à mão (perspectiva + ordem de profundidade), então funciona com qualquer <see cref="IHudCanvas"/>.
/// </summary>
public sealed class ChassisScene3D
{
    public const float W = ChassisScene.W;
    public static readonly (CaseLayer Layer, string Name, string Short)[] LayerInfo =
    {
        (CaseLayer.Fluxo, "Fluxo de ar", "Fluxo"), (CaseLayer.Termico, "Mapa térmico", "Térmico"),
        (CaseLayer.Pressao, "Pressão", "Pressão"), (CaseLayer.Cfm, "CFM", "CFM"),
    };

    // Medidas do gabinete em mm: x = traseira (0) → frente, y = chão (0) → topo, z = bandeja da placa (0) → vidro
    const float CX = 420, CY = 440, CZ = 200;
    static readonly Vector3 Center = new(CX / 2 + 8, CY / 2 - 6, CZ / 2);
    const float Dist = 560;

    public CaseLayer Layers { get; set; } = CaseLayer.Fluxo;
    bool On(CaseLayer l) => (Layers & l) != 0;
    /// <summary>Peça destacada: "cpu", "gpu", "ssd", "psu", "hdd", "filtro", "fan:N".</summary>
    public string? Selected { get; set; }
    readonly Dictionary<string, (float x, float y, float w, float h)> _hit = new();

    public string? HitTest(float x, float y)
    {
        string? best = null; float bestArea = float.MaxValue;
        foreach (var (id, r) in _hit)
            if (x >= r.x - 3 && x <= r.x + r.w + 3 && y >= r.y - 3 && y <= r.y + r.h + 3 && r.w * r.h < bestArea) { best = id; bestArea = r.w * r.h; }
        return best;
    }

    /// <summary>Altura do rodapé para estas camadas (unidades da cena).</summary>
    public static float FooterHeight(CaseLayer l)
    {
        float h = 24;
        if ((l & CaseLayer.Fluxo) != 0) h += 22;
        if ((l & CaseLayer.Termico) != 0) h += 30;
        if ((l & CaseLayer.Pressao) != 0) h += 50;
        if ((l & CaseLayer.Cfm) != 0) h += 36;
        return h;
    }

    // ---------- Animação e câmera ----------
    float _t, _idle = 99, _yaw = 30, _pitch = 13;
    readonly float[] _fanAngle = new float[12];
    float[] _fanRpm = Array.Empty<float>();
    float _cpuAngle, _cpuRpm, _gpuRpm;
    readonly float[] _phase = new float[16];
    readonly float[] _speed = new float[16];
    float _gauge = float.NaN, _gaugeTarget;

    /// <summary>Gira a câmera (graus). Depois de uns segundos parada ela volta a passear sozinha.</summary>
    public void Orbit(float dYaw, float dPitch)
    {
        _yaw = Math.Clamp(_yaw + dYaw, -30, 64);
        _pitch = Math.Clamp(_pitch + dPitch, 3, 40);
        _idle = 0;
    }

    public void Step(float dt)
    {
        dt = Math.Clamp(dt, 0, 0.1f);
        _t += dt; _idle += dt;
        if (_idle > 6)
        {
            float ty = 28 + 10 * MathF.Sin(_t * 0.21f), tp = 13 + 4 * MathF.Sin(_t * 0.13f);
            float e = Math.Min(1, dt * (_idle < 9 ? 0.6f : 2f));
            _yaw += (ty - _yaw) * e; _pitch += (tp - _pitch) * e;
        }
        for (int i = 0; i < _fanRpm.Length && i < _fanAngle.Length; i++) _fanAngle[i] = (_fanAngle[i] + Spin(_fanRpm[i]) * dt) % 360f;
        _cpuAngle = (_cpuAngle + Spin(_cpuRpm) * dt) % 360f;
        for (int i = 0; i < _phase.Length; i++) _phase[i] = (_phase[i] + _speed[i] * dt) % 100000f;
        if (_fluid is { Ready: true } fl)
        {
            float simDt = Math.Min(dt * Slow, 0.006f);
            fl.Step(simDt);
            StepSmoke(fl, simDt);
        }
        if (float.IsNaN(_gauge)) _gauge = _gaugeTarget; else _gauge += (_gaugeTarget - _gauge) * Math.Min(1, dt * 4);
    }

    // ---------- Simulação de fluidos ----------
    /// <summary>Câmera lenta da física (0,1 = o ar anda a 1/10 da velocidade real para dar para ver).</summary>
    public const float Slow = 0.1f;
    /// <summary>Tamanho da célula da grade (mm). Menor = mais preciso e mais pesado (celular usa 20).</summary>
    public float CellMm { get; init; } = 20;
    /// <summary>Liga a simulação de fluidos (se desligada, usa os caminhos fixos).</summary>
    public bool Physics { get; set; } = true;
    CaseFluid? _fluid;
    public CaseFluid? Fluid => _fluid;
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
    /// <summary>Máximo de lufadas de fumaça (PC 2400; no celular dá para baixar).</summary>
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
        // Bicos: na frente fechada do Hayom o ar entra pelas fendas dos dois lados do painel (mais pela do vidro, que dá para ver)
        var rr = new Random(5);
        foreach (var src in _sources)
        {
            Vector3 Face(Vector3 near) => src.Faces.OrderBy(f => Vector3.DistanceSquared(f, near)).First();
            if (!src.Leak && src.Inward.X < -0.5f)
            {
                foreach (var (glass, count) in new[] { (true, 9), (false, 3) })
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
                        _nozzles.Add(new Nozzle { Src = src, Start = start, Target = target, Entry = entry, Flux = src.Flux * (glass ? 0.5f : 0.5f) / count });
                    }
                }
            }
            else
            {
                int count = src.Leak ? 1 : 8;
                var outward = -src.Inward;
                for (int k = 0; k < count; k++)
                {
                    float an = k * MathF.Tau / count;
                    var off = (src.U * MathF.Cos(an) + src.V * MathF.Sin(an)) * (count == 1 ? 0 : src.Radius * 0.6f);
                    var target = src.Center + off;
                    float dist = (src.Leak ? 70 : 220) + (float)rr.NextDouble() * 40;
                    var start = target + outward * dist + off * 1.2f;
                    _nozzles.Add(new Nozzle { Src = src, Start = start, Target = target, Entry = Face(target), Flux = src.Flux / count });
                }
            }
        }
        // Lufadas por segundo (simulado) de cada bico: cada tubo de fumaça fica contínuo
        foreach (var nz in _nozzles) nz.Rate = nz.Src.Leak ? 60 : 105;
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
        string key = $"{fl.Inlets.Count}:{(fl.Inlets.Count > 0 ? fl.Inlets[0].pos : Vector3.Zero)}:{fl.Inlets.Sum(i => i.flux):0}";
        if (key != _smokeKey) { _smokeKey = key; BuildSources(fl); }
        if (dt <= 0) return;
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
        if (_vortexAge > 0.5f) { _vortexAge = 0; FindVortices(fl); }
    }

    internal string SmokeStats()
    {
        int[] n = new int[3]; int leak = 0;
        foreach (var q in _puffs) if (q.Alive) { n[q.Phase]++; if (q.Leak) leak++; }
        var top = _puffs.Where(q => q.Alive && q.Phase == 1).GroupBy(q => ((int)(q.Pos.X / 20), (int)(q.Pos.Y / 20), (int)(q.Pos.Z / 20))).OrderByDescending(g => g.Count()).Take(4)
            .Select(g => $"{g.Key}x{g.Count()} v{g.Average(q => q.Vel.Length()):0} r{g.Average(q => q.Radius):0} age{g.Average(q => q.Age):0.0}");
        return $"puffs fora-chegando {n[0]} dentro {n[1]} saindo {n[2]} (frestas {leak}) bicos {_nozzles.Count} fontes {_sources.Count} | " + string.Join("; ", top);
    }

    /// <summary>Enche a fumaça de uma vez (para não começar vazio).</summary>
    void PrimeSmoke(CaseFluid fl)
    {
        if (_puffs.Length == PuffMax && _puffs.Any(q => q.Alive)) return;
        for (int n = 0; n < (int)(PuffLife * 1.5f / 0.006f); n++) StepSmoke(fl, 0.006f);
    }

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

    static float Spin(float rpm) => rpm / 1000f * 1.2f * 360f;

    // ---------- Projeção ----------
    float _cyw, _syw, _cp, _sp, _k = 1, _ox, _oy;

    Vector3 Cam(Vector3 p)
    {
        var d = p - Center;
        float x1 = d.X * _cyw - d.Z * _syw, z1 = d.X * _syw + d.Z * _cyw;
        return new(x1, d.Y * _cp - z1 * _sp, d.Y * _sp + z1 * _cp);
    }

    Vector3 RotN(Vector3 n)
    {
        float x1 = n.X * _cyw - n.Z * _syw, z1 = n.X * _syw + n.Z * _cyw;
        return new(x1, n.Y * _cp - z1 * _sp, n.Y * _sp + z1 * _cp);
    }

    (float x, float y, float z, float s) Pr(Vector3 p)
    {
        var c = Cam(p);
        float s = Dist / (Dist - c.Z);
        return (_ox + _k * c.X * s, _oy - _k * c.Y * s, c.Z, s * _k);
    }

    bool Facing(Vector3 centroid, Vector3 n)
    {
        var cc = Cam(centroid);
        return Vector3.Dot(RotN(n), new Vector3(0, 0, Dist) - cc) > 0;
    }

    static readonly Vector3 Light = Vector3.Normalize(new(0.35f, 0.85f, 0.55f));
    static Rgba Shade(Rgba c, Vector3 n, float amb = 0.55f)
    {
        float f = amb + (1 - amb) * Math.Max(0, Vector3.Dot(n, Light));
        return new((byte)(c.R * f), (byte)(c.G * f), (byte)(c.B * f), c.A);
    }

    // ---------- Lista de desenho (ordem de profundidade) ----------
    readonly List<(float z, int n, Action<IHudCanvas> draw)> _items = new();
    void Add(float z, Action<IHudCanvas> a)
    {
        if (_grp is float g) z = g + _grpN++ * 0.0005f;
        _items.Add((z, _items.Count, a));
    }
    // Grupo: tudo de uma peça sai junto, na profundidade do centro dela (na ordem em que foi pedido)
    float? _grp; int _grpN;
    void Group(Vector3 center) { _grp = Cam(center).Z; _grpN = 0; }
    void EndGroup() => _grp = null;
    const float Back = -100000;   // fundo: desenhado antes de tudo

    static Rgba Mul(Rgba c, float f) => new((byte)Math.Clamp(c.R * f, 0, 255), (byte)Math.Clamp(c.G * f, 0, 255), (byte)Math.Clamp(c.B * f, 0, 255), c.A);

    /// <summary>Polígono 3D. grad &gt; 0 = degradê de cima (mais claro) para baixo (mais escuro), como metal/plástico iluminado de cima.</summary>
    void Poly(Vector3[] pts, Rgba col, float bias = 0, Rgba? edge = null, float edgeW = 1, float? fixedZ = null, float grad = 0)
    {
        var xy = new float[pts.Length * 2]; float z = 0;
        float ymin = float.MaxValue, ymax = float.MinValue, xmid = 0;
        for (int i = 0; i < pts.Length; i++)
        {
            var q = Pr(pts[i]); xy[2 * i] = q.x; xy[2 * i + 1] = q.y; z += q.z;
            ymin = Math.Min(ymin, q.y); ymax = Math.Max(ymax, q.y); xmid += q.x;
        }
        z /= pts.Length; xmid /= pts.Length;
        Add(fixedZ ?? z + bias, c =>
        {
            if (grad > 0 && ymax - ymin > 2) c.FillPolygonLinear(xy, xmid, ymin, Mul(col, 1 + grad), xmid, ymax, Mul(col, 1 - grad * 0.7f));
            else c.FillPolygon(xy, col);
            if (edge is Rgba e)
                for (int i = 0; i < pts.Length; i++)
                {
                    int j = (i + 1) % pts.Length;
                    c.Line(xy[2 * i], xy[2 * i + 1], xy[2 * j], xy[2 * j + 1], e, edgeW);
                }
        });
    }

    void Line3(Vector3 a, Vector3 b, Rgba col, float w, float bias = 0, float? fixedZ = null)
    {
        var p = Pr(a); var q = Pr(b);
        Add(fixedZ ?? (p.z + q.z) / 2 + bias, c => c.Line(p.x, p.y, q.x, q.y, col, w));
    }

    /// <summary>Cabo: tubo grosso escuro com um brilho fino por cima (passa por vários pontos).</summary>
    void Cable(Rgba col, float w, params Vector3[] pts)
    {
        var path = Smooth(pts, 6);
        for (int i = 1; i < path.Count; i++)
        {
            Line3(path[i - 1], path[i], Mul(col, 0.55f), w);
            Line3(path[i - 1], path[i], col, w * 0.6f, 0.01f);
            Line3(path[i - 1] + V(0, 0.6f, 0.6f), path[i] + V(0, 0.6f, 0.6f), Mul(col, 1.5f).Alpha(0.6f), w * 0.18f, 0.02f);
        }
    }

    static List<Vector3> Smooth(Vector3[] ctl, int per)
    {
        var l = new List<Vector3>();
        for (int i = 0; i < ctl.Length - 1; i++)
        {
            var p0 = ctl[Math.Max(0, i - 1)]; var p1 = ctl[i]; var p2 = ctl[i + 1]; var p3 = ctl[Math.Min(ctl.Length - 1, i + 2)];
            for (int k = 0; k < per; k++)
            {
                float t = k / (float)per, t2 = t * t, t3 = t2 * t;
                l.Add(0.5f * (2 * p1 + (-p0 + p2) * t + (2 * p0 - 5 * p1 + 4 * p2 - p3) * t2 + (-p0 + 3 * p1 - 3 * p2 + p3) * t3));
            }
        }
        l.Add(ctl[^1]);
        return l;
    }

    void Dot3(Vector3 at, float r, Rgba col, float glow = 0, float bias = 0)
    {
        var p = Pr(at);
        float rr = Math.Max(0.6f, r * p.s);
        Add(p.z + bias, c =>
        {
            if (glow > 0) c.FillCircle(p.x, p.y, rr * 2.6f, col.Alpha(glow * col.A / 255f));
            c.FillCircle(p.x, p.y, rr, col);
        });
    }

    /// <summary>Brilho de luz (degradê redondo) num ponto 3D. r em mm.</summary>
    void Glow3(Vector3 at, float r, Rgba col, float bias = 0, float? fixedZ = null, float squash = 1)
    {
        var p = Pr(at);
        float rr = r * p.s;
        Add(fixedZ ?? p.z + bias, c => c.FillGlow(p.x, p.y, rr, rr * squash, col, col.Alpha(0)));
    }

    void Text3(string s, Vector3 at, Rgba col, float size, HudFont font, float bias = 1, float? fixedZ = null)
    {
        var p = Pr(at);
        float sz = size * Math.Clamp(p.s / _k, 0.85f, 1.15f), w = s.Length * sz * 0.66f + 6;
        Add(fixedZ ?? p.z + bias, c => c.Text(s, p.x - w / 2, p.y - sz, w, sz * 2, col, sz, font, 0));
    }

    static readonly (int a, int b, int c, int d, Vector3 n)[] Faces =
    {
        (0, 4, 6, 2, -Vector3.UnitX), (1, 3, 7, 5, Vector3.UnitX), (0, 1, 5, 4, -Vector3.UnitY),
        (2, 6, 7, 3, Vector3.UnitY), (0, 2, 3, 1, -Vector3.UnitZ), (4, 5, 7, 6, Vector3.UnitZ),
    };

    /// <summary>Caixa (só as faces viradas para a câmera), com degradê de luz. Guarda a área para o clique.</summary>
    void Box(Vector3 a, Vector3 b, Rgba col, string? hit = null, Rgba? edge = null, float bias = 0, float amb = 0.55f, float? fixedZ = null, float grad = 0.25f)
    {
        Span<Vector3> v = stackalloc Vector3[8];
        for (int i = 0; i < 8; i++) v[i] = new((i & 1) != 0 ? b.X : a.X, (i & 2) != 0 ? b.Y : a.Y, (i & 4) != 0 ? b.Z : a.Z);
        foreach (var f in Faces)
        {
            var cen = (v[f.a] + v[f.b] + v[f.c] + v[f.d]) / 4;
            if (!Facing(cen, f.n)) continue;
            Poly(new[] { v[f.a], v[f.b], v[f.c], v[f.d] }, Shade(col, f.n, amb), bias, edge, 0.8f, fixedZ, f.n.Y != 0 ? grad * 0.4f : grad);
        }
        if (hit != null) HitBox(hit, a, b);
    }

    void HitBox(string hit, Vector3 a, Vector3 b)
    {
        float x0 = float.MaxValue, y0 = float.MaxValue, x1 = float.MinValue, y1 = float.MinValue;
        for (int i = 0; i < 8; i++)
        {
            var q = Pr(new((i & 1) != 0 ? b.X : a.X, (i & 2) != 0 ? b.Y : a.Y, (i & 4) != 0 ? b.Z : a.Z));
            x0 = Math.Min(x0, q.x); y0 = Math.Min(y0, q.y); x1 = Math.Max(x1, q.x); y1 = Math.Max(y1, q.y);
        }
        _hit[hit] = (x0, y0, x1 - x0, y1 - y0);
    }

    /// <summary>Peça com perfil qualquer (x,y) puxado no z (placa de vídeo, tampas inclinadas). decoZ: desenho na face da frente (z1).</summary>
    void Prism((float x, float y)[] prof, float z0, float z1, Rgba col, string? hit = null, Rgba? edge = null, float grad = 0.3f)
    {
        float area = 0;
        for (int i = 0; i < prof.Length; i++) { var a = prof[i]; var b = prof[(i + 1) % prof.Length]; area += a.x * b.y - b.x * a.y; }
        if (area < 0) prof = prof.Reverse().ToArray();
        // Laterais
        for (int i = 0; i < prof.Length; i++)
        {
            var a = prof[i]; var b = prof[(i + 1) % prof.Length];
            var n = Vector3.Normalize(new Vector3(b.y - a.y, -(b.x - a.x), 0));
            var pts = new[] { V(a.x, a.y, z0), V(b.x, b.y, z0), V(b.x, b.y, z1), V(a.x, a.y, z1) };
            if (Facing((pts[0] + pts[2]) / 2, n)) Poly(pts, Shade(col, n), 0, edge, 0.8f, null, n.Y != 0 ? grad * 0.4f : grad);
        }
        // Tampas
        var front = prof.Select(q => V(q.x, q.y, z1)).ToArray();
        var cf = front.Aggregate(Vector3.Zero, (s, q) => s + q) / front.Length;
        if (Facing(cf, Vector3.UnitZ)) Poly(front, Shade(col, Vector3.UnitZ), 0, edge, 0.8f, null, grad);
        else
        {
            var back = prof.Select(q => V(q.x, q.y, z0)).Reverse().ToArray();
            Poly(back, Shade(col, -Vector3.UnitZ), 0, edge, 0.8f, null, grad);
        }
        if (hit != null)
            HitBox(hit, V(prof.Min(q => q.x), prof.Min(q => q.y), z0), V(prof.Max(q => q.x), prof.Max(q => q.y), z1));
    }

    static (Vector3 u, Vector3 v) Basis(Vector3 n)
    {
        var u = Math.Abs(n.Y) < 0.9f ? Vector3.Normalize(Vector3.Cross(n, Vector3.UnitY)) : Vector3.Normalize(Vector3.Cross(n, Vector3.UnitX));
        return (u, Vector3.Cross(n, u));
    }

    /// <summary>Anel (círculo em 3D). color(k) = cor do pedaço k de n.</summary>
    void Ring3(Vector3 c0, Vector3 n, float r, Func<int, Rgba> color, float w, int seg = 28, float bias = 0, float glow = 0)
    {
        var (u, v) = Basis(n);
        Vector3 P(int k) { float a = k * MathF.Tau / seg; return c0 + (u * MathF.Cos(a) + v * MathF.Sin(a)) * r; }
        for (int k = 0; k < seg; k++)
        {
            var col = color(k);
            if (glow > 0) Line3(P(k), P(k + 1), col.Alpha(glow), w * 3.2f, bias - 0.01f);
            Line3(P(k), P(k + 1), col, w, bias);
        }
    }

    /// <summary>Disco cheio (polígono) no plano perpendicular a n.</summary>
    void Disc3(Vector3 c0, Vector3 n, float r, Rgba col, int seg = 20, float bias = 0, float grad = 0)
    {
        var (u, v) = Basis(n);
        var pts = new Vector3[seg];
        for (int k = 0; k < seg; k++) { float a = k * MathF.Tau / seg; pts[k] = c0 + (u * MathF.Cos(a) + v * MathF.Sin(a)) * r; }
        Poly(pts, col, bias, null, 1, null, grad);
    }

    /// <summary>Faixa de LED em anel (coroa) com brilho: cada pedaço com a sua cor.</summary>
    void LedRing(Vector3 c0, Vector3 n, float r0, float r1, Func<int, Rgba> color, int seg = 32, float bias = 0)
    {
        var (u, v) = Basis(n);
        Vector3 P(float r, int k) { float a = k * MathF.Tau / seg; return c0 + (u * MathF.Cos(a) + v * MathF.Sin(a)) * r; }
        for (int k = 0; k < seg; k++)
        {
            var col = color(k);
            Poly(new[] { P(r0, k), P(r1, k), P(r1, k + 1), P(r0, k + 1) }, Mul(col, 0.9f), bias);
            Line3(P((r0 + r1) / 2, k), P((r0 + r1) / 2, k + 1), Rgba.Mix(col, new Rgba(255, 255, 255), 0.55f), 1.1f, bias + 0.01f);
        }
    }

    public enum FanKind { HaloRgb, Delta, CoolerRgb }

    /// <summary>
    /// Ventoinha 3D: moldura com furos nos cantos, abertura redonda, pás translúcidas girando (borrão quando gira rápido),
    /// miolo e o anel de LED (Rise Mode / cooler) ou preta (Delta).
    /// </summary>
    void Fan3(Vector3 c0, Vector3 axis, float size, float thick, float angle, FanKind kind, string? hit, ScenePalette p, float colorShift = 0, float rpm = 1000)
    {
        bool rgb = kind != FanKind.Delta;
        var half = new Vector3(axis.X != 0 ? thick / 2 : size / 2, axis.Y != 0 ? thick / 2 : size / 2, axis.Z != 0 ? thick / 2 : size / 2);
        float R = size * 0.47f;
        var f1 = c0 + axis * (thick / 2 + 0.5f); var f2 = c0 - axis * (thick / 2 + 0.5f);
        var near = Facing(f1, axis) ? f1 : f2;   // face virada para a câmera (com perspectiva)
        var far = near == f1 ? f2 : f1;
        var nAx = near == f1 ? axis : -axis;
        Rgba Led(int k) => ChassisScene.RgbAt(k / 32f + _t * 0.22f + colorShift);
        var frameCol = kind == FanKind.Delta ? new Rgba(22, 24, 28) : new Rgba(26, 28, 34);
        Group(c0);
        if (rgb) LedRing(far, nAx, R * 0.9f, R, k => Mul(Led(k), 0.6f));
        // Moldura (plástico preto, um pouco translúcida para o anel de trás aparecer)
        Box(c0 - half, c0 + half, frameCol.Alpha(rgb ? 0.78f : 0.97f), hit, new Rgba(60, 64, 72, 150), 0, 0.6f, null, 0.35f);
        var (u, v) = Basis(axis);
        // Abertura redonda e furos dos parafusos
        Disc3(near, nAx, R * 0.98f, (rgb ? new Rgba(10, 12, 16) : new Rgba(8, 9, 11)).Alpha(rgb ? 0.55f : 0.9f), 28);
        foreach (var (su, sv) in new[] { (1, 1), (1, -1), (-1, 1), (-1, -1) })
            Disc3(near + (u * su + v * sv) * size * 0.415f, nAx, size * 0.03f, new Rgba(4, 5, 7), 8, 0.02f);
        // Pás: translúcidas (RGB) ou pretas grossas (Delta). Rápido = borrão em disco
        int nb = kind == FanKind.Delta ? 7 : 9;
        float blur = Math.Clamp((rpm - 600) / 1800f, 0, 0.8f);
        if (blur > 0.05f) Disc3(near, nAx, R * 0.92f, (rgb ? new Rgba(200, 210, 225) : new Rgba(40, 44, 50)).Alpha(0.10f + blur * 0.12f), 28, 0.03f);
        for (int b = 0; b < nb; b++)
        {
            float a0 = (angle + b * 360f / nb) * MathF.PI / 180;
            var pts = new List<Vector3>();
            float r0 = R * 0.33f, r1 = R * 0.93f, sweep = kind == FanKind.Delta ? 0.55f : 0.7f;
            for (int q = 0; q <= 4; q++) { float t = q / 4f, rr = r0 + (r1 - r0) * t, a = a0 + sweep * t; pts.Add(near + (u * MathF.Cos(a) + v * MathF.Sin(a)) * rr); }
            for (int q = 4; q >= 0; q--) { float t = q / 4f, rr = r0 + (r1 - r0) * t, a = a0 + sweep * t - (0.28f + 0.22f * t) * (kind == FanKind.Delta ? 1.25f : 1); pts.Add(near + (u * MathF.Cos(a) + v * MathF.Sin(a)) * rr); }
            var bc = kind == FanKind.Delta ? new Rgba(30, 33, 38, 235) : Rgba.Mix(new Rgba(215, 225, 235), Led(b * 3), 0.35f).Alpha(0.22f * (1 - blur * 0.6f));
            Poly(pts.ToArray(), bc, 0.04f, kind == FanKind.Delta ? new Rgba(70, 76, 86, 160) : null, 0.7f);
        }
        // Miolo
        Disc3(near + nAx * 0.4f, nAx, R * 0.31f, kind == FanKind.Delta ? new Rgba(18, 19, 22) : new Rgba(225, 230, 238, 235), 18, 0.06f, 0.2f);
        if (kind == FanKind.Delta)
        {
            Disc3(near + nAx * 0.6f, nAx, R * 0.2f, new Rgba(48, 52, 60), 16, 0.07f);
            Text3("DELTA", near + nAx * 0.8f, new Rgba(220, 225, 232), 4.2f, HudFont.MonoBold, 0.08f);
        }
        else
            Ring3(near + nAx * 0.6f, nAx, R * 0.31f, k => Led(k * 2).Alpha(0.8f), 1.2f, 16, 0.07f);
        if (rgb)
        {
            // Anel de LED da frente + brilho em volta (bloom)
            LedRing(near + nAx * 0.3f, nAx, R * 0.88f, R * 1.02f, Led, 32, 0.08f);
            var avg = Led(8);
            Glow3(near, R * 1.9f, avg.Alpha(0.20f), 0.09f);
        }
        EndGroup();
    }

    static Vector3 V(float x, float y, float z) => new(x, y, z);
    /// <summary>Caixa a partir das medidas do desenho 2D (u,v de 0 a 1) e da profundidade z.</summary>
    static (Vector3 a, Vector3 b) UV((float u0, float v0, float u1, float v1) r, float z0, float z1) =>
        (V(r.u0 * CX, (1 - r.v1) * CY, z0), V(r.u1 * CX, (1 - r.v0) * CY, z1));

    // ================= Desenho =================

    public void Draw(IHudCanvas c, float h, ChassisData d, ScenePalette p)
    {
        var air = d.Air;
        _hit.Clear(); _items.Clear(); _tags.Clear();
        if (air != null)
        {
            if (_fanRpm.Length != air.Fans.Count) _fanRpm = new float[air.Fans.Count];
            for (int i = 0; i < air.Fans.Count; i++) _fanRpm[i] = air.Fans[i].RpmUsed;
        }
        _cpuRpm = d.CpuRpm ?? 0; _gpuRpm = d.GpuRpm ?? 0;
        _gaugeTarget = air?.PressurePa ?? 0;

        // Câmera e enquadramento: o gabinete inteiro cabe na área acima do rodapé
        float footer = FooterHeight(Layers);
        float top = 6, availH = Math.Max(120, h - footer - top - 4), availW = W - 8;
        float yr = _yaw * MathF.PI / 180, pr = _pitch * MathF.PI / 180;
        _cyw = MathF.Cos(yr); _syw = MathF.Sin(yr); _cp = MathF.Cos(pr); _sp = MathF.Sin(pr);
        _k = 1; _ox = 0; _oy = 0;
        float bx0 = float.MaxValue, by0 = float.MaxValue, bx1 = float.MinValue, by1 = float.MinValue;
        for (int i = 0; i < 8; i++)
        {
            // Com a fumaça ligada, deixa espaço para o ar chegando pela frente e saindo em nuvem por cima e por trás
            bool smoke = On(CaseLayer.Fluxo) && Physics;
            var q = Pr(V((i & 1) != 0 ? CX + (smoke ? 60 : 18) : (smoke ? -45 : -4), (i & 2) != 0 ? CY + (smoke ? 50 : 14) : -14, (i & 4) != 0 ? CZ + (smoke ? 20 : 2) : -2));
            bx0 = Math.Min(bx0, q.x); by0 = Math.Min(by0, q.y); bx1 = Math.Max(bx1, q.x); by1 = Math.Max(by1, q.y);
        }
        _k = Math.Min(availW / (bx1 - bx0), availH / (by1 - by0));
        _ox = 4 + (availW - (bx1 - bx0) * _k) / 2 - bx0 * _k;
        _oy = top + (availH - (by1 - by0) * _k) / 2 - by0 * _k;

        DrawShellBack(p);
        var fluid = Physics && air != null ? EnsureFluid(air, d) : null;
        if (On(CaseLayer.Termico)) { if (fluid != null) DrawHeatCfd(fluid, p); else DrawHeat(d, air, p); }
        if (On(CaseLayer.Pressao) && fluid != null) DrawPressureCfd(fluid, p);
        DrawParts(d, p);
        if (air != null)
            for (int i = 0; i < air.Fans.Count; i++) DrawCaseFan(i, air.Fans[i], p);
        DrawShellFront(air, p);
        var paths = BuildPaths(air);
        if (On(CaseLayer.Fluxo)) { if (fluid != null) DrawFlowCfd(fluid, p); else DrawFlow(paths, air, p); }
        if (On(CaseLayer.Pressao) && air != null) DrawPressure(paths, air, p);
        if (On(CaseLayer.Cfm) && air != null) DrawCfm(air, p);
        DrawGlass(air, p);

        _items.Sort((a, b) => a.z != b.z ? a.z.CompareTo(b.z) : a.n.CompareTo(b.n));
        foreach (var it in _items) it.draw(c);

        if (Selected != null && _hit.TryGetValue(Selected, out var sel))
        {
            float pulse = 0.55f + 0.45f * MathF.Sin(_t * 5);
            c.StrokeRound(sel.x - 4, sel.y - 4, sel.w + 8, sel.h + 8, 8, p.Yellow.Alpha(0.35f * pulse), 6);
            c.StrokeRound(sel.x - 4, sel.y - 4, sel.w + 8, sel.h + 8, 8, p.Yellow, 1.6f);
        }
        DrawHud(c, air, p);
        PlaceTags(c, p, top + availH);
        DrawFooter(c, h - footer, d, air, p);
    }

    // ---------- Gabinete (Hayom, por dentro preto) ----------
    // Medidas e posições tiradas das fotos e do vídeo do gabinete do Júlio (traseira à esquerda, frente à direita).

    static readonly Rgba Black1 = new(14, 15, 18), Black2 = new(22, 24, 28), Metal = new(92, 98, 108), Rubber = new(6, 7, 9);

    void DrawShellBack(ScenePalette p)
    {
        // Bandeja da placa-mãe (fundo), chão e traseira por dentro: aço preto
        Poly(new[] { V(0, 0, 0), V(CX, 0, 0), V(CX, CY, 0), V(0, CY, 0) }, new Rgba(17, 18, 22), fixedZ: Back, grad: 0.35f);
        Poly(new[] { V(0, 0, 0), V(0, 0, CZ), V(CX, 0, CZ), V(CX, 0, 0) }, new Rgba(20, 21, 25), fixedZ: Back + 1, grad: 0.3f);
        // Furos de passar cabo com borracha (à direita da placa) e pontos de abraçadeira
        foreach (var (y0, y1) in new[] { (360f, 412f), (262f, 330f), (172f, 236f) })
        {
            Poly(RoundRect(288, y0, 308, y1, 0.3f, 7), Rubber, edge: new Rgba(44, 48, 56), edgeW: 1, fixedZ: Back + 1.5f);
            Line3(V(292, y0 + 4, 0.4f), V(292, y1 - 4, 0.4f), new Rgba(40, 44, 52), 1, fixedZ: Back + 1.6f);
        }
        for (int k = 0; k < 6; k++) Poly(RoundRect(318, 60 + k * 62, 324, 70 + k * 62, 0.3f, 2), Rubber, fixedZ: Back + 1.5f);
        // Furos do chão (ventilação) perto da frente
        for (int k = 0; k < 8; k++) Line3(V(250 + k * 9, 0.3f, 160), V(250 + k * 9, 0.3f, 190), new Rgba(6, 6, 8), 2, fixedZ: Back + 1.6f);

        if (Facing(V(0, CY / 2, CZ / 2), Vector3.UnitX))
        {
            Poly(new[] { V(0, 0, 0), V(0, CY, 0), V(0, CY, CZ), V(0, 0, CZ) }, new Rgba(16, 17, 20), fixedZ: Back + 2, grad: 0.3f);
            // 7 tampas de slot PCI com fendas de ventilação
            for (int k = 0; k < 7; k++)
            {
                float y = 104 + k * 13.5f;
                Poly(new[] { V(0.5f, y, 16), V(0.5f, y + 11, 16), V(0.5f, y + 11, 124), V(0.5f, y, 124) }, new Rgba(30, 32, 37), edge: new Rgba(50, 54, 62), fixedZ: Back + 3, grad: 0.2f);
                for (int s = 0; s < 6; s++) Line3(V(0.6f, y + 3, 30 + s * 15), V(0.6f, y + 8, 30 + s * 15), Rubber, 1.6f, fixedZ: Back + 3.1f);
            }
            // Espelho traseiro da placa (portas)
            Poly(new[] { V(0.5f, 322, 2), V(0.5f, 421, 2), V(0.5f, 421, 46), V(0.5f, 322, 46) }, new Rgba(58, 62, 70), edge: Metal, fixedZ: Back + 3, grad: 0.25f);
            for (int k = 0; k < 6; k++) Poly(RectX(0.6f, 330 + k * 14, 340 + k * 14, 10, 36), new Rgba(10, 11, 13), fixedZ: Back + 3.1f);
        }
        foreach (var (a, b) in new[] { (V(0, 0, 0), V(CX, 0, 0)), (V(0, CY, 0), V(CX, CY, 0)), (V(0, 0, 0), V(0, CY, 0)), (V(CX, 0, 0), V(CX, CY, 0)), (V(0, 0, 0), V(0, 0, CZ)), (V(0, CY, 0), V(0, CY, CZ)) })
            Line3(a, b, new Rgba(60, 64, 72, 160), 1, fixedZ: Back + 4);

        DrawBoardFlat(p);
    }

    static Vector3[] RoundRect(float x0, float y0, float x1, float y1, float z, float r)
    {
        var l = new List<Vector3>();
        void Arc(float cx, float cy, float a0)
        {
            for (int k = 0; k <= 3; k++) { float a = a0 + k * MathF.PI / 6; l.Add(V(cx + MathF.Cos(a) * r, cy + MathF.Sin(a) * r, z)); }
        }
        Arc(x1 - r, y0 + r, -MathF.PI / 2); Arc(x1 - r, y1 - r, 0); Arc(x0 + r, y1 - r, MathF.PI / 2); Arc(x0 + r, y0 + r, MathF.PI);
        return l.ToArray();
    }

    static Vector3[] RectX(float x, float y0, float y1, float z0, float z1) => new[] { V(x, y0, z0), V(x, y1, z0), V(x, y1, z1), V(x, y0, z1) };
    static Vector3[] RectZ(float z, float x0, float y0, float x1, float y1) => new[] { V(x0, y0, z), V(x1, y0, z), V(x1, y1, z), V(x0, y1, z) };
    static Vector3[] RectY(float y, float x0, float z0, float x1, float z1) => new[] { V(x0, y, z0), V(x1, y, z0), V(x1, y, z1), V(x0, y, z1) };

    /// <summary>ROG STRIX B550-F GAMING WIFI II: placa preta com trilhas, slots, choques e textos (tudo encostado na bandeja).</summary>
    void DrawBoardFlat(ScenePalette p)
    {
        const float z = 1.6f;
        float o = Back + 5;
        Poly(RectZ(z, 28, 116, 272, 421), new Rgba(21, 23, 28), edge: new Rgba(44, 48, 56), fixedZ: o, grad: 0.25f);
        // Desenho de "trilhas" da ROG (linhas em ângulo) e furos dos parafusos
        for (int k = 0; k < 9; k++) Line3(V(70 + k * 22, 120, z + 0.1f), V(30 + k * 22, 200, z + 0.1f), new Rgba(34, 37, 44), 1, fixedZ: o + 0.1f);
        foreach (var (x, y) in new[] { (36f, 412f), (36f, 124f), (166f, 412f), (264f, 412f), (264f, 124f), (166f, 124f) })
            Poly(RoundRect(x - 3, y - 3, x + 3, y + 3, z + 0.1f, 2.9f), new Rgba(150, 150, 140), fixedZ: o + 0.2f);
        // Soquete AM4 (fica embaixo do cooler)
        Poly(RectZ(z + 0.1f, 112, 300, 188, 378), new Rgba(40, 43, 50), edge: Metal.Alpha(0.6f), fixedZ: o + 0.3f);
        // 4 slots de memória (2 ocupados)
        foreach (var x in new[] { 197f, 206.5f, 216f, 225.5f })
        {
            Poly(RectZ(z + 0.1f, x - 2.6f, 268, x + 2.6f, 409), new Rgba(46, 50, 58), fixedZ: o + 0.4f);
            Poly(RectZ(z + 0.2f, x - 3, 405, x + 3, 412), new Rgba(70, 74, 82), fixedZ: o + 0.5f);
        }
        // Slots PCIe: x16 de cima (blindado, embaixo da placa de vídeo), x16 de baixo e x1
        Poly(RectZ(z + 0.1f, 42, 232, 132, 241), new Rgba(150, 156, 166), fixedZ: o + 0.4f);
        Poly(RectZ(z + 0.1f, 42, 146, 132, 154), new Rgba(52, 56, 64), edge: new Rgba(90, 96, 106), fixedZ: o + 0.4f);
        foreach (var y in new[] { 214f, 126f }) Poly(RectZ(z + 0.1f, 42, y, 70, y + 7), new Rgba(52, 56, 64), fixedZ: o + 0.4f);
        // Choques do VRM em volta do soquete
        for (int k = 0; k < 8; k++) Poly(RectZ(z + 0.2f, 70 + k * 13, 386, 80 + k * 13, 396), new Rgba(64, 68, 76), edge: new Rgba(90, 94, 102), fixedZ: o + 0.5f);
        for (int k = 0; k < 6; k++) Poly(RectZ(z + 0.2f, 56, 300 + k * 14, 66, 310 + k * 14), new Rgba(64, 68, 76), edge: new Rgba(90, 94, 102), fixedZ: o + 0.5f);
        // Capacitores dourados do áudio (canto de baixo, perto da traseira)
        for (int k = 0; k < 6; k++) Poly(RoundRect(34 + (k % 3) * 9, 124 + (k / 3) * 10, 40 + (k % 3) * 9, 130 + (k / 3) * 10, z + 0.2f, 2.9f), new Rgba(190, 150, 70), fixedZ: o + 0.5f);
        Text3("SupremeFX", V(48, 145, z + 0.3f), new Rgba(150, 156, 166, 160), 3.2f, HudFont.Mono, fixedZ: o + 0.6f);
        // Portas SATA na borda da frente (de lado)
        for (int k = 0; k < 4; k++) Poly(RectZ(z + 0.2f, 264, 126 + k * 11, 272, 134 + k * 11), new Rgba(30, 32, 36), edge: new Rgba(80, 84, 92), fixedZ: o + 0.5f);
        Text3("ROG STRIX B550-F GAMING WIFI II", V(150, 120.5f, z + 0.3f), new Rgba(170, 176, 186, 170), 3.6f, HudFont.MonoBold, fixedZ: o + 0.6f);
    }

    void DrawShellFront(AirflowResult? air, ScenePalette p)
    {
        // Pés
        foreach (var x in new[] { 30f, CX - 60 })
            foreach (var zz in new[] { 14f, CZ - 30 })
                Box(V(x, -12, zz), V(x + 40, 0, zz + 18), new Rgba(26, 27, 31));
        // Frente preta inclinada com a faixa RGB na diagonal (Hayom)
        Box(V(CX, -6, -2), V(CX + 16, CY + 10, CZ + 2), Black1, edge: new Rgba(60, 64, 72, 140), grad: 0.45f);
        if (Facing(V(CX + 16, CY / 2, CZ / 2), Vector3.UnitX))
        {
            int n = 30;
            var s0 = V(CX + 16.5f, 40, 36); var s1 = V(CX + 16.5f, CY - 26, 152);
            for (int k = 0; k < n; k++)
            {
                var a = Vector3.Lerp(s0, s1, k / (float)n); var b = Vector3.Lerp(s0, s1, (k + 1f) / n);
                var col = ChassisScene.RgbAt(k / (float)n + _t * 0.15f);
                Line3(a, b, col.Alpha(0.22f), 9, 1);
                Line3(a, b, col, 2.8f, 1.1f);
                Line3(a, b, Rgba.Mix(col, new Rgba(255, 255, 255), 0.6f), 0.9f, 1.2f);
            }
            Glow3(Vector3.Lerp(s0, s1, 0.5f), 120, ChassisScene.RgbAt(0.5f + _t * 0.15f).Alpha(0.10f), 1.3f);
        }
        else
        {
            // De dentro não se vê a frente, mas a luz da faixa escapa pela fresta entre o vidro e a frente
            int n = 18;
            for (int k = 0; k < n; k++)
            {
                var a = V(CX + 2, 50 + k * (CY - 90) / n, CZ + 3); var b = V(CX + 2, 50 + (k + 1) * (CY - 90) / n, CZ + 3);
                var col = ChassisScene.RgbAt(k / (float)n + _t * 0.15f);
                Line3(a, b, col.Alpha(0.18f), 8, 1);
                Line3(a, b, col.Alpha(0.85f), 2.2f, 1.1f);
            }
        }
        // Moldura interna da frente com furos quadrados (canto de cima, perto do vidro)
        Box(V(402, 318, 150), V(419, 436, 198), Black2, edge: new Rgba(60, 64, 72, 140));
        if (Facing(V(410, 377, 198), Vector3.UnitZ))
            for (int k = 0; k < 5; k++) Poly(RectZ(198.4f, 406, 326 + k * 22, 415, 340 + k * 22), Rubber, 0.5f);
        // Tampa inclinada do HD (canto de baixo, na frente)
        Prism(new (float, float)[] { (318, 0), (396, 0), (396, 112), (364, 112) }, 28, 199, Black2, edge: new Rgba(60, 64, 72, 140));
        // Topo: chapa com a tela magnética (o RGB das ventoinhas aparece por baixo) e parafusos
        Box(V(-2, CY, -2), V(CX, CY + 10, CZ + 2), Black1.Alpha(0.55f), "filtro", new Rgba(60, 64, 72, 140), grad: 0.2f);
        bool filtered = air?.Fans.Any(f => f.Fan.Filter) ?? true;
        if (Facing(V(CX / 2, CY + 10, CZ / 2), Vector3.UnitY))
        {
            if (filtered)
                for (int r = 0; r < 11; r++)
                {
                    float zz = 18 + r * 15;
                    for (int k = 0; k < 24; k++)
                        Dot3(V(30 + k * 14 + (r % 2) * 7, CY + 10.4f, zz), 1.6f, new Rgba(4, 4, 6, 230), 0, 0.5f);
                }
            foreach (var x in new[] { 10f, 100f, 210f, 320f, 405f }) Dot3(V(x, CY + 10.5f, CZ - 4), 1.8f, new Rgba(90, 94, 102), 0, 0.6f);
        }
    }

    void DrawGlass(AirflowResult? air, ScenePalette p)
    {
        var tint = new Rgba(70, 90, 120);
        if (On(CaseLayer.Pressao) && air != null) tint = air.PressurePa < -0.4f ? p.Sky : air.PressurePa > 0.4f ? p.Lime : p.Teal;
        float a = On(CaseLayer.Pressao) ? 0.07f : 0.05f;
        const float zg = CZ + 1, b = 11;
        float z0 = -Back;
        // Vidro escuro com a borda preta pintada
        Poly(new[] { V(b, b, zg), V(CX - b, b, zg), V(CX - b, CY - b, zg), V(b, CY - b, zg) }, tint.Alpha(a), fixedZ: z0);
        var edge = new Rgba(8, 9, 11, 235);
        Poly(new[] { V(-1, -6, zg), V(CX, -6, zg), V(CX, b, zg), V(-1, b, zg) }, edge, fixedZ: z0 + 1);
        Poly(new[] { V(-1, CY - b, zg), V(CX, CY - b, zg), V(CX, CY + 1, zg), V(-1, CY + 1, zg) }, edge, fixedZ: z0 + 1);
        Poly(new[] { V(-1, b, zg), V(b, b, zg), V(b, CY - b, zg), V(-1, CY - b, zg) }, edge, fixedZ: z0 + 1);
        Poly(new[] { V(CX - b, b, zg), V(CX, b, zg), V(CX, CY - b, zg), V(CX - b, CY - b, zg) }, edge, fixedZ: z0 + 1);
        foreach (var (x, y) in new[] { (5f, 5f), (CX - 6, 5f), (5f, CY - 6), (CX - 6, CY - 6) }) Dot3(V(x, y, zg + 0.3f), 2.2f, new Rgba(70, 74, 82), 0, 0);
        // Reflexo (faixa clara na diagonal)
        Poly(new[] { V(70, CY - b, zg), V(150, CY - b, zg), V(60, b, zg), V(b, b, zg), V(b, 80, zg) }, new Rgba(255, 255, 255, 10), fixedZ: z0 + 2, grad: 0.5f);
        Line3(V(-1, -6, zg), V(CX, -6, zg), new Rgba(70, 74, 82), 1.2f, fixedZ: z0 + 3);
        Line3(V(-1, CY + 1, zg), V(CX, CY + 1, zg), new Rgba(70, 74, 82), 1.2f, fixedZ: z0 + 3);
    }

    // ---------- Peças ----------

    void DrawParts(ChassisData d, ScenePalette p)
    {
        string T(float? v) => v is float f && !float.IsNaN(f) ? $"{f:0}°C" : "--°C";
        string Rp(float? v) => v is float f && !float.IsNaN(f) ? $"{f:0} RPM" : "-- RPM";
        bool heat = On(CaseLayer.Termico), flow = On(CaseLayer.Fluxo);
        var white = new Rgba(235, 238, 242);

        // ----- Dissipadores da placa (ROG Strix: cinza escuro com sulcos em ângulo) -----
        var hs = new Rgba(58, 62, 70);
        Group(V(126, 410, 14));
        Box(V(64, 402, 2), V(188, 418, 28), hs, edge: new Rgba(110, 116, 126, 150), grad: 0.4f);
        if (Facing(V(126, 410, 28), Vector3.UnitZ)) for (int k = 0; k < 10; k++) Line3(V(70 + k * 12, 403, 28.3f), V(76 + k * 12, 417, 28.3f), new Rgba(26, 28, 32), 1.4f, 0.1f);
        EndGroup();
        Group(V(40, 350, 14));
        Box(V(30, 296, 2), V(50, 400, 28), hs, edge: new Rgba(110, 116, 126, 150), grad: 0.4f);
        EndGroup();
        // Tampa das portas traseiras (I/O) com listras e o nome
        Group(V(46, 372, 20));
        Prism(new (float, float)[] { (28, 322), (64, 336), (64, 421), (28, 421) }, 2, 36, new Rgba(34, 36, 42), edge: new Rgba(110, 116, 126, 150), grad: 0.45f);
        if (Facing(V(46, 372, 36), Vector3.UnitZ))
        {
            for (int k = 0; k < 4; k++) Line3(V(30, 340 + k * 7, 36.3f), V(62, 352 + k * 7, 36.3f), new Rgba(120, 126, 136, 200), 1, 0.1f);
            Text3("ROG", V(46, 395, 36.4f), new Rgba(200, 205, 212), 5.5f, HudFont.Title, 0.2f);
            Text3("STRIX", V(46, 385, 36.4f), new Rgba(200, 60, 50), 4, HudFont.MonoBold, 0.2f);
        }
        EndGroup();
        // Dissipador do chipset com "STRIX" (vermelho e prata)
        Group(V(216, 160, 7));
        Prism(new (float, float)[] { (182, 136), (252, 136), (252, 168), (232, 184), (182, 184) }, 2, 12, new Rgba(44, 47, 54), edge: new Rgba(120, 126, 136, 160), grad: 0.4f);
        if (Facing(V(216, 160, 12), Vector3.UnitZ))
        {
            Line3(V(186, 140, 12.3f), V(226, 180, 12.3f), new Rgba(200, 60, 50), 2.2f, 0.1f);
            Line3(V(194, 140, 12.3f), V(234, 180, 12.3f), new Rgba(170, 176, 186), 1.2f, 0.1f);
            Text3("STRIX", V(226, 152, 12.4f), new Rgba(210, 70, 60), 5, HudFont.Title, 0.2f);
        }
        EndGroup();
        // Dissipador do M.2 de baixo
        Group(V(98, 178, 5));
        Box(V(46, 170, 2), V(150, 186, 8), hs, edge: new Rgba(110, 116, 126, 150), grad: 0.35f);
        EndGroup();
        // Conectores de força: 24 pinos (borda da frente) e 8 pinos da CPU (canto de cima)
        Box(V(262, 298, 2), V(272, 354, 17), new Rgba(30, 31, 35), edge: new Rgba(80, 84, 92, 150));
        Box(V(30, 404, 2), V(44, 420, 14), new Rgba(30, 31, 35), edge: new Rgba(80, 84, 92, 150));

        // ----- SSD M.2 XPG GAMMIX S70 Blade (acima da placa de vídeo) -----
        Group(V(92, 257, 5));
        Box(V(52, 247, 2), V(132, 268, 7), new Rgba(46, 48, 54), "ssd", new Rgba(130, 136, 146, 170), grad: 0.4f);
        if (Facing(V(92, 257, 7), Vector3.UnitZ))
        {
            Line3(V(56, 250, 7.3f), V(70, 265, 7.3f), new Rgba(200, 60, 50), 1.6f, 0.1f);
            Text3("XPG GAMMIX S70", V(100, 257.5f, 7.4f), new Rgba(210, 214, 222), 3.6f, HudFont.MonoBold, 0.2f);
        }
        EndGroup();
        if (heat) Tag($"SSD {T(d.SsdT)}", V(92, 262, 8), ChassisScene.HeatColor(d.SsdT ?? 35), 2);
        if (heat && d.BoardT is float bt) Tag($"VRM {bt:0}°C", V(126, 418, 28), ChassisScene.HeatColor(bt), 1);

        // ----- Memórias: a 1ª com RGB em cima, a 2ª preta -----
        for (int k = 0; k < 2; k++)
        {
            float x = k == 0 ? 203.5f : 222.5f;
            Group(V(x + 3.5f, 338, 22));
            Box(V(x, 272, 2), V(x + 7, 404, 40), new Rgba(24, 26, 30), edge: new Rgba(80, 84, 92, 140), grad: 0.35f);
            if (k == 0)
            {
                for (int q = 0; q < 12; q++)
                {
                    var col = ChassisScene.RgbAt(q / 12f + _t * 0.3f);
                    Poly(new[] { V(x + 0.5f, 274 + q * 10.7f, 40.4f), V(x + 6.5f, 274 + q * 10.7f, 40.4f), V(x + 6.5f, 284 + q * 10.7f, 40.4f), V(x + 0.5f, 284 + q * 10.7f, 40.4f) }, col, 0.1f);
                    Line3(V(x + 7.2f, 275 + q * 10.7f, 36), V(x + 7.2f, 283 + q * 10.7f, 36), col, 2.2f, 0.12f);
                }
                Glow3(V(x + 3.5f, 338, 40), 70, ChassisScene.RgbAt(0.4f + _t * 0.3f).Alpha(0.16f), 0.2f, null, 1.6f);
            }
            else if (Facing(V(x + 7, 338, 21), Vector3.UnitX))
                Text3("DDR4", V(x + 7.3f, 338, 22), new Rgba(150, 156, 166), 3.2f, HudFont.MonoBold, 0.2f);
            EndGroup();
        }

        // ----- Placa de vídeo ASUS GTX 1050 Ti (na horizontal, ventoinhas para baixo) -----
        if (d.HasGpu)
        {
            Group(V(124, 216, 64));
            Box(V(0, 186, 6), V(3, 248, 122), new Rgba(150, 156, 166), edge: new Rgba(190, 196, 206, 160));    // suporte de metal na traseira
            Box(V(4, 232, 8), V(244, 237, 118), new Rgba(18, 20, 24), edge: new Rgba(60, 64, 72, 150), grad: 0.2f);   // PCB (lado de trás)
            var shroud = new Rgba(26, 27, 31);
            var gc = heat ? Rgba.Mix(shroud, ChassisScene.HeatColor(d.GpuT ?? 40), 0.3f) : shroud;
            Prism(new (float, float)[] { (4, 197), (220, 197), (244, 213), (244, 231), (4, 231) }, 10, 116, gc, "gpu", new Rgba(80, 84, 92, 170), 0.45f);
            if (Facing(V(124, 214, 116), Vector3.UnitZ))
            {
                // Aletas do dissipador aparecendo entre a placa e a capa
                for (float x = 14; x < 214; x += 4) Line3(V(x, 225, 116.4f), V(x, 231, 116.4f), new Rgba(70, 74, 82), 1, 0.1f);
                // Cortes em ângulo da capa
                Line3(V(150, 199, 116.4f), V(176, 222, 116.4f), new Rgba(70, 74, 82), 1.3f, 0.1f);
                Line3(V(176, 222, 116.4f), V(238, 222, 116.4f), new Rgba(70, 74, 82), 1.3f, 0.1f);
                Line3(V(6, 222, 116.4f), V(150, 222, 116.4f), (heat ? ChassisScene.HeatColor(d.GpuT ?? 40) : new Rgba(90, 96, 106)), 1.2f, 0.1f);
                Text3("GEFORCE GTX", V(48, 212, 116.5f), new Rgba(200, 205, 212), 4.4f, HudFont.MonoBold, 0.2f);
                Text3("ASUS", V(138, 210, 116.5f), white, 8.5f, HudFont.Title, 0.2f);
            }
            EndGroup();
            var tag = $"{d.GpuName}";
            if (heat) tag += $" · {T(d.GpuT)}";
            if (flow) tag += $" · {Rp(d.GpuRpm)}";
            Tag(tag, V(124, 195, 116), heat ? ChassisScene.HeatColor(d.GpuT ?? 40) : p.Orange, 2, below: true);
        }

        // ----- Cooler torre (DeepCool): aletas, tampa lateral com moldura RGB e ventoinha RGB na frente -----
        Group(V(149, 330, 71));
        var finCol = heat ? Rgba.Mix(new Rgba(70, 74, 82), ChassisScene.HeatColor(d.CpuT ?? 40), 0.35f) : new Rgba(70, 74, 82);
        Box(V(128, 300, 2), V(170, 340, 12), new Rgba(170, 160, 150), edge: new Rgba(200, 196, 190, 150));   // base
        Box(V(124, 255, 12), V(174, 405, 131), finCol, "cpu", new Rgba(110, 116, 126, 120), grad: 0.35f);
        foreach (var (fx, nx) in new[] { (124f, -1f), (174f, 1f) })
            if (Facing(V(fx, 330, 71), new Vector3(nx, 0, 0)))
                for (float y = 258; y < 404; y += 3) Line3(V(fx + nx * 0.3f, y, 14), V(fx + nx * 0.3f, y, 129), new Rgba(30, 32, 36, 200), 0.9f, 0.1f);
        if (Facing(V(149, 405, 71), Vector3.UnitY))
            for (int k = 0; k < 4; k++) Dot3(V(134 + k * 10, 405.4f, 40 + k * 18), 3, new Rgba(190, 120, 70), 0, 0.1f);   // pontas dos heatpipes
        if (Facing(V(149, 330, 132), Vector3.UnitZ))
        {
            // Tampa preta com a moldura RGB e a barra do meio (como nas fotos)
            Poly(RectZ(131.5f, 125, 256, 173, 404), new Rgba(12, 13, 16), 0.1f, new Rgba(50, 54, 62), 1, null, 0.4f);
            var corners = RoundRect(129, 260, 169, 400, 132, 5);
            for (int k = 0; k < corners.Length; k++)
            {
                var a = corners[k]; var b = corners[(k + 1) % corners.Length];
                var col = ChassisScene.RgbAt(k / (float)corners.Length + _t * 0.2f);
                Line3(a, b, col.Alpha(0.25f), 7, 0.2f);
                Line3(a, b, col, 2.4f, 0.25f);
                Line3(a, b, Rgba.Mix(col, white, 0.6f), 0.8f, 0.3f);
            }
            for (int s = 0; s < 2; s++)
            {
                float y0 = s == 0 ? 268 : 337, y1 = s == 0 ? 323 : 392;
                var col = ChassisScene.RgbAt((s == 0 ? 0.2f : 0.7f) + _t * 0.2f);
                Line3(V(152, y0, 132), V(152, y1, 132), col.Alpha(0.25f), 6, 0.2f);
                Line3(V(152, y0, 132), V(152, y1, 132), col, 2.2f, 0.25f);
            }
            Text3("DEEPCOOL", V(149, 330, 132.2f), white.Alpha(0.85f), 3.4f, HudFont.MonoBold, 0.3f);
            Glow3(V(149, 330, 132), 110, ChassisScene.RgbAt(_t * 0.2f + 0.4f).Alpha(0.14f), 0.35f, null, 2.2f);
        }
        EndGroup();
        Fan3(V(186.5f, 330, 71), Vector3.UnitX, 120, 25, _cpuAngle, FanKind.CoolerRgb, "cpu", p, 0.3f, _cpuRpm);
        if (heat || flow)
        {
            var tag = d.CpuName;
            if (heat) tag += $" · {T(d.CpuT)}";
            if (flow) tag += $" · {Rp(d.CpuRpm)}";
            Tag(tag, V(149, 405, 131), heat ? ChassisScene.HeatColor(d.CpuT ?? 40) : p.Sky, 3);
        }

        // ----- Fonte Powells PK-550 (sem tampa, ventoinha para baixo) -----
        Group(V(81, 46, 101));
        Box(V(6, 3, 26), V(156, 89, 176), new Rgba(20, 21, 24), "psu", new Rgba(70, 74, 82, 160), grad: 0.35f);
        if (Facing(V(81, 46, 176), Vector3.UnitZ))
        {
            // "W" listrado branco
            var wPts = new (float x, float y)[] { (12, 76), (21, 76), (27, 50), (33, 70), (39, 50), (45, 76), (54, 76), (43, 32), (36, 32), (33, 44), (30, 32), (23, 32) };
            Poly(wPts.Select(q => V(q.x, q.y, 176.4f)).ToArray(), white.Alpha(0.92f), 0.1f);
            for (int s = 0; s < 8; s++) Line3(V(10, 35 + s * 5.4f, 176.6f), V(56, 35 + s * 5.4f, 176.6f), new Rgba(20, 21, 24), 1.1f, 0.15f);
            Text3("PK-550", V(110, 62, 176.6f), white, 9.5f, HudFont.Title, 0.2f);
            Text3("POWELLS", V(110, 40, 176.6f), white, 8.5f, HudFont.Title, 0.2f);
            Poly(RectZ(176.5f, 140, 14, 154, 34), new Rgba(210, 214, 222, 200), 0.12f);   // etiqueta
        }
        EndGroup();

        // ----- HD 3,5" com um disco de 2,5" em cima (como no vídeo) -----
        Group(V(243, 18, 101));
        Box(V(170, 3, 50), V(317, 29, 152), new Rgba(52, 55, 60), "hdd", new Rgba(110, 116, 126, 170), grad: 0.45f);
        Box(V(204, 29, 72), V(304, 36, 142), new Rgba(22, 23, 27), edge: new Rgba(90, 94, 102, 160), grad: 0.3f);
        if (Facing(V(254, 36, 107), Vector3.UnitY))
        {
            Poly(RectY(36.4f, 222, 80, 292, 132), new Rgba(232, 234, 238), 0.1f);
            for (int k = 0; k < 10; k++) Line3(V(232 + k * 2.6f, 36.6f, 112), V(232 + k * 2.6f, 36.6f, 126), new Rgba(30, 30, 34), k % 3 == 0 ? 1.2f : 0.6f, 0.15f);
            Text3("HD 3,5\"", V(268, 36.7f, 98), new Rgba(30, 32, 36), 4.5f, HudFont.MonoBold, 0.2f);
        }
        EndGroup();

        // ----- Cabos (do jeito que aparecem nas fotos) -----
        var yellow = new Rgba(235, 190, 40); var blk = new Rgba(34, 35, 38); var red = new Rgba(210, 50, 40);
        for (int w = 0; w < 6; w++)
        {
            float o = w * 2.4f;
            Cable(w % 2 == 0 ? yellow : blk, 2.2f, V(150, 89, 128 + o), V(176, 104, 122 + o), V(222, 116 + o * 0.5f, 96), V(262, 124, 50), V(286, 150, 8));
        }
        Cable(blk, 7, V(272, 326, 10), V(282, 326, 14), V(298, 330, 4));                 // 24 pinos até o furo
        Cable(red, 2.4f, V(317, 16, 142), V(340, 32, 140), V(344, 120, 110), V(330, 190, 40), V(300, 206, 4));   // SATA
        Cable(yellow, 2, V(317, 22, 124), V(346, 60, 124), V(346, 130, 90), V(302, 220, 4));
        Cable(new Rgba(60, 120, 220), 1.6f, V(10, 292, 104), V(34, 270, 80), V(70, 252, 30), V(96, 250, 3));     // cabo da Delta (azul)
        Cable(blk, 1.6f, V(186, 270, 40), V(196, 262, 20), V(240, 262, 3));                                       // cabo da ventoinha do cooler
        Cable(blk, 5, V(37, 420, 10), V(30, 430, 6), V(16, 436, 2));                                               // 8 pinos da CPU
        Cable(red, 1.4f, V(262, 118, 4), V(300, 110, 10), V(380, 96, 30));                                         // painel frontal
    }

    // ---------- Ventoinhas do gabinete ----------

    (Vector3 c, Vector3 inward, float thick) FanPos(CaseFan f)
    {
        float th = f.Fixed ? 25 : 38;
        return f.Side switch
        {
            CaseSide.Frente => (V(CX - th / 2 - 1, (1 - f.Pos) * CY, CZ / 2), -Vector3.UnitX, th),
            CaseSide.Tras => (V(th / 2 + 1, (1 - f.Pos) * CY, CZ / 2), Vector3.UnitX, th),
            CaseSide.Fundo => (V(f.Pos * CX, th / 2 + 1, CZ / 2), Vector3.UnitY, th),
            _ => (V(f.Pos * CX, CY - th / 2 - 1, CZ / 2), -Vector3.UnitY, th),
        };
    }

    void DrawCaseFan(int i, FanFlow ff, ScenePalette p)
    {
        var f = ff.Fan;
        var (c0, inward, th) = FanPos(f);
        var axis = new Vector3(Math.Abs(inward.X), Math.Abs(inward.Y), Math.Abs(inward.Z));
        var color = f.Intake ? p.Sky : p.Lime;
        float rpm = i < _fanRpm.Length ? _fanRpm[i] : 1000;
        Fan3(c0, axis, Math.Min(f.SizeMm, 140), th, i < _fanAngle.Length ? _fanAngle[i] : 0, f.Fixed ? FanKind.HaloRgb : FanKind.Delta, "fan:" + i, p, i * 0.17f, rpm);
        // Luz do RGB batendo na chapa de trás
        if (f.Fixed) Glow3(V(c0.X, c0.Y, 1), 150, ChassisScene.RgbAt(i * 0.17f + _t * 0.22f + 0.25f).Alpha(0.13f), fixedZ: Back + 7.2f);

        var parts = new List<string> { f.Side switch { CaseSide.Frente => "FRENTE", CaseSide.Tras => f.Name.ToUpperInvariant(), CaseSide.Topo => "TOPO", _ => "FUNDO" } };
        if (On(CaseLayer.Fluxo)) parts.Add(ff.Rpm is float r ? $"{r:0} RPM" : f.Fixed ? "12 V" : "-- RPM");
        if (On(CaseLayer.Cfm)) parts.Add($"{ChassisScene.F(ff.Cfm, "0")} CFM");
        if (On(CaseLayer.Pressao) && !On(CaseLayer.Cfm)) parts.Add(f.Intake ? "entra" : "sai");
        if (Layers != CaseLayer.Termico && Layers != CaseLayer.Nenhuma)
            Tag(string.Join(" · ", parts), c0 - inward * (th / 2) + (f.Side == CaseSide.Topo ? V(0, 8, 0) : V(0, -f.SizeMm * 0.5f, 0)), color, f.Side == CaseSide.Topo ? 4 : 3);
    }

    // ---------- Caminhos do ar (mesmos do desenho 2D, agora com profundidade) ----------

    sealed class Path3
    {
        public float[] X = Array.Empty<float>(), Y = Array.Empty<float>(), Cum = Array.Empty<float>();
        public float Len, Cfm;
        public bool Leak;
        public int Slot;

        public (float x, float y, float tx, float ty) At(float s)
        {
            if (X.Length < 2) return (0, 0, 1, 0);
            s = Math.Clamp(s, 0, Len);
            int i = Array.BinarySearch(Cum, s);
            if (i < 0) i = ~i;
            i = Math.Clamp(i, 1, Cum.Length - 1);
            float seg = Cum[i] - Cum[i - 1];
            float t = seg > 0 ? (s - Cum[i - 1]) / seg : 0;
            float dx = X[i] - X[i - 1], dy = Y[i] - Y[i - 1], l = MathF.Max(0.001f, MathF.Sqrt(dx * dx + dy * dy));
            return (X[i - 1] + dx * t, Y[i - 1] + dy * t, dx / l, dy / l);
        }
    }

    Path3 MakePath(int slot, float cfm, bool leak, bool reverse, params (float u, float v)[] pts)
    {
        var ctl = pts.Select(q => (x: Math.Clamp(q.u, 0, 1) * CX, y: (1 - Math.Clamp(q.v, 0, 1)) * CY)).ToList();
        if (reverse) ctl.Reverse();
        var xs = new List<float>(); var ys = new List<float>();
        for (int i = 0; i < ctl.Count - 1; i++)
        {
            var p0 = ctl[Math.Max(0, i - 1)]; var p1 = ctl[i]; var p2 = ctl[i + 1]; var p3 = ctl[Math.Min(ctl.Count - 1, i + 2)];
            for (int k = 0; k < 10; k++)
            {
                float t = k / 10f, t2 = t * t, t3 = t2 * t;
                xs.Add(0.5f * (2 * p1.x + (-p0.x + p2.x) * t + (2 * p0.x - 5 * p1.x + 4 * p2.x - p3.x) * t2 + (-p0.x + 3 * p1.x - 3 * p2.x + p3.x) * t3));
                ys.Add(0.5f * (2 * p1.y + (-p0.y + p2.y) * t + (2 * p0.y - 5 * p1.y + 4 * p2.y - p3.y) * t2 + (-p0.y + 3 * p1.y - 3 * p2.y + p3.y) * t3));
            }
        }
        xs.Add(ctl[^1].x); ys.Add(ctl[^1].y);
        var cum = new float[xs.Count];
        for (int i = 1; i < xs.Count; i++) cum[i] = cum[i - 1] + MathF.Sqrt((xs[i] - xs[i - 1]) * (xs[i] - xs[i - 1]) + (ys[i] - ys[i - 1]) * (ys[i] - ys[i - 1]));
        return new Path3 { X = xs.ToArray(), Y = ys.ToArray(), Cum = cum, Len = cum[^1], Cfm = cfm, Leak = leak, Slot = slot };
    }

    static (float u, float v) Norm(CaseFan f) => f.Side switch
    {
        CaseSide.Frente => (1f, f.Pos), CaseSide.Tras => (0f, f.Pos), CaseSide.Fundo => (f.Pos, 1f), _ => (f.Pos, 0f),
    };

    List<Path3> BuildPaths(AirflowResult? air)
    {
        var list = new List<Path3>();
        if (air == null) return list;
        var fans = air.Fans;
        var intake = fans.FirstOrDefault(f => f.Fan.Intake);
        (float u, float v) inPos = intake != null ? Norm(intake.Fan) : (1f, 0.45f);
        int slot = 0;
        float inTotal = Math.Max(1, fans.Where(f => f.Fan.Intake).Sum(f => f.Cfm));
        float outTotal = Math.Max(1, fans.Where(f => !f.Fan.Intake).Sum(f => f.Cfm));
        foreach (var o in fans.Where(f => !f.Fan.Intake))
        {
            var e = Norm(o.Fan);
            float share = o.Cfm / outTotal * Math.Min(inTotal, outTotal);
            if (o.Fan.Side == CaseSide.Tras)
                list.Add(MakePath(slot++, share, false, false, inPos, (0.80f, 0.40f), (0.62f, 0.24f), (0.38f, 0.22f), (0.16f, e.v + 0.01f), e));
            else if (o.Fan.Side == CaseSide.Topo && e.u > 0.55f)
                list.Add(MakePath(slot++, share, false, false, inPos, (0.86f, inPos.v - 0.08f), (0.74f, 0.20f), e));
            else
                list.Add(MakePath(slot++, share, false, false, (inPos.u, inPos.v + 0.06f), (0.80f, 0.60f), (0.55f, 0.60f), (0.30f, 0.52f), (0.30f, 0.36f), (e.u, 0.14f), e));
        }
        if (Math.Abs(air.LeakCfm) >= 0.5f)
        {
            var G = ChassisScene.Gaps;
            bool rev = air.LeakCfm < 0;
            float l = Math.Abs(air.LeakCfm);
            var tops = fans.Where(f => !f.Fan.Intake && f.Fan.Side == CaseSide.Topo).Select(f => Norm(f.Fan)).OrderBy(q => q.u).ToList();
            var top1 = tops.Count > 0 ? tops[0] : (0.36f, 0f);
            var top2 = tops.Count > 0 ? tops[^1] : (0.67f, 0f);
            list.Add(MakePath(slot++, l * G[0].share, true, rev, (G[0].u, G[0].v), (0.10f, 0.60f), (0.14f, 0.40f), (0.24f, 0.38f), (0.32f, 0.20f), top1));
            list.Add(MakePath(slot++, l * G[1].share, true, rev, (G[1].u, G[1].v), (0.20f, 0.73f), (0.62f, 0.68f), (0.72f, 0.40f), top2));
            list.Add(MakePath(slot++, l * G[2].share, true, rev, (G[2].u, G[2].v), (0.86f, 0.10f), (0.76f, 0.10f), top2));
            list.Add(MakePath(slot++, l * G[3].share, true, rev, (G[3].u, G[3].v), (0.76f, 0.80f), (0.82f, 0.55f), (0.76f, 0.30f), top2));
        }
        foreach (var fp in list)
            if (fp.Slot < _speed.Length) _speed[fp.Slot] = 28 + fp.Cfm * 1.8f;
        return list;
    }

    // ---------- Camada: fluxo de ar (correntes 3D + pontinhos) ----------

    void DrawFlow(List<Path3> paths, AirflowResult? air, ScenePalette p)
    {
        float heat = air == null ? 0.5f : Math.Clamp((air.ExhaustC - air.AmbientC) / 6f, 0.3f, 1f);
        foreach (var fp in paths)
        {
            if (fp.Len < 10) continue;
            float ph = fp.Slot < _phase.Length ? _phase[fp.Slot] : 0;
            Rgba ColAt(float t) => fp.Leak ? p.Yellow : Rgba.Mix(p.Sky, p.Orange, MathF.Pow(t, 1.4f) * heat);
            float cfmK = Math.Clamp(fp.Cfm / 25f, 0.35f, 1.6f);
            // Correntes: tubos de ar girando em espiral (volume), com um brilho correndo por eles
            int strands = fp.Leak ? 2 : 4;
            for (int sIdx = 0; sIdx < strands; sIdx++)
            {
                float z0 = fp.Leak ? 70 + sIdx * 60 : 40 + sIdx * 40, rad = fp.Leak ? 6 : 10 + 6 * cfmK, ph0 = sIdx * 1.7f + fp.Slot;
                Vector3 Pos(float s)
                {
                    var (x, y, tx, ty) = fp.At(s);
                    float a = s * 0.025f + _t * 1.4f + ph0;
                    return V(x - ty * MathF.Cos(a) * rad, y + tx * MathF.Cos(a) * rad, z0 + MathF.Sin(a) * rad * 1.6f);
                }
                const float step = 14;
                Vector3 prev = Pos(0);
                for (float s = step; s <= fp.Len; s += step)
                {
                    var cur = Pos(s);
                    float t = s / fp.Len, fade = Math.Min(1, Math.Min(t, 1 - t) * 6);
                    var col = ColAt(t);
                    Line3(prev, cur, col.Alpha((fp.Leak ? 0.05f : 0.07f) * fade), fp.Leak ? 4 : 7 * cfmK);
                    Line3(prev, cur, col.Alpha((fp.Leak ? 0.18f : 0.28f) * fade), 1);
                    prev = cur;
                }
                // Cometas: trechos brilhantes andando com o ar
                float spacing = fp.Leak ? 160 : 110;
                float head0 = (ph * 1.1f + sIdx * spacing / strands) % spacing;
                for (float head = head0; head < fp.Len + 60; head += spacing)
                {
                    for (int q = 0; q < 6; q++)
                    {
                        float s1 = head - q * 9, s0 = s1 - 9;
                        if (s0 < 0 || s1 > fp.Len) continue;
                        float t = s1 / fp.Len, fade = Math.Min(1, Math.Min(t, 1 - t) * 6) * (1 - q / 6f);
                        Line3(Pos(s0), Pos(s1), ColAt(t).Alpha(0.85f * fade), (fp.Leak ? 1.6f : 2.4f) * (1 - q * 0.1f));
                    }
                }
            }
            // Pontinhos (nuvem) com desvio fixo em 3D
            float sp = fp.Leak ? 22 : 13;
            float off = ph % sp;
            for (float s = off; s < fp.Len; s += sp)
            {
                var (x, y, _, _) = fp.At(s);
                int id = (int)MathF.Round((ph - s) / sp) * 31 + fp.Slot * 7919;
                float j1 = ChassisScene.Hash(id), j2 = ChassisScene.Hash(id + 17), j3 = ChassisScene.Hash(id + 41);
                float spread = fp.Leak ? 10 : 14;
                var at = V(x + (j1 - 0.5f) * 2 * spread, y + (j2 - 0.5f) * 2 * spread, 25 + j3 * 160);
                float t = s / fp.Len, fade = Math.Min(1, Math.Min(t, 1 - t) * 8) * (fp.Leak ? 0.6f : 1f);
                Dot3(at, fp.Leak ? 1.8f : 2.3f, ColAt(t).Alpha(0.95f * fade), 0.18f);
            }
        }
    }

    CaseFluid EnsureFluid(AirflowResult air, ChassisData d)
    {
        _fluid ??= new CaseFluid(CellMm);
        float cpuW = d.CpuW ?? 0, gpuW = d.HasGpu ? d.GpuW ?? 0 : 0;
        _fluid.Configure(air, cpuW, gpuW, Math.Max(0, air.Watts - cpuW - gpuW), d.CpuRpm, d.GpuRpm, d.HasGpu);
        return _fluid;
    }

    // ---------- Camadas calculadas pela simulação ----------

    /// <summary>Cor da fumaça pela temperatura do ar: ciano (ar do quarto) → âmbar → laranja (quente). Sem roxo nem rosa.</summary>
    static readonly (float t, Rgba c)[] SmokeStops =
    {
        (0f, new Rgba(103, 232, 249)), (0.25f, new Rgba(125, 211, 252)), (0.5f, new Rgba(186, 230, 253)),
        (0.68f, new Rgba(253, 230, 138)), (0.84f, new Rgba(251, 146, 60)), (1f, new Rgba(239, 68, 68)),
    };
    static Rgba SmokeColor(float t, float amb)
    {
        float x = Math.Clamp((t - amb) / AirSpan, 0, 1);
        for (int i = 1; i < SmokeStops.Length; i++)
            if (x <= SmokeStops[i].t)
                return Rgba.Mix(SmokeStops[i - 1].c, SmokeStops[i].c, (x - SmokeStops[i - 1].t) / (SmokeStops[i].t - SmokeStops[i - 1].t));
        return SmokeStops[^1].c;
    }

    /// <summary>Arredonda uma linha (um passo de Chaikin): tira os "bicos" entre os pontos.</summary>
    static float[] Chaikin(float[] p)
    {
        int n = p.Length / 2;
        if (n < 3) return p;
        var o = new float[(2 * (n - 1)) * 2 + 4];
        int w = 0;
        o[w++] = p[0]; o[w++] = p[1];
        for (int i = 0; i < n - 1; i++)
        {
            float x0 = p[2 * i], y0 = p[2 * i + 1], x1 = p[2 * i + 2], y1 = p[2 * i + 3];
            o[w++] = 0.75f * x0 + 0.25f * x1; o[w++] = 0.75f * y0 + 0.25f * y1;
            o[w++] = 0.25f * x0 + 0.75f * x1; o[w++] = 0.25f * y0 + 0.75f * y1;
        }
        o[w++] = p[^2]; o[w++] = p[^1];
        return o;
    }

    void DrawFlowCfd(CaseFluid fl, ScenePalette p)
    {
        PrimeSmoke(fl);
        var white = new Rgba(255, 255, 255);
        float Fade(in Puff q)
        {
            float a = Math.Min(1, q.Age / 0.05f);
            if (q.Phase == 2) a *= Math.Clamp(1 - q.Out / 380, 0, 1);
            if (q.Phase == 1 && q.Age > PuffLife * 2) a *= Math.Clamp(1 - (q.Age - PuffLife * 2) / (PuffLife * 0.4f), 0, 1);
            if (q.Phase == 0) a *= Math.Clamp(q.Age / 0.25f, 0, 1);
            return a;
        }

        // 1) Névoa: cada lufada é uma mancha macia (dá o volume da fumaça)
        for (int i = 0; i < _puffs.Length; i++)
        {
            var q = _puffs[i];
            if (!q.Alive) continue;
            float a = Fade(q);
            if (a <= 0.01f) continue;
            var col = SmokeColor(q.Temp, fl.Ambient);
            float alpha = (q.Leak ? 0.03f : q.Phase == 1 ? 0.045f : q.Phase == 2 ? 0.17f : 0.05f) * a;
            float tone = 0.75f + 0.5f * ((i * 0.6180339f) % 1f);
            Glow3(q.Pos, q.Radius * (q.Phase == 2 ? 1.45f : 1.2f), col.Alpha(Math.Min(1, alpha * tone)), 0.15f);
        }

        // 2) Fios: as lufadas de um mesmo bico, em ordem de saída, ligadas numa linha macia
        //    (a "linha de emissão" do túnel de vento: mostra o caminho, as esteiras e os redemoinhos)
        var byNozzle = new List<int>[_nozzles.Count];
        for (int i = 0; i < _puffs.Length; i++)
        {
            if (!_puffs[i].Alive || _puffs[i].Nozzle >= _nozzles.Count) continue;
            (byNozzle[_puffs[i].Nozzle] ??= new List<int>()).Add(i);
        }
        var run = new List<int>();
        void Flush()
        {
            if (run.Count >= 2)
                for (int s0 = 0; s0 < run.Count - 1; s0 += 5)
                {
                    int s1 = Math.Min(run.Count - 1, s0 + 5);
                    var raw = new float[(s1 - s0 + 1) * 2];
                    for (int k = s0; k <= s1; k++) { var pr = Pr(_puffs[run[k]].Pos); raw[(k - s0) * 2] = pr.x; raw[(k - s0) * 2 + 1] = pr.y; }
                    var xy = Chaikin(raw);
                    var m = _puffs[run[(s0 + s1) / 2]];
                    float a = Fade(m);
                    if (a <= 0.02f) continue;
                    var col = SmokeColor(m.Temp, fl.Ambient);
                    float sc = Pr(m.Pos).s;
                    float wide = m.Radius * 1.5f * sc, mid = m.Radius * 0.55f * sc, core = Math.Max(0.5f, (m.Phase == 2 ? 1.1f : 0.8f) * sc / _k);
                    float k0 = m.Leak ? 0.5f : m.Phase == 1 ? 0.7f : 1f;
                    bool inside = m.Phase == 1;
                    Add(Cam(m.Pos).Z + 0.2f, c =>
                    {
                        c.StrokePolyline(xy, col.Alpha(0.05f * a * k0), wide);
                        c.StrokePolyline(xy, col.Alpha(0.13f * a * k0), mid);
                        if (!inside) c.StrokePolyline(xy, Rgba.Mix(col, white, 0.4f).Alpha(0.5f * a * k0), core);
                    });
                }
            run.Clear();
        }
        foreach (var list in byNozzle)
        {
            if (list == null) continue;
            list.RemoveAll(i => _puffs[i].Phase == 2);      // a nuvem que sai é só volume (sem fios)
            list.Sort((x, y) => _puffs[y].Seq.CompareTo(_puffs[x].Seq));
            for (int n = 0; n < list.Count; n++)
            {
                if (run.Count > 0)
                {
                    var prev = _puffs[run[^1]]; var cur = _puffs[list[n]];
                    // Quebra o fio onde faltam lufadas, onde ele "pula" (fresta → ventoinha) ou muda de fase
                    float gap = prev.Phase == 0 ? 12 + 2.2f * prev.Radius : 9 + 1.1f * prev.Radius;
                    if (prev.Seq - cur.Seq > 2 || prev.Phase != cur.Phase || Vector3.Distance(prev.Pos, cur.Pos) > gap) Flush();
                }
                run.Add(list[n]);
            }
            Flush();
        }

        // Redemoinhos (vórtices): anel fino girando em volta do eixo de rotação do ar
        int vi = 0;
        foreach (var (at, axis, strength) in _vortices)
        {
            var (u, v) = Basis(axis);
            float R = 13 + Math.Min(10, strength / 8);
            float ph = _t * Math.Clamp(strength / 25f, 0.6f, 3f);
            var arc = new List<Vector3>();
            for (int k = 0; k <= 16; k++) { float ang = ph + k / 16f * MathF.PI * 1.5f; arc.Add(at + (u * MathF.Cos(ang) + v * MathF.Sin(ang)) * R); }
            var xy = new float[arc.Count * 2];
            for (int k = 0; k < arc.Count; k++) { var pr = Pr(arc[k]); xy[2 * k] = pr.x; xy[2 * k + 1] = pr.y; }
            var end = Pr(arc[^1]); var pre = Pr(arc[^2]);
            float dx = end.x - pre.x, dy = end.y - pre.y, l = MathF.Max(0.01f, MathF.Sqrt(dx * dx + dy * dy)); dx /= l; dy /= l;
            float sz = 3.4f * end.s / _k;
            var col = new Rgba(226, 244, 255);
            float alpha = vi == 0 ? 0.75f : 0.5f;
            Add(Cam(at).Z + 0.5f, c =>
            {
                c.StrokePolyline(xy, col.Alpha(alpha), 1.2f);
                c.FillPolygon(new[] { end.x + dx * sz, end.y + dy * sz, end.x - dy * sz * 0.6f, end.y + dx * sz * 0.6f, end.x + dy * sz * 0.6f, end.y - dx * sz * 0.6f }, col.Alpha(alpha));
            });
            vi++;
        }
    }

    /// <summary>Cor do ar: escala do ambiente até ambiente + 10 °C (o ar esquenta pouco; as peças têm a escala delas).</summary>
    static Rgba AirColor(float t, float amb) => ChassisScene.HeatColor(22 + Math.Clamp((t - amb) / AirSpan, 0, 1) * 63);
    const float AirSpan = 10;

    /// <summary>
    /// Campo (uma média por coluna da bandeja ao vidro) pintado na bandeja, liso: cada célula da grade vira 3×3
    /// pedacinhos com interpolação bilinear (sem "quadriculado").
    /// </summary>
    void PaintTray(CaseFluid fl, Func<int, int, float?> column, Func<float, Rgba> color, float baseZ)
    {
        int nx = fl.NX, ny = fl.NY;
        var f = new float[nx, ny]; var has = new bool[nx, ny];
        for (int j = 0; j < ny; j++) for (int i = 0; i < nx; i++) if (column(i, j) is float v) { f[i, j] = v; has[i, j] = true; }
        // Colunas tampadas por peça: pega a média das vizinhas
        for (int pass = 0; pass < 3; pass++)
            for (int j = 0; j < ny; j++) for (int i = 0; i < nx; i++)
            {
                if (has[i, j]) continue;
                float sum = 0; int n = 0;
                for (int dj = -1; dj <= 1; dj++) for (int di = -1; di <= 1; di++)
                {
                    int ii = i + di, jj = j + dj;
                    if (ii >= 0 && jj >= 0 && ii < nx && jj < ny && has[ii, jj]) { sum += f[ii, jj]; n++; }
                }
                if (n > 0) { f[i, j] = sum / n; has[i, j] = true; }
            }
        float At(float x, float y)
        {
            x = Math.Clamp(x, 0, nx - 1.001f); y = Math.Clamp(y, 0, ny - 1.001f);
            int i = (int)x, j = (int)y; float fx = x - i, fy = y - j;
            return (f[i, j] * (1 - fx) + f[i + 1, j] * fx) * (1 - fy) + (f[i, j + 1] * (1 - fx) + f[i + 1, j + 1] * fx) * fy;
        }
        // Manchas suaves sobrepostas (sem emendas nem quadriculado): cada uma com a cor do campo naquele ponto
        const int sub = 2;
        float hx = fl.HX / sub, hy = fl.HY / sub;
        int k = 0;
        for (int j = 0; j < ny * sub; j++)
            for (int i = 0; i < nx * sub; i++)
            {
                float v = At((i + 0.5f) / sub - 0.5f, (j + 0.5f) / sub - 0.5f);
                Glow3(V((i + 0.5f) * hx, (j + 0.5f) * hy, 3), Math.Max(hx, hy) * 1.9f, color(v), fixedZ: baseZ + k++ * 0.00001f);
            }
    }

    void DrawHeatCfd(CaseFluid fl, ScenePalette p)
    {
        PaintTray(fl, (i, j) =>
        {
            float sum = 0, mx = 0; int cnt = 0;
            for (int k = 0; k < fl.NZ; k++) if (!fl.IsSolid(i, j, k)) { float t = fl.TempAt(i, j, k); sum += t; cnt++; mx = Math.Max(mx, t); }
            return cnt == 0 ? null : sum / cnt * 0.6f + mx * 0.4f;
        }, t => AirColor(t, fl.Ambient).Alpha(0.36f), Back + 8);
        // Ar quente em volume: névoa nas células bem acima do ambiente
        for (int k = 0; k < fl.NZ; k += 2)
            for (int j = 0; j < fl.NY; j++)
                for (int i = (j + k / 2) % 2; i < fl.NX; i += 2)
                {
                    if (fl.IsSolid(i, j, k)) continue;
                    float t = fl.TempAt(i, j, k), dT = t - fl.Ambient;
                    if (dT < 1.5f) continue;
                    var at = V((i + 0.5f) * fl.HX, (j + 0.5f) * fl.HY, (k + 0.5f) * fl.HZ);
                    Glow3(at, fl.HX * 1.6f, AirColor(t, fl.Ambient).Alpha(Math.Clamp(dT / AirSpan, 0.15f, 0.55f) * 0.5f), 0.2f);
                }
    }

    static Rgba PressureColor(float pa)
    {
        // Sem roxo nem rosa: azul (negativa) → verde-azulado (zero) → verde/amarelo (positiva)
        float x = Math.Clamp(pa / 10f, -1, 1);
        var neg = new Rgba(37, 99, 235); var mid = new Rgba(45, 212, 191); var pos = new Rgba(250, 204, 21);
        return x < 0 ? Rgba.Mix(mid, neg, -x) : Rgba.Mix(mid, pos, x);
    }

    void DrawPressureCfd(CaseFluid fl, ScenePalette p)
    {
        fl.RefreshPressureMean();
        float alpha = On(CaseLayer.Termico) ? 0.18f : 0.34f;
        PaintTray(fl, (i, j) =>
        {
            float sum = 0; int cnt = 0;
            for (int k = 0; k < fl.NZ; k++) if (!fl.IsSolid(i, j, k)) { sum += fl.PressureAt(i, j, k); cnt++; }
            return cnt == 0 ? null : sum / cnt;
        }, pa => PressureColor(pa).Alpha(alpha), Back + 9);
    }

    // ---------- Camada: mapa térmico ----------

    void DrawHeat(ChassisData d, AirflowResult? air, ScenePalette p)
    {
        // Calor na bandeja (atrás de tudo) + ar quente subindo da CPU e da GPU
        const float cell = 20;
        int n = 0;
        for (float y = 0; y < CY; y += cell)
            for (float x = 0; x < CX; x += cell)
            {
                float u = (x + cell / 2) / CX, v = 1 - (y + cell / 2) / CY;
                float temp = ChassisScene.FieldAt(u, v, d, air);
                float shimmer = 0.5f + 0.5f * MathF.Sin(_t * 1.6f + x * 0.03f + y * 0.04f);
                var col = ChassisScene.HeatColor(temp).Alpha(0.42f + 0.12f * shimmer);
                Poly(new[] { V(x + 1, y + 1, 3), V(x + cell - 1, y + 1, 3), V(x + cell - 1, y + cell - 1, 3), V(x + 1, y + cell - 1, 3) }, col, fixedZ: Back + 8 + n++ * 0.0001f);
            }
        // Ar quente subindo
        foreach (var (src, temp) in new[] { (V(134, 396, 70), d.CpuT), (V(136, 236, 60), d.HasGpu ? d.GpuT : null) })
        {
            if (temp is not float tv) continue;
            for (int k = 0; k < 10; k++)
            {
                float tt = (_t * 0.3f + k / 10f) % 1f;
                float ox = (ChassisScene.Hash(k * 13) - 0.5f) * 70, oz = (ChassisScene.Hash(k * 29) - 0.5f) * 90;
                var at = src + V(ox + MathF.Sin(_t * 2 + k) * 4, tt * 60, oz);
                Dot3(at, 2.6f, ChassisScene.HeatColor(tv).Alpha(0.8f * (1 - tt)), 0.25f);
            }
        }
    }

    // ---------- Camada: pressão ----------

    void DrawPressure(List<Path3> paths, AirflowResult air, ScenePalette p)
    {
        bool inward = air.LeakCfm > 0;
        var color = inward ? p.Yellow : p.Lime;
        if (Math.Abs(air.LeakCfm) >= 0.5f)
            foreach (var g in ChassisScene.Gaps)
            {
                var at = V(g.u * CX, (1 - g.v) * CY, CZ / 2);
                var n = new Vector3(g.nx, -g.ny, 0);
                var along = Vector3.UnitZ;
                Line3(at - along * 60 + n, at + along * 60 + n, color.Alpha(0.25f), 7, 2);
                Line3(at - along * 60 + n, at + along * 60 + n, color, 2.4f, 2.1f);
                float cfm = Math.Abs(air.LeakCfm) * g.share;
                float s = Math.Clamp(cfm / 10f, 0.5f, 1.6f);
                for (int z = -1; z <= 1; z++)
                    for (int k = 0; k < 2; k++)
                    {
                        float tt = (_t * (0.5f + s * 0.4f) + k * 0.5f) % 1f;
                        float dist = inward ? -30 + tt * 60 : 30 - tt * 60;
                        var tip = at + n * dist + along * (z * 40);
                        var dir = inward ? n : -n;
                        var side = Vector3.Cross(dir, along) * (7 * s);
                        float alpha = (1 - MathF.Abs(tt - 0.5f) * 1.6f) * 0.9f;
                        Line3(tip - dir * 8 * s + side, tip, color.Alpha(alpha), 1.6f, 2);
                        Line3(tip - dir * 8 * s - side, tip, color.Alpha(alpha), 1.6f, 2);
                    }
                if (!On(CaseLayer.Cfm)) Tag(g.name, at + n * 18 + V(0, 0, 0), color, 1);
            }
        // Poeira entrando pelas frestas e pelas entradas sem filtro
        if (inward)
            foreach (var fp in paths.Where(q => q.Leak))
            {
                float off = fp.Slot < _phase.Length ? _phase[fp.Slot] * 0.6f % 18 : 0;
                for (float s = off; s < fp.Len * 0.7f; s += 18)
                {
                    var (x, y, _, _) = fp.At(s);
                    float j = MathF.Sin(s * 0.7f + _t * 3) * 3;
                    Dot3(V(x + j, y - j, 40 + ChassisScene.Hash((int)s) * 120), 1.8f, p.Yellow.Alpha(0.9f * (1 - s / (fp.Len * 0.7f))));
                }
            }
        foreach (var ff in air.Fans.Where(f => f.Fan.Intake && f.Cfm > 1))
        {
            var (c0, inw, th) = FanPos(ff.Fan);
            var (u, v) = Basis(inw);
            for (int k = 0; k < 10; k++)
            {
                float tt = (_t * 0.45f + k / 10f) % 1f;
                float a = ChassisScene.Hash(k * 7) * MathF.Tau, r = ChassisScene.Hash(k * 11) * 50;
                float dist = ff.Fan.Filter ? -60 + Math.Min(tt * 1.6f, 1) * 50 : -60 + tt * 160;
                var at = c0 + inw * (dist - th / 2) + (u * MathF.Cos(a) + v * MathF.Sin(a)) * r;
                float alpha = ff.Fan.Filter && tt > 0.62f ? Math.Max(0, 0.9f - (tt - 0.62f) * 2.4f) : 0.9f * (1 - tt * 0.6f);
                Dot3(at, 1.8f, p.Yellow.Alpha(alpha));
            }
        }
    }

    // ---------- Camada: CFM ----------

    void DrawCfm(AirflowResult air, ScenePalette p)
    {
        // Colunas de ar: anéis andando no sentido do ar, mais rápidos com mais CFM
        for (int i = 0; i < air.Fans.Count; i++)
        {
            var ff = air.Fans[i];
            if (ff.Cfm < 0.5f) continue;
            var (c0, inw, th) = FanPos(ff.Fan);
            var dir = ff.Fan.Intake ? inw : -inw;
            var color = ff.Fan.Intake ? p.Sky : p.Lime;
            float r = Math.Min(ff.Fan.SizeMm, 140) * 0.42f, sp = 0.35f + ff.Cfm / 80f;
            for (int k = 0; k < 4; k++)
            {
                float tt = (_t * sp + k / 4f) % 1f;
                var at = c0 + dir * (-50 + tt * 120);
                float alpha = (1 - MathF.Abs(tt - 0.5f) * 1.8f) * 0.8f;
                if (alpha <= 0.02f) continue;
                Ring3(at, inw, r * (0.85f + 0.25f * tt), _ => color.Alpha(alpha), 1.6f + ff.Cfm / 40f, 20, 0.5f);
            }
        }
        if (Math.Abs(air.LeakCfm) >= 0.5f)
            foreach (var g in ChassisScene.Gaps)
            {
                var at = V(g.u * CX, (1 - g.v) * CY, CZ / 2);
                float cfm = Math.Abs(air.LeakCfm) * g.share;
                Tag($"{g.name} {ChassisScene.F(cfm, "0")} CFM", at + new Vector3(g.nx, -g.ny, 0) * 18, air.LeakCfm > 0 ? p.Yellow : p.Lime, 1);
            }
    }

    // ---------- Etiquetas (sem sobrepor) ----------

    readonly List<(string text, Vector3 at, Rgba color, int prio, bool below)> _tags = new();
    void Tag(string text, Vector3 at, Rgba color, int prio, bool below = false) => _tags.Add((text, at, color, prio, below));

    void PlaceTags(IHudCanvas c, ScenePalette p, float maxY)
    {
        var placed = new List<(float x, float y, float w, float h)>();
        int hud = (On(CaseLayer.Pressao) ? 1 : 0) + (On(CaseLayer.Cfm) ? 1 : 0) + (On(CaseLayer.Termico) ? 1 : 0);
        if (hud > 0) placed.Add((0, 0, 150, 8 + Math.Min(2, hud) * 34));
        int maxTags = Layers == CaseLayer.Fluxo || Layers == CaseLayer.Nenhuma ? 6 : 7;
        foreach (var (text, at, color, _, below) in _tags.OrderByDescending(t => t.prio).Take(maxTags))
        {
            var q = Pr(at);
            const float size = 6.2f;
            float w = text.Length * size * 0.62f + 8, h = size + 6;
            float x = Math.Clamp(q.x - w / 2, 2, W - w - 2), y0 = below ? q.y + 3 : q.y - h - 3;
            float y = y0;
            for (int tryN = 0; tryN < 7; tryN++)
            {
                float cand = y0 + (tryN % 2 == 1 ? 1 : -1) * ((tryN + 1) / 2) * (h + 2);
                cand = Math.Clamp(cand, 2, maxY - h);
                if (!placed.Any(r => x < r.x + r.w + 2 && x + w + 2 > r.x && cand < r.y + r.h + 1 && cand + h + 1 > r.y)) { y = cand; break; }
                y = cand;
            }
            placed.Add((x, y, w, h));
            if (MathF.Abs(y - y0) > 2) c.Line(q.x, q.y, Math.Clamp(q.x, x + 4, x + w - 4), y + (y > q.y ? 0 : h), color.Alpha(0.5f), 1);
            ChassisScene.Tag(c, text, x, y, color, p, -1, size);
        }
    }

    // ---------- Números no canto (um por camada) ----------

    void DrawHud(IHudCanvas c, AirflowResult? air, ScenePalette p)
    {
        if (air == null) return;
        float y = 8;
        int shown = 0;
        void Block(string big, string small, Rgba col)
        {
            if (shown++ >= 2) return;
            c.Text(big, 8, y, 120, 18, col, 15, HudFont.Title, -1);
            c.Text(small, 8, y + 17, 140, 11, p.SubText, 7.5f, HudFont.MonoBold, -1);
            y += 34;
        }
        var pColor = air.PressurePa < -0.4f ? p.Sky : air.PressurePa > 0.4f ? p.Lime : p.Teal;
        if (On(CaseLayer.Pressao)) Block($"{ChassisScene.F(air.PressurePa, "+0.0;-0.0;0.0")} Pa", $"PRESSÃO {air.Kind}", pColor);
        if (On(CaseLayer.Cfm)) Block($"{ChassisScene.F(air.ThroughCfm, "0")} CFM", $"{ChassisScene.F(air.AirChangesPerMin, "0")} TROCAS DE AR/MIN", p.Teal);
        float inC = _fluid is { Ready: true } f0 && Physics ? f0.InteriorC : air.InteriorC;
        if (On(CaseLayer.Termico)) Block($"≈{ChassisScene.F(inC, "0.0")}°C", "AR DENTRO DO GABINETE", ChassisScene.HeatColor(inC + 15));
    }

    // ---------- Rodapé (uma parte por camada ligada) ----------

    void DrawFooter(IHudCanvas c, float y, ChassisData d, AirflowResult? air, ScenePalette p)
    {
        float x = 6, w = W - 12;
        y += 4;
        if (air == null) { c.Text("Aguardando leituras…", x, y, w, 14, p.SubText, 10, HudFont.Mono, 0); return; }
        float enters = air.InFansCfm + Math.Max(0, air.LeakCfm), exits = air.OutFansCfm + Math.Max(0, -air.LeakCfm);
        var pColor = air.PressurePa < -0.4f ? p.Sky : air.PressurePa > 0.4f ? p.Lime : p.Teal;
        c.Text($"ENTRA {ChassisScene.F(enters, "0")} CFM · SAI {ChassisScene.F(exits, "0")} CFM · PRESSÃO {air.Kind}", x, y, w, 14, pColor, 9.5f, HudFont.MonoBold, 0);
        y += 20;
        if (Layers == CaseLayer.Nenhuma)
            c.Text("Ligue as camadas: fluxo de ar, mapa térmico, pressão e CFM", x, y, w, 12, p.SubText, 8, HudFont.Body, 0);
        if (On(CaseLayer.Fluxo))
        {
            bool cfd = _fluid is { Ready: true } && Physics;
            if (cfd)
            {
                // Escala da fumaça: cor = temperatura do ar
                float bx = x + 34, bw = w - 76;
                int n = 48;
                for (int i = 0; i < n; i++) c.FillRect(bx + bw * i / n, y + 1, bw / n + 0.6f, 6, SmokeColor(air.AmbientC + AirSpan * i / (n - 1), air.AmbientC));
                c.StrokeRound(bx, y + 1, bw, 6, 2, p.Border, 1);
                c.Text($"{ChassisScene.F(air.AmbientC, "0")}°C", x, y - 2, 32, 12, p.SubText, 7.5f, HudFont.Mono, 1);
                c.Text($"{ChassisScene.F(air.AmbientC + AirSpan, "0")}°C", bx + bw + 3, y - 2, 36, 12, p.SubText, 7.5f, HudFont.Mono, -1);
                c.Text("fumaça = ar (cor = temperatura) · ↻ redemoinho · câmera lenta 10×", x, y + 8, w, 11, p.SubText, 7.2f, HudFont.Body, 0);
                y += 22;
            }
            else
            {
                float cx = x + 8;
                foreach (var (label, col) in new[] { ("ar frio entrando", p.Sky), ("ar quente saindo", p.Orange), ("frestas (sem filtro)", p.Yellow) })
                {
                    c.FillCircle(cx + 3, y + 6, 2.8f, col);
                    c.Text(label, cx + 9, y, 110, 12, col, 8, HudFont.Mono, -1);
                    cx += label.Length * 5.2f + 22;
                }
                y += 14;
            }
        }
        if (On(CaseLayer.Termico))
        {
            float bx = x + 20, bw = w - 40;
            int n = 60;
            bool cfd = _fluid is { Ready: true } && Physics;
            for (int i = 0; i < n; i++) c.FillRect(bx + bw * i / n, y, bw / n + 0.6f, 8, ChassisScene.HeatColor(22 + 63f * i / (n - 1)));
            c.StrokeRound(bx, y, bw, 8, 2, p.Border, 1);
            if (cfd)
                for (int q = 0; q <= 4; q++)
                {
                    float tx = bx + bw * q / 4f;
                    c.Text($"{ChassisScene.F(air.AmbientC + AirSpan * q / 4f, "0")}°", tx - 15, y + 9, 30, 11, p.SubText, 8, HudFont.Mono, 0);
                }
            else
                foreach (var tv in new[] { 25, 40, 55, 70, 85 })
                {
                    float tx = bx + bw * (tv - 22) / 63f;
                    c.Text($"{tv}°", tx - 15, y + 9, 30, 11, p.SubText, 8, HudFont.Mono, 0);
                }
            if (cfd) c.Text("temperatura do ar", bx, y + 19, bw, 10, p.SubText, 7.5f, HudFont.Body, -1);
            string sim = _fluid is { Ready: true } f1 && Physics ? $"simulação: ar sai a ≈{ChassisScene.F(f1.ExhaustC, "0.0")}°C · " : "";
            c.Text($"{sim}balanço de energia: ≈{ChassisScene.F(air.ExhaustC, "0.0")}°C", bx, y + 19, bw, 10, p.SubText, 7.5f, HudFont.Body, 1);
            y += 30;
        }
        if (On(CaseLayer.Pressao))
        {
            float bx = x + 34, bw = w - 68;
            c.FillRound(bx, y + 4, bw / 2, 8, 3, p.Sky.Alpha(0.25f));
            c.FillRound(bx + bw / 2, y + 4, bw / 2, 8, 3, p.Lime.Alpha(0.25f));
            c.Line(bx + bw / 2, y + 1, bx + bw / 2, y + 15, p.SubText, 1);
            float g = float.IsNaN(_gauge) ? air.PressurePa : _gauge;
            float mx = bx + bw / 2 + Math.Clamp(g / 10f, -1, 1) * bw / 2;
            c.FillPolygon(new[] { mx, y + 12, mx - 5, y, mx + 5, y }, pColor);
            c.FillCircle(mx, y + 8, 3.5f, pColor);
            c.Text("−10 Pa", x, y + 2, 32, 12, p.Sky, 8, HudFont.Mono, 1);
            c.Text("+10 Pa", bx + bw + 2, y + 2, 34, 12, p.Lime, 8, HudFont.Mono, -1);
            if (air.Tip != null) c.Text(air.Tip, x, y + 17, w, 30, p.Text, 8, HudFont.Body, 0, wrap: true);
            y += 50;
        }
        if (On(CaseLayer.Cfm))
        {
            float max = Math.Max(1, Math.Max(enters, exits));
            float lx = x + 44, lw = w - 50;
            void Bar(float by, string label, List<(float v, Rgba col, string name)> segs)
            {
                c.Text(label, x, by - 1, 42, 12, p.SubText, 9, HudFont.MonoBold, -1);
                c.FillRound(lx, by, lw, 10, 3, p.Border.Alpha(0.5f));
                float sx = lx;
                foreach (var (v, col, name) in segs)
                {
                    if (v < 0.5f) continue;
                    float sw = lw * v / max;
                    c.FillRect(sx, by, Math.Max(1, sw - 1), 10, col.Alpha(0.85f));
                    if (sw > 44) c.Text($"{name} {ChassisScene.F(v, "0")}", sx + 2, by - 1, sw - 4, 12, p.Surface2, 8, HudFont.MonoBold, 0);
                    sx += sw;
                }
            }
            var ins = air.Fans.Where(f => f.Fan.Intake).Select(f => (f.Cfm, f.Fan.Filter ? p.Sky : p.Teal, f.Fan.Filter ? "filtro" : "entrada")).ToList();
            if (air.LeakCfm > 0) ins.Add((air.LeakCfm, p.Yellow, "frestas"));
            var outs = air.Fans.Where(f => !f.Fan.Intake).Select((f, i) => (f.Cfm, i % 2 == 0 ? p.Lime : p.Teal, f.Fan.Side == CaseSide.Topo ? "topo" : f.Fan.Name.ToLowerInvariant())).ToList();
            if (air.LeakCfm < 0) outs.Add((-air.LeakCfm, p.Yellow, "frestas"));
            Bar(y + 2, "ENTRA", ins);
            Bar(y + 18, "SAI", outs);
        }
    }
}
