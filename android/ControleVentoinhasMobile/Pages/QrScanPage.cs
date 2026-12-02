using ControleVentoinhasMobile.Services;
using ControleVentoinhasMobile.Views;
using Microsoft.Maui.Controls.Shapes;
using ZXing.Net.Maui;
using ZXing.Net.Maui.Controls;

namespace ControleVentoinhasMobile.Pages;

/// <summary>Lê o QR code da tela Celular do PC e pareia sem digitar nada.</summary>
public sealed class QrScanPage : ContentPage
{
    readonly CameraBarcodeReaderView _camera;
    readonly Label _status = new() { TextColor = Colors.White, FontSize = 15, HorizontalTextAlignment = TextAlignment.Center };
    readonly ActivityIndicator _busy = new() { IsRunning = false, IsVisible = false, Color = Colors.White };
    bool _handling;
    QrPayload? _preset;
    GuestPayload? _presetGuest;

    /// <param name="preset">QR já lido fora do app (link cventoinhas:// aberto pela câmera do celular).</param>
    /// <param name="guest">QR de visita lido fora do app.</param>
    public QrScanPage(QrPayload? preset = null, GuestPayload? guest = null)
    {
        _preset = preset;
        _presetGuest = guest;
        Title = "Ler QR code";
        BackgroundColor = Colors.Black;

        _camera = new CameraBarcodeReaderView
        {
            Options = new BarcodeReaderOptions
            {
                Formats = BarcodeFormat.QrCode,
                AutoRotate = true,
                Multiple = false,
                TryHarder = false,
            },
            IsDetecting = false,
        };
        _camera.BarcodesDetected += OnDetected;

        var frame = new Border
        {
            WidthRequest = 250, HeightRequest = 250, Stroke = Ui.Accent, StrokeThickness = 3,
            StrokeShape = new RoundRectangle { CornerRadius = 20 }, BackgroundColor = Colors.Transparent,
            HorizontalOptions = LayoutOptions.Center, VerticalOptions = LayoutOptions.Center, InputTransparent = true,
        };

        var bottom = new Border
        {
            BackgroundColor = Color.FromRgba(0, 0, 0, 0.65), StrokeThickness = 0,
            StrokeShape = new RoundRectangle { CornerRadius = 16 },
            Padding = new Thickness(16, 12), Margin = new Thickness(16, 0, 16, 28),
            VerticalOptions = LayoutOptions.End,
            Content = new VerticalStackLayout { Spacing = 8, Children = { _busy, _status } }
        };
        ShowHint();

        Content = new Grid { Children = { _camera, frame, bottom } };
    }

    void ShowHint() => _status.Text = "No PC, abra Configurações → Celular e aponte a câmera para o QR code.";

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        if (_presetGuest is { } pg)
        {
            _presetGuest = null;
            _handling = true;
            await ConnectGuestAsync(pg);
            return;
        }
        if (_preset is { } pre)
        {
            _preset = null;
            _handling = true;
            await PairAsync(pre);
            return;
        }
        await StartCameraAsync();
    }

    async Task StartCameraAsync()
    {
        var st = await Permissions.CheckStatusAsync<Permissions.Camera>();
        if (st != PermissionStatus.Granted) st = await Permissions.RequestAsync<Permissions.Camera>();
        if (st != PermissionStatus.Granted)
        {
            _status.Text = "Sem permissão para usar a câmera. Libere em Configurações do Android → Apps → Ventoinhas → Permissões, ou volte e digite o código.";
            return;
        }
        _handling = false;
        _camera.IsDetecting = true;
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        _camera.IsDetecting = false;
    }

    void OnDetected(object? sender, BarcodeDetectionEventArgs e)
    {
        var text = e.Results?.FirstOrDefault()?.Value;
        if (_handling || text == null) return;
        _handling = true;
        MainThread.BeginInvokeOnMainThread(async () => await HandleAsync(text));
    }

    async Task HandleAsync(string text)
    {
        _camera.IsDetecting = false;
        if (QrPairing.TryParseGuest(text, out var guest))
        {
            try { HapticFeedback.Default.Perform(HapticFeedbackType.Click); } catch { }
            await ConnectGuestAsync(guest);
            return;
        }
        if (!QrPairing.TryParse(text, out var qr))
        {
            _status.Text = "Esse QR code não é da Central do PC. Use o que aparece no PC em Configurações → Celular.";
            await ResumeAsync();
            return;
        }
        try { HapticFeedback.Default.Perform(HapticFeedbackType.Click); } catch { }
        await PairAsync(qr);
    }

    /// <summary>Visita: o QR já traz o token (sem código de 6 dígitos). Só vê o PC e troca o perfil.</summary>
    async Task ConnectGuestAsync(GuestPayload g)
    {
        _busy.IsRunning = _busy.IsVisible = true;
        _status.Text = $"Entrando como visita em {g.Name}…";
        try
        {
            if (g.Expires is { } exp && exp < DateTime.Now)
                throw new ApiException(null, "Esse QR de visita já venceu. Peça um novo ao dono do PC.");
            string? host = await QrPairing.FindGuestHostAsync(g)
                ?? throw new ApiException(null, $"Não consegui falar com {g.Name}. Confira se você está no Wi‑Fi do PC (ou com o Tailscale ligado).");
            // Confere o token antes de guardar
            var probe = new ApiClient(host, g.Port, g.Token);
            await probe.GetStatusAsync();
            await ConnectionStore.SaveAsync(host, g.Port, g.Name, g.Token, g.Id ?? probe.ServerId, g.Os ?? probe.ServerOs, g.PcId ?? probe.ServerPcId, g.Expires ?? DateTime.Now.AddHours(1));
            App.ShowMain();
        }
        catch (ApiException ex)
        {
            _busy.IsRunning = _busy.IsVisible = false;
            _status.Text = ex.Unauthorized ? "Esse acesso de visita acabou ou foi revogado. Peça um QR novo." : ex.Message;
            await ResumeAsync();
        }
    }

    async Task PairAsync(QrPayload qr)
    {
        _busy.IsRunning = _busy.IsVisible = true;
        _status.Text = $"Pareando com {qr.Name}…";
        try
        {
            var (host, r) = await QrPairing.PairAsync(qr, ConnectionStore.DeviceName);
            await ConnectionStore.SaveAsync(host, qr.Port, string.IsNullOrEmpty(r.Name) ? qr.Name : r.Name, r.Token, r.Id ?? qr.Id, r.Os ?? qr.Os, r.PcId);
            App.ShowMain();
        }
        catch (ApiException ex)
        {
            _busy.IsRunning = _busy.IsVisible = false;
            _status.Text = ex.Status == System.Net.HttpStatusCode.Unauthorized
                ? "O código desse QR já foi usado ou mudou. Olhe o QR novo na tela do PC."
                : ex.Message;
            await ResumeAsync();
        }
    }

    async Task ResumeAsync()
    {
        await Task.Delay(2500);
        if (!IsLoaded) return;
        ShowHint();
        await StartCameraAsync();
    }
}
