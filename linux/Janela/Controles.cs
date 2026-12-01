using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace CentralDoPC.Janela;

// =====================================================================================
//  Peças desenhadas à mão no estilo CyberHUD (as mesmas do programa do Windows):
//  fundo quadriculado, cartões com cantoneiras, medidores, gráficos, curva e ícones.
// =====================================================================================

static class Draw
{
    public static FormattedText Text(string s, double size, Color c, FontFamily? font = null, FontWeight weight = FontWeight.Normal) =>
        new(s, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface(font ?? Hud.Body, FontStyle.Normal, weight), size, Hud.B(c));

    public static Pen Pen(Color c, double w, PenLineCap cap = PenLineCap.Round, IDashStyle? dash = null) =>
        new(Hud.B(c), w, dash, cap, PenLineJoin.Round);

    /// <summary>Arco de círculo (graus, 0 = direita, sentido horário).</summary>
    public static StreamGeometry Arc(Point c, double r, double startDeg, double sweepDeg)
    {
        var g = new StreamGeometry();
        using var ctx = g.Open();
        double a0 = startDeg * Math.PI / 180, a1 = (startDeg + sweepDeg) * Math.PI / 180;
        var p0 = new Point(c.X + r * Math.Cos(a0), c.Y + r * Math.Sin(a0));
        var p1 = new Point(c.X + r * Math.Cos(a1), c.Y + r * Math.Sin(a1));
        ctx.BeginFigure(p0, false);
        ctx.ArcTo(p1, new Size(r, r), 0, Math.Abs(sweepDeg) > 180, sweepDeg >= 0 ? SweepDirection.Clockwise : SweepDirection.CounterClockwise);
        ctx.EndFigure(false);
        return g;
    }

    public static StreamGeometry Poly(IReadOnlyList<Point> pts, bool closed, bool filled)
    {
        var g = new StreamGeometry();
        using var ctx = g.Open();
        if (pts.Count == 0) return g;
        ctx.BeginFigure(pts[0], filled);
        for (int i = 1; i < pts.Count; i++) ctx.LineTo(pts[i]);
        ctx.EndFigure(closed);
        return g;
    }
}

/// <summary>Ícones de linha (os mesmos do Windows).</summary>
public sealed class Icone : Control
{
    public enum Tipo
    {
        Nenhum, Ventoinha, Grafico, Termo, Engrenagem, Faisca, Pausa, Play, Mais, Editar, Lixo, Lupa, Olho, OlhoFechado, Copiar,
<<<<<<< HEAD
        Varinha, Celular, Raio, Tomada, Gabinete, Sessao, Desligar, Disco, Alerta, Check, Download, Atualizar, Fechar, Relogio, Chip, Lampada, Etiqueta,
=======
        Varinha, Celular, Raio, Tomada, Gabinete, Sessao, Desligar, Disco, Alerta, Check, Download, Atualizar, Fechar, Relogio, Chip, Lampada, Coracao,
>>>>>>> origin/main
    }

    Tipo _tipo;
    Color _cor;

    public Icone(Tipo tipo, Color cor) { _tipo = tipo; _cor = cor; Width = 16; Height = 16; IsHitTestVisible = false; }

    public Tipo Kind { get => _tipo; set { _tipo = value; InvalidateVisual(); } }
    public Color Color { get => _cor; set { _cor = value; InvalidateVisual(); } }

    public override void Render(DrawingContext g)
    {
        double w = Bounds.Width, h = Bounds.Height, x = 0, y = 0, cx = w / 2, cy = h / 2;
        if (w < 2) return;
        var pen = Draw.Pen(_cor, Math.Max(1.3, w / 9.5));
        var br = Hud.B(_cor);
        Point P(double fx, double fy) => new(x + w * fx, y + h * fy);
        void L(double x1, double y1, double x2, double y2) => g.DrawLine(pen, P(x1, y1), P(x2, y2));
        void Lines(params double[] v)
        {
            var pts = new List<Point>();
            for (int i = 0; i + 1 < v.Length; i += 2) pts.Add(P(v[i], v[i + 1]));
            g.DrawGeometry(null, pen, Draw.Poly(pts, false, false));
        }
        switch (_tipo)
        {
            case Tipo.Ventoinha:
                for (int i = 0; i < 3; i++)
                {
                    var geo = new StreamGeometry();
                    using (var c = geo.Open())
                    {
                        c.BeginFigure(new Point(cx, cy), true);
                        c.CubicBezierTo(new Point(cx - w * .05, cy - h * .45), new Point(cx + w * .38, cy - h * .5), new Point(cx + w * .2, cy - h * .12));
                        c.LineTo(new Point(cx, cy));
                        c.EndFigure(true);
                    }
                    using (g.PushTransform(Matrix.CreateTranslation(-cx, -cy) * Matrix.CreateRotation(i * 2 * Math.PI / 3) * Matrix.CreateTranslation(cx, cy)))
                        g.DrawGeometry(br, null, geo);
                }
                g.DrawEllipse(br, null, new Point(cx, cy), w * .1, h * .1);
                g.DrawEllipse(null, pen, new Point(cx, cy), w / 2 - 1, h / 2 - 1);
                break;
            case Tipo.Grafico:
                Lines(0.06, .75, .35, .4, .6, .6, .94, .15);
                L(.06, .94, .94, .94);
                break;
            case Tipo.Termo:
                L(.5, .1, .5, .6);
                g.DrawEllipse(null, pen, P(.5, .78), w * .2, h * .18);
                L(.36, .2, .36, .62); L(.64, .2, .64, .62);
                g.DrawGeometry(null, pen, Draw.Arc(P(.5, .2), w * .14, 180, 180));
                break;
            case Tipo.Engrenagem:
                for (int i = 0; i < 8; i++)
                {
                    double a = i * Math.PI / 4;
                    g.DrawLine(pen, new Point(cx + Math.Cos(a) * w * .32, cy + Math.Sin(a) * h * .32), new Point(cx + Math.Cos(a) * w * .47, cy + Math.Sin(a) * h * .47));
                }
                g.DrawEllipse(null, pen, new Point(cx, cy), w * .32, h * .32);
                g.DrawEllipse(null, pen, new Point(cx, cy), w * .12, h * .12);
                break;
            case Tipo.Faisca:
                void Star(double sx, double sy, double s) => g.DrawGeometry(br, null, Draw.Poly(new[]
                {
                    new Point(sx, sy - s), new Point(sx + s * .25, sy - s * .25), new Point(sx + s, sy), new Point(sx + s * .25, sy + s * .25),
                    new Point(sx, sy + s), new Point(sx - s * .25, sy + s * .25), new Point(sx - s, sy), new Point(sx - s * .25, sy - s * .25),
                }, true, true));
                Star(w * .42, h * .58, w * .4);
                Star(w * .8, h * .2, w * .2);
                break;
            case Tipo.Pausa:
                g.DrawRectangle(br, null, new Rect(w * .22, h * .15, w * .2, h * .7), 1, 1);
                g.DrawRectangle(br, null, new Rect(w * .58, h * .15, w * .2, h * .7), 1, 1);
                break;
            case Tipo.Play:
                g.DrawGeometry(br, null, Draw.Poly(new[] { P(.25, .12), P(.85, .5), P(.25, .88) }, true, true));
                break;
            case Tipo.Mais:
                L(.5, .12, .5, .88); L(.12, .5, .88, .5);
                break;
            case Tipo.Editar:
                L(.2, .8, .75, .25); L(.15, .85, .2, .65); L(.15, .85, .35, .8); L(.65, .15, .85, .35);
                break;
            case Tipo.Lixo:
                L(.15, .25, .85, .25); L(.4, .12, .6, .12);
                Lines(.25, .3, .3, .9, .7, .9, .75, .3);
                break;
            case Tipo.Lupa:
                g.DrawEllipse(null, pen, P(.38, .38), w * .26, h * .26);
                L(.58, .58, .88, .88);
                break;
            case Tipo.Olho:
            case Tipo.OlhoFechado:
            {
                var geo = new StreamGeometry();
                using (var c = geo.Open())
                {
                    c.BeginFigure(P(.06, .5), false);
                    c.CubicBezierTo(P(.3, .1), P(.7, .1), P(.94, .5));
                    c.CubicBezierTo(P(.7, .9), P(.3, .9), P(.06, .5));
                    c.EndFigure(false);
                }
                g.DrawGeometry(null, pen, geo);
                g.DrawEllipse(br, null, new Point(cx, cy), w * .12, h * .12);
                if (_tipo == Tipo.OlhoFechado) L(.15, .85, .85, .15);
                break;
            }
            case Tipo.Copiar:
                g.DrawRectangle(null, pen, new Rect(w * .3, h * .1, w * .6, h * .6), 2, 2);
                Lines(.6, .9, .1, .9, .1, .4);
                break;
            case Tipo.Varinha:
                L(.12, .88, .62, .38); L(.7, .1, .7, .3); L(.6, .2, .8, .2); L(.88, .45, .88, .6); L(.8, .52, .96, .52);
                break;
            case Tipo.Celular:
                g.DrawRectangle(null, pen, new Rect(w * .25, 1, w * .5, h - 2), 3, 3);
                L(.46, .82, .54, .82);
                break;
            case Tipo.Raio:
                Lines(.58, .06, .22, .56, .5, .56, .42, .94, .78, .44, .5, .44, .58, .06);
                break;
            case Tipo.Tomada:
                L(.36, .06, .36, .28); L(.64, .06, .64, .28);
                g.DrawRectangle(null, pen, new Rect(w * .18, h * .28, w * .64, h * .34), 3, 3);
                Lines(.5, .62, .5, .78, .66, .94);
                break;
            case Tipo.Gabinete:
                g.DrawRectangle(null, pen, new Rect(w * .2, h * .06, w * .6, h * .88), 2, 2);
                g.DrawEllipse(null, pen, P(.5, .36), w * .16, h * .16);
                L(.32, .74, .68, .74);
                break;
            case Tipo.Sessao:
                g.DrawEllipse(null, pen, new Point(cx, cy), w * .42, h * .42);
                g.DrawEllipse(br, null, new Point(cx, cy), w * .16, h * .16);
                break;
            case Tipo.Desligar:
                g.DrawGeometry(null, pen, Draw.Arc(new Point(cx, cy * 1.08), w * .38, -55, 290));
                L(.5, .06, .5, .46);
                break;
            case Tipo.Disco:
                g.DrawRectangle(null, pen, new Rect(w * .08, h * .3, w * .84, h * .4), 3, 3);
                g.DrawEllipse(br, null, P(.78, .5), w * .05, h * .05);
                L(.2, .5, .5, .5);
                break;
            case Tipo.Alerta:
                g.DrawGeometry(null, pen, Draw.Poly(new[] { P(.5, .08), P(.94, .88), P(.06, .88) }, true, false));
                L(.5, .38, .5, .6);
                g.DrawEllipse(br, null, P(.5, .74), w * .05, h * .05);
                break;
            case Tipo.Check:
                Lines(.15, .52, .4, .76, .86, .24);
                break;
            case Tipo.Download:
                L(.5, .08, .5, .66); Lines(.26, .44, .5, .68, .74, .44); L(.14, .92, .86, .92);
                break;
            case Tipo.Atualizar:
                g.DrawGeometry(null, pen, Draw.Arc(new Point(cx, cy), w * .36, -60, 300));
                Lines(.78, .06, .7, .22, .86, .26);
                break;
            case Tipo.Fechar:
                L(.2, .2, .8, .8); L(.8, .2, .2, .8);
                break;
            case Tipo.Relogio:
                g.DrawEllipse(null, pen, new Point(cx, cy), w * .42, h * .42);
                L(.5, .5, .5, .24); L(.5, .5, .68, .6);
                break;
<<<<<<< HEAD
            case Tipo.Etiqueta:
                // Versões: etiqueta com o furo
                Lines(.1, .1, .52, .1, .92, .5, .52, .9, .1, .48, .1, .1);
                g.DrawEllipse(null, pen, new Point(w * .3, h * .3), w * .07, h * .07);
=======
            case Tipo.Coracao:
                // Saúde: coração com o pulso no meio
                {
                    double[] hx = { .5, .12, .08, .18, .34, .5, .66, .82, .92, .88, .5 };
                    double[] hy = { .9, .52, .32, .16, .13, .27, .13, .16, .32, .52, .9 };
                    for (int i = 1; i < hx.Length; i++) L(hx[i - 1], hy[i - 1], hx[i], hy[i]);
                    L(.22, .5, .38, .5); L(.38, .5, .45, .34); L(.45, .34, .55, .66); L(.55, .66, .62, .5); L(.62, .5, .78, .5);
                }
>>>>>>> origin/main
                break;
            case Tipo.Lampada:
                // Lâmpada: bulbo aberto embaixo, rosca e três raios de luz
                g.DrawGeometry(null, pen, Draw.Arc(P(.5, .40), w * .26, 130, 280));
                L(.31, .58, .39, .74); L(.69, .58, .61, .74);
                L(.39, .78, .61, .78); L(.42, .92, .58, .92);
                L(.5, 0, .5, .06); L(.06, .22, .13, .27); L(.94, .22, .87, .27);
                break;
            case Tipo.Chip:
                g.DrawRectangle(null, pen, new Rect(w * .24, h * .24, w * .52, h * .52), 2, 2);
                foreach (var f in new[] { .38, .62 })
                {
                    L(f, .06, f, .24); L(f, .76, f, .94); L(.06, f, .24, f); L(.76, f, .94, f);
                }
                break;
        }
    }
}

/// <summary>Fundo da janela: escuro, dois brilhos e o quadriculado (igual ao Windows).</summary>
public sealed class HudFundo : Control
{
    public override void Render(DrawingContext g)
    {
        var r = new Rect(Bounds.Size);
        g.FillRectangle(Hud.B(Hud.Back), r);
        Glow(g, new Point(330, 150), 620, Hud.Accent, Hud.Dark ? 30 : 16);
        Glow(g, new Point(r.Width - 300, r.Height - 80), 560, Hud.Good, Hud.Dark ? 20 : 10);
        const double step = 34;
        var pen = new Pen(Hud.B(Hud.HudGrid), 1);
        for (double x = 0.5; x < r.Width; x += step) g.DrawLine(pen, new Point(x, 0), new Point(x, r.Height));
        for (double y = 0.5; y < r.Height; y += step) g.DrawLine(pen, new Point(0, y), new Point(r.Width, y));
    }

    static void Glow(DrawingContext g, Point c, double radius, Color color, int alpha)
    {
        var br = new RadialGradientBrush
        {
            GradientStops = { new GradientStop(Color.FromArgb((byte)alpha, color.R, color.G, color.B), 0), new GradientStop(Color.FromArgb(0, color.R, color.G, color.B), 1) },
        };
        g.DrawEllipse(br, null, c, radius, radius);
    }
}

/// <summary>Cartão com cantoneiras claras, faixa lateral colorida e fundo levemente tingido (Card do Windows).</summary>
public class Cartao : Decorator
{
    public double Radius { get; set; } = 14;
    public Color? Stripe { get; set; }
    public Color? Glow { get; set; }
    public Color? BorderColor { get; set; }
    public bool Corners { get; set; } = true;

    public Cartao() { Padding = new Thickness(16, 14); ClipToBounds = false; }

    public Cartao(Control child, Color? glow = null, Color? stripe = null) : this() { Child = child; Glow = glow; Stripe = stripe; }

    public void Tint(Color? glow, Color? stripe = null) { Glow = glow; Stripe = stripe; InvalidateVisual(); }

    public override void Render(DrawingContext g)
    {
        var r = new Rect(1.5, 1.5, Math.Max(0, Bounds.Width - 3), Math.Max(0, Bounds.Height - 3));
        var fill = Glow is Color gc ? Hud.Mix(Hud.Surface, gc, Hud.Dark ? .10 : .055) : Hud.Surface;
        var tint = Stripe ?? Glow;
        var bc = BorderColor ?? (tint is Color t ? Hud.Mix(Hud.HudBorder, t, Hud.Dark ? .45 : .3) : Hud.HudBorder);
        g.DrawRectangle(Hud.B(fill), new Pen(Hud.B(bc), BorderColor.HasValue ? 1.6 : 1), r, Radius, Radius);
        if (Stripe is Color sc)
            using (g.PushClip(new Rect(0, 0, Radius + 2, Bounds.Height)))
                g.DrawRectangle(null, new Pen(Hud.B(sc), 2), r, Radius, Radius);
        if (Corners) DrawCorners(g, r, Radius, Hud.Alpha(BorderColor ?? Hud.HudCorner, .82));
    }

    public static void DrawCorners(DrawingContext g, Rect r, double rad, Color c)
    {
        double d = Math.Min(rad * 2, Math.Min(r.Width, r.Height));
        if (d < 4) return;
        const double len = 12;
        var pen = Draw.Pen(c, 2);
        var a = new StreamGeometry();
        using (var ctx = a.Open())
        {
            ctx.BeginFigure(new Point(r.X, r.Y + d / 2 + len), false);
            ctx.LineTo(new Point(r.X, r.Y + d / 2));
            ctx.ArcTo(new Point(r.X + d / 2, r.Y), new Size(d / 2, d / 2), 0, false, SweepDirection.Clockwise);
            ctx.LineTo(new Point(r.X + d / 2 + len, r.Y));
            ctx.EndFigure(false);
            ctx.BeginFigure(new Point(r.Right, r.Bottom - d / 2 - len), false);
            ctx.LineTo(new Point(r.Right, r.Bottom - d / 2));
            ctx.ArcTo(new Point(r.Right - d / 2, r.Bottom), new Size(d / 2, d / 2), 0, false, SweepDirection.Clockwise);
            ctx.LineTo(new Point(r.Right - d / 2 - len, r.Bottom));
            ctx.EndFigure(false);
        }
        g.DrawGeometry(null, pen, a);
    }
}

/// <summary>Medidor em arco (Telemetria): número grande no meio, nome e detalhe embaixo.</summary>
public sealed class Medidor : Control
{
    readonly Smooth _v = new() { Tau = .25, Eps = .05 };
    Func<double, bool>? _anim;
    public double Max { get; set; } = 100;
    public Color Color { get; set; } = Hud.Sky;
    public string Label { get; set; } = "";
    public string Detail { get; set; } = "";
    public string Unit { get; set; } = "°";
    public double? Value { get; private set; }

    public void Set(double? v)
    {
        Value = v;
        if (_v.Set(v)) Anim.Run(_anim ??= dt => { bool more = _v.Step(dt); InvalidateVisual(); return more && IsEffectivelyVisible; });
        else InvalidateVisual();
    }

    public override void Render(DrawingContext g)
    {
        double w = Bounds.Width, h = Bounds.Height;
        double size = Math.Min(w, h - 34);
        if (size < 30) return;
        var c = new Point(w / 2, 8 + size / 2);
        double rad = size / 2 - 8, thick = Math.Max(6, size * .07);
        g.DrawGeometry(null, Draw.Pen(Hud.Alpha(Hud.Border, .9), thick), Draw.Arc(c, rad, 135, 270));
        // marcas finas
        var tick = Draw.Pen(Hud.Alpha(Hud.SubText, .25), 1, PenLineCap.Flat);
        for (int i = 0; i <= 10; i++)
        {
            double a = (135 + i * 27) * Math.PI / 180;
            g.DrawLine(tick, new Point(c.X + Math.Cos(a) * (rad - thick - 3), c.Y + Math.Sin(a) * (rad - thick - 3)), new Point(c.X + Math.Cos(a) * (rad - thick - 8), c.Y + Math.Sin(a) * (rad - thick - 8)));
        }
        if (_v.Target != null)
        {
            double t = Math.Clamp(_v.Current / Max, 0, 1);
            if (t > 0.002)
            {
                var col = Color;
                g.DrawGeometry(null, Draw.Pen(Hud.Alpha(col, .25), thick + 8), Draw.Arc(c, rad, 135, 270 * t));
                g.DrawGeometry(null, Draw.Pen(col, thick), Draw.Arc(c, rad, 135, 270 * t));
            }
        }
        string num = _v.Target != null ? Math.Round(_v.Current).ToString("0") + Unit : "—";
        var ft = Draw.Text(num, size * .26, Hud.Text, Hud.Title, FontWeight.Bold);
        g.DrawText(ft, new Point(c.X - ft.Width / 2, c.Y - ft.Height / 2));
        var lt = Draw.Text(Label.ToUpperInvariant(), 13, Hud.Text, Hud.Title, FontWeight.Bold);
        g.DrawText(lt, new Point(w / 2 - lt.Width / 2, h - 32));
        if (Detail.Length > 0)
        {
            var dt = Draw.Text(Detail, 10.5, Hud.Mix(Color, Hud.Text, .2), Hud.Mono);
            g.DrawText(dt, new Point(w / 2 - dt.Width / 2, h - 15));
        }
    }
}

/// <summary>Linha pequena com o histórico recente (ao lado do RPM da ventoinha).</summary>
public sealed class Sparkline : Control
{
    readonly List<float> _v = new();
    public Color Color { get; set; } = Hud.Accent;
    public int Capacity { get; set; } = 75;

    public void Push(float? v)
    {
        if (v is not float f || !float.IsFinite(f)) return;
        _v.Add(f);
        if (_v.Count > Capacity) _v.RemoveAt(0);
        InvalidateVisual();
    }

    public override void Render(DrawingContext g)
    {
        double w = Bounds.Width, h = Bounds.Height - 10;
        if (_v.Count < 2 || w < 10) return;
        float min = _v.Min(), max = _v.Max();
        if (max - min < 1) { max += .5f; min -= .5f; }
        var pts = new List<Point>();
        for (int i = 0; i < _v.Count; i++)
            pts.Add(new Point(w * i / (Capacity - 1) + (w - w * (_v.Count - 1) / (Capacity - 1)), 2 + (h - 4) * (1 - (_v[i] - min) / (max - min))));
        g.DrawGeometry(null, Draw.Pen(Color, 1.5), Draw.Poly(pts, false, false));
        var lab = Draw.Text("HISTÓRICO 75 s", 7.5, Hud.SubText, Hud.Mono);
        g.DrawText(lab, new Point(w - lab.Width, h + 1));
    }
}

/// <summary>Barra da meta do mês: parte usada + traço da previsão do fim do mês.</summary>
public sealed class BarraMeta : Control
{
    public double Usado { get; set; }
    public double Previsto { get; set; }
    public Color Cor { get; set; } = Hud.Good;
    public Color CorPrevisao { get; set; } = Hud.Accent;

    public override void Render(DrawingContext g)
    {
        double W = Bounds.Width, H = Bounds.Height;
        var bar = new Rect(0, (H - 10) / 2, W, 10);
        g.DrawRectangle(Hud.B(Hud.Alpha(Hud.Border, .8)), null, bar, 5, 5);
        double u = Math.Clamp(Usado, 0, 1);
        if (u > 0) g.DrawRectangle(Hud.B(Cor), null, new Rect(0, bar.Y, Math.Max(10, W * u), bar.Height), 5, 5);
        double fx = Math.Clamp(W * Math.Clamp(Previsto, 0, 1), 1, W - 1);
        g.DrawLine(new Pen(Hud.B(CorPrevisao), 2), new Point(fx, 0), new Point(fx, H));
    }
}

/// <summary>Barra fina de porcentagem com degradê (desliza até o valor novo).</summary>
public sealed class BarraPct : Control
{
    readonly Smooth _v = new() { Tau = .2, Eps = .1 };
    Func<double, bool>? _anim;
    public Color Color { get; set; } = Hud.Accent;

    public BarraPct() { Height = 4; }

    public void Set(double? pct)
    {
        if (_v.Set(pct)) Anim.Run(_anim ??= dt => { bool more = _v.Step(dt); InvalidateVisual(); return more && IsEffectivelyVisible; });
        else InvalidateVisual();
    }

    public override void Render(DrawingContext g)
    {
        var r = new Rect(Bounds.Size);
        g.DrawRectangle(Hud.B(Hud.Alpha(Hud.Border, .8)), null, r, r.Height / 2, r.Height / 2);
        if (_v.Target == null) return;
        double t = Math.Clamp(_v.Current / 100, 0, 1);
        if (t <= 0) return;
        var br = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative),
            GradientStops = { new GradientStop(Hud.Mix(Color, Hud.Back, .35), 0), new GradientStop(Color, 1) },
        };
        g.DrawRectangle(br, null, new Rect(0, 0, r.Width * t, r.Height), r.Height / 2, r.Height / 2);
    }
}

/// <summary>Controle segmentado (Automático | Manual | Curva), com o destaque deslizando.</summary>
public sealed class Segmentado : Control
{
    readonly string[] _items;
    readonly Smooth _pos = new() { Tau = .07, Eps = .01 };
    Func<double, bool>? _anim;
    int _sel, _hover = -1;
    public Color[]? Colors { get; set; }
    public event Action<int>? Changed;

    public Segmentado(params string[] items)
    {
        _items = items;
        Height = 32;
        Cursor = new Cursor(StandardCursorType.Hand);
        _pos.Set(0);
    }

    Color ItemColor(int i) => Colors is { } c && i < c.Length ? c[i] : Hud.Accent;

    public int SelectedIndex
    {
        get => _sel;
        set
        {
            if (value == _sel) return;
            _sel = value;
            if (_pos.Set(value)) Anim.Run(_anim ??= dt => { bool more = _pos.Step(dt); InvalidateVisual(); return more; });
            InvalidateVisual();
        }
    }

    double[] Widths()
    {
        var ws = _items.Select(s => Draw.Text(s, 12, Hud.Text, null, FontWeight.SemiBold).Width + 26).ToArray();
        return ws;
    }

    protected override Size MeasureOverride(Size availableSize) => new(Widths().Sum() + 6, 32);

    int IndexAt(Point p)
    {
        var ws = Widths();
        double x = 3;
        for (int i = 0; i < ws.Length; i++) { if (p.X >= x && p.X < x + ws[i]) return i; x += ws[i]; }
        return -1;
    }

    protected override void OnPointerMoved(PointerEventArgs e) { base.OnPointerMoved(e); int i = IndexAt(e.GetPosition(this)); if (i != _hover) { _hover = i; InvalidateVisual(); } }
    protected override void OnPointerExited(PointerEventArgs e) { base.OnPointerExited(e); _hover = -1; InvalidateVisual(); }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!IsEnabled) return;
        int i = IndexAt(e.GetPosition(this));
        if (i < 0 || i == _sel) return;
        SelectedIndex = i;
        Changed?.Invoke(i);
    }

    public override void Render(DrawingContext g)
    {
        var ws = Widths();
        var r = new Rect(0.5, 0.5, ws.Sum() + 5, Bounds.Height - 1);
        g.DrawRectangle(Hud.B(Hud.Surface2), new Pen(Hud.B(Hud.HudBorder), 1), r, 8, 8);
        // destaque deslizando
        double pos = _pos.Current;
        int i0 = (int)Math.Floor(pos), i1 = Math.Min(ws.Length - 1, i0 + 1);
        double f = pos - i0;
        double x0 = 3 + ws.Take(i0).Sum(), x1 = 3 + ws.Take(i1).Sum();
        double hx = x0 + (x1 - x0) * f, hw = ws[i0] + (ws[i1] - ws[i0]) * f;
        var c = Hud.Mix(ItemColor(i0), ItemColor(i1), f);
        g.DrawRectangle(Hud.B(Hud.Alpha(c, .22)), new Pen(Hud.B(Hud.Alpha(c, .85)), 1), new Rect(hx, 3, hw, Bounds.Height - 6), 6, 6);
        double x = 3;
        for (int i = 0; i < _items.Length; i++)
        {
            var col = i == _sel ? Hud.Mix(ItemColor(i), Hud.Text, .35) : i == _hover ? Hud.Text : Hud.SubText;
            var ft = Draw.Text(_items[i], 12, IsEnabled ? col : Hud.Alpha(col, .5), null, FontWeight.SemiBold);
            g.DrawText(ft, new Point(x + (ws[i] - ft.Width) / 2, (Bounds.Height - ft.Height) / 2));
            x += ws[i];
        }
    }
}

/// <summary>Ícone da ventoinha num quadrado com borda colorida; as pás giram conforme o RPM.</summary>
public sealed class IconeVentoinha : Control
{
    double _angle, _speed;
    Func<double, bool>? _anim;
    public Color Color { get; set; } = Hud.Accent;
    float? _rpm;

    public IconeVentoinha() { Width = 38; Height = 38; }

    public void SetRpm(float? rpm)
    {
        _rpm = rpm;
        if (rpm is > 0) Anim.Run(_anim ??= dt =>
        {
            double target = (_rpm ?? 0) / 60.0 * 360 * 0.12;   // devagar o bastante para enxergar
            _speed += (target - _speed) * Math.Min(1, dt * 2);
            _angle = (_angle + _speed * dt) % 360;
            InvalidateVisual();
            return IsEffectivelyVisible && (_speed > 1 || _rpm > 0);
        });
        else InvalidateVisual();
    }

    public override void Render(DrawingContext g)
    {
        var r = new Rect(1, 1, Bounds.Width - 2, Bounds.Height - 2);
        g.DrawRectangle(Hud.B(Hud.Alpha(Color, .12)), new Pen(Hud.B(Hud.Alpha(Color, .7)), 1.2), r, 9, 9);
        double cx = Bounds.Width / 2, cy = Bounds.Height / 2, s = Bounds.Width * .32;
        var br = Hud.B(Color);
        using (g.PushTransform(Matrix.CreateTranslation(-cx, -cy) * Matrix.CreateRotation(_angle * Math.PI / 180) * Matrix.CreateTranslation(cx, cy)))
            for (int i = 0; i < 3; i++)
            {
                var geo = new StreamGeometry();
                using (var c = geo.Open())
                {
                    c.BeginFigure(new Point(cx, cy), true);
                    c.CubicBezierTo(new Point(cx - s * .1, cy - s * .9), new Point(cx + s * .76, cy - s), new Point(cx + s * .4, cy - s * .24));
                    c.LineTo(new Point(cx, cy));
                    c.EndFigure(true);
                }
                using (g.PushTransform(Matrix.CreateTranslation(-cx, -cy) * Matrix.CreateRotation(i * 2 * Math.PI / 3) * Matrix.CreateTranslation(cx, cy)))
                    g.DrawGeometry(br, null, geo);
            }
        g.DrawEllipse(Hud.B(Hud.Surface), Draw.Pen(Color, 1.2), new Point(cx, cy), s * .22, s * .22);
        g.DrawEllipse(null, Draw.Pen(Hud.Alpha(Color, .6), 1.2), new Point(cx, cy), s * 1.08, s * 1.08);
    }
}

/// <summary>Uma série de um gráfico de linhas.</summary>
public sealed class Serie
{
    public string Key = "", Label = "", Unit = "";
    public Color Color;
    public float?[] Values = Array.Empty<float?>();
    public bool Visible = true;
}

/// <summary>Gráfico de linhas no tempo (Gráficos e o gráfico de 60 s da aba Ventoinhas).</summary>
public sealed class GraficoLinhas : Control
{
    public List<Serie> Series { get; } = new();
    /// <summary>Segundos entre dois pontos.</summary>
    public double StepSec { get; set; } = 1;
    public string Unit { get; set; } = "°C";
    public double? FixedMin { get; set; }
    public double? FixedMax { get; set; }
    /// <summary>Eventos da linha do tempo (posição i..j nos valores).</summary>
    public List<ControleVentoinhasMobile.Services.HistoryMarkDto>? Marks { get; set; }
    /// <summary>Clicou numa marca: abre o evento na aba Linha do tempo.</summary>
    public event Action<long>? MarkClicked;
    readonly List<(Rect r, ControleVentoinhasMobile.Services.HistoryMarkDto m)> _markHits = new();
    Point? _mouse;

    public GraficoLinhas() { ClipToBounds = true; }

    public void Refresh() => InvalidateVisual();

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        var p = e.GetPosition(this);
        foreach (var (r, m) in _markHits) if (r.Contains(p)) { MarkClicked?.Invoke(m.Id); return; }
    }

    protected override void OnPointerMoved(PointerEventArgs e) { base.OnPointerMoved(e); _mouse = e.GetPosition(this); InvalidateVisual(); }
    protected override void OnPointerExited(PointerEventArgs e) { base.OnPointerExited(e); _mouse = null; InvalidateVisual(); }

    public override void Render(DrawingContext g)
    {
        double W = Bounds.Width, H = Bounds.Height;
        if (W < 120 || H < 60) return;   // ainda sem tamanho (troca de layout): nada a desenhar
        const double left = 44, right = 10, top = 18, bottom = 22;
        var plot = new Rect(left, top, Math.Max(10, W - left - right), Math.Max(10, H - top - bottom));
        var vis = Series.Where(s => s.Visible && s.Values.Length > 1).ToList();
        int n = vis.Count == 0 ? 0 : vis.Max(s => s.Values.Length);
        double min = double.MaxValue, max = double.MinValue;
        foreach (var s in vis) foreach (var v in s.Values) if (v is float f && float.IsFinite(f)) { min = Math.Min(min, f); max = Math.Max(max, f); }
        if (min > max) { min = 0; max = 100; }
        if (FixedMin is double fm) min = Math.Min(min, fm);
        if (FixedMax is double fx) max = Math.Max(max, fx);
        double span = max - min;
        if (span < 5) { max += (5 - span) / 2; min -= (5 - span) / 2; span = 5; }
        double stepY = NiceStep(span / 4);
        min = Math.Floor(min / stepY) * stepY; max = Math.Ceiling(max / stepY) * stepY;
        if (min < 0 && Series.All(s => s.Values.All(v => v is null or >= 0))) min = 0;
        span = Math.Max(1e-6, max - min);

        var gridPen = new Pen(Hud.B(Hud.Alpha(Hud.HudBorder, .7)), 1, new DashStyle(new double[] { 2, 4 }, 0));
        for (double y = min; y <= max + 1e-6; y += stepY)
        {
            double py = plot.Bottom - (y - min) / span * plot.Height;
            g.DrawLine(gridPen, new Point(plot.Left, py), new Point(plot.Right, py));
            var t = Draw.Text(y.ToString(stepY < 1 ? "0.0" : "0"), 10, Hud.SubText, Hud.Mono);
            g.DrawText(t, new Point(plot.Left - t.Width - 6, py - t.Height / 2));
        }
        var ut = Draw.Text(Unit, 9.5, Hud.SubText, Hud.Mono);
        g.DrawText(ut, new Point(4, 0));
        if (n < 2) return;
        double totalSec = (n - 1) * StepSec;
        foreach (var frac in new[] { 0.0, 0.25, 0.5, 0.75, 1.0 })
        {
            int secAgo = (int)Math.Round(totalSec * (1 - frac));
            if (totalSec >= 60) secAgo = (int)(Math.Round(secAgo / 5.0) * 5);   // -4min59s vira -5min
            string lab = frac == 1 || secAgo == 0 ? "agora" : secAgo >= 60 ? $"-{secAgo / 60}min{(secAgo % 60 > 0 ? $"{secAgo % 60}s" : "")}" : $"-{secAgo}s";
            var t = Draw.Text(lab, 9.5, Hud.SubText, Hud.Mono);
            double px = plot.Left + plot.Width * frac;
            g.DrawText(t, new Point(Math.Clamp(px - t.Width / 2, plot.Left - 10, Math.Max(plot.Left - 10, plot.Right - t.Width)), plot.Bottom + 5));
        }

        foreach (var s in vis)
        {
            var pts = new List<Point>();
            var fillPts = new List<Point>();
            int off = n - s.Values.Length;
            void Flush()
            {
                if (pts.Count < 2) { pts.Clear(); return; }
                if (vis.Count == 1)
                {
                    var area = new List<Point>(pts) { new(pts[^1].X, plot.Bottom), new(pts[0].X, plot.Bottom) };
                    var br = new LinearGradientBrush
                    {
                        StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
                        GradientStops = { new GradientStop(Hud.Alpha(s.Color, .28), 0), new GradientStop(Hud.Alpha(s.Color, 0), 1) },
                    };
                    g.DrawGeometry(br, null, Draw.Poly(area, true, true));
                }
                g.DrawGeometry(null, Draw.Pen(s.Color, 1.8), Draw.Poly(pts, false, false));
                pts.Clear();
            }
            for (int i = 0; i < s.Values.Length; i++)
            {
                if (s.Values[i] is not float v || !float.IsFinite(v)) { Flush(); continue; }
                pts.Add(new Point(plot.Left + plot.Width * (i + off) / (n - 1), plot.Bottom - (v - min) / span * plot.Height));
            }
            Flush();
        }

        // Marcas da linha do tempo: faixa na cor do tipo e o selo em cima
        _markHits.Clear();
        ControleVentoinhasMobile.Services.HistoryMarkDto? hover = null;
        if (Marks is { Count: > 0 })
        {
            var hc = new AvaloniaHud(g);
            var surface = new ControleVentoinhas.Rgba(Hud.Surface.R, Hud.Surface.G, Hud.Surface.B);
            double lastX = double.NegativeInfinity;
            foreach (var mk in Marks.OrderBy(k => k.I))
            {
                var info = ControleVentoinhas.TimelineKinds.Of(mk.Kind);
                var col = Color.FromRgb(info.Color.R, info.Color.G, info.Color.B);
                double x1 = plot.Left + plot.Width * Math.Clamp(mk.I, 0, n - 1) / (n - 1), x2 = plot.Left + plot.Width * Math.Clamp(mk.J, 0, n - 1) / (n - 1);
                if (x2 - x1 >= 2) g.DrawRectangle(Hud.B(Hud.Alpha(col, mk.Level >= 2 ? .16 : .11)), null, new Rect(x1, plot.Top, x2 - x1, plot.Height));
                g.DrawLine(new Pen(Hud.B(Hud.Alpha(col, .8)), 1.2, new DashStyle(new double[] { 3, 3 }, 0)), new Point(x1, plot.Top + 16), new Point(x1, plot.Bottom));
                double by = plot.Top + 8 + (x1 - lastX < 16 ? 14 : 0);
                lastX = x1;
                ControleVentoinhas.TimelineDraw.Badge(hc, mk.Kind, (float)x1, (float)by, mk.Level >= 2 ? 8.5f : 7.5f, surface);
                var hit = new Rect(x1 - 10, by - 10, 20, 20);
                _markHits.Add((hit, mk));
                if (_mouse is Point mp && hit.Contains(mp)) hover = mk;
            }
        }
        if (hover != null)
        {
            var info = ControleVentoinhas.TimelineKinds.Of(hover.Kind);
            var col = Color.FromRgb(info.Color.R, info.Color.G, info.Color.B);
            var fts = new[] { Draw.Text(hover.Title, 11.5, Hud.Text, Hud.Mono), Draw.Text(info.Name, 10.5, col, Hud.Mono), Draw.Text("Clique para ver na linha do tempo", 10.5, Hud.Accent, Hud.Mono) };
            double bw = fts.Max(f => f.Width) + 16, bh = fts.Sum(f => f.Height) + 10;
            double bx = Math.Min(_mouse!.Value.X + 12, plot.Right - bw);
            g.DrawRectangle(Hud.B(Hud.Alpha(Hud.Surface, .96)), new Pen(Hud.B(col), 1), new Rect(bx, plot.Top + 26, bw, bh), 6, 6);
            double yy = plot.Top + 31;
            foreach (var f in fts) { g.DrawText(f, new Point(bx + 8, yy)); yy += f.Height; }
            Cursor = new Cursor(StandardCursorType.Hand);
            return;
        }
        Cursor = Cursor.Default;

        // Linha do mouse com os valores daquele instante
        if (_mouse is Point m && plot.Contains(m))
        {
            int idx = (int)Math.Round((m.X - plot.Left) / plot.Width * (n - 1));
            double px = plot.Left + plot.Width * idx / (n - 1);
            g.DrawLine(new Pen(Hud.B(Hud.Alpha(Hud.Text, .35)), 1), new Point(px, plot.Top), new Point(px, plot.Bottom));
            var lines = new List<(string, Color)>();
            int secAgo = (int)Math.Round((n - 1 - idx) * StepSec);
            lines.Add((secAgo < 1 ? "agora" : secAgo >= 60 ? $"há {secAgo / 60} min{(secAgo % 60 > 0 ? $" {secAgo % 60} s" : "")}" : $"há {secAgo} s", Hud.SubText));
            foreach (var s in vis)
            {
                int k = idx - (n - s.Values.Length);
                if (k < 0 || k >= s.Values.Length || s.Values[k] is not float v) continue;
                lines.Add(($"{s.Label}: {v:0.#} {s.Unit}", s.Color));
                g.DrawEllipse(Hud.B(s.Color), null, new Point(px, plot.Bottom - (v - min) / span * plot.Height), 3.5, 3.5);
            }
            var fts = lines.Select(l => Draw.Text(l.Item1, 11, l.Item2 == Hud.SubText ? Hud.SubText : Hud.Mix(l.Item2, Hud.Text, .3), Hud.Mono)).ToList();
            double bw = fts.Max(f => f.Width) + 16, bh = fts.Sum(f => f.Height) + 10;
            double bx = px + 10 + bw > plot.Right ? px - 10 - bw : px + 10;
            g.DrawRectangle(Hud.B(Hud.Alpha(Hud.Surface, .95)), new Pen(Hud.B(Hud.HudBorder), 1), new Rect(bx, plot.Top + 4, bw, bh), 6, 6);
            double yy = plot.Top + 9;
            foreach (var f in fts) { g.DrawText(f, new Point(bx + 8, yy)); yy += f.Height; }
        }
    }

    static double NiceStep(double raw)
    {
        if (raw <= 0) return 1;
        double p = Math.Pow(10, Math.Floor(Math.Log10(raw)));
        double f = raw / p;
        return (f < 1.5 ? 1 : f < 3 ? 2 : f < 7 ? 5 : 10) * p;
    }
}

/// <summary>Barras verticais (consumo por dia): parte forte = uso pesado, parte clara = uso leve; passe o mouse para ver o dia.</summary>
public sealed class Barras : Control
{
    public sealed record Barra(string Label, double Value, double Light, Color Color, string[] Tip);
    public List<Barra> Items { get; } = new();
    public string Unit { get; set; } = "";
    public string Format { get; set; } = "0.0";
    Point? _mouse;

    public Barras()
    {
        PointerMoved += (_, e) => { _mouse = e.GetPosition(this); InvalidateVisual(); };
        PointerExited += (_, _) => { _mouse = null; InvalidateVisual(); };
    }

    public override void Render(DrawingContext g)
    {
        double W = Bounds.Width, H = Bounds.Height;
        g.DrawRectangle(Brushes.Transparent, null, new Rect(Bounds.Size));   // recebe o mouse no fundo também
        if (Items.Count == 0 || W < 20) return;
        const double bottom = 18, top = 16;
        double max = Math.Max(0.0001, Items.Max(i => i.Value));
        double slot = W / Items.Count, bw = Math.Max(3, slot * .62);
        int hover = _mouse is Point m && m.Y < H ? Math.Clamp((int)(m.X / slot), 0, Items.Count - 1) : -1;
        for (int i = 0; i < Items.Count; i++)
        {
            var b = Items[i];
            double bh = (H - bottom - top) * b.Value / max;
            double x = i * slot + (slot - bw) / 2, y = H - bottom - bh;
            if (i == hover) g.DrawRectangle(Hud.B(Hud.Alpha(b.Color, .08)), null, new Rect(i * slot + 1, top - 6, slot - 2, H - bottom - top + 8), 4, 4);
            if (bh > 0.5)
            {
                // Parte clara (uso leve ou parado) embaixo, parte forte (uso pesado) em cima
                double lh = Math.Clamp(b.Light / Math.Max(0.0001, b.Value), 0, 1) * bh;
                var forte = new LinearGradientBrush
                {
                    StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
                    GradientStops = { new GradientStop(b.Color, 0), new GradientStop(Hud.Mix(b.Color, Hud.Surface, .25), 1) },
                };
                g.DrawRectangle(Hud.B(Hud.Alpha(b.Color, i == hover ? .45 : .32)), null, new Rect(x, y, bw, bh), 3, 3);
                if (bh - lh > 0.5) g.DrawRectangle(forte, null, new Rect(x, y, bw, bh - lh), 3, 3);
            }
            if (Items.Count <= 16 || i % 3 == 0 || i == Items.Count - 1 || i == hover)
            {
                var t = Draw.Text(b.Label, 9, i == hover ? Hud.Text : Hud.SubText, Hud.Mono);
                g.DrawText(t, new Point(x + bw / 2 - t.Width / 2, H - bottom + 4));
            }
            if (Items.Count <= 12 && b.Value > 0)
            {
                var t = Draw.Text(b.Value.ToString(Format), 9.5, Hud.Text, Hud.Mono);
                g.DrawText(t, new Point(x + bw / 2 - t.Width / 2, y - t.Height - 1));
            }
        }
        if (hover < 0 || Items[hover].Tip.Length == 0) return;
        var hb = Items[hover];
        var fts = hb.Tip.Select((l, k) => Draw.Text(l, 11, k == 0 ? Hud.Mix(hb.Color, Hud.Text, .3) : Hud.Text, Hud.Mono)).ToList();
        double boxW = fts.Max(f => f.Width) + 16, boxH = fts.Sum(f => f.Height) + 10;
        double cx = hover * slot + slot / 2;
        double bx = cx + 12 + boxW > W ? cx - 12 - boxW : cx + 12;
        g.DrawRectangle(Hud.B(Hud.Alpha(Hud.Surface, .96)), new Pen(Hud.B(Hud.HudBorder), 1), new Rect(bx, 2, boxW, boxH), 6, 6);
        double yy = 7;
        foreach (var f in fts) { g.DrawText(f, new Point(bx + 8, yy)); yy += f.Height; }
    }
}

/// <summary>Editor da curva temperatura → velocidade: arrastar pontos, clique duplo cria, botão direito apaga.</summary>
public sealed class EditorCurva : Control
{
    public List<(float T, float P)> Points { get; } = new();
    public Color Color { get; set; } = Hud.ModeCurve;
    public float? CurrentTemp { get; set; }
    public float? CurrentPercent { get; set; }
    public float MinPercent { get; set; }
    public event Action? Changed;
    const float TMin = 20, TMax = 100;
    int _drag = -1, _hover = -1;

    public EditorCurva() { Height = 230; Cursor = new Cursor(StandardCursorType.Hand); ClipToBounds = true; }

    Rect Plot => new(40, 22, Math.Max(10, Bounds.Width - 52), Math.Max(10, Bounds.Height - 46));
    Point ToPx(float t, float p) { var r = Plot; return new(r.Left + (t - TMin) / (TMax - TMin) * r.Width, r.Bottom - p / 100 * r.Height); }
    (float T, float P) FromPx(Point q)
    {
        var r = Plot;
        float t = (float)(TMin + (q.X - r.Left) / r.Width * (TMax - TMin)), p = (float)((r.Bottom - q.Y) / r.Height * 100);
        return (MathF.Round(Math.Clamp(t, TMin, TMax)), MathF.Round(Math.Clamp(p, 0, 100)));
    }

    int Hit(Point q)
    {
        for (int i = 0; i < Points.Count; i++)
        {
            var p = ToPx(Points[i].T, Points[i].P);
            if (Math.Abs(p.X - q.X) < 10 && Math.Abs(p.Y - q.Y) < 10) return i;
        }
        return -1;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var q = e.GetPosition(this);
        int i = Hit(q);
        var props = e.GetCurrentPoint(this).Properties;
        if (props.IsRightButtonPressed)
        {
            if (i >= 0 && Points.Count > 2) { Points.RemoveAt(i); InvalidateVisual(); Changed?.Invoke(); }
            return;
        }
        if (e.ClickCount == 2 && i < 0 && Points.Count < 10)
        {
            var np = FromPx(q);
            Points.Add(np);
            Points.Sort((a, b) => a.T.CompareTo(b.T));
            InvalidateVisual(); Changed?.Invoke();
            return;
        }
        if (i >= 0) { _drag = i; e.Pointer.Capture(this); }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var q = e.GetPosition(this);
        if (_drag >= 0)
        {
            var np = FromPx(q);
            // não passa dos vizinhos
            float lo = _drag > 0 ? Points[_drag - 1].T + 1 : TMin, hi = _drag < Points.Count - 1 ? Points[_drag + 1].T - 1 : TMax;
            Points[_drag] = (Math.Clamp(np.T, lo, hi), np.P);
            InvalidateVisual();
            return;
        }
        int h = Hit(q);
        if (h != _hover) { _hover = h; InvalidateVisual(); }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_drag >= 0) { _drag = -1; e.Pointer.Capture(null); Changed?.Invoke(); }
    }

    public override void Render(DrawingContext g)
    {
        var r = Plot;
        g.DrawRectangle(Hud.B(Hud.Alpha(Hud.Surface2, .9)), new Pen(Hud.B(Hud.HudBorder), 1), r.Inflate(1), 6, 6);
        // Faixas de temperatura: fria, normal, alta e crítica (iguais às do programa do Windows; o vermelho puxa para o laranja para não ficar rosado no tema claro)
        var critica = Hud.Mix(Hud.Red, Hud.Orange, .35);
        foreach (var (a, b, c, nome) in new[] { (20f, 50f, Hud.Teal, "FRIA <50°C"), (50f, 70f, Hud.Lime, "NORMAL 50-70°C"), (70f, 85f, Hud.Yellow, "ALTA"), (85f, 100f, critica, "CRÍTICA") })
        {
            var p0 = ToPx(a, 100); var p1 = ToPx(b, 0);
            g.DrawRectangle(Hud.B(Hud.Alpha(c, Hud.Dark ? .05 : .07)), null, new Rect(p0, p1));
            g.DrawText(Draw.Text(nome, 9, Hud.Alpha(c, .75), Hud.Mono), new Point(p0.X + 3, r.Top - 15));
        }
        var grid = new Pen(Hud.B(Hud.Alpha(Hud.HudBorder, .8)), 1, new DashStyle(new double[] { 2, 4 }, 0));
        for (int p = 0; p <= 100; p += 25)
        {
            var y = ToPx(TMin, p).Y;
            g.DrawLine(grid, new Point(r.Left, y), new Point(r.Right, y));
            var t = Draw.Text(p + "%", 9.5, Hud.SubText, Hud.Mono);
            g.DrawText(t, new Point(r.Left - t.Width - 6, y - t.Height / 2));
        }
        for (int t = 20; t <= 100; t += 10)
        {
            var x = ToPx(t, 0).X;
            g.DrawLine(grid, new Point(x, r.Top), new Point(x, r.Bottom));
            var ft = Draw.Text(t + "°", 9.5, Hud.SubText, Hud.Mono);
            g.DrawText(ft, new Point(x - ft.Width / 2, r.Bottom + 5));
        }
        if (MinPercent > 0)
        {
            var y = ToPx(TMin, MinPercent).Y;
            g.DrawLine(new Pen(Hud.B(Hud.Alpha(Hud.Orange, .6)), 1, new DashStyle(new double[] { 4, 3 }, 0)), new Point(r.Left, y), new Point(r.Right, y));
        }
        if (Points.Count > 0)
        {
            var pts = new List<Point> { ToPx(TMin, Points[0].P) };
            pts.AddRange(Points.Select(p => ToPx(p.T, p.P)));
            pts.Add(ToPx(TMax, Points[^1].P));
            var area = new List<Point>(pts) { new(r.Right, r.Bottom), new(r.Left, r.Bottom) };
            var br = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
                GradientStops = { new GradientStop(Hud.Alpha(Color, .3), 0), new GradientStop(Hud.Alpha(Color, .02), 1) },
            };
            g.DrawGeometry(br, null, Draw.Poly(area, true, true));
            g.DrawGeometry(null, Draw.Pen(Color, 2.2), Draw.Poly(pts, false, false));
            for (int i = 0; i < Points.Count; i++)
            {
                var p = ToPx(Points[i].T, Points[i].P);
                bool hot = i == _hover || i == _drag;
                g.DrawEllipse(Hud.B(Hud.Surface), Draw.Pen(Color, 2), p, hot ? 7 : 5.5, hot ? 7 : 5.5);
                if (hot)
                {
                    var t = Draw.Text($"{Points[i].T:0}° → {Points[i].P:0}%", 11, Hud.Text, Hud.Mono);
                    double tx = Math.Clamp(p.X - t.Width / 2, r.Left, Math.Max(r.Left, r.Right - t.Width));
                    g.DrawRectangle(Hud.B(Hud.Surface), new Pen(Hud.B(Color), 1), new Rect(tx - 6, p.Y - 30, t.Width + 12, t.Height + 6), 5, 5);
                    g.DrawText(t, new Point(tx, p.Y - 27));
                }
            }
        }
        if (CurrentTemp is float ct && ct >= TMin && ct <= TMax)
        {
            var x = ToPx(ct, 0).X;
            g.DrawLine(new Pen(Hud.B(Hud.Alpha(Hud.Heat(ct), .9)), 1.5, new DashStyle(new double[] { 3, 3 }, 0)), new Point(x, r.Top), new Point(x, r.Bottom));
            if (CurrentPercent is float cp)
            {
                var p = ToPx(ct, cp);
                g.DrawEllipse(Hud.B(Hud.Alpha(Hud.Heat(ct), .3)), null, p, 9, 9);
                g.DrawEllipse(Hud.B(Hud.Heat(ct)), null, p, 4.5, 4.5);
            }
            var t = Draw.Text($"agora {ct:0}°", 10, Hud.Heat(ct), Hud.Mono);
            g.DrawText(t, new Point(Math.Min(x + 4, r.Right - t.Width), r.Top + 2));
        }
    }
}

/// <summary>O desenho comum (selos da linha do tempo) direto no DrawingContext do Avalonia.</summary>
public sealed class AvaloniaHud(DrawingContext g) : ControleVentoinhas.IHudCanvas
{
    static Color C(ControleVentoinhas.Rgba c) => Color.FromArgb(c.A, c.R, c.G, c.B);
    static IBrush B(ControleVentoinhas.Rgba c) => new SolidColorBrush(C(c));
    static Pen P(ControleVentoinhas.Rgba c, float w) => new(B(c), w) { LineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
    static List<Point> Pts(float[] xy) { var l = new List<Point>(xy.Length / 2); for (int i = 0; i + 1 < xy.Length; i += 2) l.Add(new Point(xy[i], xy[i + 1])); return l; }
    public void FillRect(float x, float y, float w, float h, ControleVentoinhas.Rgba c) => g.DrawRectangle(B(c), null, new Rect(x, y, w, h));
    public void FillRound(float x, float y, float w, float h, float r, ControleVentoinhas.Rgba c) => g.DrawRectangle(B(c), null, new Rect(x, y, w, h), r, r);
    public void StrokeRound(float x, float y, float w, float h, float r, ControleVentoinhas.Rgba c, float width, float[]? dash = null) => g.DrawRectangle(null, P(c, width), new Rect(x, y, w, h), r, r);
    public void Line(float x1, float y1, float x2, float y2, ControleVentoinhas.Rgba c, float width, float[]? dash = null, float dashOffset = 0) => g.DrawLine(P(c, width), new Point(x1, y1), new Point(x2, y2));
    public void FillCircle(float cx, float cy, float r, ControleVentoinhas.Rgba c) => g.DrawEllipse(B(c), null, new Point(cx, cy), r, r);
    public void StrokeCircle(float cx, float cy, float r, ControleVentoinhas.Rgba c, float width, float[]? dash = null) => g.DrawEllipse(null, P(c, width), new Point(cx, cy), r, r);
    public void FillPolygon(float[] xy, ControleVentoinhas.Rgba c) => g.DrawGeometry(B(c), null, Draw.Poly(Pts(xy), true, true));
    public void StrokePolyline(float[] xy, ControleVentoinhas.Rgba c, float width) => g.DrawGeometry(null, P(c, width), Draw.Poly(Pts(xy), false, false));
    public void Text(string s, float x, float y, float w, float h, ControleVentoinhas.Rgba c, float size, ControleVentoinhas.HudFont font, int align = -1, bool wrap = false)
    {
        var t = Draw.Text(s, size, C(c), Hud.Mono);
        double tx = align < 0 ? x : align == 0 ? x + (w - t.Width) / 2 : x + w - t.Width;
        g.DrawText(t, new Point(tx, y + (h - t.Height) / 2));
    }
}
