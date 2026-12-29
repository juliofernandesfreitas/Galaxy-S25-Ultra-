using System.Globalization;
using System.Text.Json;
using ControleVentoinhasMobile.Services;
using ControleVentoinhasMobile.Views;

namespace ControleVentoinhasMobile.Pages;

/// <summary>Energia: consumo agora, conta do mês, gráfico ao vivo, últimos 30 dias, gasto por jogo, dicas e ajustes.</summary>
public sealed class EnergyPage : LivePage
{
    public static readonly CultureInfo Br = new("pt-BR");
    public static string Money(float v) => "R$ " + v.ToString("0.00", Br);
    public static string Kwh(float v) => v.ToString(v < 10 ? "0.0" : "0", Br) + " kWh";
    public static string Hours(float h) => h < 1 ? $"{h * 60:0} min" : $"{(int)h} h {(int)Math.Round((h - (int)h) * 60):00} min";

    readonly Label _now = new(), _nowSub = Ui.Sub("na tomada · estimativa", 13);
    readonly Label _bill = new(), _billSub = Ui.Sub("", 13);
    readonly ProgressBar _goalBar = Ui.Meter(Ui.Teal);
    readonly ChartCard _chart = new("Consumo ao vivo (5 min)", 170);
    readonly VerticalStackLayout _days = new();
    readonly BarChart _bars = new();
    readonly VerticalStackLayout _sys = new() { Spacing = 4 };
    readonly View _sysSection, _sysCard;
    readonly VerticalStackLayout _games = new();
    readonly View _gamesSection, _gamesCard;
    readonly VerticalStackLayout _tips = new() { Spacing = 6 };
    readonly Button _aiButton;
    readonly VerticalStackLayout _prefs = new();
    EnergyDto? _e;
    EnergyStatesDto? _states;
    string? _billText;
    int _tick;

    public EnergyPage() : base("Energia")
    {
        var top = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Star) }, ColumnSpacing = 10 };
        top.Add(Ui.Card(new VerticalStackLayout { Children = { Ui.Caption("Consumo agora", Ui.Yellow), _now, _nowSub } }, 14, Ui.Yellow), 0, 0);
        top.Add(Ui.Card(new VerticalStackLayout { Children = { Ui.Caption("Conta do mês", Ui.Teal), _bill, _billSub, _goalBar } }, 14, Ui.Teal), 1, 0);
        Body.Add(top);

        Body.Add(Ui.Section("Consumo ao vivo (5 min)", Ui.Yellow));
        _chart.Title = "";
        _chart.Chart.AxisSuffix = "";
        _chart.Chart.LeftLabel = "-5 min";
        _chart.Chart.FixedMin = 0;
        Body.Add(_chart);

        Body.Add(Ui.Section("Hoje e últimos 30 dias", Ui.Teal));
        _bars.Margin = new Thickness(0, 10, 0, 0);
        Body.Add(Ui.Card(new VerticalStackLayout { Children = { _days, _bars } }, 14));

        _sysSection = Ui.Section("Gasto por sistema", Ui.Accent);
        _sysCard = Ui.Card(_sys, 14, Ui.Accent);
        Body.Add(_sysSection);
        Body.Add(_sysCard);

        _gamesSection = Ui.Section("Gasto por jogo", Ui.Orange);
        _gamesCard = Ui.Card(_games, 14);
        Body.Add(_gamesSection);
        Body.Add(_gamesCard);

        _aiButton = new Button
        {
            Text = "✦  PEDIR DICAS PARA A IA", FontFamily = Ui.FontHudBold, CharacterSpacing = 2, CornerRadius = 4, HeightRequest = 52,
            BackgroundColor = Ui.Accent, TextColor = Ui.OnAccent, Margin = new Thickness(0, 10, 0, 0),
        };
        _aiButton.Clicked += async (_, _) =>
        {
            if (await Call(a => a.PostAsync("/api/energy/ai"))) { _aiButton.Text = "A IA ESTÁ PENSANDO…"; _aiButton.IsEnabled = false; }
        };
        Body.Add(Ui.Section("Dicas para economizar", Ui.Good));
        Body.Add(Ui.Card(new VerticalStackLayout { Children = { _tips, _aiButton } }, 14));

        Body.Add(Ui.Section("Ajustes da estimativa"));
        Body.Add(Ui.Card(_prefs, 14));
        Body.Add(Ui.Sub("Tudo é estimativa: só CPU e GPU vêm de sensores; o resto do PC, as perdas da fonte e o monitor são calculados com os ajustes acima.", 12));
    }

    protected override int PollSeconds => 3;

    protected override async Task PollAsync()
    {
        // Energia a cada 6 s, gráfico a cada 3 s
        if (_tick++ % 2 == 0 || _e == null)
        {
            var e = await Call(a => a.GetAsync<EnergyDto>("/api/energy"), quiet: true);
            if (e != null) Show(e);
        }
        var h = await Call(a => a.GetAsync<HistoryDto>("/api/history?minutes=5&points=150"), quiet: true);
        if (h != null) ShowChart(h);
    }

    static Color SysColor(string os) => os == "Windows" ? Ui.Accent : Ui.Yellow;

    /// <summary>Dual boot: o total já soma os dois sistemas; aqui cada um aparece com kWh, R$ e % do total (hoje, mês e 30 dias).</summary>
    void ShowSystems(EnergyDto e)
    {
        var list = e.Systems.OrderBy(x => x.Os).ToList();
        _sysSection.IsVisible = _sysCard.IsVisible = list.Count > 1;
        if (list.Count < 2) return;
        var periods = new (string Title, Func<EnergySystemDto, (float Kwh, float Cost)> Get)[]
        {
            ("Hoje", x => (x.TodayKwh, x.TodayCost)),
            ("Neste mês", x => (x.MonthKwh, x.MonthCost)),
            ("Últimos 30 dias", x => (x.Last30Kwh, x.Last30Cost)),
        };
        var rows = new List<(string Title, string Os, string Text, float Pct, bool Total)>();
        foreach (var (title, get) in periods)
        {
            float totKwh = list.Sum(x => get(x).Kwh), totCost = list.Sum(x => get(x).Cost);
            foreach (var x in list)
            {
                var (k, c) = get(x);
                float pct = totKwh > 0 ? k / totKwh * 100 : 0;
                rows.Add((title, x.Os, $"{Kwh(k)} · {Money(c)} · {pct:0}%", pct, false));
            }
            rows.Add((title, "Total", $"{Kwh(totKwh)} · {Money(totCost)}", 100, true));
        }
        string key = string.Join("|", rows.Select(r => r.Title + r.Os + r.Text)) + string.Join("|", list.Select(x => x.Updated));
        if (!ListChanged(_sys, key)) return;
        _sys.Clear();
        string? last = null;
        foreach (var r in rows)
        {
            if (r.Title != last)
            {
                _sys.Add(new Label { Text = r.Title.ToUpperInvariant(), FontFamily = Ui.FontHudBold, FontSize = 13, CharacterSpacing = 1.5, TextColor = Ui.SubText, Margin = new Thickness(0, last == null ? 0 : 10, 0, 2) });
                last = r.Title;
            }
            _sys.Add(KeyValue(r.Os, r.Text, r.Total ? Ui.Text : SysColor(r.Os)));
            if (!r.Total)
            {
                var bar = Ui.Meter(SysColor(r.Os));
                bar.Progress = Math.Clamp(r.Pct / 100, 0, 1);
                _sys.Add(bar);
            }
        }
        var other = list.FirstOrDefault(x => !x.Self && x.Updated != null);
        if (other?.Updated is { } up)
            _sys.Add(Ui.Sub($"O {other.Os} foi lido às {up:dd/MM HH:mm} (cópia do outro sistema). O sistema aberto agora é exato.", 12));
    }

    void ShowChart(HistoryDto h)
    {
        var power = h.Series.Where(s => s.Group == "power" || s.Unit == "W").ToList();
        var list = new List<ChartSeries>();
        foreach (var s in power)
        {
            string k = s.Key.ToLowerInvariant();
            var color = k.Contains("wall") ? Ui.Yellow : k.Contains("cpu") ? Ui.Accent : k.Contains("gpu") ? Ui.Orange : Ui.Series[(list.Count + 3) % Ui.Series.Length];
            list.Add(new ChartSeries { Key = s.Key, Label = s.Label, Unit = "W", Color = color, Values = s.Values });
        }
        _chart.SetData(list, " W");
    }

    void Show(EnergyDto e)
    {
        _e = e;
        var n = e.Now ?? new(); // o PC manda "now": null enquanto não tem a primeira leitura
        Ui.SetBig(_now, Ui.Num(n.WallW), " W", Ui.Text, 36);
        _nowSub.Text = "na tomada · estimativa" + (n.CpuW is { } c ? $"\nCPU {c:0} W · GPU {Ui.Num(n.GpuW)} W" : "");

        var cost = e.Month.Cost;
        var cents = cost.ToString("0.00", Br);
        int comma = cents.IndexOf(',');
        if (cents != _billText) // só refaz o texto (e o layout) quando o valor muda
        {
            _billText = cents;
            _bill.FormattedText = new FormattedString
            {
                Spans =
                {
                    new Span { Text = "R$ ", FontFamily = Ui.FontMonoBold, FontSize = 22, TextColor = Ui.Teal },
                    new Span { Text = cents[..comma], FontFamily = Ui.FontMonoBold, FontSize = 36, TextColor = Ui.Teal },
                    new Span { Text = cents[comma..], FontFamily = Ui.FontMonoBold, FontSize = 15, TextColor = Ui.Teal },
                }
            };
        }
        if (e.Month.Goal > 0)
        {
            float pct = cost / e.Month.Goal * 100;
            _billSub.Text = $"meta {Money(e.Month.Goal)} · {pct:0}%";
            _goalBar.SetSmooth(Math.Clamp(pct / 100, 0, 1));
            _goalBar.ProgressColor = pct > 100 ? Ui.Danger : pct > 85 ? Ui.Warn : Ui.Teal;
            _goalBar.IsVisible = true;
        }
        else
        {
            _billSub.Text = e.Month.ForecastCost is { } f ? $"previsão {Money(f)}" + (e.Month.ForecastRough ? " (aprox.)" : "") : "sem meta";
            _goalBar.IsVisible = false;
        }

        // Hoje, ontem, 30 dias (as listas só são refeitas quando o conteúdo muda)
        var days = new List<(string Key, string Value, Color? Color)> { ("Hoje", $"{Kwh(e.Today.Kwh)} · {Money(e.Today.Cost)}", null) };
        if (e.Days.Count >= 2)
        {
            var y = e.Days[^2];
            days.Add(("Ontem", $"{Kwh(y.Kwh)} · {Money(y.Cost)}", null));
        }
        days.Add(("Últimos 30 dias", $"{Kwh(e.Last30.Kwh)} · {Money(e.Last30.Cost)}", null));
        ShowSystems(e);
        if (e.Month.ForecastCost is { } fc)
            days.Add(("Previsão do mês", $"{Kwh(e.Month.ForecastKwh ?? 0)} · {Money(fc)}", Ui.Teal));
        if (e.Today.OnHours is { } on)
            days.Add(("PC ligado hoje", Hours(on), null));
        if (e.Today.PeakW is { } pk)
            days.Add(("Pico de hoje", $"{pk:0} W", null));
        if (ListChanged(_days, string.Join("|", days.Select(d => d.Key + "=" + d.Value))))
        {
            _days.Clear();
            foreach (var d in days) _days.Add(KeyValue(d.Key, d.Value, d.Color));
        }
        var kwh = e.Days.Select(d => d.Kwh).ToList();
        if (ListChanged(_bars, string.Join("|", kwh))) _bars.SetData(kwh);

        // Jogos
        var games = e.Games.Take(8).Select(g => (g.Name, Value: $"{g.Hours.ToString("0.#", Br)} h · {Money(g.Cost)}")).ToList();
        if (ListChanged(_games, string.Join("|", games.Select(g => g.Name + "=" + g.Value))))
        {
            _games.Clear();
            foreach (var g in games) _games.Add(KeyValue(g.Name, g.Value, Ui.Orange));
        }
        _gamesSection.IsVisible = _gamesCard.IsVisible = e.Games.Count > 0;
        _aiButton.IsEnabled = !e.AiBusy;
        _aiButton.Text = e.AiBusy ? "A IA ESTÁ PENSANDO…" : "✦  PEDIR DICAS PARA A IA";

        // Ajustes: refeitos só quando algum ajuste ou a tarifa mudam
        if (ListChanged(_prefs, JsonSerializer.Serialize(new { e.Prefs, e.Tariff }, Json.Options))) ShowPrefs(e);

        // Dicas
        string tipsKey = string.Join("|", e.Tips.Select(t => $"{t.Level}:{t.Title}:{t.Detail}")) + "#" + e.AiTips + "#" + e.AiTipsAt + "#" + e.AiError;
        if (!ListChanged(_tips, tipsKey)) return;
        _tips.Clear();
        foreach (var t in e.Tips)
            _tips.Add(new Label
            {
                FontFamily = Ui.FontBody, FontSize = 14, TextColor = Ui.SubText,
                FormattedText = new FormattedString
                {
                    Spans =
                    {
                        new Span { Text = "• " + t.Title, TextColor = t.Level >= 2 ? Ui.Danger : t.Level == 1 ? Ui.Warn : Ui.Text, FontFamily = Ui.FontHudBold },
                        new Span { Text = string.IsNullOrWhiteSpace(t.Detail) ? "" : "\n" + t.Detail },
                    }
                }
            });
        if (e.AiTips is { Length: > 0 } ai)
        {
            _tips.Add(new Label { Text = "✦ IA" + (e.AiTipsAt is { } at ? $" · {at:dd/MM HH:mm}" : ""), FontFamily = Ui.FontHud, FontSize = 13, TextColor = Ui.Teal, Margin = new Thickness(0, 6, 0, 0) });
            _tips.Add(new Label { Text = ai, FontFamily = Ui.FontBody, FontSize = 14, TextColor = Ui.Text });
        }
        if (e.AiError is { Length: > 0 } err)
            _tips.Add(new Label { Text = err, FontFamily = Ui.FontBody, FontSize = 13, TextColor = Ui.Danger });
        if (e.Tips.Count == 0 && e.AiTips == null)
            _tips.Add(Ui.Sub("Sem dicas por enquanto. Elas aparecem depois de alguns dias de medição.", 14));
    }

    void ShowPrefs(EnergyDto e)
    {
        var p = e.Prefs;
        var t = e.Tariff;
        _prefs.Clear();
        _prefs.Add(PrefRow("Estado", p.State is { Length: > 0 } st ? $"{st} · {t.Company ?? ""} ▾".Replace(" ·  ▾", " ▾") : "Tarifa manual ▾", PickStateAsync));
        string flag = p.FlagAuto ? "Automática (ANEEL)" : (t.FlagName ?? p.Flag ?? "Verde");
        _prefs.Add(PrefRow("Bandeira tarifária", flag + " ▾", PickFlagAsync));
        if (t.FlagAuto && t.FlagName is { } fn)
            _prefs.Add(new Label { Text = $"Bandeira deste mês: {fn}" + (t.FlagChecked is { } fc ? $" (consultada {fc:dd/MM HH:mm})" : "") + (t.FlagBusy ? " · consultando…" : ""), FontFamily = Ui.FontBody, FontSize = 12, TextColor = Ui.SubText });
        if (t.FlagError is { Length: > 0 } fe)
            _prefs.Add(new Label { Text = fe, FontFamily = Ui.FontBody, FontSize = 12, TextColor = Ui.Warn });
        bool manual = string.IsNullOrEmpty(p.State);
        _prefs.Add(PrefRow("Tarifa", $"R$ {t.Kwh.ToString("0.00", Br)} / kWh" + (manual ? " ✎" : ""), manual ? () => AskNumberAsync("Tarifa (R$ por kWh)", t.Kwh, 0.1f, 5, v => new { tariffKwh = v }) : null));
        _prefs.Add(PrefRow("Dia da leitura", $"dia {p.BillingDay} ✎", () => AskNumberAsync("Dia da leitura do medidor (1 a 28)", p.BillingDay, 1, 28, v => new { billingDay = (int)v })));
        _prefs.Add(PrefRow("Meta do mês", (p.MonthlyGoal > 0 ? Money(p.MonthlyGoal) : "sem meta") + " ✎", () => AskNumberAsync("Meta do mês em R$ (0 = sem meta)", p.MonthlyGoal, 0, 10000, v => new { monthlyGoal = v })));
        _prefs.Add(PrefRow("Eficiência da fonte", $"{p.PsuEfficiency:0}% ({PsuName(p.PsuEfficiency)}) ✎", () => AskNumberAsync("Eficiência da fonte (%)", p.PsuEfficiency, 50, 99, v => new { psuEfficiency = v })));
        _prefs.Add(PrefRow("Resto do PC", $"{p.RestWatts:0} W ✎", () => AskNumberAsync("Placa-mãe, memória, discos e ventoinhas (W)", p.RestWatts, 0, 500, v => new { restWatts = v })));
        _prefs.Add(PrefRow("Monitor", $"{p.MonitorWatts:0} W ✎", () => AskNumberAsync("Consumo do monitor (W, 0 = não contar)", p.MonitorWatts, 0, 500, v => new { monitorWatts = v })));
    }

    static string PsuName(float eff) => eff switch { >= 92 => "Titanium", >= 90 => "Platinum", >= 87 => "Gold", >= 85 => "Silver", >= 82 => "Bronze", _ => "comum" };

    View PrefRow(string key, string value, Func<Task>? tap)
    {
        var row = KeyValue(key, value, tap != null ? Ui.Text : Ui.SubText);
        row.Padding = new Thickness(0, 9);
        if (tap != null) row.GestureRecognizers.Add(new TapGestureRecognizer { Command = new Command(async () => await tap()) });
        return row;
    }

    async Task AskNumberAsync(string title, float current, float min, float max, Func<float, object> body)
    {
        var txt = await DisplayPromptAsync("Energia", title, "Salvar", "Cancelar", initialValue: current.ToString("0.##", Br), keyboard: Keyboard.Numeric);
        if (txt == null) return;
        if (!float.TryParse(txt.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var v)) return;
        await SaveAsync(body(Math.Clamp(v, min, max)));
    }

    async Task SaveAsync(object body)
    {
        var e = await Call(a => a.PostAsync<EnergyDto>("/api/energy/settings", body));
        if (e != null) Show(e);
    }

    async Task<EnergyStatesDto?> StatesAsync() => _states ??= await Call(a => a.GetAsync<EnergyStatesDto>("/api/energy/states"));

    async Task PickStateAsync()
    {
        var st = await StatesAsync();
        if (st == null) return;
        var options = st.States.Select(s => $"{s.Uf} · {s.Name}" + (s.Company is { } c ? $" ({c})" : "")).Prepend("Digitar a tarifa").ToArray();
        var pick = await DisplayActionSheetAsync("Seu estado (calcula a tarifa com impostos)", "Cancelar", null, options);
        if (pick == null || pick == "Cancelar") return;
        if (pick == "Digitar a tarifa") { await SaveAsync(new { state = "" }); return; }
        await SaveAsync(new { state = pick[..2] });
    }

    async Task PickFlagAsync()
    {
        var st = await StatesAsync();
        var flags = st?.Flags ?? new();
        var options = flags.Select(f => f.Name).Prepend("Automática (ANEEL)").Append("Consultar a ANEEL agora").ToArray();
        var pick = await DisplayActionSheetAsync("Bandeira tarifária", "Cancelar", null, options);
        if (pick == null || pick == "Cancelar") return;
        if (pick == "Consultar a ANEEL agora")
        {
            if (await Call(a => a.PostAsync("/api/energy/flag/check"))) await Ui.Toast("Consultando a bandeira. O resultado aparece em alguns segundos.");
            return;
        }
        if (pick.StartsWith("Automática")) { await SaveAsync(new { flagAuto = true }); return; }
        var f = flags.FirstOrDefault(x => x.Name == pick);
        if (f != null) await SaveAsync(new { flagAuto = false, flag = f.Id });
    }
}
