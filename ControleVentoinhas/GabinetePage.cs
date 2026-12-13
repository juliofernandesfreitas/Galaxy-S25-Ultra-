using System.Globalization;

namespace ControleVentoinhas;

/// <summary>
/// Aba Gabinete: simulador do ar do gabinete. Cenários prontos, rotação de cada ventoinha, filtro do topo e
/// carga térmica mudam só a simulação (nada é aplicado nas ventoinhas de verdade). Clique nas peças para ver os dados.
/// </summary>
public class GabinetePage : Panel
{
    readonly AppConfig _cfg;
    readonly HardwareService _hw;
    readonly Action _save;
    static readonly CultureInfo Br = CultureInfo.GetCultureInfo("pt-BR");

    readonly ChassisView _chassis = new() { Dock = DockStyle.Fill, Is3D = true };
    readonly LayerBar _views = new();
    // Como o ar aparece e o que vai escrito no 3D
    readonly Segmented _airStyle = new(ChassisScene3D.StyleInfo.Select(i => i.Short).ToArray()) { ItemColors = new[] { Theme.Sky, Theme.Teal, Theme.Lime, Theme.Orange } };
    readonly Toggle _showNames = new() { Checked = true, Tint = Theme.Yellow };
    readonly Toggle _showRpm = new() { Checked = true, Tint = Theme.Teal };
    readonly Card _scenCard, _fanCard, _loadCard, _simCard, _telCard, _infoCard, _mountCard;
    // Assistente de montagem: testa os lugares e sentidos das ventoinhas na simulação dos fluidos
    readonly NiceButton _mountGo = new("Achar a melhor montagem", NiceButton.Kind.Primary, Icon2.Wand) { Height = 34 };
    readonly Label _mountText = new() { AutoSize = false, ForeColor = Theme.SubText, BackColor = Theme.Surface, Font = Ui.F(8.5f) };
    readonly FlowLayoutPanel _mountList = new() { FlowDirection = FlowDirection.TopDown, WrapContents = false, BackColor = Theme.Surface };
    readonly List<ScenarioItem> _mountItems = new();
    MountReport? _mountShown;
    MountPlan? _plan;
    readonly List<ScenarioItem> _scenarios = new();
    readonly Toggle _filter = new() { Checked = true, Tint = Theme.Teal };
    readonly Label _filterText = new() { AutoSize = false, ForeColor = Theme.SubText, BackColor = Theme.Surface, Height = 18 };
    readonly List<(Label name, Label value, Slider slider)> _fanRows = new();
    readonly Toggle _liveLoad = new() { Checked = true, Tint = Theme.Orange };
    readonly Slider _cpuW = new() { Minimum = 0, Maximum = 150 }, _gpuW = new() { Minimum = 0, Maximum = 120 };
    readonly Label _cpuWText = new() { ForeColor = Theme.Text, BackColor = Theme.Surface, AutoSize = false, Height = 18 };
    readonly Label _gpuWText = new() { ForeColor = Theme.Text, BackColor = Theme.Surface, AutoSize = false, Height = 18 };
    readonly SimTiles _tiles = new() { Dock = DockStyle.Fill };
    readonly Label _info = new() { Dock = DockStyle.Fill, ForeColor = Theme.Text, BackColor = Theme.Surface };
    readonly HudTitle _infoTitle = new("Inspeção", "Clique numa peça do gabinete") { Dock = DockStyle.Top, Dot = Theme.Yellow };

    CaseSetup _base = CaseSetup.Default(), _sim = CaseSetup.Default();
    float?[] _rpm = Array.Empty<float?>();
    int _scenario;
    bool _syncing;
    HardwareSnapshot? _snap;
    AirflowResult? _liveAir, _simAir;
    ChassisData? _data;
    string? _selected;

    static readonly (string title, string sub, string badge)[] Scenarios =
    {
        ("Atual: 1 entrada / 3 saídas", "Como está hoje, com a rotação lida agora", "AO VIVO"),
        ("Otimizado: 2 entradas / 2 saídas", "Vira a RGB do topo da frente para entrada, na frente", "2+2"),
        ("Silencioso: Delta em 55%", "Delta a ~1.600 RPM pela curva da placa", "−RUÍDO"),
        ("Personalizado", "Do jeito que você deixou nos controles", "SEU"),
    };

    readonly History _history;

    public GabinetePage(AppConfig cfg, HardwareService hw, History history, Action save)
    {
        _cfg = cfg; _hw = hw; _save = save; _history = history;
        BackColor = Theme.Back;
        AutoScroll = true;
        Ui.HudBackground(this);
        _base = cfg.Case ?? CaseSetup.Default();

        // ----- Esquerda: cenários, filtro, rotação, carga -----
        _scenCard = new Card { Padding = new Padding(14, 12, 14, 12) };
        var scenList = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, BackColor = Theme.Surface };
        for (int i = 0; i < Scenarios.Length; i++)
        {
            int idx = i;
            var it = new ScenarioItem(Scenarios[i].title, Scenarios[i].sub, Scenarios[i].badge, i == 0 ? Theme.Sky : i == 1 ? Theme.Lime : i == 2 ? Theme.Teal : Theme.Orange) { Margin = new Padding(0, 0, 0, 8) };
            it.Click += (_, _) => { if (idx < 3) ApplyScenario(idx); };
            _scenarios.Add(it);
            scenList.Controls.Add(it);
        }
        scenList.Resize += (_, _) => { foreach (var s in _scenarios) s.Width = scenList.ClientSize.Width - 2; };
        _scenCard.Controls.Add(scenList);
        _scenCard.Controls.Add(new HudTitle("Cenários prontos", "Mudam só a simulação") { Dock = DockStyle.Top, Dot = Theme.Sky });

        _mountCard = new Card { Padding = new Padding(14, 12, 14, 12) };
        var mountFlow = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, BackColor = Theme.Surface };
        _mountGo.Margin = new Padding(0, 0, 0, 6);
        _mountText.Margin = new Padding(0, 0, 0, 6);
        _mountList.Margin = new Padding(0);
        mountFlow.Controls.AddRange(new Control[] { _mountGo, _mountText, _mountList });
        mountFlow.Resize += (_, _) =>
        {
            int w = Math.Max(1, mountFlow.ClientSize.Width - 2);
            _mountGo.Width = w; _mountText.Width = w; _mountList.Width = w;
            foreach (var it in _mountItems) it.Width = w;
            FitMountText();
        };
        _mountCard.Controls.Add(mountFlow);
        _mountCard.Controls.Add(new HudTitle("Assistente de montagem", "Onde cada ventoinha fica melhor") { Dock = DockStyle.Top, Dot = Theme.Lime, Badge = "FLUIDOS", BadgeColor = Theme.Lime });
        _mountGo.Click += (_, _) =>
        {
            var snapNow = _snap ?? _hw.Latest;
            if (snapNow == null) return;
            MountJob.Shared.Start(MountAdvisor.FromLive(_cfg, _hw, _history));
        };
        _fanCard = new Card { Padding = new Padding(14, 12, 14, 12) };
        var fanList = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, BackColor = Theme.Surface };
        var filterRow = new Panel { Height = 46, BackColor = Theme.Surface, Margin = new Padding(0, 0, 0, 8) };
        var filterName = new Label { Text = "Filtro magnético do topo", ForeColor = Theme.Text, BackColor = Theme.Surface, Font = Ui.Semi(9.5f), AutoSize = false, Height = 22, Location = new Point(0, 0) };
        _filterText.Location = new Point(0, 24);
        _filter.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        filterRow.Controls.AddRange(new Control[] { filterName, _filterText, _filter });
        filterRow.Resize += (_, _) => { _filter.Location = new Point(filterRow.Width - _filter.Width, 10); filterName.Width = _filterText.Width = filterRow.Width - _filter.Width - 8; };
        _filter.CheckedChanged += (_, _) => { if (!_syncing) { ApplyFilter(); Recompute(); } };
        fanList.Controls.Add(filterRow);
        for (int i = 0; i < _base.Fans.Count; i++)
        {
            int idx = i;
            var f = _base.Fans[i];
            var color = f.Intake ? Theme.Sky : Theme.Lime;
            var row = new Panel { Height = 54, BackColor = Theme.Surface, Margin = new Padding(0, 0, 0, 4) };
            var name = new Label { ForeColor = color, BackColor = Theme.Surface, Font = Ui.Semi(9f), AutoSize = false, Height = 20, Location = new Point(0, 0) };
            var value = new Label { ForeColor = Theme.Text, BackColor = Theme.Surface, Font = Ui.Mono(8.5f), AutoSize = false, Height = 20, TextAlign = ContentAlignment.TopRight };
            var sl = new Slider { Minimum = 0, Maximum = (int)f.MaxRpm, Location = new Point(0, 22) };
            sl.ValueChanged += (_, _) =>
            {
                if (_syncing) return;
                EnsureRpmArray();
                _rpm[idx] = sl.Value;
                SetScenario(3);
                Recompute();
            };
            row.Controls.AddRange(new Control[] { name, value, sl });
            row.Resize += (_, _) => { name.Width = row.Width * 6 / 10; value.Location = new Point(row.Width * 6 / 10, 0); value.Width = row.Width - value.Left; sl.Width = row.Width; };
            _fanRows.Add((name, value, sl));
            fanList.Controls.Add(row);
        }
        var reset = new NiceButton("Voltar ao real", NiceButton.Kind.Secondary, Icon2.Play) { Height = 30, Width = 150, Margin = new Padding(0, 4, 0, 0) };
        reset.Click += (_, _) => ApplyScenario(0);
        fanList.Controls.Add(reset);
        fanList.Resize += (_, _) => { foreach (Control c in fanList.Controls) if (c is Panel) c.Width = fanList.ClientSize.Width - 2; };
        _fanCard.Controls.Add(fanList);
        _fanCard.Controls.Add(new HudTitle("Rotação de cada ventoinha", "Arraste para simular outra rotação") { Dock = DockStyle.Top, Dot = Theme.Lime });

        _loadCard = new Card { Padding = new Padding(14, 12, 14, 12) };
        var loadList = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, BackColor = Theme.Surface };
        var liveRow = new Panel { Height = 28, BackColor = Theme.Surface };
        var liveName = new Label { Text = "Usar o consumo de agora", ForeColor = Theme.Text, BackColor = Theme.Surface, AutoSize = false, Height = 22, Location = new Point(0, 2) };
        liveRow.Controls.AddRange(new Control[] { liveName, _liveLoad });
        liveRow.Resize += (_, _) => { _liveLoad.Location = new Point(liveRow.Width - _liveLoad.Width, 2); liveName.Width = liveRow.Width - _liveLoad.Width - 8; };
        _liveLoad.CheckedChanged += (_, _) => { if (!_syncing) { if (!_liveLoad.Checked) SetScenario(3); Recompute(); } };
        loadList.Controls.Add(liveRow);
        foreach (var (lbl, sl) in new[] { (_cpuWText, _cpuW), (_gpuWText, _gpuW) })
        {
            sl.ValueChanged += (_, _) => { if (_syncing) return; _syncing = true; _liveLoad.Checked = false; _syncing = false; SetScenario(3); Recompute(); };
            loadList.Controls.Add(lbl);
            loadList.Controls.Add(sl);
        }
        loadList.Resize += (_, _) => { foreach (Control c in loadList.Controls) c.Width = loadList.ClientSize.Width - 2; };
        _loadCard.Controls.Add(loadList);
        _loadCard.Controls.Add(new HudTitle("Carga térmica do PC", "Watts do processador e da placa de vídeo") { Dock = DockStyle.Top, Dot = Theme.Orange });

        // ----- Meio: o gabinete -----
        _simCard = new Card { Padding = new Padding(14, 12, 14, 12) };
        _simCard.Controls.Add(_chassis);
        // Estilo do ar + nomes + RPM (quebra em duas linhas se o cartão for estreito)
        var optsRow = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = true, BackColor = Theme.Surface, Padding = new Padding(0, 0, 0, 6) };
        _airStyle.Margin = new Padding(0, 0, 14, 4);
        optsRow.Controls.Add(_airStyle);
        optsRow.Controls.Add(Labeled("Nomes", _showNames));
        optsRow.Controls.Add(Labeled("RPM", _showRpm));
        _simCard.Controls.Add(optsRow);
        var viewsRow = new Panel { Dock = DockStyle.Top, Height = _views.Height + 8, BackColor = Theme.Surface };
        viewsRow.Controls.Add(_views);
        _simCard.Controls.Add(viewsRow);
        _simCard.Controls.Add(new HudTitle("Simulador do gabinete 3D", "Física dos fluidos · arraste para girar · clique nas peças") { Dock = DockStyle.Top, Dot = Theme.Teal, Badge = "SIMULAÇÃO", BadgeColor = Theme.Teal });
        _views.Value = (CaseLayer)(cfg.CaseLayers & 15);
        _chassis.Layers = _views.Value;
        _views.Changed += (_, _) => { _chassis.Layers = _views.Value; _cfg.CaseLayers = (int)_views.Value; _save(); };
        _chassis.PartClicked += id => { _selected = id; _chassis.Selected = id; ShowInfo(); };
        var scene = _chassis.Scene3D!;
        _airStyle.SelectedIndex = Math.Clamp(cfg.CaseAirStyle, 0, ChassisScene3D.StyleInfo.Length - 1);
        _showNames.Checked = cfg.CaseShowNames;
        _showRpm.Checked = cfg.CaseShowFanSpeeds;
        scene.Style = ChassisScene3D.StyleInfo[_airStyle.SelectedIndex].Style;
        scene.ShowNames = _showNames.Checked;
        scene.ShowFanSpeeds = _showRpm.Checked;
        _airStyle.SelectedIndexChanged += (_, _) =>
        {
            if (_airStyle.SelectedIndex < 0) return;
            scene.Style = ChassisScene3D.StyleInfo[_airStyle.SelectedIndex].Style;
            _cfg.CaseAirStyle = _airStyle.SelectedIndex; _save(); _chassis.Invalidate();
        };
        _showNames.CheckedChanged += (_, _) => { scene.ShowNames = _showNames.Checked; _cfg.CaseShowNames = _showNames.Checked; _save(); _chassis.Invalidate(); };
        _showRpm.CheckedChanged += (_, _) => { scene.ShowFanSpeeds = _showRpm.Checked; _cfg.CaseShowFanSpeeds = _showRpm.Checked; _save(); _chassis.Invalidate(); };

        // ----- Direita: telemetria e inspeção -----
        _telCard = new Card { Padding = new Padding(14, 12, 14, 12) };
        _telCard.Controls.Add(_tiles);
        _telCard.Controls.Add(new HudTitle("Telemetria da simulação", "Comparada com o real agora") { Dock = DockStyle.Top, Dot = Theme.Sky, Badge = "ESTIMATIVA", BadgeColor = Theme.Warn });
        _infoCard = new Card { Padding = new Padding(14, 12, 14, 12) };
        _info.Font = Ui.F(9.5f);
        _infoCard.Controls.Add(_info);
        _infoCard.Controls.Add(_infoTitle);

        Controls.AddRange(new Control[] { _scenCard, _mountCard, _fanCard, _loadCard, _simCard, _telCard, _infoCard });
        Resize += (_, _) => LayoutPage();
        ApplyScenario(0);
        ShowInfo();
        // ShowMount chama LayoutPage. Todos os cartões e cenários precisam existir primeiro.
        MountJob.Shared.Changed += OnMountChanged;
        Disposed += (_, _) => MountJob.Shared.Changed -= OnMountChanged;
        ShowMount(MountJob.Shared.State);
    }

    /// <summary>Chave com o nome do lado (clicar no nome também liga e desliga).</summary>
    static Control Labeled(string text, Toggle t)
    {
        var font = Ui.Semi(9f);
        int lw = TextRenderer.MeasureText(text, font).Width;
        var p = new Panel { Height = 32, Width = lw + 8 + t.Width + 2, BackColor = Theme.Surface, Margin = new Padding(0, 0, 14, 4) };
        var l = new Label { Text = text, AutoSize = false, Font = font, ForeColor = Theme.Text, BackColor = Theme.Surface, Cursor = Cursors.Hand, TextAlign = ContentAlignment.MiddleLeft, Bounds = new Rectangle(0, 0, lw + 4, 32) };
        l.Click += (_, _) => t.Checked = !t.Checked;
        t.Location = new Point(lw + 8, (32 - t.Height) / 2);
        p.Controls.Add(l);
        p.Controls.Add(t);
        return p;
    }

    bool _layingOut;
    void LayoutPage()
    {
        if (_layingOut || Disposing || IsDisposed) return;
        _layingOut = true;
        try { ArrangeCards(); }
        finally { _layingOut = false; }
    }

    void ArrangeCards()
    {
        const int pad = 16, gap = 14;
        int avail = ClientSize.Width - pad * 2;
        int leftW = Math.Clamp(avail / 4, 290, 360), rightW = Math.Clamp(avail / 4, 280, 340);
        int midW = Math.Max(420, avail - leftW - rightW - gap * 2);
        var o = AutoScrollPosition;
        int x = pad + o.X, y = pad + o.Y;
        int scenH = 46 + Scenarios.Length * 64 + 8;
        int fanH = 46 + 54 + _fanRows.Count * 58 + 44;
        int loadH = 46 + 28 + 2 * (18 + 30) + 16;
        _scenCard.Bounds = new Rectangle(x, y, leftW, scenH);
        // A largura altera a quebra de linhas e a altura da descrição.
        _mountCard.Width = leftW;
        int mountH = 46 + 40 + _mountText.Height + 6 + _mountItems.Count * 64 + 8;
        _mountCard.Bounds = new Rectangle(x, y + scenH + gap, leftW, mountH);
        int y2 = y + scenH + mountH + gap * 2;
        _fanCard.Bounds = new Rectangle(x, y2, leftW, fanH);
        _loadCard.Bounds = new Rectangle(x, y2 + fanH + gap, leftW, loadH);
        int leftH = scenH + mountH + fanH + loadH + gap * 3;
        int midH = Math.Max(620, Math.Min(leftH, ClientSize.Height - pad * 2));
        _simCard.Bounds = new Rectangle(x + leftW + gap, y, midW, midH);
        int telH = 46 + SimTiles.PreferredHeight + 8;
        _telCard.Bounds = new Rectangle(x + leftW + midW + gap * 2, y, rightW, telH);
        _infoCard.Bounds = new Rectangle(x + leftW + midW + gap * 2, y + telH + gap, rightW, Math.Max(240, midH - telH - gap));
    }

    // ================= Cenários =================

    void EnsureRpmArray()
    {
        if (_rpm.Length != _sim.Fans.Count) _rpm = new float?[_sim.Fans.Count];
    }

    void SetScenario(int i)
    {
        _scenario = i;
        for (int k = 0; k < _scenarios.Count; k++) _scenarios[k].Selected = k == i;
        if (i != 3 || _plan == null) { foreach (var m in _mountItems) m.Selected = false; if (i != 3) _plan = null; }
    }

    // ================= Assistente de montagem =================

    void OnMountChanged()
    {
        if (IsDisposed || !IsHandleCreated) return;
        try { BeginInvoke(() => { if (!Disposing && !IsDisposed) ShowMount(MountJob.Shared.State); }); } catch (InvalidOperationException) { }
    }

    void ShowMount(MountState st)
    {
        _mountGo.Enabled = !st.Busy;
        _mountGo.Text = st.Busy ? $"Simulando… {st.Progress * 100:0}%" : st.Report == null ? "Achar a melhor montagem" : "Simular de novo";
        _mountGo.Invalidate();
        var r = st.Report;
        _mountText.ForeColor = st.Error != null ? Theme.Danger : Theme.SubText;
        _mountText.Text = st.Error ?? (st.Busy && r == null
            ? "Testando cada ventoinha em cada lugar (frente, topo e traseira) e nos dois sentidos, com o ar de um jogo."
            : r == null ? "Testa cada ventoinha em cada lugar do gabinete e nos dois sentidos, na simulação dos fluidos, e mostra as melhores."
            : r.Summary + $"  ({r.Tested} montagens testadas, {r.Simulated} na simulação dos fluidos, com {r.CpuW:0} W no processador e {r.GpuW:0} W na placa de vídeo.)");
        if (r != null && !ReferenceEquals(r, _mountShown))
        {
            _mountShown = r;
            foreach (var it in _mountItems) it.Dispose();
            _mountItems.Clear();
            _mountList.Controls.Clear();
            for (int i = 1; i < r.Plans.Count; i++)
            {
                var plan = r.Plans[i];
                var color = i == 1 ? Theme.Lime : i == 2 ? Theme.Teal : Theme.Sky;
                string sub = plan.Steps.Count > 0 ? plan.Steps[0] : plan.Why;
                var it = new ScenarioItem(plan.Title, sub, plan.Badge, color) { Margin = new Padding(0, 0, 0, 8), Width = _mountList.Width };
                it.Click += (_, _) => ApplyPlan(plan, it);
                _mountItems.Add(it);
                _mountList.Controls.Add(it);
            }
            _mountList.Height = _mountItems.Count * 64;
        }
        FitMountText();
        LayoutPage();
    }

    void FitMountText()
    {
        int w = Math.Max(100, _mountText.Width);
        _mountText.Height = TextRenderer.MeasureText(_mountText.Text, _mountText.Font, new Size(w, 0), TextFormatFlags.WordBreak).Height + 4;
    }

    /// <summary>Mostra a montagem sugerida no simulador 3D (só a simulação muda) e explica o que fazer.</summary>
    void ApplyPlan(MountPlan plan, ScenarioItem item)
    {
        _plan = plan;
        _sim = plan.ToSetup(_base);
        _rpm = new float?[_sim.Fans.Count];
        _syncing = true;
        _liveLoad.Checked = true;
        _syncing = false;
        SetScenario(3);
        foreach (var m in _mountItems) m.Selected = ReferenceEquals(m, item);
        Recompute();
        _selected = "montagem";
        _chassis.Selected = null;
        ShowInfo();
    }

    void ApplyScenario(int i)
    {
        _sim = _base.Clone();
        _rpm = new float?[_sim.Fans.Count];
        if (i == 1)
        {
            // A RGB do topo mais perto da frente vira entrada na frente, embaixo da que já está lá
            var top = _sim.Fans.Where(f => f.Side == CaseSide.Topo && !f.Intake).OrderByDescending(f => f.Pos).FirstOrDefault();
            var front = _sim.Fans.FirstOrDefault(f => f.Side == CaseSide.Frente && f.Intake);
            if (top != null)
            {
                top.Side = CaseSide.Frente; top.Intake = true; top.Filter = false; top.Pos = 0.74f; top.Name = "Frente RGB 2";
                if (front != null) front.Pos = 0.38f;
            }
        }
        else if (i == 2)
        {
            int d = _sim.Fans.FindIndex(f => !f.Intake && !f.Fixed);
            if (d >= 0) _rpm[d] = _sim.Fans[d].MaxRpm * 0.55f;
        }
        _syncing = true;
        _liveLoad.Checked = true;
        _syncing = false;
        SetScenario(i);
        ApplyFilter();
        Recompute();
    }

    void ApplyFilter()
    {
        // O filtro fica onde ele está no gabinete de verdade (no topo); desligado = simula sem ele
        for (int i = 0; i < _sim.Fans.Count && i < _base.Fans.Count; i++)
            if (_base.Fans[i].Filter && _sim.Fans[i].Side == _base.Fans[i].Side) _sim.Fans[i].Filter = _filter.Checked;
        _filterText.Text = _filter.Checked ? $"Instalado · segura {_sim.FilterLoss * 100:0}% do ar que sai por cima" : "Sem filtro (simulação)";
        _filterText.ForeColor = _filter.Checked ? Theme.Teal : Theme.SubText;
    }

    // ================= Leituras =================

    /// <summary>Leitura nova (chamada pela janela quando esta aba está aberta).</summary>
    public void OnSnapshot(HardwareSnapshot snap)
    {
        _snap = snap;
        Recompute();
    }

    void Recompute()
    {
        var snap = _snap ?? _hw.Latest;
        if (snap == null) return;
        EnsureRpmArray();
        var d = ChassisView.Read(snap, _hw, _cfg, out var read);
        _liveAir = AirflowModel.Compute(_base, read, snap.CpuW, snap.GpuW);
        float? cpuW = snap.CpuW, gpuW = snap.GpuW;
        if (_liveLoad.Checked)
        {
            _syncing = true;
            _cpuW.Value = (int)Math.Round(cpuW ?? 0);
            _gpuW.Value = (int)Math.Round(gpuW ?? 0);
            _syncing = false;
        }
        else { cpuW = _cpuW.Value; gpuW = _gpuW.Value; }
        _cpuWText.Text = $"Processador: {_cpuW.Value} W" + (_liveLoad.Checked ? " (agora)" : "");
        _gpuWText.Text = $"Placa de vídeo: {_gpuW.Value} W" + (_liveLoad.Checked ? " (agora)" : "");

        _simAir = AirflowModel.Compute(_sim, read, cpuW, gpuW, i => i < _rpm.Length ? _rpm[i] : null);
        // Temperatura das peças: a de agora + o quanto o ar de dentro muda + o calor extra (estimativa)
        float dAir = _simAir.InteriorC - _liveAir.InteriorC;
        if (d.CpuT is float ct) d.CpuT = ct + dAir + ((cpuW ?? 0) - (snap.CpuW ?? 0)) * 0.3f;
        if (d.GpuT is float gt) d.GpuT = gt + dAir + ((gpuW ?? 0) - (snap.GpuW ?? 0)) * 0.35f;
        d.CpuW = cpuW; d.GpuW = gpuW;
        d.Air = _simAir;
        _data = d;
        _chassis.Show(d);

        // Controles de rotação mostram a rotação usada (lida, quando não mexeu)
        _syncing = true;
        for (int i = 0; i < _fanRows.Count && i < _simAir.Fans.Count; i++)
        {
            var ff = _simAir.Fans[i];
            var (name, value, sl) = _fanRows[i];
            name.Text = $"{ff.Fan.Name} · {(ff.Fan.Intake ? "entrada" : "saída")}";
            name.ForeColor = ff.Fan.Intake ? Theme.Sky : Theme.Lime;
            sl.Maximum = (int)ff.Fan.MaxRpm;
            sl.Value = (int)Math.Round(ff.RpmUsed);
            value.Text = $"{ff.RpmUsed:0} RPM · {ff.Cfm:0} CFM";
        }
        _syncing = false;
        _tiles.Set(_simAir, _liveAir, d, snap);
        if (_selected != null) ShowInfo();
    }

    // ================= Inspeção =================

    void ShowInfo()
    {
        string F(float v, string f) => v.ToString(f, Br);
        var a = _simAir;
        var d = _data;
        string title = "Diagnóstico do gabinete", text;
        if (_selected == null || a == null || d == null)
        {
            text = "Clique no processador, na placa de vídeo, no SSD, na fonte, em qualquer ventoinha ou no filtro para ver os dados.\n\n" +
                   (a?.Tip ?? "");
        }
        else if (_selected == "montagem" && _plan is MountPlan pl)
        {
            title = pl.Title;
            var sb = new System.Text.StringBuilder();
            sb.AppendLine(pl.Why);
            sb.AppendLine();
            if (pl.Steps.Count == 0) sb.AppendLine("Nada a mudar.");
            int n = 0;
            foreach (var st in pl.Steps) sb.AppendLine(st.StartsWith("Dica") ? "\n" + st : $"{++n}. {st}");
            sb.AppendLine();
            sb.AppendLine($"Ar no processador: {F(pl.CpuAirC, "0.0")} °C ({F(pl.CpuDeltaC, "+0.0;−0.0;0.0")})");
            sb.AppendLine($"Ar na placa de vídeo: {F(pl.GpuAirC, "0.0")} °C ({F(pl.GpuDeltaC, "+0.0;−0.0;0.0")})");
            sb.AppendLine($"Pressão: {F(pl.PressurePa, "+0.0;−0.0;0.0")} Pa · {F(pl.UnfilteredPct, "0")}% sem filtro");
            text = sb.ToString();
        }
        else if (_selected.StartsWith("fan:") && int.TryParse(_selected[4..], out int i) && i < a.Fans.Count)
        {
            var ff = a.Fans[i];
            var f = ff.Fan;
            title = f.Name;
            string lugar = f.Side switch { CaseSide.Frente => "na frente", CaseSide.Topo => "no topo", CaseSide.Tras => "atrás", _ => "no fundo" };
            text = $"{(f.Intake ? "Entrada" : "Saída")} de ar {lugar}{(f.Filter ? ", atrás do filtro" : "")}.\n" +
                   $"Catálogo: {F(f.Cfm, "0.#")} CFM, {f.MaxRpm:0} RPM, {F(f.PressureMm, "0.0")} mmH₂O, {f.SizeMm} mm.\n" +
                   (f.Fixed ? "Ligada direto no 12 V (sem controle pela placa).\n" : "Controlada pela placa-mãe (PWM).\n") +
                   $"\nAgora na simulação: {ff.RpmUsed:0} RPM\nFluxo livre: {F(ff.FreeCfm, "0")} CFM\nFluxo com a pressão de dentro: {F(ff.Cfm, "0")} CFM";
        }
        else
        {
            switch (_selected)
            {
                case "cpu":
                    title = d.CpuName;
                    text = $"Temperatura: {T(d.CpuT)}\nConsumo: {W(d.CpuW)}\nCooler: {(d.CpuRpm is float cr ? $"{cr:0} RPM" : "--")}\n\n" +
                           "O cooler torre puxa o ar que vem da frente e joga para trás, direto na Delta.";
                    break;
                case "gpu":
                    title = d.GpuName;
                    text = $"Temperatura: {T(d.GpuT)}\nConsumo: {W(d.GpuW)}\nVentoinha: {(d.GpuRpm is float gr ? $"{gr:0} RPM" : "--")}\n\n" +
                           "Placa na horizontal: puxa o ar de baixo e solta o calor dentro do gabinete, que sobe para o processador e as saídas do topo.";
                    break;
                case "ssd":
                    title = string.IsNullOrEmpty(d.SsdName) ? "SSD" : d.SsdName;
                    text = $"Temperatura: {T(d.SsdT)}\n\nSSD M.2 na placa-mãe, embaixo da placa de vídeo: recebe o ar quente que sai dela.";
                    break;
                case "psu":
                    title = "Fonte";
                    text = "Ventoinha virada para baixo: pega ar de fora pelo fundo e solta atrás.\n\n" +
                           "Por isso ela não entra na conta da pressão do gabinete.";
                    break;
                case "filtro":
                    title = "Filtro magnético do topo";
                    text = $"Segura uns {_sim.FilterLoss * 100:0}% do fluxo das ventoinhas de saída do topo.\n\n" +
                           "Como ele fica numa saída, não impede a poeira de entrar: com pressão negativa ela entra pela frente (sem filtro) e pelas frestas.";
                    break;
                default:
                    text = a.Tip ?? "";
                    break;
            }
        }
        _infoTitle.Text = title;
        _infoTitle.Invalidate();
        _info.Text = text;

        static string T(float? v) => v is float f ? $"{f:0} °C" : "--";
        static string W(float? v) => v is float f ? $"{f:0} W" : "--";
    }
}

/// <summary>Um cenário pronto (cartão clicável com selo).</summary>
sealed class ScenarioItem : Control
{
    readonly string _title, _sub, _badge;
    readonly Color _color;
    bool _sel, _hover;
    public bool Selected { get => _sel; set { if (_sel != value) { _sel = value; Invalidate(); } } }

    public ScenarioItem(string title, string sub, string badge, Color color)
    {
        _title = title; _sub = sub; _badge = badge; _color = color;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Height = 56;
        Cursor = Cursors.Hand;
    }

    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Ui.ClearBg(g, this, Theme.Surface);
        Ui.Smooth(g);
        var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        using (var p = Ui.Round(r, 8))
        {
            using (var b = new SolidBrush(_sel ? Theme.Mix(Theme.Surface2, _color, .16f) : _hover ? Theme.Hover : Theme.Surface2)) g.FillPath(b, p);
            using (var pen = new Pen(_sel ? _color : Theme.HudBorder, _sel ? 1.6f : 1)) g.DrawPath(pen, p);
        }
        using var bf = Ui.Mono(7.25f);
        var bs = TextRenderer.MeasureText(_badge, bf);
        var br = new RectangleF(Width - bs.Width - 20, 8, bs.Width + 12, 18);
        using (var bp = Ui.Round(br, 4))
        {
            using (var bb = new SolidBrush(Theme.Alpha(_color, 30))) g.FillPath(bb, bp);
            using (var pen = new Pen(Theme.Alpha(_color, 140))) g.DrawPath(pen, bp);
        }
        TextRenderer.DrawText(g, _badge, bf, Rectangle.Round(br), _color, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        using var tf = Ui.Semi(9.5f);
        using var sf = Ui.F(8.25f);
        TextRenderer.DrawText(g, _title, tf, new Rectangle(10, 8, (int)br.X - 16, 20), _sel ? Theme.Text : Theme.Text, TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
        TextRenderer.DrawText(g, _sub, sf, new Rectangle(10, 30, Width - 20, 18), Theme.SubText, TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
    }
}

/// <summary>Blocos da telemetria da simulação (cada um com o valor real embaixo quando é diferente).</summary>
sealed class SimTiles : Control
{
    public const int PreferredHeight = 5 * 66;
    readonly List<(string label, string value, string sub, Color color, bool wide, float? bar)> _tiles = new();
    static readonly CultureInfo Br = CultureInfo.GetCultureInfo("pt-BR");

    public SimTiles()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
    }

    public void Set(AirflowResult sim, AirflowResult live, ChassisData d, HardwareSnapshot snap)
    {
        string F(float v, string f) => v.ToString(f, Br);
        string Real(float simV, float liveV, string fmt, string unit) => Math.Abs(simV - liveV) < 0.05f ? "igual ao real" : $"real: {F(liveV, fmt)}{unit}";
        float bal = sim.InFansCfm - sim.OutFansCfm, liveBal = live.InFansCfm - live.OutFansCfm;
        var pColor = sim.PressurePa < -0.4f ? Theme.Sky : sim.PressurePa > 0.4f ? Theme.Lime : Theme.Teal;
        _tiles.Clear();
        _tiles.Add(("Entrada efetiva", $"{F(sim.InFansCfm, "0.0")} CFM", Real(sim.InFansCfm, live.InFansCfm, "0.0", " CFM"), Theme.Sky, false, null));
        _tiles.Add(("Exaustão efetiva", $"{F(sim.OutFansCfm, "0.0")} CFM", Real(sim.OutFansCfm, live.OutFansCfm, "0.0", " CFM"), Theme.Lime, false, null));
        _tiles.Add(($"Balanço · pressão {sim.Kind.ToLowerInvariant()}", $"{F(bal, "+0.0;-0.0;0.0")} CFM · {F(sim.PressurePa, "+0.0;-0.0;0.0")} Pa",
            $"{F(sim.UnfilteredShare * 100, "0")}% do ar entra sem filtro · " + Real(bal, liveBal, "+0.0;-0.0;0.0", " CFM"), pColor, true, Math.Clamp(sim.PressurePa / 10f, -1, 1)));
        _tiles.Add(("Ruído estimado", $"{F(sim.NoiseDb, "0.0")} dBA", Real(sim.NoiseDb, live.NoiseDb, "0.0", " dBA"), Theme.Yellow, false, null));
        _tiles.Add(("Interior do gabinete", $"{F(sim.InteriorC, "0.0")} °C", Real(sim.InteriorC, live.InteriorC, "0.0", " °C"), Theme.Orange, false, null));
        _tiles.Add((d.CpuName, d.CpuT is float ct ? $"{F(ct, "0")} °C" : "--", snap.Cpu is float rc ? (d.CpuT is float c2 && Math.Abs(c2 - rc) >= 0.5f ? $"real: {F(rc, "0")} °C" : "igual ao real") : "", Theme.Cpu, false, null));
        _tiles.Add((d.GpuName, d.GpuT is float gt ? $"{F(gt, "0")} °C" : "--", snap.Gpu is float rg ? (d.GpuT is float g2 && Math.Abs(g2 - rg) >= 0.5f ? $"real: {F(rg, "0")} °C" : "igual ao real") : "", Theme.Orange, false, null));
        _tiles.Add(("Trocas de ar", $"{F(sim.AirChangesPerMin, "0")} /min", Real(sim.AirChangesPerMin, live.AirChangesPerMin, "0", " /min"), Theme.Teal, false, null));
        _tiles.Add(("Ar que sai", $"{F(sim.ExhaustC, "0.0")} °C", $"quarto: {F(sim.AmbientC, "0")} °C", Theme.Red, false, null));
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Ui.ClearBg(g, this, Theme.Surface);
        Ui.Smooth(g);
        const int gap = 8, th = 58;
        float colW = (Width - gap) / 2f;
        int col = 0; float y = 0;
        using var lf = Ui.F(8f);
        using var vf = Ui.Mono(11f);
        using var sf = Ui.F(7.5f);
        foreach (var t in _tiles)
        {
            if (t.wide && col == 1) { col = 0; y += th + gap; }
            float x = col * (colW + gap), w = t.wide ? Width - 1 : colW;
            var r = new RectangleF(x + 0.5f, y + 0.5f, w - 1, th);
            using (var p = Ui.Round(r, 6))
            {
                using (var b = new SolidBrush(Theme.Mix(Theme.Surface2, t.color, .07f))) g.FillPath(b, p);
                using (var pen = new Pen(Theme.Alpha(t.color, 90))) g.DrawPath(pen, p);
            }
            TextRenderer.DrawText(g, t.label, lf, new Rectangle((int)x + 8, (int)y + 5, (int)w - 16, 16), Theme.SubText, TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
            TextRenderer.DrawText(g, t.value, vf, new Rectangle((int)x + 8, (int)y + 20, (int)w - 16, 20), t.color, TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
            TextRenderer.DrawText(g, t.sub, sf, new Rectangle((int)x + 8, (int)y + 40, (int)w - 16, 16), Theme.SubText, TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
            if (t.bar is float bv)
            {
                float bx = x + w * 0.62f, bw = w * 0.34f, by = y + 27;
                using (var bb = new SolidBrush(Theme.Grid)) g.FillRectangle(bb, bx, by, bw, 5);
                using (var cb = new SolidBrush(t.color))
                {
                    float mid = bx + bw / 2, end = mid + bv * bw / 2;
                    g.FillRectangle(cb, Math.Min(mid, end), by, Math.Max(2, Math.Abs(end - mid)), 5);
                }
                using var lp = new Pen(Theme.SubText);
                g.DrawLine(lp, bx + bw / 2, by - 3, bx + bw / 2, by + 8);
            }
            if (t.wide) { col = 0; y += th + gap; }
            else if (++col == 2) { col = 0; y += th + gap; }
        }
    }
}
