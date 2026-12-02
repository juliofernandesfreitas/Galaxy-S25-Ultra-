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
    /// <summary>Largura do texto numa linha só (para quebrar linhas na própria cena). Quem não souber medir, estima.</summary>
    float MeasureText(string s, float size, HudFont font) => s.Length * size * (font is HudFont.Mono or HudFont.MonoBold ? 0.6f : 0.5f);
    /// <summary>Polígono com degradê linear de (x1,y1) cor c1 até (x2,y2) cor c2.</summary>
    void FillPolygonLinear(float[] xy, float x1, float y1, Rgba c1, float x2, float y2, Rgba c2) => FillPolygon(xy, Rgba.Mix(c1, c2, 0.5f));
    /// <summary>Linha com vários pontos (x0, y0, x1, y1, ...), juntas arredondadas.</summary>
    void StrokePolyline(float[] xy, Rgba c, float width)
    {
        for (int i = 2; i + 1 < xy.Length; i += 2) Line(xy[i - 2], xy[i - 1], xy[i], xy[i + 1], c, width);
    }
    /// <summary>Elipse com degradê radial: cor no centro até a cor da borda (brilho de luz).</summary>
    void FillGlow(float cx, float cy, float rx, float ry, Rgba inner, Rgba outer)
    {
        for (int k = 4; k >= 1; k--) { float f = k / 4f; FillCircle(cx, cy, Math.Max(rx, ry) * f, Rgba.Mix(inner, outer, f).Alpha(inner.A / 255f * 0.35f)); }
    }

    // ---- Caminhos rápidos (o gabinete 3D desenha centenas de peças por quadro). Quem não tiver usa o jeito simples. ----

    /// <summary>Pixels da tela por unidade da cena (o "filme" do ar sai nesta resolução).</summary>
    float PixelScale => 2;
    /// <summary>Polígono sem precisar de um array novo.</summary>
    void FillPoly(ReadOnlySpan<float> xy, Rgba c) => FillPolygon(xy.ToArray(), c);
    /// <summary>Polígono com degradê linear, sem array novo.</summary>
    void FillPolyLinear(ReadOnlySpan<float> xy, float x1, float y1, Rgba c1, float x2, float y2, Rgba c2) => FillPolygonLinear(xy.ToArray(), x1, y1, c1, x2, y2, c2);
    /// <summary>Linha com vários pontos (closed = volta ao primeiro: contorno de polígono).</summary>
    void Polyline(ReadOnlySpan<float> xy, Rgba c, float width, bool closed)
    {
        if (xy.Length < 4) return;
        if (!closed) { StrokePolyline(xy.ToArray(), c, width); return; }
        var a = new float[xy.Length + 2];
        xy.CopyTo(a); a[^2] = xy[0]; a[^1] = xy[1];
        StrokePolyline(a, c, width);
    }
    /// <summary>Vários segmentos soltos (x0, y0, x1, y1, ...) de uma vez, mesma cor e largura.</summary>
    void Lines(ReadOnlySpan<float> segs, Rgba c, float width)
    {
        for (int i = 0; i + 3 < segs.Length; i += 4) Line(segs[i], segs[i + 1], segs[i + 2], segs[i + 3], c, width);
    }
    /// <summary>Vários círculos cheios (x, y, r, x, y, r, ...) da mesma cor de uma vez.</summary>
    void Circles(ReadOnlySpan<float> xyr, Rgba c)
    {
        for (int i = 0; i + 2 < xyr.Length; i += 3) FillCircle(xyr[i], xyr[i + 1], xyr[i + 2], c);
    }
    /// <summary>Imagem pronta (o ar desenhado pelo <see cref="AirRaster"/>), esticada em (x, y, w, h) da cena.</summary>
    void DrawImage(AirImage img, float x, float y, float w, float h) { }
    /// <summary>Formato dos pixels que o <see cref="DrawImage"/> quer: cor já multiplicada pelo alfa? R e B trocados (Android)?</summary>
    (bool premultiplied, bool swapRB) ImageFormat => (false, false);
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

    internal static string F(float v, string fmt) => v.ToString(fmt, Br);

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
        DrawShell(c, body, p);

        if (View == 1) DrawHeat(c, d, p);

        var paths = Paths(air);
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

    internal static readonly (float u0, float v0, float u1, float v1) CpuBox = (0.22f, 0.10f, 0.42f, 0.40f),
        GpuBox = (0.05f, 0.46f, 0.60f, 0.56f), SsdBox = (0.20f, 0.665f, 0.44f, 0.705f), PsuBox = (0.02f, 0.78f, 0.40f, 0.97f),
        HddBox = (0.46f, 0.83f, 0.70f, 0.95f), BoardBox = (0.05f, 0.05f, 0.66f, 0.74f);

    /// <summary>Gabinete de verdade: chapa, pés, frente com a faixa RGB e a bandeja da placa-mãe.</summary>
    void DrawShell(IHudCanvas c, Rgba body, ScenePalette p)
    {
        // Pés
        foreach (var u in Feet)
            c.FillRound(U(u), Y1 - 2, CW * 0.08f, 7, 2, Rgba.Mix(p.Surface2, p.Slate, 0.35f));
        c.FillRound(X0, Y0, CW, CH, 6, body);
        c.StrokeRound(X0, Y0, CW, CH, 6, p.Slate.Alpha(0.55f), 1.6f);
        // Frente (painel inclinado) com a faixa RGB andando: azul, ciano, verde, amarelo, laranja
        // Frente preta inclinada (Hayom) com a faixa RGB na diagonal
        c.FillPolygon(new[] { X1, Y0 - 3, X1 + 13, Y0 + 6, X1 + 13, Y1 - 4, X1, Y1 + 3 }, Rgba.Mix(p.Surface2, p.Slate, 0.12f));
        c.Line(X1 + 13, Y0 + 6, X1 + 13, Y1 - 4, p.Slate.Alpha(0.6f), 1);
        int n = 30;
        float sx0 = X1 + 4, sy0 = Y1 - 18, sx1 = X1 + 10, sy1 = Y0 + 22;
        for (int k = 0; k < n; k++)
        {
            float a0 = k / (float)n, a1 = (k + 1) / (float)n;
            var col = RgbAt(a0, _t * 0.15f);
            float lx0 = sx0 + (sx1 - sx0) * a0, ly0 = sy0 + (sy1 - sy0) * a0, lx1 = sx0 + (sx1 - sx0) * a1, ly1 = sy0 + (sy1 - sy0) * a1;
            c.Line(lx0, ly0, lx1, ly1, col.Alpha(0.25f), 6);
            c.Line(lx0, ly0, lx1, ly1, col.Alpha(0.95f), 2.2f);
        }
        // Bandeja da placa-mãe
        var (bx, by, bw, bh) = R(BoardBox.u0, BoardBox.v0, BoardBox.u1, BoardBox.v1);
        c.FillRound(bx, by, bw, bh, 4, Rgba.Mix(body, p.Slate, 0.06f));
        c.StrokeRound(bx, by, bw, bh, 4, p.Slate.Alpha(0.28f), 1);
        // Slots PCI na traseira
        for (int k = 0; k < 6; k++) c.Line(X0 + 3, V(0.47f + k * 0.035f), X0 + 11, V(0.47f + k * 0.035f), p.Slate.Alpha(0.35f), 1.4f);
    }

    static readonly float[] Feet = { 0.08f, 0.86f };
    static readonly Rgba[] RgbStops = { new(56, 189, 248), new(45, 212, 191), new(16, 185, 129), new(250, 204, 21), new(251, 146, 60), new(96, 165, 250) };

    /// <summary>
    /// Cor "RGB" sem rosa nem roxo no ponto pos (0 a 1) da fita. drift = quanto o enfeite anda com o tempo.
    /// Com a integração das luzes de verdade (OpenRGB) o desenho mostra a mesma cor das ventoinhas, no passo delas (sem o drift).
    /// </summary>
    internal static Rgba RgbAt(float pos, float drift = 0)
    {
        if (CaseLights.At(pos) is RgbColor real) return new Rgba(real.R, real.G, real.B);
        var stops = RgbStops; // fixo: antes um vetor novo a cada chamada (dezenas por quadro)
        float t = pos + drift;
        t = ((t % 1f) + 1f) % 1f * stops.Length;
        int i = (int)t;
        return Rgba.Mix(stops[i % stops.Length], stops[(i + 1) % stops.Length], t - i);
    }

    /// <summary>Ventoinha vista de lado: moldura e pás passando (andam com a rotação). rgb = anel colorido.</summary>
    void FanSide(IHudCanvas c, float x, float y, float w, float h, bool vertical, float angle, bool rgb, Rgba frame, ScenePalette p, float a = 1)
    {
        c.FillRect(x, y, w, h, Rgba.Mix(p.Surface2, frame, 0.12f).Alpha(0.95f * a));
        float len = vertical ? h : w, th = vertical ? w : h;
        float spacing = 7, off = angle / 360f * spacing * 3 % spacing;
        for (float s = off; s < len; s += spacing)
        {
            float s2 = Math.Min(len - 1, s + th * 0.6f);
            if (vertical) c.Line(x + 2, y + s, x + w - 2, y + s2, frame.Alpha(0.55f * a), 1.3f);
            else c.Line(x + s, y + 2, x + s2, y + h - 2, frame.Alpha(0.55f * a), 1.3f);
        }
        if (rgb)
        {
            // Anel RGB nas duas bordas
            int n = 6;
            for (int k = 0; k < n; k++)
            {
                var col = RgbAt(k / (float)n, _t * 0.25f).Alpha(0.95f * a);
                float s0 = len * k / n, s1 = len * (k + 1) / n;
                var glow = col.Alpha(0.22f * a);
                if (vertical)
                {
                    c.Line(x, y + s0, x, y + s1, glow, 6); c.Line(x + w, y + s0, x + w, y + s1, glow, 6);
                    c.Line(x, y + s0, x, y + s1, col, 2.2f); c.Line(x + w, y + s0, x + w, y + s1, col, 2.2f);
                }
                else
                {
                    c.Line(x + s0, y, x + s1, y, glow, 6); c.Line(x + s0, y + h, x + s1, y + h, glow, 6);
                    c.Line(x + s0, y, x + s1, y, col, 2.2f); c.Line(x + s0, y + h, x + s1, y + h, col, 2.2f);
                }
            }
        }
        c.StrokeRound(x, y, w, h, 2, frame.Alpha(0.8f * a), 1.1f);
    }

    /// <summary>Etiqueta com moldura (como as do simulador do Gemini).</summary>
    internal static void Tag(IHudCanvas c, string text, float x, float y, Rgba color, ScenePalette p, int align = -1, float size = 8.5f)
    {
        float w = text.Length * size * 0.62f + 10, h = size + 7;
        float lx = align < 0 ? x : align == 0 ? x - w / 2 : x - w;
        c.FillRound(lx, y, w, h, 3, p.Surface2.Alpha(0.92f));
        c.StrokeRound(lx, y, w, h, 3, color.Alpha(0.85f), 1);
        c.Text(text, lx + 5, y, w - 10, h, color, size, HudFont.MonoBold, -1);
    }

    void DrawParts(IHudCanvas c, ChassisData d, ScenePalette p, bool faint, bool outline)
    {
        float a = faint ? 0.45f : outline ? 0.8f : 1f;
        string T(float? v) => v is float f && !float.IsNaN(f) ? $"{f:0}°C" : "--°C";
        string Rp(float? v) => v is float f && !float.IsNaN(f) ? $"{f:0} RPM" : "-- RPM";
        bool tags = View == 0;

        // Fonte (ventoinha para baixo: ar próprio)
        var (px, py, pw, ph) = R(PsuBox.u0, PsuBox.v0, PsuBox.u1, PsuBox.v1);
        _hit["psu"] = (px, py, pw, ph);
        c.FillRound(px, py, pw, ph, 3, Rgba.Mix(p.Surface2, p.Slate, 0.14f).Alpha(0.97f));
        c.StrokeRound(px, py, pw, ph, 3, p.Slate.Alpha(0.6f * a), 1.2f);
        for (int k = 0; k < 5; k++) c.Line(px + 8, py + ph * 0.28f + k * 4, px + 26, py + ph * 0.28f + k * 4, p.SubText.Alpha(0.7f * a), 1.6f);
        c.Text("PK-550", px + 30, py + ph * 0.2f, pw - 34, 14, p.Text.Alpha(0.85f * a), 10, HudFont.MonoBold, 0);
        c.Text("POWELLS", px + 30, py + ph * 0.2f + 14, pw - 34, 12, p.SubText.Alpha(a), 8, HudFont.Mono, 0);
        // Ar da fonte entrando por baixo
        for (int k = 0; k < 2; k++)
        {
            float tt = (_t * 0.8f + k * 0.5f) % 1f;
            Chevron(c, px + pw * (0.35f + 0.3f * k), Y1 + 10 - tt * 8, 0, -1, 3.5f, p.Slate.Alpha(0.7f * (1 - tt)), 1.2f);
        }

        // HD 3,5"
        var (hx, hy, hw, hh) = R(HddBox.u0, HddBox.v0, HddBox.u1, HddBox.v1);
        _hit["hdd"] = (hx, hy, hw, hh);
        c.FillRound(hx, hy, hw, hh, 2, Rgba.Mix(p.Surface2, p.Slate, 0.10f));
        c.StrokeRound(hx, hy, hw, hh, 2, p.Slate.Alpha(0.55f * a), 1);
        c.FillRect(hx + hw * 0.18f, hy + hh * 0.25f, hw * 0.64f, hh * 0.5f, p.Text.Alpha(0.75f * a));
        c.Text("HD 3,5\"", hx + hw * 0.18f, hy + hh * 0.25f, hw * 0.64f, hh * 0.5f, p.Surface2, 7.5f, HudFont.MonoBold, 0);

        // SSD M.2 na placa
        var (sx, sy, sw, sh) = R(SsdBox.u0, SsdBox.v0, SsdBox.u1, SsdBox.v1);
        _hit["ssd"] = (sx, sy - 3, sw, sh + 6);
        c.FillRect(sx, sy, sw, sh, Rgba.Mix(p.Surface2, p.Blue, 0.25f).Alpha(a));
        c.StrokeRound(sx, sy, sw, sh, 1, p.Blue.Alpha(0.9f * a), 1);
        c.Text($"SSD {T(d.SsdT)}", sx, sy - 1, sw, sh + 2, p.Blue.Alpha(a), 7.5f, HudFont.MonoBold, 0);

        // Memórias
        for (int k = 0; k < 2; k++)
        {
            var (mx, my, mw, mh) = R(0.50f + k * 0.035f, 0.10f, 0.52f + k * 0.035f, 0.38f);
            c.FillRect(mx, my, mw, mh, Rgba.Mix(p.Surface2, p.Slate, 0.2f).Alpha(a));
            for (int q = 0; q < 6; q++) c.Line(mx + mw / 2, my + 3 + q * mh / 6, mx + mw / 2, my + 3 + q * mh / 6 + mh / 12, RgbAt(q / 6f + k * 0.2f, _t * 0.3f).Alpha(0.9f * a), 1.6f);
        }

        // Placa de vídeo na horizontal (cooler com 2 ventoinhas virado para baixo)
        if (d.HasGpu)
        {
            var (gx, gy, gw, gh) = R(GpuBox.u0, GpuBox.v0, GpuBox.u1, GpuBox.v1);
            _hit["gpu"] = (gx, gy, gw, gh + 5);
            c.Line(gx - 2, gy - 6, gx - 2, gy + gh + 8, p.Slate.Alpha(0.8f * a), 2.4f);          // suporte na traseira
            c.FillRect(gx, gy, gw, gh * 0.22f, Rgba.Mix(p.Surface2, p.Lime, 0.18f).Alpha(a));     // placa (PCB)
            c.FillRound(gx, gy + gh * 0.22f, gw, gh * 0.78f, 3, Rgba.Mix(p.Surface2, p.Orange, outline ? 0.05f : 0.16f).Alpha(0.96f * a));
            c.StrokeRound(gx, gy + gh * 0.22f, gw, gh * 0.78f, 3, p.Orange.Alpha(0.9f * a), 1.3f);
            c.Line(gx + 8, gy + gh * 0.4f, gx + gw - 8, gy + gh * 0.4f, p.Orange.Alpha(0.5f * a), 1);
            c.Text("ASUS", gx, gy + gh * 0.44f, gw, gh * 0.5f, p.Text.Alpha(0.9f * a), 9.5f, HudFont.Title, 0);
            for (int k = 0; k < 2; k++)
                FanSide(c, gx + gw * (0.12f + 0.46f * k), gy + gh + 1, gw * 0.3f, 6, false, _gpuAngle + k * 40, false, p.Orange, p, a);
            if (tags) Tag(c, $"{d.GpuName} · {T(d.GpuT)} · {Rp(d.GpuRpm)}", gx + 4, gy + gh + 10, p.Orange, p);
        }

        // Cooler torre: aletas + ventoinha RGB do lado da frente empurrando para trás
        var (cx, cy, cw, chh) = R(CpuBox.u0, CpuBox.v0, CpuBox.u1, CpuBox.v1);
        _hit["cpu"] = (cx, cy, cw + 12, chh);
        c.FillRect(cx, cy, cw, chh, Rgba.Mix(p.Surface2, p.Sky, outline ? 0.04f : 0.10f).Alpha(0.96f * a));
        for (float fy = cy + 3; fy < cy + chh - 2; fy += 3.2f) c.Line(cx + 2, fy, cx + cw - 2, fy, p.Sky.Alpha(0.28f * a), 1);
        c.StrokeRound(cx, cy, cw, chh, 2, p.Sky.Alpha(0.9f * a), 1.3f);
        c.FillRect(cx + cw * 0.3f, cy + chh - 4, cw * 0.4f, 6, p.Slate.Alpha(0.8f * a));       // base no processador
        FanSide(c, cx + cw + 1, cy + 2, 11, chh - 4, true, _cpuAngle, true, p.Sky, p, a);
        if (tags) Tag(c, $"{d.CpuName} · {T(d.CpuT)} · {Rp(d.CpuRpm)}", cx + cw / 2 + 6, cy + chh + 4, p.Sky, p, 0, 8);

        if (View == 1 && d.BoardT is float bt)
            Tag(c, $"VRM {bt:0}°", U(0.07f), V(0.40f), p.Yellow, p);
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
        float th = f.SizeMm * PxMm * (f.Fixed ? 25f : 38f) / 120f;   // espessura: 25 mm (RGB) ou 38 mm (Delta)
        th = Math.Clamp(th, 10, 22);
        bool vertical = nx != 0;
        float bx = vertical ? cx - th / 2 : cx - len / 2, by = vertical ? cy - len / 2 : cy - th / 2;
        float bw = vertical ? th : len, bh = vertical ? len : th;
        _hit["fan:" + i] = (bx - 4, by - 4, bw + 8, bh + 8);
        // Montada para dentro da chapa
        if (vertical) bx = nx > 0 ? cx + 1 : cx - th - 1; else by = ny > 0 ? cy + 1 : cy - th - 1;
        FanSide(c, bx, by, bw, bh, vertical, i < _fanAngle.Length ? _fanAngle[i] : 0, f.Fixed, f.Fixed ? color : p.Slate, p);
        if (f.Filter)
        {
            // Filtro magnético por fora da chapa (tela com furinhos)
            float fx = vertical ? (nx > 0 ? cx - 6 : cx + 2) : cx - len / 2 - 8, fy = vertical ? cy - len / 2 - 8 : (ny > 0 ? cy - 7 : cy + 2);
            float fw = vertical ? 4 : len + 16, fh = vertical ? len + 16 : 4;
            _hit["filtro"] = (fx - 2, fy - 3, fw + 4, fh + 6);
            c.FillRect(fx, fy, fw, fh, p.Slate.Alpha(0.45f));
            c.Line(fx, fy + fh / 2, fx + fw, fy + fh / 2, p.SubText, 1.2f, new[] { 1f, 1.6f });
        }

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
        float ts = View == 3 ? 9.5f : 8.5f;
        switch (f.Side)
        {
            case CaseSide.Frente:
                Tag(c, full, cx - th - 6, cy - len / 2 - 20, color, p, 1, ts);
                break;
            case CaseSide.Tras:
                Tag(c, full, cx + 2, cy + len / 2 + 4, color, p, -1, ts);
                break;
            case CaseSide.Topo:
                Tag(c, View == 3 ? label : full, cx, cy + th + 4, color, p, 0, ts);
                break;
            default:
                Tag(c, full, cx, cy - th - 20, color, p, 0, ts);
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
    internal static readonly (float u, float v, float nx, float ny, float share, string name)[] Gaps =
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
            else if (g.ny > 0) c.Text(t, X1 - 104, y + 42, 100, 12, tc, 8.5f, HudFont.Mono, 1);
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

    List<FlowPath>? _paths;
    AirflowResult? _pathsAir;
    (float, float, float, float) _pathsGeo;

    /// <summary>Caminhos do ar: só mudam com uma leitura nova ou outro tamanho (antes eram refeitos a cada quadro).</summary>
    List<FlowPath> Paths(AirflowResult? air)
    {
        var geo = (X0, X1, Y0, Y1);
        if (_paths != null && ReferenceEquals(air, _pathsAir) && geo == _pathsGeo) return _paths;
        _pathsAir = air;
        _pathsGeo = geo;
        return _paths = BuildPaths(air);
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
                c.Line(fp.X[i], fp.Y[i], fp.X[i + 3], fp.Y[i + 3], (fp.Leak ? p.Yellow : p.Sky).Alpha(0.05f), 2);
            float spacing = fp.Leak ? 16 : 9;
            float ph = fp.Slot < _phase.Length ? _phase[fp.Slot] : 0;
            float off = ph % spacing;
            for (float s = off; s < fp.Len; s += spacing)
            {
                var (x, y) = fp.At(s);
                // Nuvem: cada pontinho tem um desvio fixo (não fica em fila)
                int id = (int)MathF.Round((ph - s) / spacing) * 31 + fp.Slot * 7919;
                float j1 = Hash(id), j2 = Hash(id + 17);
                float spread = fp.Leak ? 7 : 9;
                x += (j1 - 0.5f) * 2 * spread; y += (j2 - 0.5f) * 2 * spread;
                float t = s / Math.Max(1, fp.Len);
                var col = fp.Leak ? p.Yellow : Rgba.Mix(p.Sky, p.Orange, MathF.Pow(t, 1.4f) * heat);
                float fade = Math.Min(1, Math.Min(t, 1 - t) * 8) * (fp.Leak ? 0.6f : 1f);
                float r = fp.Leak ? 1.5f : 2f;
                c.FillCircle(x, y, r * 2.4f, col.Alpha(0.16f * fade));
                c.FillCircle(x, y, r, col.Alpha(0.95f * fade));
            }
        }
    }

    internal static float Hash(int n)
    {
        unchecked
        {
            uint h = (uint)n * 2654435761u;
            h ^= h >> 15; h *= 2246822519u; h ^= h >> 13;
            return (h & 0xFFFF) / 65535f;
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

    internal static float FieldAt(float u, float v, ChassisData d, AirflowResult? air)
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
    static readonly (float at, Rgba c)[] HeatStops =
    {
        (0f, new Rgba(37, 99, 235)), (0.22f, new Rgba(56, 189, 248)), (0.42f, new Rgba(16, 185, 129)),
        (0.62f, new Rgba(250, 204, 21)), (0.80f, new Rgba(251, 146, 60)), (1f, new Rgba(239, 68, 68)),
    };

    internal static Rgba HeatColor(float t)
    {
        float x = Math.Clamp((t - 22f) / (85f - 22f), 0, 1);
        var stops = HeatStops; // fixo: antes um vetor novo por célula (quase mil por quadro)
        for (int i = 1; i < stops.Length; i++)
            if (x <= stops[i].at) return Rgba.Mix(stops[i - 1].c, stops[i].c, (x - stops[i - 1].at) / (stops[i].at - stops[i - 1].at));
        return stops[^1].c;
    }

    Rgba?[]? _heatCells;
    (AirflowResult?, float?, float?, float?, float?, bool, float, float, float, float) _heatKey;

    void DrawHeat(IHudCanvas c, ChassisData d, ScenePalette p)
    {
        const float cell = 9, gap = 1.4f;
        float ix0 = X0 + 5, iy0 = Y0 + 5, ix1 = X1 - 5, iy1 = Y1 - 5;
        int cols = (int)((ix1 - ix0) / cell), rows = (int)((iy1 - iy0) / cell);
        float ox = ix0 + (ix1 - ix0 - cols * cell) / 2, oy = iy0 + (iy1 - iy0 - rows * cell) / 2;
        // A cor de cada célula só muda com uma leitura nova: calcula uma vez e guarda (só o brilho anda)
        var key = (d.Air, d.CpuT, d.GpuT, d.BoardT, d.SsdT, d.HasGpu, X0, X1, Y0, Y1);
        if (_heatCells == null || _heatCells.Length != rows * cols || !_heatKey.Equals(key))
        {
            _heatKey = key;
            _heatCells = new Rgba?[rows * cols];
            for (int j = 0; j < rows; j++)
                for (int i = 0; i < cols; i++)
                {
                    float x = ox + i * cell, y = oy + j * cell;
                    float u = (x + cell / 2 - X0) / CW, v = (y + cell / 2 - Y0) / CH;
                    if (u >= PsuBox.u0 && u <= PsuBox.u1 && v >= PsuBox.v0 && v <= PsuBox.v1) continue;
                    _heatCells[j * cols + i] = HeatColor(FieldAt(u, v, d, d.Air));
                }
        }
        for (int j = 0; j < rows; j++)
            for (int i = 0; i < cols; i++)
            {
                if (_heatCells[j * cols + i] is not { } col) continue;
                float x = ox + i * cell, y = oy + j * cell;
                float shimmer = 0.5f + 0.5f * MathF.Sin(_t * 1.6f + i * 0.55f + j * 0.83f);
                float a = (p.Dark ? 0.42f : 0.55f) + 0.12f * shimmer;
                c.FillRect(x + gap / 2, y + gap / 2, cell - gap, cell - gap, col.Alpha(a));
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
