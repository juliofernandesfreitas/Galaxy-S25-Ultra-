using System.Globalization;

namespace ControleVentoinhas;

// Arquivo compartilhado com o aplicativo do celular (mesmo desenho nos dois). Não usar WinForms nem MAUI aqui:
// cada lado entrega um IHudCanvas que sabe desenhar com a sua biblioteca.

/// <summary>Cor RGBA simples (independente de WinForms e de MAUI).</summary>
public readonly record struct Rgba(byte R, byte G, byte B, byte A = 255)
{
    public Rgba Alpha(float a) => new(R, G, B, (byte)Math.Clamp(a * 255f, 0, 255));
    public static Rgba Mix(Rgba a, Rgba b, float t)
    {
        t = Math.Clamp(t, 0, 1);
        return new((byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t), (byte)(a.A + (b.A - a.A) * t));
    }
}

public enum HudFont { Title, Mono, MonoBold, Body }

/// <summary>O mínimo que o desenho do gabinete precisa. Coordenadas em unidades da cena (largura 360).</summary>
public interface IHudCanvas
{
    void FillRect(float x, float y, float w, float h, Rgba c);
    void FillRound(float x, float y, float w, float h, float r, Rgba c);
    void StrokeRound(float x, float y, float w, float h, float r, Rgba c, float width, float[]? dash = null);
    void Line(float x1, float y1, float x2, float y2, Rgba c, float width, float[]? dash = null, float dashOffset = 0);
    void FillCircle(float cx, float cy, float r, Rgba c);
    void StrokeCircle(float cx, float cy, float r, Rgba c, float width, float[]? dash = null);
    /// <summary>Polígono: x0, y0, x1, y1, ...</summary>
    void FillPolygon(float[] xy, Rgba c);
    /// <summary>align: -1 esquerda, 0 centro, 1 direita. Texto centrado na vertical da caixa.</summary>
    void Text(string s, float x, float y, float w, float h, Rgba c, float size, HudFont font, int align = -1, bool wrap = false);
}

/// <summary>Cores do tema (cada lado preenche com as suas).</summary>
public sealed class ScenePalette
{
    public Rgba Surface, Surface2, Text, SubText, Border, Teal, Sky, Lime, Blue, Orange, Yellow, Red, Slate;
    public bool Dark = true;
}

/// <summary>Leituras que o desenho mostra.</summary>
public sealed class ChassisData
{
    public string CpuName = "CPU", GpuName = "GPU", SsdName = "";
    public float? CpuT, GpuT, CpuRpm, GpuRpm, BoardT, SsdT, CpuW, GpuW;
    public bool HasGpu = true;
    public AirflowResult? Air;
}

/// <summary>
/// "Fluxo térmico do gabinete" com 4 variações: fluxo de ar, mapa térmico, pressão e CFM.
/// Gabinete visto pela janela lateral (traseira à esquerda, frente à direita), com as ventoinhas
/// nos lugares de verdade (<see cref="CaseSetup"/>). Os números vêm do <see cref="AirflowModel"/>.
/// </summary>
public sealed class ChassisScene
{
    public const float W = 360;
    public const float Footer = 76;
    public static readonly string[] ViewNames = { "Fluxo de ar", "Mapa térmico", "Pressão", "CFM" };
    public static readonly string[] ViewShort = { "Fluxo", "Térmico", "Pressão", "CFM" };
    static readonly CultureInfo Br = CultureInfo.GetCultureInfo("pt-BR");

    /// <summary>0 fluxo de ar, 1 mapa térmico, 2 pressão, 3 CFM.</summary>
    public int View { get; set; }
    /// <summary>Peça destacada (clicada no simulador): "cpu", "gpu", "ssd", "psu", "fan:N".</summary>
    public string? Selected { get; set; }
    readonly Dictionary<string, (float x, float y, float w, float h)> _hit = new();

    /// <summary>Qual peça está neste ponto (unidades da cena), ou null.</summary>
    public string? HitTest(float x, float y)
    {
        string? best = null; float bestArea = float.MaxValue;
        foreach (var (id, r) in _hit)
            if (x >= r.x - 4 && x <= r.x + r.w + 4 && y >= r.y - 4 && y <= r.y + r.h + 4 && r.w * r.h < bestArea) { best = id; bestArea = r.w * r.h; }
        return best;
    }

    float _t;
    readonly float[] _fanAngle = new float[12];
    float _cpuAngle, _gpuAngle;
    readonly float[] _phase = new float[16];
    readonly float[] _speed = new float[16];
    float[] _fanRpm = Array.Empty<float>();
    float _cpuRpm, _gpuRpm;
    float _gauge = float.NaN;
    float _gaugeTarget;

    // Geometria da última cena
    float X0, X1, Y0, Y1;
    float CW => X1 - X0;
    float CH => Y1 - Y0;
    float PxMm => Math.Min(CW / 430f, CH / 450f);
    float U(float u) => X0 + u * CW;
    float V(float v) => Y0 + v * CH;

    /// <summary>Avança a animação (dt em segundos).</summary>
    public void Step(float dt)
    {
        dt = Math.Clamp(dt, 0, 0.1f);
        _t += dt;
        for (int i = 0; i < _fanRpm.Length && i < _fanAngle.Length; i++)
            _fanAngle[i] = (_fanAngle[i] + Spin(_fanRpm[i]) * dt) % 360f;
        _cpuAngle = (_cpuAngle + Spin(_cpuRpm) * dt) % 360f;
        _gpuAngle = (_gpuAngle + Spin(_gpuRpm) * dt) % 360f;
        for (int i = 0; i < _phase.Length; i++) _phase[i] = (_phase[i] + _speed[i] * dt) % 100000f;
        if (float.IsNaN(_gauge)) _gauge = _gaugeTarget;
        else _gauge += (_gaugeTarget - _gauge) * Math.Min(1, dt * 4);
    }

    // Visual: 1000 RPM ≈ 1,2 volta por segundo (girar de verdade seria só um borrão)
    static float Spin(float rpm) => rpm / 1000f * 1.2f * 360f;

    static string F(float v, string fmt) => v.ToString(fmt, Br);

    public void Draw(IHudCanvas c, float h, ChassisData d, ScenePalette p)
    {
        var air = d.Air;
        X0 = 26; X1 = W - 26; Y0 = 30; Y1 = h - Footer - 6;
        if (CH < 120) Y1 = Y0 + 120;

        _hit.Clear();
        // Velocidades da animação
        if (air != null)
        {
            if (_fanRpm.Length != air.Fans.Count) _fanRpm = new float[air.Fans.Count];
            for (int i = 0; i < air.Fans.Count; i++) _fanRpm[i] = air.Fans[i].RpmUsed;
        }
        _cpuRpm = d.CpuRpm ?? 0;
        _gpuRpm = d.GpuRpm ?? 0;
        _gaugeTarget = air?.PressurePa ?? 0;

        // Corpo do gabinete
        var body = Rgba.Mix(p.Surface2, p.Teal, 0.07f);
        if (View == 2 && air != null)
            body = Rgba.Mix(p.Surface2, air.PressurePa < -0.4f ? p.Sky : air.PressurePa > 0.4f ? p.Lime : p.Teal, 0.12f);
        c.FillRound(X0, Y0, CW, CH, 12, body);
        c.StrokeRound(X0, Y0, CW, CH, 12, p.Teal.Alpha(0.5f), 1.4f);

        if (View == 1) DrawHeat(c, d, p);

        var paths = BuildPaths(air);
        if (View == 0) DrawFlows(c, paths, air, p);
        if (View == 2) DrawDust(c, paths, air, p);

        DrawParts(c, d, p, faint: View is 2 or 3, outline: View == 1);
        if (air != null)
        {
            DrawLeaks(c, air, p);
            for (int i = 0; i < air.Fans.Count; i++) DrawCaseFan(c, i, air.Fans[i], air, p);
        }
        if (Selected != null && _hit.TryGetValue(Selected, out var sel))
        {
            float pulse = 0.55f + 0.45f * MathF.Sin(_t * 5);
            c.StrokeRound(sel.x - 4, sel.y - 4, sel.w + 8, sel.h + 8, 9, p.Yellow.Alpha(0.35f * pulse), 6);
            c.StrokeRound(sel.x - 4, sel.y - 4, sel.w + 8, sel.h + 8, 9, p.Yellow, 1.6f);
        }
        if (View == 2 && air != null) DrawPressureBig(c, air, p);
        if (View == 3 && air != null) DrawCfmBig(c, air, p);
        DrawFooter(c, h, d, air, p);
    }

    // ================= Peças =================

    (float x, float y, float w, float h) R(float u0, float v0, float u1, float v1) => (U(u0), V(v0), U(u1) - U(u0), V(v1) - V(v0));

    static readonly (float u0, float v0, float u1, float v1) CpuBox = (0.18f, 0.10f, 0.58f, 0.34f),
        GpuBox = (0.05f, 0.44f, 0.66f, 0.57f), SsdBox = (0.24f, 0.63f, 0.56f, 0.70f), PsuBox = (0.02f, 0.78f, 0.46f, 0.97f);

    void DrawParts(IHudCanvas c, ChassisData d, ScenePalette p, bool faint, bool outline)
    {
        float a = faint ? 0.45f : 1f;
        string T(float? v) => v is float f && !float.IsNaN(f) ? $"{f:0}°C" : "--°C";
        string Rp(float? v) => v is float f && !float.IsNaN(f) ? $"{f:0} RPM" : "-- RPM";

        // Fonte: tem o ar dela (ventoinha para baixo), fica separada
        var (px, py, pw, ph) = R(PsuBox.u0, PsuBox.v0, PsuBox.u1, PsuBox.v1);
        _hit["psu"] = (px, py, pw, ph);
        c.FillRound(px, py, pw, ph, 6, Rgba.Mix(p.Surface2, p.Slate, 0.10f).Alpha(0.95f));
        for (float x = px + 6; x < px + pw - 4; x += 9) c.Line(x, py + ph - 3, Math.Min(x + 8, px + pw - 3), py + 3, p.Slate.Alpha(0.12f * a + 0.04f), 1);
        c.StrokeRound(px, py, pw, ph, 6, p.Slate.Alpha(0.5f * a), 1.1f);
        c.Text("FONTE", px + 6, py + 3, pw - 12, 14, p.SubText.Alpha(a), 9.5f, HudFont.MonoBold, 0);
        c.Text("ar próprio, por baixo", px + 6, py + 16, pw - 12, 12, p.SubText.Alpha(0.8f * a), 8.5f, HudFont.Mono, 0);

        if (d.SsdT != null || d.SsdName != "")
        {
            var (sx, sy, sw, sh) = R(SsdBox.u0, SsdBox.v0, SsdBox.u1, SsdBox.v1);
            _hit["ssd"] = (sx, sy, sw, sh);
            Chip(c, sx, sy, sw, sh, p.Blue, p, a, outline);
            c.Text($"SSD · {T(d.SsdT)}", sx, sy, sw, sh, p.Blue.Alpha(a), 9.5f, HudFont.MonoBold, 0);
        }

        if (d.HasGpu)
        {
            var (gx, gy, gw, gh) = R(GpuBox.u0, GpuBox.v0, GpuBox.u1, GpuBox.v1);
            _hit["gpu"] = (gx, gy, gw, gh);
            Chip(c, gx, gy, gw, gh, p.Orange, p, a, outline);
            float rr = Math.Min(gh * 0.34f, 9);
            Rotor(c, gx + 6 + rr, gy + gh / 2, rr, p.Orange.Alpha(a), _gpuAngle, d.GpuRpm is >= 1, p);
            float tx = gx + 10 + rr * 2, tw = gw - (tx - gx) - 4;
            c.Text(d.GpuName, tx, gy + 2, tw, gh / 2 - 1, p.Text.Alpha(a), 11, HudFont.Title, 0);
            c.Text($"{Rp(d.GpuRpm)} · {T(d.GpuT)}", tx, gy + gh / 2, tw, gh / 2 - 2, p.Orange.Alpha(a), 9.5f, HudFont.Mono, 0);
        }

        var (cx, cy, cw, chh) = R(CpuBox.u0, CpuBox.v0, CpuBox.u1, CpuBox.v1);
        _hit["cpu"] = (cx, cy, cw, chh);
        Chip(c, cx, cy, cw, chh, p.Sky, p, a, outline);
        float cr = Math.Min(chh * 0.26f, 11);
        Rotor(c, cx + 7 + cr, cy + chh / 2, cr, p.Sky.Alpha(a), _cpuAngle, d.CpuRpm is >= 1, p);
        float ctx = cx + 12 + cr * 2, ctw = cw - (ctx - cx) - 4, lh = chh / 3;
        c.Text(d.CpuName, ctx, cy + 3, ctw, lh, p.Text.Alpha(a), 10.5f, HudFont.Title, 0);
        c.Text(Rp(d.CpuRpm), ctx, cy + lh, ctw, lh, p.Sky.Alpha(a), 9.5f, HudFont.Mono, 0);
        c.Text(T(d.CpuT) + (d.CpuW is float w ? $" · {w:0} W" : ""), ctx, cy + lh * 2 - 2, ctw, lh, p.SubText.Alpha(a), 9, HudFont.Mono, 0);

        if (View == 1 && d.BoardT is float bt)
        {
            var (vx, vy, vw, vh) = R(0.03f, 0.36f, 0.19f, 0.42f);
            Chip(c, vx, vy, vw, vh, p.Yellow, p, 1, true);
            c.Text($"VRM {bt:0}°", vx, vy, vw, vh, p.Yellow, 8.5f, HudFont.MonoBold, 0);
        }
    }

    void Chip(IHudCanvas c, float x, float y, float w, float h, Rgba color, ScenePalette p, float a, bool outline)
    {
        if (outline)
        {
            c.FillRound(x, y, w, h, 7, p.Surface2.Alpha(0.55f));
            c.StrokeRound(x, y, w, h, 7, color.Alpha(0.9f), 1.4f);
            return;
        }
        float glow = 0.12f + 0.08f * MathF.Sin(_t * 2.2f);
        c.FillRound(x, y, w, h, 7, Rgba.Mix(p.Surface2, color, 0.16f).Alpha(0.92f * a + 0.05f));
        c.StrokeRound(x, y, w, h, 7, color.Alpha(glow * a), 5);
        c.StrokeRound(x, y, w, h, 7, color.Alpha(a), 1.5f);
    }

    void Rotor(IHudCanvas c, float cx, float cy, float r, Rgba color, float angle, bool on, ScenePalette p)
    {
        c.StrokeCircle(cx, cy, r, color.Alpha(color.A / 255f * 0.7f), 1, new[] { 1.5f, 2.5f });
        var fill = color.Alpha(color.A / 255f * (on ? 0.9f : 0.35f));
        for (int k = 0; k < 3; k++)
        {
            double a = (angle + k * 120) * Math.PI / 180;
            float c1 = (float)Math.Cos(a), s1 = (float)Math.Sin(a);
            float c2 = (float)Math.Cos(a + 0.75), s2 = (float)Math.Sin(a + 0.75);
            float c3 = (float)Math.Cos(a + 0.35), s3 = (float)Math.Sin(a + 0.35);
            c.FillPolygon(new[]
            {
                cx + c1 * r * 0.2f, cy + s1 * r * 0.2f,
                cx + c1 * r * 0.9f, cy + s1 * r * 0.9f,
                cx + c3 * r * 0.92f, cy + s3 * r * 0.92f,
                cx + c2 * r * 0.55f, cy + s2 * r * 0.55f,
            }, fill);
        }
        c.FillCircle(cx, cy, r * 0.2f, p.Surface2);
        c.StrokeCircle(cx, cy, r * 0.2f, color, 1);
    }

    // ================= Ventoinhas do gabinete =================

    (float cx, float cy, float nx, float ny, float len) FanGeo(CaseFan f)
    {
        float len = Math.Max(30, f.SizeMm * PxMm);
        return f.Side switch
        {
            CaseSide.Frente => (X1, V(f.Pos), -1, 0, len),
            CaseSide.Tras => (X0, V(f.Pos), 1, 0, len),
            CaseSide.Fundo => (U(f.Pos), Y1, 0, -1, len),
            _ => (U(f.Pos), Y0, 0, 1, len),
        };
    }

    void DrawCaseFan(IHudCanvas c, int i, FanFlow ff, AirflowResult air, ScenePalette p)
    {
        var f = ff.Fan;
        var (cx, cy, nx, ny, len) = FanGeo(f);
        var color = f.Intake ? p.Sky : p.Lime;
        const float th = 13;
        bool vertical = nx != 0;
        float bx = vertical ? cx - th / 2 : cx - len / 2, by = vertical ? cy - len / 2 : cy - th / 2;
        float bw = vertical ? th : len, bh = vertical ? len : th;
        _hit["fan:" + i] = (bx - 4, by - 4, bw + 8, bh + 8);
        c.FillRound(bx, by, bw, bh, th / 2, Rgba.Mix(p.Surface2, color, 0.18f));
        c.StrokeRound(bx, by, bw, bh, th / 2, color.Alpha(0.85f), 1.5f);
        if (f.Filter)
        {
            if (vertical) _hit["filtro"] = (cx - nx * 10 - 4, cy - len / 2 - 6, 8, len + 12);
            else _hit["filtro"] = (cx - len / 2 - 6, cy - ny * 10 - 4, len + 12, 8);
            // Filtro de poeira por fora da ventoinha
            float fx = cx - nx * 10, fy = cy - ny * 10;
            if (vertical) c.Line(fx, cy - len / 2 - 6, fx, cy + len / 2 + 6, p.SubText.Alpha(0.8f), 2, new[] { 1.5f, 2f });
            else c.Line(cx - len / 2 - 6, fy, cx + len / 2 + 6, fy, p.SubText.Alpha(0.8f), 2, new[] { 1.5f, 2f });
        }
        float rr = Math.Min(len * 0.3f, 15);
        Rotor(c, cx, cy, rr, color, i < _fanAngle.Length ? _fanAngle[i] : 0, ff.RpmUsed >= 1, p);

        // Setas para dentro (entrada) ou para fora (saída), andando; mais grossas com mais CFM
        float strength = Math.Clamp(ff.Cfm / 60f, 0.25f, 2f);
        float dir = f.Intake ? 1 : -1;            // +1 = andando para dentro
        float px = -ny, py = nx;                  // ao longo da borda
        for (int side = -1; side <= 1; side += 2)
        {
            float ox = cx + px * side * len * 0.27f, oy = cy + py * side * len * 0.27f;
            for (int k = 0; k < 2; k++)
            {
                float tt = ((_t * (0.6f + strength * 0.5f) + k * 0.5f) % 1f);
                float dist = f.Intake ? 24 - tt * 16 : 8 + tt * 16;   // distância para fora da borda
                float ax = ox - nx * dist, ay = oy - ny * dist;
                float alpha = (1 - MathF.Abs(tt - 0.5f) * 1.6f) * 0.9f;
                Chevron(c, ax, ay, nx * dir, ny * dir, 4.5f + strength * 1.2f, color.Alpha(Math.Max(0.1f, alpha)), 1.4f + strength * 0.5f);
            }
        }

        // Etiqueta (no mapa térmico o assunto são as temperaturas)
        if (View == 1) return;
        string label = View switch
        {
            3 => $"{F(ff.Cfm, "0")} CFM",
            2 => f.Intake ? (f.Filter ? "entra · filtro" : "entra") : "sai",
            _ => ff.Rpm is float r ? $"{r:0} RPM" : f.Fixed ? "12 V" : "-- RPM",
        };
        string name = f.Side switch { CaseSide.Frente => "FRENTE", CaseSide.Tras => f.Name.ToUpperInvariant(), CaseSide.Topo => "TOPO", _ => "FUNDO" };
        string full = $"{name} {label}";
        float size = View == 3 ? 10.5f : 9f;
        var font = View == 3 ? HudFont.MonoBold : HudFont.Mono;
        switch (f.Side)
        {
            case CaseSide.Frente:
                c.Text(full, cx - 132, cy - len / 2 - 15, 124, 13, color, size, font, 1);
                break;
            case CaseSide.Tras:
                c.Text(full, cx + 4, cy + len / 2 + 2, 130, 13, color, size, font, -1);
                break;
            case CaseSide.Topo:
                c.Text(View == 3 ? label : full, cx - len / 2 - 6, cy + 16, len + 12, 13, color, size, font, 0);
                break;
            default:
                c.Text(full, cx - len / 2, cy - 21, len, 13, color, size, font, 0);
                break;
        }
    }

    static void Chevron(IHudCanvas c, float x, float y, float dx, float dy, float s, Rgba color, float width)
    {
        // Ponta em (x,y) + dir*s; asas para trás
        float tx = x + dx * s, ty = y + dy * s;
        float px = -dy, py = dx;
        c.Line(x - dx * s * 0.2f + px * s, y - dy * s * 0.2f + py * s, tx, ty, color, width);
        c.Line(x - dx * s * 0.2f - px * s, y - dy * s * 0.2f - py * s, tx, ty, color, width);
    }

    // ================= Frestas (ar sem filtro) =================

    /// <summary>Frestas: posição (u,v), direção para dentro (nx,ny), parte do vazamento e nome.</summary>
    static readonly (float u, float v, float nx, float ny, float share, string name)[] Gaps =
    {
        (0f, 0.60f, 1, 0, 0.35f, "SLOTS PCI"),
        (0f, 0.72f, 1, 0, 0.15f, "GRADE"),
        (0.90f, 0f, 0, 1, 0.30f, "TOPO ABERTO"),
        (0.74f, 1f, 0, -1, 0.20f, "FUNDO"),
    };

    void DrawLeaks(IHudCanvas c, AirflowResult air, ScenePalette p)
    {
        if (View is not (2 or 3) || Math.Abs(air.LeakCfm) < 0.5f) return;
        bool inward = air.LeakCfm > 0;
        var color = inward ? p.Yellow : p.Lime;
        foreach (var g in Gaps)
        {
            float x = U(g.u), y = V(g.v);
            float px = -g.ny, py = g.nx;
            c.Line(x - px * 9, y - py * 9, x + px * 9, y + py * 9, color.Alpha(0.9f), 3, new[] { 2f, 2f });
            float cfm = Math.Abs(air.LeakCfm) * g.share;
            float s = Math.Clamp(cfm / 10f, 0.4f, 1.6f);
            for (int k = 0; k < 2; k++)
            {
                float tt = (_t * (0.5f + s * 0.4f) + k * 0.5f) % 1f;
                float dist = inward ? -14 + tt * 30 : 16 - tt * 30;   // + = para dentro
                float ax = x + g.nx * dist, ay = y + g.ny * dist;
                float alpha = (1 - MathF.Abs(tt - 0.5f) * 1.6f) * 0.9f;
                float dir = inward ? 1 : -1;
                Chevron(c, ax, ay, g.nx * dir, g.ny * dir, 3.5f + s * 1.5f, color.Alpha(Math.Max(0.1f, alpha)), 1.3f + s * 0.4f);
            }
            string t = View == 3 ? $"{g.name} {F(cfm, "0")} CFM" : g.name;
            var tc = View == 3 ? color : color.Alpha(0.85f);
            if (g.nx != 0) c.Text(t, x + 14, y - 6, 90, 12, tc, 8.5f, HudFont.Mono, -1);
            else if (g.ny > 0) c.Text(t, X1 - 104, y + 30, 100, 12, tc, 8.5f, HudFont.Mono, 1);
            else c.Text(t, x - 108, y - 20, 100, 12, tc, 8.5f, HudFont.Mono, 1);
        }
    }

    // ================= Caminhos do ar =================

    sealed class FlowPath
    {
        public float[] X = Array.Empty<float>(), Y = Array.Empty<float>(), Cum = Array.Empty<float>();
        public float Len, Cfm;
        public bool Leak;
        public int Slot;

        public (float x, float y) At(float s)
        {
            if (X.Length == 0) return (0, 0);
            if (s <= 0) return (X[0], Y[0]);
            int i = Array.BinarySearch(Cum, s);
            if (i < 0) i = ~i;
            if (i >= Cum.Length) return (X[^1], Y[^1]);
            if (i == 0) return (X[0], Y[0]);
            float seg = Cum[i] - Cum[i - 1];
            float t = seg > 0 ? (s - Cum[i - 1]) / seg : 0;
            return (X[i - 1] + (X[i] - X[i - 1]) * t, Y[i - 1] + (Y[i] - Y[i - 1]) * t);
        }
    }

    FlowPath MakePath(int slot, float cfm, bool leak, bool reverse, params (float u, float v)[] pts)
    {
        var ctl = pts.Select(q => (x: U(q.u), y: V(q.v))).ToList();
        if (reverse) ctl.Reverse();
        var xs = new List<float>(); var ys = new List<float>();
        // Catmull-Rom para ficar suave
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
        return new FlowPath { X = xs.ToArray(), Y = ys.ToArray(), Cum = cum, Len = cum[^1], Cfm = cfm, Leak = leak, Slot = slot };
    }

    List<FlowPath> BuildPaths(AirflowResult? air)
    {
        var list = new List<FlowPath>();
        if (air == null) return list;
        var fans = air.Fans;
        var intake = fans.FirstOrDefault(f => f.Fan.Intake);
        (float u, float v) inPos = intake != null ? Norm(intake.Fan) : (1f, 0.45f);
        int slot = 0;
        float inTotal = Math.Max(1, fans.Where(f => f.Fan.Intake).Sum(f => f.Cfm));
        float outTotal = Math.Max(1, fans.Where(f => !f.Fan.Intake).Sum(f => f.Cfm));
        // Da entrada até cada saída, passando pelas peças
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
        // Frestas: entram (pressão negativa) ou saem (positiva)
        if (Math.Abs(air.LeakCfm) >= 0.5f)
        {
            bool rev = air.LeakCfm < 0;
            float l = Math.Abs(air.LeakCfm);
            var top1 = fans.Where(f => !f.Fan.Intake && f.Fan.Side == CaseSide.Topo).Select(f => Norm(f.Fan)).OrderBy(q => q.u).FirstOrDefault((0.36f, 0f));
            var top2 = fans.Where(f => !f.Fan.Intake && f.Fan.Side == CaseSide.Topo).Select(f => Norm(f.Fan)).OrderByDescending(q => q.u).FirstOrDefault((0.67f, 0f));
            list.Add(MakePath(slot++, l * Gaps[0].share, true, rev, (Gaps[0].u, Gaps[0].v), (0.10f, 0.60f), (0.14f, 0.40f), (0.24f, 0.38f), (0.32f, 0.20f), top1));
            list.Add(MakePath(slot++, l * Gaps[1].share, true, rev, (Gaps[1].u, Gaps[1].v), (0.20f, 0.73f), (0.62f, 0.68f), (0.72f, 0.40f), top2));
            list.Add(MakePath(slot++, l * Gaps[2].share, true, rev, (Gaps[2].u, Gaps[2].v), (0.86f, 0.10f), (0.76f, 0.10f), top2));
            list.Add(MakePath(slot++, l * Gaps[3].share, true, rev, (Gaps[3].u, Gaps[3].v), (0.76f, 0.80f), (0.82f, 0.55f), (0.76f, 0.30f), top2));
        }
        foreach (var fp in list)
            if (fp.Slot < _speed.Length) _speed[fp.Slot] = 18 + fp.Cfm * 1.3f;
        return list;
    }

    static (float u, float v) Norm(CaseFan f) => f.Side switch
    {
        CaseSide.Frente => (1f, f.Pos),
        CaseSide.Tras => (0f, f.Pos),
        CaseSide.Fundo => (f.Pos, 1f),
        _ => (f.Pos, 0f),
    };

    void DrawFlows(IHudCanvas c, List<FlowPath> paths, AirflowResult? air, ScenePalette p)
    {
        float heat = air == null ? 0.5f : Math.Clamp((air.ExhaustC - air.AmbientC) / 6f, 0.3f, 1f);
        foreach (var fp in paths)
        {
            // Trilha fraca
            for (int i = 0; i + 3 < fp.X.Length; i += 3)
                c.Line(fp.X[i], fp.Y[i], fp.X[i + 3], fp.Y[i + 3], (fp.Leak ? p.Yellow : p.Sky).Alpha(0.10f), 2);
            float spacing = fp.Leak ? 22 : 15;
            float off = fp.Slot < _phase.Length ? _phase[fp.Slot] % spacing : 0;
            for (float s = off; s < fp.Len; s += spacing)
            {
                var (x, y) = fp.At(s);
                float t = s / Math.Max(1, fp.Len);
                var col = fp.Leak ? p.Yellow : Rgba.Mix(p.Sky, p.Orange, MathF.Pow(t, 1.4f) * heat);
                float fade = Math.Min(1, Math.Min(t, 1 - t) * 8) * (fp.Leak ? 0.6f : 1f);
                var (x2, y2) = fp.At(Math.Max(0, s - 5));
                c.Line(x2, y2, x, y, col.Alpha(0.85f * fade), fp.Leak ? 1.6f : 2.4f);
            }
        }
    }

    void DrawDust(IHudCanvas c, List<FlowPath> paths, AirflowResult? air, ScenePalette p)
    {
        if (air == null) return;
        // Poeira entrando pelas frestas (pressão negativa)
        if (air.LeakCfm > 0.5f)
            foreach (var fp in paths.Where(q => q.Leak))
            {
                float spacing = 16;
                float off = fp.Slot < _phase.Length ? _phase[fp.Slot] * 0.6f % spacing : 0;
                for (float s = off; s < fp.Len * 0.7f; s += spacing)
                {
                    var (x, y) = fp.At(s);
                    float j = MathF.Sin(s * 0.7f + _t * 3) * 2;
                    float fade = 1 - s / (fp.Len * 0.7f);
                    c.FillCircle(x + j, y - j, 1.8f, p.Yellow.Alpha(0.9f * fade));
                }
            }
        // Poeira passando direto pelas entradas sem filtro
        foreach (var ff in air.Fans.Where(f => f.Fan.Intake && !f.Fan.Filter && f.Cfm > 1))
        {
            var (cx, cy, nx, ny, len) = FanGeo(ff.Fan);
            for (int k = 0; k < 8; k++)
            {
                float tt = (_t * 0.5f + k / 8f) % 1f;
                float along = ((k * 37) % 100) / 100f - 0.5f;
                float dist = 24 - tt * 70;   // de fora para dentro
                float x = cx - nx * dist - ny * along * len * 0.8f, y = cy - ny * dist + nx * along * len * 0.8f;
                c.FillCircle(x, y, 1.8f, p.Yellow.Alpha(0.9f * (1 - tt)));
            }
        }
        // Poeira parando no filtro das entradas com filtro
        foreach (var ff in air.Fans.Where(f => f.Fan.Intake && f.Fan.Filter))
        {
            var (cx, cy, nx, ny, len) = FanGeo(ff.Fan);
            for (int k = 0; k < 7; k++)
            {
                float tt = (_t * 0.45f + k / 7f) % 1f;
                float along = ((k * 37) % 100) / 100f - 0.5f;
                float dist = 24 - Math.Min(tt * 1.6f, 1) * 13;   // para no filtro (10 para fora)
                float x = cx - nx * dist - ny * along * len * 0.9f, y = cy - ny * dist + nx * along * len * 0.9f;
                c.FillCircle(x, y, 1.8f, p.Yellow.Alpha(tt < 0.62f ? 0.9f : Math.Max(0, 0.9f - (tt - 0.62f) * 2.4f)));
            }
        }
    }

    // ================= Mapa térmico =================

    float FieldAt(float u, float v, ChassisData d, AirflowResult? air)
    {
        float amb = air?.AmbientC ?? 26;
        float dT = air != null ? air.ExhaustC - air.AmbientC : 3;
        // Ar esquentando da frente (entrada) para trás e para cima (saídas)
        float t = amb + dT * (0.55f * (1 - u) + 0.45f * (1 - v));
        void Hot(float? temp, (float u0, float v0, float u1, float v1) b, float radius, float weight)
        {
            if (temp is not float tv || float.IsNaN(tv)) return;
            float du = Math.Max(0, Math.Max(b.u0 - u, u - b.u1)), dv = Math.Max(0, Math.Max(b.v0 - v, v - b.v1));
            // Calor sobe: espalha mais para cima da peça
            if (v < b.v0) dv *= 0.55f;
            float dist2 = (du * du + dv * dv) / (radius * radius);
            t += (tv - t) * weight * MathF.Exp(-dist2);
        }
        Hot(d.CpuT, CpuBox, 0.12f, 0.8f);
        if (d.HasGpu) Hot(d.GpuT, GpuBox, 0.10f, 0.85f);
        Hot(d.BoardT, (0.05f, 0.36f, 0.18f, 0.42f), 0.08f, 0.8f);
        Hot(d.SsdT, SsdBox, 0.06f, 0.9f);
        return t;
    }

    /// <summary>Escala de cor da temperatura (sem roxo nem rosa): azul, ciano, verde, amarelo, laranja, vermelho.</summary>
    static Rgba HeatColor(float t)
    {
        float x = Math.Clamp((t - 22f) / (85f - 22f), 0, 1);
        var stops = new (float at, Rgba c)[]
        {
            (0f, new Rgba(37, 99, 235)), (0.22f, new Rgba(56, 189, 248)), (0.42f, new Rgba(16, 185, 129)),
            (0.62f, new Rgba(250, 204, 21)), (0.80f, new Rgba(251, 146, 60)), (1f, new Rgba(239, 68, 68)),
        };
        for (int i = 1; i < stops.Length; i++)
            if (x <= stops[i].at) return Rgba.Mix(stops[i - 1].c, stops[i].c, (x - stops[i - 1].at) / (stops[i].at - stops[i - 1].at));
        return stops[^1].c;
    }

    void DrawHeat(IHudCanvas c, ChassisData d, ScenePalette p)
    {
        const float cell = 9, gap = 1.4f;
        float ix0 = X0 + 5, iy0 = Y0 + 5, ix1 = X1 - 5, iy1 = Y1 - 5;
        int cols = (int)((ix1 - ix0) / cell), rows = (int)((iy1 - iy0) / cell);
        float ox = ix0 + (ix1 - ix0 - cols * cell) / 2, oy = iy0 + (iy1 - iy0 - rows * cell) / 2;
        for (int j = 0; j < rows; j++)
            for (int i = 0; i < cols; i++)
            {
                float x = ox + i * cell, y = oy + j * cell;
                float u = (x + cell / 2 - X0) / CW, v = (y + cell / 2 - Y0) / CH;
                if (u >= PsuBox.u0 && u <= PsuBox.u1 && v >= PsuBox.v0 && v <= PsuBox.v1) continue;
                float temp = FieldAt(u, v, d, d.Air);
                float shimmer = 0.5f + 0.5f * MathF.Sin(_t * 1.6f + i * 0.55f + j * 0.83f);
                float a = (p.Dark ? 0.42f : 0.55f) + 0.12f * shimmer;
                c.FillRect(x + gap / 2, y + gap / 2, cell - gap, cell - gap, HeatColor(temp).Alpha(a));
            }
        // Ar quente subindo da placa de vídeo e do processador
        foreach (var (b, temp) in new[] { (GpuBox, d.GpuT), (CpuBox, d.CpuT) })
        {
            if (temp is not float tv || (b == GpuBox && !d.HasGpu)) continue;
            for (int k = 0; k < 6; k++)
            {
                float tt = (_t * 0.35f + k / 6f) % 1f;
                float u = b.u0 + (b.u1 - b.u0) * ((k * 0.37f + 0.15f) % 1f);
                float x = U(u) + MathF.Sin(_t * 2 + k) * 3, y = V(b.v0) - tt * CH * 0.12f;
                c.FillCircle(x, y, 2.2f, HeatColor(tv).Alpha(0.85f * (1 - tt)));
            }
        }
    }

    // ================= Números grandes =================

    void DrawPressureBig(IHudCanvas c, AirflowResult air, ScenePalette p)
    {
        var (x, y, w, h) = R(0.58f, 0.60f, 0.97f, 0.88f);
        var color = air.PressurePa < -0.4f ? p.Sky : air.PressurePa > 0.4f ? p.Lime : p.Teal;
        c.Text($"{F(air.PressurePa, "+0.0;-0.0;0.0")} Pa", x, y, w, h * 0.45f, color, 19, HudFont.Title, 0);
        c.Text($"{F(air.PressureMm, "+0.00;-0.00;0.00")} mmH₂O", x, y + h * 0.42f, w, h * 0.22f, p.SubText, 9.5f, HudFont.Mono, 0);
        c.Text(air.Kind, x, y + h * 0.66f, w, h * 0.26f, color, 11, HudFont.MonoBold, 0);
    }

    void DrawCfmBig(IHudCanvas c, AirflowResult air, ScenePalette p)
    {
        var (x, y, w, h) = R(0.58f, 0.60f, 0.97f, 0.88f);
        c.Text($"{F(air.ThroughCfm, "0")}", x, y, w, h * 0.45f, p.Teal, 22, HudFont.Title, 0);
        c.Text("CFM pelo gabinete", x, y + h * 0.42f, w, h * 0.22f, p.SubText, 9.5f, HudFont.Mono, 0);
        c.Text($"{F(air.AirChangesPerMin, "0")} trocas de ar/min", x, y + h * 0.66f, w, h * 0.26f, p.Teal, 10, HudFont.MonoBold, 0);
    }

    // ================= Rodapé =================

    void DrawFooter(IHudCanvas c, float h, ChassisData d, AirflowResult? air, ScenePalette p)
    {
        float y = Y1 + 8, x = 6, w = W - 12;
        if (air == null)
        {
            c.Text("Aguardando leituras…", x, y, w, 14, p.SubText, 10, HudFont.Mono, 0);
            return;
        }
        float enters = air.InFansCfm + Math.Max(0, air.LeakCfm), exits = air.OutFansCfm + Math.Max(0, -air.LeakCfm);
        var pColor = air.PressurePa < -0.4f ? p.Sky : air.PressurePa > 0.4f ? p.Lime : p.Teal;
        switch (View)
        {
            case 0:
            {
                c.Text($"ENTRA {F(air.InFansCfm, "0")} CFM · SAI {F(air.OutFansCfm, "0")} CFM · PRESSÃO {air.Kind}", x, y, w, 14, pColor, 10, HudFont.MonoBold, 0);
                // Legenda: cada ventoinha
                var items = new List<(string text, Rgba color)>();
                foreach (var ff in air.Fans)
                {
                    string rpm = ff.Rpm is float r ? $"{r:0} RPM" : ff.Fan.Fixed ? "12 V fixo" : "sem leitura";
                    items.Add(($"{ff.Fan.Name.ToUpperInvariant()}: {rpm}", ff.Fan.Intake ? p.Sky : p.Lime));
                }
                items.Add(($"CPU: {(d.CpuRpm is float cr ? $"{cr:0}" : "--")} RPM", p.Sky));
                if (d.HasGpu) items.Add(($"GPU: {(d.GpuRpm is float gr ? $"{gr:0}" : "--")} RPM", p.Orange));
                float colW = w / 2;
                for (int i = 0; i < items.Count && i < 8; i++)
                {
                    float ix = x + (i % 2) * colW, iy = y + 19 + (i / 2) * 13;
                    c.FillCircle(ix + 4, iy + 6, 2.6f, items[i].color);
                    c.Text(items[i].text, ix + 10, iy, colW - 12, 12, items[i].color, 9, HudFont.Mono, -1);
                }
                break;
            }
            case 1:
            {
                float dT = air.ExhaustC - air.AmbientC;
                c.Text($"AR ENTRA {F(air.AmbientC, "0")}°C · SAI ≈{F(air.ExhaustC, "0.0")}°C (+{F(dT, "0.0")}°C) · {F(air.Watts, "0")} W NO AR", x, y, w, 14, p.Text, 9.5f, HudFont.MonoBold, 0);
                float bx = x + 20, bw = w - 40, by = y + 22;
                int n = 60;
                for (int i = 0; i < n; i++)
                    c.FillRect(bx + bw * i / n, by, bw / n + 0.6f, 9, HeatColor(22 + 63f * i / (n - 1)));
                c.StrokeRound(bx, by, bw, 9, 2, p.Border, 1);
                foreach (var tv in new[] { 25, 40, 55, 70, 85 })
                {
                    float tx = bx + bw * (tv - 22) / 63f;
                    c.Line(tx, by + 9, tx, by + 12, p.SubText, 1);
                    c.Text($"{tv}°", tx - 15, by + 12, 30, 12, p.SubText, 8.5f, HudFont.Mono, 0);
                }
                c.Text("Estimativa: ar do quarto em " + F(air.AmbientC, "0") + "°C e calor da CPU + GPU + placa", x, by + 26, w, 12, p.SubText, 8, HudFont.Body, 0);
                break;
            }
            case 2:
            {
                c.Text($"PRESSÃO {air.Kind} · {F(air.PressureMm, "+0.00;-0.00;0.00")} mmH₂O · {F(air.UnfilteredShare * 100, "0")}% DO AR SEM FILTRO", x, y, w, 14, pColor, 9.5f, HudFont.MonoBold, 0);
                float bx = x + 34, bw = w - 68, by = y + 20;
                c.FillRound(bx, by, bw / 2, 8, 3, p.Sky.Alpha(0.25f));
                c.FillRound(bx + bw / 2, by, bw / 2, 8, 3, p.Lime.Alpha(0.25f));
                c.Line(bx + bw / 2, by - 3, bx + bw / 2, by + 11, p.SubText, 1);
                float g = float.IsNaN(_gauge) ? air.PressurePa : _gauge;
                float mx = bx + bw / 2 + Math.Clamp(g / 10f, -1, 1) * bw / 2;
                c.FillPolygon(new[] { mx, by + 8, mx - 5, by - 4, mx + 5, by - 4 }, pColor);
                c.FillCircle(mx, by + 4, 3.5f, pColor);
                c.Text("−10 Pa", x, by - 2, 32, 12, p.Sky, 8, HudFont.Mono, 1);
                c.Text("+10 Pa", bx + bw + 2, by - 2, 34, 12, p.Lime, 8, HudFont.Mono, -1);
                c.Text("negativa: poeira entra pelas frestas", bx, by + 10, bw / 2, 11, p.Sky.Alpha(0.85f), 7.5f, HudFont.Body, -1);
                c.Text("positiva: o ar sobra e sai", bx + bw / 2, by + 10, bw / 2, 11, p.Lime.Alpha(0.85f), 7.5f, HudFont.Body, 1);
                if (air.Tip != null) c.Text(air.Tip, x, by + 22, w, 24, p.Text, 8.5f, HudFont.Body, 0, wrap: true);
                break;
            }
            default:
            {
                c.Text($"ENTRA {F(enters, "0")} CFM · SAI {F(exits, "0")} CFM · {F(air.AirChangesPerMin, "0")} TROCAS/MIN", x, y, w, 14, p.Teal, 10, HudFont.MonoBold, 0);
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
                        if (sw > 44) c.Text($"{name} {F(v, "0")}", sx + 2, by - 1, sw - 4, 12, p.Surface2, 8, HudFont.MonoBold, 0);
                        sx += sw;
                    }
                }
                var ins = air.Fans.Where(f => f.Fan.Intake).Select(f => (f.Cfm, f.Fan.Filter ? p.Sky : p.Teal, f.Fan.Filter ? "filtro" : "entrada")).ToList();
                if (air.LeakCfm > 0) ins.Add((air.LeakCfm, p.Yellow, "frestas"));
                var outs = air.Fans.Where(f => !f.Fan.Intake).Select((f, i) => (f.Cfm, i % 2 == 0 ? p.Lime : p.Teal, f.Fan.Side == CaseSide.Topo ? "topo" : f.Fan.Name.ToLowerInvariant())).ToList();
                if (air.LeakCfm < 0) outs.Add((-air.LeakCfm, p.Yellow, "frestas"));
                Bar(y + 20, "ENTRA", ins);
                Bar(y + 36, "SAI", outs);
                c.Text("Estimativa pela rotação e pelos dados de catálogo de cada ventoinha", x, y + 50, w, 12, p.SubText, 8, HudFont.Body, 0);
                break;
            }
        }
    }
}
