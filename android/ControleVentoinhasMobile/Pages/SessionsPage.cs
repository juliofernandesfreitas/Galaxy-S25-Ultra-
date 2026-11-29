using System.Globalization;
using ControleVentoinhasMobile.Services;
using ControleVentoinhasMobile.Views;

namespace ControleVentoinhasMobile.Pages;

/// <summary>Sessões (datalog): gravação em andamento, lista das gravadas e o detalhe de cada uma.</summary>
public sealed class SessionsPage : LivePage
{
    readonly Label _recTitle = new() { FontFamily = Ui.FontHudBold, FontSize = 19, TextColor = Ui.Text, LineBreakMode = LineBreakMode.TailTruncation };
    readonly Label _recCaption = Ui.Caption("Gravando", Ui.Danger);
    readonly Button _recButton = Ui.Outline("Parar");
    readonly Label _auto = Ui.Sub("", 12);
    readonly VerticalStackLayout _list = new() { Spacing = 10 };
    SessionsDto? _data;
    string _listKey = "";

    public SessionsPage() : base("Sessões", "Mais")
    {
        var rec = new Grid { ColumnDefinitions = { new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto) }, ColumnSpacing = 12 };
        rec.Add(new Microsoft.Maui.Controls.Shapes.Ellipse { WidthRequest = 16, HeightRequest = 16, Fill = Ui.Danger, VerticalOptions = LayoutOptions.Center }, 0, 0);
        rec.Add(new VerticalStackLayout { VerticalOptions = LayoutOptions.Center, Children = { _recCaption, _recTitle } }, 1, 0);
        _recButton.MinimumHeightRequest = 46;
        _recButton.Padding = new Thickness(18, 0);
        _recButton.Clicked += async (_, _) => await ToggleRecordAsync();
        rec.Add(_recButton, 2, 0);
        Body.Add(Ui.Card(rec, 14, Ui.Danger));
        Body.Add(_auto);
        Body.Add(Ui.Section("Sessões gravadas", Ui.Good));
        Body.Add(_list);
    }

    protected override int PollSeconds => 4;

    protected override async Task PollAsync()
    {
        var d = await Call(a => a.GetAsync<SessionsDto>("/api/sessions"), quiet: true);
        if (d != null) Show(d);
    }

    protected override void Render(StatusDto s)
    {
        if (s.Recording is { } r) ShowRecording(r);
    }

    void ShowRecording(RecordingDto? r)
    {
        if (r != null)
        {
            _recCaption.Text = "GRAVANDO";
            _recCaption.TextColor = Ui.Danger;
            _recTitle.Text = $"{r.Name} · {TimeSpan.FromSeconds(r.Seconds):hh\\:mm\\:ss}";
            _recButton.Text = "PARAR";
        }
        else
        {
            _recCaption.Text = "PARADO";
            _recCaption.TextColor = Ui.SubText;
            _recTitle.Text = "Nenhuma gravação agora";
            _recButton.Text = "GRAVAR";
        }
    }

    void Show(SessionsDto d)
    {
        _data = d;
        ShowRecording(LiveService.Instance.Status?.Recording ?? d.Recording);
        _auto.Text = d.AutoRecord ? "Gravação automática ligada no PC: começa sozinha quando um jogo abre." : "Gravação automática desligada no PC.";
        string key = string.Join("|", d.Sessions.Select(s => s.Id + s.Level + s.Seconds));
        if (key == _listKey) return;
        _listKey = key;
        _list.Clear();
        foreach (var s in d.Sessions) _list.Add(Item(s));
        if (d.Sessions.Count == 0) _list.Add(Ui.Card(Ui.Sub("Nenhuma sessão gravada ainda. Toque em Gravar ou abra um jogo com a gravação automática ligada.")));
    }

    public static string When(DateTime start)
    {
        var day = start.Date == DateTime.Today ? "hoje" : start.Date == DateTime.Today.AddDays(-1) ? "ontem" :
            (DateTime.Today - start.Date).TotalDays < 7 ? start.ToString("ddd", EnergyPage.Br) : start.ToString("dd/MM", EnergyPage.Br);
        return $"{day} {start:HH:mm}";
    }

    public static Color LevelColor(int level) => level >= 2 ? Ui.Danger : level == 1 ? Ui.Warn : Ui.Good;

    View Item(SessionDto s)
    {
        string stats = string.Join(" · ", s.Stats.Where(x => x.Max != null).Take(3).Select(x => $"{x.Label} máx {x.Max:0}{(x.Unit == "°C" ? "°" : " " + x.Unit)}"));
        var g = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto) } };
        g.Add(new VerticalStackLayout
        {
            Spacing = 2,
            Children =
            {
                new Label { Text = s.Name, FontFamily = Ui.FontHudBold, FontSize = 19, TextColor = Ui.Text, LineBreakMode = LineBreakMode.TailTruncation },
                Ui.Sub($"{When(s.Start)} · {s.Duration}" + (s.Problems > 0 ? $" · {s.Problems} aviso(s)" : ""), 14),
                new Label { Text = stats, FontFamily = Ui.FontMono, FontSize = 13, TextColor = LevelColor(s.Level), IsVisible = stats.Length > 0 },
            }
        }, 0, 0);
        g.Add(new Label { Text = "›", FontSize = 26, TextColor = Ui.SubText, VerticalOptions = LayoutOptions.Center }, 1, 0);
        var card = Ui.Card(g, 14);
        card.GestureRecognizers.Add(new TapGestureRecognizer { Command = new Command(async () => await Navigation.PushAsync(new SessionDetailPage(s))) });
        return card;
    }

    async Task ToggleRecordAsync()
    {
        bool on = (LiveService.Instance.Status?.Recording ?? _data?.Recording) == null;
        var d = await Call(a => a.PostAsync<SessionsDto>("/api/sessions/record", new { on }));
        if (d != null) { Show(d); ShowRecording(d.Recording); _ = LiveService.Instance.RefreshAsync(); }
    }
}

/// <summary>Uma sessão: gráfico do datalog, números, achados, IA, PDF/CSV e apagar.</summary>
public sealed class SessionDetailPage : LivePage
{
    SessionDto _s;
    readonly ChartCard _chart = new("Temperaturas", 200);
    readonly VerticalStackLayout _stats = new();
    readonly VerticalStackLayout _findings = new() { Spacing = 4 };
    readonly Label _ai = new() { FontFamily = Ui.FontBody, FontSize = 14, TextColor = Ui.Text };
    readonly Button _analyze;
    bool _chartLoaded;

    public SessionDetailPage(SessionDto s) : base(s.Name, "Sessões")
    {
        _s = s;
        Body.Add(Ui.Sub($"{SessionsPage.When(s.Start)} · {s.Duration}" + (s.Profile is { } p ? $" · perfil {p}" : ""), 14));
        Body.Add(new ContentView { Margin = new Thickness(0, 10, 0, 0), Content = _chart });
        Body.Add(Ui.Section("Resumo", SessionsPage.LevelColor(s.Level)));
        Body.Add(Ui.Card(new VerticalStackLayout { Children = { _stats, _findings } }, 14, SessionsPage.LevelColor(s.Level)));

        var pdf = Ui.Outline("PDF");
        var csv = Ui.Outline("CSV");
        _analyze = new Button { Text = "✦  ANALISAR", FontFamily = Ui.FontHudBold, CharacterSpacing = 2, CornerRadius = 4, HeightRequest = 50, BackgroundColor = Ui.Accent, TextColor = Ui.OnAccent };
        var row = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Star), new(GridLength.Star) }, ColumnSpacing = 8, Margin = new Thickness(0, 12, 0, 0) };
        row.Add(pdf, 0, 0);
        row.Add(csv, 1, 0);
        row.Add(_analyze, 2, 0);
        Body.Add(row);
        Body.Add(Ui.Section("Análise da IA", Ui.Teal));
        Body.Add(Ui.Card(_ai, 14, Ui.Teal));
        var del = Ui.Outline("Apagar esta sessão");
        del.TextColor = Ui.Danger;
        del.Margin = new Thickness(0, 16, 0, 0);
        Body.Add(del);

        pdf.Clicked += async (_, _) => await ShareAsync("pdf", "application/pdf");
        csv.Clicked += async (_, _) => await ShareAsync("csv", "text/csv");
        _analyze.Clicked += async (_, _) =>
        {
            if (await Call(a => a.PostAsync($"/api/sessions/{ApiClient.Id(_s.Id)}/ai")))
            { _analyze.IsEnabled = false; _analyze.Text = "PENSANDO…"; }
        };
        del.Clicked += async (_, _) =>
        {
            if (!await DisplayAlertAsync("Apagar sessão?", $"{_s.Name} ({SessionsPage.When(_s.Start)}) e o datalog dela serão apagados do PC.", "Apagar", "Cancelar")) return;
            if (await Call(a => a.DeleteAsync($"/api/sessions/{ApiClient.Id(_s.Id)}"))) await Navigation.PopAsync();
        };
        Show(s);
    }

    void Show(SessionDto s)
    {
        _s = s;
        _stats.Clear();
        foreach (var x in s.Stats)
            _stats.Add(KeyValue(x.Label, $"méd {Ui.Num(x.Avg)} · máx {Ui.Num(x.Max)} {x.Unit}"));
        if (s.EnergyWh is { } wh)
            _stats.Add(KeyValue("Energia", $"{wh / 1000f:0.00} kWh" + (s.Cost is { } c ? $" · {EnergyPage.Money(c)}" : ""), Ui.Yellow));
        if (s.AvgW is { } aw) _stats.Add(KeyValue("Consumo", $"méd {aw:0} W · pico {Ui.Num(s.PeakW)} W", Ui.Yellow));
        _findings.Clear();
        foreach (var f in s.Findings)
            _findings.Add(new Label
            {
                FontFamily = Ui.FontBody, FontSize = 14, TextColor = Ui.SubText, Margin = new Thickness(0, 4, 0, 0),
                FormattedText = new FormattedString
                {
                    Spans =
                    {
                        new Span { Text = "• " + f.Title, TextColor = SessionsPage.LevelColor(f.Level), FontFamily = Ui.FontHudBold },
                        new Span { Text = string.IsNullOrWhiteSpace(f.Detail) ? "" : "\n" + f.Detail },
                    }
                }
            });
        _ai.Text = s.AiError is { Length: > 0 } e ? e : s.AiText ?? (s.AiBusy ? "A IA está analisando…" : "Toque em Analisar para a IA comentar esta sessão.");
        _ai.TextColor = s.AiError != null ? Ui.Danger : s.AiText != null ? Ui.Text : Ui.SubText;
        _analyze.IsEnabled = !s.AiBusy;
        _analyze.Text = s.AiBusy ? "PENSANDO…" : "✦  ANALISAR";
    }

    protected override int PollSeconds => 4;

    protected override async Task PollAsync()
    {
        if (!_chartLoaded) { _chartLoaded = true; await LoadChartAsync(); }
        if (!_s.AiBusy && !_analyze.Text.StartsWith("PENS")) return;
        var d = await Call(a => a.GetAsync<SessionsDto>("/api/sessions"), quiet: true);
        if (d?.Sessions.FirstOrDefault(x => x.Id == _s.Id) is { } s) Show(s);
    }

    async Task LoadChartAsync()
    {
        if (Api == null) return;
        try
        {
            var bytes = await Api.GetBytesAsync($"/api/sessions/{ApiClient.Id(_s.Id)}/csv");
            var (labels, series) = ParseCsv(System.Text.Encoding.UTF8.GetString(bytes));
            if (series.Count == 0) { _chart.IsVisible = false; return; }
            _chart.Chart.LeftLabel = labels.FirstOrDefault() ?? "";
            _chart.Chart.RightLabel = labels.LastOrDefault() ?? "";
            _chart.Chart.AxisSuffix = "°";
            _chart.SetData(series, "°");
        }
        catch { _chart.IsVisible = false; }
    }

    /// <summary>CSV do datalog (separador ";", vírgula decimal): pega as colunas de temperatura.</summary>
    static (List<string> Times, List<ChartSeries> Series) ParseCsv(string csv)
    {
        var lines = csv.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (lines.Length < 3) return (new(), new());
        var head = lines[0].Split(';');
        var cols = new List<int>();
        for (int i = 1; i < head.Length; i++)
        {
            string h = head[i].ToLowerInvariant();
            if (h.Contains("°c") || h.Contains("temp")) cols.Add(i);
        }
        // CPU e GPU primeiro
        cols = cols.OrderBy(i => head[i].Contains("CPU", StringComparison.OrdinalIgnoreCase) ? 0 : head[i].Contains("GPU", StringComparison.OrdinalIgnoreCase) ? 1 : 2).Take(4).ToList();
        int rows = lines.Length - 1;
        int step = Math.Max(1, rows / 300);
        var times = new List<string>();
        var values = cols.ToDictionary(c => c, _ => new List<float?>());
        for (int r = 1; r < lines.Length; r += step)
        {
            var parts = lines[r].Split(';');
            string t = parts[0];
            if (DateTime.TryParse(t, EnergyPage.Br, DateTimeStyles.None, out var dt)) t = dt.ToString("HH:mm");
            times.Add(t);
            foreach (var c in cols)
                values[c].Add(c < parts.Length && float.TryParse(parts[c].Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null);
        }
        int k = 0;
        var series = cols.Select(c => new ChartSeries
        {
            Key = head[c], Label = head[c].Replace("(°C)", "").Replace("°C", "").Trim(), Unit = "°C", Values = values[c],
            Color = head[c].Contains("CPU", StringComparison.OrdinalIgnoreCase) ? Ui.Accent : head[c].Contains("GPU", StringComparison.OrdinalIgnoreCase) ? Ui.Orange : Ui.Series[(k++ + 2) % Ui.Series.Length],
        }).ToList();
        return (times, series);
    }

    async Task ShareAsync(string kind, string mime)
    {
        if (Api == null) return;
        try
        {
            var bytes = await Api.GetBytesAsync($"/api/sessions/{ApiClient.Id(_s.Id)}/{kind}");
            string safe = string.Concat(_s.Id.Select(ch => Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch));
            string path = Path.Combine(FileSystem.CacheDirectory, $"{safe}.{kind}");
            await File.WriteAllBytesAsync(path, bytes);
            await Share.Default.RequestAsync(new ShareFileRequest { Title = _s.Name, File = new ShareFile(path, mime) });
        }
        catch (Exception ex) { await Ui.Toast(Friendly(ex)); }
    }
}
