using ControleVentoinhasMobile.Pages;
using ControleVentoinhasMobile.Services;

namespace ControleVentoinhasMobile;

public partial class App : Application
{
    public App()
    {
        CrashLog.Install();
        InitializeComponent();
        // Cores de fundo (preto puro ou o azul-escuro de antes) para os estilos
        Resources["Back"] = Views.Ui.Back;
        Resources["Bar"] = Views.Ui.Bar;
        Resources["Surface"] = Views.Ui.Surface;
        Resources["Surface2"] = Views.Ui.Surface2;
        // Trocou sozinho de PC ou de sistema (Windows/Linux no mesmo PC): aviso curto, sem travar a tela
        LiveService.Instance.Switched += msg => Views.Ui.Snack(msg);
    }

    protected override Window CreateWindow(IActivationState? activationState)
    {
        UserAppTheme = AppTheme.Dark;
        Page start = ConnectionStore.HasPc ? new AppShell() : new NavigationPage(new ConnectPage());
        if (ConnectionStore.HasPc) _ = LiveService.Instance.StartAsync();
        DeviceDisplay.Current.KeepScreenOn = ConnectionStore.KeepScreenOn;
        AppUpdater.OnStart();
        BackgroundMonitor.Sync();
        var window = new Window(start);
        // Depois que a tela abrir: relatório do último fechamento por erro, se houver
        window.Created += (_, _) => window.Dispatcher.DispatchDelayed(TimeSpan.FromSeconds(1.5), () =>
        {
            if (window.Page is { } p) _ = CrashLog.OfferAsync(p);
        });
        return window;
    }

    protected override void OnSleep()
    {
        // Com os alertas em segundo plano ligados, a conexão continua (o serviço do Android segura o app)
        if (!ConnectionStore.BackgroundWanted) LiveService.Instance.Stop();
        else LiveService.Instance.Background = true;   // só alertas: 1 leitura a cada 5 s
        AppUpdater.OnSleep();
    }

    protected override void OnResume()
    {
        LiveService.Instance.Background = false;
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
        bool isGuest = QrPairing.TryParseGuest(uri, out var guest);
        if (!isGuest && !QrPairing.TryParse(uri, out var qr)) return;
        LiveService.Instance.Stop();
        var nav = new NavigationPage(new ConnectPage());
        SetRoot(nav);
        _ = nav.PushAsync(isGuest ? new QrScanPage(null, guest) : new QrScanPage(QrPairing.TryParse(uri, out var q2) ? q2 : null));
    }

    /// <summary>Token recusado: pede o código para quem está respondendo no endereço (o mesmo PC ou o outro sistema dele).</summary>
    public static void ShowPairing(string? reason)
    {
        if (Current?.Windows.FirstOrDefault()?.Page is NavigationPage) return; // já está no fluxo de conexão
        var live = LiveService.Instance;
        var (host, port, name) = live.PairTarget ?? (ConnectionStore.Host, ConnectionStore.Port, ConnectionStore.Name);
        live.Stop();
        var nav = new NavigationPage(new ConnectPage());
        SetRoot(nav);
        _ = nav.PushAsync(new PairPage(host, port, name, reason));
    }

    /// <summary>Parear com um PC achado na rede (ex.: o outro sistema do PC, que ainda não conhece este celular).</summary>
    public static void ShowPairFor(FoundPc pc)
    {
        LiveService.Instance.Stop();
        var nav = new NavigationPage(new ConnectPage());
        SetRoot(nav);
        string who = pc.Info.Os is { Length: > 0 } os ? $"{pc.Info.Name} ({os})" : pc.Info.Name;
        _ = nav.PushAsync(new PairPage(pc.Host, pc.Port, pc.Info.Name,
            $"{who} ainda não conhece este celular. Pareie uma vez: depois o app troca sozinho para o sistema que estiver ligado."));
    }
}
