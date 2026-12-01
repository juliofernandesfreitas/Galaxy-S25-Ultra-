using System.Globalization;
using System.Net;
using Microsoft.Maui.Controls.Shapes;
using ControleVentoinhasMobile.Services;
using ControleVentoinhasMobile.Views;

namespace ControleVentoinhasMobile.Pages;

/// <summary>
/// Gerenciador de processos: o que está pesando no PC (CPU, memória, disco), agrupado por programa,
/// e fechar um programa de longe. Sempre pede confirmação; "Fechar" é como clicar no X (o programa
/// pode perguntar se quer salvar), "Forçar" encerra na hora.
/// </summary>
public sealed class ProcessesPage : LivePage
{
    static readonly CultureInfo Br = new("pt-BR");
    // Cores das iniciais (sem rosa e sem roxo)
    static readonly Color[] Avatars = { Ui.Accent, Ui.Teal, Ui.Orange, Ui.Yellow, Ui.Good, Ui.Blue, Ui.Warn, Color.FromArgb("#84CC16") };

    readonly Label _cpu = new(), _ram = new(), _count = Ui.Sub("", 13);
    readonly ProgressBar _cpuBar = Ui.Meter(Ui.Cpu), _ramBar = Ui.Meter(Ui.Ram);
    readonly Dictionary<string, Button> _sortChips = new();
    readonly VerticalStackLayout _apps = new() { Spacing = 8 }, _back = new() { Spacing = 8 }, _sys = new() { Spacing = 8 };
    readonly View _appsHead, _backHead, _sysHead;
    readonly Button _showSys = Ui.Outline("Mostrar os do sistema");
    readonly Dictionary<string, Row> _rows = new();
    ProcessesDto? _data;
    string _sort = "cpu", _order = "";
    bool _sysOpen, _oldServer, _busy;

    sealed record Row(View View, Label Name, Label Sub, Label Cpu, Label Ram, BoxView Bar);

    public ProcessesPage() : base("Processos", "Menu")
    {
        var cpuBox = new VerticalStackLayout { Spacing = 4, Children = { Ui.Caption("CPU", Ui.Cpu), _cpu, _cpuBar } };
        var ramBox = new VerticalStackLayout { Spacing = 4, Children = { Ui.Caption("Memória", Ui.Ram), _ram, _ramBar } };
        var top = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Star) }, ColumnSpacing = 16 };
        top.Add(cpuBox, 0, 0);
        top.Add(ramBox, 1, 0);
        Body.Add(Ui.Card(new VerticalStackLayout { Spacing = 8, Children = { top, _count } }, 14, Ui.Cpu));

        var sorts = new HorizontalStackLayout { Spacing = 8, Margin = new Thickness(0, 14, 0, 2) };
        foreach (var (key, text) in new[] { ("cpu", "CPU"), ("ram", "Memória"), ("disk", "Disco") })
        {
            var chip = Ui.Chip(text, key == _sort);
            chip.Clicked += (_, _) => SetSort(key);
            _sortChips[key] = chip;
            sorts.Add(chip);
        }
        Body.Add(sorts);

        _appsHead = Ui.Section("Programas abertos", Ui.Accent);
        _backHead = Ui.Section("Em segundo plano", Ui.Teal);
        _sysHead = Ui.Section("Do sistema (não dá para fechar)", Ui.Slate);
        Body.Add(_appsHead); Body.Add(_apps);
        Body.Add(_backHead); Body.Add(_back);
        _showSys.Margin = new Thickness(0, 16, 0, 0);
        _showSys.Clicked += (_, _) => { _sysOpen = !_sysOpen; _order = ""; if (_data != null) Show(_data); };
        Body.Add(_showSys);
        Body.Add(_sysHead); Body.Add(_sys);
        Body.Add(new ContentView { HeightRequest = 8 });
        Body.Add(Ui.Sub("Toque num programa para fechar. O celular sempre pede confirmação antes. As partes do Windows/Linux e a própria Central não podem ser fechadas por aqui.", 13));
        _sysHead.IsVisible = _sys.IsVisible = false;
    }

    protected override int PollSeconds => 2;

    protected override async Task PollAsync()
    {
        if (_oldServer || _busy || Api is not { } api) return;
        try
        {
            var d = await api.GetAsync<ProcessesDto>("/api/processes");
            SetNotice(null);
            Show(d);
        }
        catch (ApiException e) when (e.Status is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed)
        {
            _oldServer = true;
            SetNotice("Para ver os processos pelo celular, atualize o programa do PC (Central do PC 3.12.0 ou mais nova).");
        }
        catch (ApiException e) when (e.Unauthorized) { }
        catch (Exception e) { SetNotice(Friendly(e)); }
    }

    protected override void Render(StatusDto s) { }

    void SetSort(string key)
    {
        _sort = key;
        foreach (var (k, b) in _sortChips) Ui.StyleChip(b, k == key);
        _order = "";
        if (_data != null) Show(_data);
    }

    static float Value(ProcessGroupDto g, string sort) => sort switch { "ram" => g.RamMb, "disk" => g.DiskKBps, _ => g.Cpu };

    void Show(ProcessesDto d)
    {
        _data = d;
        Ui.SetBig(_cpu, $"{d.Cpu:0}", "%", Ui.LoadColor(d.Cpu), 30);
        _cpuBar.Progress = Math.Clamp(d.Cpu / 100f, 0, 1);
        float ramPct = d.RamPercent ?? (d.RamTotalMb is > 0 ? 100f * d.RamUsedMb / d.RamTotalMb.Value : 0);
        string ramText = d.RamTotalMb is > 0
            ? $"{(ramPct / 100f * d.RamTotalMb.Value / 1024f).ToString("0.0", Br)}/{d.RamTotalMb.Value / 1024}"
            : (d.RamUsedMb / 1024f).ToString("0.0", Br);
        Ui.SetBig(_ram, ramText, "GB", Ui.LoadColor(ramPct), 30);
        _ramBar.Progress = Math.Clamp(ramPct / 100f, 0, 1);
        _count.Text = $"{d.Count} processos · {d.Cores} threads · {(d.Os == "Linux" ? "Linux" : "Windows")}";

        var groups = d.Groups.OrderByDescending(g => Value(g, _sort)).ThenByDescending(g => g.RamMb).ToList();
        var apps = groups.Where(g => g.Kind == "app").Take(40).ToList();
        var back = groups.Where(g => g.Kind == "background").Take(40).ToList();
        var sys = _sysOpen ? groups.Where(g => g.Kind == "system").Take(40).ToList() : new();
        float max = Math.Max(1, groups.Count == 0 ? 1 : groups.Max(g => Value(g, _sort)));

        // Só refaz a lista quando a ordem muda; os números trocam no lugar
        string order = string.Join("|", apps.Select(g => g.Key)) + "#" + string.Join("|", back.Select(g => g.Key)) + "#" + string.Join("|", sys.Select(g => g.Key));
        if (order != _order)
        {
            _order = order;
            Fill(_apps, apps);
            Fill(_back, back);
            Fill(_sys, sys);
            _appsHead.IsVisible = _apps.IsVisible = apps.Count > 0;
            _backHead.IsVisible = _back.IsVisible = back.Count > 0;
            _sysHead.IsVisible = _sys.IsVisible = _sysOpen && sys.Count > 0;
            _showSys.Text = (_sysOpen ? "Esconder os do sistema" : "Mostrar os do sistema").ToUpperInvariant();
            var keep = apps.Concat(back).Concat(sys).Select(g => g.Key).ToHashSet();
            foreach (var k in _rows.Keys.Where(k => !keep.Contains(k)).ToList()) _rows.Remove(k);
        }
        foreach (var g in apps.Concat(back).Concat(sys))
            if (_rows.TryGetValue(g.Key, out var r)) Update(r, g, max);
    }

    void Fill(VerticalStackLayout box, List<ProcessGroupDto> list)
    {
        box.Clear();
        foreach (var g in list)
        {
            if (!_rows.TryGetValue(g.Key, out var r)) _rows[g.Key] = r = NewRow(g);
            box.Add(r.View);
        }
    }

    Row NewRow(ProcessGroupDto g)
    {
        var color = g.Kind == "system" ? Ui.Slate : Avatars[(int)((uint)StableHash(g.Exe) % Avatars.Length)];
        string initial = (g.Name.FirstOrDefault(char.IsLetterOrDigit) is var c && c != default ? c : '?').ToString().ToUpperInvariant();
        var avatar = new Border
        {
            WidthRequest = 40, HeightRequest = 40, StrokeThickness = 1.5, Stroke = color, BackgroundColor = color.WithAlpha(0.14f),
            StrokeShape = new RoundRectangle { CornerRadius = 8 }, VerticalOptions = LayoutOptions.Center,
            Content = new Label { Text = initial, FontFamily = Ui.FontHudBold, FontSize = 20, TextColor = color, HorizontalOptions = LayoutOptions.Center, VerticalOptions = LayoutOptions.Center },
        };
        var name = new Label { FontFamily = Ui.FontHudBold, FontSize = 17, TextColor = Ui.Text, MaxLines = 1, LineBreakMode = LineBreakMode.TailTruncation };
        var sub = new Label { FontFamily = Ui.FontBody, FontSize = 13, TextColor = Ui.SubText, MaxLines = 1, LineBreakMode = LineBreakMode.TailTruncation };
        var cpu = new Label { FontFamily = Ui.FontMonoBold, FontSize = 16, HorizontalTextAlignment = TextAlignment.End };
        var ram = new Label { FontFamily = Ui.FontMono, FontSize = 13, TextColor = Ui.SubText, HorizontalTextAlignment = TextAlignment.End };
        var bar = new BoxView { HeightRequest = 3, Color = color, HorizontalOptions = LayoutOptions.Start, WidthRequest = 0, CornerRadius = 1.5 };

        var grid = new Grid
        {
            ColumnDefinitions = { new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto) },
            RowDefinitions = { new(GridLength.Auto), new(GridLength.Auto), new(GridLength.Auto) },
            ColumnSpacing = 12, RowSpacing = 2,
        };
        grid.Add(avatar, 0, 0); Grid.SetRowSpan(avatar, 2);
        grid.Add(name, 1, 0);
        grid.Add(sub, 1, 1);
        grid.Add(cpu, 2, 0);
        grid.Add(ram, 2, 1);
        var barBox = new Grid { HeightRequest = 3, Margin = new Thickness(0, 6, 0, 0), Children = { bar } };
        grid.Add(barBox, 0, 2); Grid.SetColumnSpan(barBox, 3);

        var card = Ui.Card(grid, 12, color);
        card.GestureRecognizers.Add(new TapGestureRecognizer { Command = new Command(async () => await TappedAsync(g.Key)) });
        return new Row(card, name, sub, cpu, ram, bar);
    }

    void Update(Row r, ProcessGroupDto g, float max)
    {
        r.Name.Text = g.Name;
        string sub = g.Title is { Length: > 0 } t && !t.Equals(g.Name, StringComparison.OrdinalIgnoreCase) ? t : g.Count > 1 ? $"{g.Count} processos" : g.Exe;
        if (g.Title is { Length: > 0 } && g.Count > 1) sub = $"{g.Count} processos · {sub}";
        r.Sub.Text = sub;
        r.Cpu.Text = $"{g.Cpu.ToString(g.Cpu < 10 ? "0.0" : "0", Br)}%";
        r.Cpu.TextColor = g.Cpu >= 1 ? Ui.LoadColor(Math.Min(100, g.Cpu * 2)) : Ui.SubText;
        r.Ram.Text = _sort == "disk" ? Speed(g.DiskKBps) : Mem(g.RamMb);
        double w = (r.Bar.Parent as View)?.Width ?? 0;
        if (w > 0) r.Bar.WidthRequest = Math.Max(2, w * Math.Clamp(Value(g, _sort) / max, 0, 1));
    }

    static string Mem(float mb) => mb >= 1024 ? $"{(mb / 1024).ToString("0.0", Br)} GB" : $"{mb:0} MB";
    static string Speed(float kbps) => kbps >= 1024 ? $"{(kbps / 1024).ToString("0.0", Br)} MB/s" : $"{kbps:0} KB/s";

    static int StableHash(string s)
    {
        unchecked
        {
            int h = 17;
            foreach (char ch in s.ToLowerInvariant()) h = h * 31 + ch;
            return h;
        }
    }

    async Task TappedAsync(string key)
    {
        var g = _data?.Groups.FirstOrDefault(x => x.Key == key);
        if (g == null || _busy) return;
        string info = $"{g.Count} processo{(g.Count > 1 ? "s" : "")} · CPU {g.Cpu.ToString("0.0", Br)}% · {Mem(g.RamMb)}";
        if (!g.CanClose)
        {
            await DisplayAlertAsync(g.Name, $"{info}\n\nNão dá para fechar pelo celular. {g.Protect}", "OK");
            return;
        }
        string close = "Fechar (como clicar no X)", force = "Forçar fechamento";
        string? pick = await DisplayActionSheetAsync($"{g.Name}\n{info}", "Cancelar", null, close, force);
        if (pick != close && pick != force) return;
        bool hard = pick == force;
        string msg = hard
            ? $"Encerra {g.Name} na hora, sem perguntar. O que não foi salvo nele será perdido."
            : $"O PC vai pedir para {g.Name} fechar, como clicar no X. Se tiver algo sem salvar, ele pode perguntar na tela do PC.";
        if (!await DisplayAlertAsync(hard ? $"Forçar {g.Name}?" : $"Fechar {g.Name}?", msg, hard ? "Forçar" : "Fechar", "Cancelar")) return;
        _busy = true;
        try
        {
            var r = await Call(a => ProcessActions.CloseAsync(a, g.Key, hard));
            if (r != null)
            {
                Ui.Snack(r.Message);
                if (!r.Closed && !hard && await DisplayAlertAsync($"{g.Name} ainda está aberto", r.Message + "\n\nQuer forçar agora?", "Forçar", "Esperar"))
                {
                    var r2 = await Call(a => ProcessActions.CloseAsync(a, g.Key, true));
                    if (r2 != null) Ui.Snack(r2.Message);
                }
            }
        }
        finally { _busy = false; _order = ""; }
        await PollOnceAsync();
    }
}
