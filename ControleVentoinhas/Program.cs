namespace ControleVentoinhas;

static class Program
{
    const string Title = "Central do PC";

    /// <summary>Abriu logo depois de instalar uma atualização (mostra o aviso perto do relógio).</summary>
    public static bool JustUpdated { get; private set; }

    [STAThread]
    static void Main(string[] args)
    {
        // Páginas de código do Windows (850, 1252...): o .NET só traz UTF-8/16 por padrão. O bcdedit e outros programas
        // do sistema escrevem na página OEM; sem isto, Encoding.GetEncoding(850) dá "No data is available for encoding 850".
        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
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
                // Espera a versão anterior terminar de fechar (devolver as ventoinhas à BIOS, salvar)
                try { acquired = mutex.WaitOne(60000); }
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
            try { Installer.StartInstalled(args.Where(a => a != "--atualizado").Append("--atualizado")); return; } catch { }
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

        JustUpdated = args.Contains("--atualizado");
        // Reabrindo (atualização ou reinício): a versão anterior pode ainda estar soltando o driver; tenta de novo por alguns segundos
        var hw = new HardwareService();
        for (int attempt = 1; ; attempt++)
        {
            try { hw.Open(cfg); break; }
            catch (Exception ex)
            {
                try { hw.Dispose(); } catch { }
                if (args.Contains("--reiniciar") && attempt < 6) { Thread.Sleep(2000); hw = new HardwareService(); continue; }
                MessageBox.Show("Não consegui acessar o hardware:\n" + ex.Message, Title, MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
        }
        using var hwScope = hw;
        AppDomain.CurrentDomain.ProcessExit += (_, _) => hw.Shutdown();
        Application.ThreadException += (_, e) =>
        {
            hw.RestoreAll();
            MessageBox.Show("Erro inesperado (as ventoinhas voltaram para a BIOS):\n" + e.Exception.Message, Title,
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        };

        if (hw.Fans.Count == 0)
        {
            MessageBox.Show("Nenhuma ventoinha controlável foi encontrada.", Title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        Application.Run(new MainForm(cfg, hw, args.Contains("--minimizado"), Arg("--pagina")));
    }
}
