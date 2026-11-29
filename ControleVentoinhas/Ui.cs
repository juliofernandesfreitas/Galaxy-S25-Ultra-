using System.ComponentModel;
using System.Drawing.Drawing2D;
using System.Drawing.Text;

namespace ControleVentoinhas;

/// <summary>Ícones desenhados à mão (não dependem de fonte de ícones instalada).</summary>
public enum Icon2 { None, Fan, Chart, Thermo, Gear, Spark, Pause, Play, Plus, Edit, Trash, Search, Eye, EyeOff, Copy, Wand, Phone, Bolt }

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
            case Icon2.Phone:
                using (var p2 = Round(new RectangleF(x + w * .25f, y + 1, w * .5f, h - 2), 3)) g.DrawPath(pen, p2);
                g.DrawLine(pen, cx - 1, y + h * .82f, cx + 1, y + h * .82f);
                break;
        }
        g.Restore(st);
    }
}

/// <summary>Botão arredondado com hover. Herda de Button (funciona com AcceptButton/DialogResult).</summary>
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
        g.Clear(Parent?.BackColor ?? Theme.Back);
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
                fg = Theme.Text; border = Theme.Border;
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
    public int Radius { get; set; } = 12;
    /// <summary>Cor da faixa lateral (null = sem faixa).</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color? Stripe { get; set; }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color? BorderColor { get; set; }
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
        g.Clear(Parent?.BackColor ?? Theme.Back);
        Ui.Smooth(g);
        var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        using var path = Ui.Round(r, Radius);
        using (var b = new SolidBrush(FillColor)) g.FillPath(b, path);
        var bc = BorderColor ?? (Glow is Color gb2 ? Theme.Mix(Theme.Border, gb2, Theme.Dark ? .35f : .25f) : Theme.Border);
        using (var p = new Pen(bc, BorderColor.HasValue ? 1.6f : 1f)) g.DrawPath(p, path);
        if (Stripe is Color sc)
        {
            var sr = new RectangleF(0.5f, 12, 5, Math.Max(6, Height - 24));
            using var sb = new LinearGradientBrush(sr, sc, Theme.Mix(sc, Color.White, Theme.Dark ? .25f : .1f), LinearGradientMode.Vertical);
            using var sp = Ui.Round(sr, 2.5f);
            g.FillPath(sb, sp);
        }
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
        set { if (_sel == value) return; _sel = value; Invalidate(); SelectedIndexChanged?.Invoke(this, EventArgs.Empty); }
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
        g.Clear(Parent?.BackColor ?? Theme.Surface);
        Ui.Smooth(g);
        using (var path = Ui.Round(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), 9))
        using (var b = new SolidBrush(Theme.Surface2))
        using (var p = new Pen(Theme.Border))
        { g.FillPath(b, path); g.DrawPath(p, path); }
        for (int i = 0; i < _items.Length; i++)
        {
            var r = ItemRect(i);
            bool on = i == _sel;
            if (on || i == _hover)
            {
                using var path = Ui.Round(r, 7);
                if (on)
                {
                    var ic = ItemColor(i);
                    var c2 = ItemColors == null ? Theme.Mix(Theme.Accent, Theme.Accent2, .6f) : Theme.Mix(ic, Color.Black, .18f);
                    using var lg = new LinearGradientBrush(r, ic, c2, LinearGradientMode.Horizontal);
                    g.FillPath(lg, path);
                }
                else { using var hb = new SolidBrush(ItemColors == null ? Theme.Hover : Theme.Alpha(ItemColor(i), Theme.Dark ? 40 : 30)); g.FillPath(hb, path); }
            }
            TextRenderer.DrawText(g, _items[i], Font, Rectangle.Round(r), on ? Color.White : i == _hover ? Theme.Text : Theme.SubText,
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

/// <summary>Item do menu lateral.</summary>
public class NavItem : Control
{
    bool _hover, _selected;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Icon2 Glyph { get; set; }
    /// <summary>Cor do ícone deste item.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color Tint { get; set; } = Theme.Accent;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Selected { get => _selected; set { _selected = value; Invalidate(); } }

    public NavItem(string text, Icon2 icon)
    {
        Text = text; Glyph = icon;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Font = Ui.Semi(9.75f);
        Height = 40;
        Cursor = Cursors.Hand;
        Margin = new Padding(0, 2, 0, 2);
    }

    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hover = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover = false; Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Theme.Sidebar);
        Ui.Smooth(g);
        var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        if (_selected || _hover)
        {
            using var path = Ui.Round(r, 9);
            if (_selected)
            {
                using var b = new LinearGradientBrush(r, Theme.Alpha(Tint, Theme.Dark ? 70 : 48), Theme.Alpha(Tint, Theme.Dark ? 12 : 8), LinearGradientMode.Horizontal);
                g.FillPath(b, path);
            }
            else { using var b = new SolidBrush(Theme.Hover); g.FillPath(b, path); }
        }
        if (_selected)
        {
            using var ab = new SolidBrush(Tint);
            using var ap = Ui.Round(new RectangleF(0, 9, 4, Height - 18), 2);
            g.FillPath(ab, ap);
        }
        // Quadradinho colorido atrás do ícone
        var ir = new RectangleF(9, (Height - 28) / 2f, 28, 28);
        using (var ip = Ui.Round(ir, 8))
        {
            if (_selected) { using var ib = new LinearGradientBrush(ir, Tint, Theme.Mix(Tint, Color.Black, .2f), 45f); g.FillPath(ib, ip); }
            else { using var ib = new SolidBrush(Theme.Alpha(Tint, Theme.Dark ? 42 : 30)); g.FillPath(ib, ip); }
        }
        Ui.DrawIcon(g, Glyph, new RectangleF(14, (Height - 18) / 2f, 18, 18), _selected ? Color.White : Tint);
        TextRenderer.DrawText(g, Text, Font, new Rectangle(46, 0, Width - 46, Height), _selected || _hover ? Theme.Text : Theme.Mix(Theme.Text, Theme.SubText, .45f),
            TextFormatFlags.VerticalCenter | TextFormatFlags.Left);
    }
}

/// <summary>Medidor em arco para temperatura (0–100 °C).</summary>
public class Gauge : Control
{
    float? _value;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string Caption { get; set; } = "";
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string SubCaption { get; set; } = "";
    /// <summary>Cor do componente (legenda e brilho).</summary>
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
        set { if (_value is float a && value is float b && Math.Abs(a - b) < 0.5f) return; _value = value; Invalidate(); }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Theme.Surface);
        Ui.Smooth(g);
        float s = Math.Min(Width, Height) - 10;
        var r = new RectangleF((Width - s) / 2, 6, s, s);
        // Trilho com a escala verde → vermelho bem clarinha
        const int steps = 54;
        for (int i = 0; i < steps; i++)
        {
            using var tp = new Pen(Theme.Alpha(Theme.Ramp(i / (float)(steps - 1)), Theme.Dark ? 38 : 34), 8);
            g.DrawArc(tp, r, 135 + 270f * i / steps, 270f / steps + .6f);
        }
        float? hv = _value is float vv && !float.IsNaN(vv) ? vv : null;
        if (hv is float v)
        {
            float frac = Math.Clamp((v - 20) / 80f, 0.01f, 1);
            int n = Math.Max(1, (int)(steps * frac));
            for (int i = 0; i < n; i++)
            {
                // a cor de cada pedacinho é a da temperatura naquele ponto do arco
                float tt = 20 + 80f * (i + 1) / steps;
                using var vp = new Pen(Theme.HeatSmooth(tt), 8);
                g.DrawArc(vp, r, 135 + 270f * i / steps, 270f * frac / n + .6f);
            }
            var endCol = Theme.HeatSmooth(v);
            // pontas arredondadas
            foreach (var ang in new[] { 135f, 135 + 270 * frac })
            {
                double a = ang * Math.PI / 180;
                float cx = r.X + r.Width / 2 + (float)Math.Cos(a) * r.Width / 2, cy = r.Y + r.Height / 2 + (float)Math.Sin(a) * r.Height / 2;
                using var eb = new SolidBrush(ang == 135f ? Theme.HeatSmooth(20) : endCol);
                g.FillEllipse(eb, cx - 4, cy - 4, 8, 8);
            }
        }
        string txt = hv is float t ? $"{t:0}°" : "—";
        using var big = Ui.Semi(Math.Max(10, s / 5.2f));
        TextRenderer.DrawText(g, txt, big, new Rectangle(0, (int)(r.Top + s * .28f), Width, (int)(s * .32f)), hv is float t2 ? Theme.HeatSmooth(t2) : Theme.SubText,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        using var small = Ui.Semi(8.5f);
        TextRenderer.DrawText(g, Caption, small, new Rectangle(0, (int)(r.Top + s * .62f), Width, 18), Tint,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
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
    public float? Value { get => _value; set { if (_value == value) return; _value = value; Invalidate(); } }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Muted { get; set; }
    /// <summary>true = cor pela porcentagem (verde → vermelho); false = degradê azul/roxo.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool HeatColors { get; set; } = true;

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Theme.Surface);
        Ui.Smooth(g);
        var r = new RectangleF(0, 0, Width - 1, Height - 1);
        using (var path = Ui.Round(r, Height / 2f)) using (var b = new SolidBrush(Theme.Grid)) g.FillPath(b, path);
        if (HeatColors && _value is float hv && hv > 0)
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
        if (_value is float v && v > 0)
        {
            var fr = new RectangleF(0, 0, Math.Max(Height, (Width - 1) * Math.Clamp(v, 0, 100) / 100f), Height - 1);
            using var path = Ui.Round(fr, Height / 2f);
            if (Muted) { using var mb = new SolidBrush(Theme.SubText); g.FillPath(mb, path); }
            else { using var lg = new LinearGradientBrush(new RectangleF(0, 0, Width, Height), Theme.Accent, Theme.Accent2, LinearGradientMode.Horizontal); g.FillPath(lg, path); }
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
        Font = Ui.Semi(8.5f);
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
        g.Clear(Parent?.BackColor ?? Theme.Surface);
        Ui.Smooth(g);
        var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        using var path = Ui.Round(r, Height / 2f);
        using (var b = new SolidBrush(Theme.Alpha(_color, Theme.Dark ? 34 : 26))) g.FillPath(b, path);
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
        set { value = Math.Clamp(value, _min, _max); if (_value == value) return; _value = value; Invalidate(); ValueChanged?.Invoke(this, EventArgs.Empty); }
    }

    float Frac => _max == _min ? 0 : (_value - _min) / (float)(_max - _min);

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Theme.Surface);
        Ui.Smooth(g);
        float pad = 9, y = Height / 2f;
        var track = new RectangleF(pad, y - 3, Width - pad * 2, 6);
        using (var path = Ui.Round(track, 3)) using (var b = new SolidBrush(Theme.Grid)) g.FillPath(b, path);
        float x = pad + track.Width * Frac;
        if (x > pad + 1)
        {
            var fill = new RectangleF(pad, y - 3, x - pad, 6);
            using var path = Ui.Round(fill, 3);
            using var lg = new LinearGradientBrush(new RectangleF(pad, 0, track.Width, 6), Theme.Accent, Theme.Accent2, LinearGradientMode.Horizontal);
            g.FillPath(lg, path);
        }
        using (var tb = new SolidBrush(Color.White)) g.FillEllipse(tb, x - 8, y - 8, 16, 16);
        using (var tp = new Pen(Theme.Accent, 2.5f)) g.DrawEllipse(tp, x - 8, y - 8, 16, 16);
    }

    void SetFromX(int px)
    {
        float pad = 9;
        float f = Math.Clamp((px - pad) / (Width - pad * 2), 0, 1);
        Value = (int)Math.Round(_min + f * (_max - _min));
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
            string text = GetItemText(Items[e.Index]);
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
        using var p = new Pen(Focused || DroppedDown ? Theme.Accent : Theme.Border);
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
