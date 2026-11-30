using System.Globalization;
using ControleVentoinhasMobile.Services;
using ControleVentoinhasMobile.Views;

namespace ControleVentoinhasMobile.Pages;

/// <summary>Discos: saúde (SMART), vida útil, total gravado e temperatura de cada SSD/HD.</summary>
public sealed class DisksPage : LivePage
{
    static readonly CultureInfo Br = new("pt-BR");
    readonly VerticalStackLayout _list = new() { Spacing = 10 };
    readonly Dictionary<string, Label> _temps = new();
    string _key = "";

    public DisksPage() : base("Discos", "Menu")
    {
        Body.Add(Ui.Sub("O PC lê a saúde dos discos (SMART) a cada 5 minutos. Se um disco passar para Atenção ou Crítica, faça backup.", 14));
        Body.Add(new ContentView { HeightRequest = 10 });
        Body.Add(_list);
    }

    protected override void Render(StatusDto s)
    {
        // Os cartões só são refeitos quando muda algo além da temperatura; a temperatura troca no lugar
        // (refazer os cartões a cada grau refazia o layout da tela)
        string key = string.Join("|", s.Disks.Select(d => $"{d.Id}:{d.Health}:{d.LifePercent}:{d.WrittenTb}:{d.Temp != null}:{d.Reason}"));
        if (key != _key)
        {
            _key = key;
            _list.Clear();
            _temps.Clear();
            if (s.Disks.Count == 0)
            {
                _list.Add(Ui.Card(Ui.Sub("O PC ainda não mandou a saúde dos discos (precisa do programa do PC 3.5 ou mais novo, e a primeira leitura leva alguns segundos).")));
                return;
            }
            foreach (var d in s.Disks) _list.Add(Card(d));
        }
        foreach (var d in s.Disks)
            if (d.Temp is { } t && _temps.TryGetValue(d.Id, out var label))
            {
                label.Text = $"{t:0} °C";
                label.TextColor = Ui.Heat(t);
            }
    }

    View Card(DiskDto d)
    {
        var color = d.Health switch { "Crítica" => Ui.Danger, "Atenção" => Ui.Warn, _ => Ui.Good };
        var head = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto) }, ColumnSpacing = 10 };
        head.Add(new Label { Text = d.Name, FontFamily = Ui.FontHudBold, FontSize = 18, TextColor = Ui.Text, MaxLines = 2, LineBreakMode = LineBreakMode.TailTruncation, VerticalOptions = LayoutOptions.Center }, 0, 0);
        head.Add(Badge(string.IsNullOrEmpty(d.Health) ? "?" : d.Health, color), 1, 0);

        var box = new VerticalStackLayout { Spacing = 0, Children = { head } };
        if (d.LifePercent is { } life)
        {
            box.Add(KeyValue("Vida útil", $"{life:0}%", color));
            var bar = Ui.Meter(color);
            bar.Progress = Math.Clamp(life / 100f, 0, 1);
            bar.Margin = new Thickness(0, 0, 0, 6);
            box.Add(bar);
        }
        if (d.WrittenTb is { } tb) box.Add(KeyValue("Total gravado", $"{tb.ToString("0.0", Br)} TB"));
        if (d.Temp is { } t)
        {
            var row = KeyValue("Temperatura", $"{t:0} °C", Ui.Heat(t));
            _temps[d.Id] = (Label)row.Children[1];
            box.Add(row);
        }
        if (!string.IsNullOrEmpty(d.Reason))
            box.Add(new Label { Text = d.Reason, FontFamily = Ui.FontBody, FontSize = 14, TextColor = color, Margin = new Thickness(0, 6, 0, 0) });
        return Ui.Card(box, 14, color);
    }
}
