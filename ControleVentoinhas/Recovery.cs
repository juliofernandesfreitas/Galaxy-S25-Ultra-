using System.Diagnostics;
using LibreHardwareMonitor.Hardware;
using Microsoft.Win32;

namespace ControleVentoinhas;

internal static class Recovery
{
    internal static readonly string[] Commands = ["--safe-mode", "--manutencao", "--instalar", "--reparar", "--atualizar", "--reverter", "--desinstalar"];
    internal static readonly Dictionary<string, string> Probes = new()
    {
        ["pacote"] = "Arquivos e SHA-256 do pacote",
        ["config"] = "Configurações locais • somente leitura",
        ["gabinete"] = "Gabinete 3D e assistente de montagem",
        ["timeline"] = "Linha do tempo • armazenamento temporário",
        ["montagem"] = "Simulação de montagem • cálculo sem controle",
        ["diagnostico"] = "Janela de diagnóstico • sem coleta",
        ["interface"] = "Janela principal • dados de teste, sem controle",
        ["integrado"] = "Janela e sensores reais • leitura sem controle",
        ["oculto"] = "Inicialização minimizada • dados de teste",
        ["pawnio"] = "Registro do PawnIO",
        ["cpu"] = "LibreHardwareMonitor • CPU",
        ["gpu"] = "LibreHardwareMonitor • GPU",
        ["placa"] = "Placa-mãe e sensores das ventoinhas",
        ["discos"] = "LibreHardwareMonitor • armazenamento",
        ["nvidia"] = "NVML e detecção NVAPI • leitura",
        ["rgb"] = "OpenRGB local • conexão e contagem",
        ["remoto"] = "Servidor HTTP • porta local temporária"
    };

    internal static void RestartSafe() => Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "--reiniciar --safe-mode") { UseShellExecute = false });

    internal static bool OfferInstall()
    {
        var installed = Installer.InstalledVersion();
        string declined = Path.Combine(StartupLog.Folder, "portatil-" + AppInfo.Version);
        if (installed >= Installer.Current || installed == null && File.Exists(declined)) return false;
        string action = installed == null ? "Instalar" : $"Atualizar de {installed} para";
        var choice = MessageBox.Show($"{action} Central do PC {AppInfo.Version}?\n\nSim instala e abre a Central. Não executa a cópia portátil. Cancelar fecha sem iniciar os sensores.",
            Installer.AppName, MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
        if (choice == DialogResult.No)
        {
            if (StartupLog.Available) try { File.WriteAllText(declined, "1"); } catch { }
            return false;
        }
        if (choice == DialogResult.Yes)
        {
            StartupLog.Run("instalar", Installer.Install);
            Installer.StartInstalled([]);
        }
        return true;
    }

    internal static int Maintenance(string[] args)
    {
        if (args.Contains("--safe-mode") || args.Contains("--manutencao"))
        {
            using var form = StartupLog.Run("modo-seguro", () => new RecoveryForm());
            Application.Run(form);
        }
        else Execute(args.First(Commands.Contains));
        return 0;
    }

    internal static bool Execute(string command)
    {
        if (command == "--desinstalar") { Installer.Uninstall(); return true; }
        bool rollback = command == "--reverter";
        if (!rollback && Installer.IsInstalled)
        {
            MessageBox.Show("Para reparar ou atualizar, extraia o ZIP completo da versão desejada em outra pasta e execute de lá com --reparar ou --atualizar.", Installer.AppName);
            return false;
        }
        string question = rollback ? "Restaurar os arquivos da versão anterior?" :
            $"Instalar a versão {AppInfo.Version} sobre a instalação atual?\nVersão instalada: {Installer.InstalledVersion()?.ToString() ?? "nenhuma"}";
        if (MessageBox.Show(question + "\n\nAs configurações e os históricos serão mantidos.", Installer.AppName,
            MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return false;
        if (rollback) StartupLog.Run("reverter", Installer.Rollback);
        else StartupLog.Run("instalar", Installer.Install);
        MessageBox.Show("Arquivos verificados. Abra a Central pelo Menu Iniciar quando quiser retomar o monitoramento.", Installer.AppName);
        return true;
    }

    internal static int RunProbe(string id, string? detailFile = null)
    {
        if (!Probes.ContainsKey(id) && !Testes.Extra.Any(t => t.Id == id)) return 2;
        bool ok;
        try { ok = StartupLog.Run("teste." + id, () => Probes.ContainsKey(id) ? Probe(id) : Testes.Run(id)); }
        catch (Exception ex) { Testes.Detail.AppendLine($"erro: {ex.GetType().Name}: {ex.Message.Replace(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "%USERPROFILE%")}"); throw; }
        finally { if (detailFile != null) try { File.WriteAllText(detailFile, Testes.Detail.ToString()); } catch { } }
        StartupLog.Write(ok ? "TESTE APROVADO" : "TESTE INDISPONIVEL");
        return ok ? 0 : 3;
    }

    static bool Probe(string id)
    {
        switch (id)
        {
            case "pacote": Installer.Verify(AppContext.BaseDirectory, Installer.Current); return true;
            case "config":
                if (!File.Exists(AppConfig.FilePath)) return false;
                Program.LoadConfig();
                return true;
            case "pawnio": return LibreHardwareMonitor.PawnIo.PawnIo.IsInstalled;
            case "nvidia":
                using (var gpu = GpuTuners.Detect(null, out _))
                    return gpu != null && gpu.Read() is { Lost: false, Error: null, TempC: not null };
            case "rgb":
                using (var rgb = OpenRgbClient.Connect("127.0.0.1", OpenRgbClient.DefaultPort, "Central do PC - teste"))
                    return rgb.ControllerCount() > 0;
            case "remoto": return LocalServer().GetAwaiter().GetResult();
            case "cpu": case "gpu": case "placa": case "discos":
                return ReadHardware(id);
        }
        var cfg = new AppConfig();
        cfg.EnsureDefaults();
        switch (id)
        {
            case "gabinete":
                using (var hw = HardwareService.Offline(cfg))
                using (var page = new GabinetePage(cfg, hw, new History(), () => { }))
                using (var image = new Bitmap(1360, 860))
                {
                    page.Size = image.Size;
                    page.CreateControl();
                    page.DrawToBitmap(image, page.ClientRectangle);
                    return page.Controls.Count >= 7;
                }
            case "diagnostico":
                using (var form = new DiagnosticoForm(cfg, () => throw new InvalidOperationException()))
                    return !form.IsDisposed;
            case "montagem":
                using (var hw = HardwareService.Offline(cfg))
                using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(50)))
                    return MountAdvisor.Run(MountAdvisor.FromLive(cfg, hw, new History()), null, timeout.Token).Plans.Count > 0;
            case "timeline": case "interface": case "oculto": case "integrado":
                string isolated = Directory.CreateTempSubdirectory("CentralPC-teste-").FullName;
                string? previous = AppConfig.FolderOverride;
                AppConfig.FolderOverride = isolated;
                try
                {
                    if (id != "timeline") return Preview(cfg, id == "oculto", id == "integrado");
                    using var hw = HardwareService.Offline(cfg);
                    using var sessions = new SessionController(cfg, hw);
                    using var timeline = new EventTimeline(cfg, hw, sessions, null);
                    return File.Exists(TimelineStore.AlivePath);
                }
                finally
                {
                    try { Directory.Delete(isolated, true); } catch { }
                    AppConfig.FolderOverride = previous;
                }
            default: return false;
        }
    }

    static async Task<bool> LocalServer()
    {
        var builder = Microsoft.AspNetCore.Builder.WebApplication.CreateSlimBuilder();
        await using var app = builder.Build();
        app.Urls.Add("http://127.0.0.1:0");
        await app.StartAsync().ConfigureAwait(false);
        await app.StopAsync().ConfigureAwait(false);
        return true;
    }

    // Só o processo de teste abre o grupo solicitado. Não cria ControlPlan, não
    // inicia HardwareService.Loop e nunca chama IControl.SetSoftware ou IGpuTuner.Apply.
    static bool ReadHardware(string id)
    {
        var pc = new Computer
        {
            IsCpuEnabled = id == "cpu", IsGpuEnabled = id == "gpu",
            IsMotherboardEnabled = id == "placa", IsStorageEnabled = id == "discos"
        };
        try
        {
            pc.Open();
            static IEnumerable<IHardware> Walk(IHardware h) => new[] { h }.Concat(h.SubHardware.SelectMany(Walk));
            bool found = false;
            foreach (var h in pc.Hardware.SelectMany(Walk))
            {
                h.Update();
                found |= h.Sensors.Any(s => s.SensorType == (id == "placa" ? SensorType.Fan : SensorType.Temperature) &&
                    s.Value is float v && float.IsFinite(v));
            }
            return found;
        }
        finally { pc.Close(); }
    }

    internal static bool Preview(AppConfig cfg, bool hidden, bool sensors = false)
    {
        if (AppConfig.FolderOverride == null) throw new InvalidOperationException();
        cfg.RemoteEnabled = cfg.Rgb.Enabled = cfg.Clima.Enabled = cfg.Datalog.AutoRecord = false;
        using var hw = sensors ? HardwareService.ReadOnlyPreview(cfg) : HardwareService.Offline(cfg);
        if (sensors)
        {
            var snapshot = hw.Latest;
            StartupLog.Write($"LEITURA cpu={snapshot.Cpu != null} gpu={snapshot.Gpu != null} canais={hw.Fans.Count} rpm={snapshot.Fans.Count(f => f.Rpm > 0)}");
            if (!hw.Preview || hw.Fans.Count == 0 || snapshot.Fans.Any(f => f.Applied.HasValue)) return false;
        }
        using var form = new MainForm(cfg, hw, hidden, sensors ? "Ventoinhas" : "Gabinete") { Opacity = 0, Enabled = false, ShowInTaskbar = false };
        bool shown = false, ready = false;
        form.Shown += (_, _) => shown = true;
        using var timer = new System.Windows.Forms.Timer { Interval = 150 };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            StartupLog.Write($"PREVIEW handle={form.IsHandleCreated} visible={form.Visible} shown={shown} started={form.RuntimeStarted}");
            ready = form.IsHandleCreated && form.Visible != hidden && shown != hidden && form.RuntimeStarted
                && hw.Fans.All(f => f.Applied == null);
            form.QuitForHandoff();
        };
        timer.Start();
        Application.Run(form);
        StartupLog.Write($"PREVIEW fim={ready}");
        return ready;
    }

    internal const string DumpKey = @"SOFTWARE\Microsoft\Windows\Windows Error Reporting\LocalDumps\CentralDoPC.exe";
    internal static void ConfigureDumps()
    {
        using var existing = Registry.LocalMachine.OpenSubKey(DumpKey);
        if (existing != null)
        {
            MessageBox.Show("Já existe uma configuração de dumps para a Central. Ela foi preservada.", Installer.AppName);
            return;
        }
        if (MessageBox.Show("Ativar até 3 minidumps locais pelo Windows Error Reporting para CentralDoPC.exe neste PC?\n\nPodem conter dados privados. Ficam em %LOCALAPPDATA%\\CrashDumps e não entram no ZIP de diagnóstico.",
            Installer.AppName, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        using var key = Registry.LocalMachine.CreateSubKey(DumpKey);
        key.SetValue("DumpType", 1, RegistryValueKind.DWord);
        key.SetValue("DumpCount", 3, RegistryValueKind.DWord);
        key.SetValue("DumpFolder", @"%LOCALAPPDATA%\CrashDumps", RegistryValueKind.ExpandString);
        MessageBox.Show("Coleta configurada para falhas elegíveis do Windows.", Installer.AppName);
    }
}
