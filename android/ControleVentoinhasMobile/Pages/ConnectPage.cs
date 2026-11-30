using ControleVentoinhasMobile.Services;
using ControleVentoinhasMobile.Views;

namespace ControleVentoinhasMobile.Pages;

/// <summary>Escolha do PC: procura na rede (UDP) ou endereço digitado.</summary>
public sealed class ConnectPage : ContentPage
{
    readonly VerticalStackLayout _list = new() { Spacing = 0 };
    readonly Label _searchLabel = Ui.Sub("Procurando PCs na rede…", 14);
    readonly ActivityIndicator _spinner = new() { IsRunning = true, WidthRequest = 22, HeightRequest = 22 };
    readonly Button _searchAgain = Ui.Outline("Procurar de novo");
    readonly Entry _address = new() { Placeholder = "Ex.: 192.168.0.15", Keyboard = Keyboard.Url, FontSize = 16 };
    readonly Label _error = new() { TextColor = Ui.Danger, FontSize = 13, IsVisible = false };
    readonly HashSet<string> _shown = new();
    CancellationTokenSource? _cts;
    bool _connecting;

    public ConnectPage()
    {
        Title = "Conectar";
        NavigationPage.SetHasNavigationBar(this, false);

        _searchAgain.Clicked += (_, _) => StartSearch();
        var scan = new Button { Text = "📷  LER QR CODE DO PC", HeightRequest = 54, Margin = new Thickness(0, 14, 0, 0) };
        scan.Clicked += async (_, _) => await Navigation.PushAsync(new QrScanPage());
        var connectBtn = new Button { Text = "Conectar" };
        connectBtn.Clicked += async (_, _) => await ConnectTypedAsync();
        _address.Completed += async (_, _) => await ConnectTypedAsync();

        var searching = new HorizontalStackLayout { Spacing = 10, Children = { _spinner, _searchLabel }, Margin = new Thickness(4, 6) };

        var manual = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto) }, ColumnSpacing = 8 };
        manual.Add(Ui.Card(_address, padding: 4), 0, 0);
        manual.Add(connectBtn, 1, 0);

        Content = new ScrollView
        {
            Content = new VerticalStackLayout
            {
                Padding = new Thickness(18, 36, 18, 24),
                Spacing = 6,
                Children =
                {
                    new Image { Source = "logo_ventoinha.png", WidthRequest = 64, HeightRequest = 64, HorizontalOptions = LayoutOptions.Start },
                    Ui.Bold("CENTRAL DO PC", 30),
                    new UpdateCard(),
                    Ui.Sub("O celular e o PC precisam estar no mesmo Wi‑Fi, e no PC a opção Configurações → Celular → \"Permitir controlar pelo celular\" precisa estar ligada.", 14),
                    scan,
                    Ui.Sub("O jeito mais fácil: lê o QR code da tela Celular do PC e pareia sozinho.", 12),
                    Ui.Section("Ou escolha um PC encontrado na rede"),
                    _list,
                    searching,
                    _searchAgain,
                    Ui.Section("Ou digite o endereço do PC"),
                    manual,
                    Ui.Sub("O endereço aparece no PC em Configurações → Celular.", 12),
                    _error,
                }
            }
        };
        Content = Ui.WithGrid(Content);
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        if (ConnectionStore.HasPc && string.IsNullOrEmpty(_address.Text))
            _address.Text = ConnectionStore.Port == Discovery.DefaultPort
                ? ConnectionStore.Host : $"{ConnectionStore.Host}:{ConnectionStore.Port}";
        StartSearch();
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        _cts?.Cancel();
    }

    void StartSearch()
    {
        _cts?.Cancel();
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        _spinner.IsRunning = _spinner.IsVisible = true;
        _searchLabel.Text = "Procurando PCs na rede…";
        _searchAgain.IsVisible = false;

        _ = Task.Run(async () =>
        {
            var found = await Discovery.FindAsync(TimeSpan.FromSeconds(3),
                pc => MainThread.BeginInvokeOnMainThread(() => AddPc(pc)), ct);
            if (ct.IsCancellationRequested) return;
            MainThread.BeginInvokeOnMainThread(() =>
            {
                _spinner.IsRunning = _spinner.IsVisible = false;
                _searchLabel.Text = _shown.Count == 0
                    ? "Nenhum PC respondeu. Confira o Wi‑Fi e se a opção do celular está ligada no PC, ou digite o endereço abaixo."
                    : "";
                _searchAgain.IsVisible = true;
            });
        });
    }

    void AddPc(DiscoveredPc pc)
    {
        if (!_shown.Add(pc.Host)) return;
        var icon = new Border
        {
            WidthRequest = 42, HeightRequest = 42, BackgroundColor = Ui.Surface2, StrokeThickness = 0,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 12 },
            Content = new Label { Text = "🖥", FontSize = 20, HorizontalOptions = LayoutOptions.Center, VerticalOptions = LayoutOptions.Center }
        };
        bool paired = pc.Id != null && ConnectionStore.FindById(pc.Id) != null;
        var texts = new VerticalStackLayout
        {
            VerticalOptions = LayoutOptions.Center,
            Children =
            {
                Ui.Bold(pc.Os is { Length: > 0 } os ? $"{pc.Name} · {os}" : pc.Name),
                Ui.Sub($"{pc.Host} · versão {pc.Version}" + (paired ? " · já pareado" : ""), 12.5),
            }
        };
        var grid = new Grid { ColumnDefinitions = { new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto) }, ColumnSpacing = 14 };
        grid.Add(icon, 0, 0);
        grid.Add(texts, 1, 0);
        grid.Add(new Label { Text = "›", FontSize = 26, TextColor = Ui.Accent, VerticalOptions = LayoutOptions.Center }, 2, 0);
        var card = Ui.Card(grid);
        card.Margin = new Thickness(0, 0, 0, 10);
        var tap = new TapGestureRecognizer();
        tap.Tapped += async (_, _) => await ConnectAsync(pc.Host, pc.Port);
        card.GestureRecognizers.Add(tap);
        _list.Add(card);
    }

    async Task ConnectTypedAsync()
    {
        if (!Discovery.TryParseAddress(_address.Text ?? "", out var host, out var port))
        {
            ShowError("Endereço inválido. Use algo como 192.168.0.15 ou 192.168.0.15:5577.");
            return;
        }
        await ConnectAsync(host, port);
    }

    async Task ConnectAsync(string host, int port)
    {
        if (_connecting) return;
        _connecting = true;
        _error.IsVisible = false;
        try
        {
            var api = new ApiClient(host, port);
            var info = await api.GetInfoAsync();
            if (info.App != "ControleVentoinhas")
            {
                ShowError("Esse endereço não é da Central do PC.");
                return;
            }
            if (!info.PairingRequired)
            {
                await ConnectionStore.SaveAsync(host, port, info.Name, null, info.Id, info.Os);
                App.ShowMain();
                return;
            }
            // Já pareado com este sistema (ex.: o PC mudou de IP ou voltou para o Windows): usa o pareamento guardado
            if (info.Id != null && ConnectionStore.FindById(info.Id) is { } saved && await ConnectionStore.TokenForAsync(saved) is { } token)
            {
                try
                {
                    await new ApiClient(host, port, token).GetStatusAsync();
                    await ConnectionStore.SwitchToAsync(saved, host, port);
                    App.ShowMain();
                    return;
                }
                catch (ApiException ex) when (ex.Unauthorized) { /* o PC esqueceu este celular: pareia de novo */ }
            }
            await Navigation.PushAsync(new PairPage(host, port, info.Name, null));
        }
        catch (Exception ex) { ShowError(ex.Message); }
        finally { _connecting = false; }
    }

    void ShowError(string msg) { _error.Text = msg; _error.IsVisible = true; }
}
