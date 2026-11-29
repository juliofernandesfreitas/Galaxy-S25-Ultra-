using System.ComponentModel;
using System.Drawing.Drawing2D;

namespace ControleVentoinhas;

/// <summary>
/// Gráfico temperatura × velocidade. Arraste os pontos; duplo clique adiciona;
/// botão direito num ponto remove.
/// </summary>
public class CurveEditor : Control
{
    const float TMin = 20, TMax = 100;
    List<CurvePoint> _points = new();
    int _drag = -1, _hover = -1;
    float? _currentTemp, _appliedPercent;

    public event EventHandler? CurveChanged;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public float MinPercent { get; set; }
    /// <summary>Cor da curva e dos pontos.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color Tint { get; set; } = Theme.ModeCurve;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public List<CurvePoint> Points
    {
        get => _points;
        set { _points = value; _drag = _hover = -1; Invalidate(); }
    }

    readonly Smooth _tShown = new() { Tau = .3f, Eps = .05f }, _pShown = new() { Tau = .3f, Eps = .1f };
    Func<float, bool>? _anim;

    public void SetLive(float? temp, float? applied)
    {
        if (_currentTemp == temp && _appliedPercent == applied) return;
        _currentTemp = temp; _appliedPercent = applied;
        // O marcador da temperatura atual desliza pelo gráfico
        bool a = _tShown.Set(temp), b = _pShown.Set(applied);
        if (a || b) Anim.Run(_anim ??= dt =>
        {
            bool more = _tShown.Step(dt) | _pShown.Step(dt);
            if (Anim.OnScreen(this)) Invalidate();
            return more && !IsDisposed;
        });
        else Invalidate();
    }

    public CurveEditor()
    {
        DoubleBuffered = true;
        ResizeRedraw = true;
        Height = 210;
    }

    Rectangle Plot => new(44, 22, Math.Max(10, Width - 60), Math.Max(10, Height - 48));

    PointF ToScreen(float temp, float pct)
    {
        var r = Plot;
        return new PointF(r.Left + (temp - TMin) / (TMax - TMin) * r.Width, r.Bottom - pct / 100f * r.Height);
    }

    (float temp, float pct) FromScreen(Point p)
    {
        var r = Plot;
        return (TMin + (p.X - r.Left) / (float)r.Width * (TMax - TMin), (r.Bottom - p.Y) / (float)r.Height * 100f);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Ui.ClearBg(g, this, Theme.Surface);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var r = Plot;
        // Moldura escura do gráfico
        using (var fp = Ui.Round(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), 10))
        {
            using (var fb = new SolidBrush(Theme.Surface2)) g.FillPath(fb, fp);
            using (var fpen = new Pen(Theme.HudBorder)) g.DrawPath(fpen, fp);
        }
        using var gridPen = new Pen(Theme.Grid);
        using var axisFont = new Font(Theme.FontMono, 7f);
        using var textBrush = new SolidBrush(Theme.SubText);
        // Faixas de temperatura: fria, normal, alta e crítica
        foreach (var (t0, t1, col, name) in new[] { (20f, 50f, Theme.Teal, "FRIA <50°C"), (50f, 70f, Theme.Lime, "NORMAL 50-70°C"), (70f, 85f, Theme.Yellow, "ALTA"), (85f, 100f, Theme.Red, "CRÍTICA") })
        {
            float x0 = ToScreen(t0, 0).X, x1 = ToScreen(t1, 0).X;
            using (var zb = new SolidBrush(Theme.Alpha(col, Theme.Dark ? 12 : 16))) g.FillRectangle(zb, x0, r.Top, x1 - x0, r.Height);
            using var zt = new SolidBrush(Theme.Alpha(col, 150));
            g.DrawString(name, axisFont, zt, x0 + 3, r.Top - 14);
        }

        for (int t = 20; t <= 100; t += 10)
        {
            var x = ToScreen(t, 0).X;
            g.DrawLine(gridPen, x, r.Top, x, r.Bottom);
            g.DrawString($"{t}°", axisFont, textBrush, x - 9, r.Bottom + 4);
        }
        for (int p = 0; p <= 100; p += 20)
        {
            var y = ToScreen(TMin, p).Y;
            g.DrawLine(gridPen, r.Left, y, r.Right, y);
            g.DrawString($"{p}%", axisFont, textBrush, 4, y - 7);
        }

        var pts = _points.OrderBy(p => p.Temp).ToList();
        if (pts.Count == 0) return;

        var line = new List<PointF> { ToScreen(TMin, pts[0].Percent) };
        line.AddRange(pts.Select(p => ToScreen(p.Temp, p.Percent)));
        line.Add(ToScreen(TMax, pts[^1].Percent));

        // Área preenchida sob a curva
        var fill = new List<PointF>(line) { new(r.Right, r.Bottom), new(r.Left, r.Bottom) };
        using (var fb = new LinearGradientBrush(new RectangleF(r.Left, r.Top - 1, r.Width, r.Height + 2),
                   Color.FromArgb(Theme.Dark ? 80 : 60, Tint), Color.FromArgb(Theme.Dark ? 6 : 4, Tint), 90f))
            g.FillPolygon(fb, fill.ToArray());
        using (var glowPen = new Pen(Theme.Alpha(Tint, 45), 7f) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round })
            g.DrawLines(glowPen, line.ToArray());
        using (var curvePen = new Pen(Tint, 2.6f) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round })
            g.DrawLines(curvePen, line.ToArray());

        if (_currentTemp is float ctRaw)
        {
            float ct = _tShown.HasValue ? _tShown.Current : ctRaw;
            float x = ToScreen(Math.Clamp(ct, TMin, TMax), 0).X;
            using var curPen = new Pen(Theme.Warn, 1.3f) { DashStyle = DashStyle.Dash };
            g.DrawLine(curPen, x, r.Top, x, r.Bottom);
            if (_appliedPercent is float apRaw)
            {
                float ap = _pShown.HasValue ? _pShown.Current : apRaw;
                var cp = new PointF(x, ToScreen(TMin, ap).Y);
                using var wb = new SolidBrush(Theme.Warn);
                g.FillEllipse(wb, cp.X - 4.5f, cp.Y - 4.5f, 9, 9);
            }
            using var lf = new Font("Segoe UI", 8f, FontStyle.Bold);
            using var lb = new SolidBrush(Theme.Warn);
            string lbl = $"{ct:0} °C" + (_appliedPercent is float a2 ? $" · {(_pShown.HasValue ? _pShown.Current : a2):0}%" : "");
            g.DrawString(lbl, lf, lb, Math.Min(x + 4, r.Right - 70), r.Top + 2);
        }

        for (int i = 0; i < _points.Count; i++)
        {
            var sp = ToScreen(_points[i].Temp, _points[i].Percent);
            bool hot = i == _drag || i == _hover;
            float rad = hot ? 7.5f : 5.5f;
            using var fillB = new SolidBrush(Theme.Surface2);
            g.FillEllipse(fillB, sp.X - rad, sp.Y - rad, rad * 2, rad * 2);
            using var ptPen = new Pen(Tint, 2.2f);
            g.DrawEllipse(ptPen, sp.X - rad, sp.Y - rad, rad * 2, rad * 2);
            using (var pf = new Font(Theme.FontMono, 6.75f, FontStyle.Bold))
            using (var pb = new SolidBrush(Theme.Alpha(Tint, 220)))
                g.DrawString($"P{i + 1}", pf, pb, sp.X - 7, sp.Y - rad - 13);
            if (hot)
            {
                string label = $"{_points[i].Temp:0} °C → {_points[i].Percent:0}%";
                using var f = new Font(Theme.FontSemibold, 8.5f);
                var size = g.MeasureString(label, f);
                float lx = Math.Clamp(sp.X - size.Width / 2, r.Left, r.Right - size.Width);
                float ly = sp.Y - 28 < r.Top ? sp.Y + 11 : sp.Y - 28;
                using var tb = new SolidBrush(Theme.Mix(Theme.Surface2, Tint, .55f));
                using (var rp = Ui.Round(new RectangleF(lx - 4, ly - 1, size.Width + 8, size.Height + 2), 5)) g.FillPath(tb, rp);
                g.DrawString(label, f, Brushes.White, lx, ly);
            }
        }

        using var hint = new Font(Theme.FontName, 7.5f);
        g.DrawString("duplo clique: adicionar ponto · botão direito: remover", hint, textBrush, r.Left + 2, r.Bottom - 15);
    }

    int HitTest(Point p)
    {
        for (int i = 0; i < _points.Count; i++)
        {
            var sp = ToScreen(_points[i].Temp, _points[i].Percent);
            if (Math.Abs(sp.X - p.X) <= 9 && Math.Abs(sp.Y - p.Y) <= 9) return i;
        }
        return -1;
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        int hit = HitTest(e.Location);
        if (e.Button == MouseButtons.Left) { _drag = hit; Invalidate(); }
        else if (e.Button == MouseButtons.Right && hit >= 0 && _points.Count > 2)
        {
            _points.RemoveAt(hit);
            _hover = -1;
            Invalidate();
            CurveChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    protected override void OnMouseDoubleClick(MouseEventArgs e)
    {
        base.OnMouseDoubleClick(e);
        if (e.Button != MouseButtons.Left || HitTest(e.Location) >= 0 || _points.Count >= 12) return;
        var (temp, _) = FromScreen(e.Location);
        temp = (float)Math.Round(Math.Clamp(temp, TMin, TMax));
        if (_points.Any(p => Math.Abs(p.Temp - temp) < 1)) return;
        float pct = (float)Math.Round(AppConfig.EvalCurve(_points, temp));
        _points.Add(new CurvePoint(temp, pct));
        Invalidate();
        CurveChanged?.Invoke(this, EventArgs.Empty);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_drag < 0)
        {
            int h = HitTest(e.Location);
            if (h != _hover) { _hover = h; Cursor = h >= 0 ? Cursors.Hand : Cursors.Default; Invalidate(); }
            return;
        }
        var sorted = _points.OrderBy(p => p.Temp).ToList();
        int idx = sorted.IndexOf(_points[_drag]);
        float lo = idx > 0 ? sorted[idx - 1].Temp + 1 : TMin;
        float hi = idx < sorted.Count - 1 ? sorted[idx + 1].Temp - 1 : TMax;
        var (temp, pct) = FromScreen(e.Location);
        _points[_drag].Temp = (float)Math.Round(Math.Clamp(temp, lo, hi));
        _points[_drag].Percent = (float)Math.Round(Math.Clamp(pct, MinPercent, 100));
        Invalidate();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (_drag >= 0)
        {
            _drag = -1;
            Invalidate();
            CurveChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (_drag < 0 && _hover >= 0) { _hover = -1; Invalidate(); }
    }
}
