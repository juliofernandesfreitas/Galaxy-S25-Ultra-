using System.ComponentModel;
using System.Drawing.Drawing2D;

namespace ControleVentoinhas;

/// <summary>
/// Aba "Energia": consumo agora (W), conta do mês e previsão, histórico de 30 dias, gasto por jogo,
/// ajustes da estimativa e dicas para economizar. Tudo é estimativa (só CPU e GPU vêm de sensores).
/// </summary>
public class EnergyPage : Panel
{
    readonly AppConfig _cfg;
    readonly HardwareService _hw;
    readonly EnergyTracker _tracker;
    readonly Action _save;

    readonly Card _nowCard, _monthCard, _todayCard, _systemsCard, _daysCard, _chartCard, _gamesCard, _setCard, _tipsCard;
    readonly SystemsView _systems = new() { Dock = DockStyle.Fill };
    readonly HudTitle _nowTitle = new("Consumo agora", " ") { Dock = DockStyle.Top, Dot = Theme.Yellow, Badge = "ESTIMATIVA", BadgeColor = Theme.Warn };
    readonly HudTitle _monthTitle = new("Conta do mês", " ") { Dock = DockStyle.Top, Dot = Theme.Teal, Badge = "ESTIMATIVA", BadgeColor = Theme.Warn };
    readonly PowerNowView _now = new() { Dock = DockStyle.Fill };
    readonly MonthView _month = new() { Dock = DockStyle.Fill };
    readonly StatTiles _tiles = new() { Dock = DockStyle.Fill };
    readonly DailyBars _days = new() { Dock = DockStyle.Fill };
    readonly GameList _games = new() { Dock = DockStyle.Fill };
    readonly TipsView _tips = new() { Dock = DockStyle.Fill };
    readonly HistoryChart _chart = new() { Title = "Consumo ao vivo (5 min)", Unit = " W", MinRange = 40, FixedMin = 0, Dock = DockStyle.Fill };
    readonly TableLayoutPanel _set = new() { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2, BackColor = Theme.Surface };
    readonly NiceButton _askAi = new("Pedir dicas para a IA", NiceButton.Kind.Primary, Icon2.Spark) { Margin = new Padding(0, 4, 10, 0) };
    readonly Label _aiState = new() { AutoSize = true, ForeColor = Theme.SubText, BackColor = Theme.Surface, Margin = new Padding(0, 11, 0, 0) };
    readonly Label _note = new() { AutoSize = true, ForeColor = Theme.SubText, BackColor = Theme.Back };
    DateTime _lastSummary = DateTime.MinValue;
    bool _layingOut, _asking;
    string? _aiError;

    public EnergyPage(AppConfig cfg, HardwareService hw, EnergyTracker tracker, History history, Action save)
    {
        _cfg = cfg; _hw = hw; _tracker = tracker; _save = save;
        BackColor = Theme.Back;
        AutoScroll = true;
        Ui.HudBackground(this);

        _nowCard = Wrap(_now, _nowTitle);
        _monthCard = Wrap(_month, _monthTitle);
        _todayCard = Wrap(_tiles, new HudTitle("Hoje e últimos 30 dias", "Tempo com o PC ligado e a Central do PC aberta") { Dock = DockStyle.Top, Dot = Theme.Sky });
        _systemsCard = Wrap(_systems, new HudTitle("Gasto por sistema", "Windows e Linux deste PC, no período da conta · o total soma os dois") { Dock = DockStyle.Top, Dot = Theme.Sky });
        _daysCard = Wrap(_days, new HudTitle("Últimos 30 dias", "kWh por dia · parte forte: uso pesado (jogos) · parte clara: uso leve ou parado · passe o mouse para ver o dia") { Dock = DockStyle.Top, Dot = Theme.Teal });
        _chartCard = new Card { Padding = new Padding(12) };
        _chartCard.Controls.Add(_chart);
        _gamesCard = Wrap(_games, new HudTitle("Gasto por jogo", "Últimos 30 dias · somado das sessões gravadas na aba Sessões") { Dock = DockStyle.Top, Dot = Theme.Lime });

        _setCard = new Card { Padding = new Padding(18, 12, 18, 12) };
        _setCard.Controls.Add(_set);
        _setCard.Controls.Add(new HudTitle("Ajustes da estimativa", "Escolha o estado: a tarifa com impostos e a bandeira do mês são calculadas sozinhas") { Dock = DockStyle.Top, Dot = Theme.Slate });
        BuildSettings();

        _tipsCard = new Card { Padding = new Padding(18, 12, 18, 12) };
        var aiRow = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 42, WrapContents = false, BackColor = Theme.Surface };
        aiRow.Controls.Add(_askAi);
        aiRow.Controls.Add(_aiState);
        _tipsCard.Controls.Add(_tips);
        _tipsCard.Controls.Add(aiRow);
        _tipsCard.Controls.Add(new HudTitle("Dicas para economizar", "Calculadas com o seu uso · a IA pode dar mais") { Dock = DockStyle.Top, Dot = Theme.Orange });
        _askAi.Click += async (_, _) => await AskAi();
        _tracker.AiUpdated += OnAiUpdated;

        _chart.Source = history;
        _chart.Series = new()
        {
            new("pw:wall", "Na tomada", Theme.Yellow),
            new("pw:cpu", "Processador", Theme.Cpu),
        };
        if (_tracker.HasGpu) _chart.Series.Add(new("pw:gpu", "Placa de vídeo", Theme.Gpu));
        UpdateWindow();

        _note.Text = "Como é calculado: os watts do processador e da placa de vídeo vêm dos sensores deles (se a placa não informa, são estimados pela carga). " +
                     "Placa-mãe, memória, SSD, ventoinhas e as perdas da fonte são uma estimativa que você ajusta acima. O valor real na tomada pode variar uns 10 a 20%. " +
                     "Só conta enquanto a Central do PC está aberta (ela inicia com o Windows). Os dados ficam só neste PC.";

        Controls.AddRange(new Control[] { _nowCard, _monthCard, _todayCard, _systemsCard, _daysCard, _chartCard, _gamesCard, _setCard, _tipsCard, _note });
        Resize += (_, _) => LayoutPage();
        VisibleChanged += (_, _) => { if (Visible) { RefreshSummary(); RefreshLive(); } };
    }

    static Card Wrap(Control content, HudTitle title)
    {
        var c = new Card { Padding = new Padding(16, 12, 16, 12) };
        c.Controls.Add(content);
        c.Controls.Add(title);
        return c;
    }

    /// <summary>Janela do gráfico ao vivo (5 min) para a frequência de leitura atual.</summary>
    public void UpdateWindow()
    {
        _chart.Samples = Math.Clamp(300000 / Math.Max(100, _cfg.IntervalMs), 10, History.Capacity);
        _chart.IntervalMs = _cfg.IntervalMs;
        _chart.Invalidate();
    }

    // ---------------- Ajustes ----------------

    readonly NiceCombo _stateBox = new() { Width = 268 };
    readonly NiceCombo _flagBox = new() { Width = 268 };
    readonly NiceButton _flagCheck = new("Consultar agora", NiceButton.Kind.Secondary, Icon2.Search);
    readonly Label _flagState = new() { AutoSize = true, ForeColor = Theme.SubText, BackColor = Theme.Surface, Margin = new Padding(0, 2, 0, 8), MaximumSize = new Size(440, 0) };
    readonly Label _tariffHint = new() { AutoSize = true, ForeColor = Theme.SubText, BackColor = Theme.Surface, Margin = new Padding(0, 9, 0, 0) };
    HudStepper _tariff = null!;
    bool _loadingSet;
    /// <summary>Recolocam cada campo a partir da configuração (quando o celular muda os ajustes).</summary>
    readonly List<Action> _reloaders = new();

    void BuildSettings()
    {
        var p = _cfg.Energy;
        _set.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 196));
        _set.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        Label Caption(string text) => new() { Text = text, AutoSize = true, ForeColor = Theme.Text, BackColor = Theme.Surface, Margin = new Padding(0, 10, 8, 3) };
        FlowLayoutPanel Line(params Control[] items)
        {
            var f = new FlowLayoutPanel { AutoSize = true, WrapContents = false, BackColor = Theme.Surface, Margin = new Padding(0) };
            f.Controls.AddRange(items);
            return f;
        }
        Label Hint(string text) => new() { Text = text, AutoSize = true, ForeColor = Theme.SubText, BackColor = Theme.Surface, Margin = new Padding(0, 9, 0, 0) };
        void Row(string label, HudStepper n, string hint, Func<float> get)
        {
            _set.Controls.Add(Caption(label));
            _set.Controls.Add(Line(n, Hint(hint)));
            _reloaders.Add(() => n.SetSilently(Math.Clamp((decimal)Math.Round(get(), n.Decimals), n.Minimum, n.Maximum)));
        }
        HudStepper Num(decimal min, decimal max, float val, string suffix, int dec = 0, decimal inc = 1, Color? tint = null)
        {
            var n = new HudStepper
            {
                Minimum = min, Maximum = max, Decimals = dec, Increment = inc, Suffix = suffix, Width = 120, Height = 28,
                Tint = tint ?? Theme.Yellow, Margin = new Padding(0, 4, 10, 3),
            };
            n.SetSilently(Math.Clamp((decimal)Math.Round(val, dec), min, max));
            return n;
        }

        // Estado → distribuidora, impostos e bandeira (a tarifa sai sozinha).
        _stateBox.Items.Add("Outro: digitar a tarifa da conta");
        foreach (var st in TariffTable.States) _stateBox.Items.Add($"{st.Uf} · {st.Name} ({st.Company})");
        _stateBox.Margin = new Padding(0, 4, 10, 3);
        _set.Controls.Add(Caption("Estado"));
        _set.Controls.Add(Line(_stateBox, Hint("a tarifa sai daqui, com impostos")));

        _flagBox.Items.Add("Automática (consulta a ANEEL)");
        foreach (var f in TariffTable.Flags) _flagBox.Items.Add(f.Name);
        _flagBox.Margin = new Padding(0, 4, 10, 3);
        _flagCheck.Margin = new Padding(0, 3, 0, 3);
        _set.Controls.Add(Caption("Bandeira tarifária"));
        _set.Controls.Add(Line(_flagBox, _flagCheck));
        _set.Controls.Add(new Label { AutoSize = true, BackColor = Theme.Surface, Margin = new Padding(0) });
        _set.Controls.Add(_flagState);

        _tariff = Num(0.05m, 5m, p.TariffKwh, "", 3, 0.01m, Theme.Yellow);
        _tariff.ValueChanged += (_, _) => { if (_loadingSet || p.State != null) return; p.TariffKwh = (float)_tariff.Value; Changed(); };
        _set.Controls.Add(Caption("Tarifa (R$ por kWh)"));
        _set.Controls.Add(Line(_tariff, _tariffHint));

        var day = Num(1, 28, p.BillingDay, "", tint: Theme.Teal);
        day.ValueChanged += (_, _) => { p.BillingDay = (int)day.Value; _tracker.ResetWarnings(); Changed(); };
        Row("Dia da leitura da conta", day, "o mês começa nesse dia", () => p.BillingDay);
        var goal = Num(0, 10000, p.MonthlyGoal, "", 0, 5, Theme.Teal);
        goal.ValueChanged += (_, _) => { p.MonthlyGoal = (float)goal.Value; _tracker.ResetWarnings(); Changed(); };
        Row("Meta do mês (R$)", goal, "0 = sem meta e sem aviso", () => p.MonthlyGoal);
        var rest = Num(0, 300, p.RestWatts, " W", tint: Theme.Sky);
        rest.ValueChanged += (_, _) => { p.RestWatts = (float)rest.Value; Changed(); };
        Row("Resto do PC", rest, "placa-mãe, memória, SSD, ventoinhas", () => p.RestWatts);
        var eff = Num(50, 98, p.PsuEfficiency, " %", tint: Theme.Sky);
        eff.ValueChanged += (_, _) => { p.PsuEfficiency = (float)eff.Value; Changed(); };
        Row("Eficiência da fonte", eff, "sem selo ≈ 70, Bronze ≈ 85, Gold ≈ 90", () => p.PsuEfficiency);
        var mon = Num(0, 500, p.MonitorWatts, " W", tint: Theme.Sky);
        mon.ValueChanged += (_, _) => { p.MonitorWatts = (float)mon.Value; Changed(); };
        Row("Monitor e caixas de som", mon, "0 = fora da conta", () => p.MonitorWatts);
        var cpuMax = Num(10, 400, p.CpuMaxWatts, " W", tint: Theme.Cpu);
        cpuMax.ValueChanged += (_, _) => { p.CpuMaxWatts = (float)cpuMax.Value; Changed(); };
        Row("Processador no máximo", cpuMax, "só se o sensor não informar", () => p.CpuMaxWatts);
        var gpuMax = Num(10, 700, p.GpuMaxWatts, " W", tint: Theme.Gpu);
        gpuMax.ValueChanged += (_, _) => { p.GpuMaxWatts = (float)gpuMax.Value; Changed(); };
        Row("Placa de vídeo no máximo", gpuMax, "só se o sensor não informar", () => p.GpuMaxWatts);

        SelectTariffBoxes();

        _stateBox.SelectedIndexChanged += (_, _) =>
        {
            if (_loadingSet) return;
            int i = _stateBox.SelectedIndex;
            p.State = i <= 0 ? null : TariffTable.States[i - 1].Uf;
            _tracker.ApplyTariff();
            Changed();
            UpdateTariffUi();
            if (p.State != null && p.FlagAuto && p.FlagMonth != DateTime.Now.ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture))
                _ = _tracker.CheckFlagAsync();
        };
        _flagBox.SelectedIndexChanged += (_, _) =>
        {
            if (_loadingSet) return;
            int i = _flagBox.SelectedIndex;
            p.FlagAuto = i <= 0;
            if (i > 0) p.Flag = TariffTable.Flags[i - 1].Id;
            _tracker.ApplyTariff();
            Changed();
            UpdateTariffUi();
            if (p.FlagAuto && p.FlagMonth != DateTime.Now.ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture))
                _ = _tracker.CheckFlagAsync();
        };
        _flagCheck.Click += async (_, _) => await _tracker.CheckFlagAsync();
        _tracker.FlagUpdated += () => { if (!IsDisposed) { UpdateTariffUi(); RefreshSummary(); } };
        UpdateTariffUi();
    }

    void SelectTariffBoxes()
    {
        var p = _cfg.Energy;
        _loadingSet = true;
        int si = Array.FindIndex(TariffTable.States, x => x.Uf == p.State);
        _stateBox.SelectedIndex = si + 1;
        int fi = Array.FindIndex(TariffTable.Flags, x => x.Id == p.Flag);
        _flagBox.SelectedIndex = p.FlagAuto ? 0 : Math.Max(0, fi) + 1;
        _loadingSet = false;
    }

    /// <summary>Os ajustes mudaram por fora (celular): mostra os valores novos.</summary>
    public void ReloadPrefs()
    {
        foreach (var r in _reloaders) r();
        SelectTariffBoxes();
        UpdateTariffUi();
        if (Visible) { RefreshSummary(); RefreshLive(); }
    }

    static readonly System.Globalization.CultureInfo Br = System.Globalization.CultureInfo.GetCultureInfo("pt-BR");

    static string MonthName(string? yyyyMM, int add = 0) =>
        DateTime.TryParseExact(yyyyMM, "yyyy-MM", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var d)
            ? d.AddMonths(add).ToString("MMMM", Br) : "este mês";

    /// <summary>Mostra a tarifa calculada, de onde ela vem e como está a consulta da bandeira.</summary>
    void UpdateTariffUi()
    {
        var p = _cfg.Energy;
        var st = TariffTable.Find(p.State);
        bool byState = st != null;
        _tariff.ReadOnly = byState;
        _tariff.TabStop = !byState;
        _tariff.SetSilently((decimal)Math.Round(p.TariffKwh, 3));
        _tariff.Invalidate();
        _flagBox.Enabled = byState;
        _flagCheck.Enabled = byState && !_tracker.FlagBusy;
        _flagCheck.Text = _tracker.FlagBusy ? "Consultando…" : "Consultar agora";

        string flag = p.EffectiveFlag;
        string flagName = (TariffTable.FlagName(flag) ?? "Verde").ToLowerInvariant();
        if (byState)
            _tariffHint.Text = $"calculada: {st!.Company} R$ {st.Base.ToString("0.000", Br)} + bandeira R$ {p.EffectiveFlagKwh.ToString("0.000", Br)} + impostos {TariffTable.Taxes(st).ToString("0.#", Br)}%";
        else
            _tariffHint.Text = "valor total da conta ÷ kWh do mês (com impostos e bandeira)";

        string text; Color color;
        if (!byState)
        {
            text = "Escolha o estado para a bandeira entrar na conta sozinha.";
            color = Theme.SubText;
        }
        else if (_tracker.FlagBusy)
        {
            text = "Consultando a bandeira no site da ANEEL…";
            color = Theme.Accent;
        }
        else if (p.FlagAuto && p.FlagOnline != null && p.FlagChecked is DateTime at)
        {
            string when = at.Date == DateTime.Today ? $"hoje às {at:HH:mm}" : $"em {at:dd/MM} às {at:HH:mm}";
            text = $"Bandeira {flagName} em {MonthName(p.FlagMonth)} (ANEEL, consultada {when}). Vale para todo o país.";
            if (p.FlagNext is string nx && TariffTable.FlagName(nx) is string nn)
                text += $" Já anunciada para {MonthName(p.FlagMonth, 1)}: {nn.ToLowerInvariant()}.";
            if (_tracker.FlagError != null) text += $" A última consulta falhou: {_tracker.FlagError}.";
            color = TariffTable.FlagColor(flag);
        }
        else if (p.FlagAuto)
        {
            text = _tracker.FlagError != null
                ? $"Não deu para consultar ({_tracker.FlagError}). Usando a bandeira {flagName} até conseguir; tenta de novo sozinho."
                : $"A bandeira vai ser consultada em instantes. Por enquanto: {flagName}.";
            color = _tracker.FlagError != null ? Theme.Warn : Theme.SubText;
        }
        else
        {
            text = $"Bandeira {flagName} escolhida por você: soma R$ {TariffTable.FlagValue(flag).ToString("0.000", Br)} por kWh antes dos impostos.";
            color = TariffTable.FlagColor(flag);
        }
        _flagState.Text = text;
        _flagState.ForeColor = color;
    }

    void Changed()
    {
        _save();
        RefreshSummary();
        RefreshLive();
    }

    // ---------------- Atualização ----------------

    /// <summary>Chamado a cada leitura enquanto a aba está aberta.</summary>
    public void RefreshLive()
    {
        if (!Visible) return;
        var p = _tracker.Now;
        bool gpu = _tracker.HasGpu;
        _now.Set(p, gpu, _cfg.Energy.TariffKwh, _tracker.HasReading);
        string sub = $"Processador: {EnergyMath.SourceText(p.CpuSrc)}" + (gpu ? $" · Placa de vídeo: {EnergyMath.SourceText(p.GpuSrc)}" : "") + " · resto: estimado";
        _nowTitle.Set(sub);
        _chart.Invalidate();
        if ((DateTime.UtcNow - _lastSummary).TotalSeconds >= 5) RefreshSummary();
    }

    public void RefreshSummary()
    {
        _lastSummary = DateTime.UtcNow;
        var s = _tracker.Summary();
        var p = _cfg.Energy;
        float t = p.TariffKwh;
        string flag = p.State != null ? $" · bandeira {(TariffTable.FlagName(p.EffectiveFlag) ?? "verde").ToLowerInvariant()}" : "";
        _monthTitle.Set($"Período da conta: {s.PeriodStart:dd/MM} a {s.PeriodEnd.AddDays(-1):dd/MM}{flag}");
        _month.Set(s, p);

        double d30 = Math.Max(1, s.TrackedDays30);
        double avgToday = s.TodayOnSec > 60 ? s.TodayWh * 3600 / s.TodayOnSec : 0;
        _tiles.Set(new List<StatTiles.Tile>
        {
            new("HOJE", EnergyMath.Money(s.TodayWh / 1000 * t), EnergyMath.Kwh(s.TodayWh), Theme.Yellow),
            new("LIGADO HOJE", EnergyMath.Hours(s.TodayOnSec), s.TodayLightSec > 60 ? $"{EnergyMath.Hours(s.TodayLightSec)} em uso leve" : "medido pela Central do PC", Theme.Sky),
            new("MÉDIA HOJE", avgToday > 0 ? $"{avgToday:0} W" : "—", s.TodayPeak > 0 ? $"pico {s.TodayPeak:0} W" : " ", Theme.Orange),
            new("ÚLTIMOS 30 DIAS", EnergyMath.Money(s.Last30Wh / 1000 * t), $"{EnergyMath.Kwh(s.Last30Wh)} em {d30:0} dia(s)", Theme.Teal),
            new("POR DIA (MÉDIA)", EnergyMath.Money(s.PerDay30Wh / 1000 * t), $"{EnergyMath.Kwh(s.PerDay30Wh)} · {EnergyMath.Num(s.Last30OnSec / 3600 / d30)} h ligado", Theme.Lime),
            new("USO LEVE OU PARADO", $"{EnergyMath.Num(s.Last30LightSec / 3600 / d30)} h/dia", s.Last30Wh > 0 ? $"{s.Last30LightWh / s.Last30Wh * 100:0}% da energia" : " ", Theme.Slate),
        });

        _systems.Set(s, t);
        _days.Set(_tracker.LastDays(30), t);
        _games.Set(_tracker.GamesSince(30), t);

        var tips = EnergyAdvisor.LocalTips(s, p, _tracker.Now, _tracker.HasGpu, ShortGpu());
        _tips.Set(tips, _tracker.Data.AiTips, _tracker.Data.AiTipsAt, _aiError);
        if (!_asking) _aiState.Text = _tracker.Data.AiTipsAt is DateTime at ? $"Última análise da IA: {at:dd/MM HH:mm}" : "A IA usa só os números de consumo (nada pessoal).";
        LayoutPage();
    }

    string? ShortGpu()
    {
        var n = _hw.GpuTemp?.Hardware.Name;
        if (string.IsNullOrWhiteSpace(n)) return null;
        foreach (var pre in new[] { "NVIDIA GeForce ", "NVIDIA ", "AMD Radeon ", "AMD " })
            if (n.StartsWith(pre, StringComparison.OrdinalIgnoreCase)) return n[pre.Length..].Trim();
        return n;
    }

    async Task AskAi()
    {
        if (_tracker.AiBusy) return;
        var ai = AiSettings.From(_cfg);
        if (ai.Missing is string miss)
        {
            MessageBox.Show(this, miss, "Assistente de IA", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        await _tracker.AskAiAsync(_hw);   // a tela acompanha pelo evento AiUpdated (o celular também pode pedir)
    }

    /// <summary>Começou ou terminou um pedido à IA (daqui ou do celular).</summary>
    void OnAiUpdated()
    {
        if (IsDisposed) return;
        _asking = _tracker.AiBusy;
        _aiError = _tracker.AiError;
        _askAi.Enabled = !_asking;
        if (_asking)
            _aiState.Text = AiSettings.From(_cfg).Provider == AiProvider.Local ? "A IA local está analisando… (pode levar alguns minutos)" : "A IA está analisando… (10 a 30 segundos)";
        else RefreshSummary();
    }

    // ---------------- Layout ----------------

    void LayoutPage()
    {
        if (_layingOut || Width < 50) return;
        _layingOut = true;
        try
        {
            const int pad = 16, gap = 14, top = 14;
            int avail = Width - SystemInformation.VerticalScrollBarWidth;
            int w = Math.Max(880, Math.Min(Ui.MaxContent, avail - pad * 2));
            int side = Math.Max(pad, (avail - w) / 2);
            var o = AutoScrollPosition;
            int x0 = side + o.X, y = top + o.Y;

            const int h1 = 318;
            int w1 = (int)(w * 0.36), w2 = (int)(w * 0.32), w3 = w - w1 - w2 - gap * 2;
            _nowCard.Bounds = new Rectangle(x0, y, w1, h1);
            _monthCard.Bounds = new Rectangle(x0 + w1 + gap, y, w2, h1);
            _todayCard.Bounds = new Rectangle(x0 + w1 + w2 + gap * 2, y, w3, h1);
            y += h1 + gap;

            const int hSys = 188;
            _systemsCard.Bounds = new Rectangle(x0, y, w, hSys);
            y += hSys + gap;

            _daysCard.Bounds = new Rectangle(x0, y, w, 210);
            y += 210 + gap;

            const int h3 = 270;
            int cw = (int)(w * 0.58);
            _chartCard.Bounds = new Rectangle(x0, y, cw, h3);
            _gamesCard.Bounds = new Rectangle(x0 + cw + gap, y, w - cw - gap, h3);
            y += h3 + gap;

            // Ajustes e dicas lado a lado; se os ajustes não couberem na metade, um embaixo do outro.
            int setW = _set.PreferredSize.Width + _setCard.Padding.Horizontal + 8;
            int sw = Math.Max(setW, (int)(w * 0.46));
            bool side2 = sw <= w - 360 - gap;
            if (!side2) sw = w;
            int tw = side2 ? w - sw - gap : w;
            int setH = _set.PreferredSize.Height + 42 + _setCard.Padding.Vertical + 6;
            int tipsH = _tips.PreferredHeightFor(tw - _tipsCard.Padding.Horizontal) + 42 + 42 + _tipsCard.Padding.Vertical + 6;
            if (side2)
            {
                int h4 = Math.Max(setH, tipsH);
                _setCard.Bounds = new Rectangle(x0, y, sw, h4);
                _tipsCard.Bounds = new Rectangle(x0 + sw + gap, y, tw, h4);
                y += h4 + 10;
            }
            else
            {
                _setCard.Bounds = new Rectangle(x0, y, w, setH);
                y += setH + gap;
                _tipsCard.Bounds = new Rectangle(x0, y, w, tipsH);
                y += tipsH + 10;
            }
            if (_note.MaximumSize.Width != w) _note.MaximumSize = new Size(w, 0);
            _note.Location = new Point(x0 + 2, y);
            y += _note.PreferredSize.Height + 30;
            var min = new Size(0, y - o.Y);
            if (AutoScrollMinSize != min) AutoScrollMinSize = min;
        }
        finally { _layingOut = false; }
    }
}

// =====================================================================================
//  Controles desenhados da aba Energia
// =====================================================================================

/// <summary>Número grande dos watts na tomada e barras de cada parte (processador, placa de vídeo, resto, fonte, monitor).</summary>
public class PowerNowView : Control
{
    readonly Smooth _wall = new() { Tau = .3f, Eps = .2f }, _cpu = new() { Tau = .3f, Eps = .2f }, _gpu = new() { Tau = .3f, Eps = .2f };
    Func<float, bool>? _anim;
    PowerReading _p;
    bool _hasGpu = true, _has;
    float _tariff;

    public PowerNowView()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
    }

    public void Set(PowerReading p, bool hasGpu, float tariff, bool has)
    {
        _p = p; _hasGpu = hasGpu; _tariff = tariff; _has = has;
        bool a = _wall.Set(p.Wall) | _cpu.Set(p.Cpu) | _gpu.Set(p.Gpu);
        if (a) Anim.Run(_anim ??= dt => { bool more = _wall.Step(dt) | _cpu.Step(dt) | _gpu.Step(dt); if (Anim.OnScreen(this)) Invalidate(); return more && !IsDisposed; });
        else Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Ui.ClearBg(g, this, Theme.Surface);
        Ui.Smooth(g);
        if (Width < 60 || Height < 40) return;
        if (!_has)
        {
            TextRenderer.DrawText(g, "Esperando a primeira leitura…", Font, new Point(2, 8), Theme.SubText);
            return;
        }
        float wall = _wall.HasValue ? _wall.Current : _p.Wall;
        float cpu = _cpu.HasValue ? _cpu.Current : _p.Cpu, gpu = _gpu.HasValue ? _gpu.Current : _p.Gpu;

        using (var big = Ui.Hud(32))
        using (var unit = Ui.Hud(14))
        {
            string num = $"{wall:0}";
            var ns = TextRenderer.MeasureText(g, num, big, Size.Empty, TextFormatFlags.NoPadding);
            TextRenderer.DrawText(g, num, big, new Point(0, 0), Theme.Yellow, TextFormatFlags.NoPadding);
            TextRenderer.DrawText(g, "W", unit, new Point(ns.Width + 4, ns.Height - 24), Theme.Text, TextFormatFlags.NoPadding);
            using var cap = Ui.Mono(7.5f, false);
            int cx = ns.Width + 34;
            TextRenderer.DrawText(g, "NA TOMADA AGORA", cap, new Point(cx, 8), Theme.SubText, TextFormatFlags.NoPadding);
            TextRenderer.DrawText(g, $"≈ {EnergyMath.Money(wall / 1000 * _tariff)} por hora", cap, new Point(cx, 26), Theme.SubText, TextFormatFlags.NoPadding);
        }

        var rows = new List<(string Label, float W, Color C, string Src)>
        {
            ("Processador", cpu, Theme.Cpu, EnergyMath.SourceText(_p.CpuSrc)),
        };
        if (_hasGpu) rows.Add(("Placa de vídeo", gpu, Theme.Gpu, EnergyMath.SourceText(_p.GpuSrc)));
        rows.Add(("Resto do PC", _p.Rest, Theme.Blue, "estimado"));
        rows.Add(("Perdas da fonte", _p.Loss, Theme.Slate, "estimado"));
        if (_p.Monitor > 0) rows.Add(("Monitor e som", _p.Monitor, Theme.Teal, "valor dos ajustes"));

        int y = 58;
        int rowH = Math.Clamp((Height - y) / Math.Max(1, rows.Count), 26, 36);
        using var lf = Ui.Semi(9f);
        using var sf = Ui.Mono(7f, false);
        using var vf = Ui.Mono(9f);
        float total = Math.Max(1, wall);
        foreach (var (label, w, c, src) in rows)
        {
            var ls = TextRenderer.MeasureText(g, label, lf, Size.Empty, TextFormatFlags.NoPadding);
            TextRenderer.DrawText(g, label, lf, new Point(0, y), Theme.Text, TextFormatFlags.NoPadding);
            TextRenderer.DrawText(g, src, sf, new Point(ls.Width + 8, y + 3), Theme.SubText, TextFormatFlags.NoPadding);
            TextRenderer.DrawText(g, $"{w:0} W", vf, new Rectangle(Width - 90, y, 90, 18), c, TextFormatFlags.Right | TextFormatFlags.NoPadding);
            var bar = new RectangleF(0, y + 18, Width - 1, 6);
            using (var bp = Ui.Round(bar, 3)) using (var bb = new SolidBrush(Theme.Grid)) g.FillPath(bb, bp);
            float fw = Math.Max(6, bar.Width * Math.Clamp(w / total, 0, 1));
            using (var fp = Ui.Round(new RectangleF(bar.X, bar.Y, fw, bar.Height), 3))
            using (var fb = new LinearGradientBrush(new RectangleF(0, bar.Y, Width, bar.Height), Theme.Mix(c, Theme.Surface, .35f), c, LinearGradientMode.Horizontal))
                g.FillPath(fb, fp);
            y += rowH;
        }
    }
}

/// <summary>Gasto do mês até agora, previsão do fim do mês e a meta.</summary>
public class MonthView : Control
{
    EnergySummary? _s;
    EnergyPrefs? _p;

    public MonthView()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
    }

    public void Set(EnergySummary s, EnergyPrefs p) { _s = s; _p = p; Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Ui.ClearBg(g, this, Theme.Surface);
        Ui.Smooth(g);
        if (_s is not { } s || _p is not { } p || Width < 60 || Height < 40) return;
        float t = p.TariffKwh;
        double spent = s.PeriodWh / 1000 * t, fc = s.ForecastWh / 1000 * t;
        float goal = p.MonthlyGoal;
        Color fcColor = goal <= 0 ? Theme.Accent : fc > goal ? Theme.Danger : fc > goal * 0.9 ? Theme.Warn : Theme.Good;

        using var cap = Ui.Mono(7.5f, false);
        using var sub = Ui.Mono(8f, false);
        TextRenderer.DrawText(g, $"GASTO DESDE {s.PeriodStart:dd/MM}", cap, new Point(0, 0), Theme.SubText, TextFormatFlags.NoPadding);
        using (var big = Ui.Hud(26))
            TextRenderer.DrawText(g, EnergyMath.Money(spent), big, new Point(-2, 14), Theme.Text, TextFormatFlags.NoPadding);
        // Dual boot: mostra quanto foi no Windows e quanto foi no Linux (o total acima já soma os dois)
        string kwhLine = s.Systems.Count > 1
            ? string.Join(" + ", s.Systems.OrderBy(x => x.Os).Select(x => $"{x.Os} {EnergyMath.Kwh(x.PeriodWh)}"))
            : EnergyMath.Kwh(s.PeriodWh);
        TextRenderer.DrawText(g, $"{kwhLine} · tarifa {EnergyMath.Money(t)}/kWh", sub, new Rectangle(0, 58, Width, 16), Theme.SubText,
            TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);

        using (var lp = new Pen(Theme.HudBorder)) g.DrawLine(lp, 0, 84, Width, 84);

        TextRenderer.DrawText(g, $"PREVISÃO ATÉ {s.PeriodEnd.AddDays(-1):dd/MM}" + (s.ForecastRough ? " · INICIAL" : ""), cap, new Point(0, 96), Theme.SubText, TextFormatFlags.NoPadding);
        using (var mid = Ui.Hud(20))
            TextRenderer.DrawText(g, EnergyMath.Money(fc), mid, new Point(-1, 110), fcColor, TextFormatFlags.NoPadding);
        TextRenderer.DrawText(g, $"{EnergyMath.Kwh(s.ForecastWh)} no mês · {EnergyMath.Kwh(s.PerDay30Wh)} por dia", sub, new Point(0, 144), Theme.SubText,
            TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);

        int gy = 176;
        if (goal <= 0)
        {
            var r = new Rectangle(0, gy, Width, Height - gy);
            TextRenderer.DrawText(g, "Sem meta. Coloque um valor em \"Meta do mês\" nos ajustes para ser avisado quando estiver perto de passar.", Font, r, Theme.SubText,
                TextFormatFlags.WordBreak | TextFormatFlags.NoPadding);
            return;
        }
        float frac = (float)Math.Clamp(spent / goal, 0, 1);
        Color sc = spent >= goal ? Theme.Danger : spent >= goal * 0.9 ? Theme.Warn : Theme.Good;
        TextRenderer.DrawText(g, $"META {EnergyMath.Money(goal)}", cap, new Point(0, gy), Theme.SubText, TextFormatFlags.NoPadding);
        TextRenderer.DrawText(g, $"{spent / goal * 100:0}% usado", cap, new Rectangle(0, gy, Width, 14), sc, TextFormatFlags.Right | TextFormatFlags.NoPadding);
        var bar = new RectangleF(0, gy + 18, Width - 1, 10);
        using (var bp = Ui.Round(bar, 5)) using (var bb = new SolidBrush(Theme.Grid)) g.FillPath(bb, bp);
        if (frac > 0)
            using (var fp = Ui.Round(new RectangleF(0, bar.Y, Math.Max(10, bar.Width * frac), bar.Height), 5))
            using (var fb = new SolidBrush(sc)) g.FillPath(fb, fp);
        // Marca da previsão
        float fx = bar.Width * (float)Math.Clamp(fc / goal, 0, 1);
        using (var mp = new Pen(fcColor, 2)) g.DrawLine(mp, fx, bar.Y - 4, fx, bar.Bottom + 4);
        string left = spent >= goal ? "A meta deste mês já passou." :
            fc > goal ? $"No ritmo atual passa da meta em {EnergyMath.Money(fc - goal)}." : $"No ritmo atual sobra {EnergyMath.Money(goal - fc)}.";
        TextRenderer.DrawText(g, left, Font, new Rectangle(0, gy + 36, Width, Height - gy - 36), fcColor,
            TextFormatFlags.WordBreak | TextFormatFlags.NoPadding);
        TextRenderer.DrawText(g, "│ = previsão do fim do mês", cap, new Point(0, gy + 58), Theme.SubText, TextFormatFlags.NoPadding);
    }
}

/// <summary>Ladrilhos com um número cada (hoje, ligado, média, 30 dias...).</summary>
public class StatTiles : Control
{
    public sealed record Tile(string Caption, string Value, string Sub, Color Color);
    List<Tile> _tiles = new();
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int Columns { get; set; } = 2;

    public StatTiles()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
    }

    public void Set(List<Tile> tiles) { _tiles = tiles; Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Ui.ClearBg(g, this, Theme.Surface);
        Ui.Smooth(g);
        if (_tiles.Count == 0) return;
        int cols = Math.Max(1, Columns), rows = (_tiles.Count + cols - 1) / cols;
        const int gap = 8;
        float tw = (Width - gap * (cols - 1) - 1) / (float)cols, th = (Height - gap * (rows - 1) - 1) / (float)rows;
        if (tw < 20 || th < 20) return;
        using var cf = Ui.Mono(7f, false);
        using var vf = Ui.Hud(Math.Clamp(th / 4.2f, 10, 16));
        using var sf = Ui.Mono(7f, false);
        for (int i = 0; i < _tiles.Count; i++)
        {
            var t = _tiles[i];
            var r = new RectangleF((i % cols) * (tw + gap), (i / cols) * (th + gap), tw, th);
            using (var p = Ui.Round(r, 8))
            {
                using (var b = new SolidBrush(Theme.Surface2)) g.FillPath(b, p);
                using (var pen = new Pen(Theme.Mix(Theme.HudBorder, t.Color, Theme.Dark ? .25f : .2f))) g.DrawPath(pen, p);
            }
            using (var acc = new SolidBrush(t.Color)) g.FillRectangle(acc, r.X + 10, r.Y + 10, 3, 12);
            int x = (int)r.X + 18, w = (int)r.Width - 26;
            TextRenderer.DrawText(g, t.Caption, cf, new Rectangle(x, (int)r.Y + 10, w, 14), Theme.SubText, TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
            TextRenderer.DrawText(g, t.Value, vf, new Rectangle(x - 1, (int)(r.Y + th * .36f), w, (int)(th * .34f)), t.Color, TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis | TextFormatFlags.VerticalCenter);
            TextRenderer.DrawText(g, t.Sub, sf, new Rectangle(x, (int)(r.Bottom - 20), w, 14), Theme.SubText, TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
        }
    }
}

/// <summary>Barras de kWh por dia (30 dias), com a parte de uso leve mais clara e o dia ao passar o mouse.</summary>
public class DailyBars : Control
{
    List<(DateTime Day, EnergyDay? Data)> _days = new();
    float _tariff;
    int _hover = -1;

    public DailyBars()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
    }

    public void Set(List<(DateTime, EnergyDay?)> days, float tariff) { _days = days; _tariff = tariff; Invalidate(); }

    RectangleF Plot => new(46, 8, Math.Max(10, Width - 56), Math.Max(10, Height - 32));

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        int i = -1;
        var r = Plot;
        if (_days.Count > 0 && e.X >= r.Left && e.X <= r.Right) i = Math.Clamp((int)((e.X - r.Left) / (r.Width / _days.Count)), 0, _days.Count - 1);
        if (i != _hover) { _hover = i; Invalidate(); }
    }

    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); if (_hover != -1) { _hover = -1; Invalidate(); } }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Ui.ClearBg(g, this, Theme.Surface);
        Ui.Smooth(g);
        if (Width < 80 || Height < 50) return;
        var r = Plot;
        using var af = Ui.Mono(7f, false);
        if (_days.Count == 0 || _days.All(d => d.Data == null || d.Data.Wh < 1))
        {
            TextRenderer.DrawText(g, "Os dias vão aparecer aqui conforme o PC for usado.", Font, new Point((int)r.Left, (int)r.Top + 20), Theme.SubText);
            return;
        }
        float max = (float)_days.Max(d => d.Data?.Wh ?? 0) / 1000f;
        float top = NiceTop(Math.Max(0.1f, max * 1.12f));
        using var grid = new Pen(Theme.Grid);
        for (int i = 0; i <= 4; i++)
        {
            float v = top * i / 4f, y = r.Bottom - r.Height * i / 4f;
            g.DrawLine(grid, r.Left, y, r.Right, y);
            TextRenderer.DrawText(g, EnergyMath.Num(v, top < 1 ? "0.00" : "0.0"), af, new Rectangle(0, (int)y - 7, (int)r.Left - 6, 14), Theme.SubText, TextFormatFlags.Right | TextFormatFlags.NoPadding);
        }
        float slot = r.Width / _days.Count, bw = Math.Max(3, slot * 0.66f);
        var heavy = Theme.Teal;
        var light = Theme.Mix(Theme.Teal, Theme.Surface, .6f);
        double sum = 0; int n = 0;
        for (int i = 0; i < _days.Count; i++)
        {
            var (day, d) = _days[i];
            float x = r.Left + slot * i + (slot - bw) / 2;
            bool today = i == _days.Count - 1;
            if (i % 5 == 4 || today)
                TextRenderer.DrawText(g, today ? "hoje" : day.ToString("dd/MM"), af, new Rectangle((int)(x + bw / 2 - 30), (int)r.Bottom + 6, 60, 14), today ? Theme.Accent : Theme.SubText,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPadding);
            if (d == null || d.Wh < 1) continue;
            sum += d.Wh; n++;
            float h = r.Height * (float)(d.Wh / 1000 / top);
            float hl = r.Height * (float)(Math.Min(d.LightWh, d.Wh) / 1000 / top);
            var full = new RectangleF(x, r.Bottom - h, bw, h);
            using (var p = Ui.Round(full, Math.Min(3, bw / 2)))
            {
                using (var b = new SolidBrush(i == _hover ? Theme.Mix(heavy, Color.White, .2f) : heavy)) g.FillPath(b, p);
                if (hl > 0.5f)
                {
                    var st = g.Save();
                    g.SetClip(new RectangleF(x, r.Bottom - hl, bw, hl));
                    using (var lb = new SolidBrush(light)) g.FillPath(lb, p);
                    g.Restore(st);
                }
                if (today) using (var tp = new Pen(Theme.Accent, 1.4f)) g.DrawPath(tp, p);
            }
        }
        if (n > 0)
        {
            float avg = (float)(sum / n / 1000);
            float ay = r.Bottom - r.Height * avg / top;
            using var ap = new Pen(Theme.Yellow, 1.2f) { DashStyle = DashStyle.Dash };
            g.DrawLine(ap, r.Left, ay, r.Right, ay);
            TextRenderer.DrawText(g, $"média {EnergyMath.Num(avg, "0.00")} kWh", af, new Rectangle((int)r.Right - 140, (int)ay - 15, 138, 13), Theme.Yellow, TextFormatFlags.Right | TextFormatFlags.NoPadding);
        }

        if (_hover >= 0 && _hover < _days.Count)
        {
            var (day, d) = _days[_hover];
            string txt = d == null || d.Wh < 1 ? $"{day:dd/MM}: sem medição"
                : $"{day:dd/MM}: {EnergyMath.Kwh(d.Wh)} ≈ {EnergyMath.Money(d.Wh / 1000 * _tariff)} · ligado {EnergyMath.Hours(d.OnSec)} · leve {EnergyMath.Hours(d.LightSec)} · pico {d.PeakW:0} W";
            using var tf = Ui.Mono(7.5f, false);
            var ts = TextRenderer.MeasureText(txt, tf);
            float cx = r.Left + slot * _hover + slot / 2;
            var box = new RectangleF(Math.Clamp(cx - ts.Width / 2f - 8, 0, Math.Max(0, Width - ts.Width - 17)), r.Top + 2, ts.Width + 16, 22);
            using (var bp = Ui.Round(box, 5))
            {
                using (var bb = new SolidBrush(Theme.Elevated)) g.FillPath(bb, bp);
                using (var pen = new Pen(Theme.Alpha(Theme.Teal, 160))) g.DrawPath(pen, bp);
            }
            TextRenderer.DrawText(g, txt, tf, Rectangle.Round(box), Theme.Text, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }
    }

    static float NiceTop(float v)
    {
        float[] steps = { 0.1f, 0.2f, 0.25f, 0.4f, 0.5f, 0.8f, 1, 1.2f, 1.5f, 2, 2.5f, 3, 4, 5, 6, 8, 10, 12, 15, 20, 25, 30, 40, 50 };
        foreach (var s in steps) if (s >= v) return s;
        return MathF.Ceiling(v / 10) * 10;
    }
}

/// <summary>Lista dos jogos que mais gastaram (kWh e R$) com barra proporcional.</summary>
public class GameList : Control
{
    List<(string Name, int Sessions, double Seconds, double Wh)> _games = new();
    float _tariff;

    public GameList()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
    }

    public void Set(List<(string, int, double, double)> games, float tariff) { _games = games; _tariff = tariff; Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Ui.ClearBg(g, this, Theme.Surface);
        Ui.Smooth(g);
        if (Width < 60 || Height < 20) return;
        if (_games.Count == 0)
        {
            TextRenderer.DrawText(g, "Quando um jogo fechar, o gasto de energia dele aparece aqui. A gravação automática fica na aba Sessões.", Font,
                new Rectangle(0, 6, Width, Height - 6), Theme.SubText, TextFormatFlags.WordBreak | TextFormatFlags.NoPadding);
            return;
        }
        const int rowH = 42;
        int rows = Math.Max(1, Height / rowH);
        double max = Math.Max(1, _games.Max(x => x.Wh));
        using var nf = Ui.Semi(9.5f);
        using var sf = Ui.Mono(7.25f, false);
        using var vf = Ui.Mono(9f);
        int y = 0;
        for (int i = 0; i < Math.Min(rows, _games.Count); i++)
        {
            var (name, n, secs, wh) = _games[i];
            var c = Theme.FanColor(i);
            string money = EnergyMath.Money(wh / 1000 * _tariff);
            var ms = TextRenderer.MeasureText(g, money, vf, Size.Empty, TextFormatFlags.NoPadding);
            TextRenderer.DrawText(g, money, vf, new Point(Width - ms.Width - 1, y + 1), c, TextFormatFlags.NoPadding);
            TextRenderer.DrawText(g, name, nf, new Rectangle(0, y, Width - ms.Width - 12, 20), Theme.Text, TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
            string avg = secs > 0 ? $" · média {wh * 3600 / secs:0} W" : "";
            TextRenderer.DrawText(g, $"{n} sessão(ões) · {EnergyMath.Hours(secs)} · {EnergyMath.Kwh(wh)}{avg}", sf, new Rectangle(0, y + 20, Width, 14), Theme.SubText,
                TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
            var bar = new RectangleF(0, y + 35, Width - 1, 3);
            using (var bb = new SolidBrush(Theme.Grid)) g.FillRectangle(bb, bar);
            using (var fb = new SolidBrush(c)) g.FillRectangle(fb, bar.X, bar.Y, Math.Max(3, bar.Width * (float)(wh / max)), bar.Height);
            y += rowH;
        }
    }
}

/// <summary>
/// Quanto cada sistema do PC gastou no período da conta (Windows e Linux em dual boot) e o total. Cada sistema só mede o tempo em que
/// está ligado; a cópia do outro chega pelo app do celular (/api/energy/import). Sem ela, mostra só este sistema e explica.
/// </summary>
public class SystemsView : Control
{
    EnergySummary? _s;
    float _tariff;

    public SystemsView()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
    }

    public void Set(EnergySummary s, float tariff) { _s = s; _tariff = tariff; Invalidate(); }

    /// <summary>Cor de cada sistema (nunca rosa nem roxo).</summary>
    public static Color OsColor(string os) => os.Equals("Windows", StringComparison.OrdinalIgnoreCase) ? Theme.Sky : os.Equals("Linux", StringComparison.OrdinalIgnoreCase) ? Theme.Orange : Theme.Lime;

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Ui.ClearBg(g, this, Theme.Surface);
        Ui.Smooth(g);
        if (_s is not { } s || Width < 100 || Height < 40) return;
        var list = s.Systems.OrderBy(x => x.Os.Equals("Windows", StringComparison.OrdinalIgnoreCase) ? 0 : 1).ThenBy(x => x.Os).ToList();
        bool both = list.Count > 1;
        int cols = list.Count + (both ? 1 : 0);   // + o total
        int gap = 18;
        int colW = Math.Max(120, (Width - gap * (cols - 1)) / Math.Max(1, cols));
        if (!both) colW = Math.Min(colW, 300);
        double total = Math.Max(1e-9, s.PeriodWh);
        int x = 0;
        using var cap = Ui.Mono(7.5f, false);
        using var sub = Ui.Mono(8f, false);
        foreach (var sys in list)
        {
            var c = OsColor(sys.Os);
            string who = sys.Self ? "ESTE SISTEMA" : sys.Updated is DateTime u ? $"CÓPIA DE {u:dd/MM HH:mm}" : "CÓPIA";
            DrawColumn(g, x, colW, sys.Os.ToUpperInvariant() + " · " + who, sys.PeriodWh, sys.TodayWh, sys.Last30Wh, sys.OnSec30, both ? sys.PeriodWh / total : 1, c, cap, sub);
            x += colW + gap;
        }
        if (both)
        {
            double on30 = list.Sum(l => l.OnSec30);
            DrawColumn(g, x, colW, "TOTAL DO PC", s.PeriodWh, list.Sum(l => l.TodayWh), list.Sum(l => l.Last30Wh), on30, 1, Theme.Teal, cap, sub);
        }
        else
        {
            var r = new Rectangle(x, 6, Math.Max(10, Width - x), Height - 6);
            TextRenderer.DrawText(g, "O outro sistema (Windows ou Linux) aparece aqui quando o app do celular levar a cópia dele: abra o app com o PC ligado no outro sistema e depois neste. Cada sistema só conta o tempo em que está ligado.",
                Font, r, Theme.SubText, TextFormatFlags.WordBreak | TextFormatFlags.NoPadding);
        }
    }

    void DrawColumn(Graphics g, int x, int w, string title, double periodWh, double todayWh, double last30Wh, double onSec30, double share, Color c, Font cap, Font sub)
    {
        TextRenderer.DrawText(g, title, cap, new Rectangle(x, 0, w, 14), Theme.SubText, TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
        using (var big = Ui.Hud(20))
            TextRenderer.DrawText(g, EnergyMath.Money(periodWh / 1000 * _tariff), big, new Point(x - 1, 16), Theme.Text, TextFormatFlags.NoPadding);
        TextRenderer.DrawText(g, $"{EnergyMath.Kwh(periodWh)} no mês" + (share < 0.9999 ? $" · {share * 100:0}% do total" : ""), sub, new Rectangle(x, 50, w, 14), Theme.SubText,
            TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
        var bar = new RectangleF(x, 70, w - 1, 6);
        using (var bp = Ui.Round(bar, 3)) using (var bb = new SolidBrush(Theme.Grid)) g.FillPath(bb, bp);
        if (share > 0.001)
            using (var fp = Ui.Round(new RectangleF(bar.X, bar.Y, Math.Max(6, bar.Width * (float)Math.Min(1, share)), bar.Height), 3))
            using (var fb = new SolidBrush(c)) g.FillPath(fb, fp);
        TextRenderer.DrawText(g, $"hoje {EnergyMath.Money(todayWh / 1000 * _tariff)} · 30 dias {EnergyMath.Money(last30Wh / 1000 * _tariff)}", sub, new Rectangle(x, 84, w, 14), Theme.SubText,
            TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
        TextRenderer.DrawText(g, $"ligado {EnergyMath.Hours(onSec30)} em 30 dias", sub, new Rectangle(x, 100, w, 14), Theme.SubText, TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
    }
}

/// <summary>Dicas (com cor pela importância) e o texto da IA, com altura calculada para a largura.</summary>
public class TipsView : Control
{
    List<EnergyAdvisor.Tip> _tips = new();
    string? _ai, _error;
    DateTime? _aiAt;
    static readonly Font TitleFont = new(Theme.FontSemibold, 9.5f);
    static readonly Font BodyFont = new(Theme.FontName, 9f);
    const TextFormatFlags Wrap = TextFormatFlags.WordBreak | TextFormatFlags.NoPadding | TextFormatFlags.TextBoxControl;

    public TipsView()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
    }

    public void Set(List<EnergyAdvisor.Tip> tips, string? ai, DateTime? aiAt, string? error)
    {
        _tips = tips; _ai = ai; _aiAt = aiAt; _error = error;
        Invalidate();
    }

    IEnumerable<(string Title, string Body, Color C)> Items()
    {
        if (_error != null) yield return ("A IA não respondeu", _error, Theme.Danger);
        if (!string.IsNullOrWhiteSpace(_ai)) yield return ($"Dicas da IA{(_aiAt is DateTime at ? $" ({at:dd/MM HH:mm})" : "")}", _ai!, Theme.Accent);
        foreach (var t in _tips) yield return (t.Title, t.Detail, t.Level == 2 ? Theme.Danger : t.Level == 1 ? Theme.Warn : Theme.Good);
    }

    static int H(string s, Font f, int w) => s.Length == 0 ? 0 : TextRenderer.MeasureText(s, f, new Size(Math.Max(40, w), int.MaxValue), Wrap).Height;

    public int PreferredHeightFor(int width)
    {
        int h = 0, w = width - 18;
        foreach (var (title, body, _) in Items()) h += H(title, TitleFont, w) + 2 + H(body, BodyFont, w) + 12;
        return Math.Max(40, h);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Ui.ClearBg(g, this, Theme.Surface);
        Ui.Smooth(g);
        if (Width < 60) return;
        int y = 0, w = Width - 18;
        foreach (var (title, body, c) in Items())
        {
            using (var b = new SolidBrush(c)) g.FillEllipse(b, 2, y + 5, 7, 7);
            int th = H(title, TitleFont, w);
            TextRenderer.DrawText(g, title, TitleFont, new Rectangle(18, y, w, th), c, Wrap);
            y += th + 2;
            int bh = H(body, BodyFont, w);
            TextRenderer.DrawText(g, body, BodyFont, new Rectangle(18, y, w, bh), Theme.SubText, Wrap);
            y += bh + 12;
            if (y > Height) break;
        }
    }
}
