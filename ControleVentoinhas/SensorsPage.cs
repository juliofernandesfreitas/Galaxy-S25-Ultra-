namespace ControleVentoinhas;

/// <summary>
/// Aba Sensores: todos os sensores de temperatura, com valor ao vivo, nome editável,
/// escolha do gráfico e aviso de temperatura (ex.: VRM, chipset).
/// </summary>
public class SensorsPage : Panel
{
    readonly AppConfig _cfg;
    readonly HardwareService _hw;
    readonly Action _changed;
    readonly List<(TempSource src, Label value)> _rows = new();
    readonly System.Windows.Forms.Timer _debounce = new() { Interval = 600 };

    public SensorsPage(AppConfig cfg, HardwareService hw, Action changed)
    {
        _cfg = cfg; _hw = hw; _changed = changed;
        BackColor = Theme.Back;
        AutoScroll = true;
        Padding = new Padding(24, 0, 24, 18);
        _debounce.Tick += (_, _) => { _debounce.Stop(); _changed(); };

        var stack = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, BackColor = Theme.Back };
        Controls.Add(stack);
        Resize += (_, _) => { foreach (Control c in stack.Controls) c.MinimumSize = new Size(Math.Max(700, ClientSize.Width - Padding.Horizontal - 4), 0); };

        var intro = new Card { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = new Padding(0, 0, 0, 14), Padding = new Padding(20, 14, 20, 14) };
        intro.Controls.Add(new Label
        {
            AutoSize = true, MaximumSize = new Size(760, 0), ForeColor = Theme.SubText, BackColor = Theme.Surface,
            Text = "Dê nomes aos sensores, escolha quais aparecem no gráfico e crie avisos (por exemplo, VRM acima de 90 °C).\n" +
                   "Os sensores \"Auxiliar\" (AUXTIN) dependem de como a placa foi montada: se um deles fica parado num valor que não muda, " +
                   "não tem nada ligado nele e pode ser ignorado. Para descobrir qual é qual, compare com o HWiNFO e renomeie aqui."
        });
        stack.Controls.Add(intro);

        var groups = _hw.Temps.Where(t => t.Sensor != null).GroupBy(t => (Name: GroupName(t.Sensor!.Hardware), Color: GroupColor(t.Sensor!.Hardware)));
        foreach (var grp0 in groups)
        {
            var grp = grp0;
            var card = new Card { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = new Padding(0, 0, 0, 14), Padding = new Padding(20, 14, 20, 12), Stripe = grp.Key.Color, Glow = grp.Key.Color };
            var t = new TableLayoutPanel { AutoSize = true, ColumnCount = 7, BackColor = Theme.Surface };
            foreach (var w in new[] { 230, 70, 220, 90, 170, 110, 80 }) t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, w));
            var title = new Label { Text = grp.Key.Name, AutoSize = true, Font = Ui.Semi(11.5f), ForeColor = grp.Key.Color, Margin = new Padding(0, 0, 0, 8) };
            t.Controls.Add(title); t.SetColumnSpan(title, 7);
            foreach (var h in new[] { "Sensor", "Agora", "Nome que você quer ver", "No gráfico", "Avisar acima de", "Tudo em 100%", "Ocultar" })
                t.Controls.Add(new Label { Text = h, AutoSize = true, Font = Ui.Semi(8f), ForeColor = Theme.SubText, Margin = new Padding(0, 0, 0, 4) });
            foreach (var src in grp) AddRow(t, src);
            card.Controls.Add(t);
            stack.Controls.Add(card);
        }
    }

    static Color GroupColor(LibreHardwareMonitor.Hardware.IHardware h) => h.HardwareType switch
    {
        LibreHardwareMonitor.Hardware.HardwareType.Cpu => Theme.Cpu,
        LibreHardwareMonitor.Hardware.HardwareType.GpuNvidia or LibreHardwareMonitor.Hardware.HardwareType.GpuAmd or LibreHardwareMonitor.Hardware.HardwareType.GpuIntel => Theme.Gpu,
        LibreHardwareMonitor.Hardware.HardwareType.Storage => Theme.Drive,
        _ => Theme.Board
    };

    static string GroupName(LibreHardwareMonitor.Hardware.IHardware h) => h.HardwareType switch
    {
        LibreHardwareMonitor.Hardware.HardwareType.Cpu => "Processador",
        LibreHardwareMonitor.Hardware.HardwareType.GpuNvidia or LibreHardwareMonitor.Hardware.HardwareType.GpuAmd or LibreHardwareMonitor.Hardware.HardwareType.GpuIntel => "Placa de vídeo",
        _ when SensorNames.IsBoard(h) => "Placa-mãe",
        LibreHardwareMonitor.Hardware.HardwareType.Storage => SensorNames.DriveName(h),
        _ => h.Name
    };

    SensorPrefs Prefs(string id)
    {
        if (!_cfg.Sensors.TryGetValue(id, out var p)) _cfg.Sensors[id] = p = new SensorPrefs();
        return p;
    }

    void Changed(bool now)
    {
        // Prune entradas vazias para o config.json não crescer à toa.
        foreach (var k in _cfg.Sensors.Where(kv => kv.Value.Name == null && kv.Value.InChart == null && kv.Value.AlertTemp == null && !kv.Value.AlertFullSpeed && !kv.Value.Hidden).Select(kv => kv.Key).ToList())
            _cfg.Sensors.Remove(k);
        if (now) { _debounce.Stop(); _changed(); }
        else { _debounce.Stop(); _debounce.Start(); }
    }

    void AddRow(TableLayoutPanel t, TempSource src)
    {
        _cfg.Sensors.TryGetValue(src.Id, out var p);
        var label = new Label { Text = src.DefaultLabel.Replace("Placa-mãe: ", "").Replace("CPU: ", "").Replace("GPU: ", "").Replace(SensorNames.DriveName(src.Sensor!.Hardware) + ": ", ""), AutoSize = true, ForeColor = Theme.Text, Margin = new Padding(0, 8, 8, 4) };
        var value = new Label { Text = "—", AutoSize = true, Font = Ui.Semi(10f), ForeColor = Theme.Text, Margin = new Padding(0, 6, 8, 4) };
        var name = new TextBox
        {
            Width = 200, Text = p?.Name ?? "", PlaceholderText = "(automático)", Margin = new Padding(0, 5, 8, 4),
            BackColor = Theme.Surface2, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle
        };
        bool inChartDefault = _hw.DefaultChartTemps.Contains(src);
        var chart = new CheckBox { Checked = p?.InChart ?? inChartDefault, AutoSize = true, Margin = new Padding(14, 8, 0, 4) };
        var alertOn = new CheckBox { Checked = p?.AlertTemp != null, AutoSize = true, Margin = new Padding(0, 8, 2, 4) };
        var alertTemp = new NumericUpDown
        {
            Minimum = 40, Maximum = 120, Width = 60, Value = (decimal)Math.Clamp(p?.AlertTemp ?? DefaultAlert(src), 40, 120),
            Enabled = alertOn.Checked, Margin = new Padding(0, 5, 4, 4), BackColor = Theme.Surface2, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle
        };
        var alertBox = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0), BackColor = Theme.Surface };
        alertBox.Controls.AddRange(new Control[] { alertOn, alertTemp, new Label { Text = "°C", AutoSize = true, ForeColor = Theme.SubText, Margin = new Padding(0, 8, 0, 0) } });
        var full = new CheckBox { Checked = p?.AlertFullSpeed ?? false, Enabled = alertOn.Checked, AutoSize = true, Margin = new Padding(30, 8, 0, 4) };
        var hide = new CheckBox { Checked = p?.Hidden ?? false, AutoSize = true, Margin = new Padding(18, 8, 0, 4) };
        void Dim() { label.ForeColor = value.ForeColor = hide.Checked ? Theme.SubText : Theme.Text; }
        Dim();

        name.TextChanged += (_, _) => { Prefs(src.Id).Name = string.IsNullOrWhiteSpace(name.Text) ? null : name.Text.Trim(); Changed(false); };
        chart.CheckedChanged += (_, _) => { Prefs(src.Id).InChart = chart.Checked == inChartDefault ? null : chart.Checked; Changed(true); };
        alertOn.CheckedChanged += (_, _) =>
        {
            Prefs(src.Id).AlertTemp = alertOn.Checked ? (float)alertTemp.Value : null;
            alertTemp.Enabled = full.Enabled = alertOn.Checked;
            Changed(true);
        };
        alertTemp.ValueChanged += (_, _) => { if (alertOn.Checked) { Prefs(src.Id).AlertTemp = (float)alertTemp.Value; Changed(false); } };
        full.CheckedChanged += (_, _) => { Prefs(src.Id).AlertFullSpeed = full.Checked; Changed(true); };
        hide.CheckedChanged += (_, _) =>
        {
            Prefs(src.Id).Hidden = hide.Checked;
            if (hide.Checked && chart.Checked) chart.Checked = false;
            Dim();
            Changed(true);
        };

        var tip = new ToolTip();
        tip.SetToolTip(full, "Além de avisar, coloca todas as ventoinhas em 100% enquanto este sensor estiver acima do limite");
        tip.SetToolTip(label, src.Id);
        tip.SetToolTip(hide, "Tira este sensor das listas, do gráfico e das análises (use para entradas sem nada ligado)");

        t.Controls.AddRange(new Control[] { label, value, name, chart, alertBox, full, hide });
        _rows.Add((src, value));
    }

    static float DefaultAlert(TempSource s) =>
        s.Sensor?.Hardware.HardwareType == LibreHardwareMonitor.Hardware.HardwareType.Storage ? 70 :
        s.DefaultLabel.Contains("VRM") ? 95 : s.DefaultLabel.Contains("Chipset") ? 85 : 80;

    public void RefreshValues(HardwareSnapshot snap)
    {
        foreach (var (src, value) in _rows)
        {
            var v = snap.Temps.GetValueOrDefault(src.Id);
            string txt = v is float f && !float.IsNaN(f) ? $"{f:0} °C" : "—";
            if (value.Text != txt) value.Text = txt;
            var col = snap.AlertsActive.Contains(src.Id) ? Theme.Danger : _cfg.SensorHidden(src.Id) ? Theme.SubText : Theme.Text;
            if (value.ForeColor != col) value.ForeColor = col;
        }
    }

    protected override void Dispose(bool disposing) { if (disposing) _debounce.Dispose(); base.Dispose(disposing); }
}
