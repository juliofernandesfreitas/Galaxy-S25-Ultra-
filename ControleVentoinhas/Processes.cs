using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace ControleVentoinhas;

// =====================================================================================
//  Gerenciador de processos para o celular (3.13.0): o que está pesando no PC (CPU, RAM,
//  disco) e fechar um programa de longe. Windows e Linux no mesmo arquivo: cada um lê do
//  seu jeito (Windows: lista de processos + janelas; Linux: /proc) e o resto é comum.
//  Só lê quando alguém pede (tela de processos aberta no celular), nunca em segundo plano.
// =====================================================================================

/// <summary>Um processo numa leitura. Cpu = % do PC inteiro (todos os núcleos = 100).</summary>
public sealed record ProcSample(int Pid, string Exe, string Name, string? Title, bool Window, double Cpu,
    long RamBytes, double DiskBps, string? Path, string? Protect, int Session);

/// <summary>Processos do mesmo programa juntos (o Chrome com 30 processos vira uma linha só).</summary>
public sealed record ProcGroup(string Key, string Name, string Exe, string? Title, bool Window, int Count,
    double Cpu, long RamBytes, double DiskBps, string? Path, string? Protect, List<int> Pids);

public sealed class ProcessWatch
{
    readonly object _lock = new();
    readonly Dictionary<(int Pid, long Start), (double CpuSec, double IoBytes)> _prev = new();
    readonly Dictionary<string, string> _names = new(StringComparer.OrdinalIgnoreCase);
    long _prevAt;
    List<ProcSample> _last = new();
    long _lastAt = -10_000;

    public static ProcessWatch Instance { get; } = new();

    /// <summary>Leitura com no máximo 1 s de idade (vários celulares olhando não multiplicam o trabalho).</summary>
    public List<ProcSample> Read()
    {
        lock (_lock)
        {
            long now = Environment.TickCount64;
            if (now - _lastAt < 1000) return _last;
            // Primeira leitura (ou depois de muito tempo): precisa de duas para saber o uso da CPU
            if (now - _prevAt > 10_000) { Sample(); Thread.Sleep(450); }
            _last = Sample();
            _lastAt = Environment.TickCount64;
            return _last;
        }
    }

    public List<ProcGroup> Groups() => Group(Read());

    public static List<ProcGroup> Group(IEnumerable<ProcSample> list) =>
        list.GroupBy(p => p.Exe, StringComparer.OrdinalIgnoreCase)
            .Select(g =>
            {
                var top = g.OrderByDescending(p => p.Window).ThenByDescending(p => p.RamBytes).First();
                var titled = g.Where(p => p.Title != null).OrderByDescending(p => p.RamBytes).FirstOrDefault();
                return new ProcGroup(g.Key.ToLowerInvariant(), top.Name, top.Exe, titled?.Title, g.Any(p => p.Window), g.Count(),
                    g.Sum(p => p.Cpu), g.Sum(p => p.RamBytes), g.Sum(p => p.DiskBps), top.Path,
                    g.Select(p => p.Protect).FirstOrDefault(r => r != null), g.Select(p => p.Pid).OrderBy(p => p).ToList());
            })
            .OrderByDescending(g => g.Cpu).ThenByDescending(g => g.RamBytes)
            .ToList();

    List<ProcSample> Sample()
    {
        long now = Environment.TickCount64;
        double dt = _prevAt == 0 ? 0 : (now - _prevAt) / 1000.0;
        var raw = OperatingSystem.IsWindows() ? WinProcs.Read() : LinuxProcs.Read();
        var next = new Dictionary<(int, long), (double, double)>(raw.Count);
        var list = new List<ProcSample>(raw.Count);
        int cores = Environment.ProcessorCount;
        foreach (var r in raw)
        {
            double cpu = 0, disk = 0;
            if (dt > 0.2 && _prev.TryGetValue((r.Pid, r.Start), out var old))
            {
                cpu = Math.Clamp((r.CpuSec - old.CpuSec) / dt / cores * 100, 0, 100);
                disk = Math.Max(0, (r.IoBytes - old.IoBytes) / dt);
            }
            next[(r.Pid, r.Start)] = (r.CpuSec, r.IoBytes);
            string? protect = Protection(r);
            // Linux: o serviço não vê as janelas (roda como root, fora da sessão): conta como programa tudo o que é do usuário
            bool window = r.Title != null || (!OperatingSystem.IsWindows() && protect == null);
            list.Add(new ProcSample(r.Pid, r.Exe, NiceName(r), r.Title, window, Math.Round(cpu, 1), r.Ram, Math.Round(disk),
                r.Path, protect, r.Session));
        }
        _prev.Clear();
        foreach (var kv in next) _prev[kv.Key] = kv.Value;
        _prevAt = now;
        return list;
    }

    /// <summary>Nome bonito: a descrição do .exe no Windows ("Google Chrome"), senão o nome do arquivo.</summary>
    string NiceName(RawProc r)
    {
        if (r.Path == null || !OperatingSystem.IsWindows()) return r.Exe;
        if (!_names.TryGetValue(r.Path, out var n))
        {
            try { n = FileVersionInfo.GetVersionInfo(r.Path).FileDescription?.Trim() ?? ""; } catch { n = ""; }
            if (n.Length > 40 || n.Length < 2) n = "";
            _names[r.Path] = n;
        }
        return n.Length > 0 ? n : r.Exe;
    }

    // ---------- O que não pode ser fechado de longe ----------

    static readonly HashSet<string> WinSystem = new(StringComparer.OrdinalIgnoreCase)
    {
        "System", "Idle", "Registry", "Secure System", "Memory Compression", "smss", "csrss", "wininit", "winlogon", "services",
        "lsass", "LsaIso", "svchost", "dwm", "fontdrvhost", "sihost", "explorer", "ctfmon", "taskhostw", "RuntimeBroker",
        "StartMenuExperienceHost", "ShellExperienceHost", "SearchHost", "SearchIndexer", "TextInputHost", "LockApp",
        "audiodg", "spoolsv", "MsMpEng", "NisSrv", "SecurityHealthService", "SecurityHealthSystray", "WmiPrvSE", "dllhost",
        "conhost", "smartscreen", "SgrmBroker", "WUDFHost", "dasHost", "userinit", "LogonUI", "consent",
    };

    static readonly HashSet<string> LinuxDesktop = new(StringComparer.Ordinal)
    {
        "systemd", "Xorg", "Xwayland", "X", "gnome-shell", "gnome-session-binary", "gnome-session-ctl", "mutter", "kwin_x11", "kwin_wayland",
        "plasmashell", "ksmserver", "kded5", "kded6", "startplasma-x11", "startplasma-wayland", "xfwm4", "xfce4-session", "xfce4-panel",
        "xfdesktop", "cinnamon", "cinnamon-session", "muffin", "mate-session", "marco", "openbox", "i3", "sway", "Hyprland", "budgie-wm",
        "dbus-daemon", "dbus-broker", "dbus-broker-launch", "pipewire", "wireplumber", "pipewire-pulse", "pulseaudio", "gdm", "gdm-x-session",
        "gdm-wayland-session", "sddm", "sddm-helper", "lightdm", "login", "sshd", "NetworkManager", "polkitd", "at-spi-bus-launcher",
        "at-spi2-registryd", "xdg-desktop-portal", "xdg-document-portal", "xdg-permission-store", "centraldopc", "centraldopc-servico",
        "CentralDoPC.Janela",
    };

    static string? Protection(RawProc r)
    {
        if (r.Pid == Environment.ProcessId) return "É a própria Central do PC.";
        if (OperatingSystem.IsWindows())
        {
            if (r.Pid <= 4) return "Parte do Windows.";
            if (r.Exe.Equals("CentralDoPC", StringComparison.OrdinalIgnoreCase)) return "É a própria Central do PC.";
            if (WinSystem.Contains(r.Exe)) return "Parte do Windows: fechar pode travar ou reiniciar o PC.";
            if (r.Session == 0) return "Serviço do Windows (roda por trás, sem usuário).";
            if (r.Critical) return "O Windows marca este processo como essencial.";
            return null;
        }
        if (r.Pid <= 2) return "Parte do Linux.";
        if (LinuxDesktop.Contains(r.Exe) || r.Exe.StartsWith("centraldopc", StringComparison.Ordinal))
            return r.Exe.StartsWith("centraldopc", StringComparison.Ordinal) || r.Exe == "CentralDoPC.Janela"
                ? "É a própria Central do PC." : "Parte da área de trabalho: fechar derruba a tela ou a rede.";
        if (r.Session < 1000) return "Serviço do sistema (não é de um usuário).";
        return null;
    }

    // ---------- Fechar ----------

    /// <summary>
    /// Fecha os processos de um programa. force=false pede com educação (Windows: como clicar no X de cada janela;
    /// Linux: SIGTERM), e o programa pode perguntar se quer salvar. force=true encerra na hora (perde o que não foi salvo).
    /// Devolve quantos processos ainda estão abertos depois de esperar até 3 s.
    /// </summary>
    public (int Asked, int Remaining, string? Error) Close(ProcGroup g, bool force)
    {
        int asked = 0;
        if (OperatingSystem.IsWindows())
        {
            if (!force)
            {
                asked = WinProcs.CloseWindows(g.Pids.ToHashSet());
                if (asked == 0) return (0, g.Pids.Count, "Esse programa não tem janela aberta para fechar. Use \"Forçar\".");
            }
            else
                foreach (int pid in g.Pids)
                    try { using var p = Process.GetProcessById(pid); p.Kill(); asked++; } catch { }
        }
        else
            foreach (int pid in g.Pids)
                if (LinuxProcs.Signal(pid, force ? 9 : 15)) asked++;
        if (asked == 0) return (0, g.Pids.Count, "O sistema não deixou fechar esse programa.");

        int remaining = g.Pids.Count;
        for (int i = 0; i < 12 && remaining > 0; i++)
        {
            Thread.Sleep(250);
            remaining = g.Pids.Count(Alive);
        }
        lock (_lock) _lastAt = -10_000;   // a próxima lista já vem sem ele
        return (asked, remaining, null);
    }

    static bool Alive(int pid)
    {
        if (!OperatingSystem.IsWindows()) return Directory.Exists("/proc/" + pid.ToString(CultureInfo.InvariantCulture)) && LinuxProcs.State(pid) != 'Z';
        try { using var p = Process.GetProcessById(pid); return !p.HasExited; } catch { return false; }
    }
}

/// <summary>Leitura crua de um processo (CpuSec e IoBytes acumulados desde que ele abriu).</summary>
sealed record RawProc(int Pid, long Start, string Exe, string? Path, string? Title, double CpuSec, long Ram, double IoBytes, int Session, bool Critical);

// ================= Windows =================

static class WinProcs
{
    const uint QueryLimited = 0x1000;
    const uint WM_CLOSE = 0x0010;

    [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool QueryFullProcessImageName(IntPtr h, int flags, StringBuilder name, ref int size);
    [DllImport("kernel32.dll")] static extern bool GetProcessTimes(IntPtr h, out long creation, out long exit, out long kernel, out long user);
    [DllImport("kernel32.dll")] static extern bool GetProcessIoCounters(IntPtr h, out IoCounters io);
    [DllImport("kernel32.dll")] static extern bool IsProcessCritical(IntPtr h, out bool critical);
    [DllImport("psapi.dll")] static extern bool GetProcessMemoryInfo(IntPtr h, out MemCounters m, int size);

    delegate bool EnumProc(IntPtr hwnd, IntPtr lParam);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc cb, IntPtr lParam);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr hwnd, uint cmd);
    [DllImport("user32.dll")] static extern int GetWindowThreadProcessId(IntPtr hwnd, out int pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr hwnd, StringBuilder s, int max);
    [DllImport("user32.dll")] static extern int GetWindowTextLength(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr hwnd, uint msg, IntPtr w, IntPtr l);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out int value, int size);

    [StructLayout(LayoutKind.Sequential)]
    struct IoCounters { public ulong ReadOps, WriteOps, OtherOps, ReadBytes, WriteBytes, OtherBytes; }

    [StructLayout(LayoutKind.Sequential)]
    struct MemCounters
    {
        public int Cb, PageFaultCount;
        public nint PeakWorkingSet, WorkingSet, QuotaPeakPaged, QuotaPaged, QuotaPeakNonPaged, QuotaNonPaged, Pagefile, PeakPagefile, Private;
    }

    /// <summary>Janelas principais visíveis (com título, sem dona e não escondidas) de cada processo.</summary>
    static Dictionary<int, List<(IntPtr Hwnd, string Title)>> Windows()
    {
        var map = new Dictionary<int, List<(IntPtr, string)>>();
        EnumWindows((h, _) =>
        {
            if (!IsWindowVisible(h) || GetWindow(h, 4 /* GW_OWNER */) != IntPtr.Zero) return true;
            int len = GetWindowTextLength(h);
            if (len == 0) return true;
            // Janelas "camufladas" (apps da loja suspensos, outras áreas de trabalho) não contam
            if (DwmGetWindowAttribute(h, 14 /* DWMWA_CLOAKED */, out int cloaked, 4) == 0 && cloaked != 0) return true;
            var sb = new StringBuilder(len + 1);
            GetWindowText(h, sb, sb.Capacity);
            GetWindowThreadProcessId(h, out int pid);
            if (!map.TryGetValue(pid, out var l)) map[pid] = l = new();
            l.Add((h, sb.ToString()));
            return true;
        }, IntPtr.Zero);
        return map;
    }

    public static List<RawProc> Read()
    {
        var wins = Windows();
        var list = new List<RawProc>();
        foreach (var p in Process.GetProcesses())
        {
            using (p)
            {
                int pid = p.Id;
                if (pid == 0) continue;
                string exe = p.ProcessName;
                long ram = 0, start = 0;
                double cpu = 0, io = 0;
                string? path = null;
                bool critical = false;
                int session = 0;
                try { session = p.SessionId; } catch { }
                try { ram = p.WorkingSet64; } catch { }
                IntPtr h = OpenProcess(QueryLimited, false, pid);
                if (h != IntPtr.Zero)
                {
                    try
                    {
                        if (GetProcessTimes(h, out long c, out _, out long k, out long u)) { start = c; cpu = (k + u) / 1e7; }
                        if (GetProcessIoCounters(h, out var ioc)) io = ioc.ReadBytes + ioc.WriteBytes;
                        // Memória "privada" como no Gerenciador de Tarefas quando dá (a total conta bibliotecas divididas)
                        if (GetProcessMemoryInfo(h, out var m, Marshal.SizeOf<MemCounters>()) && m.WorkingSet > 0) ram = m.WorkingSet;
                        IsProcessCritical(h, out critical);
                        var sb = new StringBuilder(1024);
                        int size = sb.Capacity;
                        if (QueryFullProcessImageName(h, 0, sb, ref size)) path = sb.ToString();
                    }
                    finally { CloseHandle(h); }
                }
                string? title = wins.TryGetValue(pid, out var w) ? w.OrderByDescending(x => x.Title.Length).First().Title : null;
                list.Add(new RawProc(pid, start, exe, path, title, cpu, ram, io, session, critical));
            }
        }
        return list;
    }

    /// <summary>Manda WM_CLOSE (o mesmo que clicar no X) para as janelas desses processos. Devolve quantas.</summary>
    public static int CloseWindows(HashSet<int> pids)
    {
        int n = 0;
        foreach (var (pid, list) in Windows())
            if (pids.Contains(pid))
                foreach (var (h, _) in list)
                    if (PostMessage(h, WM_CLOSE, IntPtr.Zero, IntPtr.Zero)) n++;
        return n;
    }
}

// ================= Linux =================

static class LinuxProcs
{
    static readonly string Root = Environment.GetEnvironmentVariable("CENTRALDOPC_PROC") is { Length: > 0 } r ? r : "/proc";
    static readonly double Tick = 100.0;   // USER_HZ é 100 em todo Linux de PC
    static readonly long Page = Environment.SystemPageSize;

    [DllImport("libc", SetLastError = true, EntryPoint = "kill")] static extern int Kill(int pid, int sig);

    public static bool Signal(int pid, int sig)
    {
        if (Root != "/proc") return File.Exists(Path.Combine(Root, pid.ToString(CultureInfo.InvariantCulture), "stat"));   // teste com /proc falso
        try { return Kill(pid, sig) == 0; } catch { return false; }
    }

    public static char State(int pid)
    {
        try
        {
            string s = File.ReadAllText($"{Root}/{pid}/stat");
            int close = s.LastIndexOf(')');
            return close > 0 && close + 2 < s.Length ? s[close + 2] : '?';
        }
        catch { return '?'; }
    }

    public static List<RawProc> Read()
    {
        var list = new List<RawProc>();
        foreach (var dir in Directory.EnumerateDirectories(Root))
        {
            if (!int.TryParse(Path.GetFileName(dir), NumberStyles.None, CultureInfo.InvariantCulture, out int pid)) continue;
            try
            {
                string stat = File.ReadAllText(dir + "/stat");
                int open = stat.IndexOf('('), close = stat.LastIndexOf(')');
                if (open < 0 || close < open) continue;
                string comm = stat[(open + 1)..close];
                var f = stat[(close + 2)..].Split(' ');
                // f[0]=estado f[1]=pai ... f[11]=utime f[12]=stime ... f[19]=início f[21]=rss
                if (f.Length < 22 || f[0] == "Z") continue;
                int ppid = int.Parse(f[1], CultureInfo.InvariantCulture);
                if (pid == 2 || ppid == 2) continue;   // linhas do próprio kernel
                double cpu = (long.Parse(f[11], CultureInfo.InvariantCulture) + long.Parse(f[12], CultureInfo.InvariantCulture)) / Tick;
                long start = long.Parse(f[19], CultureInfo.InvariantCulture);
                long ram = long.Parse(f[21], CultureInfo.InvariantCulture) * Page;
                int uid = 0;
                foreach (var line in File.ReadLines(dir + "/status"))
                    if (line.StartsWith("Uid:", StringComparison.Ordinal))
                    { uid = int.Parse(line.Split('\t', StringSplitOptions.RemoveEmptyEntries)[1], CultureInfo.InvariantCulture); break; }
                double io = 0;
                try
                {
                    foreach (var line in File.ReadLines(dir + "/io"))
                        if (line.StartsWith("read_bytes:", StringComparison.Ordinal) || line.StartsWith("write_bytes:", StringComparison.Ordinal))
                            io += long.Parse(line[(line.IndexOf(':') + 1)..].Trim(), CultureInfo.InvariantCulture);
                }
                catch { }
                string? path = null;
                try { path = new FileInfo(dir + "/exe").LinkTarget; } catch { }
                if (path != null && path.EndsWith(" (deleted)", StringComparison.Ordinal)) path = path[..^10];
                // comm corta em 15 letras: o nome do arquivo é melhor quando existe (exceto intérpretes: python, java...)
                string exe = comm;
                if (path != null)
                {
                    string file = Path.GetFileName(path);
                    if (file.StartsWith(comm, StringComparison.Ordinal)) exe = file;
                }
                list.Add(new RawProc(pid, start, exe, path, null, cpu, ram, io, uid, false));
            }
            catch { /* o processo fechou no meio da leitura */ }
        }
        return list;
    }
}
