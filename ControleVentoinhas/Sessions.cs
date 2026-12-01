using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace ControleVentoinhas;

// =====================================================================================
//  Sessões: quando um jogo (ou programa escolhido) abre, grava um datalog com todas as
//  temperaturas e ventoinhas; quando fecha, analisa e mostra recomendações.
// =====================================================================================

public sealed record WatchedProcess(int Pid, string Exe, string Name);

/// <summary>
/// Olha a lista de processos a cada 3 s (numa thread do pool) e avisa quando um jogo abre ou fecha.
/// Só examina processos novos, então custa quase nada.
/// </summary>
public sealed class GameWatcher : IDisposable
{
    static readonly string[] Markers =
    {
        @"\steamapps\common\", @"\epic games\", @"\gog galaxy\games\", @"\gog games\", @"\xboxgames\",
        @"\ea games\", @"\ubisoft game launcher\games\", @"\riot games\", @"\battle.net\games\",
#if !WINDOWS
        // Linux: Heroic (Epic/GOG) e itch.io; a Steam (nativo e Proton) já entra pelo "steamapps\common"
        @"\games\heroic\", @"\.config\itch\apps\",
#endif
    };
    static readonly string[] NotGames =
    {
        "crash", "report", "launcher", "helper", "update", "unins", "setup", "redist", "anticheat", "battleye",
        "prereq", "install", "overlay", "webhelper", "cefprocess", "service", "dxsetup", "vcredist", "bootstrap"
    };

    readonly System.Threading.Timer _timer;
    readonly SynchronizationContext? _ui = SynchronizationContext.Current;
    readonly object _lock = new();
    readonly Dictionary<int, (string Path, DateTime First, bool Manual)> _pending = new();
    readonly HashSet<int> _rejected = new();
    bool _detect;
    HashSet<string> _apps = new(StringComparer.OrdinalIgnoreCase);
    int? _tracked;
    WatchedProcess? _current;
    int _busy;

    public event Action<WatchedProcess>? Started;
    public event Action<int>? Exited;

    /// <summary>Tem um jogo (ou programa da lista) aberto agora.</summary>
    public bool Tracking { get { lock (_lock) return _tracked != null; } }
    /// <summary>O jogo (ou programa da lista) aberto agora.</summary>
    public WatchedProcess? Current { get { lock (_lock) return _tracked != null ? _current : null; } }

    public GameWatcher(DatalogPrefs prefs)
    {
        Update(prefs);
        _timer = new System.Threading.Timer(_ => Poll(), null, 4000, 3000);
    }

    /// <summary>Chamado pela interface quando o usuário muda as opções.</summary>
    public void Update(DatalogPrefs p)
    {
        lock (_lock)
        {
            _detect = p.DetectGames;
            _apps = new HashSet<string>(p.Apps.Select(a => a.Trim().Replace(".exe", "", StringComparison.OrdinalIgnoreCase)).Where(a => a.Length > 0), StringComparer.OrdinalIgnoreCase);
            _pending.Clear();
            _rejected.Clear();
        }
    }

    void Poll()
    {
        if (Interlocked.Exchange(ref _busy, 1) == 1) return;
        Process[] procs = Array.Empty<Process>();
        try
        {
            procs = Process.GetProcesses();
            var alive = new HashSet<int>(procs.Select(p => p.Id));
            WatchedProcess? started = null; int? exited = null;
            lock (_lock)
            {
                if (_tracked is int t && !alive.Contains(t)) { _tracked = null; _current = null; exited = t; }
                _rejected.RemoveWhere(id => !alive.Contains(id));
                foreach (var id in _pending.Keys.Where(id => !alive.Contains(id)).ToList()) _pending.Remove(id);

                if (_tracked == null && (_detect || _apps.Count > 0))
                {
                    var now = DateTime.UtcNow;
                    foreach (var p in procs)
                    {
                        int id = p.Id;
                        if (id <= 4 || _rejected.Contains(id)) continue;
                        if (!_pending.TryGetValue(id, out var info))
                        {
                            var path = ImagePath(id);
                            bool manual = false;
                            if (path == null || !(manual = IsApp(path)) && !IsGame(path)) { _rejected.Add(id); continue; }
                            _pending[id] = info = (path, now, manual);
                        }
                        bool window;
#if WINDOWS
                        try { window = p.MainWindowHandle != IntPtr.Zero; } catch { window = false; }
#else
                        window = now - info.First > TimeSpan.FromSeconds(10);   // Linux: sem janela no Process; aberto há 10 s já conta
#endif
                        if (window || (info.Manual && now - info.First > TimeSpan.FromSeconds(20)))
                        {
                            _pending.Remove(id);
                            _tracked = id;
                            started = _current = new WatchedProcess(id, Path.GetFileNameWithoutExtension(info.Path), DisplayName(info.Path));
                            break;
                        }
                        if (now - info.First > TimeSpan.FromMinutes(3)) { _pending.Remove(id); _rejected.Add(id); }
                    }
                }
            }
            if (exited is int e) Post(() => Exited?.Invoke(e));
            if (started != null) Post(() => Started?.Invoke(started));
        }
        catch { /* lista de processos pode falhar de vez em quando; tenta de novo no próximo ciclo */ }
        finally
        {
            foreach (var p in procs) p.Dispose();
            Volatile.Write(ref _busy, 0);
        }
    }

    void Post(Action a)
    {
        if (_ui != null) _ui.Post(_ => a(), null); else a();
    }

    bool IsApp(string path) => _apps.Contains(Path.GetFileNameWithoutExtension(path));

    bool IsGame(string path)
    {
        if (!_detect) return false;
        var low = path.ToLowerInvariant().Replace('/', '\\');
        if (!Markers.Any(low.Contains)) return false;
#if !WINDOWS
        // Linux: o Proton e o ambiente da Steam também moram em steamapps\common, mas não são jogos
        if (LinuxNotGames.Any(low.Contains)) return false;
#endif
        var exe = Path.GetFileNameWithoutExtension(low);
        return !NotGames.Any(exe.Contains);
    }

    /// <summary>Nome bonito: a pasta do jogo (ex.: "Cyberpunk 2077"), senão o nome do produto, senão o .exe.</summary>
    static string DisplayName(string path)
    {
        var norm = path.Replace('/', '\\');   // no Linux os caminhos usam "/"
        var low = norm.ToLowerInvariant();
        foreach (var m in Markers)
        {
            int i = low.IndexOf(m, StringComparison.Ordinal);
            if (i < 0) continue;
            var rest = norm[(i + m.Length)..];
            int s = rest.IndexOf('\\');
            if (s > 0) return rest[..s];
        }
        try
        {
            var v = FileVersionInfo.GetVersionInfo(path);
            if (!string.IsNullOrWhiteSpace(v.ProductName)) return v.ProductName.Trim();
            if (!string.IsNullOrWhiteSpace(v.FileDescription)) return v.FileDescription.Trim();
        }
        catch { }
        return Path.GetFileNameWithoutExtension(path);
    }

#if WINDOWS
    [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool QueryFullProcessImageName(IntPtr h, int flags, StringBuilder sb, ref int size);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);

    static string? ImagePath(int pid)
    {
        var h = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, pid);
        if (h == IntPtr.Zero) return null;
        try
        {
            var sb = new StringBuilder(1024); int n = sb.Capacity;
            return QueryFullProcessImageName(h, 0, sb, ref n) ? sb.ToString(0, n) : null;
        }
        finally { CloseHandle(h); }
    }
#else
    static readonly string[] LinuxNotGames =
    {
        @"\steamapps\common\proton", @"\steamapps\common\steamlinuxruntime", @"\steamapps\common\steamworks shared",
        @"\pressure-vessel\", @"\steam-runtime", @"\compatibilitytools.d\",
    };

    /// <summary>
    /// Linux: o executável do processo. Jogos do Windows rodando no Proton/Wine aparecem pelo .exe da linha
    /// de comando ("Z:\home\...\Jogo.exe"), que vira um caminho do Linux ("/home/.../Jogo.exe").
    /// </summary>
    static string? ImagePath(int pid)
    {
        try
        {
            var args = File.ReadAllText($"/proc/{pid}/cmdline").Split('\0', StringSplitOptions.RemoveEmptyEntries);
            foreach (var a in args.Take(4))
                if (a.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                {
                    var p = a.Replace('\\', '/');
                    if (p.Length > 2 && p[1] == ':') p = p[2..];   // tira a letra do drive do Wine
                    return p;
                }
            var exe = new FileInfo($"/proc/{pid}/exe").LinkTarget;
            return string.IsNullOrEmpty(exe) ? null : exe;
        }
        catch { return null; }
    }
#endif

    /// <summary>Programas com janela abertos agora (para o usuário escolher qual monitorar).</summary>
    public static List<(string Exe, string Title)> OpenWindows()
    {
        var list = new List<(string, string)>();
        foreach (var p in Process.GetProcesses())
        {
            using (p)
            {
                try
                {
                    if (p.MainWindowHandle == IntPtr.Zero || string.IsNullOrWhiteSpace(p.MainWindowTitle)) continue;
                    if (p.Id == Environment.ProcessId) continue;
                    list.Add((p.ProcessName, p.MainWindowTitle));
                }
                catch { }
            }
        }
        return list.DistinctBy(x => x.Item1.ToLowerInvariant()).OrderBy(x => x.Item1, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public void Dispose() => _timer.Dispose();
}

// ------------------------------------ Gravação ------------------------------------

/// <summary>Grava as leituras de uma sessão em CSV (abre no Excel) e guarda tudo em memória para a análise.</summary>
public sealed class SessionRecorder
{
    static readonly CultureInfo Br = CultureInfo.GetCultureInfo("pt-BR");

    public string Name { get; }
    public string Exe { get; }
    public int? Pid { get; }
    public DateTime Start { get; } = DateTime.Now;
    public string Dir { get; }
    public string CsvPath => Path.Combine(Dir, "datalog.csv");

    public readonly List<(string Id, string Label, string DefaultLabel)> TempCols;
    public readonly List<(string Id, string Name, bool Visible, bool IsGpu)> FanCols;
    public readonly List<float> Secs = new();
    public readonly List<float[]> Temps = new();   // CPU, GPU, depois TempCols
    public readonly List<float[]> FanPct = new();
    public readonly List<float[]> FanRpm = new();
    public readonly List<bool> Safety = new();
    public readonly Dictionary<string, float> AlertSecs = new();
    public readonly List<string> Profiles = new();
    /// <summary>Energia estimada na tomada durante a sessão (Wh), tempo com leitura de energia e pico (W).</summary>
    public double WallWh { get; private set; }
    public double PowerSecs { get; private set; }
    public float PeakW { get; private set; }

    StreamWriter? _csv;
    DateTime? _last;
    float _t;

    public float Seconds => _t;

    public SessionRecorder(string name, string exe, int? pid, HardwareService hw, Func<string, bool> hidden)
    {
        Name = name; Exe = exe; Pid = pid;
        string safe = string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)).Trim();
        if (safe.Length > 40) safe = safe[..40];
        Dir = Path.Combine(SessionStore.Folder, $"{Start:yyyyMMdd-HHmmss} {safe}");
        Directory.CreateDirectory(Dir);
        TempCols = hw.Temps.Where(t => !hidden(t.Id)).Select(t => (t.Id, t.Label, t.DefaultLabel)).ToList();
        FanCols = hw.Fans.Select(f => (f.Id, f.Info.Name, f.Info.Visible, f.IsGpu)).ToList();

        _csv = new StreamWriter(CsvPath, false, new UTF8Encoding(true));
        var h = new List<string> { "Hora", "Segundos", "Perfil", "CPU (°C)", "GPU (°C)" };
        h.AddRange(TempCols.Select(c => $"{c.Label} (°C)"));
        h.AddRange(FanCols.Select(f => $"{f.Name} (%)"));
        h.AddRange(FanCols.Select(f => $"{f.Name} (RPM)"));
        h.AddRange(new[] { "CPU (W)", "GPU (W)", "PC na tomada (W, estimativa)" });
        _csv.WriteLine(string.Join(';', h.Select(Csv)));
    }

    static string Csv(string s) => s.Contains(';') || s.Contains('"') ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
    static string N(float v) => float.IsNaN(v) ? "" : v.ToString("0.#", Br);

    public void Add(HardwareSnapshot s, string profile, PowerReading? power = null)
    {
        if (_last is DateTime l)
        {
            var dt = (float)(s.Time - l).TotalSeconds;
            if (dt <= 0) return;            // mesma leitura de novo
            _t += Math.Min(dt, 5);          // um travamento longo não conta como horas de jogo
        }
        float step = _last == null ? 0 : Math.Min((float)(s.Time - _last.Value).TotalSeconds, 5);
        _last = s.Time;

        var temps = new float[2 + TempCols.Count];
        temps[0] = s.Cpu ?? float.NaN; temps[1] = s.Gpu ?? float.NaN;
        for (int i = 0; i < TempCols.Count; i++) temps[2 + i] = s.Temps.GetValueOrDefault(TempCols[i].Id) ?? float.NaN;
        var pct = new float[FanCols.Count]; var rpm = new float[FanCols.Count];
        for (int i = 0; i < FanCols.Count && i < s.Fans.Length; i++)
        {
            pct[i] = s.Fans[i].ZeroRpm ? 0 : s.Fans[i].Applied ?? float.NaN;
            rpm[i] = s.Fans[i].Rpm ?? float.NaN;
        }
        Secs.Add(_t); Temps.Add(temps); FanPct.Add(pct); FanRpm.Add(rpm); Safety.Add(s.SafetyActive);
        foreach (var id in s.AlertsActive) AlertSecs[id] = AlertSecs.GetValueOrDefault(id) + step;
        if (Profiles.Count == 0 || Profiles[^1] != profile) Profiles.Add(profile);
        if (power is PowerReading pw)
        {
            WallWh += pw.Wall * step / 3600;
            PowerSecs += step;
            if (pw.Wall > PeakW) PeakW = pw.Wall;
        }

        if (_csv == null) return;
        var row = new StringBuilder();
        row.Append(s.Time.ToString("HH:mm:ss")).Append(';').Append(N(_t)).Append(';').Append(Csv(profile));
        foreach (var v in temps) row.Append(';').Append(N(v));
        foreach (var v in pct) row.Append(';').Append(N(v));
        foreach (var v in rpm) row.Append(';').Append(N(v));
        if (power is PowerReading pr) row.Append(';').Append(N(pr.Cpu)).Append(';').Append(N(pr.Gpu)).Append(';').Append(N(pr.Wall));
        else row.Append(";;;");
        try
        {
            _csv.WriteLine(row);
            if (Secs.Count % 30 == 0) _csv.Flush();
        }
        catch { _csv.Dispose(); _csv = null; }   // disco cheio etc.: continua analisando em memória
    }

    public void Close()
    {
        try { _csv?.Dispose(); } catch { }
        _csv = null;
    }
}

// ------------------------------------ Relatório ------------------------------------

public sealed class SessionStat
{
    public string Label { get; set; } = "";
    public float Avg { get; set; }
    public float Max { get; set; }
    public string Unit { get; set; } = "°C";
}

public sealed class SessionFinding
{
    /// <summary>0 = tudo certo/dica, 1 = atenção, 2 = problema.</summary>
    public int Level { get; set; }
    public string Title { get; set; } = "";
    public string Detail { get; set; } = "";
}

public sealed class SessionReport
{
    public string Name { get; set; } = "";
    public string Exe { get; set; } = "";
    public DateTime Start { get; set; }
    public float Seconds { get; set; }
    public string Profile { get; set; } = "";
    public List<SessionStat> Stats { get; set; } = new();
    public List<SessionFinding> Findings { get; set; } = new();
    public string? AiText { get; set; }
    /// <summary>Energia estimada na tomada (Wh), média e pico (W). null em sessões gravadas antes da versão 3.3.</summary>
    public float? EnergyWh { get; set; }
    public float? AvgW { get; set; }
    public float? PeakW { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public string Dir { get; set; } = "";
    [System.Text.Json.Serialization.JsonIgnore] public string CsvPath => Path.Combine(Dir, "datalog.csv");

    public string Duration => Seconds >= 3600 ? $"{(int)(Seconds / 3600)} h {(int)(Seconds % 3600 / 60):00} min" : $"{Math.Max(1, (int)(Seconds / 60))} min";
    public int Problems => Findings.Count(f => f.Level > 0);
}

public static class SessionStore
{
    static readonly JsonSerializerOptions Opts = new() { WriteIndented = true };
    public static string Folder => Path.Combine(AppConfig.Folder, "sessoes");

    public static void Save(SessionReport r)
    {
        try { File.WriteAllText(Path.Combine(r.Dir, "relatorio.json"), JsonSerializer.Serialize(r, Opts)); } catch { }
    }

    public static List<SessionReport> List(int max = 30)
    {
        var list = new List<SessionReport>();
        if (!Directory.Exists(Folder)) return list;
        foreach (var d in Directory.GetDirectories(Folder).OrderByDescending(d => d, StringComparer.Ordinal).Take(max))
        {
            try
            {
                var r = JsonSerializer.Deserialize<SessionReport>(File.ReadAllText(Path.Combine(d, "relatorio.json")));
                if (r != null) { r.Dir = d; list.Add(r); }
            }
            catch { }
        }
        return list;
    }

    /// <summary>Apaga as sessões mais antigas além do limite.</summary>
    public static void Prune(int keep)
    {
        try
        {
            foreach (var d in Directory.GetDirectories(Folder).OrderByDescending(d => d, StringComparer.Ordinal).Skip(keep))
                Directory.Delete(d, true);
        }
        catch { }
    }

    public static void Delete(SessionReport r)
    {
        try { Directory.Delete(r.Dir, true); } catch { }
    }

    /// <summary>Id de uma sessão para o celular: o nome da pasta dela.</summary>
    public static string IdOf(SessionReport r) => Path.GetFileName(r.Dir);

    /// <summary>Acha uma sessão terminada pelo nome da pasta (só pastas dentro de "sessoes"; nada de "..").</summary>
    public static SessionReport? Find(string? id)
    {
        if (string.IsNullOrWhiteSpace(id) || id.Length > 120 || id is "." or ".." || id.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return null;
        try
        {
            string root = Path.GetFullPath(Folder);
            string dir = Path.GetFullPath(Path.Combine(root, id));
            if (!string.Equals(Path.GetDirectoryName(dir), root.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase)) return null;
            string json = Path.Combine(dir, "relatorio.json");
            if (!File.Exists(json)) return null;
            var r = JsonSerializer.Deserialize<SessionReport>(File.ReadAllText(json));
            if (r != null) r.Dir = Path.Combine(Folder, Path.GetFileName(dir));
            return r;
        }
        catch { return null; }
    }
}

// ------------------------------------ Análise ------------------------------------

/// <summary>Regras simples que olham o datalog e dizem o que está errado e o que fazer.</summary>
public static class SessionAnalyzer
{
    static bool IsDrive(string id) => id.StartsWith("/nvme", StringComparison.Ordinal) || id.StartsWith("/hdd", StringComparison.Ordinal) || id.StartsWith("/ssd", StringComparison.Ordinal) || id.StartsWith("/storage", StringComparison.Ordinal);

    static string Dur(float s) => s >= 120 ? $"{s / 60:0} min" : $"{s:0} s";

    public static SessionReport Analyze(SessionRecorder r, AppConfig cfg, HardwareService hw)
    {
        var rep = new SessionReport
        {
            Name = r.Name, Exe = r.Exe, Start = r.Start, Seconds = r.Seconds, Dir = r.Dir,
            Profile = string.Join(" → ", r.Profiles)
        };
        if (r.PowerSecs > 0)
        {
            rep.EnergyWh = (float)r.WallWh;
            rep.AvgW = (float)(r.WallWh * 3600 / r.PowerSecs);
            rep.PeakW = r.PeakW;
        }
        int n = r.Temps.Count;
        if (n == 0) return rep;
        float dt = r.Seconds / Math.Max(1, n - 1);
        var F = rep.Findings;

        (float avg, float max, float p95, float nanFrac) Col(Func<float[], float> get)
        {
            var v = r.Temps.Select(get).Where(x => !float.IsNaN(x)).ToArray();
            if (v.Length == 0) return (float.NaN, float.NaN, float.NaN, 1);
            Array.Sort(v);
            return (v.Average(), v[^1], v[(int)(0.95 * (v.Length - 1))], 1 - v.Length / (float)n);
        }
        float SecsAbove(Func<float[], float> get, float lim) => r.Temps.Count(t => get(t) >= lim) * dt;

        // ---- Estatísticas ----
        var cpu = Col(t => t[0]); var gpu = Col(t => t[1]);
        if (!float.IsNaN(cpu.avg)) rep.Stats.Add(new SessionStat { Label = "CPU", Avg = cpu.avg, Max = cpu.max });
        if (!float.IsNaN(gpu.avg)) rep.Stats.Add(new SessionStat { Label = "GPU", Avg = gpu.avg, Max = gpu.max });

        var chartIds = new HashSet<string>(cfg.Sensors.Where(kv => kv.Value.InChart == true).Select(kv => kv.Key).Concat(hw.DefaultChartTemps.Select(t => t.Id)));
        for (int i = 0; i < r.TempCols.Count; i++)
        {
            var c = r.TempCols[i]; int k = 2 + i;
            var st = Col(t => t[k]);
            if (float.IsNaN(st.avg)) continue;
            string all = (c.Label + " " + c.DefaultLabel).ToLowerInvariant();
            bool named = cfg.Sensors.TryGetValue(c.Id, out var p) && p.Name != null;
            if (named || chartIds.Contains(c.Id) || r.AlertSecs.ContainsKey(c.Id) || all.Contains("vrm") || all.Contains("chipset") || all.Contains("hot spot") || all.Contains("junction") || IsDrive(c.Id))
                rep.Stats.Add(new SessionStat { Label = c.Label, Avg = st.avg, Max = st.max });
        }
        for (int i = 0; i < r.FanCols.Count; i++)
        {
            if (!r.FanCols[i].Visible) continue;
            int k = i;
            var p = r.FanPct.Select(x => x[k]).Where(x => !float.IsNaN(x)).ToArray();
            var rpm = r.FanRpm.Select(x => x[k]).Where(x => !float.IsNaN(x)).ToArray();
            if (rpm.Length > 0) rep.Stats.Add(new SessionStat { Label = r.FanCols[i].Name, Avg = rpm.Average(), Max = rpm.Max(), Unit = "RPM" });
            else if (p.Length > 0) rep.Stats.Add(new SessionStat { Label = r.FanCols[i].Name, Avg = p.Average(), Max = p.Max(), Unit = "%" });
        }

        // ---- Proteção ----
        float safeSecs = r.Safety.Count(x => x) * dt;
        if (safeSecs > 0)
            F.Add(new() { Level = 2, Title = $"A proteção de temperatura entrou ({Dur(safeSecs)} no total)",
                Detail = $"A CPU passou de {cfg.SafetyTemp:0} °C e todas as ventoinhas foram para 100%. Isso não deveria acontecer em uso normal: confira se o cooler da CPU está bem preso e a pasta térmica, e se a ventoinha da CPU sobe antes de chegar perto desse limite." });

        // ---- CPU ----
        bool ryzen = hw.CpuTemp?.Hardware.Name.Contains("Ryzen", StringComparison.OrdinalIgnoreCase) == true;
        if (!float.IsNaN(cpu.max))
        {
            if (cpu.max >= 90 || cpu.p95 >= 85)
                F.Add(new() { Level = cpu.max >= 90 ? 2 : 1, Title = $"CPU quente: chegou a {cpu.max:0} °C (média {cpu.avg:0} °C)",
                    Detail = $"Ficou acima de 85 °C por {Dur(SecsAbove(t => t[0], 85))}. Suba a curva da ventoinha da CPU entre 70 e 85 °C. " +
                             (ryzen ? "No Ryzen, o Curve Optimizer negativo ou o Eco Mode na BIOS baixam bastante a temperatura em jogos, quase sem perder desempenho. " : "") +
                             "Se mesmo com a ventoinha em 100% continuar assim, vale refazer a pasta térmica." });
            if (cpu.nanFrac > 0.2f)
                F.Add(new() { Level = 1, Title = "A leitura da CPU falhou em parte da sessão", Detail = $"Ficou sem valor em {cpu.nanFrac:P0} das leituras. Programas como o Armoury Crate ou o iCUE podem disputar o acesso ao sensor." });
        }

        // ---- GPU ----
        if (!float.IsNaN(gpu.max) && (gpu.max >= 80 || gpu.p95 >= 78))
        {
            var prof = cfg.Active;
            bool caseFollowsGpu = hw.Fans.Where(f => !f.IsGpu && f.Info.Visible).Any(f =>
            {
                var s = AppConfig.SettingsIn(prof, f.Id);
                return s.Mode == FanMode.Curva && s.AllCurves().Any(c => c.TempSource is TempIds.Gpu or TempIds.Max or TempIds.Media);
            });
            F.Add(new() { Level = gpu.max >= 85 ? 2 : 1, Title = $"GPU quente: chegou a {gpu.max:0} °C (média {gpu.avg:0} °C)",
                Detail = caseFollowsGpu
                    ? "As ventoinhas do gabinete já seguem a GPU. Deixe a curva delas mais forte entre 65 e 80 °C, ou melhore a entrada de ar na frente/embaixo."
                    : "Nenhuma ventoinha do gabinete segue a GPU, então elas não aceleram quando só a placa de vídeo esquenta (o normal em jogos). " +
                      "Nas ventoinhas da frente, adicione a temperatura \"GPU\" na curva (botão \"+ Temperatura\") ou use o Assistente IA para montar um perfil de jogo." });
        }

        // ---- Sensores com nome conhecido ----
        for (int i = 0; i < r.TempCols.Count; i++)
        {
            var c = r.TempCols[i]; int k = 2 + i;
            var st = Col(t => t[k]);
            if (float.IsNaN(st.max)) continue;
            string all = (c.Label + " " + c.DefaultLabel).ToLowerInvariant();
            if (IsDrive(c.Id) && st.max >= 65)
                F.Add(new() { Level = st.max >= 75 ? 2 : 1, Title = $"{c.Label} chegou a {st.max:0} °C",
                    Detail = "SSDs NVMe começam a perder velocidade (throttling) por volta de 70 °C. Um dissipador no SSD (muitas placas já vêm com um, embaixo de uma tampa) ou mais ar passando na frente da placa resolvem. Se ele fica embaixo da placa de vídeo, o calor dela também aquece o SSD." });
            else if (all.Contains("vrm") && st.max >= 90)
                F.Add(new() { Level = st.max >= 100 ? 2 : 1, Title = $"{c.Label} chegou a {st.max:0} °C",
                    Detail = "O VRM fica em volta do soquete da CPU e esquenta com carga alta. Uma ventoinha de exaustão no topo/traseira girando mais e um cooler de CPU que sopre ar por cima da placa ajudam muito." });
            else if (all.Contains("chipset") && st.max >= 85)
                F.Add(new() { Level = 1, Title = $"{c.Label} chegou a {st.max:0} °C",
                    Detail = "O chipset fica embaixo da placa de vídeo, onde o ar quase não passa. Ventoinhas da frente (parte de baixo) mais rápidas costumam resolver." });
            else if ((all.Contains("hot spot") || all.Contains("junction")) && st.max >= 100)
                F.Add(new() { Level = 1, Title = $"{c.Label} chegou a {st.max:0} °C",
                    Detail = "É o ponto mais quente da placa de vídeo. Acima de 100 °C já vale aumentar a curva da GPU e a entrada de ar do gabinete." });
            else if (all.Contains("systin") && !all.Contains("soquete") && st.max >= 50)
                F.Add(new() { Level = 1, Title = $"Dentro do gabinete está quente ({c.Label}: {st.max:0} °C)",
                    Detail = "O ar quente não está saindo. Aumente a exaustão (topo e traseira) e confira se a direção das ventoinhas está certa: frente puxando ar para dentro, topo e traseira soprando para fora." });
        }

        // ---- Avisos configurados ----
        foreach (var (id, secs) in r.AlertSecs.OrderByDescending(kv => kv.Value))
        {
            if (secs < dt) continue;
            var lim = cfg.Sensors.GetValueOrDefault(id)?.AlertTemp;
            F.Add(new() { Level = 1, Title = $"Aviso de {hw.TempLabel(id)} disparou ({Dur(secs)})",
                Detail = lim != null ? $"Ficou acima do limite de {lim:0} °C que você definiu na aba Sensores." : "Ficou acima do limite definido na aba Sensores." });
        }

        // ---- Ventoinhas ----
        var hot = (cpu.p95 >= 80) || (gpu.p95 >= 78);
        var atMax = new List<string>();
        for (int i = 0; i < r.FanCols.Count; i++)
        {
            var fc = r.FanCols[i];
            if (!fc.Visible) continue;
            int k = i;
            var pct = r.FanPct.Select(x => x[k]).ToArray();
            var rpm = r.FanRpm.Select(x => x[k]).ToArray();

            // Parada recebendo comando para girar
            float stalled = 0;
            for (int j = 0; j < pct.Length; j++) if (pct[j] >= 30 && !float.IsNaN(rpm[j]) && rpm[j] < 50) stalled += dt;
            if (stalled >= 10)
                F.Add(new() { Level = 2, Title = $"{fc.Name} ficou parada recebendo comando para girar ({Dur(stalled)})",
                    Detail = "Pode ser cabo solto, ventoinha travada ou com defeito, ou um mínimo baixo demais. Rode a calibração dela (Avançado → Calibrar) e confira a ligação." });

            // No máximo boa parte do tempo
            var valid = pct.Where(x => !float.IsNaN(x)).ToArray();
            if (valid.Length > 0 && valid.Count(x => x >= 95) / (float)valid.Length > 0.4f && hot && !fc.IsGpu) atMax.Add(fc.Name);

            // Subindo e descendo
            int flips = 0, dir = 0; float anchor = float.NaN;
            foreach (var x in valid)
            {
                if (float.IsNaN(anchor)) { anchor = x; continue; }
                float d = x - anchor;
                if (Math.Abs(d) < 4) continue;
                int nd = Math.Sign(d);
                if (dir != 0 && nd != dir) flips++;
                dir = nd; anchor = x;
            }
            float perMin = flips / Math.Max(1, r.Seconds / 60);
            if (r.Seconds >= 300 && perMin > 4)
            {
                var s = cfg.Settings(fc.Id);
                F.Add(new() { Level = 1, Title = $"{fc.Name} ficou subindo e descendo ({perMin:0} vezes por minuto)",
                    Detail = $"O barulho fica variando. Em Avançado, aumente \"Suavizar\" (hoje {s.SmoothingSec:0} s) para 6 a 8 s, ou a histerese (hoje {s.Hysteresis:0} °C) para 3 a 4 °C." });
            }
        }
        if (atMax.Count > 0)
            F.Add(new() { Level = 1, Title = "Ventoinhas no limite e mesmo assim esquentou",
                Detail = $"{string.Join(", ", atMax)} ficou em 100% mais de 40% do tempo. O resfriamento chegou no máximo: limpe a poeira e os filtros e confira o fluxo de ar. Se for comum, uma ventoinha a mais de entrada ajuda." });

        // ---- Dá para ser mais silencioso ----
        if (F.Count == 0 && cpu.max < 70 && (float.IsNaN(gpu.max) || gpu.max < 70))
        {
            var avgs = r.FanCols.Select((f, i) => (f, i)).Where(x => x.f.Visible && !x.f.IsGpu)
                .Select(x => r.FanPct.Select(p => p[x.i]).Where(v => !float.IsNaN(v)).DefaultIfEmpty(0).Average()).ToList();
            if (avgs.Count > 0 && avgs.Average() >= 60)
                F.Add(new() { Level = 0, Title = "Dá para deixar mais silencioso",
                    Detail = $"Tudo ficou abaixo de 70 °C com as ventoinhas em média a {avgs.Average():0}%. Uma curva mais suave (ou o perfil Silencioso) deve manter as temperaturas boas com menos barulho." });
        }

        if (F.Count == 0)
            F.Add(new() { Level = 0, Title = "Tudo certo nesta sessão", Detail = "Nenhuma temperatura passou dos limites e as ventoinhas funcionaram normalmente." });

        F.Sort((a, b) => b.Level.CompareTo(a.Level));
        return rep;
    }

    /// <summary>Texto da sessão para mandar para a IA (só números, nada pessoal).</summary>
    public static string AiContext(SessionReport r, AppConfig cfg, HardwareService hw)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Sessão: {r.Name} ({r.Exe}.exe), duração {r.Duration}, perfil de ventoinhas: {r.Profile}.");
        sb.AppendLine($"Placa-mãe: {hw.BoardName}. CPU: {hw.CpuTemp?.Hardware.Name}. GPU: {hw.GpuTemp?.Hardware.Name}.");
        sb.AppendLine("Temperaturas e ventoinhas (média / máximo):");
        foreach (var s in r.Stats) sb.AppendLine($"- {s.Label}: {s.Avg:0} / {s.Max:0} {s.Unit}");
        if (r.EnergyWh is float wh && r.AvgW is float avg)
            sb.AppendLine($"Consumo estimado do PC na tomada: média {avg:0} W, pico {r.PeakW ?? avg:0} W, total {EnergyMath.Kwh(wh)} (≈ {EnergyMath.Money(wh / 1000 * cfg.Energy.TariffKwh)}).");
        sb.AppendLine("Configuração atual das ventoinhas:");
        foreach (var f in hw.Fans.Where(f => f.Info.Visible))
        {
            var s = cfg.Settings(f.Id);
            sb.AppendLine($"- {f.Info.Name}: modo {s.Mode}, segue {string.Join(" + ", s.AllCurves().Select(c => c.TempSource))}, curva {string.Join(" ", s.Curve.Select(p => $"{p.Temp:0}°→{p.Percent:0}%"))}, suavizar {s.SmoothingSec:0} s, histerese {s.Hysteresis:0} °C" +
                          (f.Info.Calibration is { } c ? $", calibrada (máx {c.MaxRpm:0} RPM, para abaixo de {c.StopPercent:0}%)" : ""));
        }
        sb.AppendLine("O que a análise automática encontrou:");
        foreach (var f in r.Findings) sb.AppendLine($"- [{(f.Level == 2 ? "problema" : f.Level == 1 ? "atenção" : "ok")}] {f.Title}: {f.Detail}");
        return sb.ToString();
    }

    public const string AiSystem =
        "Você é um especialista em refrigeração de PCs gamer e ajuda um usuário brasileiro leigo. " +
        "Recebe o resumo de uma sessão de jogo gravada (temperaturas, ventoinhas e configuração) e responde em português do Brasil, " +
        "em texto simples sem Markdown, com no máximo 8 frases curtas: primeiro diz se está tudo bem ou não, depois dá de 2 a 4 ações concretas em ordem de impacto " +
        "(ajustes de curva com números, fluxo de ar, BIOS). Não invente sensores que não estão no resumo. Limites de referência: Ryzen até 95 °C é aceitável mas o ideal em jogo é abaixo de 80 °C; " +
        "GPU NVIDIA/AMD abaixo de 80 °C é bom; VRM abaixo de 90 °C; chipset B550 abaixo de 80 °C.";
}

// ------------------------------------ Controle ------------------------------------

/// <summary>Junta o vigia de processos e o gravador. Vive na thread da interface.</summary>
public sealed class SessionController : IDisposable
{
    readonly AppConfig _cfg;
    readonly HardwareService _hw;
    readonly GameWatcher _watcher;

    public SessionRecorder? Current { get; private set; }
    public event Action? StateChanged;
    public event Action<SessionReport>? Finished;
    /// <summary>Um jogo abriu ou fechou (thread da interface).</summary>
    public event Action? GameChanged;

    public SessionController(AppConfig cfg, HardwareService hw)
    {
        _cfg = cfg; _hw = hw;
        _watcher = new GameWatcher(cfg.Datalog);
        _watcher.Started += p =>
        {
            if (_cfg.Datalog.AutoRecord && Current == null) Begin(p.Name, p.Exe, p.Pid);
            try { GameChanged?.Invoke(); } catch { }
        };
        _watcher.Exited += pid =>
        {
            if (Current?.Pid == pid) Stop();
            try { GameChanged?.Invoke(); } catch { }
        };
    }

    public void PrefsChanged() => _watcher.Update(_cfg.Datalog);

    /// <summary>Tem um jogo aberto agora (o mesmo detector da gravação automática).</summary>
    public bool GameRunning => _watcher.Tracking;
    /// <summary>O jogo aberto agora (null = nenhum).</summary>
    public WatchedProcess? Game => _watcher.Current;

    readonly HashSet<string> _aiBusy = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, string> _aiErrors = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Um relatório mudou (a IA respondeu, ou foi apagado): a aba Sessões recarrega.</summary>
    public event Action<SessionReport>? ReportUpdated;
    public bool AiBusy(SessionReport r) => _aiBusy.Contains(r.Dir);
    /// <summary>Por que a última análise da IA desta sessão falhou (null = deu certo ou nunca pediu).</summary>
    public string? AiError(SessionReport r) => _aiErrors.GetValueOrDefault(r.Dir);

    /// <summary>Apaga a sessão (pedido do celular) e avisa a aba Sessões.</summary>
    public void Delete(SessionReport r)
    {
        SessionStore.Delete(r);
        _aiErrors.Remove(r.Dir);
        try { ReportUpdated?.Invoke(r); } catch { }
    }

    /// <summary>Pede a análise da IA para a sessão (PC ou celular). Chamar na thread da interface. Devolve o erro (ou null).</summary>
    public async Task<string?> AskAiAsync(SessionReport r)
    {
        var aiSet = AiSettings.From(_cfg);
        if (aiSet.Missing is string miss) return miss;
        if (!_aiBusy.Add(r.Dir)) return null;
        _aiErrors.Remove(r.Dir);
        try
        {
            string ctx = SessionAnalyzer.AiContext(r, _cfg, _hw);
            using var cts = new CancellationTokenSource(aiSet.Provider == AiProvider.Local ? TimeSpan.FromMinutes(8) : TimeSpan.FromMinutes(2));
            var text = await Task.Run(() => AiClient.AskTextAsync(aiSet, SessionAnalyzer.AiSystem, ctx, cts.Token));
            r.AiText = text;
            SessionStore.Save(r);
            SessionPdf.GenerateQuietly(r, PdfInfo.From(_cfg, _hw));   // o PDF ganha a análise da IA
            try { ReportUpdated?.Invoke(r); } catch { }
            return null;
        }
        catch (Exception ex)
        {
            AiClient.LogError(ex, aiSet);
            string err = AiClient.FriendlyError(ex, aiSet);
            _aiErrors[r.Dir] = err;
            return err;
        }
        finally { _aiBusy.Remove(r.Dir); }
    }

    public void StartManual() { if (Current == null) Begin("Gravação manual", "manual", null); }

    void Begin(string name, string exe, int? pid)
    {
        try { Current = new SessionRecorder(name, exe, pid, _hw, id => _cfg.SensorHidden(id) || _hw.FindTemp(id)?.IsLimit == true); }
        catch { Current = null; return; }
        _hw.ReadAllSensors = true;
        StateChanged?.Invoke();
    }

    public void OnSnapshot(HardwareSnapshot s, PowerReading? power = null) => Current?.Add(s, _cfg.ActiveProfile, power);

    /// <summary>Para a gravação, analisa e salva o relatório (e o PDF, em segundo plano). Sessões com menos de 1 minuto são descartadas.</summary>
    public SessionReport? Stop() => Stop(true);

    SessionReport? Stop(bool pdf)
    {
        var r = Current;
        if (r == null) return null;
        Current = null;
        r.Close();
        SessionReport? rep = null;
        if (r.Seconds < 60) { try { Directory.Delete(r.Dir, true); } catch { } }
        else
        {
            rep = SessionAnalyzer.Analyze(r, _cfg, _hw);
            SessionStore.Save(rep);
            SessionStore.Prune(_cfg.Datalog.Keep);
            if (pdf) SessionPdf.GenerateQuietly(rep, PdfInfo.From(_cfg, _hw));
        }
        StateChanged?.Invoke();
        if (rep != null) Finished?.Invoke(rep);
        return rep;
    }

    public void Dispose()
    {
        _watcher.Dispose();
        try { Stop(false); } catch { }   // saindo do programa: o PDF é gerado quando o usuário pedir
    }
}

// ------------------------------------ Página ------------------------------------

#if WINDOWS
/// <summary>Aba Sessões: opções de gravação automática e a lista de sessões com as recomendações.</summary>
public class SessionsPage : Panel
{
    readonly AppConfig _cfg;
    readonly HardwareService _hw;
    readonly SessionController _ctl;
    readonly Action _save;
    readonly FlowLayoutPanel _stack;
    readonly FlowLayoutPanel _list;
    readonly Pill _state = new() { Margin = new Padding(0, 4, 10, 0) };
    readonly NiceButton _recBtn = new("Gravar agora", NiceButton.Kind.Primary, Icon2.Play) { Margin = new Padding(0, 0, 8, 0) };
    readonly TextBox _apps = new();

    public SessionsPage(AppConfig cfg, HardwareService hw, SessionController ctl, Action save)
    {
        _cfg = cfg; _hw = hw; _ctl = ctl; _save = save;
        BackColor = Theme.Back;
        AutoScroll = true;
        Padding = new Padding(16, 14, 16, 18);

        _stack = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, BackColor = Theme.Back };
        Controls.Add(_stack);
        Resize += (_, _) => { Ui.CenterPadding(this); FitWidths(); };

        // ---- Opções ----
        var opt = new Card { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = new Padding(0, 0, 0, 14), Padding = new Padding(20, 14, 20, 14) };
        var of = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, BackColor = Theme.Surface };
        of.Controls.Add(new Label { Text = "DATALOG DOS JOGOS", AutoSize = true, Font = Ui.Hud(11.5f), ForeColor = Theme.Text, Margin = new Padding(0, 0, 0, 4) });
        of.Controls.Add(new Label
        {
            AutoSize = true, MaximumSize = new Size(740, 0), ForeColor = Theme.SubText, Margin = new Padding(0, 0, 0, 10),
            Text = "Quando um jogo abre, o programa grava todas as temperaturas, ventoinhas e o consumo (um arquivo .csv que abre no Excel). " +
                   "Quando o jogo fecha, ele analisa a sessão, diz se algo estava errado e o que fazer, e salva um relatório em PDF com os gráficos."
        });
        var auto = new CheckBox { Text = "Gravar sozinho quando um jogo abrir", Checked = cfg.Datalog.AutoRecord, AutoSize = true, ForeColor = Theme.Text, Margin = new Padding(0, 2, 0, 2) };
        var detect = new CheckBox { Text = "Reconhecer jogos da Steam, Epic, GOG, Xbox, EA, Ubisoft, Riot e Battle.net", Checked = cfg.Datalog.DetectGames, AutoSize = true, ForeColor = Theme.Text, Margin = new Padding(0, 2, 0, 8) };
        auto.CheckedChanged += (_, _) => { cfg.Datalog.AutoRecord = auto.Checked; Changed(); };
        detect.CheckedChanged += (_, _) => { cfg.Datalog.DetectGames = detect.Checked; Changed(); };
        of.Controls.Add(auto); of.Controls.Add(detect);

        var appsRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, BackColor = Theme.Surface, Margin = new Padding(0, 0, 0, 10) };
        appsRow.Controls.Add(new Label { Text = "Outros programas:", AutoSize = true, ForeColor = Theme.SubText, Margin = new Padding(0, 8, 8, 0) });
        _apps.Width = 360; _apps.Text = string.Join(", ", cfg.Datalog.Apps);
        _apps.PlaceholderText = "ex.: FortniteClient-Win64-Shipping, blender";
        _apps.BackColor = Theme.Surface2; _apps.ForeColor = Theme.Text; _apps.BorderStyle = BorderStyle.FixedSingle; _apps.Margin = new Padding(0, 5, 8, 0);
        var debounce = new System.Windows.Forms.Timer { Interval = 800 };
        debounce.Tick += (_, _) => { debounce.Stop(); cfg.Datalog.Apps = ParseApps(_apps.Text); Changed(); };
        _apps.TextChanged += (_, _) => { debounce.Stop(); debounce.Start(); };
        Disposed += (_, _) => debounce.Dispose();
        var pick = new NiceButton("Escolher programa aberto", NiceButton.Kind.Secondary, Icon2.Search);
        pick.Click += (_, _) => PickApp(pick);
        appsRow.Controls.Add(_apps); appsRow.Controls.Add(pick);
        of.Controls.Add(appsRow);

        var stateRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, BackColor = Theme.Surface };
        _recBtn.Click += (_, _) => { if (_ctl.Current == null) _ctl.StartManual(); else _ctl.Stop(); };
        var folder = new NiceButton("Abrir pasta", NiceButton.Kind.Ghost, Icon2.Copy);
        folder.Click += (_, _) => { Directory.CreateDirectory(SessionStore.Folder); OpenPath(SessionStore.Folder); };
        stateRow.Controls.AddRange(new Control[] { _state, _recBtn, folder });
        of.Controls.Add(stateRow);
        opt.Controls.Add(of);
        _stack.Controls.Add(opt);

        _list = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, BackColor = Theme.Back, Margin = new Padding(0) };
        _stack.Controls.Add(_list);

        _ctl.StateChanged += RefreshState;
        _ctl.Finished += _ => Reload();
        _ctl.ReportUpdated += _ => { if (!IsDisposed) Reload(); };
        Disposed += (_, _) => _ctl.StateChanged -= RefreshState;
        RefreshState();
        Reload();
    }

    void Changed() { _ctl.PrefsChanged(); _save(); }

    static List<string> ParseApps(string s) =>
        s.Split(new[] { ',', ';', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
         .Select(a => a.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? a[..^4] : a).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    void PickApp(Control anchor)
    {
        var menu = new ContextMenuStrip { BackColor = Theme.Surface, ForeColor = Theme.Text, ShowImageMargin = false };
        foreach (var (exe, title) in GameWatcher.OpenWindows())
        {
            string t = title.Length > 50 ? title[..50] + "…" : title;
            menu.Items.Add($"{exe}  ·  {t}", null, (_, _) =>
            {
                var list = ParseApps(_apps.Text);
                if (!list.Contains(exe, StringComparer.OrdinalIgnoreCase)) list.Add(exe);
                _apps.Text = string.Join(", ", list);
            });
        }
        if (menu.Items.Count == 0) menu.Items.Add("(nenhum programa com janela aberto)").Enabled = false;
        menu.Closed += (_, _) => BeginInvoke(menu.Dispose);
        menu.Show(anchor, new Point(0, anchor.Height));
    }

    static void OpenPath(string path)
    {
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); } catch { }
    }

    /// <summary>Atualiza o "Gravando · 12 min" (chamado a cada leitura enquanto a aba está aberta).</summary>
    public void RefreshState()
    {
        var c = _ctl.Current;
        string txt = c == null ? "Parado · esperando um jogo abrir" : $"Gravando: {c.Name} · {(int)(c.Seconds / 60)} min";
        if (c == null && !_cfg.Datalog.AutoRecord) txt = "Parado";
        if (_state.Text != txt) { _state.Text = txt; _state.Width = TextRenderer.MeasureText(txt, _state.Font).Width + 26; }
        _state.Color = c == null ? Theme.SubText : Theme.Danger;
        string bt = c == null ? "Gravar agora" : "Parar e analisar";
        if (_recBtn.Text != bt)
        {
            _recBtn.Text = bt;
            _recBtn.Glyph = c == null ? Icon2.Play : Icon2.Pause;
            _recBtn.Style = c == null ? NiceButton.Kind.Primary : NiceButton.Kind.Danger;
            _recBtn.Invalidate();
        }
    }

    public void Reload()
    {
        SuspendLayout();
        foreach (Control c in _list.Controls.Cast<Control>().ToList()) c.Dispose();
        _list.Controls.Clear();
        var reports = SessionStore.List(20);
        if (reports.Count == 0)
        {
            var empty = new Card { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = new Padding(0, 0, 0, 14), Padding = new Padding(20, 16, 20, 16) };
            empty.Controls.Add(new Label { AutoSize = true, ForeColor = Theme.SubText, BackColor = Theme.Surface, Text = "Nenhuma sessão gravada ainda. Abra um jogo (ou clique em \"Gravar agora\") e jogue por pelo menos 1 minuto." });
            _list.Controls.Add(empty);
        }
        foreach (var r in reports) _list.Controls.Add(BuildCard(r));
        FitWidths();
        ResumeLayout();
    }

    Card BuildCard(SessionReport r)
    {
        int worst = r.Findings.Count == 0 ? 0 : r.Findings.Max(f => f.Level);
        var card = new Card
        {
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = new Padding(0, 0, 0, 14), Padding = new Padding(22, 14, 20, 14),
            Stripe = worst == 2 ? Theme.Danger : worst == 1 ? Theme.Warn : Theme.Good
        };
        var f = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, BackColor = Theme.Surface };

        var head = new FlowLayoutPanel { AutoSize = true, WrapContents = false, BackColor = Theme.Surface, Margin = new Padding(0) };
        head.Controls.Add(new Label { Text = r.Name, AutoSize = true, Font = Ui.Hud(11.5f), ForeColor = Theme.Text, Margin = new Padding(0, 2, 10, 0) });
        var pill = new Pill
        {
            Text = worst == 2 ? "Problema encontrado" : worst == 1 ? $"{r.Problems} ponto(s) de atenção" : "Tudo certo",
            Color = worst == 2 ? Theme.Danger : worst == 1 ? Theme.Warn : Theme.Good, Margin = new Padding(0, 3, 0, 0)
        };
        pill.Width = TextRenderer.MeasureText(pill.Text, pill.Font).Width + 26;
        head.Controls.Add(pill);
        f.Controls.Add(head);
        f.Controls.Add(new Label { Text = $"{r.Start:dd/MM/yyyy HH:mm} · {r.Duration} · perfil {r.Profile}", AutoSize = true, ForeColor = Theme.SubText, Margin = new Padding(0, 2, 0, 8) });

        var stats = string.Join("     ", r.Stats.Select(s => $"{s.Label}: {s.Max:0} {s.Unit} máx (média {s.Avg:0})"));
        f.Controls.Add(new Label { Text = stats, AutoSize = true, MaximumSize = new Size(760, 0), ForeColor = Theme.Text, Margin = new Padding(0, 0, 0, 8) });
        if (r.EnergyWh is float ewh && ewh > 0)
            f.Controls.Add(new Label
            {
                Text = $"Energia: {EnergyMath.Kwh(ewh)} ≈ {EnergyMath.Money(ewh / 1000 * _cfg.Energy.TariffKwh)}" + (r.AvgW is float aw ? $" · média {aw:0} W" : "") + (r.PeakW is float pk ? $" · pico {pk:0} W" : "") + " (estimativa)",
                AutoSize = true, MaximumSize = new Size(760, 0), ForeColor = Theme.Teal, Margin = new Padding(0, 0, 0, 8)
            });

        foreach (var fd in r.Findings)
        {
            var c = fd.Level == 2 ? Theme.Danger : fd.Level == 1 ? Theme.Warn : Theme.Good;
            var row = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, BackColor = Theme.Surface, Margin = new Padding(0, 0, 0, 6) };
            row.Controls.Add(new Label { Text = "●  " + fd.Title, AutoSize = true, Font = Ui.Semi(9.5f), ForeColor = c, Margin = new Padding(0) });
            row.Controls.Add(new Label { Text = fd.Detail, AutoSize = true, MaximumSize = new Size(740, 0), ForeColor = Theme.SubText, Margin = new Padding(18, 2, 0, 0) });
            f.Controls.Add(row);
        }

        var ai = new Label { AutoSize = true, MaximumSize = new Size(740, 0), ForeColor = Theme.Text, Margin = new Padding(0, 4, 0, 6), Visible = r.AiText != null, Text = r.AiText != null ? "IA: " + r.AiText : "" };
        f.Controls.Add(ai);

        var btns = new FlowLayoutPanel { AutoSize = true, WrapContents = false, BackColor = Theme.Surface, Margin = new Padding(0, 4, 0, 0) };
        var pdf = new NiceButton("Relatório em PDF", NiceButton.Kind.Primary, Icon2.Chart) { Margin = new Padding(0, 0, 8, 0) };
        pdf.Click += async (_, _) =>
        {
            string path = SessionPdf.PathFor(r);
            pdf.Enabled = false; pdf.Text = "Gerando PDF…";
            try
            {
                if (!SessionPdf.IsFresh(r)) path = await SessionPdf.GenerateAsync(r, PdfInfo.From(_cfg, _hw));
                OpenPath(path);
            }
            catch (IOException) when (File.Exists(path))
            {
                MessageBox.Show(this, "O PDF desta sessão está aberto em outro programa, então abri a versão anterior. Feche o PDF e clique de novo para atualizar.", "Relatório em PDF", MessageBoxButtons.OK, MessageBoxIcon.Information);
                OpenPath(path);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "Não deu para gerar o PDF: " + ex.Message, "Relatório em PDF", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally { if (!pdf.IsDisposed) { pdf.Enabled = true; pdf.Text = "Relatório em PDF"; } }
        };
        var csv = new NiceButton("Abrir datalog (Excel)", NiceButton.Kind.Secondary, Icon2.Copy) { Margin = new Padding(0, 0, 8, 0) };
        csv.Click += (_, _) => OpenPath(r.CsvPath);
        var ask = new NiceButton(r.AiText == null ? "Analisar com a IA" : "Analisar de novo com a IA", NiceButton.Kind.Ghost, Icon2.Spark) { Margin = new Padding(0, 0, 8, 0) };
        ask.Click += async (_, _) =>
        {
            var aiSet = AiSettings.From(_cfg);
            if (aiSet.Missing is string miss)
            {
                MessageBox.Show(this, miss, "Assistente de IA", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            ask.Enabled = false; ai.Visible = true; ai.ForeColor = Theme.SubText; ai.Text = aiSet.Provider == AiProvider.Local ? "A IA local está analisando… (pode levar alguns minutos)" : "A IA está analisando… (10 a 30 segundos)";
            // Deu certo: a lista recarrega sozinha (ReportUpdated) já com o texto da IA
            var err = await _ctl.AskAiAsync(r);
            if (err != null && !ai.IsDisposed) { ai.ForeColor = Theme.Danger; ai.Text = err; }
            if (!ask.IsDisposed) ask.Enabled = true;
        };
        var del = new NiceButton("Apagar", NiceButton.Kind.Ghost, Icon2.Trash);
        del.Click += (_, _) =>
        {
            if (MessageBox.Show(this, $"Apagar a sessão \"{r.Name}\" de {r.Start:dd/MM HH:mm}?", "Apagar sessão", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            SessionStore.Delete(r);
            Reload();
        };
        btns.Controls.AddRange(new Control[] { pdf, csv, ask, del });
        f.Controls.Add(btns);

        card.Controls.Add(f);
        return card;
    }

    void FitWidths()
    {
        int w = Math.Max(700, ClientSize.Width - Padding.Horizontal - 4);
        foreach (Control c in _stack.Controls) if (c is Card) c.MinimumSize = new Size(w, 0);
        foreach (Control c in _list.Controls) c.MinimumSize = new Size(w, 0);
        Ui.WidenParagraphs(this, w - 48);
    }
}
#endif
