using ControleVentoinhasMobile.Services;
using ControleVentoinhasMobile.Views;

namespace ControleVentoinhasMobile.Pages;

/// <summary>Mínimas e máximas vistas pelo celular desde que o app abriu.</summary>
public static class SensorStats
{
    public static readonly DateTime Since = DateTime.Now;
    static readonly Dictionary<string, (float Min, float Max)> Data = new();

    public static void Add(string id, float? v)
    {
        if (v is not { } x) return;
        Data[id] = Data.TryGetValue(id, out var o) ? (Math.Min(o.Min, x), Math.Max(o.Max, x)) : (x, x);
    }

    public static float? Max(string id) => Data.TryGetValue(id, out var o) ? o.Max : null;
    public static float? Min(string id) => Data.TryGetValue(id, out var o) ? o.Min : null;
}

/// <summary>Sensores: o mais quente agora, filtro por grupo e todas as leituras com barra e máxima.</summary>
public sealed class SensorsPage : LivePage
{
    readonly Label _hotName = new() { FontFamily = Ui.FontHudBold, FontSize = 19, TextColor = Ui.Text, LineBreakMode = LineBreakMode.TailTruncation };
    readonly Label _hotInfo = Ui.Sub("", 13);
    readonly Label _hotValue = new() { VerticalOptions = LayoutOptions.Center };
    readonly HorizontalStackLayout _chips = new() { Spacing = 0 };
    readonly VerticalStackLayout _groups = new();
    readonly Dictionary<string, Row> _rows = new();
    List<SensorDto> _sensors = new();
    string _filter = "Todos";
    string _layoutKey = "";
    bool _fromStatus;

    public SensorsPage() : base("Sensores")
    {
        var hot = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto) }, ColumnSpacing = 8 };
        hot.Add(new VerticalStackLayout { Spacing = 1, Children = { Ui.Caption("Mais quente agora"), _hotName, _hotInfo } }, 0, 0);
        hot.Add(_hotValue, 1, 0);
        Body.Add(Ui.Card(hot, 14, Ui.Warn));
        Body.Add(new ScrollView { Orientation = ScrollOrientation.Horizontal, HorizontalScrollBarVisibility = ScrollBarVisibility.Never, Content = _chips, Margin = new Thickness(0, 14, 0, 0) });
        Body.Add(_groups);
        Body.Add(Ui.Sub("Cores: verde abaixo de 60 °C, amarelo até 75 °C, vermelho acima. O tracinho na barra marca a máxima. Toque num sensor para ver o gráfico e os ajustes dele.", 12));
    }

    protected override int PollSeconds => 2;

    protected override async Task PollAsync()
    {
        if (_fromStatus) return;
        try
        {
            var r = await Api!.GetAsync<SensorsDto>("/api/sensors");
            _sensors = r.Sensors.Where(x => !x.Hidden).ToList();
            Refresh();
        }
        catch (ApiException ex) when (ex.Status is System.Net.HttpStatusCode.NotFound)
        {
            _fromStatus = true; // servidor antigo: usa as temperaturas do status
            if (LiveService.Instance.Status is { } s) Render(s);
        }
        catch { }
    }

    protected override void Render(StatusDto s)
    {
        if (!_fromStatus) return;
        _sensors = s.Temps.Select(t => new SensorDto
        {
            Id = t.Id, Label = t.Label, Value = t.Value,
            Group = t.Id.Contains("gpu", StringComparison.OrdinalIgnoreCase) ? "Placa de vídeo" : t.Id.Contains("cpu", StringComparison.OrdinalIgnoreCase) ? "Processador" : "Outros",
        }).ToList();
        Refresh();
    }

    static bool IsDisk(SensorDto x) =>
        x.Id.StartsWith("/nvme", StringComparison.OrdinalIgnoreCase) || x.Id.StartsWith("/hdd", StringComparison.OrdinalIgnoreCase) ||
        x.Id.StartsWith("/ssd", StringComparison.OrdinalIgnoreCase) || x.Id.StartsWith("/storage", StringComparison.OrdinalIgnoreCase) ||
        x.Id.StartsWith("/ata", StringComparison.OrdinalIgnoreCase);

    /// <summary>No PC cada disco é um grupo com o nome dele; aqui todos vão para "Armazenamento".</summary>
    static (string Title, Color Color, int Order) GroupInfo(SensorDto x) => IsDisk(x) ? ("Armazenamento", Ui.Blue, 3) : GroupInfo(x.Group);

    static string RowName(SensorDto x)
    {
        if (!IsDisk(x) || string.IsNullOrWhiteSpace(x.Group)) return x.Label;
        if (x.Label.StartsWith("Temperat", StringComparison.OrdinalIgnoreCase) || x.Label == x.Group) return x.Group;
        return x.Label.Contains(x.Group) ? x.Label : $"{x.Group} · {x.Label}";
    }

    static (string Title, Color Color, int Order) GroupInfo(string g)
    {
        string k = g.ToLowerInvariant();
        if (k.Contains("cpu") || k.Contains("process")) return ("Processador", Ui.Accent, 0);
        if (k.Contains("gpu") || k.Contains("vídeo") || k.Contains("video")) return ("Placa de vídeo", Ui.Orange, 1);
        if (k.Contains("placa") || k.Contains("board") || k.Contains("mãe")) return ("Placa-mãe", Ui.Teal, 2);
        if (k.Contains("disco") || k.Contains("armazen") || k.Contains("ssd") || k.Contains("storage")) return ("Armazenamento", Ui.Blue, 3);
        if (k.Contains("mem") || k.Contains("ram") || k.Contains("dimm")) return ("Memória", Ui.Yellow, 4);
        return (string.IsNullOrWhiteSpace(g) ? "Outros" : g, Ui.Slate, 5);
    }

    static string ChipName(string title) => title switch
    {
        "Processador" => "CPU", "Placa de vídeo" => "GPU", "Armazenamento" => "Discos", _ => title
    };

    string? GroupSub(string title, int count)
    {
        var hw = LiveService.Instance.Status?.Hardware;
        return title switch
        {
            "Processador" => hw?.Cpu,
            "Placa de vídeo" => hw?.Gpu,
            "Placa-mãe" => hw?.Board,
            "Armazenamento" => LiveService.Instance.Status?.Disks.Count is > 0 and var n ? (n == 1 ? "1 disco" : $"{n} discos") : null,
            "Memória" => hw?.Ram,
            _ => null
        };
    }

    void Refresh()
    {
        foreach (var x in _sensors) SensorStats.Add(x.Id, x.Value);

        // Mais quente agora
        var hot = _sensors.Where(x => x.Value != null).OrderByDescending(x => x.Value).FirstOrDefault();
        _hotName.Text = hot == null ? "--" : $"{ChipName(GroupInfo(hot).Title)} · {RowName(hot)}";
        _hotInfo.Text = $"{_sensors.Count} sensores · máximas desde {SensorStats.Since:HH:mm}";
        _hotValue.FormattedText = Ui.Big(Ui.Temp(hot?.Value), "°C", Ui.Heat(hot?.Value), 46);

        var groups = _sensors.GroupBy(x => GroupInfo(x).Title).OrderBy(g => GroupInfo(g.First()).Order).ToList();
        string key = _filter + "#" + string.Join("|", groups.Select(g => g.Key + ":" + string.Join(",", g.Select(x => x.Id + "=" + x.Label))));
        if (key != _layoutKey)
        {
            _layoutKey = key;
            BuildChips(groups.Select(g => g.Key).ToList());
            _groups.Clear();
            _rows.Clear();
            foreach (var g in groups)
            {
                if (_filter != "Todos" && _filter != g.Key) continue;
                var (title, color, _) = GroupInfo(g.First());
                _groups.Add(SectionWithSub(title, GroupSub(title, g.Count()), color));
                var list = new VerticalStackLayout { Spacing = 0 };
                int i = 0;
                foreach (var x in g)
                {
                    if (i++ > 0) list.Add(new BoxView { HeightRequest = 1, Color = Ui.Border.WithAlpha(0.6f) });
                    var row = new Row(x);
                    _rows[x.Id] = row;
                    list.Add(row.View);
                }
                _groups.Add(Ui.Card(list, 12, color));
            }
        }
        foreach (var x in _sensors)
            if (_rows.TryGetValue(x.Id, out var r)) r.Update(x);
    }

    static View SectionWithSub(string title, string? sub, Color color)
    {
        var v = (HorizontalStackLayout)Ui.Section(title, color);
        if (!string.IsNullOrWhiteSpace(sub))
            v.Add(new Label { Text = sub, FontFamily = Ui.FontBody, FontSize = 13, TextColor = Ui.SubText, VerticalOptions = LayoutOptions.Center, LineBreakMode = LineBreakMode.TailTruncation });
        return v;
    }

    void BuildChips(List<string> groups)
    {
        _chips.Clear();
        foreach (var g in groups.Prepend("Todos"))
        {
            var b = Ui.Chip(ChipName(g), g == _filter);
            string name = g;
            b.Clicked += (_, _) => { _filter = name; _layoutKey = ""; Refresh(); };
            _chips.Add(b);
        }
    }

    sealed class Row
    {
        public readonly View View;
        readonly Label _name = new() { FontFamily = Ui.FontBody, FontSize = 16, TextColor = Ui.Text, LineBreakMode = LineBreakMode.TailTruncation };
        readonly Label _value = new() { HorizontalTextAlignment = TextAlignment.End, VerticalOptions = LayoutOptions.Center };
        readonly HeatBar _bar = new();
        SensorDto _s;

        public Row(SensorDto s)
        {
            _s = s;
            var g = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto) }, ColumnSpacing = 16, Padding = new Thickness(0, 8) };
            g.Add(new VerticalStackLayout { Spacing = 4, Children = { _name, _bar } }, 0, 0);
            g.Add(_value, 1, 0);
            g.GestureRecognizers.Add(new TapGestureRecognizer
            {
                Command = new Command(async () => await Shell.Current.Navigation.PushAsync(new SensorDetailPage(_s)))
            });
            View = g;
        }

        public void Update(SensorDto s)
        {
            _s = s;
            _name.Text = RowName(s) + (s.AlertActive ? "  ⚠" : "");
            var c = s.AlertActive ? Ui.Danger : Ui.Heat(s.Value);
            _value.FormattedText = Ui.Big(Ui.Temp(s.Value), "°C", s.Value == null ? Ui.SubText : c, 26);
            _bar.Set(s.Value, SensorStats.Max(s.Id), c);
        }
    }
}
