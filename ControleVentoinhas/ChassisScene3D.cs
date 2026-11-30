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
    const float Dist = 1500;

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
        if ((l & CaseLayer.Fluxo) != 0) h += 14;
        if ((l & CaseLayer.Termico) != 0) h += 30;
        if ((l & CaseLayer.Pressao) != 0) h += 50;
        if ((l & CaseLayer.Cfm) != 0) h += 36;
        return h;
    }

    // ---------- Animação e câmera ----------
    float _t, _idle = 99, _yaw = 26, _pitch = 17;
    readonly float[] _fanAngle = new float[12];
    float[] _fanRpm = Array.Empty<float>();
    float _cpuAngle, _cpuRpm, _gpuRpm;
    readonly float[] _phase = new float[16];
    readonly float[] _speed = new float[16];
    float _gauge = float.NaN, _gaugeTarget;

    /// <summary>Gira a câmera (graus). Depois de uns segundos parada ela volta a passear sozinha.</summary>
    public void Orbit(float dYaw, float dPitch)
    {
        _yaw = Math.Clamp(_yaw + dYaw, 4, 64);
        _pitch = Math.Clamp(_pitch + dPitch, 3, 40);
        _idle = 0;
    }

    public void Step(float dt)
    {
        dt = Math.Clamp(dt, 0, 0.1f);
        _t += dt; _idle += dt;
        if (_idle > 6)
        {
            float ty = 26 + 13 * MathF.Sin(_t * 0.21f), tp = 17 + 4 * MathF.Sin(_t * 0.13f);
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
            StepParticles(fl, simDt);
            _streamAge += dt;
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
    struct Particle { public Vector3 Pos; public float Age, Life; public bool Leak; }
    readonly Particle[] _parts = new Particle[360];
    bool _partsInit;
    readonly Random _rnd = new(7);
    float _streamAge = 99;
    readonly List<(Vector3[] pts, float[] temp, bool leak)> _streams = new();

    void Spawn(ref Particle q, CaseFluid fl, bool randomAge)
    {
        var ins = fl.Inlets;
        if (ins.Count == 0) { q.Life = 0; return; }
        float total = 0; foreach (var i in ins) total += i.flux;
        float r = (float)_rnd.NextDouble() * total;
        var pick = ins[^1];
        foreach (var i in ins) { r -= i.flux; if (r <= 0) { pick = i; break; } }
        var jitter = new Vector3((float)_rnd.NextDouble() - 0.5f, (float)_rnd.NextDouble() - 0.5f, (float)_rnd.NextDouble() - 0.5f) * 12;
        q.Pos = Vector3.Clamp(pick.pos + jitter, new Vector3(1), new Vector3(CaseFluid.LX - 1, CaseFluid.LY - 1, CaseFluid.LZ - 1));
        q.Leak = pick.leak;
        q.Life = 0.8f + (float)_rnd.NextDouble() * 0.6f;    // segundos de tempo simulado
        q.Age = randomAge ? (float)_rnd.NextDouble() * q.Life : 0;
    }

    void StepParticles(CaseFluid fl, float dt)
    {
        if (!_partsInit)
        {
            _partsInit = true;
            for (int i = 0; i < _parts.Length; i++)
            {
                Spawn(ref _parts[i], fl, true);
                // Já espalha pelo caminho
                for (float a = 0; a < _parts[i].Age; a += 0.006f) _parts[i].Pos += fl.Velocity(_parts[i].Pos) * 0.006f;
            }
        }
        for (int i = 0; i < _parts.Length; i++)
        {
            ref var q = ref _parts[i];
            var v1 = fl.Velocity(q.Pos);
            var mid = q.Pos + v1 * (dt * 0.5f);
            q.Pos += fl.Velocity(mid) * dt;
            q.Age += dt;
            bool outside = q.Pos.X < 0 || q.Pos.Y < 0 || q.Pos.Z < 0 || q.Pos.X > CaseFluid.LX || q.Pos.Y > CaseFluid.LY || q.Pos.Z > CaseFluid.LZ;
            if (outside || q.Age > q.Life || fl.IsSolidAt(q.Pos) || v1.LengthSquared() < 400) Spawn(ref q, fl, false);
        }
    }

    /// <summary>Linhas de corrente: seguem o vento calculado a partir de cada entrada de ar.</summary>
    void TraceStreams(CaseFluid fl)
    {
        _streams.Clear();
        var ins = fl.Inlets;
        var seeds = new List<(Vector3 p, bool leak)>();
        // Espalha as sementes pelas entradas (as de ventoinha e as frestas)
        var fanIns = ins.Where(i => !i.leak).ToList();
        for (int n = 0; n < 9 && fanIns.Count > 0; n++) seeds.Add((fanIns[(int)((n + 0.5f) / 9 * fanIns.Count)].pos, false));
        foreach (var grp in ins.Where(i => i.leak).GroupBy(i => (int)(i.pos.X / 60) * 1000 + (int)(i.pos.Y / 60)))
        {
            var l = grp.ToList();
            seeds.Add((l[l.Count / 2].pos, true));
        }
        // Ventoinha do cooler: o ar que ela empurra pelas aletas
        foreach (var dz in new[] { -30f, 0, 30 }) seeds.Add((new Vector3(205, 330 + dz * 0.6f, 69 + dz), false));
        foreach (var (p0, leak) in seeds)
        {
            var pts = new List<Vector3>(); var temps = new List<float>();
            var p = p0;
            for (int s = 0; s < 160; s++)
            {
                pts.Add(p); temps.Add(fl.Temperature(p));
                var v = fl.Velocity(p);
                float sp = v.Length();
                if (sp < 25) break;
                var mid = p + v / sp * 4;
                var v2 = fl.Velocity(mid);
                float sp2 = v2.Length();
                if (sp2 < 1) break;
                p += v2 / sp2 * 8;
                if (p.X < 0 || p.Y < 0 || p.Z < 0 || p.X > CaseFluid.LX || p.Y > CaseFluid.LY || p.Z > CaseFluid.LZ || fl.IsSolidAt(p)) { pts.Add(p); temps.Add(temps[^1]); break; }
            }
            if (pts.Count > 4) _streams.Add((pts.ToArray(), temps.ToArray(), leak));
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

    void Poly(Vector3[] pts, Rgba col, float bias = 0, Rgba? edge = null, float edgeW = 1, float? fixedZ = null)
    {
        var xy = new float[pts.Length * 2]; float z = 0;
        for (int i = 0; i < pts.Length; i++) { var q = Pr(pts[i]); xy[2 * i] = q.x; xy[2 * i + 1] = q.y; z += q.z; }
        z /= pts.Length;
        Add(fixedZ ?? z + bias, c =>
        {
            c.FillPolygon(xy, col);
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

    /// <summary>Caixa (só as faces viradas para a câmera). Guarda a área para o clique.</summary>
    void Box(Vector3 a, Vector3 b, Rgba col, string? hit = null, Rgba? edge = null, float bias = 0, float amb = 0.55f, float? fixedZ = null)
    {
        Span<Vector3> v = stackalloc Vector3[8];
        for (int i = 0; i < 8; i++) v[i] = new((i & 1) != 0 ? b.X : a.X, (i & 2) != 0 ? b.Y : a.Y, (i & 4) != 0 ? b.Z : a.Z);
        foreach (var f in Faces)
        {
            var cen = (v[f.a] + v[f.b] + v[f.c] + v[f.d]) / 4;
            if (!Facing(cen, f.n)) continue;
            Poly(new[] { v[f.a], v[f.b], v[f.c], v[f.d] }, Shade(col, f.n, amb), bias, edge, 0.8f, fixedZ);
        }
        if (hit != null)
        {
            float x0 = float.MaxValue, y0 = float.MaxValue, x1 = float.MinValue, y1 = float.MinValue;
            for (int i = 0; i < 8; i++) { var q = Pr(v[i]); x0 = Math.Min(x0, q.x); y0 = Math.Min(y0, q.y); x1 = Math.Max(x1, q.x); y1 = Math.Max(y1, q.y); }
            _hit[hit] = (x0, y0, x1 - x0, y1 - y0);
        }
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

    /// <summary>Ventoinha 3D: moldura quadrada, anel RGB nas duas faces, pás girando e o miolo.</summary>
    void Fan3(Vector3 c0, Vector3 axis, float size, float thick, float angle, bool rgb, Rgba frame, string? hit, ScenePalette p, float colorShift = 0)
    {
        var half = new Vector3(axis.X != 0 ? thick / 2 : size / 2, axis.Y != 0 ? thick / 2 : size / 2, axis.Z != 0 ? thick / 2 : size / 2);
        float r = size * 0.44f;
        var f1 = c0 + axis * (thick / 2 + 0.6f); var f2 = c0 - axis * (thick / 2 + 0.6f);
        var near = Cam(f1).Z > Cam(f2).Z ? f1 : f2;
        var far = near == f1 ? f2 : f1;
        Func<int, Rgba> col = rgb ? k => ChassisScene.RgbAt(k / 28f + _t * 0.25f + colorShift) : _ => frame.Alpha(0.8f);
        Group(c0);
        Ring3(far, axis, r, k => col(k).Alpha(0.5f), 1.6f, 28);
        Box(c0 - half, c0 + half, Rgba.Mix(new Rgba(18, 22, 30), frame, 0.12f).Alpha(0.82f), hit, frame.Alpha(0.35f));
        // Pás (curvas) girando
        var (u, v) = Basis(axis);
        for (int b = 0; b < 7; b++)
        {
            float a0 = (angle + b * 360f / 7) * MathF.PI / 180;
            Vector3 Pt(float rad, float da) => near + (u * MathF.Cos(a0 + da) + v * MathF.Sin(a0 + da)) * rad;
            var bc = (rgb ? ChassisScene.RgbAt(b / 7f + _t * 0.25f + colorShift) : frame).Alpha(0.4f);
            Line3(Pt(r * 0.25f, 0), Pt(r * 0.6f, 0.28f), bc, 2.2f, 0.8f);
            Line3(Pt(r * 0.6f, 0.28f), Pt(r * 0.9f, 0.42f), bc, 1.6f, 0.8f);
        }
        Ring3(near, axis, r * 0.22f, _ => new Rgba(30, 36, 46), 3.2f, 12, 1);
        Ring3(near, axis, r, col, 2.4f, 28, 1.2f, rgb ? 0.22f : 0);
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
            var q = Pr(V((i & 1) != 0 ? CX + 18 : -4, (i & 2) != 0 ? CY + 14 : -14, (i & 4) != 0 ? CZ + 2 : -2));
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

    // ---------- Gabinete ----------

    Rgba Body(ScenePalette p) => Rgba.Mix(new Rgba(14, 18, 26), p.Teal, 0.05f);

    void DrawShellBack(ScenePalette p)
    {
        var body = Body(p);
        // Bandeja (fundo), chão e traseira por dentro
        Poly(new[] { V(0, 0, 0), V(CX, 0, 0), V(CX, CY, 0), V(0, CY, 0) }, Shade(body, Vector3.UnitZ, 0.8f), fixedZ: Back);
        Poly(new[] { V(0, 0, 0), V(0, 0, CZ), V(CX, 0, CZ), V(CX, 0, 0) }, Shade(Rgba.Mix(body, p.Slate, 0.05f), Vector3.UnitY, 0.6f), fixedZ: Back + 1);
        if (Facing(V(0, CY / 2, CZ / 2), Vector3.UnitX))
        {
            Poly(new[] { V(0, 0, 0), V(0, CY, 0), V(0, CY, CZ), V(0, 0, CZ) }, Shade(body, Vector3.UnitX, 0.5f), fixedZ: Back + 2);
            // Tampas dos slots PCI e o espelho da placa-mãe
            for (int k = 0; k < 7; k++)
            {
                float y = 120 + k * 12;
                Poly(new[] { V(0.5f, y, 18), V(0.5f, y + 9, 18), V(0.5f, y + 9, 120), V(0.5f, y, 120) }, new Rgba(40, 46, 58), fixedZ: Back + 3);
            }
            Poly(new[] { V(0.5f, 330, 4), V(0.5f, 418, 4), V(0.5f, 418, 46), V(0.5f, 330, 46) }, new Rgba(52, 58, 70), edge: p.Slate.Alpha(0.4f), fixedZ: Back + 3);
        }
        // Linhas da chapa (cantos)
        foreach (var (a, b) in new[] { (V(0, 0, 0), V(CX, 0, 0)), (V(0, CY, 0), V(CX, CY, 0)), (V(0, 0, 0), V(0, CY, 0)), (V(CX, 0, 0), V(CX, CY, 0)), (V(0, 0, 0), V(0, 0, CZ)), (V(0, CY, 0), V(0, CY, CZ)) })
            Line3(a, b, p.Slate.Alpha(0.35f), 1, fixedZ: Back + 4);
        // Placa-mãe (encostada na bandeja: sempre atrás das outras peças)
        var mb = new Rgba(24, 28, 36);
        Poly(new[] { V(21, 114, 2), V(277, 114, 2), V(277, 418, 2), V(21, 418, 2) }, mb, edge: p.Slate.Alpha(0.3f), fixedZ: Back + 5);
        for (int k = 0; k < 6; k++) Line3(V(30, 130 + k * 40, 2.5f), V(260, 128 + k * 40, 2.5f), p.Slate.Alpha(0.07f), 1, fixedZ: Back + 6);
        Line3(V(40, 186, 2.5f), V(260, 186, 2.5f), p.Slate.Alpha(0.35f), 2.2f, fixedZ: Back + 6);   // slot PCIe x16
        Line3(V(40, 150, 2.5f), V(200, 150, 2.5f), p.Slate.Alpha(0.2f), 1.5f, fixedZ: Back + 6);
        Text3("ROG STRIX B550-F GAMING WIFI II", V(150, 124, 2.5f), p.SubText.Alpha(0.5f), 5.5f, HudFont.MonoBold, fixedZ: Back + 7);
    }

    void DrawShellFront(AirflowResult? air, ScenePalette p)
    {
        var dark = new Rgba(16, 19, 26);
        // Pés
        foreach (var x in new[] { 30f, CX - 50 })
            foreach (var z in new[] { 14f, CZ - 28 })
                Box(V(x, -12, z), V(x + 34, 0, z + 16), new Rgba(30, 34, 42));
        // Frente preta inclinada com a faixa RGB na diagonal (Hayom)
        Box(V(CX, -6, -2), V(CX + 16, CY + 10, CZ + 2), dark, edge: p.Slate.Alpha(0.35f));
        if (Facing(V(CX + 16, CY / 2, CZ / 2), Vector3.UnitX))
        {
            int n = 26;
            var s0 = V(CX + 16.5f, 40, 40); var s1 = V(CX + 16.5f, CY - 30, 150);
            for (int k = 0; k < n; k++)
            {
                var a = Vector3.Lerp(s0, s1, k / (float)n); var b = Vector3.Lerp(s0, s1, (k + 1f) / n);
                var col = ChassisScene.RgbAt(k / (float)n + _t * 0.15f);
                Line3(a, b, col.Alpha(0.28f), 7, 1);
                Line3(a, b, col, 2.4f, 1.2f);
            }
        }
        // Topo: chapa com a tela magnética (dá para ver o RGB das ventoinhas por baixo)
        Box(V(-2, CY, -2), V(CX, CY + 10, CZ + 2), dark.Alpha(0.6f), "filtro", p.Slate.Alpha(0.35f));
        bool filtered = air?.Fans.Any(f => f.Fan.Filter) ?? true;
        if (Facing(V(CX / 2, CY + 10, CZ / 2), Vector3.UnitY) && filtered)
            for (int r = 0; r < 9; r++)
            {
                float z = 24 + r * 18;
                for (int k = 0; k < 18; k++)
                {
                    float x = 40 + k * 17 + (r % 2) * 8;
                    Dot3(V(x, CY + 10.4f, z), 1.4f, p.Slate.Alpha(0.35f), 0, 0.5f);
                }
            }
    }

    void DrawGlass(AirflowResult? air, ScenePalette p)
    {
        var tint = p.Sky;
        if (On(CaseLayer.Pressao) && air != null) tint = air.PressurePa < -0.4f ? p.Sky : air.PressurePa > 0.4f ? p.Lime : p.Teal;
        float a = On(CaseLayer.Pressao) ? 0.07f : 0.035f;
        Poly(new[] { V(0, 0, CZ), V(CX, 0, CZ), V(CX, CY, CZ), V(0, CY, CZ) }, tint.Alpha(a), fixedZ: -Back, edge: p.Slate.Alpha(0.55f), edgeW: 1.4f);
        // Reflexo do vidro
        Poly(new[] { V(60, CY, CZ), V(130, CY, CZ), V(40, 0, CZ), V(-1, 0, CZ), V(-1, 60, CZ) }, new Rgba(255, 255, 255, 8), fixedZ: -Back + 1);
    }

    // ---------- Peças ----------

    void DrawParts(ChassisData d, ScenePalette p)
    {
        string T(float? v) => v is float f && !float.IsNaN(f) ? $"{f:0}°C" : "--°C";
        string Rp(float? v) => v is float f && !float.IsNaN(f) ? $"{f:0} RPM" : "-- RPM";
        bool heat = On(CaseLayer.Termico), flow = On(CaseLayer.Fluxo);

        // Fonte Powells PK-550 (ventoinha para baixo)
        var psuA = V(8, 4, 26); var psuB = V(168, 90, 178);
        Group((psuA + psuB) / 2);
        Box(psuA, psuB, new Rgba(26, 30, 38), "psu", p.Slate.Alpha(0.4f));
        if (Facing(V(88, 47, 178), Vector3.UnitZ))
        {
            for (int k = 0; k < 5; k++) Line3(V(20 + k * 7, 26, 178.5f), V(32 + k * 7, 70, 178.5f), p.Text.Alpha(0.6f), 2.2f, 1);
            Text3("PK-550", V(110, 58, 178.5f), p.Text.Alpha(0.9f), 10, HudFont.MonoBold);
            Text3("POWELLS", V(110, 38, 178.5f), p.SubText, 8, HudFont.MonoBold);
        }
        EndGroup();
        // HD 3,5" deitado no chão
        Group(V(248, 17, 96));
        Box(V(196, 4, 42), V(300, 30, 150), new Rgba(44, 50, 60), "hdd", p.Slate.Alpha(0.4f));
        if (Facing(V(248, 30, 96), Vector3.UnitY))
        {
            Poly(new[] { V(212, 30.5f, 70), V(270, 30.5f, 70), V(270, 30.5f, 124), V(212, 30.5f, 124) }, p.Text.Alpha(0.8f), 0.5f);
            Text3("HD 3,5\"", V(241, 31, 97), new Rgba(20, 24, 32), 7, HudFont.MonoBold);
        }

        EndGroup();
        // SSD M.2 (XPG com dissipador) na placa
        var (sa, sb) = UV(ChassisScene.SsdBox, 2, 9);
        Group((sa + sb) / 2);
        Box(sa, sb, Rgba.Mix(new Rgba(20, 26, 40), p.Blue, 0.35f), "ssd", p.Blue.Alpha(0.6f));
        if (Facing((sa + sb) / 2 + V(0, 0, 4), Vector3.UnitZ)) Text3("XPG GAMMIX S70", (sa + sb) / 2 + V(0, 0, 4), p.Text.Alpha(0.75f), 4.5f, HudFont.MonoBold);
        EndGroup();
        if (heat) Tag($"SSD {T(d.SsdT)}", (sa + sb) / 2 + V(0, 0, 6), ChassisScene.HeatColor(d.SsdT ?? 35), 2);

        // Dissipadores do VRM e do chipset
        Box(V(60, 398, 2), V(172, 414, 22), new Rgba(48, 54, 66), edge: p.Slate.Alpha(0.3f));
        Box(V(21, 330, 2), V(58, 418, 40), new Rgba(40, 46, 56), edge: p.Slate.Alpha(0.3f));
        Box(V(196, 140, 2), V(246, 172, 10), new Rgba(48, 54, 66), edge: p.Slate.Alpha(0.3f));
        if (heat && d.BoardT is float bt) Tag($"VRM {bt:0}°C", V(116, 414, 22), ChassisScene.HeatColor(bt), 1);

        // Memórias com RGB em cima
        for (int k = 0; k < 2; k++)
        {
            float x = 212 + k * 14;
            Group(V(x + 3.5f, 334, 18));
            Box(V(x, 270, 2), V(x + 7, 398, 34), new Rgba(34, 38, 48), edge: p.Slate.Alpha(0.3f));
            for (int q = 0; q < 8; q++)
            {
                var col = ChassisScene.RgbAt(q / 8f + _t * 0.3f + k * 0.2f);
                Line3(V(x + 3.5f, 398.5f, 4 + q * 3.6f), V(x + 3.5f, 398.5f, 7 + q * 3.6f), col, 2.6f, 1);
            }
            EndGroup();
        }

        // Placa de vídeo na horizontal (ASUS GTX): cooler virado para baixo, nome na lateral
        if (d.HasGpu)
        {
            var (ga, gb) = (V(21, 194, 6), V(252, 236, 112));
            var gcol = heat ? Rgba.Mix(new Rgba(30, 30, 34), ChassisScene.HeatColor(d.GpuT ?? 40), 0.35f) : new Rgba(30, 30, 34);
            Group((ga + gb) / 2);
            Box(ga, gb, gcol, "gpu", (heat ? ChassisScene.HeatColor(d.GpuT ?? 40) : p.Orange).Alpha(0.75f));
            Box(V(0, 190, 8), V(4, 240, 112), new Rgba(70, 76, 88));   // suporte na traseira (agrupado com a placa)
            if (Facing(V(136, 215, 112), Vector3.UnitZ))
            {
                Line3(V(30, 230, 112.5f), V(244, 230, 112.5f), p.Orange.Alpha(0.85f), 1.6f, 1);
                Text3("ASUS", V(150, 213, 112.5f), p.Text.Alpha(0.9f), 9.5f, HudFont.Title);
                Text3("GEFORCE GTX 1050 Ti", V(62, 213, 112.5f), p.SubText.Alpha(0.8f), 5f, HudFont.MonoBold);
            }
            var tag = $"{d.GpuName}";
            if (heat) tag += $" · {T(d.GpuT)}";
            if (flow) tag += $" · {Rp(d.GpuRpm)}";
            EndGroup();
            Tag(tag, V(136, 192, 112), heat ? ChassisScene.HeatColor(d.GpuT ?? 40) : p.Orange, 2, below: true);
        }

        // Cooler torre: aletas, tampa com RGB e ventoinha RGB do lado da frente empurrando para trás
        var (ca, cb) = (V(92, 264, 14), V(176, 396, 124));
        var ccol = heat ? Rgba.Mix(new Rgba(40, 46, 56), ChassisScene.HeatColor(d.CpuT ?? 40), 0.3f) : new Rgba(40, 46, 56);
        Group((ca + cb) / 2);
        Box(ca, cb, ccol, "cpu", p.Slate.Alpha(0.35f));
        if (Facing(V(134, 330, 124), Vector3.UnitZ))
        {
            for (float y = 270; y < 392; y += 5) Line3(V(94, y, 124.5f), V(174, y, 124.5f), p.Slate.Alpha(0.25f), 1, 0.5f);
            // Moldura RGB na lateral (como no vídeo)
            var rc = ChassisScene.RgbAt(_t * 0.2f);
            foreach (var (a, b) in new[] { (V(96, 268, 125), V(172, 268, 125)), (V(172, 268, 125), V(172, 392, 125)), (V(172, 392, 125), V(96, 392, 125)), (V(96, 392, 125), V(96, 268, 125)), (V(134, 290, 125), V(134, 370, 125)) })
            {
                Line3(a, b, rc.Alpha(0.25f), 6, 1);
                Line3(a, b, rc, 2, 1.1f);
            }
        }
        if (Facing(V(134, 396, 69), Vector3.UnitY))
        {
            for (int k = 0; k < 4; k++) Dot3(V(104 + k * 20, 396.5f, 69), 3, new Rgba(190, 120, 70), 0, 0.5f);   // heatpipes
            Text3("RYZEN 7 5700X", V(134, 396.5f, 100), p.Text.Alpha(0.6f), 5f, HudFont.MonoBold);
        }
        EndGroup();
        Fan3(V(190, 330, 69), Vector3.UnitX, 120, 25, _cpuAngle, true, p.Sky, "cpu", p, 0.3f);
        if (heat || flow)
        {
            var tag = d.CpuName;
            if (heat) tag += $" · {T(d.CpuT)}";
            if (flow) tag += $" · {Rp(d.CpuRpm)}";
            Tag(tag, V(134, 396, 124), heat ? ChassisScene.HeatColor(d.CpuT ?? 40) : p.Sky, 3);
        }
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
        Fan3(c0, axis, Math.Min(f.SizeMm, 140), th, i < _fanAngle.Length ? _fanAngle[i] : 0, f.Fixed, f.Fixed ? color : p.Slate, "fan:" + i, p, i * 0.17f);

        var parts = new List<string> { f.Side switch { CaseSide.Frente => "FRENTE", CaseSide.Tras => f.Name.ToUpperInvariant(), CaseSide.Topo => "TOPO", _ => "FUNDO" } };
        if (On(CaseLayer.Fluxo)) parts.Add(ff.Rpm is float r ? $"{r:0} RPM" : f.Fixed ? "12 V" : "-- RPM");
        if (On(CaseLayer.Cfm)) parts.Add($"{ChassisScene.F(ff.Cfm, "0")} CFM");
        if (On(CaseLayer.Pressao) && !On(CaseLayer.Cfm)) parts.Add(f.Intake ? "entra" : "sai");
        if (Layers != CaseLayer.Termico)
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

    void DrawFlowCfd(CaseFluid fl, ScenePalette p)
    {
        float amb = fl.Ambient;
        Rgba TempCol(float t, bool leak) => leak ? Rgba.Mix(p.Yellow, p.Orange, Math.Clamp((t - amb) / 8f, 0, 1)) : Rgba.Mix(p.Sky, p.Orange, Math.Clamp((t - amb) / 8f, 0, 1));
        if (_streamAge > 0.5f || _streams.Count == 0) { TraceStreams(fl); _streamAge = 0; }
        // Correntes 3D (linhas de corrente do vento calculado) com um brilho correndo no sentido do ar
        int si = 0;
        foreach (var (pts, temp, leak) in _streams)
        {
            si++;
            for (int i = 1; i < pts.Length; i++)
            {
                float t = i / (float)pts.Length, fade = Math.Min(1, Math.Min(t * 6, (1 - t) * 6 + 0.2f));
                var col = TempCol(temp[i], leak);
                Line3(pts[i - 1], pts[i], col.Alpha(0.07f * fade), leak ? 4 : 7);
                Line3(pts[i - 1], pts[i], col.Alpha(0.3f * fade), 1);
            }
            float len = pts.Length, spacing = 26;
            float head0 = (_t * 9 + si * 7.3f) % spacing;
            for (float head = head0; head < len + 6; head += spacing)
                for (int q = 0; q < 6; q++)
                {
                    int i1 = (int)head - q, i0 = i1 - 1;
                    if (i0 < 0 || i1 >= pts.Length) continue;
                    Line3(pts[i0], pts[i1], TempCol(temp[i1], leak).Alpha(0.9f * (1 - q / 6f)), (leak ? 1.6f : 2.4f) * (1 - q * 0.1f));
                }
        }
        // Partículas levadas pelo vento calculado, com a cor da temperatura do ar onde estão
        for (int i = 0; i < _parts.Length; i++)
        {
            var q = _parts[i];
            if (q.Life <= 0) continue;
            float a = Math.Min(1, Math.Min(q.Age * 8, (q.Life - q.Age) * 8));
            if (a <= 0.02f) continue;
            Dot3(q.Pos, q.Leak ? 1.8f : 2.2f, TempCol(fl.Temperature(q.Pos), q.Leak).Alpha(0.95f * a), 0.18f);
        }
    }

    /// <summary>Cor do ar: escala do ambiente até ambiente + 10 °C (o ar esquenta pouco; as peças têm a escala delas).</summary>
    static Rgba AirColor(float t, float amb) => ChassisScene.HeatColor(22 + Math.Clamp((t - amb) / AirSpan, 0, 1) * 63);
    const float AirSpan = 10;

    void DrawHeatCfd(CaseFluid fl, ScenePalette p)
    {
        // Média da temperatura em cada coluna (da bandeja ao vidro), pintada na bandeja
        int n = 0;
        for (int j = 0; j < fl.NY; j++)
            for (int i = 0; i < fl.NX; i++)
            {
                float sum = 0; int cnt = 0, hot = 0; float mx = 0;
                for (int k = 0; k < fl.NZ; k++) if (!fl.IsSolid(i, j, k)) { float t = fl.TempAt(i, j, k); sum += t; cnt++; mx = Math.Max(mx, t); }
                if (cnt == 0) continue;
                float temp = sum / cnt * 0.6f + mx * 0.4f;
                float x0 = i * fl.HX, y0 = j * fl.HY;
                var col = AirColor(temp, fl.Ambient).Alpha(0.5f);
                Poly(new[] { V(x0 + 0.8f, y0 + 0.8f, 3), V(x0 + fl.HX - 0.8f, y0 + 0.8f, 3), V(x0 + fl.HX - 0.8f, y0 + fl.HY - 0.8f, 3), V(x0 + 0.8f, y0 + fl.HY - 0.8f, 3) }, col, fixedZ: Back + 8 + n++ * 0.0001f);
                _ = hot;
            }
        // Ar quente em volume: pontos nas células bem acima do ambiente
        for (int k = 0; k < fl.NZ; k += 2)
            for (int j = 0; j < fl.NY; j += 1)
                for (int i = (j + k / 2) % 2; i < fl.NX; i += 2)
                {
                    if (fl.IsSolid(i, j, k)) continue;
                    float t = fl.TempAt(i, j, k), dT = t - fl.Ambient;
                    if (dT < 1.5f) continue;
                    var at = V((i + 0.5f) * fl.HX, (j + 0.5f) * fl.HY, (k + 0.5f) * fl.HZ);
                    Dot3(at, 3.2f, AirColor(t, fl.Ambient).Alpha(Math.Clamp(dT / AirSpan, 0.2f, 0.75f)), 0.2f);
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
        int n = 0;
        for (int j = 0; j < fl.NY; j++)
            for (int i = 0; i < fl.NX; i++)
            {
                float sum = 0; int cnt = 0;
                for (int k = 0; k < fl.NZ; k++) if (!fl.IsSolid(i, j, k)) { sum += fl.PressureAt(i, j, k); cnt++; }
                if (cnt == 0) continue;
                float x0 = i * fl.HX, y0 = j * fl.HY;
                var col = PressureColor(sum / cnt).Alpha(On(CaseLayer.Termico) ? 0.18f : 0.38f);
                Poly(new[] { V(x0 + 0.8f, y0 + 0.8f, 3.2f), V(x0 + fl.HX - 0.8f, y0 + 0.8f, 3.2f), V(x0 + fl.HX - 0.8f, y0 + fl.HY - 0.8f, 3.2f), V(x0 + 0.8f, y0 + fl.HY - 0.8f, 3.2f) }, col, fixedZ: Back + 9 + n++ * 0.0001f);
            }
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
        foreach (var (text, at, color, _, below) in _tags.OrderByDescending(t => t.prio))
        {
            var q = Pr(at);
            const float size = 8f;
            float w = text.Length * size * 0.62f + 10, h = size + 7;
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
            float cx = x + 8;
            foreach (var (label, col) in new[] { ("ar frio entrando", p.Sky), ("ar quente saindo", p.Orange), ("frestas (sem filtro)", p.Yellow) })
            {
                c.FillCircle(cx + 3, y + 6, 2.8f, col);
                c.Text(label, cx + 9, y, 110, 12, col, 8, HudFont.Mono, -1);
                cx += label.Length * 5.2f + 22;
            }
            y += 14;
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
