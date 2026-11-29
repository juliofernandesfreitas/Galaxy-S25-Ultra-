using System.ComponentModel;
using System.Drawing.Drawing2D;

namespace ControleVentoinhas;

// =====================================================================================
//  Controles no estilo CyberHUD que substituem os do Windows (caixinha, caixa de texto,
//  caixa de número). Mesmos eventos de sempre (CheckedChanged, ValueChanged, TextChanged).
// =====================================================================================

/// <summary>Chave liga/desliga (no lugar da caixinha de marcar). A bolinha desliza.</summary>
public class Toggle : Control
{
    bool _checked;
    readonly Smooth _pos = new() { Tau = .06f, Eps = .01f };
    Func<float, bool>? _anim;
    public event EventHandler? CheckedChanged;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color Tint { get; set; } = Theme.Accent;

    public Toggle()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        Size = new Size(40, 22);
        Cursor = Cursors.Hand;
        TabStop = true;
        _pos.Set(0);
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Checked
    {
        get => _checked;
        set
        {
            if (_checked == value) return;
            _checked = value;
            if (_pos.Set(value ? 1 : 0) && IsHandleCreated && Visible)
                Anim.Run(_anim ??= dt => { bool more = _pos.Step(dt); if (!IsDisposed) Invalidate(); return more && !IsDisposed; });
            else { _pos.Set(null); _pos.Set(value ? 1 : 0); Invalidate(); }
            CheckedChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    protected override void OnClick(EventArgs e) { base.OnClick(e); if (Enabled) { Focus(); Checked = !Checked; } }
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (Enabled && (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter)) { Checked = !Checked; e.Handled = true; }
    }
    protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }
    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Ui.ClearBg(g, this, Theme.Surface);
        Ui.Smooth(g);
        float t = _pos.HasValue ? _pos.Current : (_checked ? 1 : 0);
        int a = Enabled ? 255 : 80;
        var track = new RectangleF(1, (Height - 20) / 2f, Width - 3, 20);
        using (var p = Ui.Round(track, 10))
        {
            using (var b = new SolidBrush(Theme.Alpha(Theme.Mix(Theme.Surface2, Tint, .30f * t), a))) g.FillPath(b, p);
            var bc = Focused && Enabled ? Theme.Mix(Theme.HudBorder, Tint, .6f + .4f * t) : Theme.Mix(Theme.HudBorder, Tint, t);
            using (var pen = new Pen(Theme.Alpha(bc, a), 1.2f)) g.DrawPath(pen, p);
        }
        const float d = 14;
        float x = track.X + 3 + (track.Width - 6 - d) * t, y = track.Y + 3;
        if (t > .5f && Enabled)
            using (var glow = new SolidBrush(Theme.Alpha(Tint, (int)(70 * t)))) g.FillEllipse(glow, x - 3, y - 3, d + 6, d + 6);
        using (var kb = new SolidBrush(Theme.Alpha(Theme.Mix(Theme.SubText, Tint, t), a))) g.FillEllipse(kb, x, y, d, d);
    }
}

/// <summary>Botão quadrado com ícone que liga/desliga (ex.: olho aberto = mostrar).</summary>
public class IconToggle : Control
{
    bool _checked = true, _hover;
    readonly Icon2 _on, _off;
    public event EventHandler? CheckedChanged;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color Tint { get; set; } = Theme.Accent;

    public IconToggle(Icon2 on, Icon2 off)
    {
        _on = on; _off = off;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        Size = new Size(34, 28);
        Cursor = Cursors.Hand;
        TabStop = true;
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Checked
    {
        get => _checked;
        set { if (_checked == value) return; _checked = value; Invalidate(); CheckedChanged?.Invoke(this, EventArgs.Empty); }
    }

    protected override void OnClick(EventArgs e) { base.OnClick(e); if (Enabled) { Focus(); Checked = !Checked; } }
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (Enabled && (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter)) { Checked = !Checked; e.Handled = true; }
    }
    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hover = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover = false; Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Ui.ClearBg(g, this, Theme.Surface);
        Ui.Smooth(g);
        var r = new RectangleF(.5f, .5f, Width - 1.5f, Height - 1.5f);
        using (var p = Ui.Round(r, 6))
        {
            using (var b = new SolidBrush(_checked ? Theme.Alpha(Tint, 28) : Theme.Surface2)) g.FillPath(b, p);
            var bc = _checked ? Theme.Alpha(Tint, _hover ? 230 : 150) : _hover ? Theme.Mix(Theme.HudBorder, Tint, .5f) : Theme.HudBorder;
            using (var pen = new Pen(bc)) g.DrawPath(pen, p);
        }
        float s = Math.Min(Width, Height) - 12;
        Ui.DrawIcon(g, _checked ? _on : _off, new RectangleF((Width - s) / 2f, (Height - s) / 2f, s, s), _checked ? Tint : Theme.SubText, 1.5f);
    }
}

/// <summary>
/// Número com botões − e + (segurar repete). Selecionado, aceita a roda do mouse, as setas e a digitação
/// (Enter confirma, Esc cancela).
/// </summary>
public class HudStepper : Control
{
    decimal _value;
    int _dir, _hoverPart;
    string? _edit;
    readonly System.Windows.Forms.Timer _repeat = new() { Interval = 380 };
    public event EventHandler? ValueChanged;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public decimal Minimum { get; set; }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public decimal Maximum { get; set; } = 100;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public decimal Increment { get; set; } = 1;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int Decimals { get; set; }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string Suffix { get; set; } = " °C";
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color Tint { get; set; } = Theme.Accent;
    /// <summary>Só mostra o valor (calculado por outra coisa); não deixa mudar.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool ReadOnly { get; set; }

    public HudStepper()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        Size = new Size(100, 28);
        Cursor = Cursors.Hand;
        TabStop = true;
        _repeat.Tick += (_, _) => { _repeat.Interval = 60; if (CanEdit) Step(_dir); else _repeat.Stop(); };
    }

    bool CanEdit => Enabled && !ReadOnly;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public decimal Value
    {
        get => _value;
        set
        {
            decimal v = Math.Round(Math.Clamp(value, Minimum, Math.Max(Minimum, Maximum)), Decimals);
            if (v == _value) return;
            _value = v;
            Invalidate();
            ValueChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Muda o número sem disparar ValueChanged (para mostrar um valor calculado).</summary>
    public void SetSilently(decimal value)
    {
        decimal v = Math.Round(Math.Clamp(value, Minimum, Math.Max(Minimum, Maximum)), Decimals);
        if (v == _value) return;
        _value = v; Invalidate();
    }

    void Step(int dir) => Value += dir * Increment;
    int Part(int x) => ReadOnly ? 0 : x < 26 ? -1 : x > Width - 26 ? 1 : 0;
    string Text2 => _value.ToString("N" + Decimals, System.Globalization.CultureInfo.GetCultureInfo("pt-BR"));

    void Commit()
    {
        if (_edit == null) return;
        var txt = _edit.Replace('.', ',');
        _edit = null;
        if (decimal.TryParse(txt, System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.GetCultureInfo("pt-BR"), out var d)) Value = d;
        Invalidate();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (!Enabled || e.Button != MouseButtons.Left) return;
        Focus();
        int p = Part(e.X);
        if (p == 0) return;
        Commit();
        _dir = p; Step(p);
        _repeat.Interval = 380; _repeat.Start();
    }
    protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); _repeat.Stop(); }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        int p = CanEdit ? Part(e.X) : 0;
        if (p != _hoverPart) { _hoverPart = p; Invalidate(); }
    }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _repeat.Stop(); if (_hoverPart != 0) { _hoverPart = 0; Invalidate(); } }
    protected override void OnMouseWheel(MouseEventArgs e)
    {
        // Só muda o número quando ele está selecionado; senão a roda continua rolando a página.
        if (Focused && CanEdit)
        {
            Commit();
            Step(Math.Sign(e.Delta));
            if (e is HandledMouseEventArgs h) h.Handled = true;
        }
        base.OnMouseWheel(e);
    }
    protected override bool IsInputKey(Keys keyData) => keyData is Keys.Up or Keys.Down or Keys.Enter or Keys.Escape || base.IsInputKey(keyData);
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!CanEdit) return;
        switch (e.KeyCode)
        {
            case Keys.Up: Commit(); Step(1); e.Handled = true; break;
            case Keys.Down: Commit(); Step(-1); e.Handled = true; break;
            case Keys.Enter: Commit(); e.Handled = true; break;
            case Keys.Escape: _edit = null; Invalidate(); e.Handled = true; break;
            case Keys.Back: if (_edit is { Length: > 0 }) { _edit = _edit[..^1]; Invalidate(); } e.Handled = true; break;
        }
    }
    protected override void OnKeyPress(KeyPressEventArgs e)
    {
        base.OnKeyPress(e);
        if (!CanEdit) return;
        char ch = e.KeyChar;
        if (char.IsDigit(ch) || ((ch == ',' || ch == '.') && Decimals > 0))
        {
            _edit = (_edit ?? "") + ch;
            if (_edit.Length > 10) _edit = _edit[..10];
            Invalidate();
            e.Handled = true;
        }
    }
    protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); if (!Enabled) { _repeat.Stop(); _edit = null; } Invalidate(); }
    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); _repeat.Stop(); Commit(); Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Ui.ClearBg(g, this, Theme.Surface);
        Ui.Smooth(g);
        int a = Enabled ? 255 : 90;
        bool focus = Focused && CanEdit;
        var r = new RectangleF(.5f, .5f, Width - 1.5f, Height - 1.5f);
        using (var p = Ui.Round(r, 6))
        {
            using (var b = new SolidBrush(ReadOnly ? Theme.Mix(Theme.Surface2, Tint, .08f) : Theme.Surface2)) g.FillPath(b, p);
            if (_hoverPart != 0)
            {
                var st = g.Save();
                g.SetClip(_hoverPart < 0 ? new RectangleF(0, 0, 26, Height) : new RectangleF(Width - 26, 0, 26, Height));
                using (var hb = new SolidBrush(Theme.Alpha(Tint, 34))) g.FillPath(hb, p);
                g.Restore(st);
            }
            using (var pen = new Pen(Theme.Alpha(focus ? Tint : Theme.HudBorder, a), focus ? 1.4f : 1f)) g.DrawPath(pen, p);
        }
        int pad = 26;
        if (!ReadOnly)
        {
            using (var sep = new Pen(Theme.Alpha(Theme.HudBorder, a)))
            {
                g.DrawLine(sep, 26, 6, 26, Height - 6);
                g.DrawLine(sep, Width - 26, 6, Width - 26, Height - 6);
            }
            var gc = Theme.Alpha(_value <= Minimum ? Theme.SubText : Tint, a);
            var gp = Theme.Alpha(_value >= Maximum ? Theme.SubText : Tint, a);
            float cy = Height / 2f;
            using (var mp = new Pen(gc, 1.6f) { StartCap = LineCap.Round, EndCap = LineCap.Round }) g.DrawLine(mp, 9, cy, 17, cy);
            using (var pp = new Pen(gp, 1.6f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            {
                g.DrawLine(pp, Width - 17, cy, Width - 9, cy);
                g.DrawLine(pp, Width - 13, cy - 4, Width - 13, cy + 4);
            }
        }
        else pad = 6;
        using var f = Ui.Mono(9f);
        string txt = _edit != null ? _edit + "▏" : Text2 + Suffix;
        TextRenderer.DrawText(g, txt, f, new Rectangle(pad, 0, Width - pad * 2, Height), Theme.Alpha(_edit != null ? Tint : Theme.Text, a),
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
    }

    protected override void Dispose(bool disposing) { if (disposing) _repeat.Dispose(); base.Dispose(disposing); }
}

/// <summary>Caixa de texto com moldura arredondada escura (a borda acende ao digitar).</summary>
public class HudTextBox : Panel
{
    bool _hover;
    public TextBox Box { get; } = new() { BorderStyle = BorderStyle.None };
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color Tint { get; set; } = Theme.Accent;

    public HudTextBox()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Height = 28;
        Cursor = Cursors.IBeam;
        Box.BackColor = Theme.Surface2;
        Box.ForeColor = Theme.Text;
        Box.Font = Ui.F(9f);
        Controls.Add(Box);
        Box.GotFocus += (_, _) => Invalidate();
        Box.LostFocus += (_, _) => Invalidate();
        Box.MouseEnter += (_, _) => { _hover = true; Invalidate(); };
        Box.MouseLeave += (_, _) => { _hover = false; Invalidate(); };
    }

    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hover = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover = false; Invalidate(); }
    protected override void OnClick(EventArgs e) { base.OnClick(e); Box.Focus(); }

    protected override void OnLayout(LayoutEventArgs levent)
    {
        base.OnLayout(levent);
        int h = Box.PreferredHeight;
        Box.SetBounds(10, Math.Max(0, (Height - h) / 2 + 1), Math.Max(10, Width - 20), h);
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        var g = e.Graphics;
        Ui.ClearBg(g, this, Theme.Surface);
        Ui.Smooth(g);
        var r = new RectangleF(.5f, .5f, Width - 1.5f, Height - 1.5f);
        using var p = Ui.Round(r, 6);
        using (var b = new SolidBrush(Theme.Surface2)) g.FillPath(b, p);
        bool focus = Box.Focused;
        var bc = focus ? Tint : _hover ? Theme.Mix(Theme.HudBorder, Tint, .5f) : Theme.HudBorder;
        using (var pen = new Pen(bc, focus ? 1.4f : 1f)) g.DrawPath(pen, p);
        if (focus)
            using (var glow = new Pen(Theme.Alpha(Tint, 40), 3f)) g.DrawPath(glow, p);
    }
}

/// <summary>Temperatura ao vivo: número colorido pela faixa e uma régua de células (20 a 110 °C) com a marca do aviso.</summary>
public class TempMeter : Control
{
    readonly Smooth _shown = new() { Tau = .3f, Eps = .05f };
    Func<float, bool>? _anim;
    float? _value, _limit;
    bool _alert, _dim;
    const float Lo = 20, Hi = 110;

    public TempMeter()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Size = new Size(170, 24);
    }

    public void Set(float? value, float? limit, bool alert, bool dim)
    {
        if (value is float f && float.IsNaN(f)) value = null;
        bool same = _value == value && _limit == limit && _alert == alert && _dim == dim;
        _value = value; _limit = limit; _alert = alert; _dim = dim;
        if (_shown.Set(value)) Anim.Run(_anim ??= dt => { bool more = _shown.Step(dt); if (Anim.OnScreen(this)) Invalidate(); return more && !IsDisposed; });
        else if (!same) Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Ui.ClearBg(g, this, Theme.Surface);
        Ui.Smooth(g);
        if (Width < 70) return;
        float? v = _value is float rv ? (_shown.HasValue ? _shown.Current : rv) : null;
        var numColor = v is not float tv ? Theme.SubText : _dim ? Theme.SubText : _alert ? Theme.Danger : Theme.HeatSmooth(tv);
        using (var nf = Ui.Hud(12.5f))
            TextRenderer.DrawText(g, v is float t ? $"{t:0}°" : "—", nf, new Rectangle(0, 0, 52, Height), numColor, TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);

        float x0 = 56, avail = Width - x0 - 2;
        int n = Math.Clamp((int)(avail / 8), 6, 18);
        float cw = (avail - (n - 1) * 2) / n, ch = 10, y = (Height - ch) / 2f;
        float frac = v is float fv ? Math.Clamp((fv - Lo) / (Hi - Lo), 0, 1) : 0;
        int filled = (int)MathF.Round(frac * n);
        for (int i = 0; i < n; i++)
        {
            var cell = new RectangleF(x0 + i * (cw + 2), y, cw, ch);
            Color c = i < filled ? Theme.HeatSmooth(Lo + (i + .5f) / n * (Hi - Lo)) : Theme.Grid;
            if (_dim && i < filled) c = Theme.Mix(c, Theme.Surface, .55f);
            using var p = Ui.Round(cell, 2);
            using var b = new SolidBrush(c);
            g.FillPath(b, p);
        }
        if (_limit is float lim)
        {
            float lx = x0 + avail * Math.Clamp((lim - Lo) / (Hi - Lo), 0, 1);
            using var lp = new Pen(_alert ? Theme.Danger : Theme.Warn, 2f);
            g.DrawLine(lp, lx, y - 5, lx, y + ch + 5);
        }
    }
}
