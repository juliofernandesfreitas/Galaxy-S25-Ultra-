using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace ControleVentoinhas;

public class MainForm : Form, IRemoteHost
{
    readonly AppConfig _cfg;
    readonly HardwareService _hw;
    readonly bool _startHidden;
    bool _allowShow, _exiting, _closeTipShown, _noSave;

    readonly ConfigSaver _saver;
    int _uiPending;
    readonly Dictionary<string, float?> _sample = new();
    readonly NotifyIcon _tray = new();
    readonly History _history = new();
    readonly RemoteServer _remote;
    readonly List<FanPanel> _panels = new();

    // Barra superior
    readonly Label _cpu = BigLabel(), _gpu = BigLabel();
    readonly Label _badge = new()
    {
        AutoSize = true, ForeColor = Color.White, Font = new Font("Segoe UI", 9f, FontStyle.Bold),
        Padding = new Padding(8, 4, 8, 4), Margin = new Padding(16, 14, 0, 0), Visible = false
    };
    readonly ComboBox _profile = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 170, Margin = new Padding(4, 15, 4, 0) };
    readonly CheckBox _pause = new() { Text = "⏸ Pausar", Appearance = Appearance.Button, AutoSize = true, FlatStyle = FlatStyle.Flat, Margin = new Padding(10, 13, 0, 0) };

    // Páginas
    readonly Panel _content = new() { Dock = DockStyle.Fill };
    readonly Dictionary<string, (Label btn, Control page)> _pages = new();
    readonly FlowLayoutPanel _fanList = new() { Dock = DockStyle.Fill, AutoScroll = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(14, 10, 4, 10) };
    readonly CheckBox _showHidden = new() { Text = "Mostrar ventoinhas ocultas", AutoSize = true, Margin = new Padding(14, 8, 0, 0) };
    readonly HistoryChart _tempChart = new() { Title = "Temperaturas", Unit = "°", MinRange = 10, Dock = DockStyle.Fill };
    readonly HistoryChart _rpmChart = new() { Title = "Rotação das ventoinhas", Unit = "", MinRange = 500, FixedMin = 0, Dock = DockStyle.Fill };

    static Label BigLabel() => new() { AutoSize = true, Font = new Font("Segoe UI Semibold", 17f), Margin = new Padding(4, 8, 18, 0) };

    public MainForm(AppConfig cfg, HardwareService hw, bool startHidden, string? startPage = null)
    {
        _cfg = cfg; _hw = hw; _startHidden = startHidden;
        _saver = new ConfigSaver(cfg);
        _remote = new RemoteServer(_cfg, _hw, this, () => _saver.Request());
        Text = "Controle de Ventoinhas";
        Font = new Font("Segoe UI", 9f);
        ClientSize = new Size(760, 820);
        MinimumSize = new Size(640, 480);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Theme.Back;
        ForeColor = Theme.Text;
        Icon = MakeFanIcon(32);
        DoubleBuffered = true;

        BuildTopBar();
        BuildFansPage();
        BuildChartsPage();
        BuildSettingsPage();
        ShowPage(startPage != null && _pages.ContainsKey(startPage) ? startPage : "Ventoinhas");
        Shown += (_, _) => ActiveControl = null;

        BuildTray();
        // Estes eventos chegam pela thread de hardware: passam para a thread da interface com BeginInvoke.
        _hw.SafetyTriggered += () => OnUi(() =>
        {
            if (_cfg.NotifyHighTemp)
                _tray.ShowBalloonTip(5000, "Temperatura alta!", $"Passou de {_cfg.SafetyTemp:0} °C. Todas as ventoinhas foram para 100%.", ToolTipIcon.Warning);
        });
        _hw.FanStopped += f => OnUi(() =>
        {
            if (_cfg.NotifyFanStop)
                _tray.ShowBalloonTip(5000, "Ventoinha parada?", $"\"{f.Info.Name}\" deveria estar girando, mas está em 0 RPM.", ToolTipIcon.Warning);
        });
        _hw.Updated += OnHardwareUpdated;

        SystemEvents.SessionEnding += (_, _) => { _saver.Flush(); _hw.Shutdown(); };
        RefreshUi(_hw.Latest, pushHistory: false);
        if (_cfg.RemoteEnabled) _ = _remote.StartAsync();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        // Só começa a ler o hardware quando já dá para mandar as leituras para a janela.
        _hw.Start(ControlPlan.From(_cfg, _hw.Fans));
    }

    /// <summary>
    /// Chamar depois de qualquer mudança na configuração: entrega a nova config para a thread
    /// de hardware (efeito imediato) e agenda a gravação do config.json.
    /// </summary>
    public void ConfigChanged()
    {
        _hw.Publish(ControlPlan.From(_cfg, _hw.Fans));
        _saver.Request();
    }

    void OnUi(Action a)
    {
        try { if (IsHandleCreated && !IsDisposed) BeginInvoke(a); } catch { }
    }

    // ================= Barra superior =================

    void BuildTopBar()
    {
        var top = new Panel { Dock = DockStyle.Top, Height = 58, BackColor = Theme.Bar };
        var left = new FlowLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(10, 0, 0, 0), WrapContents = false };
        left.Controls.AddRange(new Control[] { _cpu, _gpu, _badge });
        var pauseBox = new FlowLayoutPanel { Dock = DockStyle.Right, AutoSize = true, WrapContents = false, Padding = new Padding(0, 0, 12, 0) };
        pauseBox.Controls.Add(_pause);
        top.Controls.Add(left);
        top.Controls.Add(pauseBox);

        var right = new FlowLayoutPanel { Dock = DockStyle.Right, AutoSize = true, WrapContents = false, Padding = new Padding(0, 0, 12, 0) };
        var lbl = new Label { Text = "Perfil:", AutoSize = true, ForeColor = Theme.SubText, Margin = new Padding(0, 11, 0, 0) };
        var add = Theme.FlatButton("＋"); var ren = Theme.FlatButton("✎"); var del = Theme.FlatButton("🗑");
        foreach (var b in new[] { add, ren, del }) { b.Margin = new Padding(1, 5, 1, 0); b.MinimumSize = new Size(30, 0); }
        _profile.Margin = new Padding(4, 7, 4, 0);
        var tip = new ToolTip();
        tip.SetToolTip(add, "Novo perfil (cópia do atual)");
        tip.SetToolTip(ren, "Renomear perfil");
        tip.SetToolTip(del, "Excluir perfil");
        tip.SetToolTip(_pause, "Devolve todas as ventoinhas para a BIOS temporariamente");
        _pause.FlatAppearance.BorderColor = Theme.Border;
        right.Controls.AddRange(new Control[] { lbl, _profile, add, ren, del });

        // Navegação (abas desenhadas à mão para ficarem bonitas no tema escuro)
        var navBar = new Panel { Dock = DockStyle.Top, Height = 40, BackColor = Theme.Bar };
        var nav = new FlowLayoutPanel { Dock = DockStyle.Fill, BackColor = Theme.Bar, Padding = new Padding(10, 0, 0, 0), WrapContents = false };
        foreach (var name in new[] { "Ventoinhas", "Gráficos", "Configurações" })
        {
            var b = new Label
            {
                Text = name, AutoSize = false, Height = 40, Cursor = Cursors.Hand, TextAlign = ContentAlignment.MiddleCenter,
                Margin = new Padding(0, 0, 2, 0), Font = new Font("Segoe UI Semibold", 9.5f), ForeColor = Theme.SubText, BackColor = Theme.Bar
            };
            b.Width = TextRenderer.MeasureText(name, b.Font).Width + 28;
            b.Paint += (_, e) =>
            {
                if (b.ForeColor != Theme.Accent) return;
                using var br = new SolidBrush(Theme.Accent);
                e.Graphics.FillRectangle(br, 10, b.Height - 3, b.Width - 20, 3);
            };
            b.Click += (_, _) => ShowPage(name);
            nav.Controls.Add(b);
            _pages[name] = (b, null!);
        }
        navBar.Controls.Add(nav);
        navBar.Controls.Add(right);
        var line = new Panel { Dock = DockStyle.Top, Height = 1, BackColor = Theme.Border };

        Controls.Add(_content);
        Controls.Add(line);
        Controls.Add(navBar);
        Controls.Add(top);

        RefreshProfiles();
        _profile.SelectedIndexChanged += (_, _) =>
        {
            if (_profile.SelectedItem is string name && name != _cfg.ActiveProfile) SwitchProfile(name);
        };
        add.Click += (_, _) =>
        {
            var name = Prompt.Ask(this, "Novo perfil", "Nome do novo perfil (começa como cópia do atual):", "");
            if (string.IsNullOrWhiteSpace(name)) return;
            if (_cfg.Profiles.Any(p => p.Name == name)) { Warn("Já existe um perfil com esse nome."); return; }
            _cfg.Profiles.Add(_cfg.Active.Clone(name.Trim()));
            SwitchProfile(name.Trim());
        };
        ren.Click += (_, _) =>
        {
            var name = Prompt.Ask(this, "Renomear perfil", "Novo nome:", _cfg.ActiveProfile);
            if (string.IsNullOrWhiteSpace(name) || name == _cfg.ActiveProfile) return;
            if (_cfg.Profiles.Any(p => p.Name == name)) { Warn("Já existe um perfil com esse nome."); return; }
            _cfg.Active.Name = name.Trim();
            _cfg.ActiveProfile = name.Trim();
            ConfigChanged(); RefreshProfiles();
        };
        del.Click += (_, _) =>
        {
            if (_cfg.Profiles.Count <= 1) { Warn("Precisa existir pelo menos um perfil."); return; }
            if (MessageBox.Show(this, $"Excluir o perfil \"{_cfg.ActiveProfile}\"?", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            _cfg.Profiles.Remove(_cfg.Active);
            SwitchProfile(_cfg.Profiles[0].Name);
        };
        _pause.CheckedChanged += (_, _) =>
        {
            _hw.Paused = _pause.Checked;
            _pause.Text = _pause.Checked ? "▶ Retomar" : "⏸ Pausar";
            _pause.BackColor = _pause.Checked ? Theme.Warn : Theme.Bar;
        };
    }

    void RefreshProfiles()
    {
        _profile.BeginUpdate();
        _profile.Items.Clear();
        foreach (var p in _cfg.Profiles) _profile.Items.Add(p.Name);
        _profile.SelectedItem = _cfg.ActiveProfile;
        _profile.EndUpdate();
    }

    void SwitchProfile(string name)
    {
        _cfg.ActiveProfile = name;
        foreach (var f in _hw.Fans) AppConfig.SettingsIn(_cfg.Active, f.Id);
        ConfigChanged();
        RefreshProfiles();
        foreach (var p in _panels) p.Reload();
    }

    void ShowPage(string name)
    {
        foreach (var (key, (btn, page)) in _pages)
        {
            bool on = key == name;
            page.Visible = on;
            btn.ForeColor = on ? Theme.Accent : Theme.SubText;
            btn.Invalidate();
        }
        if (name == "Ventoinhas") FitPanels();
    }

    void AddPage(string name, Control page)
    {
        page.Dock = DockStyle.Fill;
        page.Visible = false;
        _content.Controls.Add(page);
        _pages[name] = (_pages[name].btn, page);
    }

    // ================= Página: Ventoinhas =================

    void BuildFansPage()
    {
        var page = new Panel { BackColor = Theme.Back };
        var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 34, BackColor = Theme.Back };
        _showHidden.Checked = _cfg.ShowHidden;
        bottom.Controls.Add(_showHidden);
        bottom.Controls.Add(new Label
        {
            Text = "Dica: use 🔍 Identificar para descobrir qual ventoinha é qual, e renomeie clicando no nome.",
            AutoSize = true, ForeColor = Theme.SubText, Margin = new Padding(16, 10, 0, 0)
        });
        page.Controls.Add(_fanList);
        page.Controls.Add(bottom);
        AddPage("Ventoinhas", page);

        foreach (var fan in _hw.Fans)
        {
            var p = new FanPanel(fan, _hw, _cfg, ConfigChanged) { Margin = new Padding(0, 0, 0, 12) };
            p.HideRequested += (_, _) => { fan.Info.Visible = !fan.Info.Visible; ConfigChanged(); p.Reload(); RefreshVisibility(); };
            p.SettingsCopied += (_, _) => { foreach (var o in _panels) o.Reload(); };
            _panels.Add(p);
            _fanList.Controls.Add(p);
        }
        foreach (var p in _panels) p.SetCopyTargets(_hw.Fans);
        _fanList.Resize += (_, _) => FitPanels();
        _showHidden.CheckedChanged += (_, _) => { _cfg.ShowHidden = _showHidden.Checked; _saver.Request(); RefreshVisibility(); };
        RefreshVisibility();
    }

    void FitPanels()
    {
        int w = _fanList.ClientSize.Width - _fanList.Padding.Horizontal - 6;
        _fanList.SuspendLayout();
        foreach (var p in _panels) p.SetWidth(Math.Max(560, w));
        _fanList.ResumeLayout();
    }

    void RefreshVisibility()
    {
        foreach (var p in _panels) p.Visible = p.Fan.Info.Visible || _showHidden.Checked;
        FitPanels();
        RebuildChartSeries();
    }

    // ================= Página: Gráficos =================

    void BuildChartsPage()
    {
        var page = new Panel { BackColor = Theme.Back, Padding = new Padding(14, 8, 14, 14) };
        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 34 };
        var win = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 110, Margin = new Padding(4, 4, 0, 0) };
        int[] mins = { 1, 2, 5, 10, 30, 60 };
        foreach (var m in mins) win.Items.Add($"{m} min");
        win.SelectedIndex = Math.Max(0, Array.IndexOf(mins, _cfg.ChartMinutes));
        win.SelectedIndexChanged += (_, _) => { _cfg.ChartMinutes = mins[win.SelectedIndex]; _saver.Request(); UpdateChartWindow(); };
        bar.Controls.Add(new Label { Text = "Mostrar os últimos:", AutoSize = true, ForeColor = Theme.SubText, Margin = new Padding(0, 8, 0, 0) });
        bar.Controls.Add(win);
        bar.Controls.Add(new Label { Text = "Clique na legenda para esconder/mostrar uma linha. Passe o mouse para ver os valores.", AutoSize = true, ForeColor = Theme.SubText, Margin = new Padding(16, 8, 0, 0) });

        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 2, ColumnCount = 1 };
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        _tempChart.Margin = new Padding(0, 4, 0, 6);
        _rpmChart.Margin = new Padding(0, 6, 0, 0);
        _tempChart.Source = _rpmChart.Source = _history;
        grid.Controls.Add(_tempChart, 0, 0);
        grid.Controls.Add(_rpmChart, 0, 1);
        page.Controls.Add(grid);
        page.Controls.Add(bar);
        AddPage("Gráficos", page);
        UpdateChartWindow();
    }

    void UpdateChartWindow()
    {
        int samples = Math.Clamp(_cfg.ChartMinutes * 60000 / _cfg.IntervalMs, 10, History.Capacity);
        foreach (var c in new[] { _tempChart, _rpmChart }) { c.Samples = samples; c.IntervalMs = _cfg.IntervalMs; c.Invalidate(); }
    }

    void RebuildChartSeries()
    {
        _tempChart.Series = new()
        {
            new("cpu", "CPU", Theme.Series[0]),
            new("gpu", "GPU", Theme.Series[1]),
        };
        int i = 2;
        foreach (var t in _hw.ChartTemps)
            _tempChart.Series.Add(new("t:" + t.Id, t.Label.Replace("Placa-mãe: Temperature ", "Placa "), Theme.Series[i++ % Theme.Series.Length]));
        _rpmChart.Series = _hw.Fans.Where(f => f.RpmSensor != null && (f.Info.Visible || _showHidden.Checked))
            .Select((f, k) => new ChartSeries("rpm:" + f.Id, f.Info.Name, Theme.Series[k % Theme.Series.Length])).ToList();
    }

    // ================= Página: Configurações =================

    void BuildSettingsPage()
    {
        var page = new Panel { BackColor = Theme.Back, AutoScroll = true, Padding = new Padding(24, 16, 24, 16) };
        var t = new TableLayoutPanel { AutoSize = true, ColumnCount = 2, Dock = DockStyle.Top };
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 260));
        t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        void Section(string title)
        {
            var l = new Label { Text = title, AutoSize = true, Font = new Font("Segoe UI Semibold", 11f), ForeColor = Theme.Accent, Margin = new Padding(0, 16, 0, 6) };
            t.Controls.Add(l); t.SetColumnSpan(l, 2);
        }
        void RowOf(string label, Control c, string? hint = null)
        {
            t.Controls.Add(new Label { Text = label, AutoSize = true, Margin = new Padding(0, 8, 10, 4) });
            if (hint == null) { c.Margin = new Padding(0, 4, 0, 4); t.Controls.Add(c); return; }
            var f = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
            c.Margin = new Padding(0, 4, 8, 4);
            f.Controls.Add(c);
            f.Controls.Add(new Label { Text = hint, AutoSize = true, ForeColor = Theme.SubText, Margin = new Padding(0, 8, 0, 0) });
            t.Controls.Add(f);
        }
        ComboBox Combo(IEnumerable<string> items, int sel)
        {
            var c = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 200 };
            foreach (var i in items) c.Items.Add(i);
            c.SelectedIndex = Math.Max(0, sel);
            return c;
        }

        Section("Aparência");
        var theme = Combo(new[] { "Igual ao Windows", "Claro", "Escuro" }, (int)_cfg.Theme);
        theme.SelectedIndexChanged += (_, _) =>
        {
            _cfg.Theme = (ThemeMode)theme.SelectedIndex; _saver.Request();
            if (MessageBox.Show(this, "O tema muda depois de reiniciar o programa. Reiniciar agora?", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                Restart();
        };
        RowOf("Tema", theme);
        var tray = Combo(new[] { "Ícone de ventoinha", "Temperatura da CPU", "Temperatura da GPU", "A maior temperatura" }, (int)_cfg.TrayIcon);
        tray.SelectedIndexChanged += (_, _) => { _cfg.TrayIcon = (TrayIconMode)tray.SelectedIndex; _saver.Request(); _lastTrayKey = ""; RefreshUi(_hw.Latest, pushHistory: false); };
        RowOf("Ícone perto do relógio mostra", tray);

        Section("Funcionamento");
        int[] intervals = { 500, 1000, 2000, 3000 };
        var interval = Combo(new[] { "0,5 segundo", "1 segundo", "2 segundos", "3 segundos" }, Array.IndexOf(intervals, _cfg.IntervalMs));
        interval.SelectedIndexChanged += (_, _) =>
        {
            _cfg.IntervalMs = intervals[interval.SelectedIndex];
            ConfigChanged(); UpdateChartWindow();
        };
        RowOf("Atualizar a cada", interval);
        var auto = new CheckBox { Text = "Iniciar junto com o Windows (escondido perto do relógio)", AutoSize = true };
        try { auto.Checked = Autostart.IsEnabled(); } catch { }
        auto.CheckedChanged += (_, _) =>
        {
            bool ok = auto.Checked ? Autostart.Enable() : Autostart.Disable();
            if (!ok) Warn("Não foi possível alterar a inicialização automática.");
        };
        RowOf("Inicialização", auto);

        Section("Segurança");
        var safety = new NumericUpDown { Minimum = 60, Maximum = 100, Width = 70, Value = (decimal)Math.Clamp(_cfg.SafetyTemp, 60, 100) };
        safety.ValueChanged += (_, _) => { _cfg.SafetyTemp = (float)safety.Value; ConfigChanged(); };
        RowOf("Tudo em 100% acima de", safety, "°C (CPU ou GPU)");
        var hyst = new NumericUpDown { Minimum = 2, Maximum = 20, Width = 70, Value = (decimal)Math.Clamp(_cfg.SafetyHysteresis, 2, 20) };
        hyst.ValueChanged += (_, _) => { _cfg.SafetyHysteresis = (float)hyst.Value; ConfigChanged(); };
        RowOf("Voltar ao normal quando cair", hyst, "°C abaixo do limite");

        Section("Notificações");
        var nHot = new CheckBox { Text = "Avisar quando a temperatura passar do limite", AutoSize = true, Checked = _cfg.NotifyHighTemp };
        nHot.CheckedChanged += (_, _) => { _cfg.NotifyHighTemp = nHot.Checked; _saver.Request(); };
        RowOf("Temperatura alta", nHot);
        var nStop = new CheckBox { Text = "Avisar se uma ventoinha parar de girar", AutoSize = true, Checked = _cfg.NotifyFanStop };
        nStop.CheckedChanged += (_, _) => { _cfg.NotifyFanStop = nStop.Checked; _saver.Request(); };
        RowOf("Ventoinha parada", nStop);

        Section("Celular");
        var remote = new RemotePanel(_cfg, _remote, () => _saver.Request());
        t.Controls.Add(remote); t.SetColumnSpan(remote, 2);

        Section("Backup");
        var btns = new FlowLayoutPanel { AutoSize = true, WrapContents = true, Margin = new Padding(0) };
        var exp = Theme.FlatButton("Exportar…"); var imp = Theme.FlatButton("Importar…");
        var folder = Theme.FlatButton("Abrir pasta"); var reset = Theme.FlatButton("Restaurar padrões");
        btns.Controls.AddRange(new Control[] { exp, imp, folder, reset });
        exp.Click += (_, _) =>
        {
            using var d = new SaveFileDialog { Filter = "Configuração (*.json)|*.json", FileName = "ventoinhas.json" };
            if (d.ShowDialog(this) == DialogResult.OK) _cfg.SaveTo(d.FileName);
        };
        imp.Click += (_, _) =>
        {
            using var d = new OpenFileDialog { Filter = "Configuração (*.json)|*.json" };
            if (d.ShowDialog(this) != DialogResult.OK) return;
            if (AppConfig.LoadFrom(d.FileName) == null) { Warn("Esse arquivo não é uma configuração válida."); return; }
            // Sem gravar a config atual por cima do arquivo importado.
            _saver.Cancel();
            File.Copy(d.FileName, AppConfig.FilePath, true);
            Restart(skipSave: true);
        };
        folder.Click += (_, _) => Process.Start("explorer.exe", AppConfig.Folder);
        reset.Click += (_, _) =>
        {
            if (MessageBox.Show(this, "Apagar todos os perfis, nomes e ajustes e voltar ao padrão?", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
            _saver.Cancel();
            try { File.Delete(AppConfig.FilePath); } catch { }
            _exiting = true;
            Restart(skipSave: true);
        };
        RowOf("Configurações", btns);

        Section("Sobre");
        var about = new Label
        {
            AutoSize = true, ForeColor = Theme.SubText, Margin = new Padding(0, 4, 0, 4),
            Text = $"Controle de Ventoinhas {Application.ProductVersion.Split('+')[0]}\n" +
                   $"{_hw.Fans.Count} canais de ventoinha · {_hw.Temps.Count(x => x.Sensor != null)} sensores de temperatura\n" +
                   "Usa LibreHardwareMonitor + driver PawnIO."
        };
        t.Controls.Add(about); t.SetColumnSpan(about, 2);

        page.Controls.Add(t);
        AddPage("Configurações", page);
    }

    // ================= Ícone da bandeja =================

    void BuildTray()
    {
        _tray.Icon = MakeFanIcon(16);
        _tray.Text = "Controle de Ventoinhas";
        _tray.Visible = true;
        var menu = new ContextMenuStrip();
        menu.Opening += (_, _) =>
        {
            menu.Items.Clear();
            menu.Items.Add("Abrir", null, (_, _) => ShowWindow()).Font = new Font(menu.Font, FontStyle.Bold);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(new ToolStripLabel("Perfil") { ForeColor = SystemColors.GrayText });
            foreach (var p in _cfg.Profiles)
            {
                var it = new ToolStripMenuItem(p.Name) { Checked = p.Name == _cfg.ActiveProfile };
                string n = p.Name;
                it.Click += (_, _) => SwitchProfile(n);
                menu.Items.Add(it);
            }
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(new ToolStripMenuItem(_hw.Paused ? "Retomar controle" : "Pausar (devolver à BIOS)", null, (_, _) => _pause.Checked = !_pause.Checked));
            menu.Items.Add("Sair", null, (_, _) => ExitApp());
        };
        menu.Items.Add("…");
        _tray.ContextMenuStrip = menu;
        _tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) ShowWindow(); };
    }

    string _lastTrayKey = "";
    Icon? _trayIcon;

    [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr h);

    void UpdateTrayIcon(HardwareSnapshot snap)
    {
        float? cpu = snap.Cpu, gpu = snap.Gpu;
        float? v = _cfg.TrayIcon switch
        {
            TrayIconMode.TemperaturaCpu => cpu,
            TrayIconMode.TemperaturaGpu => gpu,
            TrayIconMode.MaiorTemperatura => cpu is null ? gpu : gpu is null ? cpu : Math.Max(cpu.Value, gpu.Value),
            _ => null
        };
        string key = _cfg.TrayIcon == TrayIconMode.Ventoinha || v is null ? "fan" : $"{v:0}|{snap.SafetyActive}|{snap.Paused}";
        if (key == _lastTrayKey) return;
        _lastTrayKey = key;

        Icon icon;
        if (key == "fan") icon = MakeFanIcon(SystemInformation.SmallIconSize.Width);
        else
        {
            int sz = SystemInformation.SmallIconSize.Width;
            using var bmp = new Bitmap(sz, sz);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                var bg = snap.Paused ? Color.FromArgb(120, 120, 120) : snap.SafetyActive ? Color.FromArgb(210, 40, 40) : Theme.Heat(v) == Theme.Good ? Color.FromArgb(25, 130, 65) : Theme.Heat(v) == Theme.Warn ? Color.FromArgb(215, 120, 0) : Color.FromArgb(200, 40, 40);
                using var bb = new SolidBrush(bg);
                using var path = new GraphicsPath();
                int d = sz / 3;
                path.AddArc(0, 0, d, d, 180, 90); path.AddArc(sz - d - 1, 0, d, d, 270, 90);
                path.AddArc(sz - d - 1, sz - d - 1, d, d, 0, 90); path.AddArc(0, sz - d - 1, d, d, 90, 90);
                g.FillPath(bb, path);
                string s = Math.Min(99, Math.Round(v!.Value)).ToString("0");
                using var f = new Font("Segoe UI", sz * 0.56f, FontStyle.Bold, GraphicsUnit.Pixel);
                var m = g.MeasureString(s, f);
                g.DrawString(s, f, Brushes.White, (sz - m.Width) / 2 + 0.5f, (sz - m.Height) / 2 + 0.5f);
            }
            IntPtr h = bmp.GetHicon();
            icon = (Icon)Icon.FromHandle(h).Clone();
            DestroyIcon(h);
        }
        _tray.Icon = icon;
        _trayIcon?.Dispose();
        _trayIcon = icon;
    }

    // ================= Atualização =================

    /// <summary>Chamado na thread de hardware a cada leitura. Junta as atualizações: no máximo uma pendente na fila da interface.</summary>
    void OnHardwareUpdated(HardwareSnapshot _)
    {
        if (Interlocked.Exchange(ref _uiPending, 1) == 1) return;
        try
        {
            BeginInvoke(() =>
            {
                Volatile.Write(ref _uiPending, 0);
                RefreshUi(_hw.Latest, pushHistory: true);
            });
        }
        catch { Volatile.Write(ref _uiPending, 0); }
    }

    string _lastTip = "";

    /// <summary>Mostra uma leitura na tela. Não toca no hardware (isso é feito na thread de hardware).</summary>
    void RefreshUi(HardwareSnapshot snap, bool pushHistory)
    {
        float? c = snap.Cpu, g = snap.Gpu;

        if (pushHistory)
        {
            _sample.Clear();
            _sample["cpu"] = c;
            _sample["gpu"] = g;
            foreach (var t in _hw.ChartTemps) _sample["t:" + t.Id] = snap.Temps.GetValueOrDefault(t.Id);
            foreach (var f in snap.Fans) _sample["rpm:" + f.Id] = f.Rpm;
            _history.Push(_sample);
        }

        string cs = c is null ? "—" : $"{c:0} °C", gs = g is null ? "—" : $"{g:0} °C";
        string tip = $"CPU {cs} · GPU {gs} · {_cfg.ActiveProfile}" + (snap.Paused ? " (pausado)" : "") + (snap.SafetyActive ? " · SEGURANÇA" : "");
        if (tip.Length > 127) tip = tip[..127];
        if (tip != _lastTip) { _tray.Text = tip; _lastTip = tip; }
        UpdateTrayIcon(snap);
        if (pushHistory) _remote.Publish(snap);

        if (!Visible || WindowState == FormWindowState.Minimized) return;
        _cpu.Text = $"CPU {cs}";
        _gpu.Text = $"GPU {gs}";
        _cpu.ForeColor = Theme.Heat(c); _gpu.ForeColor = Theme.Heat(g);
        if (snap.SafetyActive) { _badge.Text = "⚠ TEMPERATURA ALTA · TUDO EM 100%"; _badge.BackColor = Theme.Danger; _badge.Visible = true; }
        else if (snap.Paused) { _badge.Text = "⏸ PAUSADO · BIOS NO CONTROLE"; _badge.BackColor = Theme.Warn; _badge.Visible = true; }
        else _badge.Visible = false;

        if (_pages["Ventoinhas"].page.Visible)
            foreach (var p in _panels) if (p.Visible) p.RefreshReadings(snap);
        if (_pages["Gráficos"].page.Visible) { _tempChart.Invalidate(); _rpmChart.Invalidate(); }
    }

    // ================= Comandos do celular (thread da interface) =================

    bool IRemoteHost.SetProfile(string name)
    {
        var p = _cfg.Profiles.FirstOrDefault(x => x.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (p == null) return false;
        if (p.Name != _cfg.ActiveProfile) SwitchProfile(p.Name);
        return true;
    }

    void IRemoteHost.SetPaused(bool paused)
    {
        if (_pause.Checked != paused) _pause.Checked = paused; // o evento CheckedChanged aplica e atualiza a tela
    }

    bool IRemoteHost.SetFanMode(string fanId, FanMode mode, float? manualPercent)
    {
        var fan = _hw.Fans.FirstOrDefault(f => f.Id == fanId);
        if (fan == null) return false;
        var st = _cfg.Settings(fan.Id);
        st.Mode = mode;
        if (manualPercent is float pct && !float.IsNaN(pct)) st.ManualPercent = Math.Clamp(pct, 0, 100);
        ConfigChanged();
        _hw.RequestUpdate();
        _panels.FirstOrDefault(p => p.Fan == fan)?.Reload();
        return true;
    }

    // ================= Janela / saída =================

    void Warn(string msg) => MessageBox.Show(this, msg, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);

    void ShowWindow()
    {
        _allowShow = true;
        Show();
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Activate();
        FitPanels();
        RefreshUi(_hw.Latest, pushHistory: false);
    }

    void Restart(bool skipSave = false)
    {
        // Grava antes de abrir a nova instância, senão ela pode ler o arquivo antigo.
        if (!skipSave) _saver.Flush(); else _saver.Cancel();
        _noSave = true;
        Process.Start(new ProcessStartInfo(Application.ExecutablePath, "--reiniciar") { UseShellExecute = false });
        ExitApp();
    }

    void ExitApp()
    {
        _exiting = true;
        _remote.Dispose();
        _hw.Shutdown();
        _tray.Visible = false;
        Close();
        Application.Exit();
    }

    protected override void SetVisibleCore(bool value)
    {
        if (_startHidden && !_allowShow)
        {
            if (!IsHandleCreated) CreateHandle();
            base.SetVisibleCore(false);
            return;
        }
        base.SetVisibleCore(value);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!_exiting && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            Hide();
            if (!_closeTipShown)
            {
                _tray.ShowBalloonTip(3000, "Controle de Ventoinhas",
                    "Continuo funcionando perto do relógio. Botão direito no ícone → Sair para fechar.", ToolTipIcon.Info);
                _closeTipShown = true;
            }
            return;
        }
        if (_noSave) _saver.Cancel(); else _saver.Flush();
        _remote.Dispose();
        _hw.Shutdown();
        _tray.Visible = false;
        base.OnFormClosing(e);
    }

    /// <summary>Logo do programa (logo.ico embutido), no tamanho mais próximo do pedido.</summary>
    static Icon MakeFanIcon(int size)
    {
        using var s = typeof(MainForm).Assembly.GetManifestResourceStream("ControleVentoinhas.logo.ico")!;
        return new Icon(s, size, size);
    }
}

/// <summary>Caixinha simples para digitar um texto.</summary>
public static class Prompt
{
    public static string? Ask(IWin32Window owner, string title, string label, string value)
    {
        using var f = new Form
        {
            Text = title, FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false,
            StartPosition = FormStartPosition.CenterParent, ClientSize = new Size(360, 120), Font = new Font("Segoe UI", 9f),
            BackColor = Theme.Back, ForeColor = Theme.Text, ShowInTaskbar = false
        };
        var l = new Label { Text = label, AutoSize = true, Location = new Point(14, 14) };
        var t = new TextBox { Text = value, Location = new Point(14, 40), Width = 330 };
        var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, Location = new Point(188, 80), Width = 75 };
        var cancel = new Button { Text = "Cancelar", DialogResult = DialogResult.Cancel, Location = new Point(269, 80), Width = 75 };
        f.Controls.AddRange(new Control[] { l, t, ok, cancel });
        f.AcceptButton = ok; f.CancelButton = cancel;
        return f.ShowDialog(owner) == DialogResult.OK ? t.Text.Trim() : null;
    }
}
