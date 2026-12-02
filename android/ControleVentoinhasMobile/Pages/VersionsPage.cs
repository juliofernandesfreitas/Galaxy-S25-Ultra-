using ControleVentoinhas;
using ControleVentoinhasMobile.Services;
using ControleVentoinhasMobile.Views;

namespace ControleVentoinhasMobile.Pages;

/// <summary>
/// Versões: o histórico do aplicativo, do programa do PC e do relógio, com o que entrou, mudou e foi corrigido.
/// A lista é a mesma cena do PC (VersionsScene), desenhada direto no Canvas do Android dentro da rolagem da página.
/// </summary>
public sealed class VersionsPage : LivePage
{
    readonly VersionsScene _scene = new() { Header = false };
    readonly VersionsList _list;
    readonly HorizontalStackLayout _tabs = new();
    readonly Label _summary = Ui.Sub("", 13);
    readonly Dictionary<string, Button> _chips = new();
    bool _online;

    public VersionsPage() : base("Versões", "Menu")
    {
        _list = new VersionsList(_scene);
        _scene.SetInstalled("app", AppInfo.Current.VersionString);
        try { _scene.SetHistory(VersionHistory.LoadBuiltIn()); }
        catch (Exception ex) { _summary.Text = "Não consegui ler o histórico: " + ex.Message; }
        _scene.SetProduct("app");

        Body.Add(Ui.Sub("Tudo o que entrou, mudou e foi corrigido em cada versão do aplicativo, do programa do PC e do relógio.", 14));
        Body.Add(new ScrollView { Orientation = ScrollOrientation.Horizontal, Content = _tabs, Margin = new Thickness(0, 12, 0, 0), HorizontalScrollBarVisibility = ScrollBarVisibility.Never });
        BuildTabs();
        _summary.Margin = new Thickness(0, 0, 0, 4);
        Body.Add(_summary);
        Body.Add(Legend());
        Body.Add(_list);
        UpdateSummary();
    }

    void BuildTabs()
    {
        _tabs.Clear();
        _chips.Clear();
        if (_scene.History == null) return;
        // Aplicativo primeiro: é o que está na mão
        foreach (var p in _scene.History.Products.OrderBy(p => p.Id == "app" ? 0 : p.Id == "pc" ? 1 : 2))
        {
            var b = Ui.Chip($"{p.Name} · {p.Versions.Count}", p.Id == _scene.ProductId);
            var id = p.Id;
            b.Clicked += (_, _) =>
            {
                _scene.SetProduct(id);
                foreach (var (k, c) in _chips) Ui.StyleChip(c, k == id);
                UpdateSummary();
                _list.Relayout();
            };
            _chips[id] = b;
            _tabs.Add(b);
        }
    }

    static View Legend()
    {
        var row = new HorizontalStackLayout { Spacing = 8, Margin = new Thickness(0, 6, 0, 12) };
        foreach (var (t, c) in new[] { ("NOVO", Color.FromArgb("#22C55E")), ("MUDOU", Color.FromArgb("#38BDF8")), ("CORRIGIDO", Color.FromArgb("#FB923C")) })
            row.Add(new Border
            {
                Stroke = c.WithAlpha(0.55f), StrokeThickness = 1, BackgroundColor = c.WithAlpha(0.16f), Padding = new Thickness(8, 2),
                StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 3 },
                Content = new Label { Text = t, FontFamily = Ui.FontMonoBold, FontSize = 11, TextColor = c },
            });
        return row;
    }

    void UpdateSummary()
    {
        var p = _scene.History?.Find(_scene.ProductId);
        if (p == null) return;
        _scene.Installed.TryGetValue(p.Id, out var inst);
        var first = p.Versions.Count > 0 ? p.Versions[^1].Date : default;
        _summary.Text = (inst != null ? (p.Id == "pc" ? $"No PC: {inst}  ·  " : $"Instalada: {inst}  ·  ") : "")
            + $"{p.Versions.Count} versões" + (first != default ? $"  ·  desde {VersionHistory.DateText(first)}" : "")
            + (_scene.History!.Online ? "  ·  lista da internet" : "");
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        if (_online || _scene.History == null) return;
        _online = true;
        _ = RefreshOnline();
    }

    async Task RefreshOnline()
    {
        var cache = Path.Combine(FileSystem.AppDataDirectory, "versoes.json");
        var best = await VersionHistory.LoadBestAsync(_scene.History!, cache);
        MainThread.BeginInvokeOnMainThread(() =>
        {
            if (best != _scene.History) { _scene.SetHistory(best); BuildTabs(); }
            UpdateSummary();
            _list.Relayout();
        });
    }

    protected override void Render(StatusDto s)
    {
        // Versão do programa do PC conectado, para marcar na aba Programa do PC
        if (string.IsNullOrEmpty(s.Version)) return;
        if (_scene.Installed.TryGetValue("pc", out var v) && v == s.Version) return;
        _scene.SetInstalled("pc", s.Version);
        UpdateSummary();
        _list.Relayout();
    }
}

/// <summary>A lista desenhada: altura = a lista inteira (quem rola é a página).</summary>
public sealed class VersionsList : GraphicsView, IDrawable, IHudDrawable
{
    readonly VersionsScene _scene;
#if ANDROID
    static AndroidHudCanvas? _measure;
#endif
    double _w;

    public VersionsList(VersionsScene scene)
    {
        _scene = scene;
        Drawable = this;
        BackgroundColor = Colors.Transparent;
        HeightRequest = 400;
        InputTransparent = true;
    }

    public void Draw(ICanvas canvas, RectF r) => Hud.Draw(canvas, r, this);
    public void DrawHud(IHudCanvas c, RectF r) => _scene.Draw(c, r.Width, r.Height, HudBox.Palette());

    protected override void OnSizeAllocated(double width, double height)
    {
        base.OnSizeAllocated(width, height);
        if (Math.Abs(width - _w) > 0.5) { _w = width; Relayout(); }
    }

    /// <summary>Mede a lista na largura atual e ajusta a altura da view.</summary>
    public void Relayout()
    {
        if (_w <= 10) return;
#if ANDROID
        IHudCanvas m = _measure ??= new AndroidHudCanvas();
#else
        IHudCanvas m = new NullMeasure();
#endif
        double h = Math.Ceiling(_scene.ContentHeight(m, (float)_w));
        if (Math.Abs(h - HeightRequest) > 0.5) HeightRequest = h;
        Invalidate();
    }

#if !ANDROID
    sealed class NullMeasure : IHudCanvas
    {
        public void FillRect(float x, float y, float w, float h, Rgba c) { }
        public void FillRound(float x, float y, float w, float h, float r, Rgba c) { }
        public void StrokeRound(float x, float y, float w, float h, float r, Rgba c, float width, float[]? dash = null) { }
        public void Line(float x1, float y1, float x2, float y2, Rgba c, float width, float[]? dash = null, float dashOffset = 0) { }
        public void FillCircle(float cx, float cy, float r, Rgba c) { }
        public void StrokeCircle(float cx, float cy, float r, Rgba c, float width, float[]? dash = null) { }
        public void FillPolygon(float[] xy, Rgba c) { }
        public void Text(string s, float x, float y, float w, float h, Rgba c, float size, HudFont font, int align = -1, bool wrap = false) { }
    }
#endif
}
