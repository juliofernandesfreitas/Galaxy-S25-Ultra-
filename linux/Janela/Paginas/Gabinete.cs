using System.Globalization;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using ControleVentoinhas;
using ControleVentoinhasMobile.Services;

namespace CentralDoPC.Janela;

/// <summary>
/// Aba Gabinete: simulador do ar do gabinete em 3D. Cenários prontos, rotação de cada ventoinha, filtro do topo e
/// carga térmica mudam só a simulação (nada é aplicado nas ventoinhas de verdade). Clique nas peças para ver os dados.
/// </summary>
public sealed class PaginaGabinete : Pagina
{
    public override string Nome => "Gabinete";
    static readonly CultureInfo Br = CultureInfo.GetCultureInfo("pt-BR");

    readonly CenaGabinete _cena = new(true);
    readonly StackPanel _camadas = Hud.Row(6);
    // Como o ar aparece e o que vai escrito no 3D (iguais ao programa do Windows)
    readonly Segmentado _estilo = new(ChassisScene3D.StyleInfo.Select(i => i.Short).ToArray()) { Colors = new[] { Hud.Sky, Hud.Teal, Hud.Lime, Hud.Orange } };
    readonly ToggleSwitch _nomes = Hud.Toggle(true, Hud.Yellow), _mostrarRpm = Hud.Toggle(true, Hud.Teal);
    readonly List<ItemCenario> _cenarios = new();
    readonly ToggleSwitch _filtro = Hud.Toggle(true, Hud.Teal);
    readonly TextBlock _filtroText = Hud.Sub("", 11.5);
    readonly StackPanel _fanRows = new() { Spacing = 6 };
    readonly List<(TextBlock name, TextBlock value, Slider slider)> _rows = new();
    readonly ToggleSwitch _ao = Hud.Toggle(true, Hud.Orange);
    readonly Slider _cpuW = new() { Minimum = 0, Maximum = 150 }, _gpuW = new() { Minimum = 0, Maximum = 120 };
    readonly TextBlock _cpuWText = Hud.T("", 12.5), _gpuWText = Hud.T("", 12.5);
    readonly BlocosSim _tiles = new();
    readonly TextBlock _infoTitulo = Hud.Head("Diagnóstico do gabinete", 14);
    readonly TextBlock _info = Hud.T("", 12.5, Hud.Text, wrap: true);
    readonly Grid _grid = new();
    // Assistente de montagem (o serviço simula; aqui só mostra)
    readonly Button _montGo = Hud.Btn("Achar a melhor montagem", Icone.Tipo.Varinha, primary: true);
    readonly TextBlock _montText = Hud.T("Testa cada ventoinha em cada lugar do gabinete e nos dois sentidos, na simulação dos fluidos, e mostra as melhores.", 11.5, Hud.SubText, wrap: true);
    readonly StackPanel _montLista = new() { Spacing = 8 };
    readonly List<ItemCenario> _montItens = new();
    readonly DispatcherTimer _montPoll;
    DateTime? _montVisto;
    MountPlan? _plano;
    readonly Control _esq, _meio, _dir;

    static readonly (string title, string sub, string badge)[] Cenarios =
    {
        ("Atual: 1 entrada / 3 saídas", "Como está hoje, com a rotação lida agora", "AO VIVO"),
        ("Otimizado: 2 entradas / 2 saídas", "Vira a RGB do topo da frente para entrada, na frente", "2+2"),
        ("Silencioso: Delta em 55%", "Delta a ~1.600 RPM pela curva da placa", "−RUÍDO"),
        ("Personalizado", "Do jeito que você deixou nos controles", "SEU"),
    };

    CaseSetup _base = CaseSetup.Default(), _sim = CaseSetup.Default();
    float?[] _rpm = Array.Empty<float?>();
    int _cenario;
    bool _sync, _carregado;
    StatusDto? _s;
    AirflowResult? _liveAir, _simAir;
    float? _cpuSim, _gpuSim;
    string? _sel;

    public PaginaGabinete()
    {
        // ----- Esquerda: cenários, rotação, carga -----
        var cen = Hud.Col(8);
        for (int i = 0; i < Cenarios.Length; i++)
        {
            int idx = i;
            var it = new ItemCenario(Cenarios[i].title, Cenarios[i].sub, Cenarios[i].badge, i == 0 ? Hud.Sky : i == 1 ? Hud.Lime : i == 2 ? Hud.Teal : Hud.Orange);
            it.Clicado += () => { if (idx < 3) Cenario(idx); };
            _cenarios.Add(it);
            cen.Children.Add(it);
        }
        var cenCard = new Cartao(Hud.Col(10, Hud.CardTitle("Cenários prontos", "Mudam só a simulação", Hud.Sky), cen), Hud.Sky);

        var filtroRow = new DockPanel();
        DockPanel.SetDock(_filtro, Dock.Right);
        filtroRow.Children.Add(_filtro);
        filtroRow.Children.Add(Hud.Col(2, Hud.T("Filtro magnético do topo", 13, Hud.Text, FontWeight.SemiBold), _filtroText));
        _filtro.IsCheckedChanged += (_, _) => { if (!_sync) { Filtro(); Recalcular(); } };
        var voltar = Hud.Btn("Voltar ao real", Icone.Tipo.Play);
        voltar.Click += (_, _) => Cenario(0);
        var fanCard = new Cartao(Hud.Col(10, Hud.CardTitle("Rotação de cada ventoinha", "Arraste para simular outra rotação", Hud.Lime), filtroRow, _fanRows, voltar), Hud.Lime);

        var aoRow = new DockPanel();
        DockPanel.SetDock(_ao, Dock.Right);
        aoRow.Children.Add(_ao);
        aoRow.Children.Add(Hud.T("Usar o consumo de agora", 13, Hud.Text, FontWeight.SemiBold));
        _ao.IsCheckedChanged += (_, _) => { if (!_sync) { if (_ao.IsChecked != true) MarcarCenario(3); Recalcular(); } };
        foreach (var sl in new[] { _cpuW, _gpuW })
            sl.PropertyChanged += (_, e) =>
            {
                if (e.Property != Slider.ValueProperty || _sync) return;
                _sync = true; _ao.IsChecked = false; _sync = false;
                MarcarCenario(3);
                Recalcular();
            };
        var loadCard = new Cartao(Hud.Col(8, Hud.CardTitle("Carga térmica do PC", "Watts do processador e da placa de vídeo", Hud.Orange), aoRow, _cpuWText, _cpuW, _gpuWText, _gpuW), Hud.Orange);
        _montGo.HorizontalAlignment = HorizontalAlignment.Stretch;
        var montCard = new Cartao(Hud.Col(10, Hud.CardTitle("Assistente de montagem", "Onde cada ventoinha fica melhor", Hud.Lime), _montGo, _montText, _montLista), Hud.Lime);
        _montGo.Click += (_, _) => _ = Montagem(true);
        _montPoll = new DispatcherTimer(TimeSpan.FromSeconds(0.5), DispatcherPriority.Background, (_, _) => _ = Montagem(false));
        _esq = Hud.Col(14, cenCard, montCard, fanCard, loadCard);

        // ----- Meio: o gabinete -----
        foreach (var (layer, name, _) in ChassisScene3D.LayerInfo)
        {
            var b = Hud.Btn(name);
            b.Padding = new Thickness(11, 5);
            var l = layer;
            b.Click += (_, _) =>
            {
                var v = _cena.Layers ^ l;
                _cena.Layers = v;
                Camadas();
                _ = Acao.Rodar(api => api.PostAsync<JsonElement>("/api/local/case", new { layers = (int)v }), "Não salvei as camadas");
            };
            b.Tag = l;
            _camadas.Children.Add(b);
        }
        var simHead = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        var badge = Hud.Chip("SIMULAÇÃO", Hud.Teal, size: 9.5);
        DockPanel.SetDock(badge, Dock.Right);
        simHead.Children.Add(badge);
        simHead.Children.Add(Hud.CardTitle("Simulador do gabinete 3D", "Física dos fluidos · arraste para girar · clique nas peças", Hud.Teal));
        _cena.Ajuste = Ajustar;
        _cena.PartClicked += id => { _sel = id; Info(); };
        var opcoes = new WrapPanel { Orientation = Orientation.Horizontal };
        _estilo.Margin = new Thickness(0, 0, 16, 6);
        ToolTip.SetTip(_estilo, string.Join("\n", ChassisScene3D.StyleInfo.Select(i => $"{i.Name}: {i.Hint}")));
        opcoes.Children.Add(_estilo);
        foreach (var (nome, t) in new[] { ("Nomes", _nomes), ("RPM", _mostrarRpm) })
        {
            var r = Hud.Row(6, Hud.T(nome, 12.5, Hud.Text, FontWeight.SemiBold), t);
            r.Margin = new Thickness(0, 0, 14, 6);
            r.VerticalAlignment = VerticalAlignment.Center;
            opcoes.Children.Add(r);
        }
        _estilo.Changed += i =>
        {
            if (i < 0) return;
            _cena.Estilo = ChassisScene3D.StyleInfo[i].Style;
            if (!_sync) SalvarOpcoes();
        };
        _nomes.IsCheckedChanged += (_, _) => { _cena.MostrarNomes = _nomes.IsChecked == true; if (!_sync) SalvarOpcoes(); };
        _mostrarRpm.IsCheckedChanged += (_, _) => { _cena.MostrarRpm = _mostrarRpm.IsChecked == true; if (!_sync) SalvarOpcoes(); };
        _meio = new Cartao(Hud.Col(8, simHead, opcoes, _camadas, _cena), Hud.Teal);

        // ----- Direita: telemetria e inspeção -----
        var telHead = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        var est = Hud.Chip("ESTIMATIVA", Hud.Warn, size: 9.5);
        DockPanel.SetDock(est, Dock.Right);
        telHead.Children.Add(est);
        telHead.Children.Add(Hud.CardTitle("Telemetria da simulação", "Comparada com o real agora", Hud.Sky));
        var telCard = new Cartao(Hud.Col(0, telHead, _tiles), Hud.Sky);
        var infoHead = Hud.Row(8, new Border { Width = 7, Height = 7, CornerRadius = new CornerRadius(4), Background = Hud.B(Hud.Yellow) }, _infoTitulo);
        var infoCard = new Cartao(Hud.Col(10, infoHead, Hud.T("Clique numa peça do gabinete", 10.5, Hud.SubText, font: Hud.Mono), _info), Hud.Yellow) { MinHeight = 220 };
        _dir = Hud.Col(14, telCard, infoCard);

        _grid.Children.Add(_esq);
        _grid.Children.Add(_meio);
        _grid.Children.Add(_dir);
        Arrumar(1600);
        _grid.SizeChanged += (_, e) => Arrumar(e.NewSize.Width);
        Content = Rolagem(_grid);
        // As colunas com a altura delas mesmas (não a da linha inteira), para a conta do simulador
        _esq.VerticalAlignment = _meio.VerticalAlignment = _dir.VerticalAlignment = VerticalAlignment.Top;
        SizeChanged += (_, _) => AjustarCena();
        _esq.SizeChanged += (_, _) => AjustarCena();
        Camadas();
        Info();
    }

    double _chrome = 170;

    /// <summary>
    /// Como no Windows: o simulador acompanha a coluna da esquerda, sem passar da altura da janela (no mínimo 620),
    /// para o gabinete inteiro caber na tela cheia sem rolar.
    /// </summary>
    void AjustarCena()
    {
        if (Bounds.Height <= 0) return;
        if (_meio.Bounds.Height > 0 && _cena.Bounds.Height > 0) _chrome = _meio.Bounds.Height - _cena.Bounds.Height;
        double vista = Bounds.Height - 32;                     // a parte visível da aba (sem as margens da rolagem)
        double alvo = _modo == 3 && _esq.Bounds.Height > 0 ? Math.Min(_esq.Bounds.Height, vista) : vista;
        double h = Math.Max(450, Math.Round(Math.Max(620, alvo) - _chrome));
        if (double.IsNaN(_cena.Height) || Math.Abs(_cena.Height - h) > 1) _cena.Height = h;
    }

    int _modo = -1;
    void Arrumar(double w)
    {
        int modo = w >= 1300 ? 3 : w >= 900 ? 2 : 1;
        if (modo == _modo) return;
        _modo = modo;
        foreach (var c in new[] { _esq, _meio, _dir }) c.Margin = new Thickness(0);
        if (modo == 3)
        {
            _grid.ColumnDefinitions = new ColumnDefinitions("300,*,320");
            _grid.RowDefinitions = new RowDefinitions("Auto");
            Pos(_esq, 0, 0); Pos(_meio, 1, 0); Pos(_dir, 2, 0);
            _meio.Margin = new Thickness(14, 0);
        }
        else if (modo == 2)
        {
            _grid.ColumnDefinitions = new ColumnDefinitions("300,*");
            _grid.RowDefinitions = new RowDefinitions("Auto,Auto");
            Pos(_esq, 0, 0); Pos(_meio, 1, 0); Pos(_dir, 1, 1);
            _meio.Margin = new Thickness(14, 0, 0, 0);
            _dir.Margin = new Thickness(14, 14, 0, 0);
        }
        else
        {
            _grid.ColumnDefinitions = new ColumnDefinitions("*");
            _grid.RowDefinitions = new RowDefinitions("Auto,Auto,Auto");
            Pos(_meio, 0, 0); Pos(_esq, 0, 1); Pos(_dir, 0, 2);
            _esq.Margin = _dir.Margin = new Thickness(0, 14, 0, 0);
        }
        Dispatcher.UIThread.Post(AjustarCena, DispatcherPriority.Background);
        static void Pos(Control c, int col, int row) { Grid.SetColumn(c, col); Grid.SetRow(c, row); }
    }

    void SalvarOpcoes() => _ = Acao.Rodar(api => api.PostAsync<JsonElement>("/api/local/case", new
    {
        airStyle = Math.Max(0, _estilo.SelectedIndex), showNames = _nomes.IsChecked == true, showFanSpeeds = _mostrarRpm.IsChecked == true,
    }), "Não salvei as opções do gabinete");

    void Camadas()
    {
        foreach (var b in _camadas.Children.OfType<Button>())
        {
            bool on = b.Tag is CaseLayer l && (_cena.Layers & l) != 0;
            b.Background = Hud.B(on ? Hud.Alpha(Hud.Teal, .2) : Hud.Surface2);
            b.BorderBrush = Hud.B(on ? Hud.Teal : Hud.HudBorder);
            var tb = ((StackPanel)b.Content!).Children.OfType<TextBlock>().Last();
            tb.Foreground = Hud.B(on ? Hud.Text : Hud.SubText);
        }
    }

    public override void Mostrada()
    {
        if (_carregado) return;
        _ = Task.Run(async () =>
        {
            var j = await Acao.Json(api => api.GetAsync<JsonElement>("/api/local/case"), silencioso: true);
            if (j is not JsonElement root) return;
            CaseSetup? setup = null;
            try { setup = root.O("case")?.Deserialize<CaseSetup>(Json.Options); } catch { }
            int layers = (int)(root.N("layers") ?? 1);
            int estilo = Math.Clamp((int)(root.N("airStyle") ?? 0), 0, ChassisScene3D.StyleInfo.Length - 1);
            bool nomes = !root.TryGetProperty("showNames", out var sn) || sn.ValueKind != JsonValueKind.False;
            bool rpm = !root.TryGetProperty("showFanSpeeds", out var sf) || sf.ValueKind != JsonValueKind.False;
            Dispatcher.UIThread.Post(() =>
            {
                _carregado = true;
                _base = setup ?? CaseSetup.Default();
                _cena.Layers = (CaseLayer)(layers & 15);
                Camadas();
                _sync = true;
                _estilo.SelectedIndex = estilo; _cena.Estilo = ChassisScene3D.StyleInfo[estilo].Style;
                _nomes.IsChecked = nomes; _cena.MostrarNomes = nomes;
                _mostrarRpm.IsChecked = rpm; _cena.MostrarRpm = rpm;
                _sync = false;
                MontarFans();
                Cenario(_cenario < 3 ? _cenario : 0);
                _ = Montagem(false);
            });
        });
    }

    void MontarFans()
    {
        _fanRows.Children.Clear();
        _rows.Clear();
        for (int i = 0; i < _base.Fans.Count; i++)
        {
            int idx = i;
            var f = _base.Fans[i];
            var name = Hud.T("", 12.5, f.Intake ? Hud.Sky : Hud.Lime, FontWeight.SemiBold);
            var value = Hud.T("", 11.5, Hud.Text, font: Hud.Mono);
            var sl = new Slider { Minimum = 0, Maximum = f.MaxRpm, Margin = new Thickness(0, -6, 0, -4) };
            sl.PropertyChanged += (_, e) =>
            {
                if (e.Property != Slider.ValueProperty || _sync) return;
                Rpms();
                _rpm[idx] = (float)sl.Value;
                MarcarCenario(3);
                Recalcular();
            };
            var top = new DockPanel();
            DockPanel.SetDock(value, Dock.Right);
            top.Children.Add(value);
            top.Children.Add(name);
            _fanRows.Children.Add(Hud.Col(0, top, sl));
            _rows.Add((name, value, sl));
        }
    }

    void Rpms() { if (_rpm.Length != _sim.Fans.Count) _rpm = new float?[_sim.Fans.Count]; }

    void MarcarCenario(int i)
    {
        _cenario = i;
        for (int k = 0; k < _cenarios.Count; k++) _cenarios[k].Selecionado = k == i;
        if (i != 3) { _plano = null; foreach (var m in _montItens) m.Selecionado = false; }
    }

    // ================= Assistente de montagem =================

    async Task Montagem(bool comecar)
    {
        MountState? st = null;
        if (comecar)
        {
            if (!await Acao.Rodar(async api => st = await api.PostAsync<MountState>("/api/montagem", new { }), "A simulação não começou")) return;
        }
        else st = await Acao.Pegar(api => api.GetAsync<MountState>("/api/montagem"), silencioso: true);
        if (st == null) return;
        MostrarMontagem(st);
        if (st.Busy) _montPoll.Start(); else _montPoll.Stop();
    }

    // Para as fotos de prévia
    public bool MontagemPronta { get; private set; }
    public Task ComecarMontagem() => Montagem(true);
    public void MostrarMelhor() { if (_montItens.Count > 0 && _ultimo?.Report is { Plans.Count: > 1 } r) AplicarPlano(r.Plans[1], _montItens[0]); }
    MountState? _ultimo;

    void MostrarMontagem(MountState st)
    {
        _ultimo = st;
        MontagemPronta = !st.Busy && st.Report != null;
        _montGo.IsEnabled = !st.Busy;
        ((StackPanel)_montGo.Content!).Children.OfType<TextBlock>().Last().Text =
            st.Busy ? $"Simulando… {st.Progress * 100:0}%" : st.Report == null ? "Achar a melhor montagem" : "Simular de novo";
        var r = st.Report;
        _montText.Foreground = Hud.B(st.Error != null ? Hud.Danger : Hud.SubText);
        if (st.Error != null) _montText.Text = st.Error;
        else if (r != null)
            _montText.Text = r.Summary + $"  ({r.Tested} montagens testadas, {r.Simulated} na simulação dos fluidos, com {r.CpuW:0} W no processador e {r.GpuW:0} W na placa de vídeo.)";
        else if (st.Busy) _montText.Text = "Testando cada ventoinha em cada lugar (frente, topo e traseira) e nos dois sentidos, com o ar de um jogo.";
        if (r == null || r.At == _montVisto) return;
        _montVisto = r.At;
        _montItens.Clear();
        _montLista.Children.Clear();
        for (int i = 1; i < r.Plans.Count; i++)
        {
            var plano = r.Plans[i];
            var cor = i == 1 ? Hud.Lime : i == 2 ? Hud.Teal : Hud.Sky;
            var it = new ItemCenario(plano.Title, plano.Steps.Count > 0 ? plano.Steps[0] : plano.Why, plano.Badge, cor);
            it.Clicado += () => AplicarPlano(plano, it);
            _montItens.Add(it);
            _montLista.Children.Add(it);
        }
    }

    void AplicarPlano(MountPlan plano, ItemCenario item)
    {
        _sim = plano.ToSetup(_base);
        _rpm = new float?[_sim.Fans.Count];
        _sync = true; _ao.IsChecked = true; _sync = false;
        MarcarCenario(3);
        _plano = plano;
        foreach (var m in _montItens) m.Selecionado = ReferenceEquals(m, item);
        _sel = "montagem";
        Recalcular();
        Info();
    }

    void Cenario(int i)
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
        _sync = true; _ao.IsChecked = true; _sync = false;
        MarcarCenario(i);
        Filtro();
        Recalcular();
    }

    void Filtro()
    {
        // O filtro fica onde ele está no gabinete de verdade (no topo); desligado = simula sem ele
        for (int i = 0; i < _sim.Fans.Count && i < _base.Fans.Count; i++)
            if (_base.Fans[i].Filter && _sim.Fans[i].Side == _base.Fans[i].Side) _sim.Fans[i].Filter = _filtro.IsChecked == true;
        bool on = _filtro.IsChecked == true;
        _filtroText.Text = on ? $"Instalado · segura {_sim.FilterLoss * 100:0}% do ar que sai por cima" : "Sem filtro (simulação)";
        _filtroText.Foreground = Hud.B(on ? Hud.Teal : Hud.SubText);
    }

    public override void Leitura(StatusDto s)
    {
        _s = s;
        Recalcular();
    }

    void Recalcular()
    {
        if (_s == null) return;
        _cena.Update(_s);
    }

    /// <summary>Roda dentro da cena (depois da leitura): troca o ar de verdade pelo simulado.</summary>
    void Ajustar(ChassisData d, StatusDto s)
    {
        Rpms();
        var read = s.Fans.Select(f => (f.Name, f.Rpm, CenaPaleta.Papel(f) is "cpu" or "gpu")).ToList();
        float? liveCpu = s.Perf?.CpuPowerW, liveGpu = s.Perf?.GpuPowerW;
        _liveAir = AirflowModel.Compute(_base, read, liveCpu, liveGpu);
        float? cpuW = liveCpu, gpuW = liveGpu;
        if (_ao.IsChecked == true)
        {
            _sync = true;
            _cpuW.Value = Math.Round(cpuW ?? 0);
            _gpuW.Value = Math.Round(gpuW ?? 0);
            _sync = false;
        }
        else { cpuW = (float)_cpuW.Value; gpuW = (float)_gpuW.Value; }
        bool live = _ao.IsChecked == true;
        _cpuWText.Text = $"Processador: {_cpuW.Value:0} W" + (live ? " (agora)" : "");
        _gpuWText.Text = $"Placa de vídeo: {_gpuW.Value:0} W" + (live ? " (agora)" : "");
        _simAir = AirflowModel.Compute(_sim, read, cpuW, gpuW, i => i < _rpm.Length ? _rpm[i] : null);
        // Temperatura das peças: a de agora + o quanto o ar de dentro muda + o calor extra (estimativa)
        float dAir = _simAir.InteriorC - _liveAir.InteriorC;
        if (d.CpuT is float ct) d.CpuT = ct + dAir + ((cpuW ?? 0) - (liveCpu ?? 0)) * 0.3f;
        if (d.GpuT is float gt) d.GpuT = gt + dAir + ((gpuW ?? 0) - (liveGpu ?? 0)) * 0.35f;
        d.CpuW = cpuW; d.GpuW = gpuW;
        d.Air = _simAir;
        _cpuSim = d.CpuT; _gpuSim = d.GpuT;

        _sync = true;
        for (int i = 0; i < _rows.Count && i < _simAir.Fans.Count; i++)
        {
            var ff = _simAir.Fans[i];
            var (name, value, sl) = _rows[i];
            name.Text = $"{ff.Fan.Name} · {(ff.Fan.Intake ? "entrada" : "saída")}";
            name.Foreground = Hud.B(ff.Fan.Intake ? Hud.Sky : Hud.Lime);
            sl.Maximum = ff.Fan.MaxRpm;
            sl.Value = Math.Round(ff.RpmUsed);
            value.Text = $"{ff.RpmUsed:0} RPM · {ff.Cfm:0} CFM";
        }
        _sync = false;
        _tiles.Set(_simAir, _liveAir, d, (s.CpuShown ?? s.Temp("virtual:cpu"))?.Value, s.Temp("virtual:gpu")?.Value);
        if (_sel != null) Dispatcher.UIThread.Post(Info);
    }

    void Info()
    {
        string F(float v, string f) => v.ToString(f, Br);
        var a = _simAir;
        var d = _cena.Dados;
        string title = "Diagnóstico do gabinete", text;
        if (_sel == null || a == null)
        {
            text = "Clique no processador, na placa de vídeo, no SSD, na fonte, em qualquer ventoinha ou no filtro para ver os dados.\n\n" + (a?.Tip ?? "");
        }
        else if (_sel == "montagem" && _plano is MountPlan pl)
        {
            title = pl.Title;
            var sb = new System.Text.StringBuilder();
            sb.AppendLine(pl.Why).AppendLine();
            if (pl.Steps.Count == 0) sb.AppendLine("Nada a mudar.");
            int n = 0;
            foreach (var st in pl.Steps) sb.AppendLine(st.StartsWith("Dica") ? "\n" + st : $"{++n}. {st}");
            sb.AppendLine();
            sb.AppendLine($"Ar no processador: {F(pl.CpuAirC, "0.0")} °C ({F(pl.CpuDeltaC, "+0.0;−0.0;0.0")})");
            sb.AppendLine($"Ar na placa de vídeo: {F(pl.GpuAirC, "0.0")} °C ({F(pl.GpuDeltaC, "+0.0;−0.0;0.0")})");
            sb.AppendLine($"Pressão: {F(pl.PressurePa, "+0.0;−0.0;0.0")} Pa · {F(pl.UnfilteredPct, "0")}% sem filtro");
            text = sb.ToString();
        }
        else if (_sel.StartsWith("fan:") && int.TryParse(_sel[4..], out int i) && i < a.Fans.Count)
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
            switch (_sel)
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
                    text = "Ventoinha virada para baixo: pega ar de fora pelo fundo e solta atrás.\n\nPor isso ela não entra na conta da pressão do gabinete.";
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
        _infoTitulo.Text = title.ToUpperInvariant();
        _info.Text = text;

        static string T(float? v) => v is float f ? $"{f:0} °C" : "--";
        static string W(float? v) => v is float f ? $"{f:0} W" : "--";
    }
}

/// <summary>Um cenário pronto (cartão clicável com selo).</summary>
public sealed class ItemCenario : Control
{
    readonly string _title, _sub, _badge;
    readonly Color _color;
    bool _sel, _hover;
    public event Action? Clicado;

    public ItemCenario(string title, string sub, string badge, Color color)
    {
        _title = title; _sub = sub; _badge = badge; _color = color;
        Height = 58;
        Cursor = new Cursor(StandardCursorType.Hand);
        ToolTip.SetTip(this, sub);
    }

    public bool Selecionado { get => _sel; set { if (_sel != value) { _sel = value; InvalidateVisual(); } } }

    protected override void OnPointerEntered(PointerEventArgs e) { base.OnPointerEntered(e); _hover = true; InvalidateVisual(); }
    protected override void OnPointerExited(PointerEventArgs e) { base.OnPointerExited(e); _hover = false; InvalidateVisual(); }
    protected override void OnPointerReleased(PointerReleasedEventArgs e) { base.OnPointerReleased(e); Clicado?.Invoke(); }

    public override void Render(DrawingContext g)
    {
        var r = new Rect(0.5, 0.5, Bounds.Width - 1, Bounds.Height - 1);
        var fill = _sel ? Hud.Mix(Hud.Surface2, _color, .16) : _hover ? Hud.Hover : Hud.Surface2;
        g.DrawRectangle(Hud.B(fill), new Pen(Hud.B(_sel ? _color : Hud.HudBorder), _sel ? 1.6 : 1), r, 8, 8);
        var bt = Draw.Text(_badge, 9.5, _color, Hud.Mono, FontWeight.SemiBold);
        var br = new Rect(r.Right - bt.Width - 20, 8, bt.Width + 12, 18);
        g.DrawRectangle(Hud.B(Hud.Alpha(_color, .12)), new Pen(Hud.B(Hud.Alpha(_color, .55)), 1), br, 4, 4);
        g.DrawText(bt, new Point(br.X + 6, br.Y + (br.Height - bt.Height) / 2));
        using (g.PushClip(new Rect(10, 0, Math.Max(0, br.X - 16), r.Height)))
            g.DrawText(Draw.Text(_title, 13, Hud.Text, null, FontWeight.SemiBold), new Point(10, 8));
        var st = Draw.Text(_sub, 11, Hud.SubText);
        st.MaxTextWidth = Math.Max(10, r.Width - 20);
        st.MaxLineCount = 1;
        st.Trimming = TextTrimming.CharacterEllipsis;
        g.DrawText(st, new Point(10, 32));
    }
}

/// <summary>Blocos da telemetria da simulação (cada um com o valor real embaixo quando é diferente).</summary>
public sealed class BlocosSim : Control
{
    readonly List<(string label, string value, string sub, Color color, bool wide, float? bar)> _tiles = new();
    static readonly CultureInfo Br = CultureInfo.GetCultureInfo("pt-BR");
    const double Th = 60, Gap = 8;

    public void Set(AirflowResult sim, AirflowResult live, ChassisData d, float? realCpu, float? realGpu)
    {
        string F(float v, string f) => v.ToString(f, Br);
        string Real(float simV, float liveV, string fmt, string unit) => Math.Abs(simV - liveV) < 0.05f ? "igual ao real" : $"real: {F(liveV, fmt)}{unit}";
        float bal = sim.InFansCfm - sim.OutFansCfm, liveBal = live.InFansCfm - live.OutFansCfm;
        var pColor = sim.PressurePa < -0.4f ? Hud.Sky : sim.PressurePa > 0.4f ? Hud.Lime : Hud.Teal;
        _tiles.Clear();
        _tiles.Add(("Entrada efetiva", $"{F(sim.InFansCfm, "0.0")} CFM", Real(sim.InFansCfm, live.InFansCfm, "0.0", " CFM"), Hud.Sky, false, null));
        _tiles.Add(("Exaustão efetiva", $"{F(sim.OutFansCfm, "0.0")} CFM", Real(sim.OutFansCfm, live.OutFansCfm, "0.0", " CFM"), Hud.Lime, false, null));
        _tiles.Add(($"Balanço · pressão {sim.Kind.ToLowerInvariant()}", $"{F(bal, "+0.0;-0.0;0.0")} CFM · {F(sim.PressurePa, "+0.0;-0.0;0.0")} Pa",
            $"{F(sim.UnfilteredShare * 100, "0")}% do ar entra sem filtro · " + Real(bal, liveBal, "+0.0;-0.0;0.0", " CFM"), pColor, true, Math.Clamp(sim.PressurePa / 10f, -1, 1)));
        _tiles.Add(("Ruído estimado", $"{F(sim.NoiseDb, "0.0")} dBA", Real(sim.NoiseDb, live.NoiseDb, "0.0", " dBA"), Hud.Yellow, false, null));
        _tiles.Add(("Interior do gabinete", $"{F(sim.InteriorC, "0.0")} °C", Real(sim.InteriorC, live.InteriorC, "0.0", " °C"), Hud.Orange, false, null));
        _tiles.Add((d.CpuName, d.CpuT is float ct ? $"{F(ct, "0")} °C" : "--", realCpu is float rc ? (d.CpuT is float c2 && Math.Abs(c2 - rc) >= 0.5f ? $"real: {F(rc, "0")} °C" : "igual ao real") : "", Hud.Cpu, false, null));
        _tiles.Add((d.GpuName, d.GpuT is float gt ? $"{F(gt, "0")} °C" : "--", realGpu is float rg ? (d.GpuT is float g2 && Math.Abs(g2 - rg) >= 0.5f ? $"real: {F(rg, "0")} °C" : "igual ao real") : "", Hud.Orange, false, null));
        _tiles.Add(("Trocas de ar", $"{F(sim.AirChangesPerMin, "0")} /min", Real(sim.AirChangesPerMin, live.AirChangesPerMin, "0", " /min"), Hud.Teal, false, null));
        _tiles.Add(("Ar que sai", $"{F(sim.ExhaustC, "0.0")} °C", $"quarto: {F(sim.AmbientC, "0")} °C", Hud.Red, false, null));
        InvalidateMeasure();
        InvalidateVisual();
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        int rows = 0, col = 0;
        foreach (var t in _tiles)
        {
            if (t.wide) { if (col == 1) rows++; rows++; col = 0; }
            else if (++col == 2) { rows++; col = 0; }
        }
        if (col == 1) rows++;
        return new Size(double.IsInfinity(availableSize.Width) ? 300 : availableSize.Width, Math.Max(1, rows) * (Th + Gap));
    }

    public override void Render(DrawingContext g)
    {
        double W = Bounds.Width;
        double colW = (W - Gap) / 2;
        int col = 0; double y = 0;
        foreach (var t in _tiles)
        {
            if (t.wide && col == 1) { col = 0; y += Th + Gap; }
            double x = col * (colW + Gap), w = t.wide ? W : colW;
            var r = new Rect(x + 0.5, y + 0.5, w - 1, Th);
            g.DrawRectangle(Hud.B(Hud.Mix(Hud.Surface2, t.color, .07)), new Pen(Hud.B(Hud.Alpha(t.color, .35)), 1), r, 6, 6);
            using (g.PushClip(r.Deflate(4)))
            {
                g.DrawText(Draw.Text(t.label, 10.5, Hud.SubText), new Point(x + 9, y + 6));
                g.DrawText(Draw.Text(t.value, 14, t.color, Hud.Mono, FontWeight.Bold), new Point(x + 9, y + 21));
                g.DrawText(Draw.Text(t.sub, 9.5, Hud.SubText), new Point(x + 9, y + 42));
            }
            if (t.bar is float bv)
            {
                double bx = x + w * 0.62, bw = w * 0.34, by = y + 28;
                g.FillRectangle(Hud.B(Hud.Grid), new Rect(bx, by, bw, 5));
                double mid = bx + bw / 2, end = mid + bv * bw / 2;
                g.FillRectangle(Hud.B(t.color), new Rect(Math.Min(mid, end), by, Math.Max(2, Math.Abs(end - mid)), 5));
                g.DrawLine(new Pen(Hud.B(Hud.SubText), 1), new Point(mid, by - 3), new Point(mid, by + 8));
            }
            if (t.wide) { col = 0; y += Th + Gap; }
            else if (++col == 2) { col = 0; y += Th + Gap; }
        }
    }
}
