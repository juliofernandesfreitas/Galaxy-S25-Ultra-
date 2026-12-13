using System.ComponentModel;
using System.Drawing.Drawing2D;
using System.Drawing.Text;

namespace ControleVentoinhas;

/// <summary>Ícones desenhados à mão (não dependem de fonte de ícones instalada).</summary>
public enum Icon2 { None, Fan, Chart, Thermo, Gear, Spark, Pause, Play, Plus, Edit, Trash, Search, Eye, EyeOff, Copy, Wand, Phone, Bolt, Plug, Bulb, Clock, Heart, Tag }

public static class Ui
{
    public static GraphicsPath Round(RectangleF r, float rad)
    {
        var p = new GraphicsPath();
        float d = Math.Min(rad * 2, Math.Min(r.Width, r.Height));
        if (d <= 1) { p.AddRectangle(r); return p; }
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    public static void Smooth(Graphics g)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
    }

    public static Font F(float size, FontStyle style = FontStyle.Regular) => new(Theme.FontName, size, style);
    public static Font Semi(float size) => new(Theme.FontSemibold, size);
    public static Font Mono(float size, bool bold = true) => new(Theme.FontMono, size, bold ? FontStyle.Bold : FontStyle.Regular);
    /// <summary>Fonte dos títulos/números grandes do tema CyberHUD.</summary>
    public static Font Hud(float size, bool bold = true) => new(Theme.FontHud, size, bold ? FontStyle.Bold : FontStyle.Regular);

    // ===== Fundo "HUD": quadriculado + brilhos, alinhado pela janela inteira =====
    // Os painéis registrados pintam o mesmo fundo em coordenadas da janela, então não aparecem emendas.
    static readonly HashSet<Control> HudSet = new();

    /// <summary>Registra um painel com fundo HUD. paintSelf=false quando o próprio painel chama PaintHud no seu Paint.</summary>
    public static void HudBackground(Control c, bool paintSelf = true)
    {
        if (!HudSet.Add(c)) return;
        c.Disposed += (_, _) => HudSet.Remove(c);
        try { typeof(Control).GetProperty("DoubleBuffered", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)?.SetValue(c, true); } catch { }
        if (paintSelf) c.Paint += (_, e) => PaintHud(e.Graphics, c);
        c.Resize += (_, _) => c.Invalidate();
        c.ControlAdded += (_, e) => { if (e.Control != null) Adopt(e.Control); };
        foreach (Control ch in c.Controls) Adopt(ch);
    }

    /// <summary>Filhos com o fundo da janela: painéis viram HUD também; textos ficam transparentes.</summary>
    static void Adopt(Control ch)
    {
        bool onBack = ch.BackColor.ToArgb() == Theme.Back.ToArgb();
        if (!onBack) return;
        if (ch is Label or CheckBox or RadioButton) { ch.BackColor = Color.Transparent; return; }
        if (ch.GetType() == typeof(Panel) || ch is FlowLayoutPanel || ch is TableLayoutPanel) HudBackground(ch);
    }

    public static bool IsHud(Control? c) => c != null && HudSet.Contains(c);

    /// <summary>Largura máxima do conteúdo das abas (no monitor largo o conteúdo fica centralizado, como no CyberHUD).</summary>
    public const int MaxContent = 1600;

    /// <summary>
    /// Parágrafos (rótulos com quebra de linha de 600 a 1600 px) passam a usar a largura do cartão (até 1100 px),
    /// sem sobrar faixa vazia à direita em tela grande. Rótulos curtos e de linha não mudam.
    /// </summary>
    public static void WidenParagraphs(Control root, int width)
    {
        foreach (Control c in root.Controls)
        {
            if (c is Label { AutoSize: true } l && l.MaximumSize.Width is >= 600 and <= MaxContent)
            {
                int mw = Math.Clamp(width - l.Margin.Horizontal, 600, 1100);   // linha longa demais cansa a leitura
                if (l.MaximumSize.Width != mw) l.MaximumSize = new Size(mw, 0);
            }
            if (c.HasChildren) WidenParagraphs(c, width);
        }
    }

    /// <summary>Ajusta o Padding da esquerda/direita para centralizar o conteúdo em até MaxContent de largura.</summary>
    public static void CenterPadding(Control c)
    {
        int side = Math.Max(16, (c.ClientSize.Width - MaxContent) / 2);
        if (c.Padding.Left != side || c.Padding.Right != side) c.Padding = new Padding(side, c.Padding.Top, side, c.Padding.Bottom);
    }

    /// <summary>Limpa o fundo de um controle: com o HUD se o pai for HUD, senão com a cor do pai.</summary>
    public static void ClearBg(Graphics g, Control c, Color fallback)
    {
        if (IsHud(c.Parent)) PaintHud(g, c);
        else g.Clear(c.Parent?.BackColor ?? fallback);
    }

    /// <summary>Desenha o fundo HUD na área do controle (fundo escuro, brilhos e quadriculado).</summary>
    public static void PaintHud(Graphics g, Control c)
    {
        Point o = Point.Empty;
        try
        {
            var form = c.FindForm();
            if (form != null && c.IsHandleCreated && form.IsHandleCreated) o = form.PointToClient(c.PointToScreen(Point.Empty));
            // Em painéis com rolagem o fundo acompanha o conteúdo (assim a rolagem não deixa emendas)
            if (c is ScrollableControl { AutoScroll: true } sc) { o.X += sc.AutoScrollPosition.X; o.Y += sc.AutoScrollPosition.Y; }
        }
        catch { }
        g.Clear(Theme.Back);
        var st = g.Save();
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TranslateTransform(-o.X, -o.Y);
        var view = new RectangleF(o.X, o.Y, c.Width, c.Height);
        Glow(g, view, new PointF(330, 150), 620, Theme.Accent, Theme.Dark ? 30 : 16);
        Glow(g, view, new PointF(1050, 820), 560, Theme.Good, Theme.Dark ? 20 : 10);
        g.Restore(st);
        const int step = 34;
        using var pen = new Pen(Theme.HudGrid);
        for (int x = ((-o.X) % step + step) % step; x < c.Width; x += step) g.DrawLine(pen, x, 0, x, c.Height);
        for (int y = ((-o.Y) % step + step) % step; y < c.Height; y += step) g.DrawLine(pen, 0, y, c.Width, y);
    }

    static void Glow(Graphics g, RectangleF view, PointF center, float radius, Color color, int alpha)
    {
        var box = new RectangleF(center.X - radius, center.Y - radius, radius * 2, radius * 2);
        if (!box.IntersectsWith(view)) return;
        using var path = new GraphicsPath();
        path.AddEllipse(box);
        using var br = new PathGradientBrush(path) { CenterColor = Color.FromArgb(alpha, color), SurroundColors = new[] { Color.FromArgb(0, color) } };
        g.FillPath(br, path);
    }

    /// <summary>Cantoneiras claras no canto superior esquerdo e inferior direito (marca do tema CyberHUD).</summary>
    public static void HudCorners(Graphics g, RectangleF r, float rad, Color c)
    {
        float d = Math.Min(rad * 2, Math.Min(r.Width, r.Height));
        if (d < 4) return;
        float len = 12;
        using var pen = new Pen(c, 2f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        using (var p = new GraphicsPath())
        {
            p.AddLine(r.X, r.Y + d / 2 + len, r.X, r.Y + d / 2);
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddLine(r.X + d / 2, r.Y, r.X + d / 2 + len, r.Y);
            g.DrawPath(pen, p);
        }
        using (var p = new GraphicsPath())
        {
            p.AddLine(r.Right, r.Bottom - d / 2 - len, r.Right, r.Bottom - d / 2);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddLine(r.Right - d / 2, r.Bottom, r.Right - d / 2 - len, r.Bottom);
            g.DrawPath(pen, p);
        }
    }

    /// <summary>Desenha um ícone simples de linhas dentro do retângulo.</summary>
    public static void DrawIcon(Graphics g, Icon2 icon, RectangleF r, Color c, float stroke = 1.7f)
    {
        if (icon == Icon2.None) return;
        var st = g.Save();
        Smooth(g);
        using var pen = new Pen(c, stroke) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        using var br = new SolidBrush(c);
        float x = r.X, y = r.Y, w = r.Width, h = r.Height, cx = x + w / 2, cy = y + h / 2;
        switch (icon)
        {
            case Icon2.Fan:
                for (int i = 0; i < 3; i++)
                {
                    using var path = new GraphicsPath();
                    float a = i * 120f;
                    var m = new Matrix(); m.RotateAt(a, new PointF(cx, cy));
                    path.AddBezier(cx, cy, cx - w * .05f, cy - h * .45f, cx + w * .38f, cy - h * .5f, cx + w * .2f, cy - h * .12f);
                    path.AddLine(cx + w * .2f, cy - h * .12f, cx, cy);
                    path.Transform(m);
                    g.FillPath(br, path);
                }
                using (var hub = new SolidBrush(c)) g.FillEllipse(hub, cx - w * .1f, cy - h * .1f, w * .2f, h * .2f);
                g.DrawEllipse(pen, x + 1, y + 1, w - 2, h - 2);
                break;
            case Icon2.Chart:
                g.DrawLines(pen, new[] { new PointF(x + 1, y + h * .75f), new PointF(x + w * .35f, y + h * .4f), new PointF(x + w * .6f, y + h * .6f), new PointF(x + w - 1, y + h * .15f) });
                g.DrawLine(pen, x + 1, y + h - 1, x + w - 1, y + h - 1);
                break;
            case Icon2.Thermo:
                g.DrawLine(pen, cx, y + 2, cx, y + h * .62f);
                g.DrawEllipse(pen, cx - w * .22f, y + h * .58f, w * .44f, h * .4f);
                g.DrawArc(pen, cx - w * .14f, y + 0.5f, w * .28f, w * .28f, 180, 180);
                g.DrawLine(pen, cx - w * .14f, y + w * .14f + .5f, cx - w * .14f, y + h * .62f);
                g.DrawLine(pen, cx + w * .14f, y + w * .14f + .5f, cx + w * .14f, y + h * .62f);
                break;
            case Icon2.Gear:
                for (int i = 0; i < 8; i++)
                {
                    double a = i * Math.PI / 4;
                    g.DrawLine(pen, cx + (float)Math.Cos(a) * w * .32f, cy + (float)Math.Sin(a) * h * .32f, cx + (float)Math.Cos(a) * w * .47f, cy + (float)Math.Sin(a) * h * .47f);
                }
                g.DrawEllipse(pen, cx - w * .32f, cy - h * .32f, w * .64f, h * .64f);
                g.DrawEllipse(pen, cx - w * .12f, cy - h * .12f, w * .24f, h * .24f);
                break;
            case Icon2.Spark:
                void Star(float sx, float sy, float s)
                {
                    using var p = new GraphicsPath();
                    p.AddLines(new[] { new PointF(sx, sy - s), new PointF(sx + s * .25f, sy - s * .25f), new PointF(sx + s, sy), new PointF(sx + s * .25f, sy + s * .25f),
                        new PointF(sx, sy + s), new PointF(sx - s * .25f, sy + s * .25f), new PointF(sx - s, sy), new PointF(sx - s * .25f, sy - s * .25f) });
                    p.CloseFigure();
                    g.FillPath(br, p);
                }
                Star(x + w * .42f, y + h * .58f, w * .4f);
                Star(x + w * .8f, y + h * .2f, w * .2f);
                break;
            case Icon2.Pause:
                g.FillRectangle(br, x + w * .22f, y + h * .15f, w * .2f, h * .7f);
                g.FillRectangle(br, x + w * .58f, y + h * .15f, w * .2f, h * .7f);
                break;
            case Icon2.Play:
                g.FillPolygon(br, new[] { new PointF(x + w * .25f, y + h * .12f), new PointF(x + w * .85f, cy), new PointF(x + w * .25f, y + h * .88f) });
                break;
            case Icon2.Plus:
                g.DrawLine(pen, cx, y + 2, cx, y + h - 2); g.DrawLine(pen, x + 2, cy, x + w - 2, cy);
                break;
            case Icon2.Edit:
                g.DrawLine(pen, x + w * .2f, y + h * .8f, x + w * .75f, y + h * .25f);
                g.DrawLine(pen, x + w * .15f, y + h * .85f, x + w * .2f, y + h * .65f);
                g.DrawLine(pen, x + w * .15f, y + h * .85f, x + w * .35f, y + h * .8f);
                g.DrawLine(pen, x + w * .65f, y + h * .15f, x + w * .85f, y + h * .35f);
                break;
            case Icon2.Trash:
                g.DrawLine(pen, x + w * .15f, y + h * .25f, x + w * .85f, y + h * .25f);
                g.DrawLine(pen, x + w * .4f, y + h * .12f, x + w * .6f, y + h * .12f);
                g.DrawLines(pen, new[] { new PointF(x + w * .25f, y + h * .3f), new PointF(x + w * .3f, y + h * .9f), new PointF(x + w * .7f, y + h * .9f), new PointF(x + w * .75f, y + h * .3f) });
                break;
            case Icon2.Search:
                g.DrawEllipse(pen, x + w * .12f, y + h * .12f, w * .52f, h * .52f);
                g.DrawLine(pen, x + w * .58f, y + h * .58f, x + w * .88f, y + h * .88f);
                break;
            case Icon2.Eye:
            case Icon2.EyeOff:
                g.DrawBezier(pen, x + 1, cy, x + w * .3f, y + h * .1f, x + w * .7f, y + h * .1f, x + w - 1, cy);
                g.DrawBezier(pen, x + 1, cy, x + w * .3f, y + h * .9f, x + w * .7f, y + h * .9f, x + w - 1, cy);
                g.FillEllipse(br, cx - w * .12f, cy - h * .12f, w * .24f, h * .24f);
                if (icon == Icon2.EyeOff) g.DrawLine(pen, x + w * .15f, y + h * .85f, x + w * .85f, y + h * .15f);
                break;
            case Icon2.Copy:
                using (var p1 = Round(new RectangleF(x + w * .3f, y + h * .1f, w * .6f, h * .6f), 2)) g.DrawPath(pen, p1);
                g.DrawLines(pen, new[] { new PointF(x + w * .6f, y + h * .9f), new PointF(x + w * .1f, y + h * .9f), new PointF(x + w * .1f, y + h * .4f) });
                break;
            case Icon2.Wand:
                g.DrawLine(pen, x + w * .12f, y + h * .88f, x + w * .62f, y + h * .38f);
                g.DrawLine(pen, x + w * .7f, y + h * .1f, x + w * .7f, y + h * .3f);
                g.DrawLine(pen, x + w * .6f, y + h * .2f, x + w * .8f, y + h * .2f);
                g.DrawLine(pen, x + w * .88f, y + h * .45f, x + w * .88f, y + h * .6f);
                g.DrawLine(pen, x + w * .8f, y + h * .52f, x + w * .96f, y + h * .52f);
                break;
            case Icon2.Bolt:
                g.DrawLines(pen, new[] { new PointF(x + w * .58f, y + h * .06f), new PointF(x + w * .22f, y + h * .56f), new PointF(x + w * .5f, y + h * .56f),
                                         new PointF(x + w * .42f, y + h * .94f), new PointF(x + w * .78f, y + h * .44f), new PointF(x + w * .5f, y + h * .44f), new PointF(x + w * .58f, y + h * .06f) });
                break;
            case Icon2.Plug:
                // Tomada: dois pinos, corpo arredondado e o fio
                g.DrawLine(pen, x + w * .36f, y + h * .06f, x + w * .36f, y + h * .28f);
                g.DrawLine(pen, x + w * .64f, y + h * .06f, x + w * .64f, y + h * .28f);
                using (var pb = Round(new RectangleF(x + w * .18f, y + h * .28f, w * .64f, h * .34f), 3)) g.DrawPath(pen, pb);
                g.DrawLines(pen, new[] { new PointF(cx, y + h * .62f), new PointF(cx, y + h * .78f), new PointF(cx + w * .16f, y + h * .94f) });
                break;
            case Icon2.Bulb:
                // Lâmpada: bulbo, rosca e três raios de luz
                g.DrawArc(pen, x + w * .24f, y + h * .14f, w * .52f, h * .52f, 140, 260);
                g.DrawLine(pen, x + w * .31f, y + h * .58f, x + w * .39f, y + h * .74f);
                g.DrawLine(pen, x + w * .69f, y + h * .58f, x + w * .61f, y + h * .74f);
                g.DrawLine(pen, x + w * .39f, y + h * .78f, x + w * .61f, y + h * .78f);
                g.DrawLine(pen, x + w * .42f, y + h * .92f, x + w * .58f, y + h * .92f);
                g.DrawLine(pen, cx, y, cx, y + h * .06f);
                g.DrawLine(pen, x + w * .06f, y + h * .22f, x + w * .13f, y + h * .27f);
                g.DrawLine(pen, x + w * .94f, y + h * .22f, x + w * .87f, y + h * .27f);
                break;
            case Icon2.Phone:
                using (var p2 = Round(new RectangleF(x + w * .25f, y + 1, w * .5f, h - 2), 3)) g.DrawPath(pen, p2);
                g.DrawLine(pen, cx - 1, y + h * .82f, cx + 1, y + h * .82f);
                break;
            case Icon2.Tag:
            {
                // Versões: etiqueta com o furo
                var pts = new[] { new PointF(x + w * .1f, y + h * .1f), new PointF(x + w * .52f, y + h * .1f), new PointF(x + w * .92f, y + h * .5f),
                    new PointF(x + w * .52f, y + h * .9f), new PointF(x + w * .1f, y + h * .48f) };
                g.DrawPolygon(pen, pts);
                g.DrawEllipse(pen, x + w * .23f, y + h * .23f, w * .14f, h * .14f);
                break;
            }
            case Icon2.Clock:
                // Linha do tempo: relógio com os ponteiros e uma seta de volta
                g.DrawArc(pen, x + w * .12f, y + h * .12f, w * .76f, h * .76f, -60, 300);
                g.DrawLine(pen, cx, cy, cx, y + h * .3f);
                g.DrawLine(pen, cx, cy, cx + w * .18f, cy + h * .1f);
                g.DrawLine(pen, x + w * .62f, y + h * .13f, x + w * .8f, y + h * .16f);
                g.DrawLine(pen, x + w * .8f, y + h * .16f, x + w * .76f, y + h * .34f);
                break;
            case Icon2.Heart:
                // Saúde: coração com o pulso no meio
                {
                    float[] hx = { .5f, .12f, .08f, .18f, .34f, .5f, .66f, .82f, .92f, .88f, .5f };
                    float[] hy = { .9f, .52f, .32f, .16f, .13f, .27f, .13f, .16f, .32f, .52f, .9f };
                    var pts = new PointF[hx.Length];
                    for (int i = 0; i < hx.Length; i++) pts[i] = new PointF(x + w * hx[i], y + h * hy[i]);
                    g.DrawLines(pen, pts);
                    g.DrawLines(pen, new[] { new PointF(x + w * .22f, y + h * .5f), new PointF(x + w * .38f, y + h * .5f), new PointF(x + w * .45f, y + h * .34f),
                        new PointF(x + w * .55f, y + h * .66f), new PointF(x + w * .62f, y + h * .5f), new PointF(x + w * .78f, y + h * .5f) });
                }
                break;
        }
        g.Restore(st);
    }
}

/// <summary>Valor que desliza suavemente até o alvo (a leitura nova), em vez de pular.</summary>
public sealed class Smooth
{
    public float Current { get; private set; }
    public float? Target { get; private set; }
    public bool HasValue => Target != null;
    /// <summary>Constante de tempo (s): quanto menor, mais rápido chega.</summary>
    public float Tau = 0.22f;
    /// <summary>Diferença em que já considera que chegou.</summary>
    public float Eps = 0.05f;

    /// <summary>Define o alvo. Devolve true se precisa animar até ele.</summary>
    public bool Set(float? v)
    {
        if (v is not float f || float.IsNaN(f)) { Target = null; return false; }
        bool had = Target != null;
        Target = f;
        if (!had) { Current = f; return false; }
        return Math.Abs(Current - f) > Eps;
    }

    /// <summary>Avança um quadro. Devolve true enquanto ainda não chegou.</summary>
    public bool Step(float dt)
    {
        if (Target is not float t) return false;
        Current += (t - Current) * (1 - MathF.Exp(-dt / Tau));
        if (Math.Abs(t - Current) <= Eps) { Current = t; return false; }
        return true;
    }
}

/// <summary>Label com buffer duplo (o número muda a cada quadro sem piscar).</summary>
public class SmoothLabel : Label
{
    public SmoothLabel() { DoubleBuffered = true; }
}

public class NiceButton : Button
{
    public enum Kind { Secondary, Primary, Ghost, Danger }
    bool _hover, _down;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Kind Style { get; set; } = Kind.Secondary;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Icon2 Glyph { get; set; }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int Radius { get; set; } = 8;

    public NiceButton(string text = "", Kind kind = Kind.Secondary, Icon2 icon = Icon2.None)
    {
        Text = text; Style = kind; Glyph = icon;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor, true);
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        Cursor = Cursors.Hand;
        Font = Ui.Semi(9f);
        Margin = new Padding(3);
        Height = 30;
        AutoSize = false;
        BackColor = Color.Transparent;
        UpdateWidth();
    }

    protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); UpdateWidth(); Invalidate(); }
    protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); UpdateWidth(); }

    void UpdateWidth()
    {
        int tw = string.IsNullOrEmpty(Text) ? 0 : TextRenderer.MeasureText(Text, Font).Width;
        int iw = Glyph != Icon2.None ? 16 + (tw > 0 ? 6 : 0) : 0;
        Width = Math.Max(Height, tw + iw + (tw > 0 ? 22 : 14));
    }

    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hover = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover = _down = false; Invalidate(); }
    protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); _down = true; Invalidate(); }
    protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); _down = false; Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Ui.ClearBg(g, this, Theme.Back);
        Ui.Smooth(g);
        var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        Color bg, fg, border;
        switch (Style)
        {
            case Kind.Primary:
                bg = _down ? Theme.Mix(Theme.Accent, Color.Black, .15f) : _hover ? Theme.Mix(Theme.Accent, Color.White, .1f) : Theme.Accent;
                fg = Color.White; border = bg;
                break;
            case Kind.Danger:
                bg = _hover ? Theme.Alpha(Theme.Danger, 40) : Theme.Alpha(Theme.Danger, 22);
                fg = Theme.Danger; border = Theme.Alpha(Theme.Danger, 90);
                break;
            case Kind.Ghost:
                bg = _hover ? Theme.Hover : Color.Transparent; fg = Theme.SubText; border = Color.Transparent;
                if (_hover) fg = Theme.Text;
                break;
            default:
                bg = _down ? Theme.Border : _hover ? Theme.Hover : Theme.Surface2;
                fg = Theme.Text; border = _hover ? Theme.Alpha(Theme.Accent, 150) : Theme.HudBorder;
                break;
        }
        if (!Enabled) { fg = Theme.SubText; }
        using (var path = Ui.Round(r, Radius))
        {
            if (Style == Kind.Primary && !_down)
            {
                using var lg = new LinearGradientBrush(r, bg, Theme.Mix(bg, Theme.Accent2, .55f), LinearGradientMode.Horizontal);
                g.FillPath(lg, path);
            }
            else
            {
                using var b = new SolidBrush(bg);
                g.FillPath(b, path);
            }
            if (border.A > 0) { using var p = new Pen(border); g.DrawPath(p, path); }
        }
        int tw = string.IsNullOrEmpty(Text) ? 0 : TextRenderer.MeasureText(Text, Font).Width;
        int iw = Glyph != Icon2.None ? 15 : 0;
        int gap = iw > 0 && tw > 0 ? 6 : 0;
        float x0 = (Width - (iw + gap + tw)) / 2f;
        if (iw > 0) Ui.DrawIcon(g, Glyph, new RectangleF(x0, (Height - 15) / 2f, 15, 15), fg, 1.6f);
        if (tw > 0)
            TextRenderer.DrawText(g, Text, Font, new Rectangle((int)(x0 + iw + gap), 0, tw + 2, Height), fg,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPadding);
        if (Focused && ShowFocusCues)
        {
            using var fp = new Pen(Theme.Alpha(Theme.Accent, 160), 1.5f);
            using var path = Ui.Round(new RectangleF(1.5f, 1.5f, Width - 3.5f, Height - 3.5f), Radius - 1);
            g.DrawPath(fp, path);
        }
    }
}

/// <summary>Cartão arredondado (fundo Surface, borda fina).</summary>
public class Card : Panel
{
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int Radius { get; set; } = 14;
    /// <summary>Cor da faixa lateral (null = sem faixa).</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color? Stripe { get; set; }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color? BorderColor { get; set; }
    /// <summary>Cantoneiras claras nos cantos (tema CyberHUD).</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Corners { get; set; } = true;
    /// <summary>Cor que tinge levemente o fundo do cartão (null = fundo normal).</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color? Glow { get => _glow; set { _glow = value; Retint(this); Invalidate(); } }
    Color? _glow;
    Color _fill = Theme.Surface;
    public Color FillColor => _glow is Color gc ? Theme.Mix(Theme.Surface, gc, Theme.Dark ? .10f : .055f) : Theme.Surface;

    /// <summary>Os filhos com o fundo do cartão passam a usar o fundo tingido.</summary>
    void Retint(Control root)
    {
        var to = FillColor;
        foreach (Control c in root.Controls)
        {
            var bc = c.BackColor.ToArgb();
            if (bc == Theme.Surface.ToArgb() || bc == _fill.ToArgb()) c.BackColor = to;
            Retint(c);
        }
        if (root == this) _fill = to;
    }
    protected override void OnControlAdded(ControlEventArgs e) { base.OnControlAdded(e); if (_glow != null) Retint(this); }
    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); if (_glow != null) Retint(this); }

    public Card()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = Theme.Surface;
        Padding = new Padding(16, 14, 16, 14);
    }

    /// <summary>Com AutoSize e um único filho sem Dock, o cartão envolve o filho respeitando o Padding
    /// (o Panel padrão ignora o Padding e não cresce com filhos ancorados). A largura mínima vem de MinimumSize.</summary>
    Control? Content => AutoSize && Controls.Count == 1 && Controls[0].Dock == DockStyle.None ? Controls[0] : null;

    public override Size GetPreferredSize(Size proposedSize)
    {
        if (Content is not { } c) return base.GetPreferredSize(proposedSize);
        var s = c.AutoSize ? c.PreferredSize : c.Size;
        return new Size(Math.Max(MinimumSize.Width, s.Width + Padding.Horizontal), Math.Max(MinimumSize.Height, s.Height + Padding.Vertical));
    }

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        if (Content is { } c)
        {
            var p = new Point(Padding.Left, Padding.Top);
            if (c.Location != p) c.Location = p;
        }
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        var g = e.Graphics;
        Ui.ClearBg(g, this, Theme.Back);
        Ui.Smooth(g);
        var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        if (Corners) r = new RectangleF(1.5f, 1.5f, Width - 3.5f, Height - 3.5f);
        using var path = Ui.Round(r, Radius);
        using (var b = new SolidBrush(FillColor)) g.FillPath(b, path);
        var tint = Stripe ?? Glow;
        var bc = BorderColor ?? (tint is Color gb2 ? Theme.Mix(Theme.HudBorder, gb2, Theme.Dark ? .45f : .3f) : Theme.HudBorder);
        using (var p = new Pen(bc, BorderColor.HasValue ? 1.6f : 1f)) g.DrawPath(p, path);
        if (Stripe is Color sc)
        {
            // Borda esquerda acesa na cor do cartão (como no CyberHUD)
            var st = g.Save();
            g.SetClip(new RectangleF(0, 0, Radius + 2, Height));
            using (var sp = new Pen(sc, 2f)) g.DrawPath(sp, path);
            g.Restore(st);
        }
        if (Corners) Ui.HudCorners(g, r, Radius, Theme.Alpha(BorderColor ?? Theme.HudCorner, 210));
    }
}

/// <summary>Controle segmentado (ex.: Automático | Manual | Curva).</summary>
public class Segmented : Control
{
    readonly string[] _items;
    int _sel, _hover = -1;
    public event EventHandler? SelectedIndexChanged;
    /// <summary>Cor de cada opção quando selecionada (null = azul padrão).</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color[]? ItemColors { get; set; }
    Color ItemColor(int i) => ItemColors is { } c && i < c.Length ? c[i] : Theme.Accent;

    public Segmented(params string[] items)
    {
        _items = items;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Font = Ui.Semi(9f);
        Height = 32;
        Cursor = Cursors.Hand;
        Width = items.Sum(i => TextRenderer.MeasureText(i, Font).Width + 28) + 8;
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int SelectedIndex
    {
        get => _sel;
        set
        {
            if (_sel == value) return;
            int old = _sel;
            _sel = value;
            // O destaque desliza da opção anterior até a nova
            if (_sel >= 0 && _sel < _items.Length && IsHandleCreated)
            {
                var r = ItemRect(_sel);
                if (!_slideX.HasValue && old >= 0 && old < _items.Length) { var o = ItemRect(old); _slideX.Set(o.X); _slideW.Set(o.Width); }
                bool a = _slideX.Set(r.X), b = _slideW.Set(r.Width);
                if (a || b) Anim.Run(_anim ??= dt => { bool more = _slideX.Step(dt) | _slideW.Step(dt); if (Anim.OnScreen(this)) Invalidate(); return more && !IsDisposed; });
            }
            Invalidate();
            SelectedIndexChanged?.Invoke(this, EventArgs.Empty);
        }
    }
    readonly Smooth _slideX = new() { Tau = .06f, Eps = .3f }, _slideW = new() { Tau = .06f, Eps = .3f };
    Func<float, bool>? _anim;

    protected override void OnFontChanged(EventArgs e)
    {
        base.OnFontChanged(e);
        Width = _items.Sum(i => TextRenderer.MeasureText(i, Font).Width + 28) + 8;
    }

    RectangleF ItemRect(int i)
    {
        float x = 4;
        for (int k = 0; k < i; k++) x += TextRenderer.MeasureText(_items[k], Font).Width + 28;
        return new RectangleF(x, 4, TextRenderer.MeasureText(_items[i], Font).Width + 28, Height - 8);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Ui.ClearBg(g, this, Theme.Surface);
        Ui.Smooth(g);
        using (var path = Ui.Round(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), 9))
        using (var b = new SolidBrush(Theme.Surface2))
        using (var p = new Pen(Theme.HudBorder))
        { g.FillPath(b, path); g.DrawPath(p, path); }
        if (_hover >= 0 && _hover != _sel && _hover < _items.Length)
        {
            using var hp = Ui.Round(ItemRect(_hover), 7);
            using var hb = new SolidBrush(Theme.Hover);
            g.FillPath(hb, hp);
        }
        if (_sel >= 0 && _sel < _items.Length)
        {
            var sr = ItemRect(_sel);
            var anim = _slideX.HasValue && _slideX.Target is float tx && Math.Abs(tx - sr.X) < 0.5f
                ? new RectangleF(_slideX.Current, sr.Y, _slideW.Current, sr.Height) : sr;
            using var path = Ui.Round(anim, 7);
            var ic = ItemColor(_sel);
            using (var eb = new SolidBrush(Theme.Mix(Theme.Elevated, ic, Theme.Dark ? .24f : .16f))) g.FillPath(eb, path);
            using (var ep = new Pen(Theme.Alpha(ic, Theme.Dark ? 210 : 190), 1.2f)) g.DrawPath(ep, path);
        }
        for (int i = 0; i < _items.Length; i++)
        {
            var r = ItemRect(i);
            bool on = i == _sel;
            TextRenderer.DrawText(g, _items[i], Font, Rectangle.Round(r), on ? (Theme.Dark ? Color.White : Theme.Text) : i == _hover ? Theme.Text : Theme.SubText,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        int h = -1;
        for (int i = 0; i < _items.Length; i++) if (ItemRect(i).Contains(e.Location)) h = i;
        if (h != _hover) { _hover = h; Invalidate(); }
    }

    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover = -1; Invalidate(); }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        for (int i = 0; i < _items.Length; i++) if (ItemRect(i).Contains(e.Location)) SelectedIndex = i;
    }
}

/// <summary>Aba da barra de abas de baixo (ícone num quadradinho e o nome embaixo).</summary>
public class NavItem : Control
{
    bool _hover, _selected;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Icon2 Glyph { get; set; }
    /// <summary>Cor do ícone desta aba.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color Tint { get; set; } = Theme.Accent;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Selected { get => _selected; set { _selected = value; Invalidate(); } }

    public NavItem(string text, Icon2 icon)
    {
        Text = text; Glyph = icon;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Font = Ui.Semi(8.25f);
        Size = new Size(84, 66);
        Cursor = Cursors.Hand;
        Margin = new Padding(2, 0, 2, 0);
    }

    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hover = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover = false; Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Ui.ClearBg(g, this, Theme.Sidebar);
        Ui.Smooth(g);
        var bgc = Parent?.BackColor ?? Theme.Sidebar;
        if (_selected || _hover)
        {
            using var path = Ui.Round(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), 12);
            using (var b = new SolidBrush(_selected ? Theme.Mix(bgc, Tint, Theme.Dark ? .12f : .10f) : Theme.Hover)) g.FillPath(b, path);
            if (_selected) { using var p = new Pen(Theme.Alpha(Tint, 120)); g.DrawPath(p, path); }
        }
        // Quadradinho do ícone
        var ir = new RectangleF((Width - 34) / 2f, 7, 34, 34);
        using (var ip = Ui.Round(ir, 9))
        {
            using (var ib = new SolidBrush(Theme.Mix(bgc, Tint, Theme.Dark ? (_selected ? .30f : .12f) : .12f))) g.FillPath(ib, ip);
            using (var bp = new Pen(Theme.Alpha(Tint, _selected ? 220 : 80), _selected ? 1.4f : 1f)) g.DrawPath(bp, ip);
        }
        Ui.DrawIcon(g, Glyph, new RectangleF(ir.X + 8, ir.Y + 8, 18, 18), _selected ? Theme.Mix(Tint, Color.White, .25f) : Tint, 1.7f);
        TextRenderer.DrawText(g, Text, Font, new Rectangle(0, 43, Width, 16), _selected || _hover ? Theme.Text : Theme.SubText,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.Top | TextFormatFlags.NoPadding);
        if (_selected)
        {
            using var ub = new SolidBrush(Tint);
            using var up = Ui.Round(new RectangleF(Width / 2f - 12, Height - 5, 24, 3), 1.5f);
            g.FillPath(ub, up);
        }
    }
}

/// <summary>Medidor em arco para temperatura (20–100 °C). Largo = arco à esquerda e nome à direita.</summary>
public class Gauge : Control
{
    float? _value;
    readonly Smooth _shown = new() { Tau = .28f, Eps = .05f };
    Func<float, bool>? _anim;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string Caption { get; set; } = "";
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string SubCaption { get; set; } = "";
    /// <summary>Cor do componente (arco e legenda). Fica âmbar/vermelho quando esquenta.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color Tint { get; set; } = Theme.Accent;

    public Gauge()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Size = new Size(96, 96);
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public float? Value
    {
        get => _value;
        set
        {
            if (_value is float a && value is float b && Math.Abs(a - b) < 0.05f) return;
            _value = value;
            if (_shown.Set(value)) Anim.Run(_anim ??= dt => { bool more = _shown.Step(dt); if (Anim.OnScreen(this)) Invalidate(); return more && !IsDisposed; });
            else Invalidate();
        }
    }

    public void SetSub(string sub) { if (SubCaption == sub) return; SubCaption = sub; Invalidate(); }

    /// <summary>Desenha o próprio "ladrilho" escuro em volta (painel de telemetria).</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Tile { get; set; }

    Color ArcColor(float v) => v >= 85 ? Theme.Danger : v >= 75 ? Theme.Warn : Tint;

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Ui.ClearBg(g, this, Theme.Surface);
        Ui.Smooth(g);
        var bgc = Parent?.BackColor ?? Theme.Surface;
        if (Tile)
        {
            using var tp = Ui.Round(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), 10);
            using (var tb = new SolidBrush(Theme.Surface2)) g.FillPath(tb, tp);
            using (var tpen = new Pen(Theme.HudBorder)) g.DrawPath(tpen, tp);
        }
        bool wide = Width > Height * 1.5f;
        float s = wide ? Height - 18 : Math.Min(Width - 26, Height - 58);
        s = Math.Max(30, s);
        var r = wide ? new RectangleF(12, 9, s, s) : new RectangleF((Width - s) / 2f, 12, s, s);
        float pw = Math.Max(5, s / 12f);
        // Pontinhos em volta (régua)
        using (var db = new SolidBrush(Theme.Alpha(Theme.SubText, Theme.Dark ? 55 : 80)))
        {
            float cx = r.X + s / 2, cy = r.Y + s / 2, rr = s / 2 + pw / 2 + 4;
            for (int a = 135; a <= 405; a += 15)
            {
                double rad = a * Math.PI / 180;
                g.FillEllipse(db, (float)(cx + rr * Math.Cos(rad)) - 1, (float)(cy + rr * Math.Sin(rad)) - 1, 2, 2);
            }
        }
        using (var bp = new Pen(Theme.Dark ? Color.FromArgb(24, 255, 255, 255) : Theme.Grid, pw) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            g.DrawArc(bp, r, 135, 270);
        float? hv = _value is float vv && !float.IsNaN(vv) ? (_shown.HasValue ? _shown.Current : vv) : null;
        if (hv is float v)
        {
            float frac = Math.Clamp((v - 20) / 80f, 0.01f, 1);
            var ac = ArcColor(v);
            using var lg = new LinearGradientBrush(new RectangleF(r.X - pw, r.Y - pw, r.Width + pw * 2, r.Height + pw * 2), Theme.Mix(ac, Theme.Accent2, .55f), ac, 0f);
            using var vp = new Pen(lg, pw) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            g.DrawArc(vp, r, 135, 270 * frac);
        }
        string txt = hv is float t ? $"{t:0}°" : "—";
        using var big = Ui.Hud(Math.Max(10, s / 4.4f));
        TextRenderer.DrawText(g, txt, big, new Rectangle((int)r.X - 4, (int)(r.Top + s * .30f), (int)s + 8, (int)(s * .40f)), Theme.Text,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        using var cf = Ui.Hud(9.5f);
        using var sf = Ui.Mono(7.5f);
        if (wide)
        {
            int x = (int)(r.Right + 18);
            TextRenderer.DrawText(g, Caption.ToUpperInvariant(), cf, new Point(x, (int)(Height / 2f - 20)), Theme.Text, TextFormatFlags.NoPadding);
            TextRenderer.DrawText(g, SubCaption, sf, new Point(x + 1, (int)(Height / 2f + 4)), Tint, TextFormatFlags.NoPadding);
        }
        else
        {
            int y = (int)(r.Bottom + 4);
            TextRenderer.DrawText(g, Caption.ToUpperInvariant(), cf, new Rectangle(0, y, Width, 18), Theme.Text,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.Top | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
            TextRenderer.DrawText(g, SubCaption, sf, new Rectangle(2, y + 18, Width - 4, 16), Tint,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.Top | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
        }
    }
}

/// <summary>Título de cartão no estilo CyberHUD: bolinha, TÍTULO EM CAIXA ALTA, linha técnica embaixo e selo à direita.</summary>
public class HudTitle : Control
{
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string Sub { get; set; } = "";
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string Badge { get; set; } = "";
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color? Dot { get; set; }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color BadgeColor { get; set; } = Theme.Accent;

    public HudTitle(string title, string sub = "")
    {
        Text = title; Sub = sub;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Height = string.IsNullOrEmpty(sub) ? 26 : 42;
        Margin = new Padding(0, 0, 0, 6);
    }

    public void Set(string sub, string? badge = null)
    {
        if (Sub == sub && (badge == null || Badge == badge)) return;
        Sub = sub; if (badge != null) Badge = badge; Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Ui.ClearBg(g, this, Theme.Surface);
        Ui.Smooth(g);
        int x = 0;
        if (Dot is Color dc)
        {
            using (var gb = new SolidBrush(Theme.Alpha(dc, 50))) g.FillEllipse(gb, 0, 3, 12, 12);
            using (var db = new SolidBrush(dc)) g.FillEllipse(db, 2.5f, 5.5f, 7, 7);
            x = 18;
        }
        int right = Width;
        if (!string.IsNullOrEmpty(Badge))
        {
            using var bf = Ui.Mono(7.25f);
            var bs = TextRenderer.MeasureText(Badge, bf);
            var br = new RectangleF(Width - bs.Width - 14.5f, 1.5f, bs.Width + 12, 19);
            using (var bpth = Ui.Round(br, 4))
            {
                using (var bb = new SolidBrush(Theme.Alpha(BadgeColor, 26))) g.FillPath(bb, bpth);
                using (var bp = new Pen(Theme.Alpha(BadgeColor, 120))) g.DrawPath(bp, bpth);
            }
            TextRenderer.DrawText(g, Badge, bf, Rectangle.Round(br), BadgeColor, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            right = (int)br.X - 8;
        }
        using var tf = Ui.Hud(10.5f);
        TextRenderer.DrawText(g, Text.ToUpperInvariant(), tf, new Rectangle(x, 0, Math.Max(10, right - x), 20), Theme.Text,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        if (!string.IsNullOrEmpty(Sub))
        {
            using var sf = Ui.Mono(7.5f, false);
            TextRenderer.DrawText(g, Sub, sf, new Rectangle(x == 0 ? 0 : x, 22, Math.Max(10, right - x), 16), Theme.SubText,
                TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
        }
    }
}

/// <summary>Etiqueta pequena ao lado do nome (ex.: canal da placa ou modelo da placa de vídeo).</summary>
public class Chip : Control
{
    public Chip()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Font = Ui.Mono(7.25f, false);
        Height = 20;
    }

    protected override void OnTextChanged(EventArgs e)
    {
        base.OnTextChanged(e);
        Width = string.IsNullOrEmpty(Text) ? 0 : TextRenderer.MeasureText(Text, Font).Width + 12;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Ui.ClearBg(g, this, Theme.Surface);
        Ui.Smooth(g);
        using var path = Ui.Round(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), 4);
        using (var b = new SolidBrush(Theme.Surface2)) g.FillPath(b, path);
        using (var p = new Pen(Theme.HudBorder)) g.DrawPath(p, path);
        TextRenderer.DrawText(g, Text, Font, new Rectangle(0, 0, Width, Height), Theme.SubText, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
    }
}

/// <summary>Linha pequena com o histórico recente (ex.: RPM dos últimos 30 s).</summary>
public class Sparkline : Control
{
    readonly float[] _vals;
    int _count, _head;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color Tint { get; set; } = Theme.Accent;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string Caption { get; set; } = "HISTÓRICO 30S";

    public Sparkline(int capacity = 30)
    {
        _vals = new float[capacity];
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Size = new Size(110, 38);
    }

    public void Push(float? v)
    {
        _vals[_head] = v is float f && !float.IsNaN(f) ? f : float.NaN;
        _head = (_head + 1) % _vals.Length;
        if (_count < _vals.Length) _count++;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Ui.ClearBg(g, this, Theme.Surface);
        Ui.Smooth(g);
        var plot = new RectangleF(1, 4, Width - 2, Height - 20);
        using (var cf = Ui.Mono(6.75f, false))
            TextRenderer.DrawText(g, Caption, cf, new Rectangle(0, Height - 14, Width, 14), Theme.Alpha(Theme.SubText, 255), TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPadding);
        if (_count < 2) { using var lp = new Pen(Theme.Alpha(Tint, 120), 1.5f); g.DrawLine(lp, plot.Left, plot.Bottom - 2, plot.Right, plot.Bottom - 2); return; }
        float lo = float.MaxValue, hi = float.MinValue;
        for (int i = 0; i < _count; i++)
        {
            float v = _vals[(_head - _count + i + _vals.Length) % _vals.Length];
            if (float.IsNaN(v)) continue;
            lo = Math.Min(lo, v); hi = Math.Max(hi, v);
        }
        if (lo > hi) return;
        float span = Math.Max(hi - lo, Math.Max(40, hi * 0.08f));
        float mid = (hi + lo) / 2; lo = mid - span / 2; hi = mid + span / 2;
        var pts = new List<PointF>();
        for (int i = 0; i < _count; i++)
        {
            float v = _vals[(_head - _count + i + _vals.Length) % _vals.Length];
            if (float.IsNaN(v)) continue;
            float x = plot.Left + plot.Width * (i + (_vals.Length - _count)) / (_vals.Length - 1f);
            pts.Add(new PointF(x, plot.Bottom - (v - lo) / (hi - lo) * plot.Height));
        }
        if (pts.Count < 2) return;
        using var pen = new Pen(Tint, 1.6f) { LineJoin = LineJoin.Round };
        g.DrawLines(pen, pts.ToArray());
    }
}

/// <summary>Barrinha de porcentagem arredondada.</summary>
public class PercentBar : Control
{
    float? _value;
    public PercentBar()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Height = 6;
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public float? Value
    {
        get => _value;
        set
        {
            if (_value == value) return;
            _value = value;
            if (_shown.Set(value)) Anim.Run(_anim ??= dt => { bool more = _shown.Step(dt); if (Anim.OnScreen(this)) Invalidate(); return more && !IsDisposed; });
            else Invalidate();
        }
    }
    readonly Smooth _shown = new() { Tau = .28f, Eps = .1f };
    Func<float, bool>? _anim;
    float? Shown => _value is float v && !float.IsNaN(v) ? (_shown.HasValue ? _shown.Current : v) : null;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Muted { get; set; }
    /// <summary>true = cor pela porcentagem (verde → vermelho); false = degradê azul/roxo.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool HeatColors { get; set; } = true;
    /// <summary>Cor da barra quando não usa as cores de calor (null = azul padrão).</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color? Tint { get; set; }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Ui.ClearBg(g, this, Theme.Surface);
        Ui.Smooth(g);
        var r = new RectangleF(0, 0, Width - 1, Height - 1);
        using (var path = Ui.Round(r, Height / 2f)) using (var b = new SolidBrush(Theme.Grid)) g.FillPath(b, path);
        if (HeatColors && Shown is float hv && hv > 0)
        {
            var fr = new RectangleF(0, 0, Math.Max(Height, (Width - 1) * Math.Clamp(hv, 0, 100) / 100f), Height - 1);
            using var path = Ui.Round(fr, Height / 2f);
            using var lg = new LinearGradientBrush(new RectangleF(0, 0, Width, Height), Theme.Good, Theme.Red, LinearGradientMode.Horizontal);
            lg.InterpolationColors = new ColorBlend
            {
                Colors = new[] { Theme.Good, Theme.Mix(Theme.Good, Theme.Yellow, .5f), Theme.Yellow, Theme.Orange, Theme.Red },
                Positions = new[] { 0f, .25f, .45f, .7f, 1f }
            };
            g.FillPath(lg, path);
            if (Muted) { using var mb = new SolidBrush(Theme.Alpha(Theme.Surface, 90)); g.FillPath(mb, path); }
            return;
        }
        if (Shown is float v && v > 0)
        {
            var fr = new RectangleF(0, 0, Math.Max(Height, (Width - 1) * Math.Clamp(v, 0, 100) / 100f), Height - 1);
            using var path = Ui.Round(fr, Height / 2f);
            if (Muted) { using var mb = new SolidBrush(Theme.SubText); g.FillPath(mb, path); }
            else if (Tint is Color tc) { using var lg = new LinearGradientBrush(new RectangleF(0, 0, Width, Height), Theme.Mix(tc, Theme.Accent2, .35f), tc, LinearGradientMode.Horizontal); g.FillPath(lg, path); }
            else { using var lg = new LinearGradientBrush(new RectangleF(0, 0, Width, Height), Theme.Accent2, Theme.Accent, LinearGradientMode.Horizontal); g.FillPath(lg, path); }
        }
    }
}

/// <summary>Etiqueta arredondada colorida (status).</summary>
public class Pill : Control
{
    Color _color = Theme.SubText;
    public Pill()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Font = Ui.Mono(8f);
        Height = 24;
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color Color { get => _color; set { if (_color == value) return; _color = value; Invalidate(); } }

    protected override void OnTextChanged(EventArgs e)
    {
        base.OnTextChanged(e);
        Width = TextRenderer.MeasureText(Text, Font).Width + 24;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Ui.ClearBg(g, this, Theme.Surface);
        Ui.Smooth(g);
        var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        using var path = Ui.Round(r, Height / 2f);
        using (var b = new SolidBrush(Theme.Alpha(_color, Theme.Dark ? 22 : 22))) g.FillPath(b, path);
        using (var bp = new Pen(Theme.Alpha(_color, Theme.Dark ? 70 : 90))) g.DrawPath(bp, path);
        using (var d = new SolidBrush(_color)) g.FillEllipse(d, 9, Height / 2f - 3, 6, 6);
        TextRenderer.DrawText(g, Text, Font, new Rectangle(19, 0, Width - 19, Height), _color, TextFormatFlags.VerticalCenter | TextFormatFlags.Left);
    }
}

/// <summary>Controle deslizante (0–100) desenhado no estilo do programa.</summary>
public class Slider : Control
{
    int _value, _min, _max = 100;
    bool _drag;
    public event EventHandler? ValueChanged;

    public Slider()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        Height = 28;
        Cursor = Cursors.Hand;
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int Minimum { get => _min; set { _min = value; if (_value < _min) Value = _min; Invalidate(); } }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int Maximum { get => _max; set { _max = value; Invalidate(); } }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int Value
    {
        get => _value;
        set
        {
            value = Math.Clamp(value, _min, _max);
            if (_value == value) return;
            _value = value;
            if (_shown.Set(value)) Anim.Run(_anim ??= dt => { bool more = _shown.Step(dt); if (Anim.OnScreen(this)) Invalidate(); return more && !IsDisposed; });
            else Invalidate();
            ValueChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    float Frac => _max == _min ? 0 : (_value - _min) / (float)(_max - _min);
    readonly Smooth _shown = new() { Tau = .09f, Eps = .05f };
    Func<float, bool>? _anim;
    /// <summary>Cor das células acesas.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color Tint { get; set; } = Theme.Accent;

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Ui.ClearBg(g, this, Theme.Surface);
        Ui.Smooth(g);
        // Matriz de células (clique ou arraste), como no CyberHUD
        const int cells = 20;
        float pad = 9, gap = 4;
        float cw = (Width - pad * 2 - gap * (cells - 1)) / cells;
        if (cw < 2) return;
        var ch = Math.Max(8, Height - 8);
        float y0 = (Height - ch) / 2f;
        // Células contam de 0 ao máximo (o mínimo da ventoinha só limita até onde dá para baixar)
        float sv = _shown.HasValue ? _shown.Current : _value;
        float lit = (_min >= 0 && _max > 0 ? sv / (float)_max : (_max == _min ? 0 : (sv - _min) / (_max - _min))) * cells;
        using var off = new SolidBrush(Theme.Surface2);
        using var offPen = new Pen(Theme.HudBorder);
        for (int i = 0; i < cells; i++)
        {
            var cr = new RectangleF(pad + i * (cw + gap), y0, cw, ch);
            using var path = Ui.Round(cr, 3);
            float amount = Math.Clamp(lit - i, 0, 1);
            if (amount <= 0.05f) { g.FillPath(off, path); g.DrawPath(offPen, path); continue; }
            var on = Theme.Mix(Theme.Surface2, Tint, .25f + .75f * amount);
            using var lg = new LinearGradientBrush(cr, Theme.Mix(on, Color.White, .18f * amount), on, 90f);
            g.FillPath(lg, path);
            using var bp = new Pen(Theme.Alpha(Tint, (int)(90 + 140 * amount)));
            g.DrawPath(bp, path);
        }
        if (Focused && ShowFocusCues)
        {
            using var fp = new Pen(Theme.Alpha(Tint, 120)) { DashStyle = DashStyle.Dot };
            g.DrawRectangle(fp, 1, 1, Width - 3, Height - 3);
        }
    }

    void SetFromX(int px)
    {
        float pad = 9;
        float f = Math.Clamp((px - pad) / (Width - pad * 2), 0, 1);
        Value = _min >= 0 ? (int)Math.Round(f * _max) : (int)Math.Round(_min + f * (_max - _min));
    }

    protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); Focus(); _drag = true; SetFromX(e.X); }
    protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); if (_drag) SetFromX(e.X); }
    protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); _drag = false; }
    protected override void OnMouseWheel(MouseEventArgs e) { base.OnMouseWheel(e); Value += e.Delta > 0 ? 1 : -1; }

    protected override bool IsInputKey(Keys k) => k is Keys.Left or Keys.Right or Keys.Up or Keys.Down || base.IsInputKey(k);
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyCode is Keys.Left or Keys.Down) Value--;
        if (e.KeyCode is Keys.Right or Keys.Up) Value++;
    }
}

/// <summary>Lista suspensa desenhada no tema (fundo, item selecionado, borda e seta), no lugar da caixa branca do Windows.</summary>
public class NiceCombo : ComboBox
{
    public NiceCombo()
    {
        DropDownStyle = ComboBoxStyle.DropDownList;
        FlatStyle = FlatStyle.Flat;
        DrawMode = DrawMode.OwnerDrawFixed;
        ItemHeight = 22;
        BackColor = Theme.Surface2;
        ForeColor = Theme.Text;
        Font = Ui.F(9.25f);
    }

    protected override void OnDrawItem(DrawItemEventArgs e)
    {
        var g = e.Graphics;
        bool edit = (e.State & DrawItemState.ComboBoxEdit) != 0;
        bool sel = !edit && (e.State & DrawItemState.Selected) != 0;
        using (var bg = new SolidBrush(sel ? Theme.Mix(Theme.Surface2, Theme.Accent, 0.35f) : Theme.Surface2)) g.FillRectangle(bg, e.Bounds);
        if (e.Index >= 0)
        {
            string text = GetItemText(Items[e.Index]) ?? "";
            var r = new Rectangle(e.Bounds.X + 6, e.Bounds.Y, e.Bounds.Width - 8, e.Bounds.Height);
            TextRenderer.DrawText(g, text, Font, r, sel ? Color.White : Theme.Text, TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }
    }

    protected override void WndProc(ref Message m)
    {
        base.WndProc(ref m);
        if (m.Msg != 0x000F /* WM_PAINT */ || !IsHandleCreated) return;
        using var g = Graphics.FromHwnd(Handle);
        Ui.Smooth(g);
        // Borda arredondada e seta no tema, por cima do desenho padrão.
        var outer = new Rectangle(0, 0, Width, Height);
        using (var clear = new Pen(Parent?.BackColor ?? Theme.Back, 3)) g.DrawRectangle(clear, outer);
        int bw = 22;
        var arrowBox = new Rectangle(Width - bw - 1, 1, bw, Height - 2);
        using (var ab = new SolidBrush(Theme.Surface2)) g.FillRectangle(ab, arrowBox);
        float cx = arrowBox.X + bw / 2f, cy = Height / 2f;
        using (var ap = new Pen(Theme.SubText, 1.6f) { StartCap = System.Drawing.Drawing2D.LineCap.Round, EndCap = System.Drawing.Drawing2D.LineCap.Round })
            g.DrawLines(ap, new[] { new PointF(cx - 4, cy - 2), new PointF(cx, cy + 2), new PointF(cx + 4, cy - 2) });
        using var path = Ui.Round(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), 6);
        using var p = new Pen(Focused || DroppedDown ? Theme.Accent : Theme.HudBorder);
        g.DrawPath(p, path);
    }
}

/// <summary>Versão do programa (vem do &lt;Version&gt; do .csproj).</summary>
public static class AppInfo
{
    public static string Version
    {
        get
        {
            var v = typeof(AppInfo).Assembly.GetName().Version ?? new Version(0, 0);
            return v.Build > 0 ? $"{v.Major}.{v.Minor}.{v.Build}" : $"{v.Major}.{v.Minor}";
        }
    }

    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    /// <summary>Barra de título no tema (escura no modo escuro; cor da barra lateral no Windows 11).</summary>
    public static void StyleTitleBar(Form f)
    {
        try
        {
            int dark = Theme.Dark ? 1 : 0;
            DwmSetWindowAttribute(f.Handle, 20 /* DWMWA_USE_IMMERSIVE_DARK_MODE */, ref dark, 4);
            int caption = ColorTranslator.ToWin32(Theme.Sidebar);
            DwmSetWindowAttribute(f.Handle, 35 /* DWMWA_CAPTION_COLOR */, ref caption, 4);
            int text = ColorTranslator.ToWin32(Theme.Text);
            DwmSetWindowAttribute(f.Handle, 36 /* DWMWA_TEXT_COLOR */, ref text, 4);
            int border = ColorTranslator.ToWin32(Theme.Border);
            DwmSetWindowAttribute(f.Handle, 34 /* DWMWA_BORDER_COLOR */, ref border, 4);
        }
        catch { /* Windows 10 antigo: fica a barra padrão */ }
    }
}
