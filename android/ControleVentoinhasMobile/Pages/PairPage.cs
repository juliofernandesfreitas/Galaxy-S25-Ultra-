using ControleVentoinhasMobile.Services;
using ControleVentoinhasMobile.Views;

namespace ControleVentoinhasMobile.Pages;

/// <summary>Digita o código de 6 dígitos que aparece no PC.</summary>
public sealed class PairPage : ContentPage
{
    readonly string _host;
    readonly int _port;
    readonly string _name;
    readonly Entry _code = new()
    {
        Placeholder = "000000", Keyboard = Keyboard.Numeric, MaxLength = 6, FontSize = 34,
        HorizontalTextAlignment = TextAlignment.Center, FontFamily = "Hud", CharacterSpacing = 8
    };
    readonly Button _pair = new() { Text = "Parear", IsEnabled = false };
    readonly Label _error = new() { TextColor = Ui.Danger, FontSize = 13, IsVisible = false };
    readonly ActivityIndicator _busy = new() { IsRunning = false, IsVisible = false };

    public PairPage(string host, int port, string name, string? reason)
    {
        _host = host; _port = port; _name = name;
        Title = "Parear";

        _code.TextChanged += (_, e) =>
        {
            var digits = new string((e.NewTextValue ?? "").Where(char.IsDigit).ToArray());
            if (digits != e.NewTextValue) { _code.Text = digits; return; }
            _pair.IsEnabled = digits.Length == 6;
            _error.IsVisible = false;
            if (digits.Length == 6) _ = PairAsync();
        };
        _code.Completed += async (_, _) => await PairAsync();
        _pair.Clicked += async (_, _) => await PairAsync();

        var layout = new VerticalStackLayout
        {
            Padding = new Thickness(18, 20, 18, 24),
            Spacing = 8,
            Children =
            {
                Ui.Bold($"Parear com {name}", 22),
                Ui.Sub($"{host}:{port}", 13),
            }
        };
        if (!string.IsNullOrEmpty(reason))
            layout.Add(Ui.Banner(reason));
        layout.Add(Ui.Sub("No PC, abra Configurações → Celular e digite aqui o código de 6 dígitos que aparece lá. Cada código vale para um celular só.", 14));
        layout.Add(new BoxView { HeightRequest = 10, Color = Colors.Transparent });
        layout.Add(Ui.Card(_code, padding: 6));
        layout.Add(_error);
        layout.Add(_busy);
        layout.Add(_pair);
        var scan = Ui.Outline("📷  Ler o QR code em vez de digitar");
        scan.Clicked += async (_, _) => await Navigation.PushAsync(new QrScanPage());
        layout.Add(scan);
        Content = new ScrollView { Content = layout };
        Content = Ui.WithGrid(Content);
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        _code.Focus();
    }

    bool _running;
    async Task PairAsync()
    {
        string code = _code.Text ?? "";
        if (_running || code.Length != 6) return;
        _running = true;
        _pair.IsEnabled = false;
        _busy.IsRunning = _busy.IsVisible = true;
        try
        {
            var api = new ApiClient(_host, _port);
            var r = await api.PairAsync(code, ConnectionStore.DeviceName);
            await ConnectionStore.SaveAsync(_host, _port, string.IsNullOrEmpty(r.Name) ? _name : r.Name, r.Token, r.Id, r.Os, r.PcId);
            App.ShowMain();
        }
        catch (ApiException ex)
        {
            _error.Text = ex.Status == System.Net.HttpStatusCode.Unauthorized
                ? "Código errado. Confira o código mostrado no PC."
                : ex.Message;
            _error.IsVisible = true;
            _code.Text = "";
            _code.Focus();
        }
        finally
        {
            _running = false;
            _busy.IsRunning = _busy.IsVisible = false;
            _pair.IsEnabled = (_code.Text ?? "").Length == 6;
        }
    }
}
