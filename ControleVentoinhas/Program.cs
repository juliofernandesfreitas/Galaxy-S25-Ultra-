namespace ControleVentoinhas;

static class Program
{
    const string Title = "Central do PC";
    public static bool JustUpdated { get; private set; }
    public static bool BeforeLogin { get; private set; }
    static HardwareService? _hardware;

    [STAThread]
    static int Main(string[] args)
    {
        bool probe = args.Any(a => a.StartsWith("--teste=", StringComparison.Ordinal));
        // O testador dá a cada teste uma pasta de registros própria: senão os processos dos testes apagariam os antigos.
        StartupLog.Open(probe ? args.FirstOrDefault(a => a.StartsWith("--registros=", StringComparison.Ordinal))?[12..] : null);
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            if (e.ExceptionObject is Exception ex) StartupLog.Error("processo", ex);
            StopHardware();
        };
        AppDomain.CurrentDomain.ProcessExit += (_, _) => StopHardware();
        TaskScheduler.UnobservedTaskException += (_, e) => StartupLog.Error("tarefa", e.Exception);
        BeforeLogin = args.Contains(PreLoginTask.ModeArg);
        try
        {
            // Evita a caixa Continuar do WinForms com o controle de ventoinhas ainda rodando.
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
            StartupLog.Run("WinForms", () => ApplicationConfiguration.Initialize());
            if (probe) return Recovery.RunProbe(args.First(a => a.StartsWith("--teste=", StringComparison.Ordinal))[8..],
                args.FirstOrDefault(a => a.StartsWith("--detalhe=", StringComparison.Ordinal))?[10..]);
            // Testador: não pega o mutex nem o hardware, então roda junto com a Central aberta
            if (args.Contains("--testador")) { using var t = new TestadorForm(); Application.Run(t); return 0; }
            return Run(args);
        }
        catch (Exception ex)
        {
            StopHardware();
            StartupLog.Error("fatal", ex);
            if (!BeforeLogin && !probe)
            {
                string text = $"A Central foi interrompida em {StartupLog.LastStage} ({ex.GetType().Name}).\n" +
                    (StartupLog.Available ? "Registros em " + StartupLog.Folder : "Não foi possível gravar o registro.");
                if (args.Contains("--safe-mode")) MessageBox.Show(text, Title, MessageBoxButtons.OK, MessageBoxIcon.Error);
                else if (MessageBox.Show(text + "\n\nAbrir o modo seguro?", Title, MessageBoxButtons.YesNo, MessageBoxIcon.Error) == DialogResult.Yes)
                    try { Recovery.RestartSafe(); } catch (Exception e) { StartupLog.Error("recuperacao", e); }
            }
            return 1;
        }
    }

    static void StopHardware()
    {
        try { _hardware?.Shutdown(); } catch (Exception ex) { StartupLog.Error("parada", ex); }
    }

    static int Run(string[] args)
    {
        StartupLog.Run("codificacao", () => System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance));
        if (BeforeLogin)
        {
            if (PreLoginTask.ConfigArg(args) is not { Length: > 0 } cf || !File.Exists(Path.Combine(cf, "config.json"))) return 1;
            AppConfig.FolderOverride = cf;
        }
        StartupLog.Mark("instancia");
        using var mutex = PreLogin.OpenInstance(out bool first);
        using var quit = BeforeLogin && first ? PreLogin.CreateQuitEvent() : null;
        bool maintenance = !BeforeLogin && args.Any(Recovery.Commands.Contains);
        bool handedOver = false;
        if (!first)
        {
            if (BeforeLogin) return 0;
            bool acquired = false;
            handedOver = PreLogin.AskHostToQuit();
            if (handedOver) StartupLog.Mark("prelogin.transferencia");
            if (args.Contains("--reiniciar") || handedOver)
            {
                try { acquired = mutex.WaitOne(handedOver ? 45000 : 60000); }
                catch (AbandonedMutexException) { acquired = true; }
            }
            if (!acquired)
            {
                MessageBox.Show("A Central já está aberta. Feche pelo ícone perto do relógio antes de continuar.", Title);
                return 2;
            }
        }

        StartupLog.Inspect();
        if (maintenance) return Recovery.Maintenance(args);
        if (!BeforeLogin && StartupLog.Failures >= 2 &&
            MessageBox.Show($"A Central foi interrompida {StartupLog.Failures} vezes seguidas.\nÚltima etapa registrada: {StartupLog.Previous}\n\nAbrir em modo seguro?",
                Title, MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes)
            return Recovery.Maintenance(["--safe-mode"]);

        // Cópia solta (zip, pasta antiga) com a mesma versão ou mais nova já instalada: abre a instalada, que atualiza sozinha.
        if (!BeforeLogin && !args.Contains("--reiniciar") && !args.Contains("--janela-nova") && !args.Contains("--da-copia") &&
            !Installer.IsInstalled && Installer.InstalledVersion() >= Installer.Current)
        {
            try { Installer.StartInstalled(args.Append("--da-copia")); return 0; }
            catch (Exception ex) { StartupLog.Error("copia.abrir-instalada", ex); }
        }

        if (!BeforeLogin && !args.Contains("--minimizado") && !args.Contains("--reiniciar") && !args.Contains("--janela-nova") && !Installer.IsInstalled &&
            Recovery.OfferInstall()) return 0;

        StartupLog.Begin();
        if (!BeforeLogin && args.Contains("--aplicar-atualizacao"))
        {
            int applied = StartupLog.Run("atualizacao.aplicar", () => Installer.ApplyFromStage(args));
            if (applied != 0)
            {
                // Solta a vez antes de abrir a versão que já estava instalada e de mostrar o aviso (o aviso pode ficar aberto
                // por minutos e a instância nova só espera 60 s por este mutex).
                // Fecha antes o registro de partida desta instância (senão a seguinte conta a falha tratada como queda) e
                // fecha o handle do mutex (um atalho comum só consegue abrir se ele deixar de existir).
                StartupLog.Complete();
                try { mutex.ReleaseMutex(); } catch { }
                try { mutex.Dispose(); } catch { }
                if (applied == 1) Installer.TryStartUpdated(args.Where(a => a != "--aplicar-atualizacao"));
                MessageBox.Show(applied == 1
                    ? "Não consegui instalar a versão nova. Abri a que já estava instalada.\n\nO motivo ficou em %LocalAppData%\\CentralDoPC\\Diagnostico."
                    : "A Central do PC foi atualizada, mas não consegui abri-la sozinha. Abra pelo atalho do Menu Iniciar.\n\nO motivo ficou em %LocalAppData%\\CentralDoPC\\Diagnostico.", Title);
                return 0;
            }
            StartupLog.Complete();
            return 0;
        }
        Installer.CleanStaleStage();
        if (!BeforeLogin && !args.Contains("--atualizado") && Installer.TryDelegateUpdate(args.Where(a => a != "--atualizado")))
        {
            StartupLog.Complete();
            return 0;
        }
        if (StartupLog.Run("atualizacao.pendente", Installer.ApplyPending))
        {
            // 3.31.2: a versão nova já está no lugar. Se abrir falhar, o motivo vai para o log, tenta pelo shell e só
            // desfaz a troca se o exe novo sumiu (antes qualquer falha aqui desfazia tudo e a atualização voltava a baixar em loop).
            if (!Installer.TryStartUpdated(args.Where(a => a != "--atualizado").Append("--atualizado")))
            {
                if (!BeforeLogin) MessageBox.Show("A Central do PC foi atualizada, mas não consegui abri-la sozinha. Abra pelo atalho do Menu Iniciar.\n\nO motivo ficou em %LocalAppData%\\CentralDoPC\\Diagnostico.", Title);
            }
            StartupLog.Complete();
            return 0;
        }

        var cfg = StartupLog.Run("configuracao", LoadConfig);
        string? Arg(string name) => args.FirstOrDefault(a => a.StartsWith(name + "=", StringComparison.OrdinalIgnoreCase))?[(name.Length + 1)..].Trim('"');
        if (Arg("--perfil") is string perfil && cfg.Profiles.FirstOrDefault(p => p.Name.Equals(perfil, StringComparison.OrdinalIgnoreCase)) is { } profile)
            cfg.ActiveProfile = profile.Name;
        StartupLog.Run("tema", () =>
        {
            Application.SetColorMode(cfg.Theme switch
            {
                ThemeMode.Claro => SystemColorMode.Classic,
                ThemeMode.Escuro => SystemColorMode.Dark,
                _ => SystemColorMode.System
            });
            Theme.Dark = Application.IsDarkModeEnabled;
        });

        if (!StartupLog.Run("PawnIO", () => LibreHardwareMonitor.PawnIo.PawnIo.IsInstalled))
            return Unavailable("O driver PawnIO não está instalado.");
        JustUpdated = args.Contains("--atualizado");
        var hw = StartupLog.Run("hardware.criar", () => new HardwareService());
        for (int attempt = 1; ; attempt++)
        {
            try { StartupLog.Run("hardware.abrir", () => hw.Open(cfg)); break; }
            catch (Exception ex)
            {
                hw.Dispose();
                if ((args.Contains("--reiniciar") || handedOver) && attempt < 6) { Thread.Sleep(2000); hw = new HardwareService(); continue; }
                return Unavailable($"Não consegui acessar o hardware ({ex.GetType().Name}).");
            }
        }
        using (hw)
        {
            _hardware = hw;
            if (hw.Fans.Count == 0) return Unavailable("Nenhuma ventoinha controlável foi encontrada.");
            using var form = StartupLog.Run("MainForm", () => new MainForm(cfg, hw, args.Contains("--minimizado") || BeforeLogin, Arg("--pagina")));
            if (quit != null)
            {
                PreLogin.BecomeHost(quit, () =>
                {
                    for (int i = 0; i < 600 && !form.IsHandleCreated; i++) Thread.Sleep(100);
                    try { form.BeginInvoke(form.QuitForHandoff); } catch { }
                });
            }
            StartupLog.Mark("Application.Run");
            Application.Run(form);
            StartupLog.Mark("encerramento");
        }
        _hardware = null;
        StartupLog.Complete();
        return 0;
    }

    internal static AppConfig LoadConfig()
    {
        AppConfig cfg;
        try
        {
            var json = File.ReadAllText(AppConfig.FilePath);
            cfg = AppConfig.ParseStartup(json);
        }
        catch (FileNotFoundException) when (!BeforeLogin) { cfg = new(); }
        catch (DirectoryNotFoundException) when (!BeforeLogin) { cfg = new(); }
        cfg.EnsureDefaults();
        return cfg;
    }

    static int Unavailable(string reason)
    {
        StartupLog.Write("INDISPONIVEL " + StartupLog.LastStage);
        if (!BeforeLogin && MessageBox.Show(reason + "\n\nAbrir em modo seguro?", Title, MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes)
            Recovery.RestartSafe();
        return 1;
    }
}
