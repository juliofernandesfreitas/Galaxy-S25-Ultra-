using System.Drawing.Drawing2D;
using LibreHardwareMonitor.Hardware;

namespace ControleVentoinhas;

/// <summary>
/// Desenho do gabinete com o caminho do ar (tema CyberHUD). Só mostra leituras reais:
/// temperatura da CPU e da GPU, rotação de cada ventoinha e a temperatura do SSD quando ela é lida.
/// Não controla nada.
/// </summary>
public class ChassisView : Control
{
    float? _cpuT, _gpuT, _cpuRpm, _gpuRpm, _exRpm, _driveT;
    string _cpuName = "CPU", _gpuName = "GPU", _driveName = "";
    readonly List<(string name, float? rpm, Color color, bool gpu)> _fans = new();
    float _phase;
    Func<float, bool>? _anim;
    float _frameAcc;

    public ChassisView()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Size = new Size(300, 300);
    }

    static string Short(string? name, string fallback)
    {
        if (string.IsNullOrWhiteSpace(name)) return fallback;
        foreach (var p in new[] { "AMD ", "Intel(R) Core(TM) ", "Intel ", "NVIDIA GeForce ", "NVIDIA ", "AMD Radeon " })
            if (name.StartsWith(p, StringComparison.OrdinalIgnoreCase)) name = name[p.Length..];
        return name.Trim();
    }

    /// <summary>Atualiza com a leitura mais recente (thread da interface).</summary>
    public void Update(HardwareSnapshot snap, HardwareService hw, AppConfig cfg)
    {
        _cpuT = snap.Cpu; _gpuT = snap.Gpu;
        _cpuName = Short(hw.CpuTemp?.Hardware.Name, "CPU");
        _gpuName = Short(hw.GpuTemp?.Hardware.Name, "GPU");
        _fans.Clear();
        _cpuRpm = _gpuRpm = _exRpm = null;
        foreach (var f in hw.Fans)
        {
            if (f.Index >= snap.Fans.Length) continue;
            var r = snap.Fans[f.Index];
            if (!f.Info.Visible && f.RpmSensor == null) continue;
            var color = f.IsGpu ? Theme.Gpu : Theme.FanColor(f.Index);
            _fans.Add((f.Info.Name, r.Rpm, color, f.IsGpu));
            if (f.IsGpu) { _gpuRpm ??= r.Rpm; continue; }
            bool isCpu = f.Info.Name.Contains("CPU", StringComparison.OrdinalIgnoreCase) || f.ControlSensor.Name.Contains("CPU", StringComparison.OrdinalIgnoreCase);
            if (isCpu) _cpuRpm ??= r.Rpm;
            else if (f.RpmSensor != null && (_exRpm == null || (_exRpm < 1 && r.Rpm >= 1))) _exRpm = r.Rpm;   // prefere uma que esteja girando
        }
        _driveT = null; _driveName = "";
        foreach (var t in hw.Temps)
        {
            if (t.Sensor?.Hardware.HardwareType != HardwareType.Storage || t.IsLimit || cfg.SensorHidden(t.Id)) continue;
            if (_driveName == "") _driveName = Short(t.Sensor.Hardware.Name, "SSD");
            if (snap.Temps.TryGetValue(t.Id, out var v) && v is float dv && dv > 0 && (_driveT == null || dv > _driveT)) { _driveT = dv; _driveName = Short(t.Sensor.Hardware.Name, "SSD"); }
        }
        // O ar "corre" continuamente (redesenha ~30 vezes por segundo enquanto está na tela)
        Anim.Run(_anim ??= dt =>
        {
            if (!Anim.OnScreen(this)) return false;
            _phase = (_phase + dt * 14f) % 6000;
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
        // Ventoinhas paradas ou sem nada ligado (0 RPM) viram uma linha só na legenda
        var spinning = new List<(string name, float? rpm, Color color, bool gpu)>();
        var idle = new List<string>();
        foreach (var f in _fans)
            if (f.gpu || f.rpm is float rv && rv >= 1) spinning.Add(f); else idle.Add(f.name);
        int legendRows = (spinning.Count + 1) / 2 + (idle.Count > 0 ? 1 : 0);
        float legendH = legendRows * 18 + 10;
        var box = new RectangleF(0.5f, 0.5f, Width - 1.5f, Math.Max(120, Height - legendH - 4));

        // Fundo do "gabinete"
        using (var bp = Ui.Round(box, 10))
        {
            using (var bb = new SolidBrush(Theme.Surface2)) g.FillPath(bb, bp);
            using (var pen = new Pen(Theme.HudBorder)) g.DrawPath(pen, bp);
        }
        var cas = RectangleF.Inflate(box, -26, -16);
        cas.Height -= 30;
        // Cartão maior: as peças crescem junto (até 1,7×), não só o espaço em volta
        float k = Math.Clamp(Math.Min(cas.Width / 440f, cas.Height / 380f), 1f, 1.35f);
        using (var cp = Ui.Round(cas, 14))
        {
            using (var cb = new LinearGradientBrush(cas, Theme.Mix(Theme.Surface2, Theme.Teal, .10f), Theme.Mix(Theme.Surface2, Theme.Teal, .03f), 90f)) g.FillPath(cb, cp);
            using (var pen = new Pen(Theme.Alpha(Theme.Teal, 120), 1.4f)) g.DrawPath(pen, cp);
        }

        // Colunas de entrada (esquerda) e saída (direita) de ar
        float bw = 18 * Math.Min(k, 1.4f);
        var inBar = new RectangleF(cas.X + 10, cas.Y + 14, bw, cas.Height - 28);
        var outBar = new RectangleF(cas.Right - 10 - bw, cas.Y + 14, bw, cas.Height - 28);
        DrawBar(g, inBar, Theme.Sky, 2);
        DrawBar(g, outBar, Theme.Lime, 1);
        using (var vf = Ui.Mono(7f))
        {
            DrawVertical(g, "ADMISSÃO", vf, Theme.Sky, new PointF(box.X + 13, inBar.Y + inBar.Height / 2));
            DrawVertical(g, "EXAUSTÃO" + (_exRpm is float ex ? $" · {ex:0} RPM" : ""), vf, Theme.Lime, new PointF(box.Right - 13, outBar.Y + outBar.Height / 2));
        }

        // Caixas da CPU e da GPU
        float innerL = inBar.Right + 14, innerR = outBar.X - 14, innerW = innerR - innerL;
        float cpuW = Math.Clamp(innerW * .46f, Math.Min(120, innerW - 10), 200 * k), gpuW = Math.Clamp(innerW * .66f, Math.Min(150, innerW), 270 * k);
        var cpuBox = new RectangleF(innerL + innerW * .5f - cpuW / 2, cas.Y + cas.Height * .14f, cpuW, 68 * k);
        var gpuBox = new RectangleF(innerL + innerW * .5f - gpuW / 2 - 4, cpuBox.Bottom + Math.Max(18, cas.Height * .14f), gpuW, 52 * k);
        if (gpuBox.Bottom > cas.Bottom - 8) gpuBox.Y = cas.Bottom - 8 - gpuBox.Height;

        Flow(g, new PointF(inBar.Right + 2, cpuBox.Y + cpuBox.Height / 2), new PointF(cpuBox.X - 2, cpuBox.Y + cpuBox.Height / 2), Theme.Sky);
        Flow(g, new PointF(cpuBox.Right + 2, cpuBox.Y + cpuBox.Height / 2), new PointF(outBar.X - 2, cpuBox.Y + cpuBox.Height / 2 + 10), Theme.Blue);
        Flow(g, new PointF(inBar.Right + 2, gpuBox.Y + gpuBox.Height / 2), new PointF(gpuBox.X - 2, gpuBox.Y + gpuBox.Height / 2), Theme.Sky);
        Flow(g, new PointF(gpuBox.Right + 2, gpuBox.Y + gpuBox.Height / 2), new PointF(outBar.X - 2, cpuBox.Y + cpuBox.Height / 2 + 18), Theme.Orange);

        string T(float? v) => v is float f && !float.IsNaN(f) ? $"{f:0}°C" : "—";
        string R(float? v) => v is float f && !float.IsNaN(f) ? $"{f:0} RPM" : "— RPM";
        DrawChip(g, cpuBox, Theme.Sky, _cpuName, R(_cpuRpm), T(_cpuT) + " · PWM", k);
        DrawChip(g, gpuBox, Theme.Orange, _gpuName, $"{R(_gpuRpm)} · {T(_gpuT)}", null, k);

        // Rodapé do gabinete: SSD
        using (var lp = new Pen(Theme.Alpha(Theme.Teal, 70))) g.DrawLine(lp, cas.X + 8, cas.Bottom - 0, cas.Right - 8, cas.Bottom - 0);
        if (_driveName != "")
            using (var sf = Ui.Mono(7.5f, false))
                TextRenderer.DrawText(g, $"SSD · {_driveName}" + (_driveT is float dt ? $" ({dt:0}°C)" : ""), sf,
                    new Rectangle((int)box.X + 8, (int)cas.Bottom + 6, (int)box.Width - 16, 18), Theme.SubText,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);

        // Legenda com a rotação de cada ventoinha
        using var lf = Ui.Mono(7.5f);
        float colW = (Width - 8) / 2f;
        for (int i = 0; i < spinning.Count; i++)
        {
            var (name, rpm, color, _) = spinning[i];
            float x = 4 + (i % 2) * colW, y = box.Bottom + 8 + (i / 2) * 18;
            using (var db = new SolidBrush(color)) g.FillEllipse(db, x, y + 4, 6, 6);
            TextRenderer.DrawText(g, $"{name.ToUpperInvariant()}: {(rpm is float rv ? $"{rv:0}" : "—")} RPM", lf,
                new Rectangle((int)x + 10, (int)y, (int)colW - 14, 16), color, TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
        }
        if (idle.Count > 0)
        {
            float y = box.Bottom + 8 + (spinning.Count + 1) / 2 * 18;
            using (var dp = new Pen(Theme.SubText, 1.2f)) g.DrawEllipse(dp, 4, y + 4, 6, 6);
            TextRenderer.DrawText(g, $"SEM ROTAÇÃO (paradas ou nada ligado): {JoinNames(idle)}", lf,
                new Rectangle(14, (int)y, Width - 18, 16), Theme.SubText, TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
        }
    }

    /// <summary>"Ventoinha 3, Ventoinha 4, Ventoinha 5" → "VENTOINHA 3, 4, 5".</summary>
    static string JoinNames(List<string> names)
    {
        static (string pre, string num) Split(string n)
        {
            int sp = n.LastIndexOf(' ');
            return sp > 0 && n[(sp + 1)..].All(char.IsDigit) ? (n[..sp], n[(sp + 1)..]) : (n, "");
        }
        var parts = names.Select(Split).ToList();
        if (parts.Count > 1 && parts.All(p => p.num != "" && p.pre.Equals(parts[0].pre, StringComparison.OrdinalIgnoreCase)))
            return parts[0].pre.ToUpperInvariant() + " " + string.Join(", ", parts.Select(p => p.num));
        return string.Join(", ", names.Select(n => n.ToUpperInvariant()));
    }

    static void DrawBar(Graphics g, RectangleF r, Color c, int fans)
    {
        using var p = Ui.Round(r, r.Width / 2);
        using (var b = new SolidBrush(Theme.Alpha(c, 30))) g.FillPath(b, p);
        using (var pen = new Pen(Theme.Alpha(c, 200), 1.6f)) g.DrawPath(pen, p);
        using var dp = new Pen(Theme.Alpha(c, 170), 1.2f) { DashStyle = DashStyle.Dot };
        for (int i = 0; i < fans; i++)
        {
            float cy = r.Y + r.Height * (i + 1) / (fans + 1f);
            g.DrawEllipse(dp, r.X + 1, cy - (r.Width - 2) / 2, r.Width - 2, r.Width - 2);
        }
    }

    static void DrawVertical(Graphics g, string text, Font f, Color c, PointF center)
    {
        var st = g.Save();
        g.TranslateTransform(center.X, center.Y);
        g.RotateTransform(-90);
        var sz = g.MeasureString(text, f);
        using var b = new SolidBrush(Theme.Alpha(c, 210));
        g.DrawString(text, f, b, -sz.Width / 2, -sz.Height / 2);
        g.Restore(st);
    }

    void Flow(Graphics g, PointF a, PointF b, Color c)
    {
        if (b.X - a.X < 6) return;
        using var pen = new Pen(Theme.Alpha(c, 230), 2.2f) { DashPattern = new[] { 3f, 2.5f }, DashOffset = -_phase };
        var mid = (a.X + b.X) / 2;
        g.DrawBezier(pen, a, new PointF(mid, a.Y), new PointF(mid, b.Y), b);
    }

    static void DrawChip(Graphics g, RectangleF r, Color c, string title, string line1, string? line2, float k = 1)
    {
        using var p = Ui.Round(r, 8 * k);
        using (var b = new SolidBrush(Theme.Mix(Theme.Surface2, c, .14f))) g.FillPath(b, p);
        using (var pen = new Pen(Theme.Alpha(c, 220), 1.6f)) g.DrawPath(pen, p);
        using var tf = Ui.Hud(9.5f * k);
        using var mf = Ui.Mono(8f * k, false);
        int th = TextRenderer.MeasureText("Ag", tf).Height, mh = TextRenderer.MeasureText("Ag", mf).Height;
        int total = th + 2 + mh + (line2 != null ? 2 + mh : 0);
        int y = (int)(r.Y + Math.Max(4, (r.Height - total) / 2f));
        TextRenderer.DrawText(g, title, tf, new Rectangle((int)r.X + 4, y, (int)r.Width - 8, th), Theme.Text, TextFormatFlags.HorizontalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
        y += th + 2;
        TextRenderer.DrawText(g, line1, mf, new Rectangle((int)r.X + 4, y, (int)r.Width - 8, mh), c, TextFormatFlags.HorizontalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
        if (line2 != null)
            TextRenderer.DrawText(g, line2, mf, new Rectangle((int)r.X + 4, y + mh + 2, (int)r.Width - 8, mh), Theme.SubText, TextFormatFlags.HorizontalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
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
