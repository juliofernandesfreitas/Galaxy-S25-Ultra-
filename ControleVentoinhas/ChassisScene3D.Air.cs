using System.Diagnostics;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace ControleVentoinhas;

// Arquivo compartilhado com o aplicativo do celular. Sem WinForms nem MAUI.

/// <summary>Como o ar aparece no gabinete 3D.</summary>
public enum AirStyle { Fumaca, Feixes, Fios, QuenteFrio }

// O ar (fumaça e os outros estilos), o ar quente e os mapas da bandeja: tudo vira imagem pelo AirRaster,
// numa linha separada enquanto a tela desenha as peças.
public sealed partial class ChassisScene3D
{
    public static readonly (AirStyle Style, string Name, string Short, string Hint)[] StyleInfo =
    {
        (AirStyle.Fumaca, "Fumaça", "Fumaça", "fumaça de túnel de vento; cor = temperatura do ar"),
        (AirStyle.Feixes, "Feixes de luz", "Feixes", "feixes de luz branca seguindo o ar"),
        (AirStyle.Fios, "Fios de corrente", "Fios", "linhas de corrente; os pontos brilhantes andam com o ar"),
        (AirStyle.QuenteFrio, "Quente e frio", "Quente/frio", "rastros: azul = ar frio entrando, laranja = ar quente"),
    };

    /// <summary>Estilo do ar (vale para a camada Fluxo de ar).</summary>
    public AirStyle Style { get; set; } = AirStyle.Fumaca;
    /// <summary>Resolução do "filme" do ar em relação à tela (1 = igual; 0,4 = 40%, mais leve). Fumaça é macia, não precisa de 100%.</summary>
    public float AirResolution { get; set; } = 1;
    /// <summary>Linhas (threads) para montar a imagem do ar.</summary>
    public int AirThreads { get; set; } = 1;
    /// <summary>Teto da resolução do ar (pixels por unidade da cena): em tela enorme não precisa de mais.</summary>
    public float MaxAirScale { get; set; } = 2.6f;
    /// <summary>
    /// Resolução dos mapas da bandeja (térmico e pressão) em relação à do ar. São lisos: no celular 40% basta
    /// (a placa de vídeo amplia de graça); no PC 1 (ampliar imagem no GDI+ custa mais que pintar na resolução certa).
    /// </summary>
    public float TrayResolution { get; set; } = 0.4f;

    readonly struct CamView
    {
        public readonly float Cyw, Syw, Cp, Sp, K, Ox, Oy;
        public CamView(float cyw, float syw, float cp, float sp, float k, float ox, float oy) { Cyw = cyw; Syw = syw; Cp = cp; Sp = sp; K = k; Ox = ox; Oy = oy; }

        public bool Same(in CamView o) => Cyw == o.Cyw && Syw == o.Syw && Cp == o.Cp && Sp == o.Sp && K == o.K && Ox == o.Ox && Oy == o.Oy;

        /// <summary>Ponto na tela (unidades da cena), w = 1/(distância) para a profundidade, s = escala do ponto (perspectiva × k).</summary>
        public bool P(Vector3 p, out float x, out float y, out float w, out float s)
        {
            float dx = p.X - Center.X, dy = p.Y - Center.Y, dz = p.Z - Center.Z;
            float x1 = dx * Cyw - dz * Syw, z1 = dx * Syw + dz * Cyw;
            float cy = dy * Cp - z1 * Sp, cz = dy * Sp + z1 * Cp;
            float den = Dist - cz;
            if (den < 60) { x = y = w = s = 0; return false; }
            w = 1 / den;
            float sc = Dist * w;
            x = Ox + K * x1 * sc; y = Oy - K * cy * sc; s = sc * K;
            return true;
        }
    }

    CamView CurrentCam => new(_cyw, _syw, _cp, _sp, _k, _ox, _oy);

    // Mapas da bandeja: só são refeitos quando a câmera, o tamanho ou as camadas mudam, ou no máximo 10 vezes
    // por segundo com o campo novo (o calor e a pressão mudam devagar)
    CamView _trayCam;
    object? _traySnap;
    float _trayT = -1, _trayH, _trayScale;
    CaseLayer _trayLayers;

    // ---------- Trabalho do quadro (roda numa linha separada) ----------
    // A tela monta a lista das peças (e guarda a profundidade das opacas), solta este trabalho e desenha.
    // O ar e os mapas da bandeja ficam prontos para o quadro seguinte (duas imagens de cada, em rodízio: uma
    // desenhando, outra sendo montada), então a tela nunca espera por eles: o ar aparece com um quadro de atraso
    // (8 ms a 120 Hz), o que não se vê. O próximo quadro só espera se este trabalho demorar mais que um quadro.
    readonly AirRaster _raster = new();

    /// <summary>Placa de vídeo para montar o ar (opcional; null = processador).</summary>
    public IAirGpu? AirGpu { get => _raster.Gpu; set => _raster.Gpu = value; }
    // O ar sai com um quadro de atraso: enquanto um quadro mostra uma imagem, a outra linha monta a seguinte
    readonly AirImage[] _air = { new(), new() };
    int _airLast = -1;           // imagem do ar pronta (−1 = nenhuma)
    int _airShow = -1;           // a que este quadro desenha
    int _jobAirIdx;
    readonly AirImage[] _tray = { new(), new() };
    int _trayLast = -1;          // mapa pronto para desenhar (−1 = nenhum)
    Snap? _jobSnap;
    CamView _jobCam;
    float _jobAhead, _jobT, _jobScale, _jobH;
    AirStyle _jobStyle;
    CaseLayer _jobLayers;
    bool _jobAir, _jobPremul, _jobSwap;
    int _jobTray = -1;
    readonly ManualResetEventSlim _jobDone = new(true);
    Thread? _jobThread;
    readonly AutoResetEvent _jobGo = new(false);
    volatile bool _stopJob;
    /// <summary>Tempo do último "filme" do ar (ms), para medir.</summary>
    public double AirMs { get; private set; }

    void StartAirJob()
    {
        _jobDone.Reset();
        if (Synchronous) { RunAirJob(); return; }
        if (_jobThread == null)
        {
            _stopJob = false;
            _jobThread = new Thread(() =>
            {
                while (true)
                {
                    _jobGo.WaitOne();
                    if (_stopJob) { try { _raster.Gpu?.Release(); } catch { } return; }
                    RunAirJob();
                }
            }) { IsBackground = true, Name = "Gabinete 3D (imagem do ar)" };
            _jobThread.Start();
        }
        _jobGo.Set();
    }

    void StopAirJob()
    {
        _jobDone.Wait(500);
        if (_jobThread == null) return;
        _stopJob = true;
        _jobGo.Set();
        _jobThread.Join(500);
        _jobThread = null;
    }

    void RunAirJob()
    {
        long t0 = Stopwatch.GetTimestamp();
        var s = _jobSnap!;
        try
        {
            if (_jobAir)
            {
                var r = _raster;
                float sc = _jobScale;
                r.Threads = AirThreads;
                r.Begin(W, _jobH, sc);
                // Peças opacas na profundidade (o ar que passa atrás delas some)
                Span<float> px = stackalloc float[64], py = stackalloc float[64], pw = stackalloc float[64];
                for (int i = 0; i < _depN; i++)
                {
                    int o = _depOff[i], n = Math.Min(64, _depCnt[i]);
                    for (int k = 0; k < n; k++) { px[k] = _depX[o + k] * sc; py[k] = _depY[o + k] * sc; pw[k] = _depW[o + k]; }
                    r.DepthPoly(px[..n], py[..n], pw[..n]);
                }
#if AIRSTATS
                AirRaster.TDepth += (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;
                r.MarkDrawStart();
#endif
                float gain = _jobStyle switch { AirStyle.Feixes => 1.1f, AirStyle.Fios => 1.5f, AirStyle.QuenteFrio => 1.3f, _ => 1.25f };
                float white = _jobStyle switch { AirStyle.Feixes => 0.35f, AirStyle.Fios => 0.22f, AirStyle.QuenteFrio => 0.06f, _ => 0.1f };
                if ((_jobLayers & CaseLayer.Fluxo) != 0)
                {
                    switch (_jobStyle)
                    {
                        case AirStyle.Feixes: AirBeams(s, gain); break;
                        case AirStyle.Fios: AirLines(s, gain); break;
                        case AirStyle.QuenteFrio: AirHotCold(s, gain); break;
                        default: AirSmoke(s, gain); break;
                    }
                    AirVortices(s, gain);
                }
                if ((_jobLayers & CaseLayer.Termico) != 0) HotAir(s, gain);
                var img = _air[_jobAirIdx];
                img.Premultiplied = _jobPremul; img.SwapRB = _jobSwap;
                _airLast = r.Resolve(img, gain, white) ? _jobAirIdx : -1;
            }
            else _airLast = -1;
        }
        catch (Exception) { _airLast = -1; }
        finally { AirMs = (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency; }
        try
        {
            if (_jobTray >= 0)
            {
                var img = _tray[_jobTray];
                img.Premultiplied = _jobPremul; img.SwapRB = _jobSwap;
                bool heat = (_jobLayers & CaseLayer.Termico) != 0, press = (_jobLayers & CaseLayer.Pressao) != 0;
                _trayLast = RenderTray(s, img, _jobH, _jobScale, heat, press) ? _jobTray : -1;
            }
        }
        catch (Exception) { _trayLast = -1; }
        finally { _jobDone.Set(); }
    }

    // ---------- Ponto de cada lufada no instante do quadro ----------

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    bool PuffAt(Snap s, int i, out float x, out float y, out float w, out float sz)
    {
        var p = s.Pos[i] + s.Vel[i] * _jobAhead;
        if (!_jobCam.P(p, out x, out y, out w, out sz)) return false;
        x *= _jobScale; y *= _jobScale; sz *= _jobScale;   // pixels e pixels por mm
        return true;
    }

    static void Rgb(Rgba c, out float r, out float g, out float b) { r = c.R / 255f; g = c.G / 255f; b = c.B / 255f; }

    /// <summary>Fumaça de túnel de vento: névoa (volume) + o fio de cada bico (linha de emissão).</summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    void AirSmoke(Snap s, float gain)
    {
        var r = _raster;
        float ig = 1 / gain;
        for (int i = 0; i < s.N; i++)
        {
            if (!PuffAt(s, i, out float x, out float y, out float w, out float sz)) continue;
            byte ph = s.Phase[i];
            float a = s.Fade[i];
            float alpha = (s.Leak[i] ? 0.03f : ph == 1 ? 0.05f : ph == 2 ? 0.16f : 0.05f) * a * (0.8f + 0.4f * ((i * 0.6180339f) % 1f));
            Rgb(SmokeColor(s.Temp[i], s.Ambient), out float cr, out float cg, out float cb);
            float rad = s.Rad[i] * (ph == 2 ? 1.45f : 1.2f) * sz;
            r.Splat(x, y, w, rad * 0.46f, cr, cg, cb, alpha * 0.8f * ig);
        }
        // Fios: lufadas seguidas do mesmo bico ligadas (a nuvem que sai é só volume)
        int start = 0;
        for (int k = 0; k < s.NRun; k++)
        {
            if (s.Run[k] != -1) continue;
            int n = k - start;
            if (n >= 2 && s.Phase[s.Run[start]] != 2) SmokeRun(s, start, n, ig);
            start = k + 1;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    void SmokeRun(Snap s, int start, int n, float ig)
    {
        var r = _raster;
        float px0 = 0, py0 = 0, pw0 = 0;
        bool has = false;
        for (int k = 0; k < n; k++)
        {
            int i = s.Run[start + k];
            if (!PuffAt(s, i, out float x, out float y, out float w, out float sz)) { has = false; continue; }
            if (has)
            {
                float a = s.Fade[i];
                bool leak = s.Leak[i];
                byte ph = s.Phase[i];
                float k0 = leak ? 0.5f : ph == 1 ? 0.7f : 1f;
                Rgb(SmokeColor(s.Temp[i], s.Ambient), out float cr, out float cg, out float cb);
                float rad = s.Rad[i] * sz;
                r.Streak(px0, py0, pw0, x, y, w, rad * 0.3f, cr, cg, cb, 0.16f * a * k0 * ig);
                if (ph == 0)
                {
                    float pr = sz / _jobScale;    // perspectiva (sem o k da tela)
                    float core = Math.Max(0.5f, 0.34f * pr / _jobCam.K * _jobScale);
                    r.Streak(px0, py0, pw0, x, y, w, core, Mix1(cr), Mix1(cg), Mix1(cb), 0.5f * a * k0 * ig);
                }
            }
            px0 = x; py0 = y; pw0 = w; has = true;
        }
        static float Mix1(float c) => c + (1 - c) * 0.4f;
    }

    /// <summary>Feixes de luz (estilo vitrine): rastros largos e brancos ao longo do ar, com brilho.</summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    void AirBeams(Snap s, float gain)
    {
        var r = _raster;
        float ig = 1 / gain;
        for (int i = 0; i < s.N; i++)
        {
            if (!PuffAt(s, i, out float x, out float y, out float w, out float sz)) continue;
            byte ph = s.Phase[i];
            float a = s.Fade[i] * (s.Leak[i] ? 0.5f : 1f);
            var v = s.Vel[i];
            float sp = v.Length();
            float len = Math.Clamp(sp * 0.012f, 4, 46);
            var tail = s.Pos[i] + s.Vel[i] * _jobAhead - (sp > 1 ? v / sp * len : Vector3.Zero);
            if (!_jobCam.P(tail, out float tx, out float ty, out float tw, out _)) continue;
            tx *= _jobScale; ty *= _jobScale;
            float warm = Math.Clamp((s.Temp[i] - s.Ambient) / AirSpan, 0, 1);
            float cr = 0.80f + 0.2f * warm, cg = 0.90f + 0.04f * warm, cb = 1f - 0.12f * warm;
            float rad = s.Rad[i] * sz;
            float core = ph == 2 ? 0.05f : 0.085f;
            r.Streak(tx, ty, tw, x, y, w, Math.Max(0.6f, rad * 0.32f), cr, cg, cb, core * a * ig, 0.55f);
            r.Splat(x, y, w, rad * 0.9f, cr * 0.85f, cg * 0.92f, cb, 0.018f * a * ig);
        }
    }

    /// <summary>Fios de corrente: linha fina e brilhante de cada bico + halo; algumas lufadas marcadas brilham e andam com o ar.</summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    void AirLines(Snap s, float gain)
    {
        var r = _raster;
        float ig = 1 / gain;
        int start = 0;
        Span<float> X = stackalloc float[4], Y = stackalloc float[4], Wd = stackalloc float[4];
        for (int k = 0; k <= s.NRun; k++)
        {
            if (k < s.NRun && s.Run[k] != -1) continue;
            int n = k - start;
            if (n >= 2)
            {
                // Catmull-Rom entre as lufadas: a linha fica redonda mesmo com as lufadas espaçadas
                int got = 0;
                for (int m = 0; m < n; m++)
                {
                    int i = s.Run[start + m];
                    if (!PuffAt(s, i, out float x, out float y, out float w, out float sz)) { got = 0; continue; }
                    // janela de 4 pontos
                    if (got < 4) { X[got] = x; Y[got] = y; Wd[got] = w; got++; }
                    else
                    {
                        for (int q = 0; q < 3; q++) { X[q] = X[q + 1]; Y[q] = Y[q + 1]; Wd[q] = Wd[q + 1]; }
                        X[3] = x; Y[3] = y; Wd[3] = w;
                    }
                    if (got >= 2)
                    {
                        int a0 = got >= 3 ? got - 3 : got - 2, a1 = got - 2, a2 = got - 1;
                        int a3 = a2;  // ponto à frente ainda não chegou: usa o último
                        float fade = s.Fade[i];
                        int seq = s.Seq[i];
                        float pulse = (seq % 22) < 2 ? 1f : 0f;
                        float pr = sz / _jobScale / _jobCam.K;
                        float core = Math.Max(0.5f, 0.42f * pr * _jobScale);
                        bool leak = s.Leak[i];
                        Rgb(LineColor(s.Temp[i], s.Ambient, leak), out float cr, out float cg, out float cb);
                        float px = X[a1], py = Y[a1], pw = Wd[a1];
                        for (int t = 1; t <= 3; t++)
                        {
                            float u = t / 3f;
                            float qx = CatRom(X[a0], X[a1], X[a2], X[a3], u), qy = CatRom(Y[a0], Y[a1], Y[a2], Y[a3], u);
                            float qw = Wd[a1] + (Wd[a2] - Wd[a1]) * u;
                            r.Streak(px, py, pw, qx, qy, qw, core, cr, cg, cb, (0.55f + 0.9f * pulse) * fade * ig);
                            r.Streak(px, py, pw, qx, qy, qw, core * 5.5f, cr, cg, cb, (0.05f + 0.06f * pulse) * fade * ig);
                            px = qx; py = qy; pw = qw;
                        }
                        if (pulse > 0) r.Splat(x, y, w, core * 4, Mix(cr), Mix(cg), Mix(cb), 0.35f * fade * ig);
                    }
                }
            }
            start = k + 1;
        }
        static float Mix(float c) => c + (1 - c) * 0.55f;
        static float CatRom(float p0, float p1, float p2, float p3, float t)
        {
            float t2 = t * t, t3 = t2 * t;
            return 0.5f * (2 * p1 + (-p0 + p2) * t + (2 * p0 - 5 * p1 + 4 * p2 - p3) * t2 + (-p0 + 3 * p1 - 3 * p2 + p3) * t3);
        }
    }

    static Rgba LineColor(float t, float amb, bool leak)
    {
        if (leak) return new Rgba(255, 214, 90);
        float x = Math.Clamp((t - amb) / AirSpan, 0, 1);
        // ciano (ar do quarto) → azul-claro → branco-azulado no ar quente (sem roxo nem rosa)
        return x < 0.5f ? Rgba.Mix(new Rgba(34, 225, 255), new Rgba(96, 165, 250), x * 2) : Rgba.Mix(new Rgba(96, 165, 250), new Rgba(224, 242, 254), (x - 0.5f) * 2);
    }

    static readonly (float t, Rgba c)[] HotColdStops =
    {
        (0f, new Rgba(37, 99, 235)), (0.28f, new Rgba(34, 211, 238)), (0.52f, new Rgba(253, 224, 71)),
        (0.74f, new Rgba(249, 115, 22)), (1f, new Rgba(239, 68, 68)),
    };
    static Rgba HotColdColor(float x)
    {
        x = Math.Clamp(x, 0, 1);
        for (int i = 1; i < HotColdStops.Length; i++)
            if (x <= HotColdStops[i].t)
                return Rgba.Mix(HotColdStops[i - 1].c, HotColdStops[i].c, (x - HotColdStops[i - 1].t) / (HotColdStops[i].t - HotColdStops[i - 1].t));
        return HotColdStops[^1].c;
    }
    /// <summary>Escala do quente/frio: o ar que sai fica laranja, os pontos mais quentes (CPU/GPU) vermelhos.</summary>
    static float HotColdSpan(float amb, float exhaust) => Math.Max(2.5f, (exhaust - amb) * 1.8f);

    /// <summary>Quente e frio: rastros de movimento, azul no ar que entra e laranja/vermelho no ar quente.</summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    void AirHotCold(Snap s, float gain)
    {
        var r = _raster;
        float ig = 1 / gain;
        float span = HotColdSpan(s.Ambient, s.ExhaustC);
        for (int i = 0; i < s.N; i++)
        {
            if (!PuffAt(s, i, out float x, out float y, out float w, out float sz)) continue;
            float a = s.Fade[i] * (s.Leak[i] ? 0.6f : 1f);
            var v = s.Vel[i];
            float sp = v.Length();
            float len = Math.Clamp(sp * 0.01f, 3, 34);
            var tail = s.Pos[i] + v * _jobAhead - (sp > 1 ? v / sp * len : Vector3.Zero);
            if (!_jobCam.P(tail, out float tx, out float ty, out float tw, out _)) continue;
            tx *= _jobScale; ty *= _jobScale;
            Rgb(HotColdColor((s.Temp[i] - s.Ambient) / span), out float cr, out float cg, out float cb);
            float pr = sz / _jobScale / _jobCam.K;
            float th = Math.Max(0.55f, 0.9f * pr * _jobScale);
            r.Streak(tx, ty, tw, x, y, w, th, cr, cg, cb, 0.32f * a * ig, 0.8f);
            r.Splat(x, y, w, s.Rad[i] * sz * 0.7f, cr, cg, cb, 0.022f * a * ig);
        }
    }

    /// <summary>Ar quente em volume (mapa térmico): névoa nas células bem acima do ambiente.</summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    void HotAir(Snap s, float gain)
    {
        var r = _raster;
        float ig = 1 / gain;
        for (int h = 0; h < s.NHot; h++)
        {
            if (!_jobCam.P(s.HotAt[h], out float x, out float y, out float w, out float sz)) continue;
            float dT = s.HotT[h] - s.Ambient;
            float alpha = Math.Clamp(dT / AirSpan, 0.15f, 0.55f) * 0.5f;
            Rgb(AirColor(s.HotT[h], s.Ambient), out float cr, out float cg, out float cb);
            r.Splat(x * _jobScale, y * _jobScale, w, s.HX * 1.6f * sz * _jobScale * 0.46f, cr, cg, cb, alpha * 0.8f * ig);
        }
    }

    /// <summary>Redemoinhos (vórtices): arco fino girando em volta do eixo de rotação do ar, com a ponta de seta.</summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    void AirVortices(Snap s, float gain)
    {
        var r = _raster;
        float ig = 1 / gain, sc = _jobScale;
        for (int vi = 0; vi < s.NV; vi++)
        {
            var at = s.VAt[vi]; float strength = s.VStr[vi];
            var (u, v) = Basis(s.VAxis[vi]);
            float R = 13 + Math.Min(10, strength / 8);
            float ph = _jobT * Math.Clamp(strength / 25f, 0.6f, 3f);
            float amount = (vi == 0 ? 0.75f : 0.5f) * ig;
            float px = 0, py = 0, pw = 0, qx = 0, qy = 0, qw = 0, qs = 0;
            bool has = false;
            for (int k = 0; k <= 16; k++)
            {
                float ang = ph + k / 16f * MathF.PI * 1.5f;
                if (!_jobCam.P(at + (u * MathF.Cos(ang) + v * MathF.Sin(ang)) * R, out float x, out float y, out float w, out float ss)) { has = false; continue; }
                x *= sc; y *= sc;
                if (has) r.Streak(px, py, pw, x, y, w, Math.Max(0.5f, 0.42f * sc), 0.886f, 0.957f, 1f, amount);
                qx = px; qy = py; qw = pw;
                px = x; py = y; pw = w; qs = ss;
                has = true;
            }
            if (!has) continue;
            // Ponta de seta no fim do arco
            float dx = px - qx, dy = py - qy, l = MathF.Max(0.01f, MathF.Sqrt(dx * dx + dy * dy));
            dx /= l; dy /= l;
            float sz = 3.4f * qs / _jobCam.K * sc;
            float tx = px + dx * sz, ty = py + dy * sz;
            r.Streak(px - dy * sz * 0.6f, py + dx * sz * 0.6f, pw, tx, ty, pw, Math.Max(0.5f, 0.42f * sc), 0.886f, 0.957f, 1f, amount);
            r.Streak(px + dy * sz * 0.6f, py - dx * sz * 0.6f, pw, tx, ty, pw, Math.Max(0.5f, 0.42f * sc), 0.886f, 0.957f, 1f, amount);
        }
    }

    // ---------- Mapas da bandeja (térmico e pressão), pintados direto na imagem ----------

    /// <summary>
    /// Campo (uma média por coluna da bandeja ao vidro) pintado na bandeja, liso: cada pixel acha o ponto da bandeja
    /// atrás dele (transformação projetiva do plano z = 3) e lê o campo com interpolação bilinear.
    /// </summary>
    static readonly (float, float)[] TrayCorners = { (-14f, -14f), (CaseFluid.LX + 14, -14f), (-14f, CaseFluid.LY + 14), (CaseFluid.LX + 14, CaseFluid.LY + 14) };

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    bool RenderTray(Snap s, AirImage img, float sceneH, float scale, bool heat, bool press)
    {
        if (!s.Ready || s.NX == 0 || !(heat || press)) return false;
        var cm = _jobCam;
        float ts = Math.Clamp(scale * TrayResolution, 0.35f, Math.Max(1f, scale));
        int iw = Math.Max(8, (int)MathF.Ceiling(W * ts)), ih = Math.Max(8, (int)MathF.Ceiling(sceneH * ts));
        bool premul = img.Premultiplied;
        int sr = img.SwapRB ? 0 : 16, sb = img.SwapRB ? 16 : 0;
        if (img.W != iw || img.H != ih || img.Px.Length != iw * ih) { img.W = iw; img.H = ih; img.Px = new int[iw * ih]; }
        else Array.Clear(img.Px);
        img.Version++;
        img.Scale = ts;
        img.DX0 = 0; img.DY0 = 0; img.DX1 = iw; img.DY1 = ih;
        img.CX0 = img.CY0 = img.CX1 = img.CY1 = 0;
        // Homografia do plano z = 3 → tela: (u, v, q) = M · (X, Y, 1); tela = (u/q, v/q)
        const float pz = 3;
        float dz = pz - Center.Z;
        float zc = -Center.X * cm.Syw + dz * cm.Cyw;                   // z1 = X·syw + zc
        float uX = cm.Cyw, u0 = -Center.X * cm.Cyw - dz * cm.Syw;        // cx = uX·X + u0
        float yX = -cm.Sp * cm.Syw, yY = cm.Cp, y0 = -Center.Y * cm.Cp - cm.Sp * zc;      // cy
        float zX = cm.Cp * cm.Syw, zY = cm.Sp, z0 = -Center.Y * cm.Sp + cm.Cp * zc;       // cz
        float kd = cm.K * Dist;
        // linhas de M
        float m00 = cm.Ox * -zX + kd * uX, m01 = cm.Ox * -zY, m02 = cm.Ox * (Dist - z0) + kd * u0;
        float m10 = cm.Oy * -zX - kd * yX, m11 = cm.Oy * -zY - kd * yY, m12 = cm.Oy * (Dist - z0) - kd * y0;
        float m20 = -zX, m21 = -zY, m22 = Dist - z0;
        // inversa
        float c00 = m11 * m22 - m12 * m21, c01 = m02 * m21 - m01 * m22, c02 = m01 * m12 - m02 * m11;
        float c10 = m12 * m20 - m10 * m22, c11 = m00 * m22 - m02 * m20, c12 = m02 * m10 - m00 * m12;
        float c20 = m10 * m21 - m11 * m20, c21 = m01 * m20 - m00 * m21, c22 = m00 * m11 - m01 * m10;
        float det = m00 * c00 + m01 * c10 + m02 * c20;
        if (MathF.Abs(det) < 1e-12f) return false;
        // Caixa da bandeja na tela (com a borda que esmaece)
        float bx0 = float.MaxValue, by0 = float.MaxValue, bx1 = float.MinValue, by1 = float.MinValue;
        foreach (var (cx, cy) in TrayCorners)
        {
            float q = m20 * cx + m21 * cy + m22;
            if (q <= 1) return false;
            float sx = (m00 * cx + m01 * cy + m02) / q, sy = (m10 * cx + m11 * cy + m12) / q;
            bx0 = Math.Min(bx0, sx); by0 = Math.Min(by0, sy); bx1 = Math.Max(bx1, sx); by1 = Math.Max(by1, sy);
        }
        int px0 = Math.Max(0, (int)(bx0 * ts) - 1), px1 = Math.Min(iw, (int)(bx1 * ts) + 2);
        int py0 = Math.Max(0, (int)(by0 * ts) - 1), py1 = Math.Min(ih, (int)(by1 * ts) + 2);
        if (px1 > px0 && py1 > py0) { img.CX0 = px0; img.CY0 = py0; img.CX1 = px1; img.CY1 = py1; }
        float aHeat = 0.743f, aPress = heat ? 0.494f : 0.723f;
        int nx = s.NX, ny = s.NY;
        float ihx = 1 / s.HX, ihy = 1 / s.HY;
        var px = img.Px;
        for (int j = py0; j < py1; j++)
        {
            float sy = (j + 0.5f) / ts;
            for (int i = px0; i < px1; i++)
            {
                float sx = (i + 0.5f) / ts;
                float Wp = c20 * sx + c21 * sy + c22;
                if (MathF.Abs(Wp) < 1e-12f) continue;
                float X = (c00 * sx + c01 * sy + c02) / Wp, Y = (c10 * sx + c11 * sy + c12) / Wp;
                float edge = Math.Min(Math.Min(X, CaseFluid.LX - X), Math.Min(Y, CaseFluid.LY - Y));
                if (edge < -12) continue;
                float fade = Math.Clamp((edge + 12) / 24, 0, 1);
                // Leitura bilinear na grade de colunas
                float gx = Math.Clamp(X * ihx - 0.5f, 0, nx - 1.001f), gy = Math.Clamp(Y * ihy - 0.5f, 0, ny - 1.001f);
                int ci = (int)gx, cj = (int)gy; float fx = gx - ci, fy = gy - cj;
                int o = cj * nx + ci;
                float rr = 0, gg = 0, bb = 0, aa = 0;
                if (heat)
                {
                    var f = s.Heat;
                    float v = (f[o] * (1 - fx) + f[o + 1] * fx) * (1 - fy) + (f[o + nx] * (1 - fx) + f[o + nx + 1] * fx) * fy;
                    var c = AirColor(v, s.Ambient);
                    float a = aHeat * fade;
                    rr = c.R * a; gg = c.G * a; bb = c.B * a; aa = a;
                }
                if (press)
                {
                    var f = s.Press;
                    float v = (f[o] * (1 - fx) + f[o + 1] * fx) * (1 - fy) + (f[o + nx] * (1 - fx) + f[o + nx + 1] * fx) * fy;
                    var c = PressureColor(v);
                    float a = aPress * fade;
                    // por cima do térmico
                    rr = c.R * a + rr * (1 - a); gg = c.G * a + gg * (1 - a); bb = c.B * a + bb * (1 - a); aa = a + aa * (1 - a);
                }
                if (aa < 0.004f) continue;
                int ai = (int)(aa * 255 + 0.5f);
                if (premul) px[j * iw + i] = ai << 24 | (int)(rr + 0.5f) << sr | (int)(gg + 0.5f) << 8 | (int)(bb + 0.5f) << sb;
                else
                {
                    float inv = 1 / aa;
                    px[j * iw + i] = ai << 24 | (int)Math.Min(255, rr * inv + 0.5f) << sr | (int)Math.Min(255, gg * inv + 0.5f) << 8 | (int)Math.Min(255, bb * inv + 0.5f) << sb;
                }
            }
        }
        return true;
    }

    /// <summary>Cor do estilo para a régua do rodapé (x de 0 = ar do quarto a 1 = ar quente).</summary>
    Rgba StyleColor(float x, float amb, float exhaust) => Style switch
    {
        AirStyle.Feixes => Rgba.Mix(new Rgba(204, 230, 255), new Rgba(255, 240, 220), x),
        AirStyle.Fios => LineColor(amb + x * AirSpan, amb, false),
        AirStyle.QuenteFrio => HotColdColor(x),
        _ => SmokeColor(amb + x * AirSpan, amb),
    };

    /// <summary>Temperatura do ponta direita da régua do rodapé.</summary>
    float StyleSpan(float amb, float exhaust) => Style == AirStyle.QuenteFrio ? HotColdSpan(amb, exhaust) : AirSpan;
}
