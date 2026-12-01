using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.Runtime.InteropServices;
using System.Text;

namespace ControleVentoinhas;

// =====================================================================================
//  Linha do tempo: o que depende do Windows. Registro de eventos (Visualizador de Eventos),
//  relógio que para no sono, janela que não responde, janelas abertas e lista de processos.
// =====================================================================================

static class TimelineOs
{
    public static bool FpsSupported => true;

    // ---------------- Registro de eventos ----------------

    static readonly List<EventLogWatcher> _watchers = new();

    public static void StartLog(Action<TimelineNote> note)
    {
        StopLog();
        Watch("System",
            "*[System[(Provider[@Name='Display'] and EventID=4101) or Provider[@Name='Microsoft-Windows-WHEA-Logger'] " +
            "or (Provider[@Name='Microsoft-Windows-Resource-Exhaustion-Detector'] and EventID=2004)]]", note);
        Watch("Application",
            "*[System[(Provider[@Name='Application Error'] and EventID=1000) or (Provider[@Name='Application Hang'] and EventID=1002)]]", note);
    }

    static void Watch(string log, string xpath, Action<TimelineNote> note)
    {
        try
        {
            var w = new EventLogWatcher(new EventLogQuery(log, PathType.LogName, xpath));
            w.EventRecordWritten += (_, a) =>
            {
                try { using var r = a.EventRecord; if (r != null && ToNote(r) is { } n) note(n); } catch { }
            };
            w.Enabled = true;
            lock (_watchers) _watchers.Add(w);
        }
        catch { /* sem permissão para ler o registro: segue sem essa parte */ }
    }

    public static void StopLog()
    {
        lock (_watchers)
        {
            foreach (var w in _watchers) try { w.Enabled = false; w.Dispose(); } catch { }
            _watchers.Clear();
        }
    }

    static string? Prop(EventRecord r, int i)
    {
        try { return r.Properties.Count > i ? r.Properties[i].Value?.ToString() : null; } catch { return null; }
    }

    static TimelineNote? ToNote(EventRecord r)
    {
        var at = r.TimeCreated ?? DateTime.Now;
        switch (r.ProviderName)
        {
            case "Display":
                return new(TimelineKinds.Driver, 2, "O driver de vídeo travou e voltou",
                    "A tela pode ter piscado ou ficado preta por alguns segundos. Costuma ser driver, overclock da placa de vídeo ou calor.", at);
            case "Microsoft-Windows-WHEA-Logger":
            {
                if (r.Level is > 3) return null;   // só erro e aviso
                string d = Short(Describe(r), 220);
                bool fatal = r.Level is 1 or 2;
                return new(TimelineKinds.HwError, fatal ? 2 : 1, fatal ? "Erro de hardware" : "Erro de hardware corrigido",
                    (d.Length > 0 ? d + " " : "") + "Pode ser processador, memória, PCIe ou overclock instável.", at);
            }
            case "Microsoft-Windows-Resource-Exhaustion-Detector":
                return new(TimelineKinds.Memory, 2, "A memória acabou",
                    "O Windows avisou que a memória virtual estava quase cheia e pode ter fechado programas.", at);
            case "Application Error":
            {
                string app = Prop(r, 0) ?? "Programa", module = Prop(r, 3) ?? "", code = Prop(r, 6) ?? "";
                string name = Path.GetFileNameWithoutExtension(app);
                return new(TimelineKinds.AppCrash, 1, $"{Friendly(name, 0)} fechou com erro",
                    $"Erro em {module}{(code.Length > 0 ? $" (código {code})" : "")}.", at, App: name);
            }
            case "Application Hang":
            {
                string name = Path.GetFileNameWithoutExtension(Prop(r, 0) ?? "Programa");
                return new(TimelineKinds.Hang, 1, $"{Friendly(name, 0)} foi fechado sem responder",
                    "A janela parou de responder e foi fechada (pelo Windows ou por você).", at, App: name);
            }
        }
        return null;
    }

    static string Describe(EventRecord r)
    {
        try { return (r.FormatDescription() ?? "").Replace("\r", " ").Replace("\n", " ").Trim(); } catch { return ""; }
    }

    static string Short(string s, int max) => s.Length <= max ? s : s[..(max - 1)].TrimEnd() + "…";

    // ---------------- Por que o PC desligou ----------------

    static readonly Dictionary<uint, string> BugChecks = new()
    {
        [0x116] = "o driver de vídeo travou e não voltou (driver, overclock da placa de vídeo ou calor)",
        [0x117] = "o driver de vídeo travou (driver, overclock da placa de vídeo ou calor)",
        [0x124] = "erro de hardware (processador, memória, overclock ou tensão instável)",
        [0x101] = "um núcleo do processador parou de responder (overclock ou undervolt instável)",
        [0x1A] = "erro na memória RAM ou em um driver",
        [0x50] = "erro de memória (RAM, driver ou disco)",
        [0xA] = "um driver acessou memória proibida",
        [0xD1] = "um driver acessou memória proibida",
        [0x3B] = "erro em um driver ou serviço do sistema",
        [0x7E] = "um driver fechou com erro",
        [0x133] = "um driver ou o SSD demorou demais para responder",
        [0xEF] = "um processo essencial do Windows fechou",
        [0x9F] = "um driver não acordou direito (energia/suspensão)",
        [0x139] = "erro de segurança no núcleo (driver ou memória)",
        [0x19] = "erro de memória do núcleo (driver ou RAM)",
        [0xC2] = "erro de memória do núcleo (driver)",
        [0x1E] = "um driver fechou com erro",
        [0x7A] = "não conseguiu ler o disco (SSD ou cabo)",
        [0xF4] = "um processo essencial fechou (pode ser o disco)",
    };

    public static TimelineShutdown? LastShutdown(DateTime prevUtc, DateTime bootUtc)
    {
        try
        {
            string from = prevUtc.AddMinutes(-1).ToString("o"), to = bootUtc.AddMinutes(15).ToString("o");
            string xpath = $"*[System[TimeCreated[@SystemTime>='{from}' and @SystemTime<='{to}'] and (" +
                "(Provider[@Name='Microsoft-Windows-WER-SystemErrorReporting'] and EventID=1001) or " +
                "(Provider[@Name='Microsoft-Windows-Kernel-Power'] and EventID=41) or (Provider[@Name='EventLog'] and EventID=6008) or " +
                "(Provider[@Name='User32'] and EventID=1074) or (Provider[@Name='Microsoft-Windows-Kernel-General'] and EventID=13))]]";
            using var reader = new EventLogReader(new EventLogQuery("System", PathType.LogName, xpath));
            bool clean = false, power = false, unexpected = false; uint bug = 0;
            for (var r = reader.ReadEvent(); r != null; r = reader.ReadEvent())
                using (r)
                {
                    var t = r.TimeCreated?.ToUniversalTime();
                    switch (r.Id)
                    {
                        case 1074 or 13 when t != null && t < bootUtc: clean = true; break;
                        case 1001: bug = ParseCode(Prop(r, 0)) ?? bug; break;
                        case 41:
                            power = true;
                            if (bug == 0 && uint.TryParse(Prop(r, 0), out var c)) bug = c;
                            break;
                        case 6008: unexpected = true; break;
                    }
                }
            if (bug != 0)
                return new($"Tela azul (código 0x{bug:X})",
                    "O Windows parou com erro: " + (BugChecks.TryGetValue(bug, out var why) ? why : "veja o código na internet ou no Visualizador de Eventos") + ".");
            if (clean) return null;
            if (power || unexpected)
                return new("O PC desligou sem avisar",
                    "Não houve tela azul registrada: costuma ser queda de energia, fonte, botão de desligar segurado ou travamento total.");
            return null;
        }
        catch { return null; }
    }

    static uint? ParseCode(string? s)
    {
        if (string.IsNullOrEmpty(s)) return null;
        s = s.Trim();
        int sp = s.IndexOf(' ');
        if (sp > 0) s = s[..sp];
        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) s = s[2..];
        return ulong.TryParse(s, System.Globalization.NumberStyles.HexNumber, null, out var v) ? (uint)v : null;
    }

    public static DateTime? BootTime()
    {
        try { return DateTime.Now - TimeSpan.FromMilliseconds(Environment.TickCount64); } catch { return null; }
    }

    // ---------------- Relógios ----------------

    [DllImport("kernel32.dll")] static extern bool QueryUnbiasedInterruptTime(out ulong t);

    /// <summary>(tempo acordado, tempo total) em ms: a diferença cresce só enquanto o PC dorme.</summary>
    public static (long Awake, long Wall) Clocks()
    {
        QueryUnbiasedInterruptTime(out var u);
        return ((long)(u / 10_000), Environment.TickCount64);
    }

    // ---------------- Janelas ----------------

    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] static extern bool IsHungAppWindow(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr HungWindowFromGhostWindow(IntPtr h);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc f, IntPtr l);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern int GetWindowTextLength(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h, uint cmd);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] static extern IntPtr GetWindowLongPtr(IntPtr h, int i);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int attr, out int v, int size);
    delegate bool EnumProc(IntPtr h, IntPtr l);

    static int? PidOf(IntPtr h)
    {
        if (h == IntPtr.Zero) return null;
        GetWindowThreadProcessId(h, out uint pid);
        return pid == 0 ? null : (int)pid;
    }

    public static int? ForegroundPid() => PidOf(GetForegroundWindow());

    /// <summary>A janela da frente está "Não respondendo"? (pid, nome)</summary>
    public static (int Pid, string Name)? HungForeground()
    {
        try
        {
            var h = GetForegroundWindow();
            if (h == IntPtr.Zero) return null;
            var sb = new StringBuilder(32);
            GetClassName(h, sb, sb.Capacity);
            if (sb.ToString() == "Ghost") h = HungWindowFromGhostWindow(h);
            else if (!IsHungAppWindow(h)) return null;
            return PidOf(h) is int pid ? (pid, NameOf(pid)) : null;
        }
        catch { return null; }
    }

    /// <summary>Programas com janela aberta na barra de tarefas.</summary>
    public static List<string> WindowApps()
    {
        var pids = new List<int>();
        try
        {
            EnumWindows((h, _) =>
            {
                if (!IsWindowVisible(h) || GetWindowTextLength(h) == 0 || GetWindow(h, 4 /* GW_OWNER */) != IntPtr.Zero) return true;
                long ex = (long)GetWindowLongPtr(h, -20);
                if ((ex & 0x80 /* WS_EX_TOOLWINDOW */) != 0) return true;
                if (DwmGetWindowAttribute(h, 14 /* DWMWA_CLOAKED */, out int cloaked, 4) == 0 && cloaked != 0) return true;
                if (PidOf(h) is int pid && !pids.Contains(pid)) pids.Add(pid);
                return true;
            }, IntPtr.Zero);
        }
        catch { }
        int me = Environment.ProcessId;
        return pids.Where(p => p != me).Select(NameOf).Distinct().Take(16).ToList();
    }

    public static string NameOf(int pid) => Friendly(ImageName(pid) ?? "programa", pid);

    public static bool SameApp(int pid, WatchedProcess game)
    {
        var n = ImageName(pid);
        return n != null && (n.Equals(game.Exe, StringComparison.OrdinalIgnoreCase) || n.Equals(game.Name, StringComparison.OrdinalIgnoreCase));
    }

    // ---------------- Processos ----------------

    [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool QueryFullProcessImageName(IntPtr h, int flags, StringBuilder s, ref int size);
    [DllImport("ntdll.dll")] static extern int NtQuerySystemInformation(int cls, IntPtr buf, int len, out int ret);

    static string? ImagePath(int pid)
    {
        var h = OpenProcess(0x1000 /* QUERY_LIMITED_INFORMATION */, false, pid);
        if (h == IntPtr.Zero) return null;
        try
        {
            var sb = new StringBuilder(1024); int n = sb.Capacity;
            return QueryFullProcessImageName(h, 0, sb, ref n) ? sb.ToString() : null;
        }
        finally { CloseHandle(h); }
    }

    static string? ImageName(int pid)
    {
        var p = ImagePath(pid);
        if (p != null) return Path.GetFileNameWithoutExtension(p);
        try { using var pr = Process.GetProcessById(pid); return pr.ProcessName; } catch { return null; }
    }

    static int _bufSize = 1 << 20;

    /// <summary>Todos os processos de uma vez (sem abrir cada um): tempo de processador e memória.</summary>
    public static List<TimelineProcInfo> Processes()
    {
        var list = new List<TimelineProcInfo>(400);
        for (int tries = 0; tries < 4; tries++)
        {
            IntPtr buf = Marshal.AllocHGlobal(_bufSize);
            try
            {
                int st = NtQuerySystemInformation(5 /* SystemProcessInformation */, buf, _bufSize, out int need);
                if (st == unchecked((int)0xC0000004)) { _bufSize = Math.Max(_bufSize * 2, need + 65536); continue; }
                if (st != 0) return list;
                int off = 0;
                while (true)
                {
                    IntPtr e = buf + off;
                    int next = Marshal.ReadInt32(e, 0);
                    long create = Marshal.ReadInt64(e, 32), user = Marshal.ReadInt64(e, 40), kernel = Marshal.ReadInt64(e, 48);
                    int len = Marshal.ReadInt16(e, 56) & 0xFFFF;
                    IntPtr namePtr = Marshal.ReadIntPtr(e, 64);
                    int pid = (int)(long)Marshal.ReadIntPtr(e, 80);
                    long ws = (long)Marshal.ReadIntPtr(e, 144);
                    if (pid > 0)
                    {
                        string name = pid == 4 ? "System" : namePtr != IntPtr.Zero && len > 0 ? Marshal.PtrToStringUni(namePtr, len / 2) : "?";
                        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
                        list.Add(new TimelineProcInfo(create ^ ((long)pid << 48), pid, name, user + kernel, ws));
                    }
                    if (next == 0) break;
                    off += next;
                }
                return list;
            }
            finally { Marshal.FreeHGlobal(buf); }
        }
        return list;
    }

    static readonly ConcurrentDictionary<string, string> _friendly = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Nome amigável: lista conhecida, senão a descrição do .exe, senão o nome do arquivo.</summary>
    public static string Friendly(string name, int pid)
    {
        if (TimelineProcs.Known.TryGetValue(name, out var k)) return k;
        if (_friendly.TryGetValue(name, out var f)) return f;
        if (pid <= 0) return name;
        string result = name;
        try
        {
            if (ImagePath(pid) is string path)
            {
                var d = FileVersionInfo.GetVersionInfo(path).FileDescription?.Trim();
                if (!string.IsNullOrEmpty(d) && d.Length <= 40 && !d.Contains('\\') && !d.Equals("Application", StringComparison.OrdinalIgnoreCase)) result = d;
            }
        }
        catch { }
        _friendly[name] = result;
        return result;
    }
}
