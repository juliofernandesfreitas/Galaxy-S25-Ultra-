using System.Diagnostics;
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
/// <remarks>
/// Para não travar: a física do ar roda numa linha separada (ChassisScene3D.Sim.cs) e o ar inteiro vira uma imagem só,
/// montada em outra linha enquanto esta desenha as peças (ChassisScene3D.Air.cs + AirRaster.cs). Aqui fica o gabinete:
/// uma lista de desenho em ordem de profundidade sem alocar nada por quadro, e linhas/pontos iguais seguidos saem
/// numa chamada só do pincel.
/// </remarks>
public sealed partial class ChassisScene3D : IDisposable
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
    /// <summary>Nomes das peças nas etiquetas (processador, placa de vídeo, posição das ventoinhas...).</summary>
    public bool ShowNames { get; set; } = true;
    /// <summary>Rotação (RPM) das ventoinhas nas etiquetas.</summary>
    public bool ShowFanSpeeds { get; set; } = true;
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

    /// <summary>Anda a animação (ventoinhas, câmera). A física do ar anda sozinha na linha dela.</summary>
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
        if (Synchronous && Physics) SyncPump(dt);
        if (float.IsNaN(_gauge)) _gauge = _gaugeTarget; else _gauge += (_gaugeTarget - _gauge) * Math.Min(1, dt * 4);
    }

    /// <summary>Sem linha separada (<see cref="Synchronous"/>): monta ou anda a física aqui mesmo.</summary>
    void SyncPump(float realDt)
    {
        var r = _req;
        if (r != null && r != _applied) Apply(r);
        else if (realDt > 0) Advance(realDt);
        else return;
        Publish();
    }

    // ---------- Simulação de fluidos ----------
    /// <summary>Câmera lenta da física (0,1 = o ar anda a 1/10 da velocidade real para dar para ver).</summary>
    public const float Slow = 0.1f;
    /// <summary>Tamanho da célula da grade (mm). Menor = mais preciso e mais pesado (celular usa 25).</summary>
    public float CellMm { get; init; } = 20;
    /// <summary>Liga a simulação de fluidos (se desligada, usa os caminhos fixos).</summary>
    public bool Physics { get; set; } = true;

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
    // Cada coisa a desenhar vira um item (struct, sem closure); os pontos ficam num vetor só (_pool).
    // A ordem sai de uma chave de 64 bits: profundidade em cima, ordem de pedido embaixo (empate = ordem pedida).
    enum Op : byte { Fill, Line, Strip, Circle, Glow, Text, Image }

    struct Item
    {
        public Op Op;
        public bool Grad, Closed;
        public HudFont Font;
        public int Off, Cnt;            // pontos (x, y, x, y, ...) no _pool
        public Rgba C, C2, Edge;
        public float Wd, EdgeW, Size;
        public float A, B, Cc, D;       // linha/degradê: x1 y1 x2 y2 · círculo: x y r · brilho: x y rx ry · texto/imagem: x y w h
        public string? S;
        public AirImage? Img;
    }

    Item[] _items = new Item[2048];
    ulong[] _keys = new ulong[2048];
    int _nItems;
    float[] _pool = new float[16384];
    int _nPool;
    float[] _batch = new float[512];

    // Grupo: tudo de uma peça sai junto, na profundidade do centro dela (na ordem em que foi pedido)
    float? _grp; int _grpN;
    void Group(Vector3 center) { _grp = Cam(center).Z; _grpN = 0; }
    void EndGroup() => _grp = null;
    const float Back = -100000;   // fundo: desenhado antes de tudo

    ref Item Add(float z)
    {
        if (_grp is float g) z = g + _grpN++ * 0.0005f;
        if (_nItems == _items.Length) { Array.Resize(ref _items, _nItems * 2); Array.Resize(ref _keys, _nItems * 2); }
        int n = _nItems++;
        _keys[n] = (ulong)SortKey(z) << 32 | (uint)n;
        ref var it = ref _items[n];
        it = default;
        return ref it;
    }

    /// <summary>Bits do float numa ordem que dá para comparar como inteiro sem sinal.</summary>
    static uint SortKey(float z)
    {
        if (float.IsNaN(z)) z = 0;
        uint b = BitConverter.SingleToUInt32Bits(z);
        return (b & 0x80000000u) != 0 ? ~b : b | 0x80000000u;
    }

    int Reserve(int floats)
    {
        if (_nPool + floats > _pool.Length) Array.Resize(ref _pool, Math.Max(_pool.Length * 2, _nPool + floats));
        int o = _nPool;
        _nPool += floats;
        return o;
    }

    /// <summary>Desenha a lista na ordem de profundidade.</summary>
    void Flush(IHudCanvas c)
    {
        int n = _nItems;
        Array.Sort(_keys, 0, n);
        var items = _items;
        for (int k = 0; k < n; k++)
        {
            ref var it = ref items[(int)(uint)_keys[k]];
            switch (it.Op)
            {
                case Op.Fill:
                {
                    var xy = new ReadOnlySpan<float>(_pool, it.Off, it.Cnt);
                    if (it.Grad) c.FillPolyLinear(xy, it.A, it.B, it.C, it.Cc, it.D, it.C2);
                    else c.FillPoly(xy, it.C);
                    if (it.Edge.A > 0) c.Polyline(xy, it.Edge, it.EdgeW, true);
                    break;
                }
                case Op.Line:
                {
                    // Linhas seguidas com a mesma cor e largura saem numa chamada só
                    int m = 1;
                    while (k + m < n)
                    {
                        ref var nx = ref items[(int)(uint)_keys[k + m]];
                        if (nx.Op != Op.Line || nx.C != it.C || nx.Wd != it.Wd) break;
                        m++;
                    }
                    if (m == 1) c.Line(it.A, it.B, it.Cc, it.D, it.C, it.Wd);
                    else
                    {
                        if (_batch.Length < m * 4) _batch = new float[m * 8];
                        for (int q = 0; q < m; q++)
                        {
                            ref var li = ref items[(int)(uint)_keys[k + q]];
                            int o = q * 4;
                            _batch[o] = li.A; _batch[o + 1] = li.B; _batch[o + 2] = li.Cc; _batch[o + 3] = li.D;
                        }
                        c.Lines(new ReadOnlySpan<float>(_batch, 0, m * 4), it.C, it.Wd);
                    }
                    k += m - 1;
                    break;
                }
                case Op.Strip:
                    c.Polyline(new ReadOnlySpan<float>(_pool, it.Off, it.Cnt), it.C, it.Wd, it.Closed);
                    break;
                case Op.Circle:
                {
                    int m = 1;
                    while (k + m < n)
                    {
                        ref var nx = ref items[(int)(uint)_keys[k + m]];
                        if (nx.Op != Op.Circle || nx.C != it.C) break;
                        m++;
                    }
                    if (m == 1) c.FillCircle(it.A, it.B, it.Cc, it.C);
                    else
                    {
                        if (_batch.Length < m * 3) _batch = new float[m * 6];
                        for (int q = 0; q < m; q++)
                        {
                            ref var ci = ref items[(int)(uint)_keys[k + q]];
                            _batch[q * 3] = ci.A; _batch[q * 3 + 1] = ci.B; _batch[q * 3 + 2] = ci.Cc;
                        }
                        c.Circles(new ReadOnlySpan<float>(_batch, 0, m * 3), it.C);
                    }
                    k += m - 1;
                    break;
                }
                case Op.Glow:
                    c.FillGlow(it.A, it.B, it.Cc, it.D, it.C, it.C2);
                    break;
                case Op.Text:
                    c.Text(it.S!, it.A, it.B, it.Cc, it.D, it.C, it.Size, it.Font, 0);
                    break;
                case Op.Image:
                {
                    // Sem imagem = a do ar (a pronta na hora de desenhar)
                    var img = it.Img ?? (_airShow >= 0 ? _air[_airShow] : null);
                    if (img != null && img.W > 0 && img.Scale > 0) c.DrawImage(img, it.A, it.B, img.W / img.Scale, img.H / img.Scale);
                    break;
                }
            }
        }
    }

    // ---------- Profundidade das peças (para o ar que passa atrás delas sumir) ----------
    bool _capture;      // este quadro tem a imagem do ar
    int _noDepth;       // > 0: não guarda (fundo do gabinete, ventoinhas vazadas)
    float[] _depX = new float[4096], _depY = new float[4096], _depW = new float[4096];
    int[] _depOff = new int[512], _depCnt = new int[512];
    int _depN, _depLen;

    static Rgba Mul(Rgba c, float f) => new((byte)Math.Clamp(c.R * f, 0, 255), (byte)Math.Clamp(c.G * f, 0, 255), (byte)Math.Clamp(c.B * f, 0, 255), c.A);

    /// <summary>Polígono 3D. grad &gt; 0 = degradê de cima (mais claro) para baixo (mais escuro), como metal/plástico iluminado de cima.</summary>
    void Poly(ReadOnlySpan<Vector3> pts, Rgba col, float bias = 0, Rgba? edge = null, float edgeW = 1, float? fixedZ = null, float grad = 0)
    {
        int n = pts.Length;
        if (n < 3) return;
        int off = Reserve(2 * n);
        var xy = _pool.AsSpan(off, 2 * n);
        bool dep = _capture && _noDepth == 0 && col.A >= 200 && n <= 64;
        int d0 = 0;
        if (dep)
        {
            if (_depN == _depOff.Length) { Array.Resize(ref _depOff, _depN * 2); Array.Resize(ref _depCnt, _depN * 2); }
            if (_depLen + n > _depX.Length)
            {
                int cap = Math.Max(_depX.Length * 2, _depLen + n);
                Array.Resize(ref _depX, cap); Array.Resize(ref _depY, cap); Array.Resize(ref _depW, cap);
            }
            d0 = _depLen;
            _depOff[_depN] = d0; _depCnt[_depN] = n; _depN++; _depLen += n;
        }
        float z = 0, ymin = float.MaxValue, ymax = float.MinValue, xmid = 0;
        for (int i = 0; i < n; i++)
        {
            var q = Pr(pts[i]);
            xy[2 * i] = q.x; xy[2 * i + 1] = q.y; z += q.z;
            if (q.y < ymin) ymin = q.y;
            if (q.y > ymax) ymax = q.y;
            xmid += q.x;
            if (dep) { _depX[d0 + i] = q.x; _depY[d0 + i] = q.y; _depW[d0 + i] = 1 / (Dist - q.z); }
        }
        z /= n; xmid /= n;
        ref var it = ref Add(fixedZ ?? z + bias);
        it.Op = Op.Fill; it.Off = off; it.Cnt = 2 * n; it.C = col;
        if (grad > 0 && ymax - ymin > 2)
        {
            it.Grad = true;
            it.A = xmid; it.B = ymin; it.C = Mul(col, 1 + grad);
            it.Cc = xmid; it.D = ymax; it.C2 = Mul(col, 1 - grad * 0.7f);
        }
        if (edge is Rgba e) { it.Edge = e; it.EdgeW = edgeW; }
    }

    void QuadZ(float z, float x0, float y0, float x1, float y1, Rgba col, float bias = 0, Rgba? edge = null, float? fixedZ = null, float grad = 0)
        => Poly([V(x0, y0, z), V(x1, y0, z), V(x1, y1, z), V(x0, y1, z)], col, bias, edge, 1, fixedZ, grad);
    void QuadX(float x, float y0, float y1, float z0, float z1, Rgba col, float bias = 0, Rgba? edge = null, float? fixedZ = null, float grad = 0)
        => Poly([V(x, y0, z0), V(x, y1, z0), V(x, y1, z1), V(x, y0, z1)], col, bias, edge, 1, fixedZ, grad);
    void QuadY(float y, float x0, float z0, float x1, float z1, Rgba col, float bias = 0, Rgba? edge = null, float? fixedZ = null, float grad = 0)
        => Poly([V(x0, y, z0), V(x1, y, z0), V(x1, y, z1), V(x0, y, z1)], col, bias, edge, 1, fixedZ, grad);

    void Line3(Vector3 a, Vector3 b, Rgba col, float w, float bias = 0, float? fixedZ = null)
    {
        var p = Pr(a); var q = Pr(b);
        ref var it = ref Add(fixedZ ?? (p.z + q.z) / 2 + bias);
        it.Op = Op.Line; it.A = p.x; it.B = p.y; it.Cc = q.x; it.D = q.y; it.C = col; it.Wd = w;
    }

    /// <summary>Linha com vários pontos já na tela, numa profundidade só.</summary>
    void Strip(ReadOnlySpan<float> xy, float z, Rgba col, float w, bool closed = false)
    {
        if (xy.Length < 4) return;
        int off = Reserve(xy.Length);
        xy.CopyTo(_pool.AsSpan(off, xy.Length));
        ref var it = ref Add(z);
        it.Op = Op.Strip; it.Off = off; it.Cnt = xy.Length; it.C = col; it.Wd = w; it.Closed = closed;
    }

    void Circle(float x, float y, float r, Rgba col, float z)
    {
        ref var it = ref Add(z);
        it.Op = Op.Circle; it.A = x; it.B = y; it.Cc = r; it.C = col;
    }

    void Dot3(Vector3 at, float r, Rgba col, float glow = 0, float bias = 0)
    {
        var p = Pr(at);
        float rr = Math.Max(0.6f, r * p.s);
        if (glow > 0) Circle(p.x, p.y, rr * 2.6f, col.Alpha(glow * col.A / 255f), p.z + bias);
        Circle(p.x, p.y, rr, col, p.z + bias);
    }

    /// <summary>Brilho de luz (degradê redondo) num ponto 3D. r em mm.</summary>
    void Glow3(Vector3 at, float r, Rgba col, float bias = 0, float? fixedZ = null, float squash = 1)
    {
        var p = Pr(at);
        float rr = r * p.s;
        ref var it = ref Add(fixedZ ?? p.z + bias);
        it.Op = Op.Glow; it.A = p.x; it.B = p.y; it.Cc = rr; it.D = rr * squash; it.C = col; it.C2 = col.Alpha(0);
    }

    void Text3(string s, Vector3 at, Rgba col, float size, HudFont font, float bias = 1, float? fixedZ = null)
    {
        var p = Pr(at);
        float sz = size * Math.Clamp(p.s / _k, 0.85f, 1.15f), w = s.Length * sz * 0.66f + 6;
        ref var it = ref Add(fixedZ ?? p.z + bias);
        it.Op = Op.Text; it.S = s; it.A = p.x - w / 2; it.B = p.y - sz; it.Cc = w; it.D = sz * 2; it.C = col; it.Size = sz; it.Font = font;
    }

    // ---------- Cabos: caminhos fixos, arredondados uma vez só ----------
    sealed record CableDef(Rgba Col, float W, Vector3[] Path);
    static readonly CableDef[] Cables = BuildCables();

    static CableDef[] BuildCables()
    {
        var yellow = new Rgba(235, 190, 40); var blk = new Rgba(34, 35, 38); var red = new Rgba(210, 50, 40);
        var l = new List<CableDef>();
        void Add(Rgba col, float w, params Vector3[] ctl) => l.Add(new CableDef(col, w, Smooth(ctl, 6)));
        for (int w = 0; w < 6; w++)
        {
            float o = w * 2.4f;
            Add(w % 2 == 0 ? yellow : blk, 2.2f, V(150, 89, 128 + o), V(176, 104, 122 + o), V(222, 116 + o * 0.5f, 96), V(262, 124, 50), V(286, 150, 8));
        }
        Add(blk, 7, V(272, 326, 10), V(282, 326, 14), V(298, 330, 4));                 // 24 pinos até o furo
        Add(red, 2.4f, V(317, 16, 142), V(340, 32, 140), V(344, 120, 110), V(330, 190, 40), V(300, 206, 4));   // SATA
        Add(yellow, 2, V(317, 22, 124), V(346, 60, 124), V(346, 130, 90), V(302, 220, 4));
        Add(new Rgba(60, 120, 220), 1.6f, V(10, 292, 104), V(34, 270, 80), V(70, 252, 30), V(96, 250, 3));     // cabo da Delta (azul)
        Add(blk, 1.6f, V(186, 270, 40), V(196, 262, 20), V(240, 262, 3));                                       // cabo da ventoinha do cooler
        Add(blk, 5, V(37, 420, 10), V(30, 430, 6), V(16, 436, 2));                                               // 8 pinos da CPU
        Add(red, 1.4f, V(262, 118, 4), V(300, 110, 10), V(380, 96, 30));                                         // painel frontal
        return l.ToArray();
    }

    static Vector3[] Smooth(Vector3[] ctl, int per)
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
        return l.ToArray();
    }

    /// <summary>Cabos: tubo grosso escuro com um brilho fino por cima, em pedaços (cada pedaço na sua profundidade).</summary>
    void DrawCables()
    {
        const int per = 6;
        Span<float> a = stackalloc float[2 * (per + 1)], hl = stackalloc float[2 * (per + 1)];
        var up = V(0, 0.6f, 0.6f);
        foreach (var cb in Cables)
        {
            var path = cb.Path;
            var dark = Mul(cb.Col, 0.55f); var light = Mul(cb.Col, 1.5f).Alpha(0.6f);
            for (int s0 = 0; s0 < path.Length - 1; s0 += per)
            {
                int m = Math.Min(path.Length - 1, s0 + per) - s0 + 1;
                float z = 0;
                for (int i = 0; i < m; i++)
                {
                    var p = Pr(path[s0 + i]); a[2 * i] = p.x; a[2 * i + 1] = p.y; z += p.z;
                    var q = Pr(path[s0 + i] + up); hl[2 * i] = q.x; hl[2 * i + 1] = q.y;
                }
                z /= m;
                Strip(a[..(2 * m)], z, dark, cb.W);
                Strip(a[..(2 * m)], z + 0.01f, cb.Col, cb.W * 0.6f);
                Strip(hl[..(2 * m)], z + 0.02f, light, cb.W * 0.18f);
            }
        }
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
            Poly([v[f.a], v[f.b], v[f.c], v[f.d]], Shade(col, f.n, amb), bias, edge, 0.8f, fixedZ, f.n.Y != 0 ? grad * 0.4f : grad);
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

    /// <summary>Peça com perfil qualquer (x,y) puxado no z (placa de vídeo, tampas inclinadas).</summary>
    void Prism(ReadOnlySpan<(float x, float y)> prof0, float z0, float z1, Rgba col, string? hit = null, Rgba? edge = null, float grad = 0.3f)
    {
        int n = prof0.Length;
        if (n < 3 || n > 16) return;
        Span<(float x, float y)> prof = stackalloc (float x, float y)[n];
        prof0.CopyTo(prof);
        float area = 0;
        for (int i = 0; i < n; i++) { var a = prof[i]; var b = prof[(i + 1) % n]; area += a.x * b.y - b.x * a.y; }
        if (area < 0) prof.Reverse();
        // Laterais
        for (int i = 0; i < n; i++)
        {
            var a = prof[i]; var b = prof[(i + 1) % n];
            var nn = Vector3.Normalize(new Vector3(b.y - a.y, -(b.x - a.x), 0));
            var p0 = V(a.x, a.y, z0); var p2 = V(b.x, b.y, z1);
            if (Facing((p0 + p2) / 2, nn)) Poly([p0, V(b.x, b.y, z0), p2, V(a.x, a.y, z1)], Shade(col, nn), 0, edge, 0.8f, null, nn.Y != 0 ? grad * 0.4f : grad);
        }
        // Tampas
        Span<Vector3> cap = stackalloc Vector3[n];
        var cf = Vector3.Zero;
        for (int i = 0; i < n; i++) { cap[i] = V(prof[i].x, prof[i].y, z1); cf += cap[i]; }
        cf /= n;
        if (Facing(cf, Vector3.UnitZ)) Poly(cap, Shade(col, Vector3.UnitZ), 0, edge, 0.8f, null, grad);
        else
        {
            for (int i = 0; i < n; i++) cap[i] = V(prof[n - 1 - i].x, prof[n - 1 - i].y, z0);
            Poly(cap, Shade(col, -Vector3.UnitZ), 0, edge, 0.8f, null, grad);
        }
        if (hit != null)
        {
            float x0 = float.MaxValue, y0 = float.MaxValue, x1 = float.MinValue, y1 = float.MinValue;
            foreach (var q in prof) { x0 = Math.Min(x0, q.x); y0 = Math.Min(y0, q.y); x1 = Math.Max(x1, q.x); y1 = Math.Max(y1, q.y); }
            HitBox(hit, V(x0, y0, z0), V(x1, y1, z1));
        }
    }

    static (Vector3 u, Vector3 v) Basis(Vector3 n)
    {
        var u = Math.Abs(n.Y) < 0.9f ? Vector3.Normalize(Vector3.Cross(n, Vector3.UnitY)) : Vector3.Normalize(Vector3.Cross(n, Vector3.UnitX));
        return (u, Vector3.Cross(n, u));
    }

    /// <summary>Anel (círculo em 3D) de uma cor só.</summary>
    void Ring3(Vector3 c0, Vector3 n, float r, Rgba col, float w, int seg = 28, float bias = 0)
    {
        var (u, v) = Basis(n);
        var prev = c0 + u * r;
        for (int k = 1; k <= seg; k++)
        {
            float a = k * MathF.Tau / seg;
            var cur = c0 + (u * MathF.Cos(a) + v * MathF.Sin(a)) * r;
            Line3(prev, cur, col, w, bias);
            prev = cur;
        }
    }

    /// <summary>Disco cheio (polígono) no plano perpendicular a n.</summary>
    void Disc3(Vector3 c0, Vector3 n, float r, Rgba col, int seg = 20, float bias = 0, float grad = 0)
    {
        var (u, v) = Basis(n);
        seg = Math.Clamp(seg, 3, 48);
        Span<Vector3> pts = stackalloc Vector3[seg];
        for (int k = 0; k < seg; k++) { float a = k * MathF.Tau / seg; pts[k] = c0 + (u * MathF.Cos(a) + v * MathF.Sin(a)) * r; }
        Poly(pts, col, bias, null, 1, null, grad);
    }

    /// <summary>Faixa de LED em anel (coroa): cada pedaço com a sua cor do arco-íris, andando com o tempo.</summary>
    void LedRing(Vector3 c0, Vector3 n, float r0, float r1, float shift, float drift, float dim, int seg = 32, float bias = 0)
    {
        var (u, v) = Basis(n);
        float rm = (r0 + r1) / 2;
        var white = new Rgba(255, 255, 255);
        for (int k = 0; k < seg; k++)
        {
            float a0 = k * MathF.Tau / seg, a1 = (k + 1) * MathF.Tau / seg;
            var d0 = u * MathF.Cos(a0) + v * MathF.Sin(a0); var d1 = u * MathF.Cos(a1) + v * MathF.Sin(a1);
            var col = Mul(ChassisScene.RgbAt(k / (float)seg + shift, drift), dim);
            Poly([c0 + d0 * r0, c0 + d0 * r1, c0 + d1 * r1, c0 + d1 * r0], Mul(col, 0.9f), bias);
            if (dim >= 1) Line3(c0 + d0 * rm, c0 + d1 * rm, Rgba.Mix(col, white, 0.55f), 1.1f, bias + 0.01f);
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
        float shift = colorShift, drift = _t * 0.22f;
        var frameCol = kind == FanKind.Delta ? new Rgba(22, 24, 28) : new Rgba(26, 28, 34);
        _noDepth++;     // ventoinha é vazada: o ar que passa por ela continua aparecendo
        Group(c0);
        if (rgb) LedRing(far, nAx, R * 0.9f, R, shift, drift, 0.6f, 24);
        // Moldura (plástico preto, um pouco translúcida para o anel de trás aparecer)
        Box(c0 - half, c0 + half, frameCol.Alpha(rgb ? 0.78f : 0.97f), hit, new Rgba(60, 64, 72, 150), 0, 0.6f, null, 0.35f);
        var (u, v) = Basis(axis);
        // Abertura redonda e furos dos parafusos
        Disc3(near, nAx, R * 0.98f, (rgb ? new Rgba(10, 12, 16) : new Rgba(8, 9, 11)).Alpha(rgb ? 0.55f : 0.9f), 28);
        foreach (var (su, sv) in Corners)
            Disc3(near + (u * su + v * sv) * size * 0.415f, nAx, size * 0.03f, new Rgba(4, 5, 7), 8, 0.02f);
        // Pás: translúcidas (RGB) ou pretas grossas (Delta). Rápido = borrão em disco
        int nb = kind == FanKind.Delta ? 7 : 9;
        float blur = Math.Clamp((rpm - 600) / 1800f, 0, 0.8f);
        if (blur > 0.05f) Disc3(near, nAx, R * 0.92f, (rgb ? new Rgba(200, 210, 225) : new Rgba(40, 44, 50)).Alpha(0.10f + blur * 0.12f), 28, 0.03f);
        Span<Vector3> pts = stackalloc Vector3[10];
        float r0 = R * 0.33f, r1 = R * 0.93f, sweep = kind == FanKind.Delta ? 0.55f : 0.7f, back = kind == FanKind.Delta ? 1.25f : 1;
        for (int b = 0; b < nb; b++)
        {
            float a0 = (angle + b * 360f / nb) * MathF.PI / 180;
            for (int q = 0; q <= 4; q++) { float t = q / 4f, rr = r0 + (r1 - r0) * t, a = a0 + sweep * t; pts[q] = near + (u * MathF.Cos(a) + v * MathF.Sin(a)) * rr; }
            for (int q = 4; q >= 0; q--) { float t = q / 4f, rr = r0 + (r1 - r0) * t, a = a0 + sweep * t - (0.28f + 0.22f * t) * back; pts[9 - q] = near + (u * MathF.Cos(a) + v * MathF.Sin(a)) * rr; }
            var bc = kind == FanKind.Delta ? new Rgba(30, 33, 38, 235) : Rgba.Mix(new Rgba(215, 225, 235), ChassisScene.RgbAt(b * 3 / 32f + shift, drift), 0.35f).Alpha(0.22f * (1 - blur * 0.6f));
            Poly(pts, bc, 0.04f, kind == FanKind.Delta ? new Rgba(70, 76, 86, 160) : null, 0.7f);
        }
        // Miolo
        Disc3(near + nAx * 0.4f, nAx, R * 0.31f, kind == FanKind.Delta ? new Rgba(18, 19, 22) : new Rgba(225, 230, 238, 235), 18, 0.06f, 0.2f);
        if (kind == FanKind.Delta)
        {
            Disc3(near + nAx * 0.6f, nAx, R * 0.2f, new Rgba(48, 52, 60), 16, 0.07f);
            Text3("DELTA", near + nAx * 0.8f, new Rgba(220, 225, 232), 4.2f, HudFont.MonoBold, 0.08f);
        }
        else
        {
            // Anel do miolo (cada pedaço com a sua cor)
            var c1 = near + nAx * 0.6f;
            var prev = c1 + u * (R * 0.31f);
            for (int k = 1; k <= 16; k++)
            {
                float a = k * MathF.Tau / 16;
                var cur = c1 + (u * MathF.Cos(a) + v * MathF.Sin(a)) * (R * 0.31f);
                Line3(prev, cur, ChassisScene.RgbAt((k - 1) * 2 / 32f + shift, drift).Alpha(0.8f), 1.2f, 0.07f);
                prev = cur;
            }
        }
        if (rgb)
        {
            // Anel de LED da frente + brilho em volta (bloom)
            LedRing(near + nAx * 0.3f, nAx, R * 0.88f, R * 1.02f, shift, drift, 1, 32, 0.08f);
            Glow3(near, R * 1.9f, ChassisScene.RgbAt(8 / 32f + shift, drift).Alpha(0.20f), 0.09f);
        }
        EndGroup();
        _noDepth--;
    }

    static readonly (int, int)[] Corners = { (1, 1), (1, -1), (-1, 1), (-1, -1) };

    static Vector3 V(float x, float y, float z) => new(x, y, z);

    // ================= Desenho =================

    public void Draw(IHudCanvas c, float h, ChassisData d, ScenePalette p)
    {
        _jobDone.Wait();      // o "filme" do quadro anterior (normalmente já terminou)
        var air = d.Air;
        _hit.Clear(); _tags.Clear();
        _nItems = 0; _nPool = 0; _depN = 0; _depLen = 0; _noDepth = 0; _grp = null;
        if (air != null)
        {
            if (_fanRpm.Length != air.Fans.Count) _fanRpm = new float[air.Fans.Count];
            for (int i = 0; i < air.Fans.Count; i++) _fanRpm[i] = air.Fans[i].RpmUsed;
        }
        _cpuRpm = d.CpuRpm ?? 0; _gpuRpm = d.GpuRpm ?? 0;
        _gaugeTarget = air?.PressurePa ?? 0;

        // Física: pede a montagem (a linha da física faz) e pega o retrato mais novo
        bool cfd = Physics && air != null;
        Snap? s = null;
        if (cfd)
        {
            Request(air!, d);
            if (Synchronous) { if (_req != _applied) SyncPump(0); }
            else { MarkActive(); EnsureWorker(); }
            s = LatestSnap();
            if (!s.Ready) s = null;
        }
        bool airOn = s != null && (On(CaseLayer.Fluxo) || On(CaseLayer.Termico));
        bool trayOn = s != null && (On(CaseLayer.Termico) || On(CaseLayer.Pressao));
        if (!trayOn) _trayLast = -1;
        if (!airOn) _airLast = -1;
        _airShow = _airLast;      // o ar pronto (montado durante o quadro anterior)
        _capture = airOn;

        // Câmera e enquadramento: o gabinete inteiro cabe na área acima do rodapé
        float footer = FooterHeight(Layers);
        float top = 6, availH = Math.Max(120, h - footer - top - 4), availW = W - 8;
        float yr = _yaw * MathF.PI / 180, pr = _pitch * MathF.PI / 180;
        _cyw = MathF.Cos(yr); _syw = MathF.Sin(yr); _cp = MathF.Cos(pr); _sp = MathF.Sin(pr);
        _k = 1; _ox = 0; _oy = 0;
        float bx0 = float.MaxValue, by0 = float.MaxValue, bx1 = float.MinValue, by1 = float.MinValue;
        bool smoke = On(CaseLayer.Fluxo) && Physics;
        for (int i = 0; i < 8; i++)
        {
            // Com a fumaça ligada, deixa espaço para o ar chegando pela frente e saindo em nuvem por cima e por trás
            var q = Pr(V((i & 1) != 0 ? CX + (smoke ? 60 : 18) : (smoke ? -45 : -4), (i & 2) != 0 ? CY + (smoke ? 50 : 14) : -14, (i & 4) != 0 ? CZ + (smoke ? 20 : 2) : -2));
            bx0 = Math.Min(bx0, q.x); by0 = Math.Min(by0, q.y); bx1 = Math.Max(bx1, q.x); by1 = Math.Max(by1, q.y);
        }
        _k = Math.Min(availW / (bx1 - bx0), availH / (by1 - by0));
        _ox = 4 + (availW - (bx1 - bx0) * _k) / 2 - bx0 * _k;
        _oy = top + (availH - (by1 - by0) * _k) / 2 - by0 * _k;

        _noDepth++;               // o fundo do gabinete não esconde o ar (dá para ver a nuvem saindo por trás)
        DrawShellBack(p);
        _noDepth--;
        if (On(CaseLayer.Termico) && !cfd) DrawHeat(d, air, p);
        if (trayOn && _trayLast >= 0)
        {
            ref var it = ref Add(Back + 8);    // mapas da bandeja: em cima da placa, embaixo das peças
            it.Op = Op.Image; it.Img = _tray[_trayLast];
        }
        DrawParts(d, p);
        if (air != null)
            for (int i = 0; i < air.Fans.Count; i++) DrawCaseFan(i, air.Fans[i], p);
        DrawShellFront(air, p);
        if (air != _pathsAir) { _paths = BuildPaths(air); _pathsAir = air; }
        if (On(CaseLayer.Fluxo) && !cfd) DrawFlow(_paths, air, p);
        if (On(CaseLayer.Pressao) && air != null) DrawPressure(_paths, air, p);
        if (On(CaseLayer.Cfm) && air != null) DrawCfm(air, p);
        if (airOn)
        {
            ref var it = ref Add(-Back - 1);   // o ar: por cima das peças (as da frente já o esconderam), embaixo do vidro
            it.Op = Op.Image; it.Img = null;
        }
        DrawGlass(air, p);

        // Ar e mapas: montados na outra linha enquanto esta desenha as peças (ficam para o próximo quadro)
        var cam = CurrentCam;
        float scale = Math.Clamp(c.PixelScale * AirResolution, 0.25f, MaxAirScale);
        var trayLayers = Layers & (CaseLayer.Termico | CaseLayer.Pressao);
        bool trayDirty = trayOn && (_trayLast < 0 || !_trayCam.Same(cam) || _trayLayers != trayLayers || _trayH != h || _trayScale != scale
            || (s != _traySnap && (_t - _trayT >= 0.1f || _t < _trayT)));
        if (s != null && (airOn || trayDirty))
        {
            float ahead = 0;
            if (!Synchronous && s.Stamp != 0)
                ahead = (float)Math.Clamp((Stopwatch.GetTimestamp() - s.Stamp) / (double)Stopwatch.Frequency, 0, 0.1) * Slow;
            var fmt = c.ImageFormat;
            _jobSnap = s; _jobCam = cam; _jobAhead = ahead; _jobT = _t; _jobH = h;
            _jobScale = scale;
            _jobStyle = Style; _jobLayers = Layers; _jobAir = airOn;
            _jobTray = trayDirty ? (_trayLast == 0 ? 1 : 0) : -1;
            if (trayDirty) { _trayCam = cam; _traySnap = s; _trayT = _t; _trayH = h; _trayScale = scale; _trayLayers = trayLayers; }
            _jobAirIdx = _airShow == 0 ? 1 : 0;
            _jobPremul = fmt.premultiplied; _jobSwap = fmt.swapRB;
            StartAirJob();
            if (Synchronous) _airShow = _airLast;   // sem a outra linha: a deste quadro já está pronta
        }

        Flush(c);

        if (Selected != null && _hit.TryGetValue(Selected, out var sel))
        {
            float pulse = 0.55f + 0.45f * MathF.Sin(_t * 5);
            c.StrokeRound(sel.x - 4, sel.y - 4, sel.w + 8, sel.h + 8, 8, p.Yellow.Alpha(0.35f * pulse), 6);
            c.StrokeRound(sel.x - 4, sel.y - 4, sel.w + 8, sel.h + 8, 8, p.Yellow, 1.6f);
        }
        if (cfd && s == null)
            c.Text("Calculando o ar…", 0, top + availH * 0.5f - 9, W, 18, p.SubText, 9.5f, HudFont.MonoBold, 0);
        DrawHud(c, air, s, p);
        PlaceTags(c, p, top + availH);
        DrawFooter(c, h - footer, d, air, s, p);
    }

    // ---------- Gabinete (Hayom, por dentro preto) ----------
    // Medidas e posições tiradas das fotos e do vídeo do gabinete do Júlio (traseira à esquerda, frente à direita).

    static readonly Rgba Black1 = new(14, 15, 18), Black2 = new(22, 24, 28), Metal = new(92, 98, 108), Rubber = new(6, 7, 9);

    void DrawShellBack(ScenePalette p)
    {
        // Bandeja da placa-mãe (fundo), chão e traseira por dentro: aço preto
        QuadZ(0, 0, 0, CX, CY, new Rgba(17, 18, 22), fixedZ: Back, grad: 0.35f);
        Poly([V(0, 0, 0), V(0, 0, CZ), V(CX, 0, CZ), V(CX, 0, 0)], new Rgba(20, 21, 25), fixedZ: Back + 1, grad: 0.3f);
        // Furos de passar cabo com borracha (à direita da placa) e pontos de abraçadeira
        Span<Vector3> rr = stackalloc Vector3[16];
        foreach (var (y0, y1) in Grommets)
        {
            Poly(RoundRect(rr, 288, y0, 308, y1, 0.3f, 7), Rubber, edge: new Rgba(44, 48, 56), edgeW: 1, fixedZ: Back + 1.5f);
            Line3(V(292, y0 + 4, 0.4f), V(292, y1 - 4, 0.4f), new Rgba(40, 44, 52), 1, fixedZ: Back + 1.6f);
        }
        for (int k = 0; k < 6; k++) Poly(RoundRect(rr, 318, 60 + k * 62, 324, 70 + k * 62, 0.3f, 2), Rubber, fixedZ: Back + 1.5f);
        // Furos do chão (ventilação) perto da frente
        for (int k = 0; k < 8; k++) Line3(V(250 + k * 9, 0.3f, 160), V(250 + k * 9, 0.3f, 190), new Rgba(6, 6, 8), 2, fixedZ: Back + 1.6f);

        if (Facing(V(0, CY / 2, CZ / 2), Vector3.UnitX))
        {
            QuadX(0, 0, CY, 0, CZ, new Rgba(16, 17, 20), fixedZ: Back + 2, grad: 0.3f);
            // 7 tampas de slot PCI com fendas de ventilação
            for (int k = 0; k < 7; k++)
            {
                float y = 104 + k * 13.5f;
                QuadX(0.5f, y, y + 11, 16, 124, new Rgba(30, 32, 37), edge: new Rgba(50, 54, 62), fixedZ: Back + 3, grad: 0.2f);
                for (int s = 0; s < 6; s++) Line3(V(0.6f, y + 3, 30 + s * 15), V(0.6f, y + 8, 30 + s * 15), Rubber, 1.6f, fixedZ: Back + 3.1f);
            }
            // Espelho traseiro da placa (portas)
            QuadX(0.5f, 322, 421, 2, 46, new Rgba(58, 62, 70), edge: Metal, fixedZ: Back + 3, grad: 0.25f);
            for (int k = 0; k < 6; k++) QuadX(0.6f, 330 + k * 14, 340 + k * 14, 10, 36, new Rgba(10, 11, 13), fixedZ: Back + 3.1f);
        }
        var edgeCol = new Rgba(60, 64, 72, 160);
        Line3(V(0, 0, 0), V(CX, 0, 0), edgeCol, 1, fixedZ: Back + 4);
        Line3(V(0, CY, 0), V(CX, CY, 0), edgeCol, 1, fixedZ: Back + 4);
        Line3(V(0, 0, 0), V(0, CY, 0), edgeCol, 1, fixedZ: Back + 4);
        Line3(V(CX, 0, 0), V(CX, CY, 0), edgeCol, 1, fixedZ: Back + 4);
        Line3(V(0, 0, 0), V(0, 0, CZ), edgeCol, 1, fixedZ: Back + 4);
        Line3(V(0, CY, 0), V(0, CY, CZ), edgeCol, 1, fixedZ: Back + 4);

        DrawBoardFlat(p);
    }

    static readonly (float, float)[] Grommets = { (360f, 412f), (262f, 330f), (172f, 236f) };

    /// <summary>Retângulo de cantos redondos (16 pontos) no plano z.</summary>
    static ReadOnlySpan<Vector3> RoundRect(Span<Vector3> o, float x0, float y0, float x1, float y1, float z, float r)
    {
        int n = 0;
        void Arc(Span<Vector3> o, float cx, float cy, float a0)
        {
            for (int k = 0; k <= 3; k++) { float a = a0 + k * MathF.PI / 6; o[n++] = V(cx + MathF.Cos(a) * r, cy + MathF.Sin(a) * r, z); }
        }
        Arc(o, x1 - r, y0 + r, -MathF.PI / 2); Arc(o, x1 - r, y1 - r, 0); Arc(o, x0 + r, y1 - r, MathF.PI / 2); Arc(o, x0 + r, y0 + r, MathF.PI);
        return o[..16];
    }

    /// <summary>ROG STRIX B550-F GAMING WIFI II: placa preta com trilhas, slots, choques e textos (tudo encostado na bandeja).</summary>
    void DrawBoardFlat(ScenePalette p)
    {
        const float z = 1.6f;
        float o = Back + 5;
        Span<Vector3> rr = stackalloc Vector3[16];
        QuadZ(z, 28, 116, 272, 421, new Rgba(21, 23, 28), edge: new Rgba(44, 48, 56), fixedZ: o, grad: 0.25f);
        // Desenho de "trilhas" da ROG (linhas em ângulo) e furos dos parafusos
        for (int k = 0; k < 9; k++) Line3(V(70 + k * 22, 120, z + 0.1f), V(30 + k * 22, 200, z + 0.1f), new Rgba(34, 37, 44), 1, fixedZ: o + 0.1f);
        foreach (var (x, y) in Screws)
            Poly(RoundRect(rr, x - 3, y - 3, x + 3, y + 3, z + 0.1f, 2.9f), new Rgba(150, 150, 140), fixedZ: o + 0.2f);
        // Soquete AM4 (fica embaixo do cooler)
        QuadZ(z + 0.1f, 112, 300, 188, 378, new Rgba(40, 43, 50), edge: Metal.Alpha(0.6f), fixedZ: o + 0.3f);
        // 4 slots de memória (2 ocupados)
        foreach (var x in RamSlots)
        {
            QuadZ(z + 0.1f, x - 2.6f, 268, x + 2.6f, 409, new Rgba(46, 50, 58), fixedZ: o + 0.4f);
            QuadZ(z + 0.2f, x - 3, 405, x + 3, 412, new Rgba(70, 74, 82), fixedZ: o + 0.5f);
        }
        // Slots PCIe: x16 de cima (blindado, embaixo da placa de vídeo), x16 de baixo e x1
        QuadZ(z + 0.1f, 42, 232, 132, 241, new Rgba(150, 156, 166), fixedZ: o + 0.4f);
        QuadZ(z + 0.1f, 42, 146, 132, 154, new Rgba(52, 56, 64), edge: new Rgba(90, 96, 106), fixedZ: o + 0.4f);
        QuadZ(z + 0.1f, 42, 214f, 70, 221f, new Rgba(52, 56, 64), fixedZ: o + 0.4f);
        QuadZ(z + 0.1f, 42, 126f, 70, 133f, new Rgba(52, 56, 64), fixedZ: o + 0.4f);
        // Choques do VRM em volta do soquete
        var choke = new Rgba(64, 68, 76); var chokeEdge = new Rgba(90, 94, 102);
        for (int k = 0; k < 8; k++) QuadZ(z + 0.2f, 70 + k * 13, 386, 80 + k * 13, 396, choke, edge: chokeEdge, fixedZ: o + 0.5f);
        for (int k = 0; k < 6; k++) QuadZ(z + 0.2f, 56, 300 + k * 14, 66, 310 + k * 14, choke, edge: chokeEdge, fixedZ: o + 0.5f);
        // Capacitores dourados do áudio (canto de baixo, perto da traseira)
        for (int k = 0; k < 6; k++) Poly(RoundRect(rr, 34 + (k % 3) * 9, 124 + (k / 3) * 10, 40 + (k % 3) * 9, 130 + (k / 3) * 10, z + 0.2f, 2.9f), new Rgba(190, 150, 70), fixedZ: o + 0.5f);
        Text3("SupremeFX", V(48, 145, z + 0.3f), new Rgba(150, 156, 166, 160), 3.2f, HudFont.Mono, fixedZ: o + 0.6f);
        // Portas SATA na borda da frente (de lado)
        for (int k = 0; k < 4; k++) QuadZ(z + 0.2f, 264, 126 + k * 11, 272, 134 + k * 11, new Rgba(30, 32, 36), edge: new Rgba(80, 84, 92), fixedZ: o + 0.5f);
        Text3("ROG STRIX B550-F GAMING WIFI II", V(150, 120.5f, z + 0.3f), new Rgba(170, 176, 186, 170), 3.6f, HudFont.MonoBold, fixedZ: o + 0.6f);
    }

    static readonly (float, float)[] Screws = { (36f, 412f), (36f, 124f), (166f, 412f), (264f, 412f), (264f, 124f), (166f, 124f) };
    static readonly float[] RamSlots = { 197f, 206.5f, 216f, 225.5f };

    void DrawShellFront(AirflowResult? air, ScenePalette p)
    {
        // Pés
        foreach (var x in new[] { 30f, CX - 60 })
            foreach (var zz in new[] { 14f, CZ - 30 })
                Box(V(x, -12, zz), V(x + 40, 0, zz + 18), new Rgba(26, 27, 31));
        // Frente preta inclinada com a faixa RGB na diagonal (Hayom)
        Box(V(CX, -6, -2), V(CX + 16, CY + 10, CZ + 2), Black1, edge: new Rgba(60, 64, 72, 140), grad: 0.45f);
        var white = new Rgba(255, 255, 255);
        if (Facing(V(CX + 16, CY / 2, CZ / 2), Vector3.UnitX))
        {
            const int n = 24;
            var s0 = V(CX + 16.5f, 40, 36); var s1 = V(CX + 16.5f, CY - 26, 152);
            for (int k = 0; k < n; k++)
            {
                var a = Vector3.Lerp(s0, s1, k / (float)n); var b = Vector3.Lerp(s0, s1, (k + 1f) / n);
                var col = ChassisScene.RgbAt(k / (float)n, _t * 0.15f);
                Line3(a, b, col.Alpha(0.22f), 9, 1);
                Line3(a, b, col, 2.8f, 1.1f);
                Line3(a, b, Rgba.Mix(col, white, 0.6f), 0.9f, 1.2f);
            }
            Glow3(Vector3.Lerp(s0, s1, 0.5f), 120, ChassisScene.RgbAt(0.5f, _t * 0.15f).Alpha(0.10f), 1.3f);
        }
        else
        {
            // De dentro não se vê a frente, mas a luz da faixa escapa pela fresta entre o vidro e a frente
            const int n = 18;
            for (int k = 0; k < n; k++)
            {
                var a = V(CX + 2, 50 + k * (CY - 90) / n, CZ + 3); var b = V(CX + 2, 50 + (k + 1) * (CY - 90) / n, CZ + 3);
                var col = ChassisScene.RgbAt(k / (float)n, _t * 0.15f);
                Line3(a, b, col.Alpha(0.18f), 8, 1);
                Line3(a, b, col.Alpha(0.85f), 2.2f, 1.1f);
            }
        }
        // Moldura interna da frente com furos quadrados (canto de cima, perto do vidro)
        Box(V(402, 318, 150), V(419, 436, 198), Black2, edge: new Rgba(60, 64, 72, 140));
        if (Facing(V(410, 377, 198), Vector3.UnitZ))
            for (int k = 0; k < 5; k++) QuadZ(198.4f, 406, 326 + k * 22, 415, 340 + k * 22, Rubber, 0.5f);
        // Tampa inclinada do HD (canto de baixo, na frente)
        Prism([(318, 0), (396, 0), (396, 112), (364, 112)], 28, 199, Black2, edge: new Rgba(60, 64, 72, 140));
        // Topo: chapa com a tela magnética (o RGB das ventoinhas aparece por baixo) e parafusos
        Box(V(-2, CY, -2), V(CX, CY + 10, CZ + 2), Black1.Alpha(0.55f), "filtro", new Rgba(60, 64, 72, 140), grad: 0.2f);
        bool filtered = air?.Fans.Any(f => f.Fan.Filter) ?? true;
        if (Facing(V(CX / 2, CY + 10, CZ / 2), Vector3.UnitY))
        {
            Group(V(CX / 2, CY + 10.4f, CZ / 2));     // os furinhos saem todos juntos (uma chamada só)
            if (filtered)
                for (int r = 0; r < 11; r++)
                {
                    float zz = 18 + r * 15;
                    for (int k = 0; k < 24; k++)
                        Dot3(V(30 + k * 14 + (r % 2) * 7, CY + 10.4f, zz), 1.6f, new Rgba(4, 4, 6, 230), 0, 0.5f);
                }
            foreach (var x in TopScrews) Dot3(V(x, CY + 10.5f, CZ - 4), 1.8f, new Rgba(90, 94, 102), 0, 0.6f);
            EndGroup();
        }
    }

    static readonly float[] TopScrews = { 10f, 100f, 210f, 320f, 405f };

    void DrawGlass(AirflowResult? air, ScenePalette p)
    {
        var tint = new Rgba(70, 90, 120);
        if (On(CaseLayer.Pressao) && air != null) tint = air.PressurePa < -0.4f ? p.Sky : air.PressurePa > 0.4f ? p.Lime : p.Teal;
        float a = On(CaseLayer.Pressao) ? 0.07f : 0.05f;
        const float zg = CZ + 1, b = 11;
        float z0 = -Back;
        // Vidro escuro com a borda preta pintada
        QuadZ(zg, b, b, CX - b, CY - b, tint.Alpha(a), fixedZ: z0);
        var edge = new Rgba(8, 9, 11, 235);
        _noDepth++;        // a borda pintada fica na frente do ar (não precisa esconder nada)
        QuadZ(zg, -1, -6, CX, b, edge, fixedZ: z0 + 1);
        QuadZ(zg, -1, CY - b, CX, CY + 1, edge, fixedZ: z0 + 1);
        QuadZ(zg, -1, b, b, CY - b, edge, fixedZ: z0 + 1);
        QuadZ(zg, CX - b, b, CX, CY - b, edge, fixedZ: z0 + 1);
        _noDepth--;
        foreach (var (x, y) in GlassScrews) Dot3(V(x, y, zg + 0.3f), 2.2f, new Rgba(70, 74, 82), 0, 0);
        // Reflexo (faixa clara na diagonal)
        Poly([V(70, CY - b, zg), V(150, CY - b, zg), V(60, b, zg), V(b, b, zg), V(b, 80, zg)], new Rgba(255, 255, 255, 10), fixedZ: z0 + 2, grad: 0.5f);
        Line3(V(-1, -6, zg), V(CX, -6, zg), new Rgba(70, 74, 82), 1.2f, fixedZ: z0 + 3);
        Line3(V(-1, CY + 1, zg), V(CX, CY + 1, zg), new Rgba(70, 74, 82), 1.2f, fixedZ: z0 + 3);
    }

    static readonly (float, float)[] GlassScrews = { (5f, 5f), (CX - 6, 5f), (5f, CY - 6), (CX - 6, CY - 6) };

    // ---------- Peças ----------

    static string Join(string? a, string? b, string? c = null)
    {
        var s = a ?? "";
        if (!string.IsNullOrEmpty(b)) s = s.Length > 0 ? s + " · " + b : b;
        if (!string.IsNullOrEmpty(c)) s = s.Length > 0 ? s + " · " + c : c;
        return s;
    }

    void DrawParts(ChassisData d, ScenePalette p)
    {
        static string T(float? v) => v is float f && !float.IsNaN(f) ? $"{f:0}°C" : "--°C";
        static string Rp(float? v) => v is float f && !float.IsNaN(f) ? $"{f:0} RPM" : "-- RPM";
        bool heat = On(CaseLayer.Termico), flow = On(CaseLayer.Fluxo);
        var white = new Rgba(235, 238, 242);
        Span<Vector3> rr = stackalloc Vector3[16];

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
        Prism([(28, 322), (64, 336), (64, 421), (28, 421)], 2, 36, new Rgba(34, 36, 42), edge: new Rgba(110, 116, 126, 150), grad: 0.45f);
        if (Facing(V(46, 372, 36), Vector3.UnitZ))
        {
            for (int k = 0; k < 4; k++) Line3(V(30, 340 + k * 7, 36.3f), V(62, 352 + k * 7, 36.3f), new Rgba(120, 126, 136, 200), 1, 0.1f);
            Text3("ROG", V(46, 395, 36.4f), new Rgba(200, 205, 212), 5.5f, HudFont.Title, 0.2f);
            Text3("STRIX", V(46, 385, 36.4f), new Rgba(200, 60, 50), 4, HudFont.MonoBold, 0.2f);
        }
        EndGroup();
        // Dissipador do chipset com "STRIX" (vermelho e prata)
        Group(V(216, 160, 7));
        Prism([(182, 136), (252, 136), (252, 168), (232, 184), (182, 184)], 2, 12, new Rgba(44, 47, 54), edge: new Rgba(120, 126, 136, 160), grad: 0.4f);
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
        if (heat) Tag(ShowNames ? $"SSD {T(d.SsdT)}" : T(d.SsdT), V(92, 262, 8), ChassisScene.HeatColor(d.SsdT ?? 35), 2);
        if (heat && d.BoardT is float bt) Tag(ShowNames ? $"VRM {bt:0}°C" : $"{bt:0}°C", V(126, 418, 28), ChassisScene.HeatColor(bt), 1);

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
                    var col = ChassisScene.RgbAt(q / 12f, _t * 0.3f);
                    QuadZ(40.4f, x + 0.5f, 274 + q * 10.7f, x + 6.5f, 284 + q * 10.7f, col, 0.1f);
                    Line3(V(x + 7.2f, 275 + q * 10.7f, 36), V(x + 7.2f, 283 + q * 10.7f, 36), col, 2.2f, 0.12f);
                }
                Glow3(V(x + 3.5f, 338, 40), 70, ChassisScene.RgbAt(0.4f, _t * 0.3f).Alpha(0.16f), 0.2f, null, 1.6f);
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
            Prism([(4, 197), (220, 197), (244, 213), (244, 231), (4, 231)], 10, 116, gc, "gpu", new Rgba(80, 84, 92, 170), 0.45f);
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
            var tag = Join(ShowNames ? d.GpuName : null, heat ? T(d.GpuT) : null, flow && ShowFanSpeeds ? Rp(d.GpuRpm) : null);
            if (tag.Length > 0) Tag(tag, V(124, 195, 116), heat ? ChassisScene.HeatColor(d.GpuT ?? 40) : p.Orange, 2, below: true);
        }

        // ----- Cooler torre (DeepCool): aletas, tampa lateral com moldura RGB e ventoinha RGB na frente -----
        Group(V(149, 330, 71));
        var finCol = heat ? Rgba.Mix(new Rgba(70, 74, 82), ChassisScene.HeatColor(d.CpuT ?? 40), 0.35f) : new Rgba(70, 74, 82);
        Box(V(128, 300, 2), V(170, 340, 12), new Rgba(170, 160, 150), edge: new Rgba(200, 196, 190, 150));   // base
        Box(V(124, 255, 12), V(174, 405, 131), finCol, "cpu", new Rgba(110, 116, 126, 120), grad: 0.35f);
        foreach (var (fx, nx) in FinSides)
            if (Facing(V(fx, 330, 71), new Vector3(nx, 0, 0)))
                for (float y = 258; y < 404; y += 3) Line3(V(fx + nx * 0.3f, y, 14), V(fx + nx * 0.3f, y, 129), new Rgba(30, 32, 36, 200), 0.9f, 0.1f);
        if (Facing(V(149, 405, 71), Vector3.UnitY))
            for (int k = 0; k < 4; k++) Dot3(V(134 + k * 10, 405.4f, 40 + k * 18), 3, new Rgba(190, 120, 70), 0, 0.1f);   // pontas dos heatpipes
        if (Facing(V(149, 330, 132), Vector3.UnitZ))
        {
            // Tampa preta com a moldura RGB e a barra do meio (como nas fotos)
            QuadZ(131.5f, 125, 256, 173, 404, new Rgba(12, 13, 16), 0.1f, new Rgba(50, 54, 62), null, 0.4f);
            var corners = RoundRect(rr, 129, 260, 169, 400, 132, 5);
            for (int k = 0; k < corners.Length; k++)
            {
                var a = corners[k]; var b = corners[(k + 1) % corners.Length];
                var col = ChassisScene.RgbAt(k / (float)corners.Length, _t * 0.2f);
                Line3(a, b, col.Alpha(0.25f), 7, 0.2f);
                Line3(a, b, col, 2.4f, 0.25f);
                Line3(a, b, Rgba.Mix(col, white, 0.6f), 0.8f, 0.3f);
            }
            for (int s = 0; s < 2; s++)
            {
                float y0 = s == 0 ? 268 : 337, y1 = s == 0 ? 323 : 392;
                var col = ChassisScene.RgbAt(s == 0 ? 0.2f : 0.7f, _t * 0.2f);
                Line3(V(152, y0, 132), V(152, y1, 132), col.Alpha(0.25f), 6, 0.2f);
                Line3(V(152, y0, 132), V(152, y1, 132), col, 2.2f, 0.25f);
            }
            Text3("DEEPCOOL", V(149, 330, 132.2f), white.Alpha(0.85f), 3.4f, HudFont.MonoBold, 0.3f);
            Glow3(V(149, 330, 132), 110, ChassisScene.RgbAt(0.4f, _t * 0.2f).Alpha(0.14f), 0.35f, null, 2.2f);
        }
        EndGroup();
        Fan3(V(186.5f, 330, 71), Vector3.UnitX, 120, 25, _cpuAngle, FanKind.CoolerRgb, "cpu", p, 0.3f, _cpuRpm);
        if (heat || flow)
        {
            var tag = Join(ShowNames ? d.CpuName : null, heat ? T(d.CpuT) : null, flow && ShowFanSpeeds ? Rp(d.CpuRpm) : null);
            if (tag.Length > 0) Tag(tag, V(149, 405, 131), heat ? ChassisScene.HeatColor(d.CpuT ?? 40) : p.Sky, 3);
        }

        // ----- Fonte Powells PK-550 (sem tampa, ventoinha para baixo) -----
        Group(V(81, 46, 101));
        Box(V(6, 3, 26), V(156, 89, 176), new Rgba(20, 21, 24), "psu", new Rgba(70, 74, 82, 160), grad: 0.35f);
        if (Facing(V(81, 46, 176), Vector3.UnitZ))
        {
            // "W" listrado branco
            Span<Vector3> wp = stackalloc Vector3[PsuW.Length];
            for (int i = 0; i < PsuW.Length; i++) wp[i] = V(PsuW[i].Item1, PsuW[i].Item2, 176.4f);
            Poly(wp, white.Alpha(0.92f), 0.1f);
            for (int s = 0; s < 8; s++) Line3(V(10, 35 + s * 5.4f, 176.6f), V(56, 35 + s * 5.4f, 176.6f), new Rgba(20, 21, 24), 1.1f, 0.15f);
            Text3("PK-550", V(110, 62, 176.6f), white, 9.5f, HudFont.Title, 0.2f);
            Text3("POWELLS", V(110, 40, 176.6f), white, 8.5f, HudFont.Title, 0.2f);
            QuadZ(176.5f, 140, 14, 154, 34, new Rgba(210, 214, 222, 200), 0.12f);   // etiqueta
        }
        EndGroup();

        // ----- HD 3,5" com um disco de 2,5" em cima (como no vídeo) -----
        Group(V(243, 18, 101));
        Box(V(170, 3, 50), V(317, 29, 152), new Rgba(52, 55, 60), "hdd", new Rgba(110, 116, 126, 170), grad: 0.45f);
        Box(V(204, 29, 72), V(304, 36, 142), new Rgba(22, 23, 27), edge: new Rgba(90, 94, 102, 160), grad: 0.3f);
        if (Facing(V(254, 36, 107), Vector3.UnitY))
        {
            QuadY(36.4f, 222, 80, 292, 132, new Rgba(232, 234, 238), 0.1f);
            for (int k = 0; k < 10; k++) Line3(V(232 + k * 2.6f, 36.6f, 112), V(232 + k * 2.6f, 36.6f, 126), new Rgba(30, 30, 34), k % 3 == 0 ? 1.2f : 0.6f, 0.15f);
            Text3("HD 3,5\"", V(268, 36.7f, 98), new Rgba(30, 32, 36), 4.5f, HudFont.MonoBold, 0.2f);
        }
        EndGroup();

        // ----- Cabos (do jeito que aparecem nas fotos) -----
        DrawCables();
    }

    static readonly (float, float)[] FinSides = { (124f, -1f), (174f, 1f) };
    static readonly (float, float)[] PsuW = { (12, 76), (21, 76), (27, 50), (33, 70), (39, 50), (45, 76), (54, 76), (43, 32), (36, 32), (33, 44), (30, 32), (23, 32) };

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
        if (f.Fixed) Glow3(V(c0.X, c0.Y, 1), 150, ChassisScene.RgbAt(i * 0.17f + 0.25f, _t * 0.22f).Alpha(0.13f), fixedZ: Back + 7.2f);

        if (Layers == CaseLayer.Termico || Layers == CaseLayer.Nenhuma) return;
        string? name = ShowNames ? f.Side switch { CaseSide.Frente => "FRENTE", CaseSide.Tras => f.Name.ToUpperInvariant(), CaseSide.Topo => "TOPO", _ => "FUNDO" } : null;
        string? speed = On(CaseLayer.Fluxo) && ShowFanSpeeds ? (ff.Rpm is float r ? $"{r:0} RPM" : f.Fixed ? "12 V" : "-- RPM") : null;
        string? extra = On(CaseLayer.Cfm) ? $"{ChassisScene.F(ff.Cfm, "0")} CFM" : On(CaseLayer.Pressao) ? (f.Intake ? "entra" : "sai") : null;
        var text = Join(name, speed, extra);
        if (text.Length > 0)
            Tag(text, c0 - inward * (th / 2) + (f.Side == CaseSide.Topo ? V(0, 8, 0) : V(0, -f.SizeMm * 0.5f, 0)), color, f.Side == CaseSide.Topo ? 4 : 3);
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

    List<Path3> _paths = new();
    AirflowResult? _pathsAir;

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

    // ---------- Camada: fluxo de ar sem a física (correntes 3D + pontinhos) ----------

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

    // ---------- Cores do ar ----------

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

    /// <summary>Cor do ar: escala do ambiente até ambiente + 10 °C (o ar esquenta pouco; as peças têm a escala delas).</summary>
    static Rgba AirColor(float t, float amb) => ChassisScene.HeatColor(22 + Math.Clamp((t - amb) / AirSpan, 0, 1) * 63);
    const float AirSpan = 10;

    static Rgba PressureColor(float pa)
    {
        // Sem roxo nem rosa: azul (negativa) → verde-azulado (zero) → verde/amarelo (positiva)
        float x = Math.Clamp(pa / 10f, -1, 1);
        var neg = new Rgba(37, 99, 235); var mid = new Rgba(45, 212, 191); var pos = new Rgba(250, 204, 21);
        return x < 0 ? Rgba.Mix(mid, neg, -x) : Rgba.Mix(mid, pos, x);
    }

    // ---------- Camada: mapa térmico sem a física ----------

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
                QuadZ(3, x + 1, y + 1, x + cell - 1, y + cell - 1, col, fixedZ: Back + 8 + n++ * 0.0001f);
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
                if (!On(CaseLayer.Cfm) && ShowNames) Tag(g.name, at + n * 18, color, 1);
            }
        // Poeira entrando pelas frestas e pelas entradas sem filtro
        if (inward)
            foreach (var fp in paths)
            {
                if (!fp.Leak) continue;
                float off = fp.Slot < _phase.Length ? _phase[fp.Slot] * 0.6f % 18 : 0;
                for (float s = off; s < fp.Len * 0.7f; s += 18)
                {
                    var (x, y, _, _) = fp.At(s);
                    float j = MathF.Sin(s * 0.7f + _t * 3) * 3;
                    Dot3(V(x + j, y - j, 40 + ChassisScene.Hash((int)s) * 120), 1.8f, p.Yellow.Alpha(0.9f * (1 - s / (fp.Len * 0.7f))));
                }
            }
        foreach (var ff in air.Fans)
        {
            if (!ff.Fan.Intake || ff.Cfm <= 1) continue;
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
                Ring3(at, inw, r * (0.85f + 0.25f * tt), color.Alpha(alpha), 1.6f + ff.Cfm / 40f, 20, 0.5f);
            }
        }
        if (Math.Abs(air.LeakCfm) >= 0.5f)
            foreach (var g in ChassisScene.Gaps)
            {
                var at = V(g.u * CX, (1 - g.v) * CY, CZ / 2);
                float cfm = Math.Abs(air.LeakCfm) * g.share;
                string v = $"{ChassisScene.F(cfm, "0")} CFM";
                Tag(ShowNames ? $"{g.name} {v}" : v, at + new Vector3(g.nx, -g.ny, 0) * 18, air.LeakCfm > 0 ? p.Yellow : p.Lime, 1);
            }
    }

    // ---------- Etiquetas (sem sobrepor) ----------

    readonly List<(string text, Vector3 at, Rgba color, int prio, bool below)> _tags = new();
    readonly List<(float x, float y, float w, float h)> _placed = new();
    void Tag(string text, Vector3 at, Rgba color, int prio, bool below = false) => _tags.Add((text, at, color, prio, below));

    void PlaceTags(IHudCanvas c, ScenePalette p, float maxY)
    {
        var placed = _placed;
        placed.Clear();
        int hud = (On(CaseLayer.Pressao) ? 1 : 0) + (On(CaseLayer.Cfm) ? 1 : 0) + (On(CaseLayer.Termico) ? 1 : 0);
        if (hud > 0) placed.Add((0, 0, 150, 8 + Math.Min(2, hud) * 34));
        int maxTags = Layers == CaseLayer.Fluxo || Layers == CaseLayer.Nenhuma ? 6 : 7;
        // Mais importantes primeiro (ordenação estável: no empate fica a ordem pedida, e as etiquetas não pulam)
        for (int i = 1; i < _tags.Count; i++)
        {
            var cur = _tags[i];
            int j = i - 1;
            while (j >= 0 && _tags[j].prio < cur.prio) { _tags[j + 1] = _tags[j]; j--; }
            _tags[j + 1] = cur;
        }
        for (int i = 0; i < _tags.Count && i < maxTags; i++)
        {
            var (text, at, color, _, below) = _tags[i];
            var q = Pr(at);
            const float size = 6.2f;
            float w = text.Length * size * 0.62f + 8, h = size + 6;
            float x = Math.Clamp(q.x - w / 2, 2, W - w - 2), y0 = below ? q.y + 3 : q.y - h - 3;
            float y = y0;
            for (int tryN = 0; tryN < 7; tryN++)
            {
                float cand = y0 + (tryN % 2 == 1 ? 1 : -1) * ((tryN + 1) / 2) * (h + 2);
                cand = Math.Clamp(cand, 2, maxY - h);
                bool free = true;
                foreach (var r in placed)
                    if (x < r.x + r.w + 2 && x + w + 2 > r.x && cand < r.y + r.h + 1 && cand + h + 1 > r.y) { free = false; break; }
                y = cand;
                if (free) break;
            }
            placed.Add((x, y, w, h));
            if (MathF.Abs(y - y0) > 2) c.Line(q.x, q.y, Math.Clamp(q.x, x + 4, x + w - 4), y + (y > q.y ? 0 : h), color.Alpha(0.5f), 1);
            ChassisScene.Tag(c, text, x, y, color, p, -1, size);
        }
    }

    // ---------- Números no canto (um por camada) ----------

    void DrawHud(IHudCanvas c, AirflowResult? air, Snap? s, ScenePalette p)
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
        float inC = s != null ? s.InteriorC : air.InteriorC;
        if (On(CaseLayer.Termico)) Block($"≈{ChassisScene.F(inC, "0.0")}°C", "AR DENTRO DO GABINETE", ChassisScene.HeatColor(inC + 15));
    }

    // ---------- Rodapé (uma parte por camada ligada) ----------

    /// <summary>Régua de cores em poucos pedaços com degradê (em vez de dezenas de retângulos).</summary>
    static void Ramp(IHudCanvas c, float x, float y, float w, float h, Func<float, Rgba> color, int parts = 10)
    {
        for (int i = 0; i < parts; i++)
        {
            float x0 = x + w * i / parts, x1 = x + w * (i + 1) / parts + (i < parts - 1 ? 0.4f : 0);
            c.FillPolyLinear([x0, y, x1, y, x1, y + h, x0, y + h], x0, y, color(i / (float)parts), x1, y, color((i + 1) / (float)parts));
        }
    }

    void DrawFooter(IHudCanvas c, float y, ChassisData d, AirflowResult? air, Snap? s, ScenePalette p)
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
            if (s != null)
            {
                // Escala do estilo do ar: cor = temperatura
                float amb = s.Ambient, ex = s.ExhaustC, span = StyleSpan(amb, ex);
                float bx = x + 34, bw = w - 76;
                Ramp(c, bx, y + 1, bw, 6, t => StyleColor(t, amb, ex));
                c.StrokeRound(bx, y + 1, bw, 6, 2, p.Border, 1);
                c.Text($"{ChassisScene.F(amb, "0")}°C", x, y - 2, 32, 12, p.SubText, 7.5f, HudFont.Mono, 1);
                c.Text($"{ChassisScene.F(amb + span, "0")}°C", bx + bw + 3, y - 2, 36, 12, p.SubText, 7.5f, HudFont.Mono, -1);
                c.Text($"{StyleInfo[(int)Style].Hint} · ↻ redemoinho · câmera lenta 10×", x, y + 8, w, 11, p.SubText, 7.2f, HudFont.Body, 0);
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
            Ramp(c, bx, y, bw, 8, t => ChassisScene.HeatColor(22 + 63f * t), 12);
            c.StrokeRound(bx, y, bw, 8, 2, p.Border, 1);
            if (s != null)
                for (int q = 0; q <= 4; q++)
                {
                    float tx = bx + bw * q / 4f;
                    c.Text($"{ChassisScene.F(s.Ambient + AirSpan * q / 4f, "0")}°", tx - 15, y + 9, 30, 11, p.SubText, 8, HudFont.Mono, 0);
                }
            else
                foreach (var tv in HeatTicks)
                {
                    float tx = bx + bw * (tv - 22) / 63f;
                    c.Text($"{tv}°", tx - 15, y + 9, 30, 11, p.SubText, 8, HudFont.Mono, 0);
                }
            if (s != null) c.Text("temperatura do ar", bx, y + 19, bw, 10, p.SubText, 7.5f, HudFont.Body, -1);
            string sim = s != null ? $"simulação: ar sai a ≈{ChassisScene.F(s.ExhaustC, "0.0")}°C · " : "";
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
            c.FillPoly([mx, y + 12, mx - 5, y, mx + 5, y], pColor);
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

    static readonly int[] HeatTicks = { 25, 40, 55, 70, 85 };
}
