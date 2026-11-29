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
    bool _allowShow, _exiting, _closeTipShown, _noSave, _paused;

    readonly ConfigSaver _saver;
    int _uiPending;
    readonly Dictionary<string, float?> _sample = new();
    readonly NotifyIcon _tray = new();
    readonly History _history = new();
    readonly RemoteServer _remote;
    readonly List<FanPanel> _panels = new();

    // Menu lateral
    readonly NiceCombo _profile = new();
    readonly NiceButton _pause = new("Pausar", NiceButton.Kind.Secondary, Icon2.Pause);
    readonly NiceButton _ai = new("Assistente IA", NiceButton.Kind.Primary, Icon2.Spark);

    // Cabeçalho
    readonly Label _title = new() { AutoSize = true, Font = Ui.F(18f, FontStyle.Bold), Margin = new Padding(0) };
    readonly Label _subtitle = new() { AutoSize = true, Font = Ui.F(9f), Margin = new Padding(2, 0, 0, 0) };
    readonly Gauge _gCpu = new() { Caption = "CPU" }, _gGpu = new() { Caption = "GPU" }, _gBoard = new() { Caption = "PLACA" };
    readonly Pill _status = new();

    // Páginas
    readonly Panel _content = new() { Dock = DockStyle.Fill };
    readonly Dictionary<string, (NavItem btn, Control page)> _pages = new();
    readonly FlowLayoutPanel _fanList = new() { Dock = DockStyle.Fill, AutoScroll = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(24, 4, 12, 16) };
    readonly CheckBox _showHidden = new() { Text = "Mostrar ventoinhas ocultas", AutoSize = true, Margin = new Padding(24, 8, 0, 0) };
    readonly HistoryChart _tempChart = new() { Title = "Temperaturas", Unit = "°", MinRange = 10, Dock = DockStyle.Fill };
    readonly HistoryChart _rpmChart = new() { Title = "Rotação das ventoinhas", Unit = "", MinRange = 500, FixedMin = 0, Dock = DockStyle.Fill };
    SensorsPage? _sensors;
    readonly SessionController _sessions;
    SessionsPage? _sessionsPage;
    GpuOcPage? _ocPage;
    bool _balloonToSessions;

    public MainForm(AppConfig cfg, HardwareService hw, bool startHidden, string? startPage = null)
    {
        _cfg = cfg; _hw = hw; _startHidden = startHidden;
        _saver = new ConfigSaver(cfg);
        _remote = new RemoteServer(_cfg, _hw, this, () => _saver.Request());
        _sessions = new SessionController(_cfg, _hw);
        Text = "Central do PC";
        Font = Ui.F(9f);
        ClientSize = new Size(1280, 820);
        MinimumSize = new Size(1060, 640);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Theme.Back;
        ForeColor = Theme.Text;
        Icon = MakeFanIcon(32);
        DoubleBuffered = true;

        BuildLayout();
        BuildFansPage();
        BuildChartsPage();
        BuildSensorsPage();
        _sessionsPage = new SessionsPage(_cfg, _hw, _sessions, () => _saver.Request());
        AddPage("Sessões", _sessionsPage);
        _ocPage = new GpuOcPage(_cfg, _hw, () => _saver.Request(), ApplyGpuFanCurve);
        AddPage("Overclock", _ocPage);
        // Antes de qualquer jogo abrir: se o PC travou com overclock da última vez, volta ao padrão e registra.
        string? ocMsg = _ocPage.CheckLastRun();
        BuildSettingsPage();
        ShowPage(startPage != null && _pages.ContainsKey(startPage) ? startPage : "Ventoinhas");
        Shown += (_, _) =>
        {
            ActiveControl = null;
            if (ocMsg != null)
            {
                string m = ocMsg; ocMsg = null;
                BeginInvoke(() => MessageBox.Show(this, m, "Overclock da placa de vídeo", MessageBoxButtons.OK, MessageBoxIcon.Warning));
            }
            if (_hw.BoardChipMissing)
                BeginInvoke(() => MessageBox.Show(this,
                    "Não consegui ler o chip da placa-mãe, então as ventoinhas do gabinete e os sensores da placa não aparecem.\n\n" +
                    "Quase sempre é outro programa usando o chip ao mesmo tempo. Feche a versão antiga deste programa (ícone perto do relógio → Sair), " +
                    "o HWiNFO, o Armoury Crate/AI Suite ou o FanControl, e abra este de novo.",
                    "Placa-mãe não encontrada", MessageBoxButtons.OK, MessageBoxIcon.Warning));
        };

        BuildTray();
        // O exe mudou de nome (CentralDoPC.exe): se a inicialização com o Windows está ligada, aponta para o exe atual.
        Task.Run(() => { try { if (Autostart.IsEnabled()) Autostart.Enable(); } catch { } });
        // Estes eventos chegam pela thread de hardware: passam para a thread da interface com BeginInvoke.
        _hw.SafetyTriggered += () => OnUi(() =>
        {
            _ocPage?.OnSafety();
            if (_cfg.NotifyHighTemp)
                _tray.ShowBalloonTip(5000, "Temperatura alta!", $"Passou de {_cfg.SafetyTemp:0} °C. Todas as ventoinhas foram para 100%.", ToolTipIcon.Warning);
        });
        _hw.FanStopped += f => OnUi(() =>
        {
            if (_cfg.NotifyFanStop)
                _tray.ShowBalloonTip(5000, "Ventoinha parada?", $"\"{f.Info.Name}\" deveria estar girando, mas está em 0 RPM.", ToolTipIcon.Warning);
        });
        _hw.SensorAlert += (id, t) => OnUi(() =>
        {
            bool full = _cfg.Sensors.TryGetValue(id, out var p) && p.AlertFullSpeed;
            _tray.ShowBalloonTip(5000, "Temperatura alta!", $"{_hw.TempLabel(id)} chegou a {t:0} °C." + (full ? " Ventoinhas em 100%." : ""), ToolTipIcon.Warning);
        });
        _hw.CalibrationFinished += (f, result, msg) => OnUi(() =>
        {
            if (result != null)
            {
                f.Info.Calibration = result;
                ConfigChanged();
            }
            _panels.FirstOrDefault(p => p.Fan == f)?.CalibrationDone(msg);
            _tray.ShowBalloonTip(4000, f.Info.Name, msg, result != null ? ToolTipIcon.Info : ToolTipIcon.Warning);
        });
        _hw.Updated += OnHardwareUpdated;
        _sessions.StateChanged += () =>
        {
            _hw.ReadAllSensors = _sessions.Current != null || _pages["Sensores"].page.Visible;
            _ocPage?.OnGameChanged(_sessions.Current is { Pid: not null } cur ? cur.Exe : null);
            if (_sessions.Current is { } rec && rec.Pid != null)
                ShowBalloon(3000, "Gravando datalog", $"{rec.Name}: as temperaturas desta sessão estão sendo gravadas.", ToolTipIcon.Info, toSessions: true);
        };
        _sessions.Finished += r =>
        {
            int n = r.Problems;
            ShowBalloon(6000, $"{r.Name}: sessão analisada",
                n == 0 ? $"{r.Duration} gravados. Tudo certo, nada fora do normal." : $"{r.Duration} gravados. {n} ponto(s) de atenção: clique para ver as recomendações.",
                r.Findings.Any(f => f.Level == 2) ? ToolTipIcon.Warning : ToolTipIcon.Info, toSessions: true);
        };
        _tray.BalloonTipClicked += (_, _) => { if (_balloonToSessions) { ShowWindow(); ShowPage("Sessões"); } };
        _tray.BalloonTipClosed += (_, _) => _balloonToSessions = false;

        if (ocMsg != null && _startHidden) _tray.ShowBalloonTip(8000, "Overclock desligado", ocMsg, ToolTipIcon.Warning);
        if (_ocPage != null) _ocPage.Notify += (title, text) => _tray.ShowBalloonTip(5000, title, text, ToolTipIcon.Info);
        SystemEvents.SessionEnding += (_, _) => { _ocPage?.Shutdown(); _sessions.Dispose(); _saver.Flush(); _hw.Shutdown(); };
        RefreshUi(_hw.Latest, pushHistory: false);
        if (_cfg.RemoteEnabled) _ = _remote.StartAsync();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        AppInfo.StyleTitleBar(this);
        // Só começa a ler o hardware quando já dá para mandar as leituras para a janela.
        _hw.Start(ControlPlan.From(_cfg, _hw));
    }

    /// <summary>
    /// Chamar depois de qualquer mudança na configuração: entrega a nova config para a thread
    /// de hardware (efeito imediato) e agenda a gravação do config.json.
    /// </summary>
    public void ConfigChanged()
    {
        _hw.Publish(ControlPlan.From(_cfg, _hw));
        _saver.Request();
    }

    void OnUi(Action a)
    {
        try { if (IsHandleCreated && !IsDisposed) BeginInvoke(a); } catch { }
    }

    // ================= Estrutura: menu lateral + cabeçalho =================

    void BuildLayout()
    {
        var side = new Panel { Dock = DockStyle.Left, Width = 256, BackColor = Theme.Sidebar, Padding = new Padding(14, 16, 14, 16) };
        side.Paint += (_, e) => { using var p = new Pen(Theme.Border); e.Graphics.DrawLine(p, side.Width - 1, 0, side.Width - 1, side.Height); };

        // Logo
        var brand = new Panel { Dock = DockStyle.Top, Height = 56, BackColor = Theme.Sidebar };
        brand.Paint += (_, e) =>
        {
            var g = e.Graphics; Ui.Smooth(g);
            var r = new RectangleF(4, 6, 36, 36);
            using (var path = Ui.Round(r, 10))
            using (var lg = new LinearGradientBrush(r, Theme.Accent, Theme.Accent2, 45f)) g.FillPath(lg, path);
            Ui.DrawIcon(g, Icon2.Fan, new RectangleF(12, 14, 20, 20), Color.White);
            using var f1 = Ui.Semi(10.5f); using var f2 = Ui.F(8.25f);
            TextRenderer.DrawText(g, "Central do", f2, new Point(48, 7), Theme.SubText);
            TextRenderer.DrawText(g, "PC", f1, new Point(47, 21), Theme.Text);
            // Selo com a versão ao lado do nome
            using var vf = Ui.Semi(7.5f);
            string vt = "v" + AppInfo.Version;
            var vs = TextRenderer.MeasureText(vt, vf);
            var vr = new RectangleF(48 + TextRenderer.MeasureText("PC", f1).Width + 2, 24, vs.Width + 8, 17);
            using (var vp = Ui.Round(vr, 8.5f))
            using (var vb = new SolidBrush(Theme.Mix(Theme.Sidebar, Theme.Accent, 0.22f))) g.FillPath(vb, vp);
            TextRenderer.DrawText(g, vt, vf, Rectangle.Round(vr), Theme.Accent, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        };

        var nav = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, BackColor = Theme.Sidebar, Padding = new Padding(0, 10, 0, 0) };
        foreach (var (name, icon) in new[] { ("Ventoinhas", Icon2.Fan), ("Gráficos", Icon2.Chart), ("Sensores", Icon2.Thermo), ("Sessões", Icon2.Play), ("Overclock", Icon2.Bolt), ("Configurações", Icon2.Gear) })
        {
            var b = new NavItem(name, icon) { Width = 226, Tint = NavTint(name) };
            b.Click += (_, _) => ShowPage(name);
            nav.Controls.Add(b);
            _pages[name] = (b, null!);
        }

        // Parte de baixo: perfil, assistente, pausar
        var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, BackColor = Theme.Sidebar };
        var cap = new Label { Text = "PERFIL ATIVO", AutoSize = true, Font = Ui.Semi(7.5f), ForeColor = Theme.SubText, Margin = new Padding(2, 0, 0, 6) };
        _profile.Width = 226; _profile.Margin = new Padding(0, 0, 0, 6);
        _profile.BackColor = Theme.Surface2; _profile.ForeColor = Theme.Text; _profile.Font = Ui.F(9.5f);
        var tools = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 0, 0, 14), BackColor = Theme.Sidebar };
        var add = new NiceButton("Novo", NiceButton.Kind.Ghost, Icon2.Plus) { Font = Ui.F(8.5f), Height = 28 };
        var ren = new NiceButton("", NiceButton.Kind.Ghost, Icon2.Edit) { Height = 28 };
        var del = new NiceButton("", NiceButton.Kind.Ghost, Icon2.Trash) { Height = 28 };
        foreach (var b in new[] { add, ren, del }) b.Margin = new Padding(0, 0, 2, 0);
        tools.Controls.AddRange(new Control[] { add, ren, del });
        _ai.Width = 226; _ai.Height = 38; _ai.Radius = 10; _ai.Margin = new Padding(0, 0, 0, 8);
        _pause.Width = 226; _pause.Height = 34; _pause.Margin = new Padding(0);
        var ver = new Label { Text = $"Central do PC · versão {AppInfo.Version}", AutoSize = true, Font = Ui.F(7.75f), ForeColor = Theme.SubText, Margin = new Padding(2, 10, 0, 0) };
        bottom.Controls.AddRange(new Control[] { cap, _profile, tools, _ai, _pause, ver });
        var tip = new ToolTip();
        tip.SetToolTip(add, "Novo perfil (cópia do atual)");
        tip.SetToolTip(ren, "Renomear perfil");
        tip.SetToolTip(del, "Excluir perfil");
        tip.SetToolTip(_pause, "Devolve todas as ventoinhas para a BIOS temporariamente");
        tip.SetToolTip(_ai, "Diga o que vai fazer (jogar, renderizar, dormir…) e a IA monta um perfil para você");

        side.Controls.Add(nav);
        side.Controls.Add(brand);
        side.Controls.Add(bottom);

        // Cabeçalho: título + cartão com os três medidores
        var header = new Panel { Dock = DockStyle.Top, Height = 292, BackColor = Theme.Back, Padding = new Padding(24, 18, 24, 14) };
        header.Paint += (_, e) => { using var p = new Pen(Theme.Border); e.Graphics.DrawLine(p, 0, header.Height - 1, header.Width, header.Height - 1); };
        var titles = new FlowLayoutPanel { Dock = DockStyle.Top, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, BackColor = Theme.Back };
        _subtitle.ForeColor = Theme.SubText;
        _status.Margin = new Padding(2, 10, 0, 0);
        titles.Controls.AddRange(new Control[] { _title, _subtitle, _status });
        var gaugeCard = new Card { Size = new Size(746, 152), Padding = new Padding(16, 12, 16, 12), Location = new Point(24, 126) };
        var gaugeRow = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1, BackColor = Theme.Surface };
        for (int i = 0; i < 3; i++) gaugeRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.3f));
        gaugeRow.Paint += (_, e) =>
        {
            using var p = new Pen(Theme.Border);
            for (int i = 1; i < 3; i++) { int x = gaugeRow.Width * i / 3; e.Graphics.DrawLine(p, x, 18, x, gaugeRow.Height - 18); }
        };
        int col = 0;
        foreach (var (g, tint) in new[] { (_gCpu, Theme.Cpu), (_gGpu, Theme.Gpu), (_gBoard, Theme.Board) })
        {
            g.Tint = tint; g.BackColor = Theme.Surface;
            g.Size = new Size(210, 116); g.Anchor = AnchorStyles.None; g.Margin = new Padding(0);
            gaugeRow.Controls.Add(g, col++, 0);
        }
        gaugeCard.Controls.Add(gaugeRow);
        header.Controls.Add(gaugeCard);
        header.Controls.Add(titles);

        var main = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Back };
        main.Controls.Add(_content);
        main.Controls.Add(header);
        Controls.Add(main);
        Controls.Add(side);

        RefreshProfiles();
        _profile.SelectedIndexChanged += (_, _) =>
        {
            if (_profile.SelectedItem is string name && name != _cfg.ActiveProfile) SwitchProfile(name);
        };
        add.Click += (_, _) =>
        {
            var name = Prompt.Ask(this, "Novo perfil", "Nome do novo perfil (começa como cópia do atual):", "");
            if (string.IsNullOrWhiteSpace(name)) return;
            if (_cfg.Profiles.Any(p => p.Name == name.Trim())) { Warn("Já existe um perfil com esse nome."); return; }
            _cfg.Profiles.Add(_cfg.Active.Clone(name.Trim()));
            SwitchProfile(name.Trim());
        };
        ren.Click += (_, _) =>
        {
            var name = Prompt.Ask(this, "Renomear perfil", "Novo nome:", _cfg.ActiveProfile);
            if (string.IsNullOrWhiteSpace(name) || name.Trim() == _cfg.ActiveProfile) return;
            if (_cfg.Profiles.Any(p => p.Name == name.Trim())) { Warn("Já existe um perfil com esse nome."); return; }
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
        _pause.Click += (_, _) => SetPaused(!_paused);
        _ai.Click += (_, _) => OpenAssistant();
    }

    void SetPaused(bool paused)
    {
        _paused = paused;
        _hw.Paused = paused;
        _pause.Text = paused ? "Retomar controle" : "Pausar";
        _pause.Glyph = paused ? Icon2.Play : Icon2.Pause;
        _pause.Style = paused ? NiceButton.Kind.Danger : NiceButton.Kind.Secondary;
        _pause.Width = 226;
        _pause.Invalidate();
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

    int _fansWithRpm = -1;

    static string ShortName(string label)
    {
        var s = label.Replace("Placa-mãe: ", "");
        int p = s.IndexOf(" (");
        if (p > 0) s = s[..p];
        return s.Length > 12 ? s[..12] : s;
    }

    static Color NavTint(string page) => page switch
    {
        "Ventoinhas" => Theme.Sky, "Gráficos" => Theme.Blue, "Sensores" => Theme.Orange,
        "Sessões" => Theme.Lime, "Overclock" => Theme.Yellow, _ => Theme.Slate
    };

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.F12) { SaveScreenshots(); return true; }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    /// <summary>Tira uma imagem de cada aba (para mandar quando algo estiver estranho).</summary>
    void SaveScreenshots()
    {
        try
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "CentralDoPC-prints", DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss"));
            Directory.CreateDirectory(dir);
            string current = _title.Text;
            int n = 1;
            foreach (var name in _pages.Keys.ToList())
            {
                ShowPage(name);
                Application.DoEvents();
                Refresh();
                using var bmp = new Bitmap(Width, Height);
                DrawToBitmap(bmp, new Rectangle(Point.Empty, Size));
                var file = string.Concat((n++ + "-" + name).Split(Path.GetInvalidFileNameChars()));
                bmp.Save(Path.Combine(dir, file + ".png"), System.Drawing.Imaging.ImageFormat.Png);
            }
            ShowPage(_pages.ContainsKey(current) ? current : "Configurações");
            System.Diagnostics.Process.Start("explorer.exe", dir);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "Não consegui salvar as imagens: " + ex.Message, "Central do PC", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    void ShowPage(string name)
    {
        foreach (var (key, (btn, page)) in _pages)
        {
            bool on = key == name;
            page.Visible = on;
            btn.Selected = on;
        }
        _title.Text = name;
        _hw.ReadAllSensors = name == "Sensores" || _sessions.Current != null;
        if (name == "Ventoinhas") FitPanels();
        if (name == "Sensores") _sensors?.RefreshValues(_hw.Latest);
    }

    void AddPage(string name, Control page)
    {
        page.Dock = DockStyle.Fill;
        page.Visible = false;
        _content.Controls.Add(page);
        _pages[name] = (_pages[name].btn, page);
    }

    void OpenAssistant()
    {
        using var dlg = new AiAssistantForm(_cfg, _hw, _history, () => _saver.Request());
        if (dlg.ShowDialog(this) != DialogResult.OK || dlg.Result == null) return;
        var prof = dlg.Result;
        _cfg.Profiles.RemoveAll(p => p.Name == prof.Name);
        _cfg.Profiles.Add(prof);
        SwitchProfile(prof.Name);
        ShowPage("Ventoinhas");
    }

    /// <summary>Curva da ventoinha da placa de vídeo sugerida pela IA do overclock (vai para o perfil ativo).</summary>
    void ApplyGpuFanCurve(List<CurvePoint> curve)
    {
        foreach (var f in _hw.Fans.Where(f => f.IsGpu))
        {
            var s = _cfg.Settings(f.Id);
            s.Mode = FanMode.Curva;
            s.TempSource = TempIds.Gpu;
            s.Curve = FanSettings.CopyCurve(curve);
            if (s.SmoothingSec <= 0) s.SmoothingSec = 2;
        }
        ConfigChanged();
        foreach (var p in _panels) p.Reload();
    }

    // ================= Página: Ventoinhas =================

    void BuildFansPage()
    {
        var page = new Panel { BackColor = Theme.Back };
        var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 38, BackColor = Theme.Back };
        _showHidden.Checked = _cfg.ShowHidden;
        _showHidden.ForeColor = Theme.Text;
        bottom.Controls.Add(_showHidden);
        bottom.Controls.Add(new Label
        {
            Text = "Dica: use Identificar para descobrir qual ventoinha é qual, e renomeie clicando no nome.",
            AutoSize = true, ForeColor = Theme.SubText, Margin = new Padding(16, 10, 0, 0)
        });
        page.Controls.Add(_fanList);
        page.Controls.Add(bottom);
        AddPage("Ventoinhas", page);

        foreach (var fan in _hw.Fans)
        {
            var p = new FanPanel(fan, _hw, _cfg, ConfigChanged) { Margin = new Padding(0, 0, 0, 14) };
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
        int w = _fanList.ClientSize.Width - _fanList.Padding.Horizontal - 4;
        _fanList.SuspendLayout();
        foreach (var p in _panels) p.SetWidth(Math.Max(600, w));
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
        var page = new Panel { BackColor = Theme.Back, Padding = new Padding(24, 0, 24, 18) };
        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 40, BackColor = Theme.Back };
        var win = new Segmented("1 min", "5 min", "10 min", "30 min", "60 min") { Margin = new Padding(0, 2, 0, 0) };
        int[] mins = { 1, 5, 10, 30, 60 };
        win.SelectedIndex = Math.Max(0, Array.IndexOf(mins, _cfg.ChartMinutes));
        win.SelectedIndexChanged += (_, _) => { _cfg.ChartMinutes = mins[win.SelectedIndex]; _saver.Request(); UpdateChartWindow(); };
        bar.Controls.Add(win);
        bar.Controls.Add(new Label { Text = "Clique na legenda para esconder uma linha · passe o mouse para ver os valores", AutoSize = true, ForeColor = Theme.SubText, Margin = new Padding(16, 10, 0, 0) });

        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 2, ColumnCount = 1, BackColor = Theme.Back };
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        Card Wrap(Control c) { var card = new Card { Dock = DockStyle.Fill, Padding = new Padding(10), Margin = new Padding(0, 6, 0, 6) }; c.Dock = DockStyle.Fill; card.Controls.Add(c); return card; }
        _tempChart.Source = _rpmChart.Source = _history;
        grid.Controls.Add(Wrap(_tempChart), 0, 0);
        grid.Controls.Add(Wrap(_rpmChart), 0, 1);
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

    List<TempSource> ChartTemps() => _hw.Temps.Where(t =>
        t.Sensor != null && !_cfg.SensorHidden(t.Id) && (_cfg.Sensors.TryGetValue(t.Id, out var p) && p.InChart is bool b ? b : _hw.DefaultChartTemps.Contains(t))).ToList();

    void RebuildChartSeries()
    {
        _tempChart.Series = new()
        {
            new("cpu", "CPU", Theme.Series[0]),
            new("gpu", "GPU", Theme.Series[1]),
        };
        int i = 2;
        foreach (var t in ChartTemps())
            _tempChart.Series.Add(new("t:" + t.Id, t.Label.Replace("Placa-mãe: ", ""), Theme.Series[i++ % Theme.Series.Length]));
        _rpmChart.Series = _hw.Fans.Where(f => f.RpmSensor != null && (f.Info.Visible || _showHidden.Checked))
            .Select((f, k) => new ChartSeries("rpm:" + f.Id, f.Info.Name, Theme.Series[k % Theme.Series.Length])).ToList();
        _tempChart.Invalidate(); _rpmChart.Invalidate();
    }

    // ================= Página: Sensores =================

    void BuildSensorsPage()
    {
        _sensors = new SensorsPage(_cfg, _hw, OnSensorsChanged);
        AddPage("Sensores", _sensors);
    }

    void OnSensorsChanged()
    {
        _hw.ApplySensorNames(_cfg);
        ConfigChanged();
        RebuildChartSeries();
        foreach (var p in _panels) p.RefreshSources();
    }

    // ================= Página: Configurações =================

    void BuildSettingsPage()
    {
        var page = new Panel { BackColor = Theme.Back, AutoScroll = true, Padding = new Padding(24, 0, 24, 18) };
        var stack = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, BackColor = Theme.Back };
        page.Controls.Add(stack);
        page.Resize += (_, _) => { foreach (Control c in stack.Controls) c.MinimumSize = new Size(Math.Max(560, page.ClientSize.Width - page.Padding.Horizontal - 4), 0); };

        var sectionColors = new[] { Theme.Sky, Theme.Blue, Theme.Red, Theme.Yellow, Theme.Orange, Theme.Teal, Theme.Lime, Theme.Slate };
        int sectionNo = 0;
        TableLayoutPanel Section(string title, string hint)
        {
            var sc = sectionColors[sectionNo++ % sectionColors.Length];
            var card = new Card { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(20, 16, 20, 14), Margin = new Padding(0, 0, 0, 14) };
            var t = new TableLayoutPanel { AutoSize = true, ColumnCount = 2, BackColor = Theme.Surface };
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 250));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            var head = new Label { Text = title, AutoSize = true, Font = Ui.Semi(11.5f), ForeColor = Theme.Text, Margin = new Padding(0, 0, 0, 2) };
            var sub = new Label { Text = hint, AutoSize = true, ForeColor = Theme.SubText, Margin = new Padding(0, 0, 0, 8) };
            t.Controls.Add(head); t.SetColumnSpan(head, 2);
            t.Controls.Add(sub); t.SetColumnSpan(sub, 2);
            card.Controls.Add(t);
            stack.Controls.Add(card);
            return t;
        }
        void RowOf(TableLayoutPanel t, string label, Control c, string? hint = null)
        {
            t.Controls.Add(new Label { Text = label, AutoSize = true, Margin = new Padding(0, 9, 10, 4), ForeColor = Theme.Text });
            if (hint == null) { c.Margin = new Padding(0, 4, 0, 4); t.Controls.Add(c); return; }
            var f = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0), BackColor = Theme.Surface };
            c.Margin = new Padding(0, 4, 8, 4);
            f.Controls.Add(c);
            f.Controls.Add(new Label { Text = hint, AutoSize = true, ForeColor = Theme.SubText, Margin = new Padding(0, 9, 0, 0) });
            t.Controls.Add(f);
        }
        ComboBox Combo(IEnumerable<string> items, int sel)
        {
            var c = new NiceCombo { Width = 220 };
            foreach (var i in items) c.Items.Add(i);
            c.SelectedIndex = Math.Max(0, sel);
            return c;
        }
        NumericUpDown Num(int min, int max, float val) => new()
        {
            Minimum = min, Maximum = max, Width = 70, Value = (decimal)Math.Clamp(val, min, max),
            BackColor = Theme.Surface2, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle
        };
        CheckBox Check(string text, bool on) => new() { Text = text, AutoSize = true, Checked = on, ForeColor = Theme.Text };

        var t1 = Section("Aparência", "Tema e o que aparece perto do relógio.");
        var theme = Combo(new[] { "Igual ao Windows", "Claro", "Escuro" }, (int)_cfg.Theme);
        theme.SelectedIndexChanged += (_, _) =>
        {
            _cfg.Theme = (ThemeMode)theme.SelectedIndex; _saver.Request();
            if (MessageBox.Show(this, "O tema muda depois de reiniciar o programa. Reiniciar agora?", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                Restart();
        };
        RowOf(t1, "Tema", theme);
        var tray = Combo(new[] { "Ícone de ventoinha", "Temperatura da CPU", "Temperatura da GPU", "A maior temperatura" }, (int)_cfg.TrayIcon);
        tray.SelectedIndexChanged += (_, _) => { _cfg.TrayIcon = (TrayIconMode)tray.SelectedIndex; _saver.Request(); _lastTrayKey = ""; RefreshUi(_hw.Latest, pushHistory: false); };
        RowOf(t1, "Ícone perto do relógio mostra", tray);

        var t2 = Section("Funcionamento", "Com que frequência os sensores são lidos.");
        int[] intervals = { 500, 1000, 2000, 3000 };
        var interval = Combo(new[] { "0,5 segundo", "1 segundo", "2 segundos", "3 segundos" }, Array.IndexOf(intervals, _cfg.IntervalMs));
        interval.SelectedIndexChanged += (_, _) =>
        {
            _cfg.IntervalMs = intervals[interval.SelectedIndex];
            ConfigChanged(); UpdateChartWindow();
        };
        RowOf(t2, "Atualizar a cada", interval);
        var auto = Check("Iniciar junto com o Windows (escondido perto do relógio)", false);
        try { auto.Checked = Autostart.IsEnabled(); } catch { }
        auto.CheckedChanged += (_, _) =>
        {
            bool ok = auto.Checked ? Autostart.Enable() : Autostart.Disable();
            if (!ok) Warn("Não foi possível alterar a inicialização automática.");
        };
        RowOf(t2, "Inicialização", auto);

        var t3 = Section("Segurança", "Vale sempre, em qualquer perfil. Avisos de outros sensores (VRM, chipset) ficam na aba Sensores.");
        var safety = Num(60, 100, _cfg.SafetyTemp);
        safety.ValueChanged += (_, _) => { _cfg.SafetyTemp = (float)safety.Value; ConfigChanged(); };
        RowOf(t3, "Tudo em 100% acima de", safety, "°C (CPU ou GPU)");
        var hyst = Num(2, 20, _cfg.SafetyHysteresis);
        hyst.ValueChanged += (_, _) => { _cfg.SafetyHysteresis = (float)hyst.Value; ConfigChanged(); };
        RowOf(t3, "Voltar ao normal quando cair", hyst, "°C abaixo do limite");

        var t4 = Section("Notificações", "Avisos que aparecem perto do relógio.");
        var nHot = Check("Avisar quando a CPU ou a GPU passar do limite", _cfg.NotifyHighTemp);
        nHot.CheckedChanged += (_, _) => { _cfg.NotifyHighTemp = nHot.Checked; _saver.Request(); };
        RowOf(t4, "Temperatura alta", nHot);
        var nStop = Check("Avisar se uma ventoinha parar de girar", _cfg.NotifyFanStop);
        nStop.CheckedChanged += (_, _) => { _cfg.NotifyFanStop = nStop.Checked; _saver.Request(); };
        RowOf(t4, "Ventoinha parada", nStop);

        var t5 = Section("Assistente de IA", "A IA monta perfis de ventoinha e analisa as sessões de jogo. Escolha qual IA usar.");
        var prov = new Segmented("Gemini (grátis)", "Claude", "IA local (Ollama)") { SelectedIndex = (int)_cfg.AiProvider };
        var provHint = new Label { AutoSize = true, MaximumSize = new Size(520, 0), ForeColor = Theme.SubText, Margin = new Padding(0, 2, 0, 6) };
        var keyBox = new TextBox { Width = 300, UseSystemPasswordChar = true, BackColor = Theme.Surface2, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle };
        var saveKey = new NiceButton("Salvar chave", NiceButton.Kind.Secondary);
        var clearKey = new NiceButton("Apagar", NiceButton.Kind.Ghost);
        var getKey = new NiceButton("Pegar chave", NiceButton.Kind.Ghost);
        getKey.Click += (_, _) =>
        {
            string url = _cfg.AiProvider == AiProvider.Claude ? "https://console.anthropic.com/settings/keys" : "https://aistudio.google.com/apikey";
            try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
        };
        var keyRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0), BackColor = Theme.Surface };
        keyBox.Margin = new Padding(0, 7, 8, 0);
        keyRow.Controls.AddRange(new Control[] { keyBox, saveKey, clearKey, getKey });
        // Lista com sugestões, mas dá para digitar outro nome. Já vem preenchido: não precisa mexer.
        var modelBox = new ComboBox { Width = 220, DropDownStyle = ComboBoxStyle.DropDown, FlatStyle = FlatStyle.Flat, BackColor = Theme.Surface2, ForeColor = Theme.Text };
        var modelHint = new Label { Text = "já vem preenchido, não precisa mudar", AutoSize = true, ForeColor = Theme.SubText, Margin = new Padding(8, 9, 0, 0) };
        var modelRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0), BackColor = Theme.Surface };
        modelRow.Controls.AddRange(new Control[] { modelBox, modelHint });
        bool loadingModel = false;
        var urlBox = new TextBox { Width = 220, Text = _cfg.OllamaUrl, BackColor = Theme.Surface2, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle };
        var test = new NiceButton("Testar", NiceButton.Kind.Secondary, Icon2.Spark);
        var testResult = new Label { AutoSize = true, MaximumSize = new Size(420, 0), ForeColor = Theme.SubText, Margin = new Padding(8, 9, 0, 0) };
        var testRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0), BackColor = Theme.Surface };
        testRow.Controls.AddRange(new Control[] { test, testResult });

        Label RowLabel(string text) => new() { Text = text, AutoSize = true, Margin = new Padding(0, 9, 10, 4), ForeColor = Theme.Text };
        // Posição fixa em cada célula: com linhas que somem e voltam (chave/endereço), a colocação automática
        // do TableLayoutPanel embaralhava rótulo e campo.
        int aiRow = t5.Controls.Count / 2 + 1;
        void Row2(Label l, Control c) { c.Margin = new Padding(0, 4, 0, 4); t5.Controls.Add(l, 0, aiRow); t5.Controls.Add(c, 1, aiRow); aiRow++; }
        var provLbl = RowLabel("Qual IA usar"); Row2(provLbl, prov);
        var hintLbl = RowLabel(""); Row2(hintLbl, provHint);
        var keyLbl = RowLabel("Chave da API"); Row2(keyLbl, keyRow);
        var modelLbl = RowLabel("Modelo"); Row2(modelLbl, modelRow);
        var urlLbl = RowLabel("Endereço do Ollama"); Row2(urlLbl, urlBox);
        var testLbl = RowLabel("Conferir"); Row2(testLbl, testRow);

        void ShowProvider()
        {
            var p = _cfg.AiProvider;
            bool hasKey = p != AiProvider.Local;
            keyLbl.Visible = keyRow.Visible = hasKey;
            urlLbl.Visible = urlBox.Visible = p == AiProvider.Local;
            modelBox.Enabled = p != AiProvider.Claude;
            loadingModel = true;
            modelBox.Items.Clear();
            modelBox.Items.AddRange(p switch
            {
                AiProvider.Claude => new object[] { AiClient.ClaudeModel },
                AiProvider.Local => new object[] { "llama3.2:3b", "qwen2.5:3b", "gemma3:4b", "qwen2.5:7b" },
                _ => new object[] { AiClient.DefaultGeminiModel, "gemini-flash-latest", "gemini-2.5-flash-lite", "gemini-2.5-flash" },
            });
            modelBox.Text = p switch { AiProvider.Claude => AiClient.ClaudeModel, AiProvider.Local => _cfg.OllamaModel, _ => _cfg.GeminiModel };
            loadingModel = false;
            keyBox.Text = "";
            keyBox.PlaceholderText = AiKeyStore.Has(_cfg, p) ? "•••••••• (chave salva)" : p == AiProvider.Claude ? "sk-ant-…" : "AIza…";
            provHint.Text = p switch
            {
                AiProvider.Claude => "Claude, da Anthropic. Crie a chave em console.anthropic.com → API Keys (precisa colocar créditos; cada uso custa alguns centavos de dólar).",
                AiProvider.Local => "Roda no seu próprio PC, sem internet e de graça. Instale o Ollama (ollama.com) e baixe um modelo no Prompt de Comando, ex.: ollama pull llama3.2:3b. Com uma placa de vídeo de 4 GB, prefira modelos pequenos (3B); é mais lento e menos esperto que os da internet.",
                _ => "Gemini, do Google. A chave é grátis: entre em aistudio.google.com com sua conta Google → Get API key → Create API key. O plano grátis tem limite de pedidos por minuto e por dia, que sobra para este uso."
            };
            testResult.Text = "";
        }
        ShowProvider();

        prov.SelectedIndexChanged += (_, _) => { _cfg.AiProvider = (AiProvider)prov.SelectedIndex; _saver.Request(); ShowProvider(); };
        modelBox.TextChanged += (_, _) =>
        {
            if (!modelBox.Enabled || loadingModel) return;
            var v = modelBox.Text.Trim();
            if (_cfg.AiProvider == AiProvider.Local) _cfg.OllamaModel = v.Length > 0 ? v : AiClient.DefaultLocalModel;
            else if (_cfg.AiProvider == AiProvider.Gemini) _cfg.GeminiModel = v.Length > 0 ? v : AiClient.DefaultGeminiModel;
            _saver.Request();
        };
        urlBox.TextChanged += (_, _) => { _cfg.OllamaUrl = string.IsNullOrWhiteSpace(urlBox.Text) ? AiClient.DefaultLocalUrl : urlBox.Text.Trim(); _saver.Request(); };
        saveKey.Click += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(keyBox.Text)) return;
            AiKeyStore.Save(_cfg, _cfg.AiProvider, keyBox.Text.Trim()); _saver.Request();
            keyBox.Text = ""; keyBox.PlaceholderText = "•••••••• (chave salva)";
        };
        clearKey.Click += (_, _) => { AiKeyStore.Clear(_cfg, _cfg.AiProvider); _saver.Request(); ShowProvider(); };
        test.Click += async (_, _) =>
        {
            if (!string.IsNullOrWhiteSpace(keyBox.Text)) saveKey.PerformClick();
            var ai = AiSettings.From(_cfg);
            if (ai.Missing is string miss) { testResult.ForeColor = Theme.Warn; testResult.Text = miss; return; }
            test.Enabled = false; testResult.ForeColor = Theme.SubText; testResult.Text = "Testando… (pode levar até 1 minuto)";
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(ai.Provider == AiProvider.Local ? 5 : 2));
                var answer = await Task.Run(() => AiClient.AskTextAsync(ai, "Responda em português do Brasil, em no máximo 8 palavras.", "Diga que a conexão funcionou.", cts.Token));
                testResult.ForeColor = Theme.Good; testResult.Text = $"Funcionando ({ai.Display}): {answer}";
            }
            catch (Exception ex) { AiClient.LogError(ex, ai); testResult.ForeColor = Theme.Danger; testResult.Text = AiClient.FriendlyError(ex, ai); }
            finally { test.Enabled = true; }
        };

        var t6 = Section("Celular", "Controle o PC pelo app Android na mesma rede Wi-Fi.");
        var remote = new RemotePanel(_cfg, _remote, () => _saver.Request());
        t6.Controls.Add(remote); t6.SetColumnSpan(remote, 2);

        var t7 = Section("Backup", "Salve ou restaure todos os perfis e ajustes.");
        var btns = new FlowLayoutPanel { AutoSize = true, WrapContents = true, Margin = new Padding(0), BackColor = Theme.Surface };
        var exp = Theme.FlatButton("Exportar…"); var imp = Theme.FlatButton("Importar…");
        var folder = Theme.FlatButton("Abrir pasta"); var reset = new NiceButton("Restaurar padrões", NiceButton.Kind.Danger);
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
        RowOf(t7, "Configurações", btns);

        var t8 = Section("Sobre", $"Central do PC · versão {AppInfo.Version}");
        var about = new Label
        {
            AutoSize = true, ForeColor = Theme.SubText, Margin = new Padding(0, 0, 0, 4),
            Text = (string.IsNullOrEmpty(_hw.BoardName) ? "" : $"Placa-mãe: {_hw.BoardName}\n") +
                   $"{_hw.Fans.Count} canais de ventoinha · {_hw.Temps.Count(x => x.Sensor != null)} sensores de temperatura\n" +
                   "Usa LibreHardwareMonitor + driver PawnIO."
        };
        t8.Controls.Add(about); t8.SetColumnSpan(about, 2);
        var shots = new NiceButton("Salvar imagens de todas as abas", NiceButton.Kind.Secondary, Icon2.Copy) { Margin = new Padding(0, 6, 0, 0) };
        shots.Click += (_, _) => SaveScreenshots();
        t8.Controls.Add(shots); t8.SetColumnSpan(shots, 2);
        var shotsHint = new Label { AutoSize = true, ForeColor = Theme.SubText, Margin = new Padding(0, 4, 0, 0), Text = "Também funciona com a tecla F12. As imagens vão para a Área de Trabalho, na pasta CentralDoPC-prints." };
        t8.Controls.Add(shotsHint); t8.SetColumnSpan(shotsHint, 2);

        AddPage("Configurações", page);
    }

    // ================= Ícone da bandeja =================

    void BuildTray()
    {
        _tray.Icon = MakeFanIcon(16);
        _tray.Text = "Central do PC";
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
            menu.Items.Add(new ToolStripMenuItem(_paused ? "Retomar controle" : "Pausar (devolver à BIOS)", null, (_, _) => SetPaused(!_paused)));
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
        var chartTemps = ChartTemps();

        if (pushHistory)
        {
            _sample.Clear();
            _sample["cpu"] = c;
            _sample["gpu"] = g;
            foreach (var t in chartTemps) _sample["t:" + t.Id] = snap.Temps.GetValueOrDefault(t.Id);
            foreach (var f in snap.Fans) _sample["rpm:" + f.Id] = f.Rpm;
            _history.Push(_sample);
            _sessions.OnSnapshot(snap);
        }

        string cs = c is null ? "—" : $"{c:0} °C", gs = g is null ? "—" : $"{g:0} °C";
        string tip = $"CPU {cs} · GPU {gs} · {_cfg.ActiveProfile}" + (snap.Paused ? " (pausado)" : "") + (snap.SafetyActive ? " · SEGURANÇA" : "");
        if (tip.Length > 127) tip = tip[..127];
        if (tip != _lastTip) { _tray.Text = tip; _lastTip = tip; }
        UpdateTrayIcon(snap);
        if (pushHistory) _remote.Publish(snap);

        int withRpm = _hw.Fans.Count(f => f.RpmSensor != null);
        if (withRpm != _fansWithRpm) { _fansWithRpm = withRpm; RebuildChartSeries(); }

        if (!Visible || WindowState == FormWindowState.Minimized) return;
        _gCpu.Value = c; _gGpu.Value = g;
        float? board = null; string boardName = "PLACA", boardSub = "";
        // Medidor PLACA: o sensor mais quente da placa-mãe (SSD/HD e sensores ocultos ficam de fora)
        foreach (var t in _hw.Temps)
            if (t.Sensor != null && SensorNames.IsBoard(t.Sensor.Hardware) && !_cfg.SensorHidden(t.Id)
                && snap.Temps.TryGetValue(t.Id, out var bv) && bv is float v && !float.IsNaN(v) && v > 0 && (board == null || v > board)) { board = v; boardSub = ShortName(t.Label); }
        _gCpu.SetSub("Tctl"); _gGpu.SetSub("Núcleo");
        _gBoard.Value = board; _gBoard.Caption = boardName; _gBoard.SetSub(boardSub);
        string sub = $"Perfil {_cfg.ActiveProfile}" + (string.IsNullOrEmpty(_hw.BoardName) ? "" : $" · {_hw.BoardName}");
        if (_subtitle.Text != sub) _subtitle.Text = sub;
        if (snap.SafetyActive) { _status.Text = "Temperatura alta · tudo em 100%"; _status.Color = Theme.Danger; }
        else if (snap.Paused) { _status.Text = "Pausado · BIOS no controle"; _status.Color = Theme.Warn; }
        else if (snap.Fans.Any(f => f.Calibrating)) { _status.Text = "Calibrando ventoinha…"; _status.Color = Theme.Accent; }
        else if (_hw.BoardChipMissing) { _status.Text = "Placa-mãe não lida · feche outros programas"; _status.Color = Theme.Warn; }
        else { _status.Text = "Tudo funcionando"; _status.Color = Theme.Good; }

        if (_pages["Ventoinhas"].page.Visible)
            foreach (var p in _panels) if (p.Visible) p.RefreshReadings(snap);
        if (_pages["Gráficos"].page.Visible) { _tempChart.Invalidate(); _rpmChart.Invalidate(); }
        if (_pages["Sensores"].page.Visible) _sensors?.RefreshValues(snap);
        if (_pages["Sessões"].page.Visible && _sessions.Current != null) _sessionsPage?.RefreshState();
    }

    void ShowBalloon(int ms, string title, string text, ToolTipIcon icon, bool toSessions)
    {
        _balloonToSessions = toSessions;
        _tray.ShowBalloonTip(ms, title, text, icon);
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
        if (_paused != paused) SetPaused(paused);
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
        _sessions.Dispose();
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
                _tray.ShowBalloonTip(3000, "Central do PC",
                    "Continuo funcionando perto do relógio. Botão direito no ícone → Sair para fechar.", ToolTipIcon.Info);
                _closeTipShown = true;
            }
            return;
        }
        _ocPage?.Shutdown();
        if (_noSave) _saver.Cancel(); else _saver.Flush();
        _sessions.Dispose();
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
            StartPosition = FormStartPosition.CenterParent, ClientSize = new Size(380, 130), Font = Ui.F(9f),
            BackColor = Theme.Back, ForeColor = Theme.Text, ShowInTaskbar = false
        };
        var l = new Label { Text = label, AutoSize = true, Location = new Point(16, 16) };
        var t = new TextBox { Text = value, Location = new Point(16, 42), Width = 348, BackColor = Theme.Surface2, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle };
        var ok = new NiceButton("OK", NiceButton.Kind.Primary) { DialogResult = DialogResult.OK, Location = new Point(204, 86), Width = 76 };
        var cancel = new NiceButton("Cancelar") { DialogResult = DialogResult.Cancel, Location = new Point(288, 86), Width = 76 };
        f.Controls.AddRange(new Control[] { l, t, ok, cancel });
        f.AcceptButton = ok; f.CancelButton = cancel;
        f.HandleCreated += (_, _) => AppInfo.StyleTitleBar(f);
        return f.ShowDialog(owner) == DialogResult.OK ? t.Text.Trim() : null;
    }
}
