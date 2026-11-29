using ControleVentoinhasMobile.Pages;
using ControleVentoinhasMobile.Services;

namespace ControleVentoinhasMobile;

public partial class App : Application
{
    public App() => InitializeComponent();

    protected override Window CreateWindow(IActivationState? activationState)
    {
        UserAppTheme = AppTheme.Dark;
        Page start = ConnectionStore.HasPc ? new AppShell() : new NavigationPage(new ConnectPage());
        if (ConnectionStore.HasPc) _ = LiveService.Instance.StartAsync();
        DeviceDisplay.Current.KeepScreenOn = ConnectionStore.KeepScreenOn;
        AppUpdater.OnStart();
        BackgroundMonitor.Sync();
        return new Window(start);
    }

    protected override void OnSleep()
    {
        // Com os alertas em segundo plano ligados, a conexão continua (o serviço do Android segura o app)
        if (!ConnectionStore.BackgroundWanted) LiveService.Instance.Stop();
        AppUpdater.OnSleep();
    }

    protected override void OnResume()
    {
        AppUpdater.OnResume();
        BackgroundMonitor.Sync();
        if (ConnectionStore.HasPc && Windows.FirstOrDefault()?.Page is Shell && !LiveService.Instance.Running)
            _ = LiveService.Instance.StartAsync();
    }

    static void SetRoot(Page page)
    {
        if (Current?.Windows.FirstOrDefault() is { } w) w.Page = page;
    }

    /// <summary>Depois de parear: abre o painel.</summary>
    public static void ShowMain()
    {
        _ = LiveService.Instance.StartAsync();
        SetRoot(new AppShell());
    }

    /// <summary>Volta para a escolha de PC (ex.: usuário desconectou).</summary>
    public static void ShowConnect()
    {
        LiveService.Instance.Stop();
        SetRoot(new NavigationPage(new ConnectPage()));
    }

    /// <summary>Link cventoinhas://pair?... (QR lido pela câmera do próprio celular).</summary>
    public static void HandlePairLink(string? uri)
    {
        if (!QrPairing.TryParse(uri, out var qr)) return;
        LiveService.Instance.Stop();
        var nav = new NavigationPage(new ConnectPage());
        SetRoot(nav);
        _ = nav.PushAsync(new QrScanPage(qr));
    }

    /// <summary>Token recusado: pede o código de novo para o mesmo PC.</summary>
    public static void ShowPairing(string? reason)
    {
        if (Current?.Windows.FirstOrDefault()?.Page is NavigationPage) return; // já está no fluxo de conexão
        LiveService.Instance.Stop();
        var nav = new NavigationPage(new ConnectPage());
        SetRoot(nav);
        _ = nav.PushAsync(new PairPage(ConnectionStore.Host, ConnectionStore.Port, ConnectionStore.Name, reason));
    }
}
