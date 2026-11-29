namespace ControleVentoinhas;

static class Program
{
    const string Title = "Central do PC";

    [STAThread]
    static void Main(string[] args)
    {
        using var mutex = new Mutex(true, @"Global\ControleVentoinhas_UnicaInstancia", out bool first);
        // "Aplicativos instalados → Desinstalar"
        if (args.Contains("--desinstalar"))
        {
            ApplicationConfiguration.Initialize();
            if (!first)
                MessageBox.Show("Feche a Central do PC antes de desinstalar (ícone perto do relógio → Sair).", Title, MessageBoxButtons.OK, MessageBoxIcon.Information);
            else
                Installer.Uninstall();
            return;
        }
        if (!first)
        {
            bool acquired = false;
            if (args.Contains("--reiniciar"))
            {
                try { acquired = mutex.WaitOne(15000); }
                catch (AbandonedMutexException) { acquired = true; }
            }
            if (!acquired)
            {
                MessageBox.Show("A Central do PC já está aberta.\nProcure o ícone perto do relógio do Windows.",
                    Title, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
        }

        // Versão nova já baixada: entra agora, antes de mexer no hardware, e o exe novo abre no lugar deste
        Installer.CleanupOld();
        if (Installer.ApplyPending())
        {
            try { Installer.StartInstalled(args); return; } catch { }
        }

        var cfg = AppConfig.Load();
        cfg.EnsureDefaults();

        // Atalhos: --perfil="Nome do perfil"  --pagina=Gráficos
        string? Arg(string name) => args.FirstOrDefault(a => a.StartsWith(name + "=", StringComparison.OrdinalIgnoreCase))?[(name.Length + 1)..].Trim('"');
        if (Arg("--perfil") is string perfil && cfg.Profiles.Any(p => p.Name.Equals(perfil, StringComparison.OrdinalIgnoreCase)))
            cfg.ActiveProfile = cfg.Profiles.First(p => p.Name.Equals(perfil, StringComparison.OrdinalIgnoreCase)).Name;

        ApplicationConfiguration.Initialize();
        Application.SetColorMode(cfg.Theme switch
        {
            ThemeMode.Claro => SystemColorMode.Classic,
            ThemeMode.Escuro => SystemColorMode.Dark,
            _ => SystemColorMode.System
        });
        Theme.Dark = Application.IsDarkModeEnabled;

        if (!LibreHardwareMonitor.PawnIo.PawnIo.IsInstalled)
        {
            MessageBox.Show("O driver PawnIO não está instalado. Ele é necessário para controlar as ventoinhas.\n\n" +
                            "Instale com:  winget install namazso.PawnIO", Title, MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }

        using var hw = new HardwareService();
        AppDomain.CurrentDomain.ProcessExit += (_, _) => hw.Shutdown();
        Application.ThreadException += (_, e) =>
        {
            hw.RestoreAll();
            MessageBox.Show("Erro inesperado (as ventoinhas voltaram para a BIOS):\n" + e.Exception.Message, Title,
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        };

        try { hw.Open(cfg); }
        catch (Exception ex)
        {
            MessageBox.Show("Não consegui acessar o hardware:\n" + ex.Message, Title, MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }

        if (hw.Fans.Count == 0)
        {
            MessageBox.Show("Nenhuma ventoinha controlável foi encontrada.", Title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        Application.Run(new MainForm(cfg, hw, args.Contains("--minimizado"), Arg("--pagina")));
    }
}
