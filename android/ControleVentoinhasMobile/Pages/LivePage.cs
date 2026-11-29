using System.Net;
using Microsoft.Maui.Controls.Shapes;
using ControleVentoinhasMobile.Services;
using ControleVentoinhasMobile.Views;

namespace ControleVentoinhasMobile.Pages;

/// <summary>
/// Base de todas as telas: cabeçalho HUD (logo, "CENTRAL DO PC", status e perfil ativo) ou,
/// nas telas do "Mais", a trilha "‹ MAIS / TÍTULO". Recebe o status ao vivo e, se a tela pedir,
/// consulta uma rota própria do PC a cada N segundos enquanto está aberta.
/// </summary>
public abstract class LivePage : ContentPage
{
    protected readonly VerticalStackLayout Body = new() { Padding = new Thickness(16, 0, 16, 24), Spacing = 0 };
    protected readonly View Header;
    readonly Label _link = new() { FontSize = 13, FontFamily = Ui.FontHud, CharacterSpacing = 0.6, TextColor = Ui.SubText, VerticalOptions = LayoutOptions.Center, LineBreakMode = LineBreakMode.TailTruncation, MaxLines = 1 };
    readonly Ellipse _dot = new() { WidthRequest = 8, HeightRequest = 8, Fill = Ui.Good, VerticalOptions = LayoutOptions.Center };
    readonly Label _pill = new() { FontFamily = Ui.FontHudBold, FontSize = 13, CharacterSpacing = 1.2, TextColor = Ui.Accent, LineBreakMode = LineBreakMode.TailTruncation, MaxLines = 1 };
    readonly Border _pillBox;
    readonly ContentView _banner = new(), _notice = new();
    readonly RefreshView _refresh;
        int _pollGen;
    bool _polling;

    protected LivePage(string title, string? back = null)
    {
        Title = title;
                Shell.SetNavBarIsVisible(this, false);
        BackgroundColor = Ui.Back;

        _pillBox = new Border
        {
            Stroke = Ui.Accent, StrokeThickness = 1.2, StrokeShape = new RoundRectangle { CornerRadius = 4 },
            Padding = new Thickness(10, 6), Content = _pill, VerticalOptions = LayoutOptions.Center, MaximumWidthRequest = 130,
            BackgroundColor = Ui.Accent.WithAlpha(0.06f),
        };
        _pillBox.GestureRecognizers.Add(new TapGestureRecognizer { Command = new Command(async () => await Shell.Current.GoToAsync("//painel")) });

        Header = back != null ? BuildTrail(back, title) : BuildHeader();

        var scroll = new ScrollView { Content = Body, BackgroundColor = Colors.Transparent };
        _refresh = new RefreshView { Content = scroll, BackgroundColor = Colors.Transparent, RefreshColor = Ui.Accent };
        _refresh.Command = new Command(async () =>
        {
            await LiveService.Instance.RefreshAsync();
            await PollOnceAsync();
            _refresh.IsRefreshing = false;
        });
        Body.Add(_banner);
        Body.Add(_notice);

        var root = new Grid { RowDefinitions = { new(GridLength.Auto), new(GridLength.Star) } };
        root.Add(Header, 0, 0);
        root.Add(_refresh, 0, 1);
        Content = Ui.WithGrid(root);
    }

    View BuildHeader()
    {
        var logo = new Image { Source = "logo_ventoinha.png", WidthRequest = 42, HeightRequest = 42, VerticalOptions = LayoutOptions.Center };
        var title = new Label { Text = "CENTRAL DO PC", FontFamily = Ui.FontHudBold, FontSize = 19, CharacterSpacing = 1.5, TextColor = Ui.Text, MaxLines = 1, LineBreakMode = LineBreakMode.TailTruncation };
        var status = new Grid { ColumnDefinitions = { new(GridLength.Auto), new(GridLength.Star) }, ColumnSpacing = 6 };
        status.Add(_dot, 0, 0);
        status.Add(_link, 1, 0);
        // Linha 1: logo, título e perfil; linha 2: status por baixo do título e do perfil (largura toda)
        var g = new Grid
        {
            ColumnDefinitions = { new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto) },
            RowDefinitions = { new(GridLength.Auto), new(GridLength.Auto) },
            ColumnSpacing = 10, RowSpacing = 0, Padding = new Thickness(14, 10, 14, 8),
        };
        g.Add(logo, 0, 0);
        Grid.SetRowSpan(logo, 2);
        title.VerticalOptions = LayoutOptions.Center;
        g.Add(title, 1, 0);
        g.Add(_pillBox, 2, 0);
        g.Add(status, 1, 1);
        Grid.SetColumnSpan(status, 2);
        return g;
    }

    View BuildTrail(string back, string title)
    {
        var trail = new Label
        {
            FormattedText = new FormattedString
            {
                Spans =
                {
                    new Span { Text = "‹  " + back.ToUpperInvariant(), TextColor = Ui.Accent, FontFamily = Ui.FontHudBold, FontSize = 18, CharacterSpacing = 1.5 },
                    new Span { Text = "  /  ", TextColor = Ui.Accent, FontFamily = Ui.FontHudBold, FontSize = 18 },
                    new Span { Text = title.ToUpperInvariant(), TextColor = Ui.Text, FontFamily = Ui.FontHudBold, FontSize = 18, CharacterSpacing = 1.5 },
                }
            },
            VerticalOptions = LayoutOptions.Center, LineBreakMode = LineBreakMode.TailTruncation,
        };
        trail.GestureRecognizers.Add(new TapGestureRecognizer { Command = new Command(async () => await GoBackAsync()) });
        var g = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto) }, ColumnSpacing = 8, Padding = new Thickness(14, 16, 16, 10) };
        g.Add(trail, 0, 0);
        g.Add(new HorizontalStackLayout { Spacing = 0, VerticalOptions = LayoutOptions.Center, Children = { _dot } }, 1, 0);
        return g;
    }

    protected static async Task GoBackAsync()
    {
        try
        {
            if (Shell.Current?.Navigation.NavigationStack.Count > 1) await Shell.Current.GoToAsync("..");
            else await Shell.Current!.GoToAsync("//mais");
        }
        catch { }
    }

    protected ApiClient? Api => LiveService.Instance.Api;

    /// <summary>De quantos em quantos segundos a tela consulta a própria rota (0 = não consulta).</summary>
    protected virtual int PollSeconds => 0;
    protected virtual Task PollAsync() => Task.CompletedTask;

    protected override void OnAppearing()
    {
        base.OnAppearing();
        LiveService.Instance.Changed += OnChanged;
        OnChanged();
        int gen = ++_pollGen;
        _ = PollOnceAsync();
        if (PollSeconds > 0)
            Dispatcher.StartTimer(TimeSpan.FromSeconds(PollSeconds), () =>
            {
                if (gen != _pollGen) return false;
                _ = PollOnceAsync();
                return true;
            });
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        _pollGen++;
        LiveService.Instance.Changed -= OnChanged;
    }

    protected async Task PollOnceAsync()
    {
        if (_polling || Api == null) return;
        _polling = true;
        try { await PollAsync(); }
        finally { _polling = false; }
    }

    /// <summary>Chama a API mostrando o erro de forma amigável. quiet: erros só no aviso da página (consultas periódicas).</summary>
    protected async Task<T?> Call<T>(Func<ApiClient, Task<T>> f, bool quiet = false) where T : class
    {
        if (Api is not { } api) return null;
        try
        {
            var r = await f(api);
            if (quiet) SetNotice(null);
            return r;
        }
        catch (ApiException ex) when (ex.Unauthorized) { return null; }
        catch (Exception ex)
        {
            string msg = Friendly(ex);
            if (quiet) SetNotice(msg); else await Ui.Toast(msg);
            return null;
        }
    }

    protected async Task<bool> Call(Func<ApiClient, Task> f)
    {
        var ok = await Call<object>(async a => { await f(a); return new object(); });
        return ok != null;
    }

    public static string Friendly(Exception ex) => ex switch
    {
        ApiException { Status: HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed } =>
            "Esta função precisa do programa do PC atualizado (Central do PC 3.5 ou mais nova).",
        ApiException { Status: HttpStatusCode.Conflict } a => a.Message is { Length: > 0 } m && !m.StartsWith("HTTP") ? m : "A IA não está configurada no PC (Configurações → Assistente de IA, no PC).",
        TaskCanceledException => "O PC demorou para responder. Tente de novo.",
        HttpRequestException => "Sem conexão com o PC.",
        _ => ex.Message
    };

    protected void SetNotice(string? text) =>
        _notice.Content = text == null ? null : new ContentView { Margin = new Thickness(0, 4, 0, 6), Content = Ui.Card(Ui.Sub(text), 12, Ui.Warn) };

    void OnChanged()
    {
        var live = LiveService.Instance;
        var s = live.Status;
        string pc = s?.Name is { Length: > 0 } n ? n : ConnectionStore.Name;
        switch (live.State)
        {
            case LinkState.Online:
                _dot.Fill = s?.Paused == true ? Ui.Warn : Ui.Good;
                _link.Text = (s?.Paused == true ? "PAUSADO" : "ONLINE") + $" · {pc.ToUpperInvariant()} · {ConnectionStore.Host}";
                break;
            case LinkState.Connecting:
                _dot.Fill = Ui.SubText;
                _link.Text = $"CONECTANDO A {pc.ToUpperInvariant()}…";
                break;
            default:
                _dot.Fill = Ui.Danger;
                _link.Text = $"SEM CONEXÃO · {pc.ToUpperInvariant()}";
                break;
        }
        _pill.Text = (s?.Paused == true || s?.ActiveProfile?.StartsWith("BIOS", StringComparison.OrdinalIgnoreCase) == true ? "BIOS"
            : s?.ActiveProfile is { Length: > 0 } p ? p : "--").ToUpperInvariant();
        _pillBox.Stroke = s?.Paused == true ? Ui.Warn : Ui.Accent;
        _pill.TextColor = s?.Paused == true ? Ui.Warn : Ui.Accent;

        if (s?.SafetyActive == true)
            _banner.Content = Ui.Banner("⚠ Modo de segurança: temperatura alta, ventoinhas no máximo.");
        else if (s?.Fans.FirstOrDefault(f => f.Alert) is { } stopped)
            _banner.Content = Ui.Banner($"⚠ Alerta em {stopped.Name}: {stopped.Status}");
        else if (live.State == LinkState.Offline && live.LastError is { } err)
            _banner.Content = new ContentView { Margin = new Thickness(0, 0, 0, 8), Content = Ui.Card(Ui.Sub("Sem conexão com o PC. Tentando de novo… (" + err + ")"), padding: 12, accent: Ui.Danger) };
        else
            _banner.Content = null;

        if (s != null) Render(s);
    }

    protected virtual void Render(StatusDto s) { }

    /// <summary>Mantém os cartões das ventoinhas sem recriar a cada segundo.</summary>
    protected static void SyncFans(Layout container, Dictionary<string, FanCard> cards, List<FanDto> fans, bool withControls)
    {
        var ids = fans.Select(f => f.Id).ToList();
        bool sameOrder = cards.Count == ids.Count && ids.All(cards.ContainsKey);
        if (!sameOrder)
        {
            container.Clear();
            cards.Clear();
            foreach (var f in fans)
            {
                var c = new FanCard(f, withControls);
                cards[f.Id] = c;
                container.Add(c);
            }
            if (fans.Count == 0)
                container.Add(Ui.Card(Ui.Sub("Nenhuma ventoinha controlável visível no PC.")));
        }
        else
        {
            foreach (var f in fans) cards[f.Id].Update(f);
        }
    }

    /// <summary>Linha "nome ........ valor" (para listas de cartão).</summary>
    protected static Grid KeyValue(string key, string value, Color? valueColor = null, bool mono = true)
    {
        var g = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto) }, ColumnSpacing = 10, Padding = new Thickness(0, 7) };
        g.Add(new Label { Text = key, FontFamily = Ui.FontBody, FontSize = 16, TextColor = Ui.Text, VerticalOptions = LayoutOptions.Center, LineBreakMode = LineBreakMode.TailTruncation }, 0, 0);
        g.Add(new Label { Text = value, FontFamily = mono ? Ui.FontMono : Ui.FontBody, FontSize = 15, TextColor = valueColor ?? Ui.Text, VerticalOptions = LayoutOptions.Center, HorizontalTextAlignment = TextAlignment.End }, 1, 0);
        return g;
    }
}
