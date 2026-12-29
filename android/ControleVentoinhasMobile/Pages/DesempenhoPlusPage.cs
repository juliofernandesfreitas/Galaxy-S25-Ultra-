using System.Globalization;
using ControleVentoinhasMobile.Services;
using ControleVentoinhasMobile.Views;

namespace ControleVentoinhasMobile.Pages;

/// <summary>
/// Desempenho Plus: tudo o que o PC manda, na ordem que o usuário quiser. Cada item pode ser oculto e
/// aparecer em cartão ou em texto (modo Editar). A escolha fica no celular.
/// </summary>
public sealed class DesempenhoPlusPage : LivePage
{
    static readonly CultureInfo Br = new("pt-BR");
    const string Key = "dash_plus";

    sealed record Item(string Id, string Name, string Value, string Unit, string Detail, double? Bar, Color Color);

    readonly DashLayout _layout = DashLayout.Parse(Preferences.Default.Get(Key, ""));
    readonly VerticalStackLayout _host = new() { Spacing = 10 };
    readonly Button _edit = Ui.Outline("Editar");
    readonly Dictionary<string, Action<Item>> _update = new();
    ChartCard? _chart;
    DateTime _chartAt;
    bool _editing;

    public DesempenhoPlusPage() : base("Desempenho Plus", "Menu")
    {
        _edit.Margin = new Thickness(0, 4, 0, 10);
        _edit.Clicked += (_, _) =>
        {
            _editing = !_editing;
            _edit.Text = _editing ? "CONCLUIR" : "EDITAR";
            Redraw();
        };
        Body.Add(_edit);
        Body.Add(_host);
    }

    void Redraw()
    {
        if (LiveService.Instance.Status is { } s) Render(s);
    }

    void Change()
    {
        Preferences.Default.Set(Key, _layout.Serialize());
        Redraw();
    }

    protected override void Render(StatusDto s)
    {
        var items = Collect(s).DistinctBy(i => i.Id).ToDictionary(i => i.Id);
        var present = items.Keys.ToList();
        _layout.Sync(present);
        // Só refaz a tela quando muda a lista ou a escolha; a cada leitura, apenas os números
        if (ListChanged(_host, $"{_editing}|{_layout.Serialize()}|{string.Join('|', present)}"))
        {
            _host.Clear();
            _update.Clear();
            _chart = null;
            _chartAt = default;
            var shown = _layout.Items.Where(e => items.ContainsKey(e.Id)).ToList();
            if (_editing) BuildEditor(shown, items, present);
            else BuildPanel(shown.Where(e => !e.Hidden).ToList());
        }
        foreach (var (id, set) in _update) set(items[id]);
        UpdateChart();
    }

    // ---------- Painel ----------

    void BuildPanel(List<DashEntry> entries)
    {
        if (entries.Count == 0)
        {
            _host.Add(Ui.Card(Ui.Sub("Tudo está oculto. Toque em Editar para trazer de volta.")));
            return;
        }
        Grid? cards = null;
        VerticalStackLayout? lines = null;
        int inRow = 0;
        void CloseCards()
        {
            // Cartão sozinho na última linha ocupa a largura toda
            if (cards != null && inRow == 1 && cards.Count > 0) Grid.SetColumnSpan((BindableObject)cards[^1], 2);
            cards = null;
        }

        foreach (var e in entries)
        {
            if (e.Id == "chart")
            {
                CloseCards();
                lines = null;
                _host.Add(_chart = new ChartCard("Últimos 5 minutos", 170));
            }
            else if (e.Card)
            {
                lines = null;
                if (cards == null)
                {
                    cards = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Star) }, ColumnSpacing = 10, RowSpacing = 10 };
                    _host.Add(cards);
                    inRow = 0;
                }
                if (inRow == 0 || inRow == 2)
                {
                    cards.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
                    inRow = 0;
                }
                cards.Add(CardOf(e.Id), inRow, cards.RowDefinitions.Count - 1);
                inRow++;
            }
            else
            {
                CloseCards();
                if (lines == null)
                {
                    lines = new VerticalStackLayout();
                    _host.Add(Ui.Card(lines, 12));
                }
                lines.Add(LineOf(e.Id));
            }
        }
        CloseCards();
    }

    View CardOf(string id)
    {
        var caption = Ui.Caption("", Ui.SubText);
        var value = new Label { LineBreakMode = LineBreakMode.TailTruncation, MaxLines = 1 };
        var bar = Ui.Meter(Ui.Accent);
        bar.Margin = new Thickness(0, 4, 0, 6);
        var detail = Ui.Sub("", 13);
        _update[id] = i =>
        {
            caption.Text = i.Name.ToUpperInvariant();
            caption.TextColor = i.Color;
            Ui.SetBig(value, i.Value, i.Unit, Ui.Text, i.Value.Length > 6 ? 22 : 34);
            bar.IsVisible = i.Bar != null;
            bar.ProgressColor = i.Color;
            bar.SetSmooth(Math.Clamp(i.Bar ?? 0, 0, 1));
            detail.Text = i.Detail;
        };
        return Ui.Card(new VerticalStackLayout { Children = { caption, value, bar, detail } }, 14);
    }

    View LineOf(string id)
    {
        var name = new Label { FontFamily = Ui.FontBody, FontSize = 16, VerticalOptions = LayoutOptions.Center, LineBreakMode = LineBreakMode.TailTruncation, MaxLines = 1 };
        var value = new Label { FontFamily = Ui.FontMono, FontSize = 15, TextColor = Ui.Text, HorizontalTextAlignment = TextAlignment.End, VerticalOptions = LayoutOptions.Center };
        var detail = Ui.Sub("", 12);
        var g = new Grid
        {
            ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto) },
            RowDefinitions = { new(GridLength.Auto), new(GridLength.Auto) },
            ColumnSpacing = 10, Padding = new Thickness(0, 6),
        };
        g.Add(name, 0, 0);
        g.Add(value, 1, 0);
        g.Add(detail, 0, 1);
        Grid.SetColumnSpan(detail, 2);
        _update[id] = i =>
        {
            name.Text = i.Name;
            name.TextColor = i.Color;
            value.Text = $"{i.Value} {i.Unit}".TrimEnd();
            detail.Text = i.Detail;
            detail.IsVisible = i.Detail.Length > 0;
        };
        return g;
    }

    void UpdateChart()
    {
        if (_chart == null || (DateTime.UtcNow - _chartAt).TotalSeconds < 2) return;
        _chartAt = DateTime.UtcNow;
        var h = PerfHistory.Snapshot();
        _chart.Chart.FixedMin = 0;
        _chart.Chart.FixedMax = 100;
        _chart.Chart.LeftLabel = h.Count > 1 ? $"há {Math.Max(1, (int)Math.Round((DateTime.Now - h[0].At).TotalMinutes))} min" : "";
        _chart.SetData(new List<ChartSeries>
        {
            new() { Key = "cpu", Label = "Uso da CPU", Unit = "%", Color = Ui.Cpu, Values = h.Select(x => x.Cpu).ToList() },
            new() { Key = "gpu", Label = "Uso da GPU", Unit = "%", Color = Ui.Gpu, Values = h.Select(x => x.Gpu).ToList() },
            new() { Key = "ram", Label = "RAM", Unit = "%", Color = Ui.Ram, Values = h.Select(x => x.Ram).ToList() },
        }, "%");
    }

    // ---------- Editar ----------

    void BuildEditor(List<DashEntry> entries, Dictionary<string, Item> items, List<string> present)
    {
        var all = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Star) }, ColumnSpacing = 10 };
        all.Add(Small("Tudo em cartões", () => _layout.SetAll(true)), 0, 0);
        all.Add(Small("Tudo em texto", () => _layout.SetAll(false)), 1, 0);
        _host.Add(all);

        foreach (var e in entries)
        {
            var i = items[e.Id];
            var buttons = new Grid
            {
                ColumnDefinitions = { new(GridLength.Star), new(GridLength.Star), new(new GridLength(1.5, GridUnitType.Star)), new(new GridLength(1.5, GridUnitType.Star)) },
                ColumnSpacing = 8,
            };
            buttons.Add(Small("▲", () => _layout.Move(e.Id, -1, present)), 0, 0);
            buttons.Add(Small("▼", () => _layout.Move(e.Id, 1, present)), 1, 0);
            if (e.Id != "chart") buttons.Add(Small(e.Card ? "Cartão" : "Texto", () => e.Card = !e.Card), 2, 0);
            buttons.Add(Small(e.Hidden ? "Mostrar" : "Ocultar", () => e.Hidden = !e.Hidden), 3, 0);
            var title = Ui.Bold(e.Hidden ? i.Name + " (oculto)" : i.Name, 16);
            title.TextColor = e.Hidden ? Ui.SubText : Ui.Text;
            _host.Add(Ui.Card(new VerticalStackLayout { Spacing = 8, Children = { title, buttons } }, 10));
        }
    }

    Button Small(string text, Action action)
    {
        var b = Ui.Outline(text);
        b.FontSize = 13;
        b.Padding = new Thickness(4, 0);
        b.MinimumHeightRequest = 44;
        b.Clicked += (_, _) => { action(); Change(); };
        return b;
    }

    // ---------- Dados ----------

    static IEnumerable<Item> Collect(StatusDto s)
    {
        var p = s.Perf;
        yield return Chip("cpu", "CPU", p?.CpuLoad, s.Temp("virtual:cpu")?.Value, p?.CpuClockMhz, p?.CpuPowerW, Ui.Cpu);
        yield return Chip("gpu", "GPU", p?.GpuLoad, s.Temp("virtual:gpu")?.Value, p?.GpuClockMhz, p?.GpuPowerW, Ui.Gpu);

        float? totalGb = ParseGb(s.Hardware?.Ram);
        yield return new("ram", "RAM", Num(p?.RamLoad), "%",
            p?.RamLoad is { } r && totalGb is { } t ? $"{(r / 100f * t).ToString("0.0", Br)} de {t:0} GB" : s.Hardware?.Ram ?? "",
            p?.RamLoad / 100.0, Ui.Ram);

        float? used = p?.GpuMemUsedMb, total = p?.GpuMemTotalMb;
        yield return new("vram", "VRAM", used is { } u ? Gb(u) : "--", "GB",
            Join(total is { } tt ? $"de {Gb(tt)} GB" : null, p?.GpuMemClockMhz is { } m ? $"memória {m:0} MHz" : null),
            used is { } a && total is { } c && c > 0 ? a / c : null, Ui.Gpu);

        yield return new("fps", "FPS", Num(p?.Fps), "",
            p?.Fps != null ? Join(p.FpsApp, p.FrameTimeMs is { } ft ? $"{ft.ToString("0.0", Br)} ms" : null)
                : s.Os == "linux" ? "No Linux não há FPS" : "Sem jogo aberto",
            null, Ui.Warn);

        yield return new("pcw", "Consumo do PC", Num(p?.PcPowerW), "W", "", null, Ui.Yellow);

        foreach (var x in s.Temps)
            yield return new("temp:" + x.Id, "Temp. " + x.Label, Num(x.Value), "°C", "", x.Value / 100.0, x.Value is null ? Ui.SubText : Ui.Heat(x.Value));

        foreach (var f in s.Fans)
            yield return new("fan:" + f.Id, f.Name, Num(f.Rpm), "RPM",
                Join(f.Applied is { } ap ? $"{ap:0}%" : null, f.Status), f.Applied / 100.0, f.Alert ? Ui.Danger : Ui.Teal);

        foreach (var d in s.Disks)
            yield return new("disk:" + d.Id, d.Name, Num(d.Temp), "°C",
                Join(d.LifePercent is { } life ? $"vida {life:0}%" : null, d.Health, d.Reason), d.LifePercent / 100.0, d.Alert ? Ui.Danger : Ui.Blue);

        yield return new("profile", "Perfil", s.Paused ? "BIOS" : s.ActiveProfile is { Length: > 0 } pr ? pr : "--", "", "", null, Ui.Accent);

        yield return new("uptime", "PC ligado há", s.UptimeSec is { } up ? Elapsed(up) : "--", "", "", null, Ui.Slate);

        yield return new("chart", "Gráfico dos últimos 5 minutos", "", "", "", null, Ui.Accent);
    }

    static Item Chip(string id, string name, float? load, float? temp, float? mhz, float? watts, Color color) =>
        new(id, name, Num(load), "%",
            Join(temp is { } t ? $"{t:0} °C" : null, mhz is { } m ? $"{m.ToString("#,0", Br)} MHz" : null, watts is { } w ? $"{w:0} W" : null),
            load / 100.0, color);

    static string Num(float? v) => v is { } x ? x.ToString("0") : "--";
    static string Gb(float mb) => (mb / 1024f).ToString("0.0", Br);
    static string Join(params string?[] parts) => string.Join(" · ", parts.Where(x => !string.IsNullOrEmpty(x)));
    static string Elapsed(long sec) => sec >= 86400 ? $"{sec / 86400} d {sec % 86400 / 3600} h" : sec >= 3600 ? $"{sec / 3600} h {sec % 3600 / 60} min" : $"{sec / 60} min";

    static float? ParseGb(string? text)
    {
        if (string.IsNullOrEmpty(text)) return null;
        var digits = new string(text.TakeWhile(c => char.IsDigit(c) || c == '.' || c == ',').ToArray()).Replace(',', '.');
        return float.TryParse(digits, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && v > 0 ? v : null;
    }
}
