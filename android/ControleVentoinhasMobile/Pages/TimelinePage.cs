using Microsoft.Maui.Controls.Shapes;
using ControleVentoinhas;
using ControleVentoinhasMobile.Services;
using ControleVentoinhasMobile.Views;

namespace ControleVentoinhasMobile.Pages;

/// <summary>Desenho pequeno feito com o pincel comum (selo do evento, faixa do período, gráfico do trecho).</summary>
public sealed class HudBox : GraphicsView, IDrawable, IHudDrawable
{
    readonly Action<IHudCanvas, RectF> _draw;
    public HudBox(Action<IHudCanvas, RectF> draw, double w, double h)
    {
        _draw = draw;
        Drawable = this;
        BackgroundColor = Colors.Transparent;
        if (w > 0) WidthRequest = w;
        HeightRequest = h;
        InputTransparent = true;
    }
    public void Draw(ICanvas canvas, RectF r) => Hud.Draw(canvas, r, this);
    public void DrawHud(IHudCanvas c, RectF r) => _draw(c, r);

    public static ScenePalette Palette() => new()
    {
        Dark = true,
        Surface = Ui.Surface.ToRgba(), Surface2 = Ui.Surface2.ToRgba(), Text = Ui.Text.ToRgba(), SubText = Ui.SubText.ToRgba(), Border = Ui.HudBorder.ToRgba(),
        Teal = Ui.Teal.ToRgba(), Sky = Ui.Cpu.ToRgba(), Lime = Ui.Gpu.ToRgba(), Blue = Ui.Blue.ToRgba(), Orange = Ui.Orange.ToRgba(),
        Yellow = Ui.Yellow.ToRgba(), Red = Ui.Danger.ToRgba(), Slate = Ui.Slate.ToRgba(),
    };

    public static Color Col(Rgba c) => Color.FromRgba(c.R, c.G, c.B, c.A);
}

/// <summary>Linha do tempo: quedas de FPS, picos de temperatura, travamentos e erros do PC, com o que estava aberto.</summary>
public sealed class TimelinePage : LivePage
{
    static readonly TimelineCache Cache = new();
    readonly HorizontalStackLayout _filters = new(), _periods = new();
    readonly VerticalStackLayout _list = new() { Spacing = 8 };
    readonly Label _state = Ui.Sub("", 13);
    readonly HudBox _strip;
    readonly Button _toggle, _clear;
    string _filter = "all";
    int _days = 7, _limit = 80;
    string _shownKey = "";

    public TimelinePage() : base("Linha do tempo", "Menu")
    {
        Body.Add(Ui.Sub("Tudo de diferente que aconteceu no PC: quedas de FPS, engasgos, picos de temperatura, travamentos e erros. Toque num evento para ver o que estava aberto.", 14));
        Body.Add(new ScrollView { Orientation = ScrollOrientation.Horizontal, Content = _filters, Margin = new Thickness(0, 12, 0, 0), HorizontalScrollBarVisibility = ScrollBarVisibility.Never });
        Body.Add(_periods);
        _strip = new HudBox((c, r) =>
        {
            var from = DateTime.Now.AddDays(-_days);
            TimelineDraw.Strip(c, r.X, r.Y, r.Width, r.Height, Cache.Events, from, DateTime.Now, HudBox.Palette(), 0, 11);
        }, 0, 78);
        Body.Add(_strip);
        _state.Margin = new Thickness(0, 6, 0, 10);
        Body.Add(_state);
        Body.Add(_list);

        _toggle = Ui.Chip("Pausar registro", false);
        _clear = Ui.Chip("Apagar tudo", false);
        _clear.TextColor = Ui.Danger;
        _toggle.Clicked += async (_, _) =>
        {
            bool on = !(Cache.Last?.Settings?.Enabled ?? true);
            await Call(a => a.PostAsync<TimelineList>("/api/timeline/settings", new { enabled = on }));
            Cache.Reset();
            await PollOnceAsync();
        };
        _clear.Clicked += async (_, _) =>
        {
            if (!await DisplayAlert("Apagar a linha do tempo?", "Todos os eventos guardados no PC serão apagados.", "Apagar", "Cancelar")) return;
            await Call(a => a.DeleteAsync<TimelineList>("/api/timeline"));
            Cache.Reset();
            await PollOnceAsync();
        };
        Body.Add(new HorizontalStackLayout { Margin = new Thickness(0, 16, 0, 0), Children = { _toggle, _clear } });
        BuildChips();
    }

    protected override int PollSeconds => 4;

    protected override async Task PollAsync()
    {
        var r = await Call(a => a.GetAsync<TimelineList>(Cache.Query()), quiet: true);
        if (r == null) return;
        Cache.Merge(r);
        Show();
    }

    void BuildChips()
    {
        _filters.Clear();
        var from = DateTime.Now.AddDays(-_days);
        var inPeriod = Cache.Events.Where(e => e.At >= from).ToList();
        foreach (var (id, name) in TimelineKinds.Filters)
        {
            int n = inPeriod.Count(e => TimelineKinds.Matches(e, id));
            var b = Ui.Chip($"{name} {n}", _filter == id);
            string fid = id;
            b.Clicked += (_, _) => { _filter = fid; _limit = 80; _shownKey = ""; BuildChips(); Show(); };
            _filters.Add(b);
        }
        _periods.Clear();
        foreach (var (d, name) in new[] { (1, "24 horas"), (7, "7 dias"), (30, "30 dias") })
        {
            var b = Ui.Chip(name, _days == d);
            int dd = d;
            b.Clicked += (_, _) => { _days = dd; _limit = 80; _shownKey = ""; BuildChips(); Show(); _strip.Invalidate(); };
            _periods.Add(b);
        }
    }

    void Show()
    {
        var r = Cache.Last;
        bool on = r?.Settings?.Enabled ?? true;
        _state.Text = (on ? "● Registrando" : "Registro pausado") + (r?.Fps?.Reason is { } why ? " · " + why : r?.Fps?.Available == true ? " · FPS do jogo medido" : "");
        _state.TextColor = on ? Ui.Good : Ui.SubText;
        _toggle.Text = (on ? "Pausar registro" : "Voltar a registrar").ToUpperInvariant();
        var from = DateTime.Now.AddDays(-_days);
        var shown = Cache.Events.Where(e => e.At >= from && TimelineKinds.Matches(e, _filter)).OrderByDescending(e => e.At).ToList();
        string key = $"{Cache.Epoch}:{Cache.Version}:{_filter}:{_days}:{_limit}:{DateTime.Now:yyyyMMdd}";
        _strip.Invalidate();
        if (key == _shownKey) return;
        bool chips = !_shownKey.StartsWith($"{Cache.Epoch}:{Cache.Version}:");
        _shownKey = key;
        if (chips) BuildChips();
        _list.Clear();
        if (shown.Count == 0)
        {
            _list.Add(Ui.Card(Ui.Sub(Cache.Events.Count == 0
                ? "Nada de diferente por enquanto. Quedas de FPS, picos de temperatura e travamentos aparecem aqui assim que acontecerem (precisa do programa do PC 3.18 ou mais novo)."
                : "Nenhum evento deste tipo no período.")));
            return;
        }
        DateTime? day = null;
        foreach (var e in shown.Take(_limit))
        {
            if (day != e.At.Date)
            {
                day = e.At.Date;
                int n = shown.Count(o => o.At.Date == day);
                _list.Add(new Label { Text = $"{TimelineText.Day(e.At, DateTime.Now).ToUpperInvariant()} · {n} {(n == 1 ? "EVENTO" : "EVENTOS")}", FontFamily = Ui.FontHud, FontSize = 13, CharacterSpacing = 1.6, TextColor = Ui.SubText, Margin = new Thickness(2, 10, 0, 0) });
            }
            _list.Add(Row(e));
        }
        if (shown.Count > _limit)
        {
            var more = Ui.Chip($"Mostrar mais ({shown.Count - _limit})", false);
            more.Clicked += (_, _) => { _limit += 100; Show(); };
            _list.Add(more);
        }
    }

    static View Row(TimelineEvent e)
    {
        var info = TimelineKinds.Of(e.Kind);
        var col = HudBox.Col(info.Color);
        var badge = new HudBox((c, r) => TimelineDraw.Badge(c, e.Kind, r.Center.X, r.Center.Y, 18, Ui.Surface.ToRgba(), e.Open), 44, 44) { VerticalOptions = LayoutOptions.Center };
        var text = new VerticalStackLayout
        {
            Spacing = 2, VerticalOptions = LayoutOptions.Center,
            Children =
            {
                new Label { Text = e.Title, FontFamily = Ui.FontBody, FontSize = 15.5, TextColor = Ui.Text, MaxLines = 2, LineBreakMode = LineBreakMode.TailTruncation },
                new Label { Text = TimelineText.Sub(e) is { Length: > 0 } s ? s : e.Detail ?? info.Name, FontFamily = Ui.FontBody, FontSize = 13, TextColor = e.Open ? col : Ui.SubText, MaxLines = 1, LineBreakMode = LineBreakMode.TailTruncation },
            }
        };
        var right = new VerticalStackLayout
        {
            Spacing = 4, VerticalOptions = LayoutOptions.Center,
            Children =
            {
                new Label { Text = TimelineText.Clock(e.At), FontFamily = Ui.FontMono, FontSize = 13, TextColor = Ui.SubText, HorizontalTextAlignment = TextAlignment.End },
                new Label { Text = e.Open ? "AGORA" : e.Level > 0 ? TimelineKinds.LevelName(e.Level) : "", FontFamily = Ui.FontHudBold, FontSize = 11.5, TextColor = e.Open ? col : HudBox.Col(TimelineKinds.LevelColor(e.Level)), HorizontalTextAlignment = TextAlignment.End },
            }
        };
        var g = new Grid { ColumnDefinitions = { new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto) }, ColumnSpacing = 10 };
        g.Add(badge, 0, 0); g.Add(text, 1, 0); g.Add(right, 2, 0);
        var card = Ui.Card(g, 10, e.Level > 0 ? col : null);
        card.GestureRecognizers.Add(new TapGestureRecognizer { Command = new Command(async () => await Shell.Current.Navigation.PushAsync(new TimelineDetailPage(e))) });
        return card;
    }
}

/// <summary>Um evento: o que aconteceu, as leituras naquele instante, o gráfico em volta e os programas que pesavam.</summary>
public sealed class TimelineDetailPage : LivePage
{
    TimelineEvent _e;
    readonly VerticalStackLayout _box = new() { Spacing = 0 };
    long _rev = -1;

    public TimelineDetailPage(TimelineEvent e) : base(TimelineKinds.Of(e.Kind).Name, "Linha do tempo")
    {
        _e = e;
        Body.Add(_box);
        Build();
    }

    protected override int PollSeconds => 5;

    protected override async Task PollAsync()
    {
        // Só busca de novo enquanto ainda muda (acontecendo agora ou sem o gráfico)
        if (_rev >= 0 && !_e.Open && _e.Trace != null) return;
        var full = await Call(a => a.GetAsync<TimelineEvent>($"/api/timeline/{_e.Id}"), quiet: true);
        if (full == null || full.Rev == _rev) return;
        _e = full;
        _rev = full.Rev;
        Build();
    }

    void Build()
    {
        var e = _e;
        var info = TimelineKinds.Of(e.Kind);
        var col = HudBox.Col(info.Color);
        _box.Clear();
        var head = new Grid { ColumnDefinitions = { new(GridLength.Auto), new(GridLength.Star) }, ColumnSpacing = 12 };
        head.Add(new HudBox((c, r) => TimelineDraw.Badge(c, e.Kind, r.Center.X, r.Center.Y, 24, Ui.Back.ToRgba(), true), 64, 64), 0, 0);
        var pills = new HorizontalStackLayout { Spacing = 6 };
        foreach (var (t, cc) in new[] { (info.Name, col), (TimelineKinds.LevelName(e.Level), HudBox.Col(TimelineKinds.LevelColor(e.Level))) }.Concat(e.Open ? new[] { ("Acontecendo agora", col) } : Array.Empty<(string, Color)>()))
            pills.Add(new Border { StrokeThickness = 0, BackgroundColor = cc.WithAlpha(0.18f), StrokeShape = new RoundRectangle { CornerRadius = 10 }, Padding = new Thickness(9, 3), Content = new Label { Text = t.ToUpperInvariant(), FontFamily = Ui.FontHudBold, FontSize = 11, TextColor = cc } });
        head.Add(new VerticalStackLayout
        {
            Spacing = 6, VerticalOptions = LayoutOptions.Center,
            Children = { pills, new Label { Text = TimelineText.When(e.At, DateTime.Now) + (e.Seconds is float s && s >= 0.05f && !e.Open ? " · durou " + TimelineText.Dur(s) : ""), FontFamily = Ui.FontMono, FontSize = 13, TextColor = Ui.SubText } }
        }, 1, 0);
        _box.Add(head);
        _box.Add(new Label { Text = e.Title, FontFamily = Ui.FontHudBold, FontSize = 21, TextColor = Ui.Text, Margin = new Thickness(0, 12, 0, 4) });
        string who = !string.IsNullOrEmpty(e.Game) ? "Jogo: " + e.Game : !string.IsNullOrEmpty(e.App) ? "Programa: " + e.App : "";
        if (e.Count > 1) who += (who.Length > 0 ? " · " : "") + $"aconteceu {e.Count} vezes";
        if (who.Length > 0) _box.Add(new Label { Text = who, FontFamily = Ui.FontBody, FontSize = 14.5, TextColor = col });
        if (!string.IsNullOrEmpty(e.Detail)) _box.Add(new Label { Text = e.Detail, FontFamily = Ui.FontBody, FontSize = 14.5, TextColor = Ui.SubText, Margin = new Thickness(0, 4, 0, 0) });

        if (e.State is { } st)
        {
            var tiles = new List<(string, string, Color)>();
            if (st.Cpu != null) tiles.Add(("Processador", TimelineText.Num(st.Cpu, " °C"), Ui.Cpu));
            if (st.Gpu != null) tiles.Add(("Placa de vídeo", TimelineText.Num(st.Gpu, " °C"), Ui.Gpu));
            if (st.CpuLoad != null) tiles.Add(("Uso do proc.", TimelineText.Num(st.CpuLoad, "%"), Ui.Cpu));
            if (st.GpuLoad != null) tiles.Add(("Uso da placa", TimelineText.Num(st.GpuLoad, "%"), Ui.Gpu));
            if (st.Ram != null) tiles.Add(("Memória", TimelineText.Num(st.Ram, "%"), Ui.Blue));
            if (st.Fps != null) tiles.Add(("FPS", TimelineText.Num(st.Fps, ""), Ui.Yellow));
            if (st.Watts != null) tiles.Add(("Consumo", TimelineText.Num(st.Watts, " W"), Ui.Teal));
            if (tiles.Count > 0)
            {
                _box.Add(Ui.Section("Naquele momento", col));
                var grid = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Star), new(GridLength.Star) }, ColumnSpacing = 8, RowSpacing = 8 };
                for (int i = 0; i < tiles.Count; i++)
                {
                    var (label, value, c) = tiles[i];
                    if (i % 3 == 0) grid.RowDefinitions.Add(new(GridLength.Auto));
                    grid.Add(Ui.Card(new VerticalStackLayout { Children = { Ui.Caption(label), new Label { Text = value, FontFamily = Ui.FontMonoBold, FontSize = 19, TextColor = c } } }, 10, c), i % 3, i / 3);
                }
                _box.Add(grid);
                if (!string.IsNullOrEmpty(st.Profile)) _box.Add(Ui.Sub("Perfil das ventoinhas: " + st.Profile, 13));
            }
        }

        if (e.Kind is not (TimelineKinds.Crash or TimelineKinds.Sleep or TimelineKinds.Boot or TimelineKinds.GameStart or TimelineKinds.GameEnd))
        {
            _box.Add(Ui.Section("Temperatura em volta do evento", col));
            _box.Add(new HudBox((c, r) => TimelineDraw.Trace(c, r.X, r.Y, r.Width, r.Height, e, HudBox.Palette(), 11.5f), 0, 190));
        }

        if (e.Procs is { Count: > 0 } procs)
        {
            _box.Add(Ui.Section(e.Kind == TimelineKinds.Crash ? "O que estava rodando" : "Programas que mais usavam o PC", col));
            float maxCpu = Math.Max(5, procs.Max(q => q.Cpu));
            var list = new VerticalStackLayout { Spacing = 8 };
            foreach (var q in procs.Take(10))
            {
                var row = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto), new(GridLength.Auto) }, ColumnSpacing = 10 };
                row.Add(new Label { Text = q.Name + (q.Count > 1 ? $" ({q.Count})" : ""), FontFamily = Ui.FontBody, FontSize = 14.5, TextColor = Ui.Text, MaxLines = 1, LineBreakMode = LineBreakMode.TailTruncation }, 0, 0);
                row.Add(new Label { Text = $"{q.Cpu:0.#}%", FontFamily = Ui.FontMono, FontSize = 14, TextColor = q.Cpu >= 50 ? Ui.Orange : Ui.Cpu }, 1, 0);
                row.Add(new Label { Text = TimelineText.Mem(q.Mem), FontFamily = Ui.FontMono, FontSize = 13, TextColor = Ui.SubText, WidthRequest = 72, HorizontalTextAlignment = TextAlignment.End }, 2, 0);
                var bar = Ui.Meter(q.Cpu >= 50 ? Ui.Orange : Ui.Cpu);
                bar.Progress = Math.Clamp(q.Cpu / maxCpu, 0.02, 1);
                list.Add(new VerticalStackLayout { Spacing = 3, Children = { row, bar } });
            }
            _box.Add(Ui.Card(list, 12));
            _box.Add(Ui.Sub("% do processador inteiro · memória em uso", 12));
        }

        if (e.Windows is { Count: > 0 } wins)
        {
            _box.Add(Ui.Section("Janelas abertas", col));
            _box.Add(Ui.Sub(string.Join(" · ", wins), 14));
        }
    }
}
