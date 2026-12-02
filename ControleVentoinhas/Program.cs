namespace ControleVentoinhas;

static class Program
{
    const string Title = "Central do PC";

    /// <summary>Abriu logo depois de instalar uma atualização (mostra o aviso perto do relógio).</summary>
    public static bool JustUpdated { get; private set; }

    /// <summary>Roda sem janela e sem ícone, como SYSTEM, antes do login (3.27: --antes-do-login).</summary>
    public static bool BeforeLogin { get; private set; }

    /// <summary>Erro que impede abrir: caixa de mensagem; sem janela (antes do login) não há ninguém para ler, vai para o arquivo.</summary>
    static void Fatal(string text, MessageBoxIcon icon)
    {
        if (!BeforeLogin) { MessageBox.Show(text, Title, MessageBoxButtons.OK, icon); return; }
        try
        {
            Directory.CreateDirectory(AppConfig.Folder);
            File.AppendAllText(Path.Combine(AppConfig.Folder, "antes-do-login-erro.txt"), $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {text}\r\n");
        }
        catch { }
    }

    [STAThread]
    static void Main(string[] args)
    {
        // Páginas de código do Windows (850, 1252...): o .NET só traz UTF-8/16 por padrão. O bcdedit e outros programas
        // do sistema escrevem na página OEM; sem isto, Encoding.GetEncoding(850) dá "No data is available for encoding 850".
        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
        BeforeLogin = args.Contains(PreLoginTask.ModeArg);
        if (BeforeLogin)
        {
            // Sem a pasta do usuário não há config.json para servir: não abre (nunca cria uma configuração nova no SYSTEM)
            if (PreLoginTask.ConfigArg(args) is not { Length: > 0 } cf || !Directory.Exists(cf) || !File.Exists(Path.Combine(cf, "config.json"))) return;
            AppConfig.FolderOverride = cf;
        }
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
        if (!first && BeforeLogin) return;   // já tem uma Central rodando (a do usuário ou outra sem janela)
        bool handedOver = false;
        if (!first)
        {
            bool acquired = false;
            // A Central sem janela (antes do login) está servindo: pede a vez e espera ela sair (devolve as ventoinhas à BIOS, salva)
            bool handoff = PreLogin.HostRunning();
            if (handoff) { PreLogin.AskHostToQuit(); handedOver = true; }
            if (args.Contains("--reiniciar") || handoff)
            {
                // Espera a versão anterior terminar de fechar (devolver as ventoinhas à BIOS, salvar)
                try { acquired = mutex.WaitOne(handoff ? 45000 : 60000); }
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
            Fatal("O driver PawnIO não está instalado. Ele é necessário para controlar as ventoinhas.\n\n" +
                  "Instale com:  winget install namazso.PawnIO", MessageBoxIcon.Error);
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
                if ((args.Contains("--reiniciar") || handedOver) && attempt < 6) { Thread.Sleep(2000); hw = new HardwareService(); continue; }
                Fatal("Não consegui acessar o hardware:\n" + ex.Message, MessageBoxIcon.Error);
                return;
            }
        }
        using var hwScope = hw;
        AppDomain.CurrentDomain.ProcessExit += (_, _) => hw.Shutdown();
        Application.ThreadException += (_, e) =>
        {
            hw.RestoreAll();
            Fatal("Erro inesperado (as ventoinhas voltaram para a BIOS):\n" + e.Exception.Message, MessageBoxIcon.Error);
        };

        if (hw.Fans.Count == 0)
        {
            Fatal("Nenhuma ventoinha controlável foi encontrada.", MessageBoxIcon.Warning);
            return;
        }

        var form = new MainForm(cfg, hw, args.Contains("--minimizado") || BeforeLogin, Arg("--pagina"));
        if (BeforeLogin)
        {
            // Quem abre a Central do usuário pede a vez pelo evento; ela sai pelo mesmo caminho do "Sair" da bandeja
            PreLogin.BecomeHost(() =>
            {
                for (int i = 0; i < 600 && !form.IsHandleCreated; i++) Thread.Sleep(100);
                try { form.BeginInvoke(form.QuitForHandoff); } catch { }
            });
        }
        Application.Run(form);
    }
}
