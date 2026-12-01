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
        root.Add(_overlay, 0, 0);
        Grid.SetRowSpan(_overlay, 2);
        Content = Ui.WithGrid(root);
    }

    // ---------- Menu lateral ----------

    readonly Grid _overlay = new() { IsVisible = false };
    MenuView? _menu;
    BoxView? _scrim, _shade;
    int _menuAnim;

    protected bool MenuOpen => _overlay.IsVisible;

    View HamburgerButton()
    {
        var lines = new VerticalStackLayout { Spacing = 4, VerticalOptions = LayoutOptions.Center, HorizontalOptions = LayoutOptions.Center };
        for (int i = 0; i < 3; i++) lines.Add(new BoxView { WidthRequest = 16, HeightRequest = 2, Color = Ui.Accent, CornerRadius = 1 });
        var b = new Border
        {
            WidthRequest = 38, HeightRequest = 38, Stroke = Ui.HudBorder, StrokeThickness = 1, StrokeShape = new RoundRectangle { CornerRadius = 4 },
            BackgroundColor = Ui.Surface, Content = lines, VerticalOptions = LayoutOptions.Center,
        };
        b.GestureRecognizers.Add(new TapGestureRecognizer { Command = new Command(async () => await OpenMenuAsync()) });
        return b;
    }

    public async Task OpenMenuAsync()
    {
        if (_menu == null)
        {
            _scrim = new BoxView { Color = Color.FromRgba(2, 4, 8, 170), Opacity = 0 };
            _scrim.GestureRecognizers.Add(new TapGestureRecognizer { Command = new Command(async () => await CloseMenuAsync()) });
            var swipe = new SwipeGestureRecognizer { Direction = SwipeDirection.Left };
            swipe.Swiped += async (_, _) => await CloseMenuAsync();
            _menu = new MenuView(Title, CloseMenuAsync) { TranslationX = -MenuView.MenuWidth };
            _menu.GestureRecognizers.Add(swipe);
            // Sombra à direita do menu: faixa em degradê que desliza junto (barata, sem imagem borrada)
            _shade = new BoxView
            {
                WidthRequest = 28, HorizontalOptions = LayoutOptions.Start, InputTransparent = true,
                Margin = new Thickness(MenuView.MenuWidth, 0, 0, 0), TranslationX = -MenuView.MenuWidth,
                Background = new LinearGradientBrush(new GradientStopCollection
                {
                    new(Colors.Black.WithAlpha(0.42f), 0), new(Colors.Black.WithAlpha(0.12f), 0.45f), new(Colors.Transparent, 1),
                }, new Point(0, 0), new Point(1, 0)),
            };
            _overlay.Add(_scrim);
            _overlay.Add(_shade);
            _overlay.Add(_menu);
        }
        int gen = ++_menuAnim;
        _menu.Render();
        if (!_overlay.IsVisible)
        {
            _menu.TranslationX = _shade!.TranslationX = -MenuView.MenuWidth;
            _scrim!.Opacity = 0;
            _overlay.IsVisible = true;
            // Deixa o Android medir o menu antes de começar, para o primeiro quadro da animação não engasgar
            await FrameClock.NextFramesAsync(2);
            if (gen != _menuAnim) return;
        }
        await SlideMenuAsync(gen, open: true);
    }

    public async Task CloseMenuAsync()
    {
        if (_menu == null || !_overlay.IsVisible) return;
        int gen = ++_menuAnim;
        await SlideMenuAsync(gen, open: false);
        if (gen == _menuAnim) _overlay.IsVisible = false;
    }

    /// <summary>
    /// Desliza o menu no ritmo da tela (120 fps), a partir de onde ele está (abrir e fechar no meio do caminho
    /// não dá tranco). Antes era TranslateTo/FadeTo do MAUI, que mede o tempo em milissegundos grossos.
    /// </summary>
    Task SlideMenuAsync(int gen, bool open)
    {
        var menu = _menu!;
        var scrim = _scrim!;
        var shade = _shade!;
        float w = (float)MenuView.MenuWidth;
        float from = (float)menu.TranslationX, to = open ? 0 : -w;
        float scrimFrom = (float)scrim.Opacity, scrimTo = open ? 1 : 0;
        float share = Math.Clamp(Math.Abs(to - from) / w, 0.3f, 1);
        HighFrameRate.SetAnimating(menu, true);
        return Motion.Run((open ? 0.24f : 0.19f) * share, Ease.OutCubic, k =>
        {
            menu.TranslationX = shade.TranslationX = from + (to - from) * k;
            scrim.Opacity = scrimFrom + (scrimTo - scrimFrom) * k;
            if (k >= 1) HighFrameRate.SetAnimating(menu, false);
        }, () => gen == _menuAnim);
    }

    protected override bool OnBackButtonPressed()
    {
        if (MenuOpen) { _ = CloseMenuAsync(); return true; }
        return base.OnBackButtonPressed();
    }

    View BuildHeader()
    {
        var logo = new Image { Source = "logo_ventoinha.png", WidthRequest = 38, HeightRequest = 38, VerticalOptions = LayoutOptions.Center };
        var title = new Label { Text = "CENTRAL DO PC", FontFamily = Ui.FontHudBold, FontSize = 19, CharacterSpacing = 1.5, TextColor = Ui.Text, MaxLines = 1, LineBreakMode = LineBreakMode.TailTruncation };
        var status = new Grid { ColumnDefinitions = { new(GridLength.Auto), new(GridLength.Star) }, ColumnSpacing = 6 };
        status.Add(_dot, 0, 0);
        status.Add(_link, 1, 0);
        // Linha 1: logo, título e perfil; linha 2: status por baixo do título e do perfil (largura toda)
        var g = new Grid
        {
            ColumnDefinitions = { new(GridLength.Auto), new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto) },
            RowDefinitions = { new(GridLength.Auto), new(GridLength.Auto) },
            ColumnSpacing = 10, RowSpacing = 0, Padding = new Thickness(14, 10, 14, 8),
        };
        var ham = HamburgerButton();
        g.Add(ham, 0, 0);
        Grid.SetRowSpan(ham, 2);
        g.Add(logo, 1, 0);
        Grid.SetRowSpan(logo, 2);
        title.VerticalOptions = LayoutOptions.Center;
        g.Add(title, 2, 0);
        g.Add(_pillBox, 3, 0);
        g.Add(status, 2, 1);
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
                    new Span { Text = (back == "Menu" ? "" : "‹  ") + back.ToUpperInvariant(), TextColor = Ui.Accent, FontFamily = Ui.FontHudBold, FontSize = 18, CharacterSpacing = 1.5 },
                    new Span { Text = "  /  ", TextColor = Ui.Accent, FontFamily = Ui.FontHudBold, FontSize = 18 },
                    new Span { Text = title.ToUpperInvariant(), TextColor = Ui.Text, FontFamily = Ui.FontHudBold, FontSize = 18, CharacterSpacing = 1.5 },
                }
            },
            VerticalOptions = LayoutOptions.Center, LineBreakMode = LineBreakMode.TailTruncation,
        };
        // Telas abertas pelo menu ("MENU / PERFIS"): tocar na trilha abre o menu; as outras voltam
        trail.GestureRecognizers.Add(new TapGestureRecognizer { Command = new Command(async () => { if (back == "Menu") await OpenMenuAsync(); else await GoBackAsync(); }) });
        var g = new Grid { ColumnDefinitions = { new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto) }, ColumnSpacing = 12, Padding = new Thickness(14, 10, 16, 10) };
        g.Add(HamburgerButton(), 0, 0);
        g.Add(trail, 1, 0);
        g.Add(new HorizontalStackLayout { Spacing = 0, VerticalOptions = LayoutOptions.Center, Children = { _dot } }, 2, 0);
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
#if ANDROID
        if (_land) SystemBars.Show(false);
#endif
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

    // ---------- Horizontal e DeX ----------

    /// <summary>Tela que vira tela cheia na horizontal (sem cabeçalho nem barras do Android).</summary>
    protected virtual bool ImmersiveLandscape => false;
    bool _land;
    double _wide = -1;

    protected override void OnSizeAllocated(double width, double height)
    {
        base.OnSizeAllocated(width, height);
        if (width <= 0 || height <= 0) return;
        // DeX, monitor ou celular deitado: conteúdo centralizado com largura boa de ler, em vez de esticado
        double max = width > 1000 ? 1000 : -1;
        if (max != _wide)
        {
            _wide = max;
            Body.MaximumWidthRequest = max > 0 ? max : double.PositiveInfinity;
            Body.HorizontalOptions = max > 0 ? LayoutOptions.Center : LayoutOptions.Fill;
        }
        bool land = ImmersiveLandscape && width > height;
        if (land == _land) return;
        _land = land;
        Header.IsVisible = !land;
#if ANDROID
        SystemBars.Show(!land);
#endif
        OnLandscape(land, height);
    }

    /// <summary>Entrou ou saiu da tela cheia na horizontal (height = altura disponível).</summary>
    protected virtual void OnLandscape(bool landscape, double height) { }

    protected override void OnDisappearing()
    {
#if ANDROID
        if (_land) SystemBars.Show(true);
#endif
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

    string? _noticeText, _bannerKey = "";

    protected void SetNotice(string? text)
    {
        if (text == _noticeText) return; // mesmo aviso: não refaz as views (cada troca refaz o layout da tela)
        _noticeText = text;
        _notice.Content = text == null ? null : new ContentView { Margin = new Thickness(0, 4, 0, 6), Content = Ui.Card(Ui.Sub(text), 12, Ui.Warn) };
    }

    /// <summary>Troca a faixa de alerta só quando o texto muda.</summary>
    void SetBanner(string? key, Func<View>? make)
    {
        if (key == _bannerKey) return;
        _bannerKey = key;
        _banner.Content = make?.Invoke();
    }

    readonly Dictionary<VisualElement, string> _listKeys = new();

    /// <summary>
    /// A lista precisa ser refeita? Só quando o conteúdo mudou: refazer views a cada consulta (2 a 6 s)
    /// refazia o layout da tela inteira e dava travadinhas na rolagem.
    /// </summary>
    protected bool ListChanged(VisualElement list, string key)
    {
        if (_listKeys.TryGetValue(list, out var old) && old == key) return false;
        _listKeys[list] = key;
        return true;
    }

    /// <summary>" · LINUX" quando o PC informa o sistema (Windows e Linux no mesmo PC).</summary>
    static string OsTag => ConnectionStore.CurrentOs is { } os ? " · " + os.ToUpperInvariant() : "";

    void OnChanged()
    {
        var live = LiveService.Instance;
        var s = live.Status;
        string pc = s?.Name is { Length: > 0 } n ? n : ConnectionStore.Name;
        switch (live.State)
        {
            case LinkState.Online:
                _dot.Fill = s?.Paused == true ? Ui.Warn : Ui.Good;
                _link.Text = (s?.Paused == true ? "PAUSADO" : "ONLINE") + $" · {pc.ToUpperInvariant()}{OsTag} · {(live.Away ? "FORA DE CASA" : ConnectionStore.Host)}";
                break;
            case LinkState.Connecting:
                _dot.Fill = Ui.SubText;
                _link.Text = $"CONECTANDO A {pc.ToUpperInvariant()}{OsTag}…";
                break;
            default:
                _dot.Fill = live.Searching ? Ui.Warn : Ui.Danger;
                _link.Text = (live.Searching ? "PROCURANDO" : "SEM CONEXÃO") + $" · {pc.ToUpperInvariant()}{OsTag}";
                break;
        }
        _pill.Text = (s?.Paused == true || s?.ActiveProfile?.StartsWith("BIOS", StringComparison.OrdinalIgnoreCase) == true ? "BIOS"
            : s?.ActiveProfile is { Length: > 0 } p ? p : "--").ToUpperInvariant();
        _pillBox.Stroke = s?.Paused == true ? Ui.Warn : Ui.Accent;
        _pill.TextColor = s?.Paused == true ? Ui.Warn : Ui.Accent;

        if (s?.SafetyActive == true)
            SetBanner("safety", () => Ui.Banner("⚠ Modo de segurança: temperatura alta, ventoinhas no máximo."));
        else if (s?.Fans.FirstOrDefault(f => f.Alert) is { } stopped)
        {
            string text = $"⚠ Alerta em {stopped.Name}: {stopped.Status}";
            SetBanner("fan:" + text, () => Ui.Banner(text));
        }
        else if (live.State == LinkState.Offline)
        {
            string err = live.LastError ?? "O PC não respondeu.";
            var found = live.Unpaired;
            SetBanner($"off:{err}|{found?.Host}:{found?.Info.Id}", () => OfflineCard(err, found));
            // Só a linha de baixo muda durante a busca (sem refazer o cartão)
            if (_offLine != null)
                _offLine.Text = live.Searching ? "Procurando o PC na rede…"
                    : "O app tenta de novo sozinho e acha o PC se o IP mudar ou se ele estiver no outro sistema (Windows/Linux).";
        }
        else
            SetBanner(null, null);

        if (MenuOpen) _menu?.Render();
        if (s != null) Render(s);
    }

    Label? _offLine;

    /// <summary>Cartão "sem conexão": o porquê em português, a busca automática e os botões Tentar agora / Parear.</summary>
    View OfflineCard(string error, FoundPc? unpaired)
    {
        _offLine = Ui.Sub("", 12.5);
        var retry = Ui.Outline("Tentar agora");
        retry.Clicked += (_, _) =>
        {
            var live = LiveService.Instance;
            if (live.Running) live.RetryNow(); else _ = live.StartAsync();
        };
        var stack = new VerticalStackLayout { Spacing = 6, Children = { Ui.Sub(error, 14), _offLine } };
        var buttons = new Grid { ColumnDefinitions = { new(GridLength.Star) }, ColumnSpacing = 10, Margin = new Thickness(0, 6, 0, 0) };
        buttons.Add(retry, 0, 0);
        if (unpaired == null && !ConnectionStore.PhoneOnWifi())
        {
            var away = Ui.Outline("Fora de casa");
            away.TextColor = Ui.Teal;
            away.BorderColor = Ui.Teal;
            away.Clicked += async (_, _) => await Shell.Current.GoToAsync("//mais/fora");
            buttons.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
            buttons.Add(away, 1, 0);
        }
        if (unpaired != null)
        {
            var pair = Ui.Outline("Parear " + unpaired.Info.Name);
            pair.TextColor = Ui.Accent;
            pair.BorderColor = Ui.Accent;
            pair.Clicked += (_, _) => App.ShowPairFor(unpaired);
            buttons.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
            buttons.Add(pair, 1, 0);
        }
        stack.Add(buttons);
        return new ContentView { Margin = new Thickness(0, 0, 0, 8), Content = Ui.Card(stack, padding: 12, accent: Ui.Danger) };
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

    // ---------- Peças comuns das telas do menu ----------

    /// <summary>Linha com título, explicação e um controle à direita (chave, botão de escolha).</summary>
    protected static Grid RowOf(string title, View? hint, View right)
    {
        var g = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto) }, ColumnSpacing = 12, Padding = new Thickness(0, 8) };
        var left = new VerticalStackLayout { VerticalOptions = LayoutOptions.Center, Children = { Ui.Bold(title, 17) } };
        if (hint != null) left.Add(hint);
        g.Add(left, 0, 0);
        right.VerticalOptions = LayoutOptions.Center;
        g.Add(right, 1, 0);
        return g;
    }

    protected static Grid RowOf(string title, string? hint, View right) => RowOf(title, hint == null ? null : Ui.Sub(hint, 14), right);

    protected static BoxView Line() => new() { HeightRequest = 1, Color = Ui.Border, Margin = new Thickness(0, 4) };

    protected static Switch NewSwitch(bool on, Color? color = null) => new() { IsToggled = on, OnColor = color ?? Ui.Accent, ThumbColor = Ui.Text };

    /// <summary>Botão de escolha "85 °C ▾" (abre uma lista).</summary>
    protected static Button PickButton(string text, Color? color = null)
    {
        var c = color ?? Ui.Accent;
        return new Button
        {
            Text = text.ToUpperInvariant() + "  ▾", FontFamily = Ui.FontHudBold, FontSize = 14, CharacterSpacing = 1.3, CornerRadius = 4,
            BorderWidth = 1.5, BorderColor = c, TextColor = c, BackgroundColor = c.WithAlpha(0.07f), Padding = new Thickness(12, 2),
            HeightRequest = 42, MinimumHeightRequest = 42, MaximumWidthRequest = 190, LineBreakMode = LineBreakMode.TailTruncation,
        };
    }

    /// <summary>Etiqueta "ATIVO", "BOA", "NOVO".</summary>
    protected static Border Badge(string text, Color color) => new()
    {
        StrokeThickness = 0, BackgroundColor = color, StrokeShape = new RoundRectangle { CornerRadius = 3 }, Padding = new Thickness(8, 3),
        VerticalOptions = LayoutOptions.Center, HorizontalOptions = LayoutOptions.End,
        Content = new Label { Text = text.ToUpperInvariant(), FontFamily = Ui.FontHudBold, FontSize = 12, CharacterSpacing = 1.4, TextColor = Ui.OnAccent },
    };

    /// <summary>Botão cheio colorido (ATIVAR, LIGAR O PC).</summary>
    protected static Button Solid(string text, Color color) => new()
    {
        Text = text.ToUpperInvariant(), FontFamily = Ui.FontHudBold, FontSize = 15, CharacterSpacing = 2, CornerRadius = 4,
        BackgroundColor = color, TextColor = Ui.OnAccent, HeightRequest = 50, MinimumHeightRequest = 50,
    };

    /// <summary>Linha "nome ........ valor" (para listas de cartão).</summary>
    protected static Grid KeyValue(string key, string value, Color? valueColor = null, bool mono = true)
    {
        var g = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto) }, ColumnSpacing = 10, Padding = new Thickness(0, 7) };
        g.Add(new Label { Text = key, FontFamily = Ui.FontBody, FontSize = 16, TextColor = Ui.Text, VerticalOptions = LayoutOptions.Center, LineBreakMode = LineBreakMode.TailTruncation }, 0, 0);
        g.Add(new Label { Text = value, FontFamily = mono ? Ui.FontMono : Ui.FontBody, FontSize = 15, TextColor = valueColor ?? Ui.Text, VerticalOptions = LayoutOptions.Center, HorizontalTextAlignment = TextAlignment.End }, 1, 0);
        return g;
    }
}
