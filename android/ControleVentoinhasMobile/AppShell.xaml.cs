using ControleVentoinhasMobile.Pages;

namespace ControleVentoinhasMobile;

public partial class AppShell : Shell
{
    public AppShell()
    {
        InitializeComponent();
        Loaded += (_, _) => _ = PrewarmTabsAsync();
        Routing.RegisterRoute("graficos", typeof(ChartsPage));
        Routing.RegisterRoute("sessoes", typeof(SessionsPage));
        Routing.RegisterRoute("overclock", typeof(OverclockPage));
        Routing.RegisterRoute("jogo", typeof(GamePage));
        Routing.RegisterRoute("ia", typeof(AiPage));
        Routing.RegisterRoute("config", typeof(SettingsPage));
        Routing.RegisterRoute("desempenho", typeof(PerformancePage));
        Routing.RegisterRoute("desempenhoplus", typeof(DesempenhoPlusPage));
        Routing.RegisterRoute("discos", typeof(DisksPage));
        Routing.RegisterRoute("linha", typeof(TimelinePage));
        Routing.RegisterRoute("saude", typeof(SaudePage));
        Routing.RegisterRoute("silencio", typeof(SilencioPage));
        Routing.RegisterRoute("perfis", typeof(ProfilesPage));
        Routing.RegisterRoute("alertas", typeof(AlertsPage));
        Routing.RegisterRoute("ligar", typeof(PowerPage));
        Routing.RegisterRoute("pcs", typeof(PcsPage));
        Routing.RegisterRoute("gabinete", typeof(GabinetePage));
        Routing.RegisterRoute("processos", typeof(ProcessesPage));
        Routing.RegisterRoute("voz", typeof(VoicePage));
        Routing.RegisterRoute("rgb", typeof(RgbPage));
        Routing.RegisterRoute("fora", typeof(AwayPage));
        Routing.RegisterRoute("diagnostico", typeof(DiagnosticoPage));
        Routing.RegisterRoute("montagem", typeof(MontagemPage));
        Routing.RegisterRoute("tela", typeof(ScreenPage));
        Routing.RegisterRoute("backup", typeof(BackupPage));
        Routing.RegisterRoute("visitas", typeof(GuestsPage));
        Routing.RegisterRoute("monitor", typeof(MonitorPage));
        Routing.RegisterRoute("desempenhoplus", typeof(DesempenhoPlusPage));
        Routing.RegisterRoute("versoes", typeof(VersionsPage));
    }

    /// <summary>
    /// Memória sobra no S25 Ultra: logo depois de abrir, monta as outras abas aos poucos (uma por vez, sem
    /// travar a tela), para a primeira troca de aba já encontrar a página pronta.
    /// </summary>
    async Task PrewarmTabsAsync()
    {
        await Task.Delay(1500);
        foreach (var item in Items)
            foreach (var section in item.Items)
                foreach (var content in section.Items)
                {
                    if (content == CurrentItem?.CurrentItem?.CurrentItem) continue;
                    try { ((IShellContentController)content).GetOrCreateContent(); }
                    catch { }
                    await Task.Delay(120);
                }
    }
}
