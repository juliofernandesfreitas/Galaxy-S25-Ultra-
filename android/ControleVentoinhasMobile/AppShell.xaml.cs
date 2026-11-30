using ControleVentoinhasMobile.Pages;

namespace ControleVentoinhasMobile;

public partial class AppShell : Shell
{
    public AppShell()
    {
        InitializeComponent();
        Routing.RegisterRoute("graficos", typeof(ChartsPage));
        Routing.RegisterRoute("sessoes", typeof(SessionsPage));
        Routing.RegisterRoute("overclock", typeof(OverclockPage));
        Routing.RegisterRoute("jogo", typeof(GamePage));
        Routing.RegisterRoute("ia", typeof(AiPage));
        Routing.RegisterRoute("config", typeof(SettingsPage));
        Routing.RegisterRoute("desempenho", typeof(PerformancePage));
        Routing.RegisterRoute("discos", typeof(DisksPage));
        Routing.RegisterRoute("perfis", typeof(ProfilesPage));
        Routing.RegisterRoute("alertas", typeof(AlertsPage));
        Routing.RegisterRoute("ligar", typeof(PowerPage));
        Routing.RegisterRoute("pcs", typeof(PcsPage));
        Routing.RegisterRoute("gabinete", typeof(GabinetePage));
    }
}
