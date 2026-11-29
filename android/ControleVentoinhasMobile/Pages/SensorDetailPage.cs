using ControleVentoinhasMobile.Services;
using ControleVentoinhasMobile.Views;

namespace ControleVentoinhasMobile.Pages;

/// <summary>Um sensor: agora / mínima / máxima, gráfico (1, 5 ou 30 min) e os ajustes do PC (nome, gráfico, aviso).</summary>
public sealed class SensorDetailPage : LivePage
{
    SensorDto _s;
    readonly Label _now = new(), _min = new(), _max = new();
    readonly ChartCard _chart = new("Histórico", 190);
    readonly Label _chartHint = Ui.Sub("", 13);
    readonly HorizontalStackLayout _ranges = new();
    readonly Entry _name;
    readonly Switch _inChart = new(), _hidden = new(), _alertFull = new(), _alertOn = new();
    readonly Slider _alertTemp = new() { Minimum = 40, Maximum = 120 };
    readonly Label _alertValue = Ui.Bold("", 16);
    int _minutes = 5;

    public SensorDetailPage(SensorDto s) : base(s.Label, "Sensores")
    {
        _s = s;
        var stats = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Star), new(GridLength.Star) }, ColumnSpacing = 8 };
        stats.Add(Ui.Card(new VerticalStackLayout { Children = { Ui.Caption("Agora"), _now } }, 12, Ui.Accent), 0, 0);
        stats.Add(Ui.Card(new VerticalStackLayout { Children = { Ui.Caption("Mínima"), _min } }, 12, Ui.Teal), 1, 0);
        stats.Add(Ui.Card(new VerticalStackLayout { Children = { Ui.Caption("Máxima"), _max } }, 12, Ui.Danger), 2, 0);
        Body.Add(new Label { Text = s.DefaultLabel ?? s.Group, FontFamily = Ui.FontBody, FontSize = 13, TextColor = Ui.SubText, Margin = new Thickness(0, 0, 0, 10) });
        Body.Add(stats);

        foreach (int m in new[] { 1, 5, 30 })
        {
            var b = Ui.Chip($"{m} min", m == _minutes);
            int mm = m;
            b.Clicked += async (_, _) => { _minutes = mm; UpdateRangeChips(); await PollOnceAsync(); };
            _ranges.Add(b);
        }
        Body.Add(new ContentView { Content = _ranges, Margin = new Thickness(0, 14, 0, 0) });
        Body.Add(_chart);
        Body.Add(_chartHint);

        // Ajustes (os mesmos do PC)
        _name = new Entry { Text = s.Label, Placeholder = s.DefaultLabel ?? "Nome automático", FontFamily = Ui.FontBody, TextColor = Ui.Text, PlaceholderColor = Ui.SubText, BackgroundColor = Ui.Surface2 };
        // Mesmas cores do PC: "No gráfico" amarelo e "Avisar acima de" verde (bandeira do Brasil)
        _inChart.OnColor = Color.FromArgb("#FEDD00");
        _alertOn.OnColor = Color.FromArgb("#009739");
        _inChart.IsToggled = s.InChart;
        _hidden.IsToggled = s.Hidden;
        _alertFull.IsToggled = s.AlertFull;
        _alertOn.IsToggled = s.AlertTemp != null;
        _alertTemp.Value = s.AlertTemp ?? 90;
        _alertValue.Text = $"{_alertTemp.Value:0} °C";
        _alertTemp.ValueChanged += (_, e) => _alertValue.Text = $"{e.NewValue:0} °C";
        _alertOn.Toggled += (_, e) => _alertTemp.IsEnabled = e.Value;
        _alertTemp.IsEnabled = _alertOn.IsToggled;
        var alertRow = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto) }, ColumnSpacing = 10 };
        alertRow.Add(_alertTemp, 0, 0);
        alertRow.Add(_alertValue, 1, 0);

        var save = new Button { Text = "SALVAR NO PC", FontFamily = Ui.FontHudBold, CharacterSpacing = 2, BackgroundColor = Ui.Accent, TextColor = Ui.OnAccent, CornerRadius = 4, HeightRequest = 50, Margin = new Thickness(0, 12, 0, 0) };
        save.Clicked += async (_, _) => await SaveAsync();

        Body.Add(Ui.Section("Ajustes do sensor", Ui.Teal));
        Body.Add(Ui.Card(new VerticalStackLayout
        {
            Spacing = 4,
            Children =
            {
                Ui.Caption("Nome"), _name,
                SwitchRow("Mostrar no gráfico", "Guarda histórico e aparece em Gráficos", _inChart),
                SwitchRow("Avisar acima de", "Notificação no PC quando passar do limite", _alertOn),
                alertRow,
                SwitchRow("Ventoinhas a 100% no aviso", "Todas no máximo enquanto o aviso estiver ativo", _alertFull),
                SwitchRow("Esconder este sensor", "Some das listas (o PC continua lendo)", _hidden),
                save,
            }
        }, 14, Ui.Teal));
        Update(s);
    }

    void UpdateRangeChips()
    {
        int i = 0;
        foreach (var m in new[] { 1, 5, 30 }) Ui.StyleChip((Button)_ranges[i++], m == _minutes);
    }

    static View SwitchRow(string title, string hint, Switch sw)
    {
        var g = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto) }, Margin = new Thickness(0, 8, 0, 0) };
        g.Add(new VerticalStackLayout { Children = { Ui.Bold(title, 16), Ui.Sub(hint, 13) } }, 0, 0);
        sw.OnColor ??= Ui.Accent;
        sw.ThumbColor = Ui.Text;
        sw.VerticalOptions = LayoutOptions.Center;
        g.Add(sw, 1, 0);
        return g;
    }

    void Update(SensorDto s)
    {
        _s = s;
        SensorStats.Add(s.Id, s.Value);
        _now.FormattedText = Ui.Big(Ui.Temp(s.Value), "°C", Ui.Heat(s.Value), 30);
        var mn = SensorStats.Min(s.Id);
        var mx = SensorStats.Max(s.Id);
        _min.FormattedText = Ui.Big(Ui.Temp(mn), "°C", Ui.Teal, 30);
        _max.FormattedText = Ui.Big(Ui.Temp(mx), "°C", Ui.Heat(mx), 30);
    }

    protected override int PollSeconds => 3;

    protected override async Task PollAsync()
    {
        var all = await Call(a => a.GetAsync<SensorsDto>("/api/sensors"), quiet: true);
        if (all?.Sensors.FirstOrDefault(x => x.Id == _s.Id) is { } s) Update(s);

        var h = await Call(a => a.GetAsync<HistoryDto>($"/api/history?minutes={_minutes}&points={Math.Min(600, _minutes * 60)}"), quiet: true);
        if (h == null) return;
        var series = h.Series.FirstOrDefault(x => x.Key == _s.Id || x.Key == "t:" + _s.Id || x.Key.EndsWith(":" + _s.Id));
        _chart.Chart.LeftLabel = $"-{_minutes} min";
        _chart.Chart.Threshold = _s.AlertTemp;
        _chart.Chart.Fill = true;
        _chart.Chart.AxisSuffix = "°";
        if (series == null)
        {
            _chart.SetData(new(), "°C");
            _chartHint.Text = "Este sensor não está no gráfico do PC. Ligue \"Mostrar no gráfico\" abaixo para guardar o histórico dele.";
            return;
        }
        _chartHint.Text = "";
        _chart.SetData(new List<ChartSeries> { new() { Key = series.Key, Label = _s.Label, Unit = "°C", Color = Ui.Accent, Values = series.Values } }, "°C");
    }

    async Task SaveAsync()
    {
        string? name = string.IsNullOrWhiteSpace(_name.Text) || _name.Text == _s.DefaultLabel ? "" : _name.Text.Trim();
        var body = new Dictionary<string, object?>
        {
            ["name"] = name,
            ["inChart"] = _inChart.IsToggled,
            ["alertTemp"] = _alertOn.IsToggled ? MathF.Round((float)_alertTemp.Value) : null,
            ["alertFull"] = _alertFull.IsToggled,
            ["hidden"] = _hidden.IsToggled,
        };
        var r = await Call(a => a.PostAsync<SensorsDto>("/api/sensors/" + ApiClient.Id(_s.Id), body));
        if (r == null) return;
        if (r.Sensors.FirstOrDefault(x => x.Id == _s.Id) is { } s) { Update(s); Title = s.Label; }
        await Ui.Toast("Ajustes do sensor salvos no PC.");
    }
}
