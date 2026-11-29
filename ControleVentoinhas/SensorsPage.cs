using LibreHardwareMonitor.Hardware;

namespace ControleVentoinhas;

/// <summary>
/// Aba Sensores: todos os sensores de temperatura, com valor ao vivo, nome editável,
/// escolha do gráfico e aviso de temperatura (ex.: VRM, chipset). Visual CyberHUD:
/// cada sensor é uma linha com régua colorida, chaves liga/desliga e campos escuros.
/// </summary>
public class SensorsPage : Panel
{
    readonly AppConfig _cfg;
    readonly HardwareService _hw;
    readonly Action _changed;
    readonly List<SensorRow> _rows = new();
    readonly List<SensorCard> _cards = new();
    readonly System.Windows.Forms.Timer _debounce = new() { Interval = 600 };
    readonly FlowLayoutPanel _stack;
    readonly Card _intro;
    readonly HudTitle _introTitle = new("Sensores de temperatura", "Nomes, gráfico e avisos de cada sensor do PC") { Dot = Theme.Orange };
    readonly FlowLayoutPanel _pills = new() { WrapContents = false, BackColor = Theme.Surface, Margin = new Padding(0) };
    readonly Pill _pCount = new() { Color = Theme.Accent }, _pChart = new() { Color = Theme.Blue }, _pAlert = new() { Color = Theme.Warn }, _pHot = new() { Color = Theme.Good };
    readonly Label _introText = new() { AutoSize = false, ForeColor = Theme.SubText, BackColor = Theme.Surface };
    readonly ToolTip _tip = new();

    public SensorsPage(AppConfig cfg, HardwareService hw, Action changed)
    {
        _cfg = cfg; _hw = hw; _changed = changed;
        BackColor = Theme.Back;
        AutoScroll = true;
        Padding = new Padding(16, 14, 16, 18);
        Ui.HudBackground(this);
        _debounce.Tick += (_, _) => { _debounce.Stop(); _changed(); };

        _stack = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, BackColor = Theme.Back };
        Controls.Add(_stack);

        // ---- Cabeçalho ----
        _intro = new Card { Padding = new Padding(18, 12, 18, 12), Margin = new Padding(0, 0, 0, 14), Stripe = Theme.Orange };
        _introText.Text = "Dê nomes aos sensores, escolha quais aparecem no gráfico e crie avisos (por exemplo, VRM acima de 90 °C). " +
                          "Os sensores \"Auxiliar\" (AUXTIN) dependem de como a placa foi montada: se um deles fica parado num valor que não muda, " +
                          "não tem nada ligado nele e pode ser escondido no olho. Os limites fixos dos SSDs aparecem no título do disco, não como leitura.";
        foreach (var p in new[] { _pCount, _pChart, _pAlert, _pHot }) { p.Margin = new Padding(0, 0, 8, 0); _pills.Controls.Add(p); }
        _intro.Controls.AddRange(new Control[] { _introTitle, _pills, _introText });
        _stack.Controls.Add(_intro);

        // ---- Um cartão por componente ----
        var groups = _hw.Temps.Where(t => t.Sensor != null).GroupBy(t => (Name: GroupName(t.Sensor!.Hardware), Color: GroupColor(t.Sensor!.Hardware)));
        foreach (var grp in groups)
        {
            var hwNames = grp.Select(t => t.Sensor!.Hardware.Name).Distinct().ToList();
            var card = new SensorCard(grp.Key.Name, string.Join(" · ", hwNames), grp.Key.Color) { Margin = new Padding(0, 0, 0, 14) };
            foreach (var src in grp)
            {
                // Limites fixos do SSD (aviso/crítico) não são leituras: vão para o título do cartão.
                if (src.IsLimit) { card.Limits.Add(src); continue; }
                var row = AddRow(src, grp.Key.Color);
                card.AddRow(row);
            }
            if (card.RowCount == 0 && card.Limits.Count == 0) { card.Dispose(); continue; }
            _cards.Add(card);
            _stack.Controls.Add(card);
        }

        Resize += (_, _) => FitWidths();
        UpdateSummary(null);
    }

    static Color GroupColor(IHardware h) => h.HardwareType switch
    {
        HardwareType.Cpu => Theme.Cpu,
        HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel => Theme.Gpu,
        HardwareType.Storage => Theme.Drive,
        _ => Theme.Board
    };

    static string GroupName(IHardware h) => h.HardwareType switch
    {
        HardwareType.Cpu => "Processador",
        HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel => "Placa de vídeo",
        _ when SensorNames.IsBoard(h) => "Placa-mãe",
        HardwareType.Storage => SensorNames.DriveName(h),
        _ => h.Name
    };

    void FitWidths()
    {
        Ui.CenterPadding(this);
        int w = Math.Max(700, ClientSize.Width - Padding.Horizontal - 4);
        SuspendLayout();
        // Cabeçalho: título, etiquetas e o texto (altura conforme a largura)
        int inner = w - _intro.Padding.Horizontal;
        int y = _intro.Padding.Top;
        _introTitle.SetBounds(_intro.Padding.Left, y, inner, _introTitle.Height); y += _introTitle.Height + 2;
        _pills.SetBounds(_intro.Padding.Left, y, inner, 26); y += 32;
        int th = TextRenderer.MeasureText(_introText.Text, _introText.Font, new Size(inner, 0), TextFormatFlags.WordBreak).Height + 4;
        _introText.SetBounds(_intro.Padding.Left, y, inner, th); y += th;
        _intro.Size = new Size(w, y + _intro.Padding.Bottom);
        foreach (var c in _cards) c.Fit(w);
        ResumeLayout(true);
    }

    SensorPrefs Prefs(string id)
    {
        if (!_cfg.Sensors.TryGetValue(id, out var p)) _cfg.Sensors[id] = p = new SensorPrefs();
        return p;
    }

    void Changed(bool now)
    {
        // Tira entradas vazias para o config.json não crescer à toa.
        foreach (var k in _cfg.Sensors.Where(kv => kv.Value.Name == null && kv.Value.InChart == null && kv.Value.AlertTemp == null && !kv.Value.AlertFullSpeed && !kv.Value.Hidden).Select(kv => kv.Key).ToList())
            _cfg.Sensors.Remove(k);
        if (now) { _debounce.Stop(); _changed(); }
        else { _debounce.Stop(); _debounce.Start(); }
        UpdateSummary(null);
    }

    SensorRow AddRow(TempSource src, Color accent)
    {
        _cfg.Sensors.TryGetValue(src.Id, out var p);
        string label = src.DefaultLabel.Replace("Placa-mãe: ", "").Replace("CPU: ", "").Replace("GPU: ", "").Replace(SensorNames.DriveName(src.Sensor!.Hardware) + ": ", "");
        var row = new SensorRow(src, label, accent);
        bool inChartDefault = _hw.DefaultChartTemps.Contains(src);
        row.NameBox.Box.Text = p?.Name ?? "";
        row.NameBox.Box.PlaceholderText = "(automático)";
        row.Chart.Checked = p?.InChart ?? inChartDefault;
        row.AlertOn.Checked = p?.AlertTemp != null;
        row.AlertTemp.Value = (decimal)Math.Clamp(MathF.Round(p?.AlertTemp ?? DefaultAlert(src)), 40, 120);
        row.AlertTemp.Enabled = row.Full.Enabled = row.AlertOn.Checked;
        row.Full.Checked = p?.AlertFullSpeed ?? false;
        row.Eye.Checked = !(p?.Hidden ?? false);
        row.SetHidden(!row.Eye.Checked);

        row.NameBox.Box.TextChanged += (_, _) => { Prefs(src.Id).Name = string.IsNullOrWhiteSpace(row.NameBox.Box.Text) ? null : row.NameBox.Box.Text.Trim(); Changed(false); };
        row.Chart.CheckedChanged += (_, _) => { Prefs(src.Id).InChart = row.Chart.Checked == inChartDefault ? null : row.Chart.Checked; Changed(true); };
        row.AlertOn.CheckedChanged += (_, _) =>
        {
            Prefs(src.Id).AlertTemp = row.AlertOn.Checked ? (float)row.AlertTemp.Value : null;
            row.AlertTemp.Enabled = row.Full.Enabled = row.AlertOn.Checked;
            Changed(true);
        };
        row.AlertTemp.ValueChanged += (_, _) => { if (row.AlertOn.Checked) { Prefs(src.Id).AlertTemp = (float)row.AlertTemp.Value; Changed(false); } };
        row.Full.CheckedChanged += (_, _) => { Prefs(src.Id).AlertFullSpeed = row.Full.Checked; Changed(true); };
        row.Eye.CheckedChanged += (_, _) =>
        {
            bool hidden = !row.Eye.Checked;
            Prefs(src.Id).Hidden = hidden;
            if (hidden && row.Chart.Checked) row.Chart.Checked = false;
            row.SetHidden(hidden);
            Changed(true);
        };

        _tip.SetToolTip(row, src.Id);
        _tip.SetToolTip(row.Chart, "Mostrar este sensor no gráfico de temperaturas");
        _tip.SetToolTip(row.AlertOn, "Avisar perto do relógio quando este sensor passar do limite");
        _tip.SetToolTip(row.Full, "Além de avisar, coloca todas as ventoinhas em 100% enquanto este sensor estiver acima do limite");
        _tip.SetToolTip(row.Eye, "Olho aberto: o sensor aparece. Fechado: sai das listas, do gráfico e das análises (use para entradas sem nada ligado)");
        _rows.Add(row);
        return row;
    }

    static float DefaultAlert(TempSource s) =>
        s.Sensor?.Hardware.HardwareType == HardwareType.Storage ? 70 :
        s.DefaultLabel.Contains("VRM") ? 95 : s.DefaultLabel.Contains("Chipset") ? 85 : 80;

    void UpdateSummary(HardwareSnapshot? snap)
    {
        int total = _rows.Count;
        int chart = _rows.Count(r => r.Chart.Checked && r.Eye.Checked);
        int alerts = _rows.Count(r => r.AlertOn.Checked);
        int hot = snap?.AlertsActive.Count ?? 0;
        void Set(Pill p, string t) { if (p.Text != t) p.Text = t; }
        Set(_pCount, $"{total} sensores");
        Set(_pChart, $"{chart} no gráfico");
        Set(_pAlert, alerts == 1 ? "1 aviso ligado" : $"{alerts} avisos ligados");
        Set(_pHot, hot == 0 ? "nada acima do limite" : hot == 1 ? "1 acima do limite agora" : $"{hot} acima do limite agora");
        _pHot.Color = hot == 0 ? Theme.Good : Theme.Danger;
    }

    public void RefreshValues(HardwareSnapshot snap)
    {
        foreach (var row in _rows)
        {
            var v = snap.Temps.GetValueOrDefault(row.Src.Id);
            bool alert = snap.AlertsActive.Contains(row.Src.Id);
            bool hidden = _cfg.SensorHidden(row.Src.Id);
            row.Meter.Set(v, row.AlertOn.Checked ? (float)row.AlertTemp.Value : null, alert, hidden);
            row.SetAlert(alert);
        }
        foreach (var c in _cards)
        {
            if (c.Limits.Count == 0) continue;
            var parts = c.Limits.Select(l => (Name: l.Sensor!.Name, V: snap.Temps.GetValueOrDefault(l.Id)))
                .Where(x => x.V is float f && !float.IsNaN(f) && f > 0)
                .Select(x => (x.Name.StartsWith("Critical", StringComparison.OrdinalIgnoreCase) ? "CRÍTICO " : "AVISO ") + $"{x.V:0}°");
            c.SetBadge(string.Join(" · ", parts));
        }
        UpdateSummary(snap);
    }

    protected override void Dispose(bool disposing) { if (disposing) { _debounce.Dispose(); _tip.Dispose(); } base.Dispose(disposing); }
}

/// <summary>Cartão de um componente: título, cabeçalho das colunas e as linhas de sensores.</summary>
sealed class SensorCard : Card
{
    readonly HudTitle _title;
    readonly ColumnHeader _header = new();
    readonly List<SensorRow> _rows = new();
    public readonly List<TempSource> Limits = new();
    public int RowCount => _rows.Count;

    public SensorCard(string title, string sub, Color color)
    {
        Padding = new Padding(18, 12, 18, 10);
        Stripe = color;
        _title = new HudTitle(title, sub) { Dot = color };
        Controls.Add(_title);
        Controls.Add(_header);
    }

    public void AddRow(SensorRow r) { _rows.Add(r); Controls.Add(r); }

    public void SetBadge(string text)
    {
        if (text.Length > 0) text = "LIMITES DO DISCO · " + text;
        _title.BadgeColor = Theme.Warn;
        _title.Set(_title.Sub, text);
    }

    public void Fit(int width)
    {
        int inner = width - Padding.Horizontal, x = Padding.Left, y = Padding.Top;
        _title.SetBounds(x, y, inner, _title.Height); y += _title.Height + 2;
        _header.Visible = _rows.Count > 0;
        if (_rows.Count > 0) { _header.SetBounds(x, y, inner, 22); y += 22; }
        foreach (var r in _rows) { r.SetBounds(x, y, inner, SensorRow.H); y += SensorRow.H; }
        Size = new Size(width, y + Padding.Bottom);
    }
}

/// <summary>Títulos das colunas, alinhados com <see cref="SensorRow.Cols"/>.</summary>
sealed class ColumnHeader : Control
{
    static readonly string[] Names = { "SENSOR", "AGORA", "NOME QUE VOCÊ QUER VER", "NO GRÁFICO", "AVISAR ACIMA DE", "TUDO EM 100%", "MOSTRAR" };

    public ColumnHeader()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Ui.ClearBg(g, this, Theme.Surface);
        var cols = SensorRow.Cols(Width);
        using var f = Ui.Mono(7f, false);
        for (int i = 0; i < Names.Length; i++)
            TextRenderer.DrawText(g, Names[i], f, new Rectangle(cols[i].X + (i == 0 ? 12 : 0), 2, cols[i].W + 10, 16), Theme.SubText, TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
        using var pen = new Pen(Theme.HudBorder);
        g.DrawLine(pen, 0, Height - 1, Width, Height - 1);
    }
}

/// <summary>Uma linha da aba Sensores: nome, temperatura ao vivo, nome personalizado, gráfico, aviso, 100% e mostrar.</summary>
sealed class SensorRow : Panel
{
    public const int H = 46;
    public readonly TempSource Src;
    readonly string _label;
    readonly Color _accent;
    bool _hidden, _alert;

    public readonly TempMeter Meter = new();
    public readonly HudTextBox NameBox = new();
    public readonly Toggle Chart = new() { Tint = Theme.Blue };
    public readonly Toggle AlertOn = new() { Tint = Theme.Warn };
    public readonly HudStepper AlertTemp = new() { Minimum = 40, Maximum = 120, Tint = Theme.Warn };
    public readonly Toggle Full = new() { Tint = Theme.Danger };
    public readonly IconToggle Eye = new(Icon2.Eye, Icon2.EyeOff) { Tint = Theme.Accent };

    public SensorRow(TempSource src, string label, Color accent)
    {
        Src = src; _label = label; _accent = accent;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = Theme.Surface;
        Height = H;
        NameBox.Tint = accent;
        Controls.AddRange(new Control[] { Meter, NameBox, Chart, AlertOn, AlertTemp, Full, Eye });
    }

    /// <summary>Posição (x) e largura de cada coluna para a largura da linha. As colunas do nome se ajustam.</summary>
    public static (int X, int W)[] Cols(int width)
    {
        const int gap = 12, temp = 172, chart = 72, alert = 160, full = 86, show = 60;
        int flex = width - (temp + chart + alert + full + show) - gap * 6;
        int name = Math.Clamp((int)(flex * .45f), 130, 300);
        int box = Math.Clamp(flex - name, 130, 320);
        var w = new[] { name, temp, box, chart, alert, full, show };
        var res = new (int, int)[w.Length];
        int x = 0;
        for (int i = 0; i < w.Length; i++) { res[i] = (x, w[i]); x += w[i] + gap; }
        return res;
    }

    public void SetHidden(bool hidden) { if (_hidden == hidden) return; _hidden = hidden; Invalidate(); }

    public void SetAlert(bool alert)
    {
        if (_alert == alert) return;
        _alert = alert;
        BackColor = alert ? Theme.Mix(Theme.Surface, Theme.Danger, Theme.Dark ? .12f : .08f) : Theme.Surface;
        Invalidate(true);
    }

    protected override void OnLayout(LayoutEventArgs levent)
    {
        base.OnLayout(levent);
        var c = Cols(Width);
        Meter.SetBounds(c[1].X, (H - 24) / 2, c[1].W, 24);
        NameBox.SetBounds(c[2].X, (H - 28) / 2, c[2].W, 28);
        Chart.SetBounds(c[3].X + 8, (H - 22) / 2, 40, 22);
        AlertOn.SetBounds(c[4].X, (H - 22) / 2, 40, 22);
        AlertTemp.SetBounds(c[4].X + 48, (H - 28) / 2, Math.Min(104, c[4].W - 48), 28);
        Full.SetBounds(c[5].X + 12, (H - 22) / 2, 40, 22);
        Eye.SetBounds(c[6].X + 6, (H - 28) / 2, 34, 28);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);
        Ui.Smooth(g);
        var c = Cols(Width);
        var ac = _alert ? Theme.Danger : _hidden ? Theme.Mix(_accent, Theme.Surface, .6f) : _accent;
        using (var ab = new SolidBrush(ac))
        using (var ap = Ui.Round(new RectangleF(2, (H - 18) / 2f, 3, 18), 1.5f))
            g.FillPath(ab, ap);
        using (var f = Ui.Semi(9.5f))
            TextRenderer.DrawText(g, _label, f, new Rectangle(c[0].X + 12, 0, c[0].W - 6, H), _hidden ? Theme.SubText : Theme.Text,
                TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
        using var pen = new Pen(Theme.Alpha(Theme.HudBorder, 140));
        g.DrawLine(pen, 0, H - 1, Width, H - 1);
    }
}
