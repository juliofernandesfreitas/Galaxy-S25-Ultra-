namespace ControleVentoinhas;

static class Program
{
    const string Title = "Controle de Ventoinhas";

    [STAThread]
    static void Main(string[] args)
    {
        using var mutex = new Mutex(true, @"Global\ControleVentoinhas_UnicaInstancia", out bool first);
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
                MessageBox.Show("O Controle de Ventoinhas já está aberto.\nProcure o ícone perto do relógio do Windows.",
                    Title, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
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
        AppDomain.CurrentDomain.ProcessExit += (_, _) => hw.RestoreAll();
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
