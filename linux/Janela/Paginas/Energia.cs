using System.Globalization;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using ControleVentoinhasMobile.Services;

namespace CentralDoPC.Janela;

/// <summary>
/// Aba Energia: quanto o PC gasta agora, hoje, no mês e nos últimos 30 dias (estimativa sem tomada inteligente),
/// gasto por jogo, dicas e a tarifa da distribuidora com a bandeira do mês.
/// </summary>
public sealed class PaginaEnergia : Pagina
{
    public override string Nome => "Energia";
    static readonly CultureInfo Br = CultureInfo.GetCultureInfo("pt-BR");

    readonly TextBlock _agora = Hud.Num("—", 40, Hud.Teal);
    readonly TextBlock _porHora = Hud.Sub("", 12);
    readonly StackPanel _partes = new() { Spacing = 7 };
    readonly UniformGrid _tiles = new() { Columns = 3 };
    readonly TextBlock _mesSub = Hud.T(" ", 10.5, Hud.SubText, font: Hud.Mono);
    readonly StackPanel _mes = new() { Spacing = 3 };
    readonly UniformGrid _sistemas = new() { Rows = 1 };
    readonly GraficoLinhas _aoVivo = new() { Unit = "W", Height = 210, FixedMin = 0 };
    readonly Barras _dias = new() { Height = 180, Unit = "kWh", Format = "0.00" };
    readonly TextBlock _diasInfo = Hud.Sub("", 11.5);
    readonly StackPanel _jogos = new() { Spacing = 6 };
    readonly StackPanel _dicas = new() { Spacing = 8 };
    readonly TextBlock _iaTexto = Hud.T("", 13, Hud.Text, wrap: true);
    readonly Button _iaBtn = Hud.Btn("Pedir dicas para a IA", Icone.Tipo.Faisca);
    readonly TextBlock _tarifa = Hud.Num("—", 22, Hud.Lime);
    readonly TextBlock _tarifaInfo = Hud.Sub("", 12);
    readonly Border _bandeira = new() { CornerRadius = new CornerRadius(6), Padding = new Thickness(9, 3), BorderThickness = new Thickness(1) };
    readonly TextBlock _bandeiraText = Hud.T("", 11, Hud.Text, FontWeight.SemiBold, Hud.Mono);
    readonly Button _consultar = Hud.Btn("Consultar a bandeira", Icone.Tipo.Atualizar);
    readonly ComboBox _estado = new() { Width = 260 };
    readonly NumericUpDown _kwh = Num(0.1m, 3, 0.01m, "0.00"), _dia = Num(1, 28, 1, "0"), _meta = Num(0, 2000, 10, "0"), _resto = Num(0, 400, 5, "0"),
        _psu = Num(50, 100, 1, "0"), _monitor = Num(0, 300, 5, "0"), _cpuMax = Num(0, 400, 5, "0"), _gpuMax = Num(0, 600, 5, "0");
    readonly ToggleSwitch _flagAuto = Hud.Toggle(true, Hud.Lime);
    readonly ComboBox _flag = new() { Width = 200 };
    readonly DispatcherTimer _timer;
    EnergyDto? _e;
    EnergyStatesDto? _estados;
    bool _lendo, _prefsLidos;

    static NumericUpDown Num(decimal min, decimal max, decimal inc, string fmt) => new() { Minimum = min, Maximum = max, Increment = inc, FormatString = fmt, Width = 120 };

    public PaginaEnergia()
    {
        // ----- Agora + resumo -----
        var nowHead = new DockPanel();
        var est = Hud.Chip("ESTIMATIVA", Hud.Warn, size: 9.5);
        DockPanel.SetDock(est, Dock.Right);
        nowHead.Children.Add(est);
        nowHead.Children.Add(Hud.CardTitle("Agora na tomada", "Medido pelos sensores + calculado", Hud.Teal));
        var now = new Cartao(Hud.Col(10, nowHead, Hud.Col(0, _agora, _porHora), _partes), Hud.Teal) { Width = 350 };
        var mesHead = new DockPanel();
        var est2 = Hud.Chip("ESTIMATIVA", Hud.Warn, size: 9.5);
        DockPanel.SetDock(est2, Dock.Right);
        mesHead.Children.Add(est2);
        var mesTitulo = Hud.Col(1, Hud.CardTitle("Conta do mês", null, Hud.Teal), _mesSub);
        mesHead.Children.Add(mesTitulo);
        var mes = new Cartao(Hud.Col(10, mesHead, _mes), Hud.Teal) { Width = 330, Margin = new Thickness(14, 0, 0, 0) };
        var resumo = new Cartao(Hud.Col(10, Hud.CardTitle("Hoje e últimos 30 dias", "Tempo com o PC ligado e o serviço rodando", Hud.Sky), _tiles), Hud.Sky);
        var top = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*") };
        top.Children.Add(now);
        Grid.SetColumn(mes, 1);
        top.Children.Add(mes);
        resumo.Margin = new Thickness(14, 0, 0, 0);
        Grid.SetColumn(resumo, 2);
        top.Children.Add(resumo);

        var sistemas = new Cartao(Hud.Col(10, Hud.CardTitle("Gasto por sistema", "Windows e Linux deste PC, no período da conta · o total soma os dois", Hud.Sky), _sistemas), Hud.Sky);
        var dias = new Cartao(Hud.Col(8, Hud.CardTitle("Últimos 30 dias", "kWh por dia · parte forte: uso pesado (jogos) · parte clara: uso leve ou parado · passe o mouse para ver o dia", Hud.Teal), _dias, _diasInfo), Hud.Teal);

        var aoVivo = new Cartao(Hud.Col(8, Hud.CardTitle("Consumo ao vivo (5 min)", "Na tomada, processador e placa de vídeo · passe o mouse para ver os valores", Hud.Yellow), _aoVivo), Hud.Yellow);
        var jogos = new Cartao(Hud.Col(10, Hud.CardTitle("Gasto por jogo", "Últimos 30 dias · somado das sessões gravadas", Hud.Lime), _jogos), Hud.Lime) { Margin = new Thickness(14, 0, 0, 0) };
        var vivoJogos = new Grid { ColumnDefinitions = new ColumnDefinitions("3*,2*") };
        vivoJogos.Children.Add(aoVivo);
        Grid.SetColumn(jogos, 1);
        vivoJogos.Children.Add(jogos);
        _iaBtn.Click += (_, _) => _ = Acao.Rodar(async api => { _e = await api.PostAsync<EnergyDto>("/api/energy/ai"); Montar(); }, "A IA não respondeu");
        var dicas = new Cartao(Hud.Col(10, Hud.CardTitle("Dicas para economizar", "Calculadas com o seu uso · a IA pode dar mais", Hud.Orange), _dicas, _iaBtn, _iaTexto), Hud.Orange);

        // ----- Tarifa e ajustes -----
        _bandeira.Child = _bandeiraText;
        _consultar.Click += (_, _) => _ = Acao.Rodar(async api => { _e = await api.PostAsync<EnergyDto>("/api/energy/flag/check"); Montar(); }, "Não consultei a bandeira");
        var tarifa = new Cartao(Hud.Col(10, Hud.CardTitle("Tarifa e bandeira", "Com impostos, da distribuidora do seu estado", Hud.Lime), Hud.Row(12, _tarifa, _bandeira), _tarifaInfo, _consultar), Hud.Lime) { Width = 380 };

        var form = new WrapPanel { Orientation = Orientation.Horizontal };
        void F(string label, Control c, string? tip = null)
        {
            var col = Hud.Col(4, Hud.T(label, 11.5, Hud.SubText), c);
            col.Margin = new Thickness(0, 0, 18, 10);
            if (tip != null) ToolTip.SetTip(col, tip);
            form.Children.Add(col);
        }
        F("Estado (distribuidora)", _estado);
        F("Tarifa R$/kWh", _kwh, "Preenchida pelo estado; mude se a sua conta mostrar outro valor");
        F("Bandeira automática", _flagAuto, "Consulta a bandeira do mês na ANEEL");
        F("Bandeira", _flag);
        F("Dia da leitura", _dia, "Dia do mês em que a Cemig (ou a sua distribuidora) lê o relógio");
        F("Meta do mês (R$)", _meta, "0 = sem meta");
        F("Resto do PC (W)", _resto, "Placa-mãe, memória, SSD e ventoinhas");
        F("Eficiência da fonte (%)", _psu, "Fonte sem certificado: uns 70%");
        F("Monitor (W)", _monitor, "0 = não conta o monitor");
        F("CPU no máximo (W)", _cpuMax);
        F("GPU no máximo (W)", _gpuMax);
        var salvar = Hud.Btn("Salvar ajustes", Icone.Tipo.Check, primary: true);
        salvar.Click += (_, _) => Salvar();
        var ajustes = new Cartao(Hud.Col(10, Hud.CardTitle("Ajustes da estimativa", "Escolha o estado: a tarifa com impostos e a bandeira do mês são calculadas sozinhas", Hud.Slate), form, salvar), Hud.Slate);
        // Com estado, a tarifa (com impostos) é calculada pelo serviço; o valor digitado só vale sem estado
        _estado.SelectionChanged += (_, _) => _kwh.IsEnabled = _estado.SelectedItem is not ComboBoxItem { Tag: StateDto };
        _flagAuto.IsCheckedChanged += (_, _) => _flag.IsEnabled = _flagAuto.IsChecked != true;
        var baixo = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        baixo.Children.Add(tarifa);
        ajustes.Margin = new Thickness(14, 0, 0, 0);
        Grid.SetColumn(ajustes, 1);
        baixo.Children.Add(ajustes);

        var nota = Hud.Sub("Como é calculado: os watts do processador e da placa de vídeo vêm dos sensores deles (se a placa não informa, são estimados pela carga). " +
                           "Placa-mãe, memória, SSD, ventoinhas e as perdas da fonte são uma estimativa que você ajusta acima. O valor real na tomada pode variar uns 10 a 20%. " +
                           "Só conta o tempo em que o serviço da Central do PC está rodando.", 11.5);
        nota.Margin = new Thickness(4, 0, 4, 10);
        Content = Rolagem(Hud.Col(14, top, sistemas, dias, vivoJogos, baixo, dicas, nota));
        _timer = new DispatcherTimer(TimeSpan.FromSeconds(4), DispatcherPriority.Background, (_, _) => _ = Ler());
    }

    public override void Mostrada() { _ = Ler(); _timer.Start(); }
    public override void Escondida() => _timer.Stop();

    async Task Ler()
    {
        if (_lendo || Api == null) return;
        _lendo = true;
        try
        {
            _estados ??= await Acao.Pegar(api => api.GetAsync<EnergyStatesDto>("/api/energy/states"), silencioso: true);
            var e = await Acao.Pegar(api => api.GetAsync<EnergyDto>("/api/energy"), silencioso: true);
            if (e != null) { _e = e; Montar(); }
            var h = await Acao.Pegar(api => api.GetAsync<HistoryDto>("/api/history?minutes=5&points=300"), silencioso: true);
            if (h != null) AoVivo(h);
        }
        finally { _lendo = false; }
    }

    string R(float v) => v.ToString("C2", Br);
    static string D(string? iso) => DateTime.TryParse(iso, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d.ToString("dd/MM") : "—";

    void AoVivo(HistoryDto h)
    {
        _aoVivo.StepSec = Math.Max(0.5, h.StepMs / 1000.0);
        _aoVivo.Series.Clear();
        foreach (var s in h.Series.Where(s => s.Group == "power"))
        {
            var (label, c) = s.Key switch { "pw:wall" => ("Na tomada", Hud.Yellow), "pw:cpu" => ("Processador", Hud.Cpu), "pw:gpu" => ("Placa de vídeo", Hud.Gpu), _ => (s.Label, Hud.Slate) };
            _aoVivo.Series.Add(new Serie { Key = s.Key, Label = label, Unit = "W", Color = c, Values = s.Values.ToArray() });
        }
        _aoVivo.Refresh();
    }

    /// <summary>Conta do mês: gasto desde a leitura, previsão até a próxima e a meta (igual ao programa do Windows).</summary>
    void Mes(EnergyDto e)
    {
        var m = e.Month;
        string bandeira = e.Tariff.State != null ? $" · bandeira {(e.Tariff.FlagName ?? e.Tariff.Flag ?? "verde").ToLowerInvariant()}" : "";
        _mesSub.Text = $"Período da conta: {D(m.Start)} a {D(m.End)}{bandeira}";
        _mes.Children.Clear();
        TextBlock Cap(string t) => Hud.T(t, 9.5, Hud.SubText, FontWeight.SemiBold, Hud.Mono);
        float goal = m.Goal, fc = m.ForecastCost ?? m.Cost;
        var fcColor = goal <= 0 ? Hud.Accent : fc > goal ? Hud.Danger : fc > goal * 0.9 ? Hud.Warn : Hud.Good;
        _mes.Children.Add(Cap($"GASTO DESDE {D(m.Start)}"));
        _mes.Children.Add(Hud.Num(R(m.Cost), 28, Hud.Text));
        // Dual boot: o total já soma o Windows e o Linux; aqui mostra quanto foi em cada um
        _mes.Children.Add(Hud.Sub($"{e.SplitText(Br) ?? m.Kwh.ToString("0.0", Br) + " kWh"} · tarifa {R(e.Tariff.Kwh)}/kWh", 11.5));
        _mes.Children.Add(Hud.Separator());
        _mes.Children.Add(Cap($"PREVISÃO ATÉ {D(m.End)}" + (m.ForecastRough ? " · INICIAL" : "")));
        _mes.Children.Add(Hud.Num(m.ForecastCost is float f ? R(f) : "—", 21, fcColor));
        _mes.Children.Add(Hud.Sub($"{(m.ForecastKwh ?? 0).ToString("0.0", Br)} kWh no mês · {(e.Last30.PerDayKwh ?? 0).ToString("0.00", Br)} kWh por dia", 11.5));
        _mes.Children.Add(Hud.Separator());
        if (goal <= 0)
        {
            _mes.Children.Add(Hud.Sub("Sem meta. Coloque um valor em \"Meta do mês\" nos ajustes para ser avisado quando estiver perto de passar.", 12));
            return;
        }
        var sc = m.Cost >= goal ? Hud.Danger : m.Cost >= goal * 0.9 ? Hud.Warn : Hud.Good;
        var head = new DockPanel();
        var pct = Hud.T($"{m.Cost / goal * 100:0}% usado", 10, sc, FontWeight.SemiBold, Hud.Mono);
        DockPanel.SetDock(pct, Dock.Right);
        head.Children.Add(pct);
        head.Children.Add(Cap($"META {R(goal)}"));
        _mes.Children.Add(head);
        _mes.Children.Add(new BarraMeta { Usado = m.Cost / goal, Previsto = fc / goal, Cor = sc, CorPrevisao = fcColor, Height = 18 });
        string resto = m.Cost >= goal ? "A meta deste mês já passou." :
            fc > goal ? $"No ritmo atual passa da meta em {R(fc - goal)}." : $"No ritmo atual sobra {R(goal - fc)}.";
        _mes.Children.Add(Hud.T(resto, 12.5, fcColor, FontWeight.SemiBold, wrap: true));
        _mes.Children.Add(Hud.T("│ = previsão do fim do mês", 9.5, Hud.SubText, font: Hud.Mono));
    }

    /// <summary>Quanto cada sistema (Windows e Linux em dual boot) gastou no período da conta, e o total.</summary>
    void Sistemas(EnergyDto e)
    {
        _sistemas.Children.Clear();
        var lista = e.Systems.OrderBy(x => x.Os.Equals("Windows", StringComparison.OrdinalIgnoreCase) ? 0 : 1).ThenBy(x => x.Os).ToList();
        bool dois = lista.Count > 1;
        float total = Math.Max(0.0001f, e.Month.Kwh);
        Border Coluna(string titulo, float custo, float kwh, float? fatia, float hoje, float trinta, float horas, Color c)
        {
            var corpo = Hud.Col(4,
                Hud.Row(7, new Border { Width = 3, Height = 12, CornerRadius = new CornerRadius(1.5), Background = Hud.B(c), VerticalAlignment = VerticalAlignment.Center },
                    Hud.T(titulo, 9.5, Hud.SubText, FontWeight.SemiBold, Hud.Mono)),
                Hud.Num(R(custo), 24, Hud.Text),
                Hud.Sub($"{kwh.ToString("0.0", Br)} kWh no mês" + (fatia is float f && f < 0.9999f ? $" · {f * 100:0}% do total" : ""), 11.5));
            var barra = new BarraPct { Color = c, Height = 6 };
            barra.Set((fatia ?? 1f) * 100);
            corpo.Children.Add(barra);
            corpo.Children.Add(Hud.Sub($"hoje {R(hoje)} · 30 dias {R(trinta)}", 11));
            corpo.Children.Add(Hud.Sub($"ligado {horas.ToString("0.#", Br)} h em 30 dias", 11));
            return new Border
            {
                Child = corpo, Padding = new Thickness(12, 10), Margin = new Thickness(0, 0, 10, 0), CornerRadius = new CornerRadius(9),
                Background = Hud.B(Hud.Mix(Hud.Surface2, c, .05)), BorderBrush = Hud.B(Hud.Mix(Hud.HudBorder, c, Hud.Dark ? .3 : .25)), BorderThickness = new Thickness(1),
            };
        }
        foreach (var s in lista)
        {
            var c = s.Os.Equals("Windows", StringComparison.OrdinalIgnoreCase) ? Hud.Sky : s.Os.Equals("Linux", StringComparison.OrdinalIgnoreCase) ? Hud.Orange : Hud.Lime;
            string quem = s.Self ? "ESTE SISTEMA" : s.Updated is DateTime u ? $"CÓPIA DE {u:dd/MM HH:mm}" : "CÓPIA";
            _sistemas.Children.Add(Coluna($"{s.Os.ToUpperInvariant()} · {quem}", s.MonthCost, s.MonthKwh, dois ? s.MonthKwh / total : 1f, s.TodayCost, s.Last30Cost, s.OnHours30, c));
        }
        if (dois)
            _sistemas.Children.Add(Coluna("TOTAL DO PC", e.Month.Cost, e.Month.Kwh, 1f, lista.Sum(x => x.TodayCost), lista.Sum(x => x.Last30Cost), lista.Sum(x => x.OnHours30), Hud.Teal));
        else
            _sistemas.Children.Add(Hud.Sub("O outro sistema (Windows ou Linux) aparece aqui quando o app do celular levar a cópia dele: abra o app com o PC ligado no outro sistema e depois neste. Cada sistema só conta o tempo em que está ligado.", 12));
        _sistemas.Columns = Math.Max(1, _sistemas.Children.Count);
    }

    void Montar()
    {
        var e = _e;
        if (e == null) return;
        var n = e.Now ?? new();
        _agora.Text = n.WallW is float w ? $"{w:0} W" : "—";
        _porHora.Text = n.WallW is float w2 ? $"≈ {R(w2 / 1000 * e.Tariff.Kwh)} por hora assim" : " ";
        _partes.Children.Clear();
        float total = Math.Max(1, n.WallW ?? 1);
        void Parte(string label, float? v, Color c, string? fonte = null)
        {
            if (v is not float x) return;
            var bar = new BarraPct { Color = c, Height = 5 };
            bar.Set(x / total * 100);
            var head = new DockPanel();
            var val = Hud.T($"{x:0} W", 12, Hud.Text, FontWeight.SemiBold, Hud.Mono);
            DockPanel.SetDock(val, Dock.Right);
            head.Children.Add(val);
            head.Children.Add(Hud.T(label + (fonte != null ? $" · {fonte}" : ""), 12, Hud.SubText));
            _partes.Children.Add(Hud.Col(3, head, bar));
        }
        Parte("Processador", n.CpuW, Hud.Cpu, n.CpuSource == "sensor" ? "medido" : n.CpuSource == null ? null : "estimado");
        if (n.HasGpu) Parte("Placa de vídeo", n.GpuW, Hud.Gpu, n.GpuSource == "sensor" ? "medido" : n.GpuSource == null ? null : "estimado");
        Parte("Resto do PC", n.RestW, Hud.Slate);
        Parte("Perdas da fonte", n.LossW, Hud.Orange);
        if (n.MonitorW is > 0) Parte("Monitor", n.MonitorW, Hud.Blue);

        _tiles.Children.Clear();
        void Tile(string label, string value, string sub, Color c)
        {
            var cap = Hud.Row(7, new Border { Width = 3, Height = 12, CornerRadius = new CornerRadius(1.5), Background = Hud.B(c), VerticalAlignment = VerticalAlignment.Center },
                Hud.T(label, 9.5, Hud.SubText, FontWeight.SemiBold, Hud.Mono));
            _tiles.Children.Add(new Border
            {
                Child = Hud.Col(3, cap, Hud.Num(value, 21, c), Hud.T(sub, 11, Hud.SubText)),
                Padding = new Thickness(12, 10), Margin = new Thickness(0, 0, 10, 10), CornerRadius = new CornerRadius(9),
                Background = Hud.B(Hud.Mix(Hud.Surface2, c, .05)), BorderBrush = Hud.B(Hud.Mix(Hud.HudBorder, c, Hud.Dark ? .3 : .25)), BorderThickness = new Thickness(1),
            });
        }
        string H(float? h) => h is float x ? (x < 1 ? $"{x * 60:0} min" : $"{(int)x} h {(x - (int)x) * 60:00} min") : "—";
        string Hd(float? h) => h is float x ? x.ToString("0.#", Br) + " h" : "—";
        var td = e.Today; var l30 = e.Last30;
        Tile("HOJE", R(td.Cost), $"{td.Kwh.ToString("0.00", Br)} kWh", Hud.Yellow);
        Tile("LIGADO HOJE", H(td.OnHours), td.LightHours is > 1f / 60 ? $"{H(td.LightHours)} em uso leve" : "medido pelo serviço", Hud.Sky);
        Tile("MÉDIA HOJE", td.AvgW is float avgW ? $"{avgW:0} W" : "—", td.PeakW is > 0 ? $"pico {td.PeakW:0} W" : " ", Hud.Orange);
        Tile("ÚLTIMOS 30 DIAS", R(l30.Cost), $"{l30.Kwh.ToString("0.00", Br)} kWh em {(int)Math.Ceiling(Math.Max(1, l30.TrackedDays))} dia(s)", Hud.Teal);
        Tile("POR DIA (MÉDIA)", l30.PerDayCost is float pd ? R(pd) : "—", $"{(l30.PerDayKwh ?? 0).ToString("0.00", Br)} kWh · {Hd(l30.OnHoursPerDay)} ligado", Hud.Lime);
        Tile("USO LEVE OU PARADO", l30.LightHoursPerDay is float lh ? $"{lh.ToString("0.#", Br)} h/dia" : "—", l30.LightShare is float lshare ? $"{lshare * 100:0}% da energia" : " ", Hud.Slate);
        Mes(e);
        Sistemas(e);

        _dias.Items.Clear();
        foreach (var d in e.Days)
        {
            bool ok = DateTime.TryParse(d.Date, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt);
            string label = ok ? dt.ToString("dd") : d.Date;
            var tip = new List<string> { ok ? dt.ToString("ddd dd/MM", Br) : d.Date, $"{d.Kwh.ToString("0.00", Br)} kWh · {R(d.Cost)}" };
            if (d.OnHours > 0) tip.Add($"ligado {H(d.OnHours)}");
            if (d.LightKwh is float lk && d.Kwh > 0) tip.Add($"uso leve: {lk / d.Kwh * 100:0}%");
            if (d.PeakW is float pw) tip.Add($"pico {pw:0} W");
            _dias.Items.Add(new Barras.Barra(label, d.Kwh, d.LightKwh ?? 0, Hud.Teal, d.Kwh > 0 || d.OnHours > 0 ? tip.ToArray() : Array.Empty<string>()));
        }
        _dias.InvalidateVisual();
        _diasInfo.Text = $"Total: {e.Last30.Kwh.ToString("0.00", Br)} kWh · {R(e.Last30.Cost)}" + (e.Last30.LightShare is float leve ? $" · {leve * 100:0}% em uso leve" : "");

        _jogos.Children.Clear();
        if (e.Games.Count == 0) _jogos.Children.Add(Hud.Sub("Nenhuma sessão de jogo gravada nos últimos 30 dias.", 12.5));
        foreach (var g in e.Games.Take(8))
        {
            var right = Hud.T($"{R(g.Cost)} · {g.Kwh.ToString("0.00", Br)} kWh", 12, Hud.Text, FontWeight.SemiBold, Hud.Mono);
            var row = new DockPanel();
            DockPanel.SetDock(right, Dock.Right);
            row.Children.Add(right);
            row.Children.Add(Hud.Col(1, Hud.T(g.Name, 13, Hud.Text, FontWeight.SemiBold), Hud.T($"{g.Sessions} sessão(ões) · {H(g.Hours)}" + (g.AvgW is float aw ? $" · média {aw:0} W" : ""), 11, Hud.SubText)));
            _jogos.Children.Add(new Border { Child = row, Padding = new Thickness(10, 7), CornerRadius = new CornerRadius(8), Background = Hud.B(Hud.Surface2), BorderBrush = Hud.B(Hud.HudBorder), BorderThickness = new Thickness(1) });
        }

        _dicas.Children.Clear();
        foreach (var t in e.Tips)
        {
            var c = t.Level switch { 0 => Hud.Sky, 1 => Hud.Warn, _ => Hud.Danger };
            _dicas.Children.Add(Hud.ComIcone(new Icone(t.Level == 0 ? Icone.Tipo.Check : Icone.Tipo.Alerta, c) { Width = 16, Height = 16 },
                Hud.Col(1, Hud.T(t.Title, 13, Hud.Text, FontWeight.SemiBold, wrap: true), Hud.Sub(t.Detail, 12))));
        }
        _iaBtn.IsEnabled = !e.AiBusy;
        ((TextBlock)((StackPanel)_iaBtn.Content!).Children[^1]).Text = e.AiBusy ? "A IA está pensando…" : "Pedir dicas para a IA";
        _iaTexto.Text = e.AiError ?? e.AiTips ?? "";
        _iaTexto.Foreground = Hud.B(e.AiError != null ? Hud.Danger : Hud.Text);
        _iaTexto.IsVisible = _iaTexto.Text.Length > 0;

        var t2 = e.Tariff;
        _tarifa.Text = $"R$ {t2.Kwh.ToString("0.000", Br)}/kWh";
        _tarifaInfo.Text = (t2.Company != null ? $"{t2.Company}" : "Estado não escolhido") +
                           (t2.TaxesPercent is float tx ? $" · impostos {tx:0}%" : "") +
                           (t2.FlagKwh is float fk && fk > 0 ? $" · bandeira +R$ {fk.ToString("0.000", Br)}/kWh" : "") +
                           (t2.FlagChecked is DateTime ck ? $" · consultada {ck:dd/MM HH:mm}" : "") +
                           (t2.FlagError != null ? $" · {t2.FlagError}" : "");
        var fcol = (t2.Flag ?? "") switch { "verde" => Hud.Good, "amarela" => Hud.Yellow, var f when f.StartsWith("vermelha") => Hud.Red, _ => Hud.Slate };
        _bandeiraText.Text = ("BANDEIRA " + (t2.FlagName ?? t2.Flag ?? "?")).ToUpperInvariant();
        _bandeiraText.Foreground = Hud.B(Hud.Mix(fcol, Hud.Text, .15));
        _bandeira.Background = Hud.B(Hud.Alpha(fcol, .14));
        _bandeira.BorderBrush = Hud.B(Hud.Alpha(fcol, .6));
        _consultar.IsEnabled = !t2.FlagBusy && t2.State != null;

        if (!_prefsLidos) Prefs(e.Prefs);
    }

    void Prefs(EnergyPrefsDto p)
    {
        _prefsLidos = true;
        try
        {
            var items = new List<ComboBoxItem> { new() { Content = "— escolha —", Tag = null } };
            if (_estados != null) items.AddRange(_estados.States.Select(s => new ComboBoxItem { Content = $"{s.Uf} · {s.Company ?? s.Name}", Tag = s }));
            _estado.ItemsSource = items;
            _estado.SelectedItem = items.FirstOrDefault(i => i.Tag is StateDto s && s.Uf == p.State) ?? items[0];
            var flags = _estados?.Flags.Select(f => new ComboBoxItem { Content = f.Name, Tag = f.Id }).ToList() ?? new List<ComboBoxItem>();
            _flag.ItemsSource = flags;
            _flag.SelectedItem = flags.FirstOrDefault(f => (string?)f.Tag == p.Flag);
            _flagAuto.IsChecked = p.FlagAuto;
            _flag.IsEnabled = !p.FlagAuto;
            _kwh.Value = (decimal)(p.TariffKwh ?? 0.95f);
            _kwh.IsEnabled = p.State == null;
            _dia.Value = p.BillingDay; _meta.Value = (decimal)p.MonthlyGoal; _resto.Value = (decimal)p.RestWatts;
            _psu.Value = (decimal)p.PsuEfficiency; _monitor.Value = (decimal)p.MonitorWatts;
            _cpuMax.Value = (decimal)(p.CpuMaxWatts ?? 0); _gpuMax.Value = (decimal)(p.GpuMaxWatts ?? 0);
        }
        finally { }
    }

    void Salvar()
    {
        var body = new JsonObject
        {
            ["state"] = _estado.SelectedItem is ComboBoxItem { Tag: StateDto s } ? s.Uf : null,
            ["tariffKwh"] = (double)(_kwh.Value ?? 0.95m),
            ["flagAuto"] = _flagAuto.IsChecked == true,
            ["billingDay"] = (int)(_dia.Value ?? 1),
            ["monthlyGoal"] = (double)(_meta.Value ?? 0),
            ["restWatts"] = (double)(_resto.Value ?? 40),
            ["psuEfficiency"] = (double)(_psu.Value ?? 85),
            ["monitorWatts"] = (double)(_monitor.Value ?? 0),
        };
        if (_flagAuto.IsChecked != true && _flag.SelectedItem is ComboBoxItem { Tag: string f }) body["flag"] = f;
        if (_cpuMax.Value is decimal cm && cm > 0) body["cpuMaxWatts"] = (double)cm;
        if (_gpuMax.Value is decimal gm && gm > 0) body["gpuMaxWatts"] = (double)gm;
        _ = Acao.Rodar(async api =>
        {
            _e = await api.PostAsync<EnergyDto>("/api/energy/settings", body);
            _prefsLidos = false;
            Montar();
            JanelaPrincipal.Atual?.Aviso("Ajustes salvos", "A estimativa já usa os valores novos.");
        }, "Não salvei os ajustes");
    }
}
