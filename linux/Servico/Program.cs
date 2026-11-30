using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using ControleVentoinhas.Linux;
using LibreHardwareMonitor.Hardware;

namespace ControleVentoinhas;

/// <summary>
/// centraldopc-servico: o serviço do Linux (roda como root pelo systemd, sem tela).
///   (sem nada)     serviço: lê os sensores, controla as ventoinhas e atende a janela e o celular
///   --restaurar    devolve as ventoinhas à BIOS (o systemd chama ao parar, mesmo se o serviço caiu)
///   --token        mostra a chave da janela (a janela chama com pkexec quando não consegue ler o arquivo)
///   --sensores     lista o que foi achado (diagnóstico; não mexe nas ventoinhas)
///   --instalar     copia o serviço para /opt/centraldopc e liga no systemd (instalação pelo AppImage)
///   --desinstalar  desliga e apaga o serviço (a configuração fica em /var/lib/centraldopc)
///   --unidade      mostra o arquivo do systemd (usado para montar os pacotes)
/// </summary>
static class Program
{
    public static LoopContext Loop { get; } = new();

    public const string InstallDir = "/opt/centraldopc/servico";
    public const string StateDir = "/var/lib/centraldopc";
    const string UnitPath = "/etc/systemd/system/" + Autostart.Unit;
    const string ModulesPath = "/etc/modules-load.d/centraldopc.conf";

    static bool IsRoot => Environment.UserName == "root" || geteuid() == 0;

    [DllImport("libc")] static extern uint geteuid();

    static int Main(string[] args)
    {
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.DefaultThreadCurrentUICulture = new CultureInfo("pt-BR");
        // Estes dois só escrevem na tela (usados para montar os pacotes): não criam pastas
        if (args.Contains("--versao") || args.Contains("--version")) { Console.WriteLine(RemoteServer.Version); return 0; }
        if (args.Contains("--unidade")) { Console.Write(UnitText(InstallDir)); return 0; }
        // A configuração do serviço fica em /var/lib/centraldopc (o systemd também define; aqui vale para --token e testes).
        // A pasta precisa existir: sem ela o .NET devolve "" e a configuração iria parar na pasta atual.
        string? xdg = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
        if (string.IsNullOrEmpty(xdg) && IsRoot) Environment.SetEnvironmentVariable("XDG_CONFIG_HOME", xdg = StateDir);
        if (!string.IsNullOrEmpty(xdg) && !Directory.Exists(xdg))
            try { Directory.CreateDirectory(xdg, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute); } catch { }

        if (args.Contains("--restaurar")) return Restore();
        if (args.Contains("--token")) return PrintToken();
        if (args.Contains("--sensores")) return ListSensors();
        if (args.Contains("--instalar")) return Install();
        if (args.Contains("--desinstalar")) return Uninstall();

        if (!IsRoot && !Sysfs.Simulated)
        {
            Console.Error.WriteLine("O serviço precisa rodar como root. Use: sudo systemctl start centraldopc");
            return 1;
        }
        return RunService();
    }

    // ================= Serviço =================

    static int RunService()
    {
        Console.WriteLine($"Central do PC {RemoteServer.Version} (serviço) · {PowerControl.OsName()}" + (Sysfs.Simulated ? " · PC SIMULADO" : ""));
        // Se a última execução caiu sem devolver as ventoinhas, devolve antes de começar
        int restored = PwmOriginals.RestoreFromDisk();
        if (restored > 0) Console.WriteLine($"[início] {restored} ventoinha(s) estavam presas do último uso e voltaram para a BIOS.");

        var cfg = AppConfig.Load();
        cfg.EnsureDefaults();

        var hw = new HardwareService();
        try { hw.Open(cfg); }
        catch (Exception ex)
        {
            Console.Error.WriteLine("Não consegui ler o hardware: " + ex);
            return 1;
        }
        foreach (var n in LinuxHardware.Notes) Console.WriteLine("[aviso] " + n);
        Console.WriteLine($"[hardware] {hw.Fans.Count} ventoinha(s), {hw.Temps.Count(t => t.Sensor != null)} sensor(es) de temperatura. Drivers: {string.Join(", ", LinuxHardware.Drivers)}");

        AppDomain.CurrentDomain.UnhandledException += (_, _) => { try { hw.RestoreAll(); } catch { } };
        AppDomain.CurrentDomain.ProcessExit += (_, _) => { try { hw.Shutdown(); } catch { } };

        ServiceHost? host = null;
        int stopping = 0;
        void RequestStop()
        {
            if (Interlocked.Exchange(ref stopping, 1) == 1) return;
            Loop.Post(_ =>
            {
                try { host?.Stop(); } catch (Exception ex) { Console.Error.WriteLine("[parar] " + ex.Message); }
                Loop.Complete();
            }, null);
        }
        using var term = PosixSignalRegistration.Create(PosixSignal.SIGTERM, c => { c.Cancel = true; RequestStop(); });
        using var intr = PosixSignalRegistration.Create(PosixSignal.SIGINT, c => { c.Cancel = true; RequestStop(); });
        using var quit = PosixSignalRegistration.Create(PosixSignal.SIGQUIT, c => { c.Cancel = true; RequestStop(); });

        Loop.Post(_ =>
        {
            try
            {
                host = new ServiceHost(cfg, hw);
                host.Start();
                Console.WriteLine($"[pronto] porta {cfg.RemotePort}" + (cfg.RemoteEnabled ? " (celular ligado)" : " (só a janela deste PC)"));
                Atualizacao.Iniciar();
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("[erro ao abrir] " + ex);
                try { hw.RestoreAll(); } catch { }
                Environment.ExitCode = 1;
                Loop.Complete();
            }
        }, null);
        Loop.Run();

        try { hw.Dispose(); } catch { }
        PwmOriginals.RestoreFromDisk();
        Console.WriteLine("[fim] ventoinhas devolvidas à BIOS.");
        return Environment.ExitCode;
    }

    static int Restore()
    {
        int n = PwmOriginals.RestoreFromDisk();
        if (n > 0) Console.WriteLine($"{n} ventoinha(s) voltaram para a BIOS.");
        return 0;
    }

    // ================= Chave da janela =================

    static int PrintToken()
    {
        try
        {
            Console.Write(File.ReadAllText(ServiceHost.TokenPath));
            return 0;
        }
        catch (FileNotFoundException) { Console.Error.WriteLine("O serviço não está rodando."); return 2; }
        catch (DirectoryNotFoundException) { Console.Error.WriteLine("O serviço não está rodando."); return 2; }
        catch (Exception ex) { Console.Error.WriteLine(ex.Message); return 1; }
    }

    // ================= Diagnóstico =================

    static int ListSensors()
    {
        var pc = new Computer { IsCpuEnabled = true, IsGpuEnabled = true, IsMotherboardEnabled = true, IsStorageEnabled = true };
        pc.Open();
        Console.WriteLine($"Central do PC {RemoteServer.Version} · {PowerControl.OsName()}" + (Sysfs.Simulated ? " · PC SIMULADO" : ""));
        Console.WriteLine("Drivers: " + (LinuxHardware.Drivers.Count == 0 ? "nenhum" : string.Join(", ", LinuxHardware.Drivers)));
        foreach (var h in pc.Hardware) h.Update();
        Thread.Sleep(600);
        void Print(IHardware h, int depth)
        {
            h.Update();
            Console.WriteLine($"{new string(' ', depth * 2)}{h.Name}  [{h.HardwareType}]  {h.Identifier}");
            foreach (var s in h.Sensors.OrderBy(s => s.SensorType).ThenBy(s => s.Index))
            {
                string v = s.Value is float f ? f.ToString(s.SensorType is SensorType.Fan ? "0" : "0.0", CultureInfo.InvariantCulture) : "-";
                string unit = s.SensorType switch
                {
                    SensorType.Temperature => " °C", SensorType.Fan => " RPM", SensorType.Control or SensorType.Load or SensorType.Level => " %",
                    SensorType.Power => " W", SensorType.Clock => " MHz", SensorType.Voltage => " V", SensorType.Data => " GB", _ => ""
                };
                Console.WriteLine($"{new string(' ', depth * 2 + 2)}{s.SensorType,-11} {s.Name,-28} {v}{unit}" + (s.Control != null ? "   (controlável)" : ""));
            }
            foreach (var sub in h.SubHardware) Print(sub, depth + 1);
        }
        foreach (var h in pc.Hardware) Print(h, 0);
        foreach (var n in LinuxHardware.Notes) Console.WriteLine("Aviso: " + n);
        pc.Close();
        return 0;
    }

    // ================= Instalação pelo AppImage =================

    public static string UnitText(string dir) => $"""
        [Unit]
        Description=Central do PC (ventoinhas, sensores e controle pelo celular)
        After=network-online.target systemd-modules-load.service
        Wants=network-online.target

        [Service]
        Type=simple
        ExecStart={dir}/centraldopc-servico
        ExecStopPost={dir}/centraldopc-servico --restaurar
        Restart=on-failure
        RestartSec=5
        TimeoutStopSec=20
        Environment=XDG_CONFIG_HOME={StateDir}
        Environment=DOTNET_CLI_TELEMETRY_OPTOUT=1
        StateDirectory=centraldopc
        StateDirectoryMode=0700
        RuntimeDirectory=centraldopc
        RuntimeDirectoryMode=0755
        RuntimeDirectoryPreserve=yes
        Nice=-5

        [Install]
        WantedBy=multi-user.target

        """;

    static int Install()
    {
        if (!IsRoot) { Console.Error.WriteLine("Precisa ser root (a janela pede a senha com o pkexec)."); return 1; }
        if (InstaladaPeloDeb())
        {
            Console.Error.WriteLine("A Central do PC já está instalada pelo pacote .deb. Atualize pelo pacote.");
            return 3;
        }
        string src = Path.GetFullPath(AppContext.BaseDirectory).TrimEnd('/');
        try
        {
            Run("systemctl", "stop " + Autostart.Unit);
            if (src != InstallDir)
            {
                string tmp = InstallDir + ".novo";
                if (Directory.Exists(tmp)) Directory.Delete(tmp, true);
                CopyDir(src, tmp);
                if (Directory.Exists(InstallDir)) Directory.Delete(InstallDir, true);
                Directory.CreateDirectory(Path.GetDirectoryName(InstallDir)!);
                Directory.Move(tmp, InstallDir);
            }
            File.SetUnixFileMode(Path.Combine(InstallDir, "centraldopc-servico"),
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
            File.WriteAllText(UnitPath, UnitText(InstallDir));
            try { File.Delete(ModulesPath); } catch { }   // versões de teste antigas: o próprio serviço carrega os drivers ao ligar
            Run("systemctl", "daemon-reload");
            if (!Run("systemctl", "enable --now " + Autostart.Unit))
            {
                Console.Error.WriteLine("O systemd não ligou o serviço. Veja: journalctl -u centraldopc");
                return 1;
            }
            Console.WriteLine("Serviço instalado e ligado.");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("Não consegui instalar: " + ex.Message);
            return 1;
        }
    }

    static int Uninstall()
    {
        if (!IsRoot) { Console.Error.WriteLine("Precisa ser root."); return 1; }
        if (InstaladaPeloDeb())
        {
            Console.Error.WriteLine("Instalada pelo pacote .deb: remova com  sudo apt remove centraldopc");
            return 3;
        }
        Run("systemctl", "disable --now " + Autostart.Unit);
        PwmOriginals.RestoreFromDisk();
        try { File.Delete(UnitPath); } catch { }
        try { File.Delete(ModulesPath); } catch { }
        Run("systemctl", "daemon-reload");
        try { if (Directory.Exists(InstallDir)) Directory.Delete(InstallDir, true); } catch { }
        try { string pai = Path.GetDirectoryName(InstallDir)!; if (Directory.Exists(pai) && !Directory.EnumerateFileSystemEntries(pai).Any()) Directory.Delete(pai); } catch { }
        Console.WriteLine("Serviço removido. A configuração continua em " + StateDir + ".");
        return 0;
    }

    /// <summary>O pacote .deb está instalado (removido e só com a configuração guardada não conta).</summary>
    internal static bool InstaladaPeloDeb()
    {
        try
        {
            var psi = new ProcessStartInfo("dpkg-query") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var a in new[] { "-W", "-f=${Status}", "centraldopc" }) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi);
            if (p == null) return false;
            string status = p.StandardOutput.ReadToEnd().Trim();
            p.WaitForExit(5000);
            return status.Length > 0 && !status.EndsWith("not-installed") && !status.EndsWith("config-files");
        }
        catch { return false; }   // sem dpkg (Fedora, Arch...): só existe a instalação pelo AppImage
    }

    static void CopyDir(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var f in Directory.GetFiles(from))
        {
            string dest = Path.Combine(to, Path.GetFileName(f));
            File.Copy(f, dest, true);
            try { File.SetUnixFileMode(dest, File.GetUnixFileMode(f)); } catch { }
        }
        foreach (var d in Directory.GetDirectories(from)) CopyDir(d, Path.Combine(to, Path.GetFileName(d)));
    }

    static bool Run(string file, string args)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo(file, args) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true });
            if (p == null) return false;
            p.WaitForExit(60_000);
            return p.ExitCode == 0;
        }
        catch { return false; }
    }
}
