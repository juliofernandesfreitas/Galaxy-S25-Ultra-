using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace ControleVentoinhas;

public partial class MainForm : Form, IRemoteHost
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
    bool _historySaved;
    /// <summary>Grava o histórico dos gráficos uma vez ao fechar (reabre com a última hora).</summary>
    void SaveHistory() { if (_historySaved) return; _historySaved = true; _history.Save(_cfg.IntervalMs); }
    readonly RemoteServer _remote;
    readonly List<FanPanel> _panels = new();

    // Menu lateral
    readonly NiceCombo _profile = new();
    readonly NiceButton _pause = new("Pausar", NiceButton.Kind.Secondary, Icon2.Pause);
    readonly NiceButton _ai = new("Assistente IA", NiceButton.Kind.Primary, Icon2.Spark);
    readonly NiceButton _diag = new("Diagnóstico", NiceButton.Kind.Secondary, Icon2.Search);

    // Barra de cima (tema CyberHUD)
    readonly Panel _top = new() { Dock = DockStyle.Top, Height = 64 };
    string _sysLine = "", _currentPage = "";
    readonly Gauge _gCpu = new() { Caption = "CPU", Tile = true }, _gGpu = new() { Caption = "GPU", Tile = true }, _gBoard = new() { Caption = "PLACA", Tile = true };
    readonly Pill _status = new();
    readonly HudTitle _telTitle = new("Telemetria orbital", " ") { Dock = DockStyle.Top, Dot = Theme.Good, Badge = "LHM · PAWNIO" };
    readonly ChassisView _chassis = new() { Dock = DockStyle.Fill };
    readonly FlowLayoutPanel _profileChips = new() { Dock = DockStyle.Fill, WrapContents = false, AutoScroll = false, BackColor = Theme.Surface, Margin = new Padding(0) };
    readonly Pill _statMin = new(), _statAvg = new(), _statMax = new();
    float[] _statBuf = Array.Empty<float>();

    // Páginas
    readonly Panel _content = new() { Dock = DockStyle.Fill };
    readonly Dictionary<string, (NavItem btn, Control page)> _pages = new();
    readonly FlowLayoutPanel _fanList = new() { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(0), Margin = new Padding(0) };
    // Aba Ventoinhas: página inteira rola; colunas posicionadas em LayoutFansPage
    Panel? _fansPage;
    Card? _telCard, _flowCard, _presetsCard, _miniCard, _loadCard;
    Label? _fansHint;
    bool _fansLayout;
    readonly HistoryChart _miniChart = new() { Title = "Telemetria térmica multi-canal (60s)", Unit = "°", MinRange = 10, Dock = DockStyle.Fill };
    readonly LoadBars _loadBars = new() { Dock = DockStyle.Fill };
    readonly CheckBox _showHidden = new() { Text = "Mostrar ventoinhas ocultas", AutoSize = true, Margin = new Padding(0, 9, 0, 0) };
    readonly HistoryChart _tempChart = new() { Title = "1. Temperaturas (°C)", Unit = "°", MinRange = 10, Dock = DockStyle.Fill };
    readonly HistoryChart _rpmChart = new() { Title = "2. Rotação das ventoinhas (RPM)", Unit = "", MinRange = 500, FixedMin = 0, Dock = DockStyle.Fill };
    SensorsPage? _sensors;
    readonly SessionController _sessions;
    readonly EventTimeline _timeline;
    TimelinePage? _timelinePage;
    SessionsPage? _sessionsPage;
    GpuOcPage? _ocPage;
    readonly EnergyTracker _energy;
    readonly CoolingHealth _saude;
    SaudePage? _saudePage;
    readonly ClimaService _clima;
    EnergyPage? _energyPage;
    GabinetePage? _gabPage;
    /// <summary>Aba que abre ao clicar no balão de aviso (null = só mostra a janela).</summary>
    string? _balloonPage;
    const string UpdatePage = "\u0001atualizar";
    readonly System.Windows.Forms.Timer _updTimer = new() { Interval = 60_000 };
    readonly DateTime _startedAt = DateTime.UtcNow;
    bool _updBusy;
    Label? _updState;
    NiceButton? _updBtn;
    // Campos das Configurações e dos Gráficos que o celular também muda
    static readonly int[] Intervals = { 250, 500, 1000, 2000, 3000 };
    static readonly int[] ChartWindows = { 1, 5, 10, 30, 60 };
    Segmented? _chartWin;
    ComboBox? _setInterval, _setTheme, _setCpuShown;
    NumericUpDown? _setCpuOffset;
    NumericUpDown? _setSafety, _setHyst;
    CheckBox? _setHot, _setStop, _setAuto;
    /// <summary>Mudança feita pelo celular: os eventos dos campos não gravam de novo nem perguntam nada.</summary>
    bool _remoteSync;
    readonly ThemeMode _themeAtStart;

    public MainForm(AppConfig cfg, HardwareService hw, bool startHidden, string? startPage = null)
    {
        _cfg = cfg; _hw = hw; _startHidden = startHidden;
        StartupLog.Run("historico", () => _history.Load(cfg.IntervalMs));   // a última hora dos gráficos, de antes de reabrir
        _themeAtStart = cfg.Theme;
        _saver = StartupLog.Run("config.salvamento", () => new ConfigSaver(cfg));
        _remote = StartupLog.Run("remoto.criar", () => new RemoteServer(_cfg, _hw, this, () => _saver.Request(), () => _saver.Flush()));
        _remote.GamePid = () => _sessions?.Current?.Pid;
        _sessions = StartupLog.Run("sessoes", () => new SessionController(_cfg, _hw));
        _timeline = StartupLog.Run("linha-do-tempo", () => new EventTimeline(_cfg, _hw, _sessions, _remote.Fps));
        _remote.Timeline = _timeline;
        _energy = StartupLog.Run("energia", () => new EnergyTracker(_cfg, _hw));
        _clima = StartupLog.Run("clima", () => new ClimaService(_cfg, _hw));
        _saude = StartupLog.Run("saude", () => new CoolingHealth(_cfg, _hw, _energy, () => _cfg.Clima.Enabled ? _clima.Last?.Temp : null));
        _remote.Saude = _saude;
        Text = "Central do PC";
        Font = Ui.F(9f);
        ClientSize = new Size(1360, 860);
        MinimumSize = new Size(1100, 680);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Theme.Back;
        ForeColor = Theme.Text;
        Icon = MakeFanIcon(32);
        DoubleBuffered = true;

        StartupLog.Run("BuildLayout", BuildLayout);
        StartupLog.Run("BuildFansPage", BuildFansPage);
        _gabPage = StartupLog.Run("GabinetePage", () => new GabinetePage(_cfg, _hw, _history, () => _saver.Request()));
        AddPage("Gabinete", _gabPage);
        StartupLog.Run("BuildChartsPage", BuildChartsPage);
        _timelinePage = StartupLog.Run("TimelinePage", () => new TimelinePage(_cfg, _timeline, () => _saver.Request()));
        AddPage("Linha do tempo", _timelinePage);
        foreach (var chart in new[] { _tempChart, _rpmChart, _miniChart })
        {
            chart.Marks = from => _cfg.Timeline.Enabled ? _timeline.Marks(from) : Enumerable.Empty<TimelineEvent>();
            chart.MarkClicked += OpenTimeline;
        }
        StartupLog.Run("BuildSensorsPage", BuildSensorsPage);
        _sessionsPage = StartupLog.Run("SessionsPage", () => new SessionsPage(_cfg, _hw, _sessions, () => _saver.Request()));
        AddPage("Sessões", _sessionsPage);
        _energyPage = StartupLog.Run("EnergyPage", () => new EnergyPage(_cfg, _hw, _energy, _history, () => _saver.Request()));
        AddPage("Energia", _energyPage);
        _saudePage = StartupLog.Run("SaudePage", () => new SaudePage(_saude, () => _saver.Request()));
        AddPage("Saúde", _saudePage);
        _ocPage = StartupLog.Run("GpuOcPage", () => new GpuOcPage(_cfg, _hw, () => _saver.Request(), ApplyGpuFanCurve));
        AddPage("Overclock", _ocPage);
        StartupLog.Run("BuildRgbPage", BuildRgbPage);
        // Antes de qualquer jogo abrir: se o PC travou com overclock da última vez, volta ao padrão e registra.
        string? ocMsg = hw.Preview ? null : StartupLog.Run("overclock.recuperacao", _ocPage.CheckLastRun);
        StartupLog.Run("BuildSettingsPage", BuildSettingsPage);
        StartupLog.Run("VersionsPage", () => AddPage("Versões", new VersionsPage()));
        ShowPage(startPage != null && _pages.ContainsKey(startPage) ? startPage : "Ventoinhas");
        Shown += (_, _) =>
        {
            ActiveControl = null;
            StartupLog.Mark("MainForm.Shown");
            StartRuntime();
            if (ocMsg != null)
            {
                string m = ocMsg; ocMsg = null;
                BeginInvoke(() => MessageBox.Show(this, m, "Overclock da placa de vídeo", MessageBoxButtons.OK, MessageBoxIcon.Warning));
            }
            if (!_hw.Preview && _hw.BoardChipMissing)
                BeginInvoke(() => MessageBox.Show(this,
                    "Não consegui ler o chip da placa-mãe, então as ventoinhas do gabinete e os sensores da placa não aparecem.\n\n" +
                    "Quase sempre é outro programa usando o chip ao mesmo tempo. Feche a versão antiga deste programa (ícone perto do relógio → Sair), " +
                    "o HWiNFO, o Armoury Crate/AI Suite ou o FanControl, e abra este de novo.",
                    "Placa-mãe não encontrada", MessageBoxButtons.OK, MessageBoxIcon.Warning));
        };

        StartupLog.Run("BuildTray", BuildTray);
        // O exe mudou de nome (CentralDoPC.exe): se a inicialização com o Windows está ligada, aponta para o exe atual.
        if (!hw.Preview) Task.Run(() =>
        {
            try { StartupLog.Run("atalhos", () => { if ((Installer.IsInstalled || Installer.InstalledVersion() == null) && Autostart.IsEnabled()) Autostart.Enable(); }); } catch { }
            // A tarefa "antes do login" também aponta para o exe e para a pasta deste usuário: atualiza depois de atualizar o programa
            try { StartupLog.Run("prelogin", () => { if (!Program.BeforeLogin && PreLogin.IsEnabled()) PreLogin.Enable(); }); } catch { }
        });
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
            _hw.ReadAllSensors = _sessions.Current != null || _pages["Sensores"].page.Visible || Watching;
            _ocPage?.OnGameChanged(_sessions.Current is { Pid: not null } cur ? cur.Exe : null);
            if (_sessions.Current is { } rec && rec.Pid != null)
                ShowBalloon(3000, "Gravando datalog", $"{rec.Name}: as temperaturas desta sessão estão sendo gravadas.", ToolTipIcon.Info, "Sessões");
        };
        _sessions.Finished += r =>
        {
            _energy.AddGame(r);
            if (_energyPage is { Visible: true }) _energyPage.RefreshSummary();
            int n = r.Problems;
            ShowBalloon(6000, $"{r.Name}: sessão analisada",
                n == 0 ? $"{r.Duration} gravados. Tudo certo, nada fora do normal." : $"{r.Duration} gravados. {n} ponto(s) de atenção: clique para ver as recomendações.",
                r.Findings.Any(f => f.Level == 2) ? ToolTipIcon.Warning : ToolTipIcon.Info, "Sessões");
        };
        _energy.Warn += (title, text) => ShowBalloon(7000, title, text, ToolTipIcon.Warning, "Energia");
        _energy.PrefsChanged += () => _saver.Request();
        _saude.PrefsChanged += () => _saver.Request();
        _saude.Warn += (title, text) => ShowBalloon(9000, title, text, ToolTipIcon.Warning, "Saúde");
        _saude.TestFinished += (title, text) => ShowBalloon(9000, title, text, ToolTipIcon.Info, "Saúde");
        _tray.BalloonTipClicked += (_, _) =>
        {
            if (_balloonPage == UpdatePage) { ApplyUpdateNow(); return; }
            if (_balloonPage is string bp && _pages.ContainsKey(bp)) { ShowWindow(); ShowPage(bp); }
        };
        // Atualização automática: confere a cada minuto se já está na hora de procurar (a cada 6 horas)
        // e, com a versão nova baixada, instala sozinha quando o PC estiver parado
        _updTimer.Tick += (_, _) =>
        {
            var u = _cfg.Update;
            if (Program.BeforeLogin || !u.Auto || !Installer.IsInstalled || (DateTime.UtcNow - _startedAt).TotalMinutes < 2) return;
            if (Installer.Pending() != null) { ApplyWhenIdle(); return; }
            if (u.LastCheck is DateTime last && last <= DateTime.Now && (DateTime.Now - last).TotalHours < 6) return;
            _ = CheckUpdatesAsync(manual: false);
        };
        if (!hw.Preview) { _updTimer.Start(); StartupLog.Run("menu.celular", InitPhoneMenu); }
        if (Program.JustUpdated)
        {
            // Reabriu sozinho depois de atualizar: avisa (também quando abre perto do relógio)
            var once = new System.Windows.Forms.Timer { Interval = 2500 };
            once.Tick += (_, _) =>
            {
                once.Stop(); once.Dispose();
                ShowBalloon(6000, "Central do PC atualizada", $"Agora na versão {AppInfo.Version}. Já reabri sozinho e as ventoinhas continuam no perfil {_cfg.ActiveProfile}.", ToolTipIcon.Info, null);
            };
            once.Start();
        }
        _tray.BalloonTipClosed += (_, _) => _balloonPage = null;

        if (ocMsg != null && _startHidden) _tray.ShowBalloonTip(8000, "Overclock desligado", ocMsg, ToolTipIcon.Warning);
        if (_ocPage != null) _ocPage.Notify += (title, text) => _tray.ShowBalloonTip(5000, title, text, ToolTipIcon.Info);
        if (!hw.Preview) SystemEvents.SessionEnding += OnSessionEnding;
        StartupLog.Run("primeira.leitura.ui", () => RefreshUi(_hw.Latest, pushHistory: false));
        _clima.Changed += () => OnUi(ShowClima);
        ShowClima();
    }

    void OnSessionEnding(object? sender, SessionEndingEventArgs e)
    {
        _hw.Shutdown();
        _ocPage?.Shutdown(); StopRgb(); _timeline.Dispose(); _saude.Dispose();
        _sessions.Dispose(); _energy.Save(); SaveHistory(); _saver.Flush();
    }

    bool _runtimeStarted;
    internal bool RuntimeStarted => _runtimeStarted;
    void StartRuntime()
    {
        if (_runtimeStarted || _exiting || IsDisposed) return;
        _runtimeStarted = true;
        if (!_hw.Preview)
        {
            StartupLog.Run("ventoinhas.inicio", () => _hw.Start(ControlPlan.From(_cfg, _hw)));
            StartupLog.Run("clima.inicio", _clima.Start);
            if (_cfg.RemoteEnabled) _ = StartRemote();
        }
        if (Environment.GetCommandLineArgs().Contains("--janela-nova")) OpenNewWindow();
        StartupLog.Mark(_startHidden ? "pronto.oculto" : "pronto.visivel");
    }

    async Task StartRemote()
    {
        try { await _remote.StartWithRetryAsync(); }
        catch (Exception ex) { StartupLog.Error("remoto", ex); }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        AppInfo.StyleTitleBar(this);
        StartupLog.Write("MainForm.HandleCreated");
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
        try { if (IsHandleCreated && !IsDisposed) BeginInvoke(() => { if (!Disposing && !IsDisposed && !_exiting) a(); }); } catch { }
    }

    // ================= Estrutura: barra de cima + barra de abas embaixo (tema CyberHUD) =================

    void BuildLayout()
    {
        // ----- Barra de cima: marca, status, perfil ativo, pausar e assistente -----
        _top.BackColor = Theme.Sidebar;
        _top.Paint += (_, e) =>
        {
            var g = e.Graphics;
            Ui.Smooth(g);
            using (var line = new Pen(Theme.HudBorder)) g.DrawLine(line, 0, _top.Height - 1, _top.Width, _top.Height - 1);
            var lr = new RectangleF(16.5f, 13.5f, 36, 36);
            using (var lp = Ui.Round(lr, 9))
            {
                using (var lb = new SolidBrush(Theme.Mix(Theme.Surface2, Theme.Accent, .16f))) g.FillPath(lb, lp);
                using (var lpen = new Pen(Theme.Alpha(Theme.Accent, 200), 1.4f)) g.DrawPath(lpen, lp);
            }
            Ui.DrawIcon(g, Icon2.Fan, new RectangleF(25, 22, 19, 19), Theme.Accent, 1.7f);
            using var tf = Ui.Hud(13f);
            var tsz = TextRenderer.MeasureText("CENTRAL DO PC", tf);
            TextRenderer.DrawText(g, "CENTRAL DO PC", tf, new Point(62, 12), Theme.Text);
            using var vf = Ui.Mono(7f);
            string vt = "v" + AppInfo.Version;
            var vs = TextRenderer.MeasureText(vt, vf);
            var vr = new RectangleF(62 + tsz.Width + 4.5f, 14.5f, vs.Width + 6, 17);
            using (var vp = Ui.Round(vr, 4))
            {
                using (var vb = new SolidBrush(Theme.Alpha(Theme.Accent, 30))) g.FillPath(vb, vp);
                using (var vpen = new Pen(Theme.Alpha(Theme.Accent, 150))) g.DrawPath(vpen, vp);
            }
            TextRenderer.DrawText(g, vt, vf, Rectangle.Round(vr), Theme.Accent, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            using var sf = Ui.Mono(7.25f, false);
            TextRenderer.DrawText(g, _sysLine, sf, new Rectangle(65, 38, Math.Max(40, BrandWidth - 8), 16), Theme.SubText, TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
        };

        // Perfil ativo (caixa no meio)
        var profBox = new Panel { BackColor = Theme.Sidebar, Height = 40 };
        var profFlow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, BackColor = Theme.Sidebar, Location = new Point(1, 1), Padding = new Padding(10, 0, 4, 0) };
        var cap = new Label { Text = "PERFIL ATIVO", AutoSize = true, Font = Ui.Mono(7.5f), ForeColor = Theme.Accent, BackColor = Theme.Sidebar, Margin = new Padding(0, 12, 10, 0) };
        _profile.Width = 180; _profile.Margin = new Padding(0, 6, 6, 0);
        _profile.BackColor = Theme.Surface2; _profile.ForeColor = Theme.Text; _profile.Font = Ui.F(9.5f);
        var add = new NiceButton("Novo", NiceButton.Kind.Ghost, Icon2.Plus) { Font = Ui.Semi(8.5f), Height = 28 };
        var ren = new NiceButton("", NiceButton.Kind.Ghost, Icon2.Edit) { Height = 28 };
        var del = new NiceButton("", NiceButton.Kind.Ghost, Icon2.Trash) { Height = 28 };
        foreach (var b in new[] { add, ren, del }) b.Margin = new Padding(0, 5, 2, 0);
        profFlow.Controls.AddRange(new Control[] { cap, _profile, add, ren, del });
        profBox.Controls.Add(profFlow);
        profBox.Paint += (_, e) =>
        {
            Ui.Smooth(e.Graphics);
            using var path = Ui.Round(new RectangleF(0.5f, 0.5f, profBox.Width - 1.5f, profBox.Height - 1.5f), 9);
            using var pen = new Pen(Theme.Alpha(Theme.Accent, 110), 1.2f);
            e.Graphics.DrawPath(pen, path);
        };

        _ai.Height = 34; _ai.Radius = 9; _ai.Margin = new Padding(0);
        _pause.Height = 34; _pause.Margin = new Padding(0);
        _diag.Height = 34; _diag.Radius = 9; _diag.Margin = new Padding(0);
        _status.Margin = new Padding(0);
        _top.Controls.AddRange(new Control[] { _status, profBox, _pause, _diag, _ai });
        var tip = new ToolTip();
        tip.SetToolTip(add, "Novo perfil (cópia do atual)");
        tip.SetToolTip(ren, "Renomear perfil");
        tip.SetToolTip(del, "Excluir perfil");
        tip.SetToolTip(_pause, "Devolve todas as ventoinhas para a BIOS temporariamente");
        tip.SetToolTip(_ai, "Diga o que vai fazer (jogar, renderizar, dormir…) e a IA monta um perfil para você");
        tip.SetToolTip(_diag, "Diagnóstico com um toque: temperaturas, discos, RAM, drivers e sistema, com a lista do que melhorar");

        void LayoutTop()
        {
            int w = _top.ClientSize.Width;
            _ai.Location = new Point(w - 16 - _ai.Width, 15);
            _diag.Location = new Point(_ai.Left - 8 - _diag.Width, 15);
            _pause.Location = new Point(_diag.Left - 8 - _pause.Width, 15);
            _status.Visible = true;
            _status.Location = new Point(62 + BrandWidth + 10, 20);
            cap.Visible = true;
            profBox.Size = new Size(profFlow.PreferredSize.Width + 2, 40);
            int right = _pause.Left - 16;
            int x = Math.Max(_status.Right + 16, (w - profBox.Width) / 2);
            if (x + profBox.Width > right)
            {
                cap.Visible = false;
                profBox.Size = new Size(profFlow.PreferredSize.Width + 2, 40);
                x = Math.Max(_status.Right + 16, Math.Min((w - profBox.Width) / 2, right - profBox.Width));
                if (x + profBox.Width > right) { _status.Visible = false; x = Math.Max(62 + BrandWidth + 10, right - profBox.Width); }
            }
            profBox.Location = new Point(x, 12);
            _top.Invalidate();
        }
        _top.Resize += (_, _) => LayoutTop();
        _status.Resize += (_, _) => LayoutTop();
        _pause.Resize += (_, _) => LayoutTop();
        _ai.Resize += (_, _) => LayoutTop();
        _diag.Resize += (_, _) => LayoutTop();

        // ----- Barra de abas embaixo -----
        var dock = new Panel { Dock = DockStyle.Bottom, Height = 88, BackColor = Theme.Back };
        var dockPill = new Panel { BackColor = Theme.Sidebar };
        dockPill.Paint += (_, e) =>
        {
            var g = e.Graphics;
            Ui.PaintHud(g, dockPill);
            Ui.Smooth(g);
            var r = new RectangleF(0.5f, 0.5f, dockPill.Width - 1.5f, dockPill.Height - 1.5f);
            using var path = Ui.Round(r, 16);
            using (var b = new SolidBrush(Theme.Sidebar)) g.FillPath(b, path);
            using (var pen = new Pen(Theme.Alpha(Theme.Accent, 80))) g.DrawPath(pen, path);
        };
        int nx = 10;
        foreach (var (name, icon) in new[] { ("Ventoinhas", Icon2.Fan), ("Gabinete", Icon2.Eye), ("Gráficos", Icon2.Chart), ("Linha do tempo", Icon2.Clock), ("Sensores", Icon2.Thermo), ("Sessões", Icon2.Play), ("Energia", Icon2.Plug), ("Saúde", Icon2.Heart), ("Overclock", Icon2.Bolt), ("RGB", Icon2.Bulb), ("Configurações", Icon2.Gear), ("Versões", Icon2.Tag) })
        {
            var b = new NavItem(name, icon) { Tint = NavTint(name), Location = new Point(nx, 6) };
            if (name is "Configurações" or "Linha do tempo") b.Width = 104;
            b.Click += (_, _) => ShowPage(name);
            dockPill.Controls.Add(b);
            _pages[name] = (b, null!);
            nx += b.Width + 4;
        }
        dockPill.Size = new Size(nx + 6, 78);
        dock.Controls.Add(dockPill);
        dock.Resize += (_, _) => { dockPill.Location = new Point(Math.Max(0, (dock.ClientSize.Width - dockPill.Width) / 2), 4); dockPill.Invalidate(true); };
        Ui.HudBackground(dock);

        var main = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Back };
        main.Controls.Add(_content);
        _content.BackColor = Theme.Back;
        Ui.HudBackground(_content);
        Controls.Add(main);
        Controls.Add(dock);
        Controls.Add(_top);
        LayoutTop();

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
            RenameProfile(_cfg.Active, name.Trim());
        };
        del.Click += (_, _) =>
        {
            if (_cfg.Profiles.Count <= 1) { Warn("Precisa existir pelo menos um perfil."); return; }
            if (MessageBox.Show(this, $"Excluir o perfil \"{_cfg.ActiveProfile}\"?", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            DeleteProfile(_cfg.Active);
        };
        _pause.Click += (_, _) => SetPaused(!_paused);
        _ai.Click += (_, _) => OpenAssistant();
        _diag.Click += (_, _) => OpenDiagnostics();
    }

    void SetPaused(bool paused)
    {
        _paused = paused;
        _hw.Paused = paused;
        _pause.Text = paused ? "Retomar controle" : "Pausar";
        _pause.Glyph = paused ? Icon2.Play : Icon2.Pause;
        _pause.Style = paused ? NiceButton.Kind.Danger : NiceButton.Kind.Secondary;
        _pause.Invalidate();
    }

    int _brandWidth;
    /// <summary>Largura do nome "CENTRAL DO PC" + selo da versão na barra de cima.</summary>
    int BrandWidth
    {
        get
        {
            if (_brandWidth > 0) return _brandWidth;
            using var tf = Ui.Hud(13f); using var vf = Ui.Mono(7f);
            return _brandWidth = Math.Max(TextRenderer.MeasureText("CENTRAL DO PC", tf).Width + TextRenderer.MeasureText("v" + AppInfo.Version, vf).Width + 16, 210);
        }
    }

    void RefreshProfiles()
    {
        _profile.BeginUpdate();
        _profile.Items.Clear();
        foreach (var p in _cfg.Profiles) _profile.Items.Add(p.Name);
        _profile.SelectedItem = _cfg.ActiveProfile;
        _profile.EndUpdate();
        RefreshProfileChips();
        _gamesReload?.Invoke();
    }

    /// <summary>Botões dos perfis acima das ventoinhas (atalho para trocar de perfil).</summary>
    void RefreshProfileChips()
    {
        var names = _cfg.Profiles.Select(p => p.Name).ToList();
        var chips = _profileChips.Controls.OfType<NiceButton>().ToList();
        if (chips.Select(c => (string)c.Tag!).SequenceEqual(names))
        {
            foreach (var c in chips)
            {
                var k = (string)c.Tag! == _cfg.ActiveProfile ? NiceButton.Kind.Primary : NiceButton.Kind.Secondary;
                if (c.Style != k) { c.Style = k; c.Invalidate(); }
            }
            return;
        }
        // Trocar os botões fora do clique (o botão clicado pode ser um dos removidos)
        void Rebuild()
        {
            _profileChips.SuspendLayout();
            foreach (var c in _profileChips.Controls.Cast<Control>().ToList()) { _profileChips.Controls.Remove(c); c.Dispose(); }
            _profileChips.Controls.Add(new Label { Text = "PERFIS:", AutoSize = true, Font = Ui.Hud(9.5f), ForeColor = Theme.Accent, BackColor = Theme.Surface, Margin = new Padding(0, 9, 10, 0) });
            foreach (var n in _cfg.Profiles.Select(p => p.Name))
            {
                var b = new NiceButton(n, n == _cfg.ActiveProfile ? NiceButton.Kind.Primary : NiceButton.Kind.Secondary) { Height = 30, Font = Ui.Semi(8.75f), Margin = new Padding(0, 3, 6, 0), Tag = n };
                b.Click += (_, _) => { if (b.Tag is string pn && pn != _cfg.ActiveProfile && _cfg.Profiles.Any(p => p.Name == pn)) SwitchProfile(pn); };
                _profileChips.Controls.Add(b);
            }
            _profileChips.ResumeLayout();
        }
        if (_profileChips.IsHandleCreated) _profileChips.BeginInvoke(Rebuild); else Rebuild();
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
        // O medidor corta com "…" se não couber; aqui só evita nomes enormes
        return s.Length > 24 ? s[..24].TrimEnd() : s;
    }

    static Color NavTint(string page) => page switch
    {
        "Ventoinhas" => Theme.Sky, "Gabinete" => Theme.Red, "Gráficos" => Theme.Blue, "Sensores" => Theme.Orange,
        "Sessões" => Theme.Lime, "Energia" => Theme.Teal, "Overclock" => Theme.Yellow, "RGB" => Theme.Lime, "Linha do tempo" => Theme.Orange, "Saúde" => Theme.Red, "Versões" => Theme.Teal, _ => Theme.Slate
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
            string current = _currentPage;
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
        // Sem isto o Windows desenha a aba nova peça por peça por cima da antiga (parece travar).
        // Com WS_EX_COMPOSITED ele monta tudo fora da tela e mostra de uma vez; só durante a troca,
        // para não pesar nas animações e na rolagem.
        bool atomic = name != _currentPage && Visible && _content.IsHandleCreated;
        if (atomic) SetComposited(_content, true);
        try
        {
            foreach (var (key, (btn, page)) in _pages)
            {
                bool on = key == name;
                page.Visible = on;
                btn.Selected = on;
            }
            if (atomic) RedrawWindow(_content.Handle, IntPtr.Zero, IntPtr.Zero, RedrawNow);
        }
        finally { if (atomic) SetComposited(_content, false); }
        _currentPage = name;
        _hw.ReadAllSensors = name == "Sensores" || _sessions.Current != null || Watching;
        if (name == "Ventoinhas") FitPanels();
        if (name == "Sensores") _sensors?.RefreshValues(_hw.Latest);
    }

    const int ExStyle = -20, Composited = 0x02000000;
    const uint RedrawNow = 0x0001 | 0x0004 | 0x0080 | 0x0100;   // invalida, apaga, inclui os filhos e desenha já

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] static extern nint GetWindowLongPtr(IntPtr hwnd, int index);
    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] static extern nint SetWindowLongPtr(IntPtr hwnd, int index, nint value);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool RedrawWindow(IntPtr hwnd, IntPtr rect, IntPtr region, uint flags);

    static void SetComposited(Control c, bool on)
    {
        nint style = GetWindowLongPtr(c.Handle, ExStyle);
        SetWindowLongPtr(c.Handle, ExStyle, on ? style | Composited : style & ~(nint)Composited);
    }

    /// <summary>Abre a aba Linha do tempo no evento (clique na marca de um gráfico ou no aviso).</summary>
    void OpenTimeline(long id)
    {
        ShowPage("Linha do tempo");
        _timelinePage?.Show(id);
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
        ActivateProfile(dlg.Result);
        ShowPage("Ventoinhas");
    }

    void OpenDiagnostics()
    {
        using var dlg = new DiagnosticoForm(_cfg, () => PcDiagnostics.Collect(_cfg, _hw, _history, _energy.HasReading ? _energy : null, _timeline,
            SystemInfo.RamLoad(), SystemInfo.TotalRamGb()));
        dlg.ShowDialog(this);
    }

    void ActivateProfile(Profile prof)
    {
        _cfg.Profiles.RemoveAll(p => p.Name == prof.Name);
        _cfg.Profiles.Add(prof);
        SwitchProfile(prof.Name);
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
        // A página inteira rola (como no CyberHUD): colunas em cima e dois cartões largos embaixo
        var page = new Panel { BackColor = Theme.Back, AutoScroll = true };
        _fansPage = page;

        // Esquerda: telemetria (3 medidores)
        var tel = new Card { Padding = new Padding(14, 12, 14, 12) };
        var tiles = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1, BackColor = Theme.Surface, Margin = new Padding(0) };
        for (int i = 0; i < 3; i++) tiles.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.3f));
        tiles.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        int col = 0;
        foreach (var (g, tint) in new[] { (_gCpu, Theme.Cpu), (_gGpu, Theme.Gpu), (_gBoard, Theme.Board) })
        {
            g.Tint = tint; g.BackColor = Theme.Surface;
            g.Dock = DockStyle.Fill; g.Margin = new Padding(4, 2, 4, 0);
            tiles.Controls.Add(g, col++, 0);
        }
        tel.Controls.Add(tiles);
        tel.Controls.Add(_telTitle);
        _telCard = tel;

        // Esquerda: desenho do gabinete
        var flowCard = new Card { Padding = new Padding(14, 12, 14, 12) };
        flowCard.Controls.Add(_chassis);
        // Variações do desenho: fluxo de ar, mapa térmico, pressão e CFM
        var views = new Segmented(ChassisScene.ViewNames) { ItemColors = new[] { Theme.Sky, Theme.Orange, Theme.Teal, Theme.Lime } };
        _chassis.View = Math.Clamp(_cfg.ChassisView, 0, ChassisScene.ViewNames.Length - 1);
        views.SelectedIndex = _chassis.View;
        views.SelectedIndexChanged += (_, _) => { _chassis.View = views.SelectedIndex; _cfg.ChassisView = views.SelectedIndex; _saver.Request(); };
        var viewsRow = new Panel { Dock = DockStyle.Top, Height = views.Height + 8, BackColor = Theme.Surface };
        views.Location = new Point(0, 0);
        viewsRow.Controls.Add(views);
        flowCard.Controls.Add(viewsRow);
        flowCard.Controls.Add(new HudTitle("Fluxo térmico do gabinete", "Visto pela janela · estimativa com os dados de cada ventoinha") { Dock = DockStyle.Top, Dot = Theme.Teal });
        _flowCard = flowCard;

        // Direita: perfis + ventoinhas
        var presets = new Card { Padding = new Padding(16, 10, 12, 10), Corners = false };
        var hiddenBox = new FlowLayoutPanel { Dock = DockStyle.Right, AutoSize = true, WrapContents = false, BackColor = Theme.Surface };
        _showHidden.Checked = _cfg.ShowHidden;
        _showHidden.ForeColor = Theme.Text;
        _showHidden.BackColor = Theme.Surface;
        hiddenBox.Controls.Add(_showHidden);
        presets.Controls.Add(_profileChips);
        presets.Controls.Add(hiddenBox);
        _presetsCard = presets;
        _fanList.BackColor = Theme.Back;

        // Embaixo: gráfico dos últimos 60 s + barras de carga
        var mini = new Card { Padding = new Padding(12) };
        _miniChart.Source = _history;
        mini.Controls.Add(_miniChart);
        _miniCard = mini;
        var load = new Card { Padding = new Padding(16, 12, 16, 12) };
        load.Controls.Add(_loadBars);
        load.Controls.Add(new HudTitle("Carga vs dissipação", "Rotação das ventoinhas e calor de CPU e GPU agora") { Dock = DockStyle.Top, Dot = Theme.Orange, Badge = "TEMPO REAL", BadgeColor = Theme.Good });
        _loadCard = load;

        _fansHint = new Label
        {
            Text = "Dica: use Identificar para descobrir qual ventoinha é qual, e renomeie clicando no nome.",
            AutoSize = true, ForeColor = Theme.SubText, BackColor = Theme.Back
        };

        page.Controls.AddRange(new Control[] { tel, flowCard, presets, _fanList, mini, load, _fansHint });
        AddPage("Ventoinhas", page);
        RefreshProfileChips();

        foreach (var fan in _hw.Fans)
        {
            var p = new FanPanel(fan, _hw, _cfg, ConfigChanged) { Margin = new Padding(0, 0, 0, 14) };
            p.HideRequested += (_, _) => { fan.Info.Visible = !fan.Info.Visible; ConfigChanged(); p.Reload(); RefreshVisibility(); };
            p.SettingsCopied += (_, _) => { foreach (var o in _panels) o.Reload(); };
            _panels.Add(p);
            _fanList.Controls.Add(p);
        }
        foreach (var p in _panels) p.SetCopyTargets(_hw.Fans);
        page.Resize += (_, _) => LayoutFansPage();
        _fanList.SizeChanged += (_, _) => LayoutFansPage();
        _showHidden.CheckedChanged += (_, _) => { _cfg.ShowHidden = _showHidden.Checked; _saver.Request(); RefreshVisibility(); };
        UpdateMiniWindow();
        RefreshVisibility();
    }

    void FitPanels() => LayoutFansPage();

    /// <summary>Largura máxima do conteúdo da aba Ventoinhas (em monitor ultralargo ficam margens dos lados, como nas outras abas).</summary>
    const int FansMaxContent = 1800;
    /// <summary>A partir desta largura de conteúdo o gráfico e as barras de carga sobem para baixo das ventoinhas (tudo cabe sem rolar).</summary>
    const int FansWideFrom = 1500;

    /// <summary>
    /// Posiciona os cartões da aba Ventoinhas. Tela larga: telemetria e gabinete à esquerda (limitados em tamanho e na altura da janela),
    /// perfis, ventoinhas e a faixa gráfico + cargas à direita. Tela estreita: gabinete à esquerda, ventoinhas à direita e a faixa embaixo.
    /// </summary>
    void LayoutFansPage()
    {
        if (_fansPage is not { } pg || _fansLayout || _telCard == null || _flowCard == null || _presetsCard == null || _miniCard == null || _loadCard == null || _fansHint == null) return;
        _fansLayout = true;
        try
        {
            const int pad = 16, gap = 14, top = 14;
            // Reserva sempre a barra de rolagem: assim a largura não fica mudando quando ela aparece
            int avail = pg.Width - SystemInformation.VerticalScrollBarWidth;
            int w = Math.Max(880, Math.Min(FansMaxContent, avail - pad * 2));
            int side = Math.Max(pad, (avail - w) / 2);
            bool wide = w >= FansWideFrom;
            int leftW = wide ? Math.Clamp((int)(w * 0.40), 560, 700) : Math.Clamp((int)(w * 0.44), 380, 940);
            int rightW = w - leftW - gap;
            var o = pg.AutoScrollPosition;
            int x0 = side + o.X, y0 = top + o.Y;

            int rx = x0 + leftW + gap;
            _presetsCard.Bounds = new Rectangle(rx, y0, rightW, 58);
            _fanList.SuspendLayout();
            foreach (var p in _panels) if (p.Width != rightW) p.SetWidth(rightW);
            _fanList.ResumeLayout(true);
            _fanList.Location = new Point(rx, y0 + 58 + gap);
            int rightBottom = 58 + gap + _fanList.PreferredSize.Height;   // inclui a margem de baixo da última ventoinha

            int h2 = Math.Max(wide ? 230 : 270, _loadBars.PreferredHeight + (wide ? 66 : 80));
            int bottom;
            if (wide)
            {
                // Direita: gráfico + cargas logo abaixo das ventoinhas
                int rowY = rightBottom - 14 + gap;
                int miniW = (int)((rightW - gap) * 0.52);
                _miniCard.Bounds = new Rectangle(rx, y0 + rowY, miniW, h2);
                _loadCard.Bounds = new Rectangle(rx + miniW + gap, y0 + rowY, rightW - miniW - gap, h2);
                int rightEnd = rowY + h2;

                // Esquerda: medidores menores e gabinete que acompanha a coluna da direita, sem passar da altura da janela
                int telH = Math.Clamp((int)(leftW * 0.36), 220, 250);
                int flowMin = 300;
                int flowMax = Math.Max(flowMin, pg.ClientSize.Height - top * 2 - telH - gap);
                int flowH = Math.Clamp(rightEnd - telH - gap, flowMin, flowMax);
                _telCard.Bounds = new Rectangle(x0, y0, leftW, telH);
                _flowCard.Bounds = new Rectangle(x0, y0 + telH + gap, leftW, flowH);
                bottom = Math.Max(rightEnd, telH + gap + flowH);
            }
            else
            {
                // Esquerda cresce junto com a largura e acompanha a altura da coluna das ventoinhas
                int telH = Math.Clamp((int)(leftW * 0.36), 232, 330);
                int flowMin = Math.Clamp((int)(leftW * 0.78), 500, 720);
                int flowMax = Math.Max(flowMin, (int)(leftW * 1.2));
                int flowH = Math.Clamp(rightBottom - 14 - telH - gap, flowMin, flowMax);
                _telCard.Bounds = new Rectangle(x0, y0, leftW, telH);
                _flowCard.Bounds = new Rectangle(x0, y0 + telH + gap, leftW, flowH);
                int leftBottom = telH + gap + flowH;

                int row2 = Math.Max(leftBottom, rightBottom - 14) + gap;
                int miniW = (int)(w * 0.58);
                _miniCard.Bounds = new Rectangle(x0, y0 + row2, miniW, h2);
                _loadCard.Bounds = new Rectangle(x0 + miniW + gap, y0 + row2, w - miniW - gap, h2);
                bottom = row2 + h2;
            }
            _fansHint.Location = new Point(x0 + 2, y0 + bottom + 10);
            var min = new Size(0, bottom + 40);
            if (pg.AutoScrollMinSize != min) pg.AutoScrollMinSize = min;
        }
        finally { _fansLayout = false; }
    }

    void UpdateMiniWindow()
    {
        _miniChart.Samples = Math.Clamp(60000 / Math.Max(100, _cfg.IntervalMs), 10, History.Capacity);
        _miniChart.IntervalMs = _cfg.IntervalMs;
        _miniChart.Invalidate();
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
        var page = new Panel { BackColor = Theme.Back, Padding = new Padding(16, 14, 16, 12) };
        page.Resize += (_, _) => Ui.CenterPadding(page);
        var barCard = new Card { Dock = DockStyle.Top, Height = 60, Padding = new Padding(14, 12, 14, 10), Corners = false };
        var bar = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, BackColor = Theme.Surface };
        barCard.Controls.Add(bar);
        var win = new Segmented("1 min", "5 min", "10 min", "30 min", "60 min") { Margin = new Padding(0, 2, 0, 0), Font = Ui.Mono(8.5f) };
        win.SelectedIndex = Math.Max(0, Array.IndexOf(ChartWindows, _cfg.ChartMinutes));
        win.SelectedIndexChanged += (_, _) => { if (_remoteSync) return; _cfg.ChartMinutes = ChartWindows[win.SelectedIndex]; _saver.Request(); UpdateChartWindow(); };
        _chartWin = win;
        bar.Controls.Add(win);
        foreach (var st in new[] { _statMin, _statAvg, _statMax }) { st.Margin = new Padding(8, 6, 0, 0); bar.Controls.Add(st); }
        _statMin.Color = Theme.Good; _statAvg.Color = Theme.Accent; _statMax.Color = Theme.Warn;
        _statMin.Text = "CPU mín —"; _statAvg.Text = "média —"; _statMax.Text = "máx —";
        bar.Controls.Add(new Label { Text = "Clique na legenda para esconder uma linha · passe o mouse para ver os valores", AutoSize = true, ForeColor = Theme.SubText, BackColor = Theme.Surface, Margin = new Padding(14, 10, 0, 0) });

        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 2, ColumnCount = 1, BackColor = Theme.Back };
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        Card Wrap(Control c) { var card = new Card { Dock = DockStyle.Fill, Padding = new Padding(12), Margin = new Padding(0, 14, 0, 0) }; c.Dock = DockStyle.Fill; card.Controls.Add(c); return card; }
        _tempChart.Source = _rpmChart.Source = _history;
        grid.Controls.Add(Wrap(_tempChart), 0, 0);
        grid.Controls.Add(Wrap(_rpmChart), 0, 1);
        page.Controls.Add(grid);
        page.Controls.Add(barCard);
        AddPage("Gráficos", page);
        UpdateChartWindow();
    }

    void UpdateChartWindow()
    {
        int samples = Math.Clamp(_cfg.ChartMinutes * 60000 / _cfg.IntervalMs, 10, History.Capacity);
        foreach (var c in new[] { _tempChart, _rpmChart }) { c.Samples = samples; c.IntervalMs = _cfg.IntervalMs; c.Invalidate(); }
        UpdateMiniWindow();
        _energyPage?.UpdateWindow();
    }

    List<TempSource> ChartTemps() => _hw.Temps.Where(t =>
        t.Sensor != null && !t.IsLimit && !_cfg.SensorHidden(t.Id) && (_cfg.Sensors.TryGetValue(t.Id, out var p) && p.InChart is bool b ? b : _hw.DefaultChartTemps.Contains(t))).ToList();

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
        _miniChart.Series = _tempChart.Series;
        _tempChart.Invalidate(); _rpmChart.Invalidate(); _miniChart.Invalidate();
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
        var page = new Panel { BackColor = Theme.Back, AutoScroll = true, Padding = new Padding(16, 14, 16, 18) };
        // Duas colunas como no CyberHUD (cartões em pares); "Sobre" ocupa a largura toda.
        // Se um cartão não couber na metade, ele desce para a própria linha (nada se sobrepõe).
        var stack = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = false, FlowDirection = FlowDirection.LeftToRight, WrapContents = true, BackColor = Theme.Back };
        page.Controls.Add(stack);
        // A altura é a do último cartão onde ele ficou de verdade. Com AutoSize o WinForms calculava pela largura
        // do cartão mais largo, e o fim da página (instalação, "Atualizar sozinho") ficava fora da rolagem.
        stack.Layout += (_, _) =>
        {
            int h = 0;
            foreach (Control c in stack.Controls) h = Math.Max(h, c.Bottom + c.Margin.Bottom);
            if (stack.Height != h) stack.Height = h;
        };
        page.Resize += (_, _) =>
        {
            Ui.CenterPadding(page);
            int full = Math.Max(560, page.ClientSize.Width - page.Padding.Horizontal - 4);
            int half = (full - 28) / 2;
            var cards = stack.Controls.Cast<Control>().ToList();
            foreach (var c in cards) c.MinimumSize = Size.Empty;
            var pairable = cards.Where(c => (c.Tag as string) != "full").ToList();
            foreach (var c in cards) if ((c.Tag as string) == "full") c.MinimumSize = new Size(full, 0);
            for (int i = 0; i < pairable.Count; i += 2)
            {
                // Só fica lado a lado se os dois cabem na metade; senão os dois ocupam a largura toda
                bool fits = i + 1 < pairable.Count && pairable[i].PreferredSize.Width <= half && pairable[i + 1].PreferredSize.Width <= half;
                // Lado a lado, os dois ficam com a mesma altura (sem buraco embaixo do mais curto)
                int pairH = fits ? Math.Max(pairable[i].GetPreferredSize(new Size(half, 0)).Height, pairable[i + 1].GetPreferredSize(new Size(half, 0)).Height) : 0;
                for (int k = i; k < Math.Min(i + 2, pairable.Count); k++) pairable[k].MinimumSize = new Size(fits ? half : full, pairH);
            }
        };

        var sectionColors = new[] { Theme.Sky, Theme.Blue, Theme.Red, Theme.Yellow, Theme.Orange, Theme.Teal, Theme.Lime, Theme.Slate };
        int sectionNo = 0;
        TableLayoutPanel Section(string title, string hint, int labelW = 210, bool full = false)
        {
            var sc = sectionColors[sectionNo++ % sectionColors.Length];
            var card = new Card { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(20, 16, 20, 14), Margin = new Padding(0, 0, full ? 0 : 14, 14), Tag = full ? "full" : null };
            var t = new TableLayoutPanel { AutoSize = true, ColumnCount = 2, BackColor = Theme.Surface };
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, labelW));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            var head = new Label { Text = title.ToUpperInvariant(), AutoSize = true, UseMnemonic = false, Font = Ui.Hud(11.5f), ForeColor = Theme.Text, Margin = new Padding(0, 0, 0, 2) };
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
            bool below = hint.Length > 50;
            var f = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0), BackColor = Theme.Surface,
                FlowDirection = below ? FlowDirection.TopDown : FlowDirection.LeftToRight };
            c.Margin = new Padding(0, 4, 8, below ? 0 : 4);
            f.Controls.Add(c);
            f.Controls.Add(new Label { Text = hint, AutoSize = true, MaximumSize = new Size(below ? 560 : 0, 0), ForeColor = Theme.SubText,
                Margin = new Padding(0, below ? 2 : 9, 0, below ? 4 : 0) });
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

        var t1 = Section("Aparência & funcionamento", "Tema, ícone perto do relógio e frequência de leitura.");
        var theme = Combo(new[] { "Igual ao Windows", "Claro", "Escuro" }, (int)_cfg.Theme);
        _setTheme = theme;
        theme.SelectedIndexChanged += (_, _) =>
        {
            if (_remoteSync) return;
            _cfg.Theme = (ThemeMode)theme.SelectedIndex; _saver.Request();
            if (MessageBox.Show(this, "O tema muda depois de reiniciar o programa. Reiniciar agora?", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                Restart();
        };
        RowOf(t1, "Tema", theme);
        var tray = Combo(new[] { "Ícone de ventoinha", "Temperatura da CPU", "Temperatura da GPU", "A maior temperatura" }, (int)_cfg.TrayIcon);
        tray.SelectedIndexChanged += (_, _) => { _cfg.TrayIcon = (TrayIconMode)tray.SelectedIndex; _saver.Request(); _lastTrayKey = ""; RefreshUi(_hw.Latest, pushHistory: false); };
        RowOf(t1, "Ícone perto do relógio mostra", tray);

        var t2 = t1;
        var interval = Combo(new[] { "0,25 segundo (mais fluido)", "0,5 segundo", "1 segundo", "2 segundos", "3 segundos" }, Array.IndexOf(Intervals, _cfg.IntervalMs));
        _setInterval = interval;
        interval.SelectedIndexChanged += (_, _) =>
        {
            if (_remoteSync) return;
            _cfg.IntervalMs = Intervals[interval.SelectedIndex];
            ConfigChanged(); UpdateChartWindow();
        };
        RowOf(t2, "Atualizar a cada", interval);
        var auto = Check("Iniciar junto com o Windows (escondido perto do relógio)", false);
        if (!_hw.Preview) try { auto.Checked = Autostart.IsEnabled(); } catch { }
        _setAuto = auto;
        auto.CheckedChanged += (_, _) =>
        {
            if (_remoteSync) return;
            bool ok = auto.Checked ? Autostart.Enable() : Autostart.Disable();
            if (!ok) Warn("Não foi possível alterar a inicialização automática.");
        };
        RowOf(t2, "Inicialização", auto);
        var preLogin = Check("Servir o celular antes do login (tela de entrada do Windows)", false);
        if (!_hw.Preview) try { preLogin.Checked = PreLogin.IsEnabled(); } catch { }
        preLogin.CheckedChanged += (_, _) =>
        {
            if (_remoteSync) return;
            bool ok = preLogin.Checked ? PreLogin.Enable() : PreLogin.Disable();
            if (!ok) Warn("Não foi possível alterar a inicialização antes do login.");
        };
        RowOf(t2, "Antes do login", preLogin,
            "Liga a Central na inicialização do PC, sem janela, para o celular e o relógio mandarem desligar, reiniciar ou trocar de sistema já na tela de entrada. " +
            "Quando você entra no Windows a Central normal assume. Depois de SAIR da conta (logoff) ela só volta no próximo boot.");

        var t3 = Section("Segurança & notificações", "Vale sempre, em qualquer perfil. Avisos de outros sensores (VRM, chipset) ficam na aba Sensores.");
        var safety = Num(60, 100, _cfg.SafetyTemp);
        _setSafety = safety;
        safety.ValueChanged += (_, _) => { if (_remoteSync) return; _cfg.SafetyTemp = (float)safety.Value; ConfigChanged(); };
        RowOf(t3, "Tudo em 100% acima de", safety, "°C (CPU ou GPU)");
        var hyst = Num(2, 20, _cfg.SafetyHysteresis);
        _setHyst = hyst;
        hyst.ValueChanged += (_, _) => { if (_remoteSync) return; _cfg.SafetyHysteresis = (float)hyst.Value; ConfigChanged(); };
        RowOf(t3, "Voltar ao normal quando cair", hyst, "°C abaixo do limite");
        var cpuShown = Combo(CpuChoice.Names, Array.IndexOf(CpuChoice.All, CpuChoice.Normalize(_cfg.CpuShown)));
        cpuShown.Width = 250;
        _setCpuShown = cpuShown;
        cpuShown.SelectedIndexChanged += (_, _) =>
        {
            if (_remoteSync || cpuShown.SelectedIndex < 0) return;
            _cfg.CpuShown = CpuChoice.All[cpuShown.SelectedIndex]; ConfigChanged();
        };
        RowOf(t3, "Temperatura da CPU na tela", cpuShown, "a segurança e as curvas usam sempre o Tctl");
        var cpuOff = Num(-30, 30, _cfg.CpuOffset);
        _setCpuOffset = cpuOff;
        cpuOff.ValueChanged += (_, _) => { if (_remoteSync) return; _cfg.CpuOffset = (float)cpuOff.Value; ConfigChanged(); };
        RowOf(t3, "Ajuste da CPU na tela", cpuOff, "°C somados só na tela (ex.: −11 para igualar o \"CPU\" do Armoury Crate)");

        var t4 = t3;
        var nHot = Check("Avisar quando a CPU ou a GPU passar do limite", _cfg.NotifyHighTemp);
        _setHot = nHot;
        nHot.CheckedChanged += (_, _) => { if (_remoteSync) return; _cfg.NotifyHighTemp = nHot.Checked; _saver.Request(); };
        RowOf(t4, "Temperatura alta", nHot);
        var nStop = Check("Avisar se uma ventoinha parar de girar", _cfg.NotifyFanStop);
        _setStop = nStop;
        nStop.CheckedChanged += (_, _) => { if (_remoteSync) return; _cfg.NotifyFanStop = nStop.Checked; _saver.Request(); };
        RowOf(t4, "Ventoinha parada", nStop);

        var t5 = Section("Assistente de IA", "A IA monta perfis de ventoinha e analisa as sessões de jogo. Escolha qual IA usar.", labelW: 150);
        var prov = new Segmented("Gemini (grátis)", "Claude", "IA local (Ollama)") { SelectedIndex = (int)_cfg.AiProvider };
        var provHint = new Label { AutoSize = true, MaximumSize = new Size(430, 0), ForeColor = Theme.SubText, Margin = new Padding(0, 2, 0, 6) };
        var keyBox = new TextBox { Width = 190, UseSystemPasswordChar = true, BackColor = Theme.Surface2, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle };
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
        var testResult = new Label { AutoSize = true, MaximumSize = new Size(330, 0), ForeColor = Theme.SubText, Margin = new Padding(8, 9, 0, 0) };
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

        var t6 = Section("Celular", "Controle o PC pelo app Android no Wi-Fi de casa e, com o Tailscale, também fora de casa.", labelW: 150);
        var remote = new RemotePanel(_cfg, _remote, () => _saver.Request());
        t6.Controls.Add(remote); t6.SetColumnSpan(remote, 2);

        BuildGameProfilesSection(Section("Perfil por jogo", "Cada jogo pode ter o próprio perfil de ventoinhas. Quando ele abre, a Central troca sozinha.", labelW: 170), RowOf, Check);
        BuildBootSwitchSection(Section("Reiniciar no outro sistema", "Reinicia o PC direto no Debian (Linux) só desta vez, sem mexer na ordem de boot.", labelW: 190), RowOf, Check);
        BuildClimaSection(Section("Clima lá fora", "A temperatura de Santa Luzia/MG (Open-Meteo, grátis). Nos dias quentes o ar do quarto já entra quente: as curvas sobem um pouco.", labelW: 190), RowOf, Num, Check);

        var t7 = Section($"Sobre · Central do PC · versão {AppInfo.Version}", "Backup dos perfis e ajustes, informações do PC e imagens para enviar.", full: true);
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
            if (AppConfig.LoadFrom(d.FileName) is not { } imported) { Warn("Esse arquivo não é uma configuração válida."); return; }
            // Sem gravar a config atual por cima do arquivo importado.
            _saver.Cancel();
            // O pareamento dos celulares e a identidade deste sistema continuam os daqui (o arquivo pode ser de outro PC):
            // senão os celulares pareados teriam de ler o QR code de novo.
            imported.RemoteId = _cfg.RemoteId;
            imported.RemoteDevices = _cfg.RemoteDevices.ToList();
            imported.SaveTo(AppConfig.FilePath);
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
        RowOf(t7, "Backup", btns);

        // Instalação e atualização automática
        var inst = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = new Padding(0), BackColor = Theme.Surface };
        var instBtns = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0), BackColor = Theme.Surface };
        _updState = new Label { AutoSize = true, MaximumSize = new Size(640, 0), ForeColor = Theme.SubText, Margin = new Padding(0, 6, 0, 2) };
        if (!Installer.IsInstalled)
        {
            var install = new NiceButton("Instalar no PC", NiceButton.Kind.Primary, Icon2.Plus) { Margin = new Padding(0, 0, 8, 0) };
            install.Click += (_, _) =>
            {
                if (MessageBox.Show(this, InstallText(Installer.InstalledVersion()), Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes) DoInstall();
            };
            instBtns.Controls.Add(install);
            var gpuWin0 = new NiceButton("Janela nova (placa de vídeo)", NiceButton.Kind.Secondary, Icon2.Search) { Margin = new Padding(0, 0, 8, 0) };
            gpuWin0.Click += (_, _) => OpenNewWindow();
            instBtns.Controls.Add(gpuWin0);
            var tester0 = new NiceButton("Testar tudo", NiceButton.Kind.Secondary, Icon2.Search) { Margin = new Padding(0, 0, 8, 0) };
            tester0.Click += (_, _) => OpenTester();
            instBtns.Controls.Add(tester0);
            _updState.Text = $"Rodando de {Path.GetDirectoryName(Application.ExecutablePath)}. Instale para ter atalho no Menu Iniciar e na Área de Trabalho e atualização automática.";
            var autoOff = Check("Atualizar sozinho (a Central precisa estar instalada: marque para instalar)", false);
            autoOff.CheckedChanged += (_, _) =>
            {
                if (!autoOff.Checked) return;
                if (MessageBox.Show(this, "Para atualizar sozinha, a Central precisa estar instalada.\n\n" + InstallText(Installer.InstalledVersion()),
                        Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                {
                    _cfg.Update.Auto = true;
                    _saver.Request();
                    DoInstall();
                }
                autoOff.Checked = false;   // continua nesta cópia: nada atualiza sozinho
            };
            inst.Controls.Add(autoOff);
        }
        else
        {
            _updBtn = new NiceButton("Procurar atualização", NiceButton.Kind.Secondary, Icon2.Search) { Margin = new Padding(0, 0, 8, 0) };
            _updBtn.Click += (_, _) => { if (Installer.Pending() != null) ApplyUpdateNow(); else _ = CheckUpdatesAsync(manual: true); };
            var autoUpd = Check("Atualizar sozinho (procura a cada 6 horas e instala com o PC parado)", _cfg.Update.Auto);
            autoUpd.CheckedChanged += (_, _) => { _cfg.Update.Auto = autoUpd.Checked; _saver.Request(); };
            autoUpd.VisibleChanged += (_, _) => autoUpd.Checked = _cfg.Update.Auto;   // a janela nova também muda
            instBtns.Controls.Add(_updBtn); inst.Controls.Add(autoUpd);
            var gpuWin = new NiceButton("Janela nova (placa de vídeo)", NiceButton.Kind.Secondary, Icon2.Search) { Margin = new Padding(8, 0, 0, 0) };
            gpuWin.Click += (_, _) => OpenNewWindow();
            instBtns.Controls.Add(gpuWin);
            var tester = new NiceButton("Testar tudo", NiceButton.Kind.Secondary, Icon2.Search) { Margin = new Padding(8, 0, 0, 0) };
            tester.Click += (_, _) => OpenTester();
            instBtns.Controls.Add(tester);
            _updState.Text = $"Instalada em {Installer.InstallDir}." +
                             (_cfg.Update.LastCheck is DateTime lc ? $" Última procura por versão nova: {lc:dd/MM HH:mm}." : "");
            if (Installer.Pending() is Version pv) ShowUpdateReady(pv);
        }
        inst.Controls.Add(instBtns);
        inst.Controls.Add(_updState);
        RowOf(t7, "Instalação", inst);

        var t8 = t7;
        var about = new Label
        {
            AutoSize = true, ForeColor = Theme.SubText, Margin = new Padding(0, 0, 0, 4),
            Text = (string.IsNullOrEmpty(_hw.BoardName) ? "" : $"Placa-mãe: {_hw.BoardName}\n") +
                   $"{_hw.Fans.Count} canais de ventoinha · {_hw.Temps.Count(x => x.Sensor != null)} sensores de temperatura\n" +
                   "Usa LibreHardwareMonitor + driver PawnIO."
        };
        t8.Controls.Add(about); t8.SetColumnSpan(about, 2);
        // A conta da folga do desenho (Hz da tela, passos do relógio, gabinete), a cada segundo enquanto aparece.
        // Enquanto este texto está na tela o relógio anda, para medir o monitor.
        var ritmo = new Label { AutoSize = true, MaximumSize = new Size(760, 0), ForeColor = Theme.SubText, Margin = new Padding(0, 2, 0, 4), Text = Anim.Resumo() };
        t8.Controls.Add(ritmo); t8.SetColumnSpan(ritmo, 2);
        Func<float, bool>? medir = null;
        var ritmoTimer = new System.Windows.Forms.Timer { Interval = 1000 };
        ritmoTimer.Tick += (_, _) =>
        {
            if (!Anim.OnScreen(ritmo)) return;
            Anim.Run(medir ??= _ => Anim.OnScreen(ritmo));
            string txt = Anim.Resumo();
            if (ritmo.Text != txt) ritmo.Text = txt;
        };
        ritmoTimer.Start();
        var shots = new NiceButton("Salvar imagens de todas as abas", NiceButton.Kind.Secondary, Icon2.Copy) { Margin = new Padding(0, 6, 0, 0) };
        shots.Click += (_, _) => SaveScreenshots();
        t8.Controls.Add(shots); t8.SetColumnSpan(shots, 2);
        var shotsHint = new Label { AutoSize = true, ForeColor = Theme.SubText, Margin = new Padding(0, 4, 0, 0), Text = "Também funciona com a tecla F12. As imagens vão para a Área de Trabalho, na pasta CentralDoPC-prints." };
        t8.Controls.Add(shotsHint); t8.SetColumnSpan(shotsHint, 2);

        // Nenhum texto em uma linha só mais largo que a janela: quebra em vez de sair da tela
        void Wrap(Control root)
        {
            foreach (Control c in root.Controls)
            {
                if (c is Label or CheckBox && c.AutoSize && c.MaximumSize.Width == 0) c.MaximumSize = new Size(700, 0);
                Wrap(c);
            }
        }
        Wrap(stack);

        // Ordem em pares: Aparência | IA, Segurança | Celular, e Sobre embaixo
        if (t5.Parent is Control aiCard) stack.Controls.SetChildIndex(aiCard, 1);

        AddPage("Configurações", page);
    }

    // ================= Ícone da bandeja =================

    void BuildTray()
    {
        _tray.Icon = _trayIcon = MakeFanIcon(16);
        _tray.Text = "Central do PC";
        _tray.Visible = !Program.BeforeLogin && !_hw.Preview;   // sem janela e sem ícone antes do login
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
            menu.Items.Add("Janela nova (placa de vídeo)", null, (_, _) => OpenNewWindow());
            menu.Items.Add("Testar tudo (relatório)", null, (_, _) => OpenTester());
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
        float? cpu = snap.CpuDisplay, gpu = snap.Gpu;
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
                if (!_exiting && !Disposing && !IsDisposed) RefreshUi(_hw.Latest, pushHistory: true);
            });
        }
        catch { Volatile.Write(ref _uiPending, 0); }
    }

    string _lastTip = "";
    IReadOnlyList<DiskHealth>? _seenDisks;

    /// <summary>Avisa uma vez quando um SSD começa a se desgastar (vida útil baixa ou reserva acabando).</summary>
    void CheckDiskHealth(IReadOnlyList<DiskHealth> disks)
    {
        bool changed = false;
        foreach (var d in disks)
        {
            // Temperatura alta é passageira: aparece na aba Sensores, mas não gera aviso
            int wear = d.Level == 2 ? 2 : d.LifePercent is float l && l < 25 ? 1 : 0;
            int prev = _cfg.DiskWarned.GetValueOrDefault(d.Id);
            if (wear == prev) continue;
            _cfg.DiskWarned[d.Id] = wear;
            changed = true;
            if (wear < prev) continue;
            string name = d.Name.Length > 40 ? d.Name[..40] : d.Name;
            if (wear == 2)
                ShowBalloon(12000, "SSD perto do fim: faça backup", $"{name}: {d.Reason}. Copie seus arquivos importantes para outro disco e planeje a troca.", ToolTipIcon.Warning, "Sensores");
            else
                ShowBalloon(10000, "Atenção com o SSD", $"{name}: {d.Reason}. Ainda funciona, mas vale acompanhar na aba Sensores e manter backup.", ToolTipIcon.Info, "Sensores");
        }
        if (changed) _saver.Request();
    }

    /// <summary>Mostra uma leitura na tela. Não toca no hardware (isso é feito na thread de hardware).</summary>
    void RefreshUi(HardwareSnapshot snap, bool pushHistory)
    {
        float? c = snap.CpuDisplay, g = snap.Gpu;
        var chartTemps = ChartTemps();

        if (pushHistory)
        {
            _sample.Clear();
            _sample["cpu"] = c;
            _sample["gpu"] = g;
            foreach (var t in chartTemps) _sample["t:" + t.Id] = snap.Temps.GetValueOrDefault(t.Id);
            foreach (var f in snap.Fans) _sample["rpm:" + f.Id] = f.Rpm;
            // Energia: soma o consumo mesmo com a janela escondida (o programa fica perto do relógio)
            var pw = _energy.Add(snap);
            _sample["pw:wall"] = pw.Wall;
            _sample["pw:cpu"] = pw.Cpu;
            _sample["pw:gpu"] = _energy.HasGpu ? pw.Gpu : null;
            _history.Push(_sample);
            _sessions.OnSnapshot(snap, pw);
            _timeline.OnSnapshot(snap, pw);
            _saude.OnSnapshot(snap);
            if (!ReferenceEquals(_hw.Disks, _seenDisks)) { _seenDisks = _hw.Disks; CheckDiskHealth(_seenDisks); }
        }

        string cs = c is null ? "—" : $"{c:0} °C", gs = g is null ? "—" : $"{g:0} °C";
        string tip = $"CPU {cs} · GPU {gs} · {_cfg.ActiveProfile}" + (snap.Paused ? " (pausado)" : "") + (snap.SafetyActive ? " · SEGURANÇA" : "");
        if (tip.Length > 127) tip = tip[..127];
        if (tip != _lastTip) { _tray.Text = tip; _lastTip = tip; }
        UpdateTrayIcon(snap);
        CheckAuxSensors();
        if (pushHistory) _remote.Publish(snap, _energy.HasReading ? _energy.Now : null);

        int withRpm = _hw.Fans.Count(f => f.RpmSensor != null);
        if (withRpm != _fansWithRpm) { _fansWithRpm = withRpm; RebuildChartSeries(); }

        if (!Visible || WindowState == FormWindowState.Minimized) return;
        _gCpu.Value = c; _gGpu.Value = g;
        float? board = null; string boardName = "PLACA", boardSub = "";
        // Medidor PLACA: o sensor mais quente da placa-mãe (SSD/HD e sensores ocultos ficam de fora)
        foreach (var t in _hw.Temps)
            if (t.Sensor != null && SensorNames.IsBoard(t.Sensor.Hardware) && !_cfg.SensorHidden(t.Id)
                && snap.Temps.TryGetValue(t.Id, out var bv) && bv is float v && !float.IsNaN(v) && v > 0 && (board == null || v > board)) { board = v; boardSub = ShortName(t.Label); }
        _gCpu.SetSub(snap.CpuShownName); _gGpu.SetSub("Núcleo");
        _gBoard.Value = board; _gBoard.Caption = boardName; _gBoard.SetSub(boardSub);
        string sys = string.IsNullOrEmpty(_hw.BoardName) ? "PAINEL TÉRMICO" : _hw.BoardName.ToUpperInvariant();
        if (_sysLine != sys) { _sysLine = sys; _top.Invalidate(); }
        if (snap.ControlFault) { _status.Text = "Falha de leitura ou controle · verifique as ventoinhas"; _status.Color = Theme.Danger; }
        else if (snap.SafetyActive) { _status.Text = "Temperatura alta · tudo em 100%"; _status.Color = Theme.Danger; }
        else if (snap.Paused) { _status.Text = "Pausado · BIOS no controle"; _status.Color = Theme.Warn; }
        else if (snap.Fans.Any(f => f.Calibrating)) { _status.Text = "Calibrando ventoinha…"; _status.Color = Theme.Accent; }
        else if (_hw.BoardChipMissing) { _status.Text = "Placa-mãe não lida · feche outros programas"; _status.Color = Theme.Warn; }
        else { _status.Text = "Tudo funcionando"; _status.Color = Theme.Good; }

        if (_pages["Ventoinhas"].page.Visible)
        {
            foreach (var p in _panels) if (p.Visible) p.RefreshReadings(snap);
            _telTitle.Set(TelemetryLine());
            _chassis.Update(snap, _hw, _cfg);
            int rows = _loadBars.RowCount;
            _loadBars.Update(snap, _hw, _cfg);
            if (_loadBars.RowCount != rows) LayoutFansPage();
            _miniChart.Limit = _cfg.SafetyTemp;
            _miniChart.Invalidate();
        }
        if (_gabPage is { Visible: true }) _gabPage.OnSnapshot(snap);
        if (_pages["Gráficos"].page.Visible) { UpdateChartStats(); _tempChart.Invalidate(); _rpmChart.Invalidate(); }
        if (_pages["Sensores"].page.Visible) _sensors?.RefreshValues(snap);
        if (_pages["Sessões"].page.Visible && _sessions.Current != null) _sessionsPage?.RefreshState();
        if (_pages["Energia"].page.Visible) _energyPage?.RefreshLive();
    }

    string? _telLine;
    /// <summary>Linha técnica do cartão de telemetria: processador · placa de vídeo · placa-mãe.</summary>
    string TelemetryLine()
    {
        if (_telLine != null) return _telLine;
        static string Cut(string? n, params string[] prefixes)
        {
            if (string.IsNullOrWhiteSpace(n)) return "";
            foreach (var p in prefixes) if (n.StartsWith(p, StringComparison.OrdinalIgnoreCase)) n = n[p.Length..];
            return n.Trim();
        }
        var parts = new[]
        {
            Cut(_hw.CpuTemp?.Hardware.Name, "AMD ", "Intel(R) Core(TM) ", "Intel "),
            Cut(_hw.GpuTemp?.Hardware.Name, "NVIDIA GeForce ", "NVIDIA ", "AMD Radeon ", "AMD "),
            Cut(_hw.BoardName, "ROG STRIX ", "ASUS "),
        }.Where(x => x != "");
        var line = string.Join(" · ", parts);
        if (_hw.CpuTemp != null) _telLine = line;
        return line;
    }

    /// <summary>Mínimo, média e máximo da CPU na janela do gráfico.</summary>
    void UpdateChartStats()
    {
        int n = Math.Min(_tempChart.Samples, _history.Count);
        if (n < 1) return;
        if (_statBuf.Length != n) _statBuf = new float[n];
        _history.CopyLast("cpu", _statBuf);
        float mn = float.MaxValue, mx = float.MinValue, sum = 0; int k = 0;
        foreach (var v in _statBuf) { if (float.IsNaN(v)) continue; mn = Math.Min(mn, v); mx = Math.Max(mx, v); sum += v; k++; }
        _tempChart.Limit = _cfg.SafetyTemp;
        if (k == 0) return;
        _statMin.Text = $"CPU mín {mn:0}°"; _statAvg.Text = $"média {sum / k:0}°"; _statMax.Text = $"máx {mx:0}°";
    }

    void ShowBalloon(int ms, string title, string text, ToolTipIcon icon, string? page)
    {
        _balloonPage = page;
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

    string? IRemoteHost.CycleProfile()
    {
        // Só os perfis de verdade (o da BIOS não controla nada); a partir do ativo, o próximo da lista
        var list = _cfg.Profiles.Select(p => p.Name).Where(n => n != AppConfig.BiosProfile).ToList();
        if (list.Count == 0) return null;
        int i = list.IndexOf(_cfg.ActiveProfile);
        string next = list[(i + 1) % list.Count];
        if (next == _cfg.ActiveProfile) return null;
        SwitchProfile(next);
        return next;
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
        if (manualPercent is float pct && !float.IsNaN(pct)) st.ManualPercent = Math.Clamp(pct, AppConfig.MinManualPercent, 100);
        ConfigChanged();
        _hw.RequestUpdate();
        _panels.FirstOrDefault(p => p.Fan == fan)?.Reload();
        return true;
    }

    EnergyTracker IRemoteHost.Energy => _energy;
    History IRemoteHost.History => _history;
    SessionController IRemoteHost.Sessions => _sessions;
    GpuOcPage? IRemoteHost.GpuOc => _ocPage;
    ThemeMode IRemoteHost.ThemeAtStart => _themeAtStart;

    IEnumerable<(string Key, string Label, string Unit, string Group)> IRemoteHost.ChartSeries()
    {
        foreach (var s in _tempChart.Series) yield return (s.Key, s.Label, "°C", "temp");
        foreach (var s in _rpmChart.Series) yield return (s.Key, s.Label, "RPM", "rpm");
        yield return ("pw:wall", "PC na tomada", "W", "power");
        yield return ("pw:cpu", "Processador", "W", "power");
        if (_energy.HasGpu) yield return ("pw:gpu", "Placa de vídeo", "W", "power");
    }

    void IRemoteHost.SensorsChanged()
    {
        OnSensorsChanged();
        _sensors?.ReloadFromConfig();
    }

    void IRemoteHost.FanChanged(FanChannel fan)
    {
        ConfigChanged();
        _hw.RequestUpdate();
        _panels.FirstOrDefault(p => p.Fan == fan)?.Reload();
        RefreshVisibility();
    }

    void IRemoteHost.EnergyChanged()
    {
        _saver.Request();
        _energyPage?.ReloadPrefs();
    }

    ClimaService IRemoteHost.Clima => _clima;

    void IRemoteHost.ClimaChanged()
    {
        _clima.PrefsChanged();
        _saver.Request();
        _remoteSync = true;
        try { _climaReload?.Invoke(); } finally { _remoteSync = false; }
        ShowClima();
    }

    void IRemoteHost.ActivateProfile(Profile profile) => ActivateProfile(profile);

    string? IRemoteHost.ApplySettings(SettingsChange c)
    {
        string? error = null;
        bool plan = false, save = false, chart = false;
        _remoteSync = true;
        try
        {
            if (c.IntervalMs is int iv && iv != _cfg.IntervalMs)
            {
                _cfg.IntervalMs = iv; plan = chart = true;
                if (_setInterval != null && Array.IndexOf(Intervals, iv) is int i and >= 0) _setInterval.SelectedIndex = i;
            }
            if (c.SafetyTemp is float st && st != _cfg.SafetyTemp)
            {
                _cfg.SafetyTemp = st; plan = true;
                if (_setSafety != null) _setSafety.Value = Math.Clamp((decimal)st, _setSafety.Minimum, _setSafety.Maximum);
            }
            if (c.CpuShown is string cs && cs != CpuChoice.Normalize(_cfg.CpuShown))
            {
                _cfg.CpuShown = cs; plan = true;
                if (_setCpuShown != null) _setCpuShown.SelectedIndex = Array.IndexOf(CpuChoice.All, cs);
            }
            if (c.CpuOffset is float co && co != _cfg.CpuOffset)
            {
                _cfg.CpuOffset = co; plan = true;
                if (_setCpuOffset != null) _setCpuOffset.Value = Math.Clamp((decimal)co, _setCpuOffset.Minimum, _setCpuOffset.Maximum);
            }
            if (c.SafetyHysteresis is float sh && sh != _cfg.SafetyHysteresis)
            {
                _cfg.SafetyHysteresis = sh; plan = true;
                if (_setHyst != null) _setHyst.Value = Math.Clamp((decimal)sh, _setHyst.Minimum, _setHyst.Maximum);
            }
            if (c.ChartMinutes is int cm && cm != _cfg.ChartMinutes)
            {
                _cfg.ChartMinutes = cm; save = chart = true;
                if (_chartWin != null && Array.IndexOf(ChartWindows, cm) is int i and >= 0) _chartWin.SelectedIndex = i;
            }
            if (c.NotifyHighTemp is bool nh) { _cfg.NotifyHighTemp = nh; save = true; if (_setHot != null) _setHot.Checked = nh; }
            if (c.NotifyFanStop is bool ns) { _cfg.NotifyFanStop = ns; save = true; if (_setStop != null) _setStop.Checked = ns; }
            if (c.Theme is ThemeMode tm) { _cfg.Theme = tm; save = true; if (_setTheme != null) _setTheme.SelectedIndex = (int)tm; }
            if (c.Autostart is bool au)
            {
                bool ok = au ? Autostart.Enable() : Autostart.Disable();
                if (!ok) error = "O Windows não deixou mudar a inicialização automática.";
                bool now = au;
                try { now = Autostart.IsEnabled(); } catch { }
                if (_setAuto != null) _setAuto.Checked = now;
            }
        }
        finally { _remoteSync = false; }
        // "Mostrar ocultas" passa pelo próprio evento da caixa (grava e mostra/esconde as ventoinhas)
        if (c.ShowHidden is bool sh2 && sh2 != _showHidden.Checked) _showHidden.Checked = sh2;
        if (plan) ConfigChanged(); else if (save) _saver.Request();
        if (chart) UpdateChartWindow();
        return error;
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

    // ================= Instalação e atualização =================

    static string InstallText(Version? installed) => installed != null && installed < Installer.Current
        ? $"A Central do PC instalada neste PC é a versão {installed}. Atualizar para a {AppInfo.Version}?\n\nOs perfis e ajustes continuam os mesmos."
        : "Instalar a Central do PC neste PC?\n\nEla vai para Arquivos de Programas, ganha atalho no Menu Iniciar e na Área de Trabalho, " +
          "aparece em Aplicativos instalados do Windows e se atualiza sozinha. Os perfis e ajustes continuam os mesmos.";

    void DoInstall()
    {
        try { Installer.Install(); }
        catch (Exception ex)
        {
            Warn("Não consegui instalar: " + ex.Message + "\n\nSe a Central do PC instalada estiver aberta em outra conta do Windows, feche-a e tente de novo.");
            return;
        }
        // Abre a instalada (com os mesmos perfis) e fecha esta
        _saver.Flush();
        _energy.Save(); _saude.Save();
        try { Installer.StartInstalled(Array.Empty<string>()); }
        catch (Exception ex) { Warn("Instalei, mas não consegui abrir a versão instalada: " + ex.Message); return; }
        _noSave = true;
        ExitApp();
    }

    async Task CheckUpdatesAsync(bool manual)
    {
        if (_updBusy || !Installer.IsInstalled) return;
        _updBusy = true;
        SetUpdate("Procurando versão nova…", Theme.Accent);
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(20));
            var r = await Task.Run(() => Installer.CheckAsync(cts.Token));
            _cfg.Update.LastCheck = DateTime.Now;
            _saver.Request();
            if (r == null) { SetUpdate($"Você já está na versão mais nova ({AppInfo.Version}). Procurado {DateTime.Now:dd/MM HH:mm}.", Theme.Good); return; }
            if (Installer.Pending() != r.Version)
            {
                SetUpdate($"Baixando a versão {r.Version}…", Theme.Accent);
                await Task.Run(() => Installer.DownloadAsync(r, cts.Token));
            }
            ShowUpdateReady(r.Version);
            ShowBalloon(10000, "Atualização pronta", $"A versão {r.Version} da Central do PC foi baixada. Clique aqui para atualizar agora, ou ela entra sozinha da próxima vez que o PC ligar.", ToolTipIcon.Info, UpdatePage);
        }
        catch (Exception ex)
        {
            string why = ex is HttpRequestException ? "sem conexão com o GitHub" : ex is OperationCanceledException ? "o GitHub demorou demais" : ex.Message;
            SetUpdate($"Não deu para atualizar: {why}.", Theme.Warn);
        }
        finally { _updBusy = false; }
    }

    void ShowUpdateReady(Version v)
    {
        SetUpdate($"Versão {v} baixada e pronta. Entra quando o programa reiniciar (ou clique em \"Atualizar agora\").", Theme.Good);
        if (_updBtn != null) { _updBtn.Text = "Atualizar agora"; _updBtn.Glyph = Icon2.Play; _updBtn.Style = NiceButton.Kind.Primary; _updBtn.Invalidate(); }
    }

    void SetUpdate(string text, Color color)
    {
        if (_updState == null || _updState.IsDisposed) return;
        _updState.Text = text;
        _updState.ForeColor = color;
    }

    /// <summary>Reinicia para a versão baixada entrar (o exe troca ao abrir, antes de mexer no hardware).</summary>
    void ApplyUpdateNow()
    {
        if (Installer.Pending() is not Version v) return;
        if (_sessions.Current != null &&
            MessageBox.Show(this, "Uma sessão está sendo gravada. Atualizar agora termina a gravação. Continuar?", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            return;
        _tray.ShowBalloonTip(3000, "Atualizando", $"A Central do PC vai fechar e abrir de novo na versão {v}.", ToolTipIcon.Info);
        Restart();
    }

    /// <summary>
    /// Versão nova baixada: instala sozinha quando ninguém mexe no PC há 10 minutos, sem jogo aberto,
    /// sem gravação de sessão e sem teste de overclock. O programa fecha e abre de novo em poucos segundos.
    /// </summary>
    void ApplyWhenIdle()
    {
        if (_updBusy || _exiting || _sessions.Current != null || _sessions.GameRunning || _ocPage?.RunningTest != null) return;
        // "Desligar quando terminar o download" não sobrevive ao reinício, e um aviso de desligar pode estar contando
        if (_power is { } pw && (pw.AfterIdleNetwork || pw.PendingAction != null || pw.TimerAt != null)) return;
        if (Installer.UserIdle() < TimeSpan.FromMinutes(10)) return;
        if (Installer.Pending() == null) return;
        Restart(hidden: !Visible || WindowState == FormWindowState.Minimized);
    }

    void Restart(bool skipSave = false, bool hidden = false)
    {
        // Grava antes de abrir a nova instância, senão ela pode ler o arquivo antigo.
        if (!skipSave) _saver.Flush(); else _saver.Cancel();
        _energy.Save(); _saude.Dispose();
        SaveHistory();
        _noSave = true;
        Process.Start(new ProcessStartInfo(Application.ExecutablePath, hidden ? "--reiniciar --minimizado" : "--reiniciar") { UseShellExecute = false });
        ExitApp();
    }

    /// <summary>Passagem de turno (3.27): a Central do usuário pediu a vez à instância sem janela, que sai como o "Sair" da bandeja.</summary>
    public void QuitForHandoff() { if (!_exiting) ExitApp(); }

    void ExitApp()
    {
        _exiting = true;
        _hw.Shutdown();
        Close(); // Application.Run(this) termina no fechamento da janela principal.
    }

    protected override void SetVisibleCore(bool value)
    {
        if (_startHidden && !_allowShow)
        {
            if (!IsHandleCreated) CreateHandle();
            base.SetVisibleCore(false);
            if (!_runtimeStarted) BeginInvoke(StartRuntime);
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
        SystemEvents.SessionEnding -= OnSessionEnding;
        _hw.Updated -= OnHardwareUpdated;
        _updTimer.Dispose();
        _hw.Shutdown();
        _ocPage?.Shutdown();
        StopPhoneMenu();
        if (_noSave) _saver.Cancel(); else _saver.Flush();
        _timeline.Dispose();
        _clima.Dispose();
        _sessions.Dispose();
        StopRgb();
        _energy.Save(); _saude.Dispose();
        SaveHistory();
        _remote.Dispose();
        CloseNewWindow();
        _tray.Visible = false;
        _tray.Dispose();
        _trayIcon?.Dispose();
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
