using ControleVentoinhasMobile.Services;
using ControleVentoinhasMobile.Views;

namespace ControleVentoinhasMobile.Pages;

/// <summary>Gráficos ao vivo (as mesmas séries do PC): temperaturas, rotação e energia. Arraste o dedo para ler um instante.</summary>
public sealed class ChartsPage : LivePage
{
    // Deitado: gráficos sem cabeçalho nem barras do Android
    protected override bool ImmersiveLandscape => true;

    static readonly int[] Ranges = { 1, 5, 30, 60 };
    readonly HorizontalStackLayout _ranges = new();
    readonly VerticalStackLayout _cards = new();
    readonly Dictionary<string, ChartCard> _byGroup = new();
    int _minutes = 5, _tick;

    public ChartsPage() : base("Gráficos", "Mais")
    {
        foreach (var m in Ranges)
        {
            var b = Ui.Chip(m == 60 ? "1 h" : $"{m} min", m == _minutes);
            int mm = m;
            b.Clicked += async (_, _) =>
            {
                _minutes = mm;
                int i = 0;
                foreach (var r in Ranges) Ui.StyleChip((Button)_ranges[i++], r == _minutes);
                await PollOnceAsync();
            };
            _ranges.Add(b);
        }
        Body.Add(_ranges);
        Body.Add(_cards);
        Body.Add(Ui.Sub("Arraste o dedo no gráfico para ver os valores daquele instante. Toque no nome de uma linha para esconder ou mostrar. Os sensores que entram aqui são os marcados \"Mostrar no gráfico\" (aba Sensores).", 12));
    }

    protected override int PollSeconds => 2;

    protected override async Task PollAsync()
    {
        if (_minutes >= 30 && _tick++ % 3 != 0 && _byGroup.Count > 0) return; // períodos longos: a cada 6 s
        int points = Math.Clamp(_minutes * 60, 60, 300);
        var h = await Call(a => a.GetAsync<HistoryDto>($"/api/history?minutes={_minutes}&points={points}"), quiet: true);
        if (h == null) return;
        Show(h);
    }

    static (string Title, string Unit, int Order) GroupInfo(string g, string unit) => g switch
    {
        "temp" => ("Temperaturas", "°", 0),
        "rpm" => ("Rotação das ventoinhas", "", 1),
        "power" => ("Energia", "", 2),
        _ => (string.IsNullOrEmpty(g) ? unit : g, "", 3)
    };

    void Show(HistoryDto h)
    {
        var groups = h.Series.GroupBy(s => string.IsNullOrEmpty(s.Group) ? s.Unit : s.Group)
            .OrderBy(g => GroupInfo(g.Key, g.First().Unit).Order).ToList();
        string key = string.Join("|", groups.Select(g => g.Key));
        if (key != string.Join("|", _byGroup.Keys))
        {
            _cards.Clear();
            _byGroup.Clear();
            foreach (var g in groups)
            {
                var card = new ChartCard(GroupInfo(g.Key, g.First().Unit).Title, 210);
                card.Margin = new Thickness(0, 10, 0, 0);
                card.Chart.MarkTapped += async id =>
                {
                    var ev = await Call(a => a.GetAsync<ControleVentoinhas.TimelineEvent>($"/api/timeline/{id}"));
                    if (ev != null) await Shell.Current.Navigation.PushAsync(new TimelineDetailPage(ev));
                };
                _byGroup[g.Key] = card;
                _cards.Add(card);
            }
            if (groups.Count == 0)
                _cards.Add(Ui.Card(Ui.Sub("Nenhuma série no gráfico do PC. Marque sensores em Sensores → toque no sensor → Mostrar no gráfico.")));
        }
        foreach (var g in groups)
        {
            var card = _byGroup[g.Key];
            var (_, suffix, _) = GroupInfo(g.Key, g.First().Unit);
            card.Chart.AxisSuffix = suffix;
            card.Chart.LeftLabel = _minutes == 60 ? "-1 h" : $"-{_minutes} min";
            card.Chart.FixedMin = g.Key is "rpm" or "power" ? 0 : null;
            card.Chart.Marks = h.Events;
            int i = 0;
            var list = g.Select(s => new ChartSeries
            {
                Key = s.Key, Label = s.Label, Unit = s.Unit, Values = s.Values,
                Color = SeriesColor(s, i++),
            }).ToList();
            string unit = g.First().Unit;
            card.SetData(list, unit == "°C" ? "°" : " " + unit);
        }
    }

    static Color SeriesColor(SeriesDto s, int i)
    {
        string k = s.Key.ToLowerInvariant() + " " + s.Label.ToLowerInvariant();
        if (k.Contains("wall") || k.Contains("tomada")) return Ui.Yellow;
        if (s.Key == "cpu" || k.StartsWith("pw:cpu")) return Ui.Accent;
        if (s.Key == "gpu" || k.StartsWith("pw:gpu")) return Ui.Orange;
        return Ui.Series[(i + 2) % Ui.Series.Length];
    }
}
