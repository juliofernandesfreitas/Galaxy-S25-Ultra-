using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace ControleVentoinhas;

// =====================================================================================
//  Linha do tempo: o que depende do Linux. Mensagens do kernel (/dev/kmsg), relógio que
//  para no sono, hora em que ligou e lista de processos (/proc). O serviço roda como root
//  e sem tela, então não há janela da frente nem FPS dos jogos.
// =====================================================================================

static class TimelineOs
{
    public static bool FpsSupported => false;

    // ---------------- Mensagens do kernel ----------------

    static volatile bool _logOn;
    static Thread? _logThread;

    [DllImport("libc", SetLastError = true)] static extern int open(string path, int flags);
    [DllImport("libc", SetLastError = true)] static extern nint read(int fd, byte[] buf, nint count);
    [DllImport("libc", SetLastError = true)] static extern long lseek(int fd, long off, int whence);
    [DllImport("libc")] static extern int close(int fd);

    public static void StartLog(Action<TimelineNote> note)
    {
        StopLog();
        _logOn = true;
        string path = Environment.GetEnvironmentVariable("CENTRALDOPC_KMSG") ?? "/dev/kmsg";
        _logThread = new Thread(() => { try { if (path == "/dev/kmsg") ReadKmsg(path, note); else TailFile(path, note); } catch { } })
        { IsBackground = true, Name = "Linha do tempo (kernel)" };
        _logThread.Start();
    }

    public static void StopLog() => _logOn = false;

    static void ReadKmsg(string path, Action<TimelineNote> note)
    {
        int fd = open(path, 0x800 /* O_RDONLY | O_NONBLOCK */);
        if (fd < 0) return;
        try
        {
            lseek(fd, 0, 2 /* SEEK_END */);
            var buf = new byte[8192];
            while (_logOn)
            {
                nint n = read(fd, buf, buf.Length);
                if (n <= 0)
                {
                    int err = Marshal.GetLastWin32Error();
                    if (n < 0 && err == 32 /* EPIPE: mensagens antigas sobrescritas */) continue;
                    Thread.Sleep(500);
                    continue;
                }
                string rec = System.Text.Encoding.UTF8.GetString(buf, 0, (int)n);
                int semi = rec.IndexOf(';');
                string msg = (semi >= 0 ? rec[(semi + 1)..] : rec).Split('\n')[0];
                if (Parse(msg) is { } t) note(t);
            }
        }
        finally { close(fd); }
    }

    /// <summary>Teste: lê linhas novas de um arquivo comum no lugar do /dev/kmsg.</summary>
    static void TailFile(string path, Action<TimelineNote> note)
    {
        using var fs = new FileStream(path, FileMode.OpenOrCreate, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        fs.Seek(0, SeekOrigin.End);
        using var r = new StreamReader(fs);
        while (_logOn)
        {
            var line = r.ReadLine();
            if (line == null) { Thread.Sleep(300); continue; }
            int semi = line.IndexOf(';');
            if (Parse(semi >= 0 && semi < 30 ? line[(semi + 1)..] : line) is { } t) note(t);
        }
    }

    /// <summary>Transforma uma mensagem do kernel em evento (null = não interessa).</summary>
    public static TimelineNote? Parse(string m)
    {
        var now = DateTime.Now;
        if (m.Contains("NVRM: Xid"))
        {
            int code = 0;
            var x = System.Text.RegularExpressions.Regex.Match(m, @"\):\s*(\d+),");
            if (x.Success) int.TryParse(x.Groups[1].Value, out code);
            if (code == 79) return new(TimelineKinds.Driver, 2, "A placa de vídeo sumiu do sistema (Xid 79)",
                "A placa parou de responder no barramento: costuma ser fonte, calor, overclock ou mau contato.", now);
            if (code is 13 or 31 or 43 or 45) return new(TimelineKinds.Driver, 1, $"Erro de um programa na placa de vídeo (Xid {code})",
                "Um jogo ou programa fez a placa dar erro e foi interrompido.", now);
            return new(TimelineKinds.Driver, 2, $"Erro no driver da NVIDIA (Xid {code})",
                "Costuma ser driver, overclock da placa de vídeo, calor ou fonte.", now);
        }
        if ((m.Contains("amdgpu") && (m.Contains("GPU reset") || m.Contains("ring") && m.Contains("timeout")))
            || (m.Contains("i915") && m.Contains("GPU HANG")))
            return new(TimelineKinds.Driver, 2, "O driver de vídeo travou", "A placa de vídeo parou de responder e o driver tentou reiniciar.", now);
        if (m.Contains("Out of memory: Killed process") || m.Contains("Out of memory: Kill process"))
        {
            var x = System.Text.RegularExpressions.Regex.Match(m, @"process \d+ \(([^)]+)\)");
            string who = x.Success ? Friendly(x.Groups[1].Value, 0) : "um programa";
            return new(TimelineKinds.Memory, 2, $"A memória acabou: {who} foi fechado", "O Linux fechou o programa que mais usava memória para não travar.", now, App: who);
        }
        if (m.Contains(" segfault at ") || m.Contains("general protection fault") && m.Contains('['))
        {
            int br = m.IndexOf('[');
            string name = br > 0 ? m[..br].Trim() : "Programa";
            int sp = name.LastIndexOf(' ');
            if (sp >= 0) name = name[(sp + 1)..];
            return new(TimelineKinds.AppCrash, 1, $"{Friendly(name, 0)} fechou com erro", "O programa acessou memória que não podia (segfault).", now, App: name);
        }
        if (m.Contains("soft lockup") || m.Contains("hard LOCKUP"))
            return new(TimelineKinds.PcFreeze, 2, "Um núcleo do processador travou", "O kernel avisou que um núcleo ficou preso (soft lockup).", now);
        if (m.Contains("blocked for more than"))
        {
            var x = System.Text.RegularExpressions.Regex.Match(m, @"task (\S+?):\d+ blocked for more than (\d+) seconds");
            string who = x.Success ? Friendly(x.Groups[1].Value, 0) : "Um programa";
            return new(TimelineKinds.Hang, 1, $"{who} ficou travado esperando", "Ficou parado mais de " + (x.Success ? x.Groups[2].Value + " s" : "2 min") + " esperando o disco ou um driver.", now, App: who);
        }
        if (m.Contains("Machine check events logged"))
            return new(TimelineKinds.HwError, 1, "Erro de hardware corrigido", "O processador registrou um erro e corrigiu (MCE). Se repetir, pode ser overclock ou memória.", now);
        if (m.Contains("Hardware Error") || m.StartsWith("mce:", StringComparison.Ordinal))
            return new(TimelineKinds.HwError, 2, "Erro de hardware", Short(m, 200), now);
        if (m.Contains("nvme") && (m.Contains("I/O") && m.Contains("timeout") || m.Contains("controller is down")))
            return new(TimelineKinds.HwError, 2, "O SSD demorou a responder", Short(m, 200), now);
        return null;
    }

    static string Short(string s, int max) => s.Length <= max ? s : s[..(max - 1)].TrimEnd() + "…";

    // ---------------- Por que desligou / quando ligou ----------------

    public static TimelineShutdown? LastShutdown(DateTime prevUtc, DateTime bootUtc)
    {
        try
        {
            var psi = new ProcessStartInfo("journalctl", "-b -1 -k -n 300 --no-pager -o cat") { RedirectStandardOutput = true, RedirectStandardError = true };
            using var p = Process.Start(psi);
            string log = "";
            if (p != null)
            {
                var t = p.StandardOutput.ReadToEndAsync();
                if (p.WaitForExit(4000)) log = t.Result; else try { p.Kill(); } catch { }
            }
            if (log.Contains("reboot: Power down") || log.Contains("reboot: Restarting system") || log.Contains("reboot: System halted")) return null;
            if (log.Contains("Kernel panic"))
                return new("O Linux parou com erro (kernel panic)", "O núcleo do sistema travou com erro e o PC precisou ser reiniciado.");
        }
        catch { }
        return new("O PC desligou sem avisar",
            "O Linux não foi desligado pelo sistema: costuma ser queda de energia, fonte, botão de desligar segurado ou travamento total.");
    }

    public static DateTime? BootTime()
    {
        try
        {
            foreach (var line in File.ReadLines("/proc/stat"))
                if (line.StartsWith("btime ", StringComparison.Ordinal))
                    return DateTimeOffset.FromUnixTimeSeconds(long.Parse(line[6..].Trim())).LocalDateTime;
        }
        catch { }
        return null;
    }

    // ---------------- Relógios ----------------

    [StructLayout(LayoutKind.Sequential)] struct Timespec { public long Sec, Nsec; }
    [DllImport("libc")] static extern int clock_gettime(int clk, out Timespec t);

    static long Ms(int clk) => clock_gettime(clk, out var t) == 0 ? t.Sec * 1000 + t.Nsec / 1_000_000 : Environment.TickCount64;

    /// <summary>(tempo acordado, tempo total) em ms: MONOTONIC para no sono, BOOTTIME não.</summary>
    public static (long Awake, long Wall) Clocks() => (Ms(1), Ms(7));

    // ---------------- Janelas (o serviço não tem tela) ----------------

    public static int? ForegroundPid() => null;
    public static (int Pid, string Name)? HungForeground() => null;
    public static List<string> WindowApps() => new();
    public static bool SameApp(int pid, WatchedProcess game) => false;

    public static string NameOf(int pid)
    {
        try { return Friendly(File.ReadAllText($"/proc/{pid}/comm").Trim(), pid); } catch { return "programa"; }
    }

    // ---------------- Processos ----------------

    static readonly long PageBytes = Environment.SystemPageSize;
    static readonly ConcurrentDictionary<long, string> _names = new();

    public static List<TimelineProcInfo> Processes()
    {
        var list = new List<TimelineProcInfo>(400);
        foreach (var dir in Directory.EnumerateDirectories("/proc"))
        {
            var span = Path.GetFileName(dir);
            if (!int.TryParse(span, out int pid)) continue;
            try
            {
                string s = File.ReadAllText(dir + "/stat");
                int a = s.IndexOf('('), b = s.LastIndexOf(')');
                if (a < 0 || b < a) continue;
                var f = s[(b + 2)..].Split(' ');
                if (f.Length < 22) continue;
                long ticks = long.Parse(f[11]) + long.Parse(f[12]);
                long start = long.Parse(f[19]);
                long rss = long.Parse(f[21]) * PageBytes;
                long key = start ^ ((long)pid << 40);
                string name = _names.GetOrAdd(key, _ => NameFor(dir, s[(a + 1)..b]));
                list.Add(new TimelineProcInfo(key, pid, name, ticks * 100_000, rss));   // 100 tiques por segundo
            }
            catch { }
        }
        if (_names.Count > 4000) _names.Clear();
        return list;
    }

    /// <summary>Jogos do Wine/Proton aparecem pelo .exe; o resto pelo nome do processo.</summary>
    static string NameFor(string dir, string comm)
    {
        try
        {
            var cmd = File.ReadAllText(dir + "/cmdline");
            int z = cmd.IndexOf('\0');
            string first = z >= 0 ? cmd[..z] : cmd;
            if (first.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                return Path.GetFileNameWithoutExtension(first.Replace('\\', '/'));
        }
        catch { }
        return comm;
    }

    public static string Friendly(string name, int pid) => TimelineProcs.Known.TryGetValue(name, out var k) ? k : name;
}
