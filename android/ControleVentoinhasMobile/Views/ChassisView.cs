using ControleVentoinhasMobile.Services;
using Font = Microsoft.Maui.Graphics.Font;

namespace ControleVentoinhasMobile.Views;

/// <summary>
/// "Fluxo térmico do gabinete" (o ChassisView do PC, em pé): ventoinhas de admissão à esquerda,
/// exaustão à direita, CPU e GPU no meio, ar tracejado andando e ventoinhas girando conforme o RPM.
/// Desenhado num espaço de 352×320 e escalado para a largura da tela.
/// </summary>
public sealed class ChassisView : GraphicsView, IDrawable
{
    const float W = 352, H = 320;
    IDispatcherTimer? _timer;
    float _t; // segundos desde o início (animação)
    float[] _intakeAngles = new float[3], _exhaustAngles = new float[3];

    // Dados
    string _cpuName = "Processador", _gpuName = "Placa de vídeo", _ssdText = "";
    float? _cpuTemp, _gpuTemp, _gpuLoad, _cpuRpm, _gpuRpm;
    List<float?> _intake = new(), _exhaust = new();
    bool _hasGpu = true;

    public ChassisView()
    {
        Drawable = this;
        BackgroundColor = Colors.Transparent;
        HeightRequest = H;
        SizeChanged += (_, _) => { if (Width > 0 && Math.Abs(HeightRequest - Width * H / W) > 1) HeightRequest = Width * H / W; };
        Loaded += (_, _) => Start();
        Unloaded += (_, _) => Stop();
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
            float dt = (float)Math.Min(0.1, (now - last).TotalSeconds);
            last = now;
            _t += dt;
            Spin(_intakeAngles, _intake, dt);
            Spin(_exhaustAngles, _exhaust, dt);
            Invalidate();
        };
        _timer.Start();
    }

    public void Stop() { _timer?.Stop(); _timer = null; }

    static void Spin(float[] angles, List<float?> rpms, float dt)
    {
        for (int i = 0; i < angles.Length; i++)
        {
            float rpm = i < rpms.Count ? rpms[i] ?? 0 : 0;
            // Visual: 1000 RPM ≈ 1,2 volta/s (girar de verdade seria só um borrão)
            angles[i] = (angles[i] + rpm / 1000f * 1.2f * 360f * dt) % 360f;
        }
    }

    public void Update(StatusDto s)
    {
        var hw = s.Hardware;
        _cpuName = Shorten(hw?.Cpu) ?? "Processador";
        _gpuName = Shorten(hw?.Gpu) ?? "Placa de vídeo";
        _cpuTemp = s.Temp("virtual:cpu")?.Value;
        _gpuTemp = s.Temp("virtual:gpu")?.Value;
        _gpuLoad = s.Perf?.GpuLoad;
        _hasGpu = s.Temp("virtual:gpu") != null || s.Fans.Any(f => f.IsGpu);

        var roles = s.Fans.Select(f => (f, role: FanRoles.Of(f))).ToList();
        _cpuRpm = roles.FirstOrDefault(x => x.role == "cpu").f?.Rpm;
        _gpuRpm = roles.FirstOrDefault(x => x.role == "gpu").f?.Rpm;
        _intake = roles.Where(x => x.role is "intake" or "other").Select(x => x.f.Rpm).Take(3).ToList();
        _exhaust = roles.Where(x => x.role == "exhaust").Select(x => x.f.Rpm).Take(3).ToList();
        var disk = s.Disks.FirstOrDefault();
        _ssdText = disk is { Temp: { } dt } ? $"SSD · {dt:0}°C" : "";
        if (_timer == null) Invalidate();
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
        float scale = Math.Min(r.Width / W, r.Height / H);
        canvas.SaveState();
        canvas.Translate(r.Left + (r.Width - W * scale) / 2, r.Top);
        canvas.Scale(scale, scale);

        var box = new RectF(22, 6, W - 44, H - 12);
        // Gabinete
        canvas.FillColor = Ui.Teal.WithAlpha(0.06f);
        canvas.FillRoundedRectangle(box, 14);
        canvas.StrokeColor = Ui.Teal.WithAlpha(0.47f);
        canvas.StrokeSize = 1.4f;
        canvas.DrawRoundedRectangle(box, 14);

        const float bw = 20;
        float inX = box.Left + 10, outX = box.Right - 10 - bw, by = box.Top + 14, bh = box.Height - 28;
        Bar(canvas, inX, by, bw, bh, Ui.Accent);
        Bar(canvas, outX, by, bw, bh, Ui.Good);

        int nIn = Math.Max(1, _intake.Count), nOut = Math.Max(1, _exhaust.Count);
        var inFans = Enumerable.Range(0, nIn).Select(i => by + bh * (nIn == 1 ? 0.5f : 0.22f + 0.56f * i / (nIn - 1))).ToArray();
        var outFans = Enumerable.Range(0, nOut).Select(i => by + bh * (nOut == 1 ? 0.3f : 0.22f + 0.4f * i / (nOut - 1))).ToArray();
        for (int i = 0; i < inFans.Length; i++) Fan(canvas, inX + bw / 2, inFans[i], bw / 2 - 1.5f, Ui.Accent, _intakeAngles[i % 3], _intake.Count > 0);
        for (int i = 0; i < outFans.Length; i++) Fan(canvas, outX + bw / 2, outFans[i], bw / 2 - 1.5f, Ui.Good, _exhaustAngles[i % 3], _exhaust.Count > 0);

        // Textos laterais (girados)
        canvas.Font = new Font("monospace");
        canvas.FontSize = 10;
        VerticalText(canvas, box.Left - 9, box.Top + box.Height / 2, Ui.Accent,
            _intake.Count == 0 ? "ADMISSÃO" : $"ADMISSÃO · {_intake.Count} × {Avg(_intake):0} RPM");
        VerticalText(canvas, box.Right + 9, box.Top + box.Height / 2, Ui.Good,
            _exhaust.Count == 0 ? "EXAUSTÃO" : $"EXAUSTÃO · {Avg(_exhaust):0} RPM");

        // Peças
        float L = inX + bw + 12, R = outX - 12, iw = R - L;
        float cw = Math.Min(iw * 0.78f, 210), gw = Math.Min(iw * 0.92f, 250);
        var cpu = new RectF(L + iw / 2 - cw / 2, box.Top + box.Height * 0.08f, cw, 62);
        var gpu = new RectF(L + iw / 2 - gw / 2, box.Top + box.Height * 0.45f, gw, 62);
        var ssd = new RectF(L + iw / 2 - 70, box.Bottom - 36, 140, 24);
        float cy = cpu.Center.Y, gy = gpu.Center.Y, ey = outFans[0];

        Flow(canvas, inX + bw + 2, inFans[0], cpu.Left - 2, cy, Ui.Accent, 1f);
        if (_hasGpu)
        {
            Flow(canvas, inX + bw + 2, inFans[Math.Min(1, inFans.Length - 1)], gpu.Left - 2, gy - 10, Ui.Accent, 1f);
            Flow(canvas, inX + bw + 2, inFans[^1], gpu.Left - 2, gy + 12, Ui.Accent, 0.7f);
            Flow(canvas, gpu.Right + 2, gy, outX - 2, ey + 8, Ui.Orange, 1.3f);
            // Calor subindo da GPU para a CPU
            Flow(canvas, gpu.Center.X, gpu.Top - 2, gpu.Center.X, cpu.Bottom + 2, Ui.Orange.WithAlpha(0.55f), 0.6f, straight: true);
        }
        Flow(canvas, cpu.Right + 2, cy, outX - 2, ey - 4, Ui.Blue, 1f);

        Chip(canvas, cpu, Ui.Accent, _cpuName,
            _cpuRpm is { } cr ? $"{cr:0} RPM" : "", $"{Ui.Temp(_cpuTemp)}°C");
        if (_hasGpu)
            Chip(canvas, gpu, Ui.Orange, _gpuName,
                _gpuRpm is { } gr ? $"{gr:0} RPM" : "", $"{Ui.Temp(_gpuTemp)}°C" + (_gpuLoad is { } gl ? $" · {gl:0}% uso" : ""));
        if (_ssdText.Length > 0)
        {
            canvas.FillColor = Ui.Blue.WithAlpha(0.1f);
            canvas.FillRoundedRectangle(ssd, 6);
            canvas.StrokeColor = Ui.Blue.WithAlpha(0.8f);
            canvas.StrokeSize = 1.2f;
            canvas.DrawRoundedRectangle(ssd, 6);
            canvas.FontColor = Ui.Blue;
            canvas.Font = new Font("monospace");
            canvas.FontSize = 11.5f;
            canvas.DrawString(_ssdText, ssd, HorizontalAlignment.Center, VerticalAlignment.Center);
        }
        canvas.RestoreState();
    }

    static float Avg(List<float?> v) => v.Where(x => x != null).Select(x => x!.Value).DefaultIfEmpty(0).Average();

    static void Bar(ICanvas c, float x, float y, float w, float h, Color color)
    {
        c.FillColor = color.WithAlpha(0.12f);
        c.FillRoundedRectangle(x, y, w, h, w / 2);
        c.StrokeColor = color.WithAlpha(0.8f);
        c.StrokeSize = 1.6f;
        c.DrawRoundedRectangle(x, y, w, h, w / 2);
    }

    static void Fan(ICanvas c, float cx, float cy, float r, Color color, float angle, bool on)
    {
        c.StrokeColor = color.WithAlpha(0.7f);
        c.StrokeSize = 1;
        c.StrokeDashPattern = new float[] { 1.5f, 2.5f };
        c.DrawCircle(cx, cy, r);
        c.StrokeDashPattern = null;
        c.FillColor = color.WithAlpha(on ? 0.85f : 0.35f);
        for (int k = 0; k < 3; k++)
        {
            double a = (angle + k * 120) * Math.PI / 180;
            var p = new PathF();
            p.MoveTo(cx, cy);
            float bx = cx + (float)Math.Cos(a) * r * 0.85f, byy = cy + (float)Math.Sin(a) * r * 0.85f;
            double a2 = a + 0.6;
            float px = cx + (float)Math.Cos(a2) * r * 0.75f, py = cy + (float)Math.Sin(a2) * r * 0.75f;
            p.QuadTo(px, py, bx, byy);
            p.QuadTo(cx + (float)Math.Cos(a - 0.2) * r * 0.4f, cy + (float)Math.Sin(a - 0.2) * r * 0.4f, cx, cy);
            p.Close();
            c.FillPath(p);
        }
        c.FillColor = Ui.Surface2;
        c.FillCircle(cx, cy, r * 0.18f);
        c.StrokeColor = color;
        c.DrawCircle(cx, cy, r * 0.18f);
    }

    void Flow(ICanvas c, float x1, float y1, float x2, float y2, Color color, float speed, bool straight = false)
    {
        var p = new PathF();
        p.MoveTo(x1, y1);
        if (straight) p.LineTo(x2, y2);
        else
        {
            float mx = (x1 + x2) / 2;
            p.CurveTo(mx, y1, mx, y2, x2, y2);
        }
        c.StrokeColor = color;
        c.StrokeSize = 2.2f;
        c.StrokeLineCap = LineCap.Round;
        c.StrokeDashPattern = new float[] { 3, 6 };
        // Tracejado andando (~0,7 s por ciclo, como na maquete)
        c.StrokeDashOffset = -(_t * speed / 0.7f * 9f) % 9f;
        c.DrawPath(p);
        c.StrokeDashPattern = null;
        c.StrokeDashOffset = 0;
    }

    void Chip(ICanvas c, RectF rc, Color color, string title, string l1, string l2)
    {
        // Brilho pulsando de leve
        float glow = 0.15f + 0.1f * (float)Math.Sin(_t * 2.2);
        c.FillColor = color.WithAlpha(0.14f);
        c.FillRoundedRectangle(rc, 8);
        c.StrokeColor = color.WithAlpha(glow);
        c.StrokeSize = 5;
        c.DrawRoundedRectangle(rc, 8);
        c.StrokeColor = color;
        c.StrokeSize = 1.6f;
        c.DrawRoundedRectangle(rc, 8);

        c.Font = Font.DefaultBold;
        c.FontSize = 15;
        c.FontColor = Ui.Text;
        c.DrawString(title, rc.Left, rc.Top + 6, rc.Width, 18, HorizontalAlignment.Center, VerticalAlignment.Center);
        c.Font = new Font("monospace");
        c.FontSize = 12;
        c.FontColor = color;
        if (l1.Length > 0) c.DrawString(l1, rc.Left, rc.Top + 25, rc.Width, 15, HorizontalAlignment.Center, VerticalAlignment.Center);
        c.FontSize = 11.5f;
        c.FontColor = Ui.SubText;
        c.DrawString(l2, rc.Left, rc.Top + (l1.Length > 0 ? 41 : 30), rc.Width, 15, HorizontalAlignment.Center, VerticalAlignment.Center);
    }

    static void VerticalText(ICanvas c, float x, float y, Color color, string text)
    {
        c.SaveState();
        c.Translate(x, y);
        c.Rotate(-90);
        c.FontColor = color;
        c.DrawString(text, -150, -7, 300, 14, HorizontalAlignment.Center, VerticalAlignment.Center);
        c.RestoreState();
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
