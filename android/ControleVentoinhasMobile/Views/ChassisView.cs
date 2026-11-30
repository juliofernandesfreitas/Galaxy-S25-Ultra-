using ControleVentoinhas;
using ControleVentoinhasMobile.Services;
using Font = Microsoft.Maui.Graphics.Font;

namespace ControleVentoinhasMobile.Views;

/// <summary>
/// "Fluxo térmico do gabinete" com 4 variações (fluxo de ar, mapa térmico, pressão e CFM).
/// O desenho é o mesmo do programa do PC (ChassisScene.cs, compartilhado); aqui só entram as leituras
/// e o "pincel" do MAUI. Desenhado num espaço de 360 de largura e escalado para a largura da tela.
/// </summary>
public sealed class ChassisView : GraphicsView, IDrawable
{
    const float H = 380;
    readonly ChassisScene _scene = new();
    readonly ChassisData _data = new();
    readonly MauiHudCanvas _canvas = new();
    IDispatcherTimer? _timer;

    internal static readonly ScenePalette Palette = new()
    {
        Dark = true,
        Surface = C(Ui.Surface), Surface2 = C(Ui.Surface2), Text = C(Ui.Text), SubText = C(Ui.SubText), Border = C(Ui.Border),
        Teal = C(Ui.Teal), Sky = C(Ui.Accent), Lime = C(Ui.Good), Blue = C(Ui.Blue), Orange = C(Ui.Orange),
        Yellow = C(Ui.Warn), Red = C(Ui.Danger), Slate = C(Ui.Slate),
    };

    static Rgba C(Color c) => new((byte)(c.Red * 255), (byte)(c.Green * 255), (byte)(c.Blue * 255), (byte)(c.Alpha * 255));

    public ChassisView()
    {
        Drawable = this;
        BackgroundColor = Colors.Transparent;
        HeightRequest = H;
        _scene.View = Math.Clamp(Preferences.Default.Get("chassisView", 0), 0, ChassisScene.ViewNames.Length - 1);
        SizeChanged += (_, _) => { if (Width > 0 && Math.Abs(HeightRequest - Width * H / ChassisScene.W) > 1) HeightRequest = Width * H / ChassisScene.W; };
        Loaded += (_, _) => Start();
        Unloaded += (_, _) => Stop();
    }

    /// <summary>0 fluxo de ar, 1 mapa térmico, 2 pressão, 3 CFM (fica guardado).</summary>
    public int View
    {
        get => _scene.View;
        set
        {
            _scene.View = Math.Clamp(value, 0, ChassisScene.ViewNames.Length - 1);
            Preferences.Default.Set("chassisView", _scene.View);
            Invalidate();
        }
    }

    public void Start()
    {
        if (_timer != null) return;
        _timer = Dispatcher.CreateTimer();
        _timer.Interval = TimeSpan.FromMilliseconds(33);
        var last = DateTime.UtcNow;
        _timer.Tick += (_, _) =>
        {
            var now = DateTime.UtcNow;
            _scene.Step((float)Math.Min(0.1, (now - last).TotalSeconds));
            last = now;
            Invalidate();
        };
        _timer.Start();
    }

    public void Stop() { _timer?.Stop(); _timer = null; }

    public void Update(StatusDto s)
    {
        Fill(_data, s);
        if (_timer == null) Invalidate();
    }

    /// <summary>Passa as leituras do PC para os dados do desenho (2D e 3D usam os mesmos).</summary>
    internal static void Fill(ChassisData d, StatusDto s)
    {
        var hw = s.Hardware;
        d.CpuName = Shorten(hw?.Cpu) ?? "Processador";
        d.GpuName = Shorten(hw?.Gpu) ?? "Placa de vídeo";
        d.CpuT = s.Temp("virtual:cpu")?.Value;
        d.GpuT = s.Temp("virtual:gpu")?.Value;
        d.CpuW = s.Perf?.CpuPowerW;
        d.GpuW = s.Perf?.GpuPowerW;
        d.HasGpu = s.Temp("virtual:gpu") != null || s.Fans.Any(f => f.IsGpu);

        var roles = s.Fans.Select(f => (f, role: FanRoles.Of(f))).ToList();
        d.CpuRpm = roles.FirstOrDefault(x => x.role == "cpu").f?.Rpm;
        d.GpuRpm = roles.FirstOrDefault(x => x.role == "gpu").f?.Rpm;
        var disk = s.Disks.FirstOrDefault(x => x.Temp != null);
        d.SsdT = disk?.Temp;
        d.SsdName = disk?.Name ?? "";
        d.Air = AirflowModel.Compute(s.Case ?? CaseSetup.Default(),
            roles.Select(x => (x.f.Name, x.f.Rpm, x.role is "cpu" or "gpu")), d.CpuW, d.GpuW);
    }

    static string? Shorten(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        foreach (var p in new[] { "AMD ", "Intel(R) ", "Intel ", "NVIDIA GeForce ", "NVIDIA ", "AMD Radeon ", "Core(TM) ", "(R)", "(TM)" })
            name = name.Replace(p, "", StringComparison.OrdinalIgnoreCase);
        name = name.Replace(" Processor", "").Replace(" 8-Core", "").Replace(" 6-Core", "").Trim();
        return name.Length > 22 ? name[..22] : name;
    }

    public void Draw(ICanvas canvas, RectF r)
    {
        float scale = r.Width / ChassisScene.W;
        if (H * scale > r.Height && r.Height > 0) scale = r.Height / H;
        canvas.SaveState();
        canvas.Translate(r.Left + (r.Width - ChassisScene.W * scale) / 2, r.Top);
        canvas.Scale(scale, scale);
        _canvas.Canvas = canvas;
        _scene.Draw(_canvas, H, _data, Palette);
        canvas.RestoreState();
    }
}

/// <summary>"Pincel" da cena do gabinete no celular (Microsoft.Maui.Graphics).</summary>
sealed class MauiHudCanvas : IHudCanvas
{
    public ICanvas Canvas = null!;
    static readonly Font Mono = new("monospace"), MonoBold = new("monospace", 700);

    static Color Col(Rgba c) => Color.FromRgba(c.R, c.G, c.B, c.A);

    void Stroke(Rgba c, float width, float[]? dash, float offset = 0)
    {
        Canvas.StrokeColor = Col(c);
        Canvas.StrokeSize = width;
        Canvas.StrokeLineCap = LineCap.Round;
        Canvas.StrokeDashPattern = dash?.Select(v => v / Math.Max(0.1f, width)).ToArray();
        Canvas.StrokeDashOffset = dash != null ? offset / Math.Max(0.1f, width) : 0;
    }

    public void FillRect(float x, float y, float w, float h, Rgba c) { Canvas.FillColor = Col(c); Canvas.FillRectangle(x, y, w, h); }
    public void FillRound(float x, float y, float w, float h, float r, Rgba c) { Canvas.FillColor = Col(c); Canvas.FillRoundedRectangle(x, y, w, h, r); }

    public void StrokeRound(float x, float y, float w, float h, float r, Rgba c, float width, float[]? dash = null)
    {
        Stroke(c, width, dash);
        Canvas.DrawRoundedRectangle(x, y, w, h, r);
        Canvas.StrokeDashPattern = null;
    }

    public void Line(float x1, float y1, float x2, float y2, Rgba c, float width, float[]? dash = null, float dashOffset = 0)
    {
        Stroke(c, width, dash, dashOffset);
        Canvas.DrawLine(x1, y1, x2, y2);
        Canvas.StrokeDashPattern = null;
    }

    public void FillCircle(float cx, float cy, float r, Rgba c) { Canvas.FillColor = Col(c); Canvas.FillCircle(cx, cy, r); }

    public void StrokeCircle(float cx, float cy, float r, Rgba c, float width, float[]? dash = null)
    {
        Stroke(c, width, dash);
        Canvas.DrawCircle(cx, cy, r);
        Canvas.StrokeDashPattern = null;
    }

    public void FillPolygon(float[] xy, Rgba c)
    {
        var p = new PathF();
        p.MoveTo(xy[0], xy[1]);
        for (int i = 2; i + 1 < xy.Length; i += 2) p.LineTo(xy[i], xy[i + 1]);
        p.Close();
        Canvas.FillColor = Col(c);
        Canvas.FillPath(p);
    }

    public void FillPolygonLinear(float[] xy, float x1, float y1, Rgba c1, float x2, float y2, Rgba c2)
    {
        var p = new PathF();
        p.MoveTo(xy[0], xy[1]);
        float minX = xy[0], maxX = xy[0], minY = xy[1], maxY = xy[1];
        for (int i = 2; i + 1 < xy.Length; i += 2)
        {
            p.LineTo(xy[i], xy[i + 1]);
            minX = Math.Min(minX, xy[i]); maxX = Math.Max(maxX, xy[i]); minY = Math.Min(minY, xy[i + 1]); maxY = Math.Max(maxY, xy[i + 1]);
        }
        p.Close();
        float w = Math.Max(1, maxX - minX), h = Math.Max(1, maxY - minY);
        // Pontos do degradê relativos à caixa do polígono (0 a 1)
        var paint = new LinearGradientPaint
        {
            StartColor = Col(c1), EndColor = Col(c2),
            StartPoint = new Point((x1 - minX) / w, (y1 - minY) / h),
            EndPoint = new Point((x2 - minX) / w, (y2 - minY) / h),
        };
        Canvas.SetFillPaint(paint, new RectF(minX, minY, w, h));
        Canvas.FillPath(p);
    }

    public void StrokePolyline(float[] xy, Rgba c, float width)
    {
        if (xy.Length < 4) return;
        var path = new PathF(xy[0], xy[1]);
        for (int i = 2; i + 1 < xy.Length; i += 2) path.LineTo(xy[i], xy[i + 1]);
        Stroke(c, width, null);
        Canvas.StrokeLineJoin = LineJoin.Round;
        Canvas.DrawPath(path);
    }

    public void FillGlow(float cx, float cy, float rx, float ry, Rgba inner, Rgba outer)
    {
        var paint = new RadialGradientPaint { StartColor = Col(inner), EndColor = Col(outer), Center = new Point(0.5, 0.5), Radius = 0.5 };
        var r = new RectF(cx - rx, cy - ry, Math.Max(1, 2 * rx), Math.Max(1, 2 * ry));
        Canvas.SetFillPaint(paint, r);
        Canvas.FillEllipse(r);
    }

    public void Text(string s, float x, float y, float w, float h, Rgba c, float size, HudFont font, int align = -1, bool wrap = false)
    {
        Canvas.Font = font switch
        {
            HudFont.Title => Font.DefaultBold,
            HudFont.MonoBold => MonoBold,
            HudFont.Mono => Mono,
            _ => Font.Default,
        };
        Canvas.FontSize = size;
        Canvas.FontColor = Col(c);
        var ha = align < 0 ? HorizontalAlignment.Left : align == 0 ? HorizontalAlignment.Center : HorizontalAlignment.Right;
        if (!wrap)
        {
            // Uma linha só: corta com "…" se não couber (o MAUI quebraria a linha)
            float max = w / (size * (font is HudFont.Mono or HudFont.MonoBold ? 0.6f : 0.52f));
            if (s.Length > max && max > 3) s = s[..Math.Max(1, (int)max - 1)] + "…";
            float hh = Math.Max(h, size * 1.5f);
            Canvas.DrawString(s, x, y + (h - hh) / 2, w, hh, ha, VerticalAlignment.Center, TextFlow.OverflowBounds);
        }
        else Canvas.DrawString(s, x, y, w, h + size, ha, VerticalAlignment.Top, TextFlow.OverflowBounds);
    }
}

/// <summary>Papel de cada ventoinha no gabinete: do servidor (v3.5) ou deduzido pelo nome.</summary>
public static class FanRoles
{
    public static string Of(FanDto f)
    {
        if (!string.IsNullOrEmpty(f.Role)) return f.Role!;
        if (f.IsGpu) return "gpu";
        string n = f.Name.ToLowerInvariant();
        if (n.Contains("cpu") || n.Contains("pump") || n.Contains("bomba") || n.Contains("aio")) return "cpu";
        if (n.Contains("gpu") || n.Contains("vga")) return "gpu";
        if (n.Contains("tras") || n.Contains("rear") || n.Contains("topo") || n.Contains("top") || n.Contains("exa") || n.Contains("exhaust")) return "exhaust";
        if (n.Contains("frent") || n.Contains("front") || n.Contains("admis") || n.Contains("intake") || n.Contains("baixo") || n.Contains("bottom")) return "intake";
        return "intake";
    }

    public static Color ColorOf(FanDto f) => Of(f) switch
    {
        "cpu" => Ui.Accent,
        "gpu" => Ui.Orange,
        "exhaust" => Ui.Yellow,
        _ => Ui.Good,
    };
}
