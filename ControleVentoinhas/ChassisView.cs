using System.Drawing.Drawing2D;
using LibreHardwareMonitor.Hardware;

namespace ControleVentoinhas;

/// <summary>
/// Desenho do gabinete (tema CyberHUD) com 4 variações: fluxo de ar, mapa térmico, pressão e CFM.
/// O desenho em si fica em <see cref="ChassisScene"/> (o mesmo arquivo do celular); aqui só entram
/// as leituras reais e o "pincel" do Windows (GDI+). Não controla nada.
/// </summary>
public class ChassisView : Control
{
    readonly ChassisScene _scene = new();
    ChassisScene3D? _scene3;
    /// <summary>Gabinete em 3D com camadas e simulação de fluidos (aba Gabinete).</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool Is3D
    {
        get => _scene3 != null;
        set { _scene3 = value ? _scene3 ?? new ChassisScene3D() : null; Invalidate(); }
    }
    /// <summary>Camadas ligadas no 3D.</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public CaseLayer Layers
    {
        get => _scene3?.Layers ?? CaseLayer.Nenhuma;
        set { if (_scene3 != null) { _scene3.Layers = value; Invalidate(); } }
    }
    public ChassisScene3D? Scene3D => _scene3;
    Point _down; bool _dragging, _dragged;
    ChassisData _data = new();
    readonly GdiHudCanvas _canvas = new();
    Func<float, bool>? _anim;
    float _frameAcc;

    public ChassisView()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Size = new Size(300, 300);
    }

    /// <summary>0 fluxo de ar, 1 mapa térmico, 2 pressão, 3 CFM.</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public int View
    {
        get => _scene.View;
        set { if (_scene.View == value) return; _scene.View = Math.Clamp(value, 0, ChassisScene.ViewNames.Length - 1); Invalidate(); }
    }

    static string Short(string? name, string fallback)
    {
        if (string.IsNullOrWhiteSpace(name)) return fallback;
        foreach (var p in new[] { "AMD ", "Intel(R) Core(TM) ", "Intel ", "NVIDIA GeForce ", "NVIDIA ", "AMD Radeon " })
            if (name.StartsWith(p, StringComparison.OrdinalIgnoreCase)) name = name[p.Length..];
        name = name.Replace(" 8-Core Processor", "").Replace(" 6-Core Processor", "").Replace(" Processor", "");
        return name.Trim();
    }

    /// <summary>Peça clicada ("cpu", "gpu", "ssd", "psu", "filtro", "fan:N") ou null (fundo).</summary>
    public event Action<string?>? PartClicked;
    /// <summary>Destaca uma peça (simulador).</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public string? Selected { get => _scene.Selected; set { _scene.Selected = value; if (_scene3 != null) _scene3.Selected = value; Invalidate(); } }
    string? Hit(float x, float y) => _scene3 != null ? _scene3.HitTest(x, y) : _scene.HitTest(x, y);
    float _k = 1, _ox;

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button == MouseButtons.Left && _scene3 != null) { _down = e.Location; _dragging = true; _dragged = false; }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        _dragging = false;
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        if (PartClicked == null || _dragged) return;
        PartClicked(Hit((e.X - _ox) / _k, e.Y / _k));
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        // Arrastar gira o gabinete 3D
        if (_dragging && _scene3 != null && e.Button == MouseButtons.Left)
        {
            int dx = e.X - _down.X, dy = e.Y - _down.Y;
            if (_dragged || Math.Abs(dx) + Math.Abs(dy) > 4)
            {
                _dragged = true;
                _scene3.Orbit(-dx * 0.35f, dy * 0.25f);
                _down = e.Location;
                if (Cursor != Cursors.SizeAll) Cursor = Cursors.SizeAll;
                Invalidate();
                return;
            }
        }
        if (PartClicked == null) return;
        var c = Hit((e.X - _ox) / _k, e.Y / _k) != null ? Cursors.Hand : Cursors.Default;
        if (Cursor != c) Cursor = c;
    }

    /// <summary>Atualiza com a leitura mais recente (thread da interface).</summary>
    public void Update(HardwareSnapshot snap, HardwareService hw, AppConfig cfg)
    {
        var d = Read(snap, hw, cfg, out var read);
        d.Air = AirflowModel.Compute(cfg.Case ?? CaseSetup.Default(), read, snap.CpuW, snap.GpuW);
        Show(d);
    }

    /// <summary>Leituras para o desenho (sem a conta do ar) e as ventoinhas lidas, para o modelo.</summary>
    public static ChassisData Read(HardwareSnapshot snap, HardwareService hw, AppConfig cfg, out List<(string Name, float? Rpm, bool CpuOrGpu)> read)
    {
        var d = new ChassisData();
        d.CpuT = snap.Cpu; d.GpuT = snap.Gpu;
        d.CpuW = snap.CpuW; d.GpuW = snap.GpuW;
        d.CpuName = Short(hw.CpuTemp?.Hardware.Name, "CPU");
        d.GpuName = Short(hw.GpuTemp?.Hardware.Name, "GPU");
        d.CpuRpm = d.GpuRpm = null;
        read = new List<(string Name, float? Rpm, bool CpuOrGpu)>();
        foreach (var f in hw.Fans)
        {
            if (f.Index >= snap.Fans.Length) continue;
            var r = snap.Fans[f.Index];
            bool isCpu = !f.IsGpu && (f.Info.Name.Contains("CPU", StringComparison.OrdinalIgnoreCase) || f.ControlSensor.Name.Contains("CPU", StringComparison.OrdinalIgnoreCase));
            if (f.IsGpu) d.GpuRpm ??= r.Rpm;
            else if (isCpu) d.CpuRpm ??= r.Rpm;
            read.Add((f.Info.Name, r.Rpm, f.IsGpu || isCpu));
        }
        d.HasGpu = hw.GpuTemp != null || hw.Fans.Any(f => f.IsGpu);

        d.SsdT = null; d.SsdName = ""; d.BoardT = null;
        foreach (var t in hw.Temps)
        {
            if (t.Sensor == null || t.IsLimit || cfg.SensorHidden(t.Id)) continue;
            if (!snap.Temps.TryGetValue(t.Id, out var v) || v is not float dv || float.IsNaN(dv) || dv <= 0) continue;
            if (t.Sensor.Hardware.HardwareType == HardwareType.Storage)
            {
                if (d.SsdT == null || dv > d.SsdT) { d.SsdT = dv; d.SsdName = Short(t.Sensor.Hardware.Name, "SSD"); }
            }
            else if (SensorNames.IsBoard(t.Sensor.Hardware) && (d.BoardT == null || dv > d.BoardT)) d.BoardT = dv;
        }
        return d;
    }

    /// <summary>Mostra estes dados (o simulador monta os seus) e mantém a animação andando.</summary>
    public void Show(ChassisData d)
    {
        _data = d;
        // Ar, poeira e ventoinhas andam continuamente (redesenha ~30 vezes por segundo enquanto está na tela)
        Anim.Run(_anim ??= dt =>
        {
            if (IsDisposed || !Anim.OnScreen(this)) return false;
            if (_scene3 != null) _scene3.Step(dt); else _scene.Step(dt);
            _frameAcc += dt;
            if (_frameAcc >= 1 / 30f) { _frameAcc = 0; Invalidate(); }
            return true;
        });
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Ui.ClearBg(g, this, Theme.Surface);
        Ui.Smooth(g);
        if (Width < 140 || Height < 170) return;
        // A cena tem 360 de largura; a altura acompanha o cartão (dentro de um limite) e tudo escala junto
        float k = Width / ChassisScene.W;
        float h = _scene3 != null ? Math.Clamp(Height / k, 300, 900) : Math.Clamp(Height / k, 340, 560);
        if (h * k > Height) k = Height / h;
        _k = k; _ox = (Width - ChassisScene.W * k) / 2;
        _canvas.Begin(g, k, _ox, 0);
        if (_scene3 != null) _scene3.Draw(_canvas, h, _data, Palette());
        else _scene.Draw(_canvas, h, _data, Palette());
        _canvas.End();
    }

    static Rgba C(Color c) => new(c.R, c.G, c.B, c.A);

    static ScenePalette Palette() => new()
    {
        Dark = Theme.Dark,
        Surface = C(Theme.Surface), Surface2 = C(Theme.Surface2), Text = C(Theme.Text), SubText = C(Theme.SubText), Border = C(Theme.Border),
        Teal = C(Theme.Teal), Sky = C(Theme.Sky), Lime = C(Theme.Lime), Blue = C(Theme.Blue), Orange = C(Theme.Orange),
        Yellow = C(Theme.Yellow), Red = C(Theme.Red), Slate = C(Theme.Slate),
    };

    protected override void Dispose(bool disposing)
    {
        if (disposing) _canvas.Dispose();
        base.Dispose(disposing);
    }
}

/// <summary>Botões das camadas do gabinete 3D (ligam e desligam juntos, cada um com a sua cor).</summary>
public class LayerBar : Control
{
    static readonly Color[] Colors = { Theme.Sky, Theme.Orange, Theme.Teal, Theme.Lime };
    CaseLayer _value = CaseLayer.Fluxo;
    int _hover = -1;
    public event EventHandler? Changed;

    public LayerBar()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Font = Ui.Semi(9f);
        Height = 32;
        Cursor = Cursors.Hand;
        Width = ChassisScene3D.LayerInfo.Sum(l => TextRenderer.MeasureText(l.Name, Font).Width + 40) + 8;
    }

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public CaseLayer Value { get => _value; set { if (_value == value) return; _value = value; Invalidate(); Changed?.Invoke(this, EventArgs.Empty); } }

    Rectangle ItemRect(int i)
    {
        int x = 4;
        for (int k = 0; k < i; k++) x += TextRenderer.MeasureText(ChassisScene3D.LayerInfo[k].Name, Font).Width + 40;
        return new Rectangle(x, 3, TextRenderer.MeasureText(ChassisScene3D.LayerInfo[i].Name, Font).Width + 34, Height - 6);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        int h = -1;
        for (int i = 0; i < ChassisScene3D.LayerInfo.Length; i++) if (ItemRect(i).Contains(e.Location)) h = i;
        if (h != _hover) { _hover = h; Invalidate(); }
    }

    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover = -1; Invalidate(); }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        for (int i = 0; i < ChassisScene3D.LayerInfo.Length; i++)
            if (ItemRect(i).Contains(e.Location)) Value ^= ChassisScene3D.LayerInfo[i].Layer;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Ui.ClearBg(g, this, Theme.Surface);
        Ui.Smooth(g);
        for (int i = 0; i < ChassisScene3D.LayerInfo.Length; i++)
        {
            var (layer, name, _) = ChassisScene3D.LayerInfo[i];
            bool on = (_value & layer) != 0;
            var r = ItemRect(i);
            var col = Colors[i];
            using var path = Ui.Round(new RectangleF(r.X + 0.5f, r.Y + 0.5f, r.Width - 1, r.Height - 1), 6);
            using (var b = new SolidBrush(on ? Theme.Mix(Theme.Surface2, col, 0.22f) : _hover == i ? Theme.Mix(Theme.Surface2, col, 0.08f) : Theme.Surface2)) g.FillPath(b, path);
            using (var pen = new Pen(on ? col : Theme.HudBorder, on ? 1.4f : 1f)) g.DrawPath(pen, path);
            // Caixinha de marcar
            var box = new Rectangle(r.X + 9, r.Y + r.Height / 2 - 6, 12, 12);
            using (var bp = Ui.Round(box, 3))
            {
                if (on) { using var fb = new SolidBrush(col); g.FillPath(fb, bp); }
                using var pp = new Pen(on ? col : Theme.SubText, 1.2f); g.DrawPath(pp, bp);
            }
            if (on)
            {
                using var ck = new Pen(Theme.Surface2, 1.8f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                g.DrawLines(ck, new[] { new PointF(box.X + 2.5f, box.Y + 6), new PointF(box.X + 5, box.Y + 8.8f), new PointF(box.X + 9.5f, box.Y + 3.2f) });
            }
            TextRenderer.DrawText(g, name, Font, new Rectangle(r.X + 26, r.Y, r.Width - 28, r.Height), on ? Theme.Text : Theme.SubText,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPadding);
        }
    }
}

/// <summary>"Pincel" da cena do gabinete no Windows: escala as coordenadas e usa as fontes do tema.</summary>
sealed class GdiHudCanvas : IHudCanvas, IDisposable
{
    Graphics _g = null!;
    float _k = 1, _ox, _oy;
    readonly Dictionary<Rgba, SolidBrush> _brushes = new();
    readonly Dictionary<(HudFont, int), Font> _fonts = new();

    public void Begin(Graphics g, float k, float ox, float oy) { _g = g; _k = k; _ox = ox; _oy = oy; }
    public void End()
    {
        if (_brushes.Count > 1500) { foreach (var b in _brushes.Values) b.Dispose(); _brushes.Clear(); }
        if (_pens.Count > 3000) { foreach (var p in _pens.Values) p.Dispose(); _pens.Clear(); }
    }

    float X(float x) => _ox + x * _k;
    float Y(float y) => _oy + y * _k;
    RectangleF Rc(float x, float y, float w, float h) => new(X(x), Y(y), w * _k, h * _k);
    static Color Col(Rgba c) => Color.FromArgb(c.A, c.R, c.G, c.B);

    SolidBrush Brush(Rgba c)
    {
        if (!_brushes.TryGetValue(c, out var b)) _brushes[c] = b = new SolidBrush(Col(c));
        return b;
    }

    Pen Pen(Rgba c, float width, float[]? dash, float offset = 0)
    {
        var p = new Pen(Col(c), Math.Max(0.6f, width * _k)) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        if (dash != null) { p.DashPattern = dash.Select(v => Math.Max(0.1f, v / width)).ToArray(); p.DashOffset = offset / width; }
        return p;
    }

    public void FillRect(float x, float y, float w, float h, Rgba c) => _g.FillRectangle(Brush(c), Rc(x, y, w, h));

    public void FillRound(float x, float y, float w, float h, float r, Rgba c)
    {
        using var p = Ui.Round(Rc(x, y, w, h), r * _k);
        _g.FillPath(Brush(c), p);
    }

    public void StrokeRound(float x, float y, float w, float h, float r, Rgba c, float width, float[]? dash = null)
    {
        using var p = Ui.Round(Rc(x, y, w, h), r * _k);
        using var pen = Pen(c, width, dash);
        _g.DrawPath(pen, p);
    }

    // Canetas sem tracejado ficam guardadas (o 3D desenha milhares de linhas por quadro)
    readonly Dictionary<(Rgba, int), Pen> _pens = new();

    public void Line(float x1, float y1, float x2, float y2, Rgba c, float width, float[]? dash = null, float dashOffset = 0)
    {
        if (dash == null)
        {
            int key = (int)MathF.Round(width * _k * 4);
            if (!_pens.TryGetValue((c, key), out var cached))
                _pens[(c, key)] = cached = new Pen(Col(c), Math.Max(0.6f, key / 4f)) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            _g.DrawLine(cached, X(x1), Y(y1), X(x2), Y(y2));
            return;
        }
        using var pen = Pen(c, width, dash, dashOffset);
        _g.DrawLine(pen, X(x1), Y(y1), X(x2), Y(y2));
    }

    public void FillCircle(float cx, float cy, float r, Rgba c) => _g.FillEllipse(Brush(c), X(cx - r), Y(cy - r), 2 * r * _k, 2 * r * _k);

    public void StrokeCircle(float cx, float cy, float r, Rgba c, float width, float[]? dash = null)
    {
        using var pen = Pen(c, width, dash);
        _g.DrawEllipse(pen, X(cx - r), Y(cy - r), 2 * r * _k, 2 * r * _k);
    }

    public void FillPolygon(float[] xy, Rgba c)
    {
        var pts = new PointF[xy.Length / 2];
        for (int i = 0; i < pts.Length; i++) pts[i] = new PointF(X(xy[2 * i]), Y(xy[2 * i + 1]));
        _g.FillPolygon(Brush(c), pts);
    }

    public void FillPolygonLinear(float[] xy, float x1, float y1, Rgba c1, float x2, float y2, Rgba c2)
    {
        var pts = new PointF[xy.Length / 2];
        for (int i = 0; i < pts.Length; i++) pts[i] = new PointF(X(xy[2 * i]), Y(xy[2 * i + 1]));
        var p1 = new PointF(X(x1), Y(y1)); var p2 = new PointF(X(x2), Y(y2));
        if (Math.Abs(p1.X - p2.X) + Math.Abs(p1.Y - p2.Y) < 0.5f) { _g.FillPolygon(Brush(Rgba.Mix(c1, c2, 0.5f)), pts); return; }
        using var b = new LinearGradientBrush(p1, p2, Col(c1), Col(c2)) { WrapMode = WrapMode.TileFlipXY };
        _g.FillPolygon(b, pts);
    }

    public void StrokePolyline(float[] xy, Rgba c, float width)
    {
        if (xy.Length < 4) return;
        var pts = new PointF[xy.Length / 2];
        for (int i = 0; i < pts.Length; i++) pts[i] = new PointF(X(xy[2 * i]), Y(xy[2 * i + 1]));
        int key = (int)MathF.Round(width * _k * 4);
        if (!_pens.TryGetValue((c, key), out var pen))
            _pens[(c, key)] = pen = new Pen(Col(c), Math.Max(0.6f, key / 4f)) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        pen.LineJoin = LineJoin.Round;
        _g.DrawLines(pen, pts);
    }

    // Brilho que some até transparente (fumaça, luz do RGB): imagem pronta reaproveitada (muito mais rápido que degradê)
    readonly Dictionary<int, Bitmap> _glows = new();
    static Bitmap MakeGlow(Rgba c)
    {
        const int n = 48;
        var bmp = new Bitmap(n, n, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
            {
                float dx = (x + 0.5f) / n * 2 - 1, dy = (y + 0.5f) / n * 2 - 1, d = MathF.Sqrt(dx * dx + dy * dy);
                int a = (int)(c.A * Math.Clamp(1 - d, 0, 1));
                bmp.SetPixel(x, y, Color.FromArgb(a, c.R, c.G, c.B));
            }
        return bmp;
    }

    public void FillGlow(float cx, float cy, float rx, float ry, Rgba inner, Rgba outer)
    {
        var r = new RectangleF(X(cx - rx), Y(cy - ry), Math.Max(1, 2 * rx * _k), Math.Max(1, 2 * ry * _k));
        if (outer.A == 0 && outer.R == inner.R && outer.G == inner.G && outer.B == inner.B)
        {
            int key = (inner.R >> 3) << 18 | (inner.G >> 3) << 13 | (inner.B >> 3) << 8 | Math.Max(1, inner.A >> 1);
            if (!_glows.TryGetValue(key, out var bmp))
            {
                if (_glows.Count > 900) { foreach (var b0 in _glows.Values) b0.Dispose(); _glows.Clear(); }
                _glows[key] = bmp = MakeGlow(new Rgba((byte)((inner.R >> 3) << 3 | 4), (byte)((inner.G >> 3) << 3 | 4), (byte)((inner.B >> 3) << 3 | 4), (byte)(Math.Max(1, inner.A >> 1) << 1)));
            }
            _g.DrawImage(bmp, r);
            return;
        }
        using var path = new GraphicsPath();
        path.AddEllipse(r);
        using var b = new PathGradientBrush(path) { CenterColor = Col(inner), SurroundColors = new[] { Col(outer) } };
        _g.FillPath(b, path);
    }

    Font FontFor(HudFont f, float size)
    {
        // Unidades da cena ≈ pixels; a fonte do Windows é em pontos (96 DPI: 1 pt = 4/3 px)
        int key = (int)Math.Round(size * _k * 0.75f * 4);
        if (!_fonts.TryGetValue((f, key), out var font))
        {
            float pt = Math.Max(5, key / 4f);
            font = f switch
            {
                HudFont.Title => Ui.Hud(pt),
                HudFont.MonoBold => Ui.Mono(pt),
                HudFont.Mono => Ui.Mono(pt, false),
                _ => Ui.F(pt),
            };
            _fonts[(f, key)] = font;
        }
        return font;
    }

    public void Text(string s, float x, float y, float w, float h, Rgba c, float size, HudFont font, int align = -1, bool wrap = false)
    {
        var flags = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix
            | (align < 0 ? TextFormatFlags.Left : align == 0 ? TextFormatFlags.HorizontalCenter : TextFormatFlags.Right)
            | (wrap ? TextFormatFlags.WordBreak | TextFormatFlags.Top : TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);
        var r = Rectangle.Round(Rc(x, y, w, h));
        // O GDI não desenha texto transparente: mistura com o fundo do cartão
        var color = c.A >= 250 ? Col(c with { A = 255 }) : Theme.Mix(Theme.Surface2, Col(c with { A = 255 }), c.A / 255f);
        TextRenderer.DrawText(_g, s, FontFor(font, size), r, color, flags);
    }

    public void Dispose()
    {
        foreach (var b in _brushes.Values) b.Dispose();
        foreach (var f in _fonts.Values) f.Dispose();
        foreach (var p in _pens.Values) p.Dispose();
        foreach (var g in _glows.Values) g.Dispose();
        _brushes.Clear(); _fonts.Clear(); _pens.Clear(); _glows.Clear();
    }
}

/// <summary>
/// Barras "carga vs dissipação": rotação/% de cada ventoinha e temperatura da CPU e da GPU (só leituras reais).
/// </summary>
public class LoadBars : Control
{
    readonly List<(string label, string value, float frac, Color color)> _rows = new();
    readonly List<Smooth> _shown = new();
    Func<float, bool>? _anim;
    const int RowH = 36;

    public LoadBars()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Size = new Size(300, 180);
    }

    public int RowCount => _rows.Count;
    public int PreferredHeight => Math.Max(1, _rows.Count) * RowH + 4;

    public void Update(HardwareSnapshot snap, HardwareService hw, AppConfig cfg)
    {
        _rows.Clear();
        foreach (var f in hw.Fans)
        {
            if (f.Index >= snap.Fans.Length || !f.Info.Visible) continue;
            var r = snap.Fans[f.Index];
            float? pct = r.Applied ?? r.ControlPercent;
            string mode = r.Applied != null ? "controlada" : "BIOS";
            string val = (r.Rpm is float rpm ? $"{rpm:0} RPM" : "— RPM") + (pct is float p ? $" · {p:0}%" : "");
            _rows.Add(($"{f.Info.Name} ({mode})", val, pct is float pp ? pp / 100f : 0, f.IsGpu ? Theme.Gpu : Theme.FanColor(f.Index)));
        }
        string cpu = hw.CpuTemp?.Hardware.Name ?? "CPU", gpu = hw.GpuTemp?.Hardware.Name ?? "GPU";
        foreach (var pre in new[] { "AMD ", "NVIDIA GeForce ", "NVIDIA " })
        {
            if (cpu.StartsWith(pre)) cpu = cpu[pre.Length..];
            if (gpu.StartsWith(pre)) gpu = gpu[pre.Length..];
        }
        _rows.Add(($"Carga térmica CPU ({cpu})", snap.Cpu is float c ? $"{c:0}°C" : "—", snap.Cpu is float c2 ? Math.Clamp((c2 - 20) / 80f, 0, 1) : 0, Theme.Cpu));
        _rows.Add(($"Carga térmica GPU ({gpu})", snap.Gpu is float g ? $"{g:0}°C" : "—", snap.Gpu is float g2 ? Math.Clamp((g2 - 20) / 80f, 0, 1) : 0, Theme.Orange));
        // As barras deslizam até o valor novo
        while (_shown.Count < _rows.Count) _shown.Add(new Smooth { Tau = .3f, Eps = .002f });
        if (_shown.Count > _rows.Count) _shown.RemoveRange(_rows.Count, _shown.Count - _rows.Count);
        bool anim = false;
        for (int i = 0; i < _rows.Count; i++) anim |= _shown[i].Set(_rows[i].frac);
        if (anim) Anim.Run(_anim ??= dt =>
        {
            bool more = false;
            foreach (var sm in _shown) more |= sm.Step(dt);
            if (Anim.OnScreen(this)) Invalidate();
            return more && !IsDisposed;
        });
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Ui.ClearBg(g, this, Theme.Surface);
        Ui.Smooth(g);
        if (Width < 60) return;
        using var lf = Ui.Semi(8.5f);
        using var vf = Ui.Mono(8f);
        for (int i = 0; i < _rows.Count; i++)
        {
            var (label, value, frac, color) = _rows[i];
            if (i < _shown.Count && _shown[i].HasValue) frac = _shown[i].Current;
            int y = i * RowH;
            var vs = TextRenderer.MeasureText(value, vf);
            TextRenderer.DrawText(g, value, vf, new Point(Width - vs.Width, y + 2), color, TextFormatFlags.NoPadding);
            TextRenderer.DrawText(g, label, lf, new Rectangle(0, y + 1, Math.Max(10, Width - vs.Width - 10), 18), Theme.Text, TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
            var track = new RectangleF(0, y + 21, Width - 1, 5);
            using (var tp = Ui.Round(track, 2.5f)) using (var tb = new SolidBrush(Theme.Grid)) g.FillPath(tb, tp);
            if (frac > 0.005f)
            {
                var fill = new RectangleF(0, y + 21, Math.Max(5, (Width - 1) * Math.Clamp(frac, 0, 1)), 5);
                using var fp = Ui.Round(fill, 2.5f);
                using var fb = new SolidBrush(color);
                g.FillPath(fb, fp);
            }
        }
    }
}
