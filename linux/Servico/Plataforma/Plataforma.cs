using System.Diagnostics;
using LibreHardwareMonitor.Hardware;

namespace ControleVentoinhas;

// =====================================================================================
//  Peças que no Windows vêm da interface (WinForms) ou do próprio Windows. O código comum
//  (RemoteApi, Energy, History, ConfigSaver...) usa estes nomes; aqui ficam as versões do Linux.
// =====================================================================================

/// <summary>Cores do tema (a bandeira tarifária usa). As mesmas do tema escuro do Windows.</summary>
public static class Theme
{
    public static bool Dark { get; set; } = true;
    public static Color Lime => Color.FromArgb(132, 204, 22);
    public static Color Yellow => Color.FromArgb(250, 204, 21);
    public static Color Orange => Color.FromArgb(249, 115, 22);
    public static Color Red => Color.FromArgb(239, 68, 68);
    public static Color Teal => Color.FromArgb(20, 184, 166);
    public static Color Sky => Color.FromArgb(56, 189, 248);
    public static Color Blue => Color.FromArgb(59, 130, 246);
}

/// <summary>Relógio das animações (o History marca quando chegou a última leitura).</summary>
public static class Anim
{
    static readonly Stopwatch Clock = Stopwatch.StartNew();
    public static double Now => Clock.Elapsed.TotalSeconds;
}

/// <summary>
/// Mesmo jeito do Timer do WinForms: o Tick roda na thread do serviço (o SynchronizationContext de quem criou).
/// </summary>
public sealed class UiTimer : IDisposable
{
    readonly SynchronizationContext? _ctx = SynchronizationContext.Current;
    readonly Timer _timer;
    int _generation;

    public UiTimer() => _timer = new Timer(_ => Fire(Volatile.Read(ref _generation)));

    public int Interval { get; set; } = 100;
    public bool Enabled { get; private set; }
    public event EventHandler? Tick;

    public void Start()
    {
        Enabled = true;
        Interlocked.Increment(ref _generation);   // os ticks que já estavam na fila não valem mais
        _timer.Change(Interval, Interval);
    }

    public void Stop()
    {
        Enabled = false;
        Interlocked.Increment(ref _generation);
        _timer.Change(Timeout.Infinite, Timeout.Infinite);
    }

    void Fire(int gen)
    {
        void Run()
        {
            if (!Enabled || gen != Volatile.Read(ref _generation)) return;
            Tick?.Invoke(this, EventArgs.Empty);
        }
        if (_ctx != null) _ctx.Post(_ => Run(), null); else Run();
    }

    public void Dispose() { Stop(); _timer.Dispose(); }
}

/// <summary>FPS dos jogos: no Windows vem do ETW. No Linux não há (precisaria do MangoHud).</summary>
public sealed class FpsMonitor : IDisposable
{
    public string? Error => "FPS dos jogos não disponível no Linux.";
    public bool Running => false;
    public void Acquire() { }
    public void Release() { }
    public (float Fps, float FrameMs, string App)? Read(int? fallbackPid) => null;
    public readonly record struct FrameTake(int Frames, double MaxGapMs, long SinceLastMs);
    public FrameTake? Take(int pid) => null;
    public void Dispose() { }
}

/// <summary>Memória RAM pelo /proc/meminfo.</summary>
static class SystemInfo
{
    static (long Total, long Available)? Mem()
    {
        try
        {
            long total = 0, avail = -1;
            foreach (var line in File.ReadLines("/proc/meminfo"))
            {
                if (line.StartsWith("MemTotal:", StringComparison.Ordinal)) total = Kb(line);
                else if (line.StartsWith("MemAvailable:", StringComparison.Ordinal)) avail = Kb(line);
                if (total > 0 && avail >= 0) break;
            }
            return total > 0 && avail >= 0 ? (total, avail) : null;
        }
        catch { return null; }
        static long Kb(string l) => long.Parse(l.Split(' ', StringSplitOptions.RemoveEmptyEntries)[1]) * 1024;
    }

    public static int? TotalRamGb()
    {
        if (Mem() is not var (total, _)) return null;
        double gb = total / 1073741824.0;
        int[] sizes = { 2, 4, 6, 8, 12, 16, 24, 32, 48, 64, 96, 128, 192, 256 };
        return sizes.FirstOrDefault(sz => sz >= gb - 0.01, (int)Math.Ceiling(gb));
    }

    public static float? RamLoad() => Mem() is var (total, avail) ? (float)(100.0 * (total - avail) / total) : null;
}

/// <summary>"Iniciar com o computador" no Linux = o serviço habilitado no systemd.</summary>
public static class Autostart
{
    public const string Unit = "centraldopc.service";

    public static bool IsEnabled() => Run("is-enabled", out var output) && output.Trim() == "enabled";
    public static bool Enable() => Run("enable", out _);
    public static bool Disable() => Run("disable", out _);

    static bool Run(string verb, out string output)
    {
        output = "";
        try
        {
            using var p = Process.Start(new ProcessStartInfo("systemctl", $"{verb} {Unit}")
            { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true });
            if (p == null) return false;
            output = p.StandardOutput.ReadToEnd();
            p.WaitForExit(10000);
            return p.ExitCode == 0;
        }
        catch { return false; }
    }
}

/// <summary>
/// No Windows é a aba Overclock. No Linux o overclock não existe (a NVIDIA não oferece o mesmo controle),
/// então o serviço nunca cria esta página e a API responde "indisponível".
/// </summary>
public sealed class GpuOcPage
{
    GpuOcPage() { }
    public IGpuTuner? Tuner => null;
    public string Why => "Overclock da placa de vídeo não está disponível no Linux.";
    public GpuOcPrefs Prefs { get; } = new();
    public GpuOcTest? RunningTest => null;
    public string? AutoKey => null;
    public string? RemoteApply(string key) => Why;
    public void RemoteReset() { }
    public void RemoteStop() { }
}

/// <summary>Grupo de cada sensor na lista (mesmo texto da aba Sensores do Windows).</summary>
public static class SensorsPage
{
    internal static string GroupName(IHardware h) => h.HardwareType switch
    {
        HardwareType.Cpu => "Processador",
        HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel => "Placa de vídeo",
        _ when SensorNames.IsBoard(h) => "Placa-mãe",
        HardwareType.Storage => SensorNames.DriveName(h),
        _ => h.Name
    };
}

/// <summary>Atualização automática (no Windows vem do Installer). No Linux quem atualiza é o pacote, mas o
/// config.json guarda os mesmos campos para não perder nada ao copiar a configuração entre os sistemas.</summary>
public class UpdatePrefs
{
    public bool Auto { get; set; } = true;
    public DateTime? LastCheck { get; set; }
    public bool InstallAsked { get; set; }
}
