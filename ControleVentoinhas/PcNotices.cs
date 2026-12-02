using System.Collections.Concurrent;
using System.Globalization;
using System.Text.RegularExpressions;

namespace ControleVentoinhas;

// =====================================================================================
//  Avisos do PC no celular (3.21): download terminou, render pronto, jogo atualizado.
//  Olha a pasta Downloads, os jogos da Steam e os programas de render; cada aviso vai no
//  status (campo "notices") e o celular mostra como notificação. Comum ao Windows e ao Linux.
//  Também: o próximo desligamento ("shutdown" no status), para o widget com a contagem.
// =====================================================================================

/// <summary>Quais avisos o PC manda para o celular (config.json).</summary>
public sealed class NoticePrefs
{
    public bool Download { get; set; } = true;
    public bool Render { get; set; } = true;
    public bool GameUpdate { get; set; } = true;
    /// <summary>Programas de render a mais (nome do executável, sem .exe).</summary>
    public List<string> ExtraRenderApps { get; set; } = new();
}

/// <summary>Um aviso. Id cresce sempre (milissegundos desde 1970), mesmo depois de reabrir o programa.</summary>
public sealed record NoticeDto(long Id, string Kind, string Title, string Text, int AgeSec);

/// <summary>Próximo desligamento. Kind: pending (aviso de 30 s contando), timer, schedule (horário de todo dia) ou download.</summary>
public sealed record ShutdownDto(string Kind, int? SecondsLeft, string? At, string Text, string Action = "shutdown");

public static class ShutdownPlan
{
    static readonly CultureInfo Br = CultureInfo.GetCultureInfo("pt-BR");

    /// <summary>O que vem primeiro: aviso contando, timer, horário de todo dia ou fim do download.</summary>
    public static ShutdownDto? Next(PowerControl pw, AppConfig cfg, bool gameRunning)
    {
        var now = DateTime.Now;
        if (pw.PendingAction is string a && pw.PendingAt is DateTime p)
        {
            string verb = a == "restart" ? "Reinicia" : "Desliga";
            return new ShutdownDto("pending", Secs(p - now), p.ToString("HH:mm", Br), $"{verb} em instantes · {pw.PendingReason}", a);
        }
        ShutdownDto? best = null;
        if (pw.TimerAt is DateTime t)
            best = new ShutdownDto("timer", Secs(t - now), t.ToString("HH:mm", Br), $"Timer: desliga às {t:HH:mm}");
        if (PowerPrefs.TryTime(cfg.Power.ShutdownAt, out var at))
        {
            var target = now.Date + at;
            if (target <= now) target = target.AddDays(1);
            if (best == null || target < pw.TimerAt)
                best = new ShutdownDto("schedule", Secs(target - now), cfg.Power.ShutdownAt,
                    $"Desliga às {cfg.Power.ShutdownAt} (todo dia)" + (cfg.Power.SkipIfGame && gameRunning ? " · não desliga com jogo aberto" : ""));
        }
        if (best == null && pw.AfterIdleNetwork)
        {
            int idle = pw.NetworkIdleSec ?? 0;
            best = new ShutdownDto("download", null, null,
                idle >= 30 ? $"Desliga quando o download acabar · internet parada há {idle / 60} min de 10" : "Desliga quando o download acabar");
        }
        return best;
    }

    static int Secs(TimeSpan t) => Math.Max(0, (int)Math.Ceiling(t.TotalSeconds));
}

public sealed class PcNotices : IDisposable
{
    const int Keep = 8;
    static readonly TimeSpan ShowFor = TimeSpan.FromMinutes(30);

    readonly AppConfig _cfg;
    readonly Func<bool> _gameRunning;
    readonly Func<float?> _gpuLoad;
    readonly ConcurrentQueue<(NoticeDto N, DateTime At)> _recent = new();
    readonly System.Threading.Timer _timer;
    readonly object _gate = new();
    long _lastId;
    int _ticks;
    bool _disposed;

    /// <summary>Só procura com o celular ligado (null = sempre).</summary>
    public Func<bool>? Active { get; set; }

    /// <summary>Aviso novo (fora da thread da interface).</summary>
    public event Action<NoticeDto>? Added;

    public PcNotices(AppConfig cfg, Func<bool> gameRunning, Func<float?> gpuLoad)
    {
        _cfg = cfg;
        _gameRunning = gameRunning;
        _gpuLoad = gpuLoad;
        _timer = new System.Threading.Timer(_ => Tick(), null, 15_000, 4_000);
    }

    /// <summary>Avisos dos últimos 30 minutos (o celular mostra só os que ainda não viu).</summary>
    public List<NoticeDto> Recent()
    {
        var now = DateTime.Now;
        return _recent.Where(x => now - x.At < ShowFor).Select(x => x.N with { AgeSec = (int)(now - x.At).TotalSeconds }).ToList();
    }

    public void Add(string kind, string title, string text)
    {
        long id;
        lock (_gate) { id = Math.Max(_lastId + 1, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()); _lastId = id; }
        var n = new NoticeDto(id, kind, title, text, 0);
        _recent.Enqueue((n, DateTime.Now));
        while (_recent.Count > Keep && _recent.TryDequeue(out _)) { }
        try { Added?.Invoke(n); } catch { }
    }

    void Tick()
    {
        if (_disposed || Active?.Invoke() == false || !Monitor.TryEnter(_timer)) return;
        try
        {
            _ticks++;
            var p = _cfg.Notices;
            if (p.Download) Try(CheckDownloads);
            if (p.Render && _ticks % 2 == 0) Try(CheckRender);
            if (p.GameUpdate && _ticks % 4 == 1) Try(CheckSteam);
        }
        finally { Monitor.Exit(_timer); }
    }

    static void Try(Action a) { try { a(); } catch { } }

    // ================= Downloads =================

    static readonly string[] TempExt = { ".crdownload", ".part", ".partial", ".download", ".opdownload", ".tmp", ".!qb", ".!ut", ".aria2", ".filepart", ".dtapart" };
    readonly Dictionary<string, (long Size, int Stable, bool Old)> _files = new(StringComparer.Ordinal);
    bool _filesPrimed;

    void CheckDownloads()
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var dir in NoticePaths.DownloadDirs())
        {
            IEnumerable<FileInfo> list;
            try { list = new DirectoryInfo(dir).EnumerateFiles(); } catch { continue; }
            foreach (var f in list)
            {
                string path = f.FullName;
                seen.Add(path);
                bool temp = TempExt.Any(e => f.Name.EndsWith(e, StringComparison.OrdinalIgnoreCase)) || f.Name.StartsWith(".", StringComparison.Ordinal);
                long size;
                try { size = f.Length; } catch { continue; }
                if (!_files.TryGetValue(path, out var st))
                {
                    // O que já estava lá quando o programa abriu não conta; arquivo antigo que só apareceu agora
                    // (movido de outra pasta) também não.
                    bool old = !_filesPrimed || DateTime.Now - f.LastWriteTime > TimeSpan.FromMinutes(5) && DateTime.Now - f.CreationTime > TimeSpan.FromMinutes(5);
                    _files[path] = (size, 0, old || temp);
                    continue;
                }
                if (st.Old) continue;
                if (size != st.Size || size == 0) { _files[path] = (size, 0, false); continue; }
                // Tamanho parado por 2 leituras seguidas (8 s): terminou
                if (st.Stable + 1 >= 2)
                {
                    _files[path] = (size, 2, true);
                    if (size >= 256 * 1024)
                        Add("download", "Download terminou", $"{f.Name} · {Size(size)}");
                }
                else _files[path] = (size, st.Stable + 1, false);
            }
        }
        foreach (var k in _files.Keys.Where(k => !seen.Contains(k)).ToList()) _files.Remove(k);
        _filesPrimed = true;
    }

    static string Size(long b) => b >= 1L << 30 ? (b / (double)(1L << 30)).ToString("0.0", CultureInfo.GetCultureInfo("pt-BR")) + " GB"
        : b >= 1L << 20 ? $"{b >> 20} MB" : $"{b >> 10} KB";

    // ================= Render =================

    /// <summary>Programas de render conhecidos (nome do executável, sem .exe, minúsculas) → nome bonito.</summary>
    static readonly Dictionary<string, string> RenderApps = new(StringComparer.OrdinalIgnoreCase)
    {
        ["blender"] = "Blender", ["ffmpeg"] = "FFmpeg", ["handbrakecli"] = "HandBrake", ["handbrake.worker"] = "HandBrake", ["handbrake"] = "HandBrake",
        ["ghb"] = "HandBrake", ["adobe media encoder"] = "Media Encoder", ["adobe premiere pro"] = "Premiere Pro", ["afterfx"] = "After Effects",
        ["aerender"] = "After Effects", ["resolve"] = "DaVinci Resolve", ["vegas"] = "Vegas", ["vegas200"] = "Vegas", ["vegas210"] = "Vegas",
        ["vegas220"] = "Vegas", ["melt"] = "Kdenlive/Shotcut", ["kdenlive_render"] = "Kdenlive", ["shotcut"] = "Shotcut", ["obs64"] = "",
        ["cinema 4d"] = "Cinema 4D", ["commandline"] = "", ["3dsmax"] = "3ds Max", ["maya"] = "Maya", ["houdini"] = "Houdini", ["hython"] = "Houdini",
        ["unrealeditor"] = "Unreal Engine", ["capcut"] = "CapCut", ["filmora"] = "Filmora", ["avidemux"] = "Avidemux", ["natron"] = "Natron",
        ["natronrenderer"] = "Natron", ["darktable-cli"] = "darktable", ["rawtherapee-cli"] = "RawTherapee", ["olive-editor"] = "Olive",
    };

    sealed class RenderState { public DateTime Since, LastBusy; public bool Rendering; public string Name = ""; }
    readonly Dictionary<string, RenderState> _render = new(StringComparer.OrdinalIgnoreCase);

    void CheckRender()
    {
        var extra = _cfg.Notices.ExtraRenderApps;
        var groups = ProcessWatch.Instance.Groups();
        var now = DateTime.Now;
        bool game = _gameRunning();
        float gpu = _gpuLoad() ?? 0;
        var present = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var g in groups)
        {
            string exe = Path.GetFileNameWithoutExtension(g.Exe);
            string? pretty = RenderApps.TryGetValue(exe, out var n) ? n : extra.Any(e => e.Equals(exe, StringComparison.OrdinalIgnoreCase)) ? g.Name : null;
            if (pretty == null || pretty.Length == 0) continue;
            present.Add(exe);
            // Ocupado: usa ao menos um núcleo inteiro, ou (render pela placa de vídeo) a GPU cheia sem jogo aberto
            // (g.Cpu é % do PC inteiro: 1 núcleo cheio num Ryzen de 16 threads = 6,25%)
            double cores = g.Cpu * Environment.ProcessorCount / 100.0;
            bool busy = cores >= 0.9 || (gpu >= 70 && !game && cores >= 0.15);
            if (!_render.TryGetValue(exe, out var st)) _render[exe] = st = new RenderState { Since = now, Name = pretty };
            if (busy)
            {
                if (!st.Rendering && st.LastBusy == default) st.Since = now;
                st.LastBusy = now;
                if (!st.Rendering && now - st.Since >= TimeSpan.FromSeconds(60)) st.Rendering = true;
            }
            else if (st.Rendering && now - st.LastBusy >= TimeSpan.FromSeconds(25)) Done(exe, st, closed: false);
            else if (!st.Rendering && st.LastBusy != default && now - st.LastBusy > TimeSpan.FromSeconds(20)) st.LastBusy = default;
        }
        foreach (var (exe, st) in _render.ToList())
        {
            if (present.Contains(exe)) continue;
            if (st.Rendering) Done(exe, st, closed: true);
            _render.Remove(exe);
        }
    }

    void Done(string exe, RenderState st, bool closed)
    {
        var dur = st.LastBusy - st.Since;
        st.Rendering = false;
        st.LastBusy = default;
        Add("render", $"Render pronto: {st.Name}", $"Trabalhou por {TimelineText.Dur(dur.TotalSeconds)}" + (closed ? " · o programa fechou" : ""));
    }

    // ================= Jogos da Steam =================

    readonly Dictionary<string, (DateTime Write, string Name, long Updated, int Flags)> _apps = new(StringComparer.Ordinal);
    bool _appsPrimed;
    static readonly Regex Kv = new("^\\s*\"(\\w+)\"\\s+\"([^\"]*)\"", RegexOptions.Compiled);

    void CheckSteam()
    {
        foreach (var lib in NoticePaths.SteamLibraries())
        {
            IEnumerable<string> files;
            try { files = Directory.EnumerateFiles(lib, "appmanifest_*.acf"); } catch { continue; }
            foreach (var file in files)
            {
                DateTime write;
                try { write = File.GetLastWriteTimeUtc(file); } catch { continue; }
                if (_apps.TryGetValue(file, out var old) && old.Write == write) continue;
                string name = ""; long updated = 0; int flags = 0;
                try
                {
                    foreach (var line in File.ReadLines(file))
                    {
                        var m = Kv.Match(line);
                        if (!m.Success) continue;
                        switch (m.Groups[1].Value)
                        {
                            case "name": name = m.Groups[2].Value; break;
                            case "LastUpdated": long.TryParse(m.Groups[2].Value, out updated); break;
                            case "StateFlags": int.TryParse(m.Groups[2].Value, out flags); break;
                        }
                    }
                }
                catch { continue; }
                _apps[file] = (write, name, updated, flags);
                if (!_appsPrimed || name.Length == 0 || flags != 4) continue;   // 4 = pronto para jogar
                if (name.StartsWith("Steamworks", StringComparison.OrdinalIgnoreCase) || name.StartsWith("Proton", StringComparison.OrdinalIgnoreCase)
                    || name.StartsWith("Steam Linux Runtime", StringComparison.OrdinalIgnoreCase)) continue;
                if (old.Name == null) Add("game_update", "Jogo instalado", $"{name} está pronto para jogar (Steam)");
                else if (updated > old.Updated || old.Flags != 4) Add("game_update", "Jogo atualizado", $"{name} terminou de atualizar (Steam)");
            }
        }
        _appsPrimed = true;
    }

    public void Dispose()
    {
        _disposed = true;
        _timer.Dispose();
    }
}

/// <summary>Onde procurar: pastas de download e bibliotecas da Steam (no Linux, de cada usuário com pasta em /home).</summary>
public static class NoticePaths
{
    static List<string>? _steam;
    static DateTime _steamAt;

    public static IEnumerable<string> DownloadDirs()
    {
        var list = new List<string>();
        if (OperatingSystem.IsWindows())
        {
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            list.Add(Path.Combine(home, "Downloads"));
        }
        else
        {
            foreach (var home in Homes())
            {
                string? xdg = XdgDownload(home);
                if (xdg != null) list.Add(xdg);
                list.Add(Path.Combine(home, "Downloads"));
                list.Add(Path.Combine(home, "Transferências"));
            }
        }
        return list.Distinct().Where(Directory.Exists);
    }

    static string? XdgDownload(string home)
    {
        try
        {
            foreach (var line in File.ReadLines(Path.Combine(home, ".config", "user-dirs.dirs")))
                if (line.StartsWith("XDG_DOWNLOAD_DIR=", StringComparison.Ordinal))
                    return line[17..].Trim('"').Replace("$HOME", home);
        }
        catch { }
        return null;
    }

    static IEnumerable<string> Homes()
    {
        try
        {
            if (Environment.UserName != "root") return new[] { Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) };
            return Directory.GetDirectories("/home");
        }
        catch { return Array.Empty<string>(); }
    }

    /// <summary>Pastas steamapps (a principal e as das outras bibliotecas). Procura de novo a cada 10 min.</summary>
    public static List<string> SteamLibraries()
    {
        if (_steam != null && DateTime.Now - _steamAt < TimeSpan.FromMinutes(10)) return _steam;
        var roots = new List<string>();
        if (OperatingSystem.IsWindows())
        {
#if WINDOWS
            try
            {
                using var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
                if (k?.GetValue("SteamPath") is string sp) roots.Add(sp.Replace('/', '\\'));
            }
            catch { }
#endif
            roots.Add(@"C:\Program Files (x86)\Steam");
        }
        else
        {
            foreach (var home in Homes())
            {
                roots.Add(Path.Combine(home, ".steam", "steam"));
                roots.Add(Path.Combine(home, ".local", "share", "Steam"));
                roots.Add(Path.Combine(home, ".var", "app", "com.valvesoftware.Steam", ".local", "share", "Steam"));
            }
        }
        var libs = new List<string>();
        foreach (var r in roots)
        {
            string apps = Path.Combine(r, "steamapps");
            if (!Directory.Exists(apps)) continue;
            libs.Add(apps);
            try
            {
                foreach (var line in File.ReadLines(Path.Combine(apps, "libraryfolders.vdf")))
                {
                    var m = Regex.Match(line, "^\\s*\"path\"\\s+\"([^\"]+)\"");
                    if (m.Success) libs.Add(Path.Combine(m.Groups[1].Value.Replace(@"\\", @"\"), "steamapps"));
                }
            }
            catch { }
        }
        _steam = libs.Select(l => { try { return Path.GetFullPath(l); } catch { return l; } })
            .Distinct(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal).Where(Directory.Exists).ToList();
        _steamAt = DateTime.Now;
        return _steam;
    }
}
