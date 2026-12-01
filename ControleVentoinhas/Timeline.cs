using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Timer = System.Threading.Timer;

namespace ControleVentoinhas;

// =====================================================================================
//  Linha do tempo de eventos (o "detetive" do PC): acompanha as leituras, o FPS do jogo,
//  o relógio do sistema e o registro de erros, e anota o que aconteceu de diferente:
//  quedas de FPS, engasgos, jogo parado, picos de temperatura, PC travado, desligamento
//  sem aviso, programa que parou de responder ou fechou com erro, driver de vídeo, etc.
//  Cada evento guarda os programas que mais usavam o PC e um trecho do gráfico.
//  Tudo roda na thread da interface (Windows) ou na do serviço (Linux), como as sessões;
//  as outras linhas (relógio, FPS, registro do sistema) só entregam recados para ela.
// =====================================================================================

/// <summary>Opções da linha do tempo (config.json).</summary>
public sealed class TimelinePrefs
{
    public bool Enabled { get; set; } = true;
    /// <summary>Windows: mede o FPS do jogo aberto para achar quedas, engasgos e a tela parada.</summary>
    public bool MeasureFps { get; set; } = true;
    /// <summary>"Temperatura alta" a partir de (°C). null = automático (limite de segurança − 10).</summary>
    public float? HotCpu { get; set; }
    public float? HotGpu { get; set; }
    /// <summary>Quantos dias guardar.</summary>
    public int KeepDays { get; set; } = 30;
}

/// <summary>Recado de uma das linhas de fundo (registro do sistema, relógio) para virar evento.</summary>
public sealed record TimelineNote(string Kind, int Level, string Title, string? Detail, DateTime At, float? Seconds = null, string? App = null);
/// <summary>Por que o PC desligou da última vez (null = desligou certinho).</summary>
public sealed record TimelineShutdown(string Title, string Detail);
/// <summary>Um processo: Key = identidade única (pid + hora de início), Cpu100ns = tempo de processador somado.</summary>
public readonly record struct TimelineProcInfo(long Key, int Pid, string Name, long Cpu100ns, long MemBytes);

public sealed class EventTimeline : IDisposable
{
    public const int TraceBeforeSec = 45, TraceAfterSec = 30;
    const int MaxEvents = 3000;

    readonly AppConfig _cfg;
    readonly HardwareService _hw;
    readonly SessionController _sessions;
    readonly FpsMonitor? _fps;
    readonly SynchronizationContext _ui;
    readonly TimelineStore _store = new();
    readonly TimelineProcs _procs = new();
    readonly List<TimelineEvent> _events = new();
    readonly HashSet<TimelineEvent> _dirty = new();
    readonly List<TimelineEvent> _pendingTrace = new();
    readonly Sample[] _ring = new Sample[1800];
    int _ringHead, _ringCount;
    long _lastId, _version;
    bool _disposed;
    readonly Timer _tick;
    readonly Thread _watchdog;
    volatile bool _running = true;
    DateTime _lastFlush = DateTime.Now, _lastAlive = DateTime.MinValue;
    HardwareSnapshot? _snap;
    PowerReading? _pw;

    /// <summary>Muda a cada evento novo ou alterado (o celular pede só o que mudou desde a versão que tem).</summary>
    public long Version => _version;
    /// <summary>Muda quando a lista é apagada ou o programa reabre: o celular recarrega tudo.</summary>
    public string Epoch { get; private set; } = Guid.NewGuid().ToString("N")[..8];
    /// <summary>Eventos em ordem de hora (o mais antigo primeiro).</summary>
    public IReadOnlyList<TimelineEvent> Events => _events;
    /// <summary>Um evento entrou ou mudou (thread da interface).</summary>
    public event Action<TimelineEvent>? Changed;
    /// <summary>A lista foi apagada.</summary>
    public event Action? Cleared;

    /// <summary>Por que não há FPS (null = medindo ou sem jogo aberto).</summary>
    public string? FpsProblem => !TimelineOs.FpsSupported ? "O FPS dos jogos só é medido no Windows."
        : !_cfg.Timeline.MeasureFps ? "Medição de FPS desligada."
        : _fps?.Error;
    public bool FpsSupported => TimelineOs.FpsSupported && _fps != null;

    public EventTimeline(AppConfig cfg, HardwareService hw, SessionController sessions, FpsMonitor? fps)
    {
        _cfg = cfg; _hw = hw; _sessions = sessions; _fps = fps;
#if WINDOWS
        _ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
#else
        _ui = SynchronizationContext.Current ?? throw new InvalidOperationException("Crie a linha do tempo na thread do serviço.");
#endif
        foreach (var e in _store.Load(Math.Clamp(cfg.Timeline.KeepDays, 1, 365), MaxEvents))
        {
            _events.Add(e);
            _lastId = Math.Max(_lastId, e.Id);
            _version = Math.Max(_version, e.Rev);
            // Ficou "acontecendo" quando o programa fechou: termina na última hora conhecida
            if (e.Open) { e.Open = false; _dirty.Add(e); }
        }

        _hw.SafetyTriggered += () => Post(OnSafety);
        _hw.SensorAlert += (id, t) => Post(() => OnSensorAlert(id, t));
        _hw.FanStopped += f => Post(() => OnFanStopped(f));
        _sessions.GameChanged += OnGameChanged;

        // Desligamento sem aviso da última vez e "PC ligado"
        var alive = _store.ReadAlive();
        _store.WriteAlive(AliveNow(clean: false));
        _ = Task.Run(() => CheckBoot(alive));

        TimelineOs.StartLog(n => Post(() => OnNote(n)));
        _tick = new Timer(_ => Post(OnTick), null, 1000, 500);
        _watchdog = new Thread(Watchdog) { IsBackground = true, Name = "Linha do tempo (relógio)", Priority = ThreadPriority.Highest };
        _watchdog.Start();
        OnGameChanged();
    }

    void Post(Action a)
    {
        if (_disposed) return;
        try { _ui.Post(_ => { if (!_disposed) try { a(); } catch (Exception ex) { Debug.WriteLine("[linha do tempo] " + ex); } }, null); } catch { }
    }

    bool On => _cfg.Timeline.Enabled;

    // ================= Leituras =================

    record struct Sample(DateTime T, float Cpu, float Gpu, float Fps, float CpuLoad, float GpuLoad);

    static float F(float? v) => v is float f && float.IsFinite(f) ? f : float.NaN;
    static float? N(float v, int digits = 1) => float.IsFinite(v) ? MathF.Round(v, digits) : null;

    /// <summary>Chamado a cada leitura do hardware (thread da interface), como as sessões.</summary>
    public void OnSnapshot(HardwareSnapshot snap, PowerReading? pw)
    {
        if (_disposed) return;
        _snap = snap; _pw = pw;
        var now = DateTime.Now;
        _ring[_ringHead] = new Sample(snap.Time, F(snap.Cpu), F(snap.Gpu), _fpsNow, F(snap.CpuLoad), F(snap.GpuLoad));
        _ringHead = (_ringHead + 1) % _ring.Length;
        _ringCount = Math.Min(_ringCount + 1, _ring.Length);

        if (On)
        {
            CheckProfile(snap);
            float safety = _cfg.SafetyTemp;
            CheckTemp(_cpuWatch, snap.Cpu, _cfg.Timeline.HotCpu ?? safety - 10, safety, now);
            CheckTemp(_gpuWatch, snap.Gpu, _cfg.Timeline.HotGpu ?? safety - 10, safety, now);
            if (_safetyEv is { Open: true } sv && !snap.SafetyActive) Close(sv, now);
        }
        FinishTraces(now, force: false);
        if ((now - _lastFlush).TotalSeconds >= 5) FlushDirty();
        if ((now - _lastAlive).TotalSeconds >= 30) { _lastAlive = now; _store.WriteAlive(AliveNow(clean: false)); }
    }

    /// <summary>Leituras daquele instante (as mais perto da hora pedida, do anel de leituras).</summary>
    TimelineState StateAt(DateTime at)
    {
        var s = _snap;
        var st = new TimelineState { Profile = _cfg.ActiveProfile, Ram = N(F(SystemInfo.RamLoad()), 0) };
        if (FindSample(at) is Sample x)
        {
            st.Cpu = N(x.Cpu); st.Gpu = N(x.Gpu); st.CpuLoad = N(x.CpuLoad, 0); st.GpuLoad = N(x.GpuLoad, 0); st.Fps = N(x.Fps, 0);
        }
        else if (s != null)
        {
            st.Cpu = N(F(s.Cpu)); st.Gpu = N(F(s.Gpu)); st.CpuLoad = N(F(s.CpuLoad), 0); st.GpuLoad = N(F(s.GpuLoad), 0);
        }
        if (_pw is PowerReading pw) st.Watts = N(pw.Wall, 0);
        return st;
    }

    Sample? FindSample(DateTime at)
    {
        Sample? best = null; double bestD = 4;   // até 4 s de distância
        for (int i = 0; i < _ringCount; i++)
        {
            var x = _ring[(_ringHead - 1 - i + _ring.Length * 2) % _ring.Length];
            double d = Math.Abs((x.T - at).TotalSeconds);
            if (d < bestD) { bestD = d; best = x; }
            if (x.T < at.AddSeconds(-5)) break;
        }
        return best;
    }

    // ================= Criar, juntar e guardar =================

    TimelineEvent New(string kind, int level, string title, string? detail, DateTime at, bool open = false, float? seconds = null, string? app = null, bool trace = true)
    {
        var e = new TimelineEvent
        {
            Id = ++_lastId, At = at, Kind = kind, Level = level, Title = title, Detail = detail, Open = open, Seconds = seconds,
            Game = _game?.Name, App = app ?? ForegroundName(), State = StateAt(at),
        };
        var top = _procs.Top;
        if (top.Length > 0) e.Procs = top.Select(p => new TimelineProc { Name = p.Name, Cpu = p.Cpu, Mem = p.Mem, Count = p.Count }).ToList();
        if (TimelineOs.WindowApps() is { Count: > 0 } wins) e.Windows = wins;
        // O trecho do gráfico fica pronto 30 s depois (só se o evento é de agora; antigo não tem leituras)
        if (trace && (DateTime.Now - at).TotalSeconds < TraceBeforeSec) _pendingTrace.Add(e);
        int idx = _events.Count;
        while (idx > 0 && _events[idx - 1].At > at) idx--;
        _events.Insert(idx, e);
        Trim();
        Touch(e, persistNow: true);
        return e;
    }

    string? ForegroundName()
    {
        if (TimelineOs.ForegroundPid() is not int pid) return null;
        return TimelineOs.NameOf(pid);
    }

    /// <summary>Evento igual e recente (para juntar em vez de criar outro).</summary>
    TimelineEvent? Recent(string kind, double withinSec, Func<TimelineEvent, bool>? match = null)
    {
        var now = DateTime.Now;
        for (int i = _events.Count - 1; i >= 0 && i >= _events.Count - 60; i--)
        {
            var e = _events[i];
            if (e.Kind != kind || (match != null && !match(e))) continue;
            if (e.Open || (now - e.End).TotalSeconds <= withinSec) return e;
        }
        return null;
    }

    void Touch(TimelineEvent e, bool persistNow = false)
    {
        e.Rev = ++_version;
        if (persistNow) { _store.Append(e); _dirty.Remove(e); }
        else _dirty.Add(e);
        try { Changed?.Invoke(e); } catch { }
    }

    void Close(TimelineEvent e, DateTime now)
    {
        e.Open = false;
        e.Seconds = (float)Math.Max(0, (now - e.At).TotalSeconds);
        Touch(e, persistNow: true);
    }

    void FlushDirty()
    {
        _lastFlush = DateTime.Now;
        if (_dirty.Count == 0) return;
        foreach (var e in _dirty) _store.Append(e);
        _dirty.Clear();
    }

    void Trim()
    {
        var limit = DateTime.Now.AddDays(-Math.Clamp(_cfg.Timeline.KeepDays, 1, 365));
        int drop = 0;
        while (drop < _events.Count && (_events[drop].At < limit || _events.Count - drop > MaxEvents)) drop++;
        if (drop > 0) _events.RemoveRange(0, drop);
    }

    /// <summary>Apaga tudo (botão "Limpar" no PC ou no celular).</summary>
    public void Clear()
    {
        _events.Clear();
        _dirty.Clear();
        _pendingTrace.Clear();
        _cpuWatch.Ev = _gpuWatch.Ev = null;
        _drop = null; _stutter = null; _freezeEv = null; _hangEv = null; _safetyEv = null;
        Epoch = Guid.NewGuid().ToString("N")[..8];
        _version++;
        _store.Rewrite(Array.Empty<TimelineEvent>());
        try { Cleared?.Invoke(); } catch { }
    }

    /// <summary>Opções mudaram (config já alterada): guarda e aplica o FPS.</summary>
    public void PrefsChanged()
    {
        UpdateFps();
        Trim();
    }

    // ================= Trecho do gráfico (45 s antes, 30 s depois) =================

    void FinishTraces(DateTime now, bool force)
    {
        for (int i = _pendingTrace.Count - 1; i >= 0; i--)
        {
            var e = _pendingTrace[i];
            if (!force && (now - e.At).TotalSeconds < TraceAfterSec + 1) continue;
            _pendingTrace.RemoveAt(i);
            e.Trace = BuildTrace(e);
            if (e.Trace != null) Touch(e, persistNow: true);
        }
    }

    TimelineTrace? BuildTrace(TimelineEvent e)
    {
        int step = Math.Max(1000, _cfg.IntervalMs);
        var from = e.At.AddSeconds(-TraceBeforeSec);
        int n = (TraceBeforeSec + TraceAfterSec) * 1000 / step + 1;
        var cpu = new float?[n]; var gpu = new float?[n]; var fps = new float?[n];
        var sum = new double[n * 3]; var cnt = new int[n * 3];
        bool any = false, anyFps = false;
        for (int i = 0; i < _ringCount; i++)
        {
            var x = _ring[(_ringHead - 1 - i + _ring.Length * 2) % _ring.Length];
            if (x.T < from.AddMilliseconds(-step)) break;
            int b = (int)Math.Round((x.T - from).TotalMilliseconds / step);
            if (b < 0 || b >= n) continue;
            if (float.IsFinite(x.Cpu)) { sum[b * 3] += x.Cpu; cnt[b * 3]++; any = true; }
            if (float.IsFinite(x.Gpu)) { sum[b * 3 + 1] += x.Gpu; cnt[b * 3 + 1]++; any = true; }
            if (float.IsFinite(x.Fps)) { sum[b * 3 + 2] += x.Fps; cnt[b * 3 + 2]++; anyFps = true; }
        }
        if (!any) return null;
        for (int b = 0; b < n; b++)
        {
            cpu[b] = cnt[b * 3] > 0 ? MathF.Round((float)(sum[b * 3] / cnt[b * 3]), 1) : null;
            gpu[b] = cnt[b * 3 + 1] > 0 ? MathF.Round((float)(sum[b * 3 + 1] / cnt[b * 3 + 1]), 1) : null;
            fps[b] = cnt[b * 3 + 2] > 0 ? MathF.Round((float)(sum[b * 3 + 2] / cnt[b * 3 + 2]), 0) : null;
        }
        int at = TraceBeforeSec * 1000 / step;
        int? end = e.Seconds is float s && s * 1000 >= step ? Math.Min(n - 1, at + (int)Math.Round(s * 1000 / step)) : null;
        return new TimelineTrace { StepMs = step, At = at, End = end, Cpu = cpu, Gpu = gpu, Fps = anyFps ? fps : null };
    }

    // ================= Temperatura =================

    sealed class TempWatch(string who)
    {
        public readonly string Who = who;
        public bool High;
        public float Peak;
        public TimelineEvent? Ev;
        public DateTime LastRise = DateTime.MinValue;
    }

    readonly TempWatch _cpuWatch = new("Processador"), _gpuWatch = new("Placa de vídeo");

    void CheckTemp(TempWatch w, float? temp, float hot, float safety, DateTime now)
    {
        if (temp is not float t || !float.IsFinite(t) || t <= 0) return;
        if (!w.High && t >= hot)
        {
            w.High = true; w.Peak = t;
            var prev = w.Ev;
            if (prev != null && !prev.Open && (now - prev.End).TotalSeconds < 90 && _events.Contains(prev))
            {
                prev.Open = true; prev.Seconds = null; prev.Count++;
                Touch(prev);
            }
            else
                w.Ev = New(TimelineKinds.TempHigh, t >= safety ? 2 : 1, $"{w.Who} quente: {t:0} °C",
                    $"Passou de {hot:0} °C, o limite de \"temperatura alta\" da linha do tempo.", now, open: true);
            return;
        }
        if (w.High && w.Ev is { } ev)
        {
            if (t > w.Peak + 0.5f)
            {
                w.Peak = t;
                ev.Title = $"{w.Who} quente: {t:0} °C";
                if (t >= safety) ev.Level = 2;
                Touch(ev);
            }
            if (t < hot - 4)
            {
                w.High = false;
                ev.Detail = $"Ficou acima de {hot:0} °C por {TimelineText.Dur((now - ev.At).TotalSeconds)} e chegou a {w.Peak:0} °C.";
                Close(ev, now);
            }
            return;
        }
        // Subida rápida: muito calor de repente (um programa começou a pesar)
        if ((now - w.LastRise).TotalMinutes < 5) return;
        bool cpu = w.Who == "Processador";
        int window = cpu ? 6 : 12;
        float delta = cpu ? 20 : 15;
        float min = t; DateTime minAt = now;
        for (int i = 0; i < _ringCount; i++)
        {
            var x = _ring[(_ringHead - 1 - i + _ring.Length * 2) % _ring.Length];
            if ((now - x.T).TotalSeconds > window) break;
            float v = cpu ? x.Cpu : x.Gpu;
            if (float.IsFinite(v) && v < min) { min = v; minAt = x.T; }
        }
        if (t - min >= delta && t >= 60)
        {
            w.LastRise = now;
            New(TimelineKinds.TempRise, t >= hot - 5 ? 1 : 0, $"{w.Who} subiu rápido: {min:0} → {t:0} °C",
                $"Esquentou {t - min:0} °C em {Math.Max(1, (now - minAt).TotalSeconds):0} s. Veja quem estava pesando na lista de programas.", minAt);
        }
    }

    TimelineEvent? _safetyEv;

    void OnSafety()
    {
        if (!On) return;
        var s = _snap;
        float cpu = F(s?.Cpu), gpu = F(s?.Gpu);
        string who = !float.IsFinite(gpu) || cpu >= gpu ? "CPU" : "GPU";
        float t = who == "CPU" ? cpu : gpu;
        who = who == "CPU" ? "o processador" : "a placa de vídeo";
        _safetyEv = New(TimelineKinds.Safety, 2, "Modo de segurança: ventoinhas em 100%",
            $"{char.ToUpper(who[0])}{who[1..]} chegou a {t:0} °C (limite de segurança {_cfg.SafetyTemp:0} °C).", DateTime.Now, open: true);
    }

    void OnSensorAlert(string id, float t)
    {
        if (!On) return;
        string label = _hw.TempLabel(id).TrimStart('★', ' ');
        float? lim = _cfg.Sensors.TryGetValue(id, out var p) ? p.AlertTemp : null;
        if (Recent(TimelineKinds.SensorAlert, 600, e => e.Detail?.Contains(label) == true) is { } r)
        {
            r.Count++;
            r.Title = $"{Short(label)} chegou a {t:0} °C";
            Touch(r);
            return;
        }
        New(TimelineKinds.SensorAlert, 2, $"{Short(label)} chegou a {t:0} °C",
            $"{label} passou do aviso que você marcou" + (lim is float l ? $" ({l:0} °C)." : "."), DateTime.Now);
    }

    static string Short(string s) => s.Length > 40 ? s[..40] + "…" : s;

    void OnFanStopped(FanChannel f)
    {
        if (!On) return;
        New(TimelineKinds.FanStop, 2, $"Ventoinha parada: {f.Info.Name}", "Deveria estar girando, mas marcou 0 RPM por 6 segundos.", DateTime.Now);
    }

    /// <summary>
    /// Comando que veio de fora (celular, relógio ou a janela do Linux): desligar, overclock, fechar programa, pareamento.
    /// Fica registrado com o nome do aparelho que mandou. Chamar na thread da interface.
    /// </summary>
    public void RemoteCommand(string title, string? detail, int level = 1)
    {
        if (!On) return;
        New(TimelineKinds.Remote, Math.Clamp(level, 0, 2), title, detail, DateTime.Now, trace: false);
    }

    string? _profile;

    void CheckProfile(HardwareSnapshot s)
    {
        string p = s.ActiveProfile;
        if (_profile != null && p != _profile)
            New(TimelineKinds.Profile, 0, $"Perfil: {_profile} → {p}", null, DateTime.Now, trace: false);
        _profile = p;
    }

    // ================= Jogo e FPS =================

    WatchedProcess? _game;
    DateTime _gameAt;
    bool _fpsOn;
    int _gameDrops, _gameStutters, _gameFreezes;
    double _fpsSum; int _fpsN;

    void OnGameChanged()
    {
        if (_disposed) return;
        var g = _sessions.Game;
        if (g?.Pid == _game?.Pid) return;
        var now = DateTime.Now;
        if (_game != null)
        {
            var old = _game;
            EndFpsTracking(now);
            if (On)
            {
                var parts = new List<string> { $"Jogou {TimelineText.Dur((now - _gameAt).TotalSeconds)}." };
                if (_fpsN > 10) parts.Add($"FPS médio {_fpsSum / _fpsN:0}.");
                if (_gameDrops + _gameStutters + _gameFreezes > 0)
                    parts.Add($"{Plural(_gameDrops, "queda de FPS", "quedas de FPS")}, {Plural(_gameStutters, "engasgo", "engasgos")}, {Plural(_gameFreezes, "parada", "paradas")}.");
                else if (_fpsN > 10) parts.Add("Nenhuma queda de FPS nem engasgo.");
                var e = New(TimelineKinds.GameEnd, 0, $"Jogo fechado: {old.Name}", string.Join(" ", parts), now, trace: false);
                e.Game = old.Name;
                e.Seconds = (float)(now - _gameAt).TotalSeconds;
                Touch(e, persistNow: true);
            }
        }
        _game = g;
        _gameAt = now;
        _gameDrops = _gameStutters = _gameFreezes = 0; _fpsSum = 0; _fpsN = 0;
        _baseline.Clear();
        if (g != null && On)
            New(TimelineKinds.GameStart, 0, $"Jogo aberto: {g.Name}", null, now, trace: false).Game = g.Name;
        UpdateFps();
    }

    static string Plural(int n, string one, string many) => n == 1 ? $"1 {one}" : $"{n} {many}";

    void UpdateFps()
    {
        bool want = _game != null && On && _cfg.Timeline.MeasureFps && _fps != null && TimelineOs.FpsSupported;
        if (want == _fpsOn) return;
        _fpsOn = want;
        if (want) { _fps!.Acquire(); _lastTake = Environment.TickCount64; _fps.Take(_game!.Pid); }
        else { _fps?.Release(); _fpsNow = float.NaN; }
    }

    // Estado do detector de FPS (só a thread da interface mexe)
    readonly List<float> _baseline = new();
    float _fpsNow = float.NaN;
    long _lastTake;
    int _lowTicks, _okTicks;
    TimelineEvent? _drop, _stutter, _freezeEv;
    float _dropBase, _dropMin;
    DateTime _stutterLast;
    float _stutterWorst;

    float Baseline()
    {
        if (_baseline.Count < 8) return float.NaN;
        var a = _baseline.ToArray();
        Array.Sort(a);
        return a[a.Length / 2];
    }

    void EndFpsTracking(DateTime now)
    {
        if (_drop is { Open: true } d) EndDrop(d, now);
        if (_freezeEv is { Open: true } f)
        {
            f.Title = $"{_game?.Name ?? "O jogo"} parou e foi fechado";
            f.Detail = "A tela do jogo ficou parada até ele fechar.";
            Close(f, now);
        }
        _freezeEv = null;
        if (_fpsOn) { _fps?.Release(); _fpsOn = false; }
        _fpsNow = float.NaN;
    }

    /// <summary>A cada meio segundo: FPS do jogo e programa que parou de responder.</summary>
    void OnTick()
    {
        if (!On) return;
        CheckHang();
        if (!_fpsOn || _game is not { } game || _fps == null) return;
        long tick = Environment.TickCount64;
        double span = Math.Max(1, tick - _lastTake);
        _lastTake = tick;
        if (_fps.Take(game.Pid) is not FpsMonitor.FrameTake take) { _fpsNow = float.NaN; return; }
        var now = DateTime.Now;
        bool focus = TimelineOs.ForegroundPid() is int fg && (fg == game.Pid || TimelineOs.SameApp(fg, game));
        if (!focus)
        {
            // Jogo minimizado ou outra janela na frente: o FPS cai de propósito, não conta
            _lowTicks = _okTicks = 0;
            if (_drop is { Open: true } d) EndDrop(d, now);
            if (_freezeEv is { Open: true } fz) { _freezeEv = null; _events.Remove(fz); Touch(fz); }
            _fpsNow = float.NaN;
            return;
        }
        float fps = (float)(take.Frames * 1000 / span);
        _fpsNow = take.Frames == 0 && take.SinceLastMs > 1500 ? 0 : fps;
        if (take.Frames > 0 && fps > 1) { _fpsSum += fps; _fpsN++; }
        float b = Baseline();

        // Tela parada: nenhum quadro novo por mais de 1 s (o jogo travou, ou uma tela de carregamento)
        if (take.SinceLastMs >= 2500 && take.SinceLastMs < 600_000 && _freezeEv == null)
        {
            _freezeEv = New(TimelineKinds.GameFreeze, 2, $"{game.Name} parou de desenhar a tela",
                "Nenhum quadro novo. Se era uma tela de carregamento, pode ser normal.", now.AddMilliseconds(-take.SinceLastMs), open: true);
            _gameFreezes++;
            return;
        }
        if (_freezeEv is { } open && take.Frames > 0)
        {
            // Voltou: a duração é o maior intervalo entre dois quadros
            float sec = (float)Math.Max(take.MaxGapMs, (now - open.At).TotalMilliseconds - span) / 1000f;
            open.Title = $"Jogo parou por {TimelineText.Dur(sec)}";
            open.Detail = "Nenhum quadro novo nesse tempo. Se era uma tela de carregamento, pode ser normal.";
            open.Level = sec >= 3 ? 2 : 1;
            open.Open = false; open.Seconds = sec;
            Touch(open, persistNow: true);
            _freezeEv = null;
            return;
        }
        if (_freezeEv != null) return;
        if (take.MaxGapMs >= 1000)
        {
            float sec = (float)(take.MaxGapMs / 1000);
            var at = now.AddMilliseconds(-take.SinceLastMs - take.MaxGapMs);
            if (Recent(TimelineKinds.GameFreeze, 30) is { } r && !r.Open)
            {
                r.Count++; r.Title = $"Jogo parou {r.Count} vezes (a maior por {TimelineText.Dur(Math.Max(sec, r.Seconds ?? 0))})";
                r.Seconds = Math.Max(sec, r.Seconds ?? 0);
                Touch(r);
            }
            else New(TimelineKinds.GameFreeze, sec >= 3 ? 2 : 1, $"Jogo parou por {TimelineText.Dur(sec)}",
                "Nenhum quadro novo nesse tempo. Se era uma tela de carregamento, pode ser normal.", at, seconds: sec);
            _gameFreezes++;
            return;
        }

        // Engasgo: um quadro que demorou muito mais que os outros
        float limit = float.IsFinite(b) && b > 0 ? Math.Max(120, 4000 / b) : 200;
        if (take.MaxGapMs >= limit)
        {
            float ms = (float)take.MaxGapMs;
            if (_stutter != null && (now - _stutterLast).TotalSeconds < 20 && _events.Contains(_stutter))
            {
                _stutter.Count++;
                _stutterWorst = Math.Max(_stutterWorst, ms);
                _stutter.Seconds = (float)(now - _stutter.At).TotalSeconds;
                _stutter.Title = $"{_stutter.Count} engasgos em {TimelineText.Dur(_stutter.Seconds.Value)} (pior {_stutterWorst:0} ms)";
                _stutter.Level = _stutter.Count >= 3 || _stutterWorst >= 400 ? 1 : 0;
                Touch(_stutter);
            }
            else
            {
                _stutterWorst = ms;
                _stutter = New(TimelineKinds.Stutter, ms >= 400 ? 1 : 0, $"Engasgo de {ms:0} ms",
                    float.IsFinite(b) ? $"Um quadro demorou {ms:0} ms; o normal neste jogo era {1000 / b:0} ms ({b:0} FPS)." : $"Um quadro demorou {ms:0} ms.",
                    now.AddMilliseconds(-take.SinceLastMs - ms));
            }
            _stutterLast = now;
            _gameStutters++;
        }

        // Queda de FPS: bem abaixo do normal do jogo por pelo menos 1 s
        if (_drop is not { Open: true })
        {
            bool low = take.Frames > 0 && float.IsFinite(b) && b >= 30 && fps < b * 0.6f && b - fps >= 15;
            if (low && ++_lowTicks >= 2) StartDrop(b, fps, now);
            else if (!low) { _lowTicks = 0; Learn(fps); }
        }
        else
        {
            var d = _drop;
            if (fps < _dropMin) { _dropMin = fps; d.Title = $"Queda de FPS: {_dropBase:0} → {_dropMin:0}"; Touch(d); }
            if (fps >= _dropBase * 0.85f) { if (++_okTicks >= 2) EndDrop(d, now); }
            else _okTicks = 0;
            if ((now - d.At).TotalSeconds > 60) { EndDrop(d, now); _baseline.Clear(); }   // virou o novo normal (cena mais pesada)
        }
    }

    void Learn(float fps)
    {
        if (fps <= 0) return;
        _baseline.Add(fps);
        if (_baseline.Count > 30) _baseline.RemoveAt(0);
    }

    void StartDrop(float b, float fps, DateTime now)
    {
        _okTicks = 0;
        _dropBase = b; _dropMin = fps;
        var at = now.AddSeconds(-1);
        if (Recent(TimelineKinds.FpsDrop, 10) is { Open: false } prev && _game?.Name == prev.Game)
        {
            prev.Open = true; prev.Count++; prev.Seconds = null;
            _dropBase = Math.Max(b, ParseBase(prev) ?? b);
            _dropMin = Math.Min(fps, ParseMin(prev) ?? fps);
            prev.Title = $"Queda de FPS: {_dropBase:0} → {_dropMin:0}";
            _drop = prev;
            Touch(prev);
        }
        else
        {
            _drop = New(TimelineKinds.FpsDrop, 1, $"Queda de FPS: {b:0} → {fps:0}", null, at, open: true);
            _gameDrops++;
        }
    }

    float? _lastDropBase, _lastDropMin;
    float? ParseBase(TimelineEvent e) => e == _drop ? _dropBase : _lastDropBase;
    float? ParseMin(TimelineEvent e) => e == _drop ? _dropMin : _lastDropMin;

    void EndDrop(TimelineEvent d, DateTime now)
    {
        _lastDropBase = _dropBase; _lastDropMin = _dropMin;
        float sec = (float)Math.Max(0.5, (now - d.At).TotalSeconds - (_okTicks >= 2 ? 1 : 0));
        d.Detail = $"O FPS caiu de {_dropBase:0} para {_dropMin:0}" + (d.Count > 1 ? $" ({d.Count} quedas seguidas)." : ".")
            + " Veja na lista quem estava pesando no processador.";
        d.Open = false;
        d.Seconds = sec;
        if (_dropMin <= 0.5f) d.Level = 2;
        Touch(d, persistNow: true);
        _lowTicks = _okTicks = 0;
    }

    // ================= Programa que não responde (Windows) =================

    int? _hangPid;
    DateTime _hangSince;
    TimelineEvent? _hangEv;

    void CheckHang()
    {
        var h = TimelineOs.HungForeground();
        var now = DateTime.Now;
        if (h is (int pid, string name))
        {
            if (_hangPid != pid) { _hangPid = pid; _hangSince = now; _hangEv = null; return; }
            if (_hangEv == null && (now - _hangSince).TotalSeconds >= 5)
            {
                bool game = _game?.Pid == pid;
                _hangEv = New(TimelineKinds.Hang, game ? 2 : 1, $"{name} parou de responder", "A janela ficou congelada (\"Não está respondendo\").", _hangSince, open: true, app: name);
            }
            return;
        }
        if (_hangEv is { Open: true } ev)
        {
            ev.Detail = $"A janela ficou congelada por {TimelineText.Dur((now - ev.At).TotalSeconds)} e depois voltou (ou foi fechada).";
            Close(ev, now);
        }
        _hangPid = null; _hangEv = null;
    }

    // ================= PC travado e PC dormindo (linha própria) =================

    void Watchdog()
    {
        var (awake0, wall0) = TimelineOs.Clocks();
        while (_running)
        {
            Thread.Sleep(250);
            var (awake, wall) = TimelineOs.Clocks();
            long awakeGap = awake - awake0, wallGap = wall - wall0;
            awake0 = awake; wall0 = wall;
            if (wallGap - awakeGap >= 10_000)
            {
                long slept = wallGap - awakeGap;
                var at = DateTime.Now.AddMilliseconds(-slept);
                Post(() => { if (On) New(TimelineKinds.Sleep, 0, "PC dormiu", $"Ficou suspenso por {TimelineText.Dur(slept / 1000.0)}.", at, seconds: slept / 1000f, trace: false); });
            }
            else if (awakeGap >= 1500)
            {
                long gap = awakeGap - 250;
                var at = DateTime.Now.AddMilliseconds(-awakeGap);
                Post(() => OnPcFreeze(at, gap / 1000f));
            }
        }
    }

    void OnPcFreeze(DateTime at, float sec)
    {
        if (!On) return;
        if (Recent(TimelineKinds.PcFreeze, 60) is { } r && !r.Open)
        {
            r.Count++;
            r.Seconds = Math.Max(sec, r.Seconds ?? 0);
            r.Title = $"O PC travou {r.Count} vezes (a maior por {TimelineText.Dur(r.Seconds.Value)})";
            if (sec >= 3) r.Level = 2;
            Touch(r);
            return;
        }
        New(TimelineKinds.PcFreeze, sec >= 3 ? 2 : 1, $"O PC travou por {TimelineText.Dur(sec)}",
            "Nada rodou nesse tempo, nem a leitura dos sensores (a tela e o som costumam congelar junto).", at, seconds: sec);
    }

    // ================= Registro do sistema (Windows: Visualizador de Eventos; Linux: kernel) =================

    void OnNote(TimelineNote n)
    {
        if (!On) return;
        bool game = n.App != null && SameGame(n.App);
        int level = game ? Math.Max(n.Level, 2) : n.Level;
        if (Recent(n.Kind, 120, e => e.Title == n.Title) is { } r)
        {
            r.Count++;
            Touch(r);
            return;
        }
        New(n.Kind, level, n.Title, n.Detail, n.At, seconds: n.Seconds, app: n.App, trace: true);
    }

    bool SameGame(string app)
    {
        if (_game == null) return false;
        string a = Path.GetFileNameWithoutExtension(app);
        return a.Equals(_game.Exe, StringComparison.OrdinalIgnoreCase) || a.Equals(_game.Name, StringComparison.OrdinalIgnoreCase);
    }

    // ================= Desligou sem avisar / PC ligado =================

    sealed class Alive
    {
        public DateTime At { get; set; }
        public DateTime? Boot { get; set; }
        public bool Clean { get; set; }
        public string? Game { get; set; }
        public string? App { get; set; }
        public List<TimelineProc>? Procs { get; set; }
        public List<string>? Windows { get; set; }
        public TimelineState? State { get; set; }
    }

    Alive AliveNow(bool clean) => new()
    {
        At = DateTime.UtcNow, Boot = TimelineOs.BootTime()?.ToUniversalTime(), Clean = clean, Game = _game?.Name,
        App = clean ? null : ForegroundName(),
        Procs = _procs.Top.Take(6).Select(p => new TimelineProc { Name = p.Name, Cpu = p.Cpu, Mem = p.Mem, Count = p.Count }).ToList(),
        State = _snap == null ? null : StateAt(_snap.Time),
    };

    void CheckBoot(string? aliveJson)
    {
        try
        {
            var boot = TimelineOs.BootTime();
            Alive? prev = null;
            if (!string.IsNullOrEmpty(aliveJson))
                try { prev = JsonSerializer.Deserialize<Alive>(aliveJson, TimelineStore.Json); } catch { }
            if (prev != null && !prev.Clean && boot is DateTime b && b.ToUniversalTime() > prev.At)
            {
                var why = TimelineOs.LastShutdown(prev.At, b.ToUniversalTime());
                if (why != null)
                {
                    var at = prev.At.ToLocalTime();
                    Post(() =>
                    {
                        if (!On || _events.Any(e => e.Kind == TimelineKinds.Crash && Math.Abs((e.At - at).TotalMinutes) < 2)) return;
                        var e = New(TimelineKinds.Crash, 2, why.Title, why.Detail, at, trace: false);
                        e.Game = prev.Game; e.App = prev.App; e.Procs = prev.Procs; e.State = prev.State; e.Windows = null;
                        Touch(e, persistNow: true);
                    });
                }
            }
            if (boot is DateTime bt && (DateTime.Now - bt).TotalMinutes < 20)
                Post(() =>
                {
                    if (!On || _events.Any(e => e.Kind == TimelineKinds.Boot && Math.Abs((e.At - bt).TotalMinutes) < 3)) return;
                    var e = New(TimelineKinds.Boot, 0, "PC ligado", null, bt, trace: false);
                    e.Procs = null; e.Windows = null; e.App = null; e.State = null;
                    Touch(e, persistNow: true);
                });
        }
        catch (Exception ex) { Debug.WriteLine("[linha do tempo] início: " + ex.Message); }
    }

    // ================= Para os gráficos e a API =================

    /// <summary>Eventos que aparecem como marca nos gráficos (sem trocas de perfil nem "PC ligado").</summary>
    public IEnumerable<TimelineEvent> Marks(DateTime from)
    {
        for (int i = _events.Count - 1; i >= 0; i--)
        {
            var e = _events[i];
            if (e.End < from && !e.Open) { if (e.At < from.AddHours(-2)) break; continue; }
            if (e.Kind is TimelineKinds.Profile or TimelineKinds.Boot or TimelineKinds.Remote) continue;
            yield return e;
        }
    }

    public TimelineEvent? Find(long id)
    {
        for (int i = _events.Count - 1; i >= 0; i--) if (_events[i].Id == id) return _events[i];
        return null;
    }

    /// <summary>Fecha tudo: grava o que falta e marca que o programa fechou normalmente.</summary>
    public void Shutdown()
    {
        if (_disposed) return;
        var now = DateTime.Now;
        foreach (var e in _events.Where(e => e.Open).ToList()) { e.Open = false; e.Seconds = (float)(now - e.At).TotalSeconds; _dirty.Add(e); }
        FinishTraces(now, force: true);
        FlushDirty();
        _store.WriteAliveNow(AliveNow(clean: true));
        _store.Flush(TimeSpan.FromSeconds(2));
    }

    public void Dispose()
    {
        if (_disposed) return;
        Shutdown();
        _disposed = true;
        _running = false;
        _tick.Dispose();
        TimelineOs.StopLog();
        if (_fpsOn) { _fps?.Release(); _fpsOn = false; }
        _procs.Dispose();
        _store.Dispose();
    }
}

// =====================================================================================
//  Arquivo: uma linha JSON por versão de evento (só acrescenta; ao abrir fica a última
//  versão de cada um e o arquivo é reescrito se tiver muita sobra). Grava numa linha própria.
// =====================================================================================

public sealed class TimelineStore : IDisposable
{
    public static string FilePath => Path.Combine(AppConfig.Folder, "linha-do-tempo.jsonl");
    public static string AlivePath => Path.Combine(AppConfig.Folder, "linha-do-tempo-vivo.json");

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.Create(System.Text.Unicode.UnicodeRanges.All),
    };

    readonly BlockingCollection<(int Mode, string Path, string Text)> _queue = new();
    readonly Thread _writer;
    int _pending;

    public TimelineStore()
    {
        _writer = new Thread(WriteLoop) { IsBackground = true, Name = "Linha do tempo (arquivo)", Priority = ThreadPriority.BelowNormal };
        _writer.Start();
    }

    public List<TimelineEvent> Load(int keepDays, int max)
    {
        var byId = new Dictionary<long, TimelineEvent>();
        int lines = 0;
        try
        {
            if (File.Exists(FilePath))
                foreach (var line in File.ReadLines(FilePath))
                {
                    if (line.Length < 10) continue;
                    lines++;
                    try { if (JsonSerializer.Deserialize<TimelineEvent>(line, Json) is { Id: > 0 } e) byId[e.Id] = e; } catch { }
                }
        }
        catch { }
        var limit = DateTime.Now.AddDays(-keepDays);
        var list = byId.Values.Where(e => e.At >= limit).OrderBy(e => e.At).ThenBy(e => e.Id).ToList();
        if (list.Count > max) list = list.Skip(list.Count - max).ToList();
        if (lines > list.Count * 1.5 + 50) Rewrite(list);
        return list;
    }

    public void Append(TimelineEvent e) => Enqueue(0, FilePath, JsonSerializer.Serialize(e, Json) + "\n");

    public void Rewrite(IEnumerable<TimelineEvent> all)
    {
        var sb = new StringBuilder();
        foreach (var e in all) sb.Append(JsonSerializer.Serialize(e, Json)).Append('\n');
        Enqueue(1, FilePath, sb.ToString());
    }

    public string? ReadAlive()
    {
        try { return File.Exists(AlivePath) ? File.ReadAllText(AlivePath) : null; } catch { return null; }
    }

    public void WriteAlive(object alive) => Enqueue(1, AlivePath, JsonSerializer.Serialize(alive, Json));

    /// <summary>Grava já (saindo do programa ou o Windows desligando).</summary>
    public void WriteAliveNow(object alive)
    {
        try { Directory.CreateDirectory(AppConfig.Folder); File.WriteAllText(AlivePath, JsonSerializer.Serialize(alive, Json)); } catch { }
    }

    void Enqueue(int mode, string path, string text)
    {
        Interlocked.Increment(ref _pending);
        try { _queue.Add((mode, path, text)); } catch { Interlocked.Decrement(ref _pending); }
    }

    void WriteLoop()
    {
        foreach (var (mode, path, text) in _queue.GetConsumingEnumerable())
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                if (mode == 0) File.AppendAllText(path, text, new UTF8Encoding(false));
                else File.WriteAllText(path, text, new UTF8Encoding(false));
            }
            catch { }
            finally { Interlocked.Decrement(ref _pending); }
        }
    }

    public void Flush(TimeSpan max)
    {
        var sw = Stopwatch.StartNew();
        while (Volatile.Read(ref _pending) > 0 && sw.Elapsed < max) Thread.Sleep(10);
    }

    public void Dispose()
    {
        _queue.CompleteAdding();
        _writer.Join(2000);
    }
}

// =====================================================================================
//  Quem usava o PC: uso de processador e memória de cada programa, medido a cada 3 s
//  (processos com o mesmo nome somados, como no Gerenciador de Tarefas).
// =====================================================================================

public sealed class TimelineProcs : IDisposable
{
    public sealed record Entry(string Name, float Cpu, float Mem, int Count);

    readonly Timer _timer;
    Dictionary<long, long> _prev = new();
    long _prevStamp;
    int _busy;
    volatile Entry[] _top = Array.Empty<Entry>();

    /// <summary>Os que mais usavam o processador na última medida (e os maiores em memória).</summary>
    public Entry[] Top => _top;

    public TimelineProcs() => _timer = new Timer(_ => Sample(), null, 1200, 3000);

    void Sample()
    {
        if (Interlocked.Exchange(ref _busy, 1) == 1) return;
        try
        {
            long stamp = Stopwatch.GetTimestamp();
            var list = TimelineOs.Processes();
            double wall100ns = _prevStamp == 0 ? 0 : (stamp - _prevStamp) * 1e7 / Stopwatch.Frequency;
            int cores = Math.Max(1, Environment.ProcessorCount);
            var next = new Dictionary<long, long>(list.Count);
            var groups = new Dictionary<string, (double Cpu, double Mem, int N, int Pid)>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in list)
            {
                next[p.Key] = p.Cpu100ns;
                double d = _prev.TryGetValue(p.Key, out var old) && p.Cpu100ns >= old ? p.Cpu100ns - old : 0;
                double cpu = wall100ns > 0 ? d / (wall100ns * cores) * 100 : 0;
                double mem = p.MemBytes / 1048576.0;
                groups[p.Name] = groups.TryGetValue(p.Name, out var g) ? (g.Cpu + cpu, g.Mem + mem, g.N + 1, g.Cpu >= cpu ? g.Pid : p.Pid) : (cpu, mem, 1, p.Pid);
            }
            _prev = next;
            _prevStamp = stamp;
            if (wall100ns <= 0) return;
            var byCpu = groups.OrderByDescending(g => g.Value.Cpu).Where(g => g.Value.Cpu >= 0.3).Take(7).ToList();
            var byMem = groups.OrderByDescending(g => g.Value.Mem).Where(g => !byCpu.Any(c => c.Key == g.Key)).Take(3);
            _top = byCpu.Concat(byMem).Select(g => new Entry(TimelineOs.Friendly(g.Key, g.Value.Pid), (float)Math.Round(Math.Min(100, g.Value.Cpu), 1),
                (float)Math.Round(g.Value.Mem), g.Value.N)).ToArray();
        }
        catch { }
        finally { Volatile.Write(ref _busy, 0); }
    }

    public void Dispose() => _timer.Dispose();

    /// <summary>Nomes conhecidos (o resto fica com o nome do programa).</summary>
    public static readonly Dictionary<string, string> Known = new(StringComparer.OrdinalIgnoreCase)
    {
        ["MsMpEng"] = "Windows Defender (antivírus)", ["MpDefenderCoreService"] = "Windows Defender", ["NisSrv"] = "Windows Defender (rede)",
        ["TiWorker"] = "Windows Update (instalando)", ["TrustedInstaller"] = "Windows Update", ["MoUsoCoreWorker"] = "Windows Update",
        ["SearchIndexer"] = "Indexação de pesquisa do Windows", ["SearchHost"] = "Pesquisa do Windows", ["SearchProtocolHost"] = "Indexação de pesquisa do Windows",
        ["dwm"] = "Janelas do Windows (DWM)", ["explorer"] = "Explorador de Arquivos", ["System"] = "Sistema (núcleo do Windows)",
        ["Memory Compression"] = "Compressão de memória do Windows", ["svchost"] = "Serviços do Windows", ["audiodg"] = "Áudio do Windows",
        ["csrss"] = "Windows (csrss)", ["WmiPrvSE"] = "Windows (WMI)", ["CompatTelRunner"] = "Telemetria do Windows", ["Registry"] = "Registro do Windows",
        ["msedge"] = "Microsoft Edge", ["msedgewebview2"] = "Edge WebView2", ["chrome"] = "Google Chrome", ["firefox"] = "Firefox", ["firefox-bin"] = "Firefox",
        ["opera"] = "Opera", ["brave"] = "Brave", ["Discord"] = "Discord", ["steam"] = "Steam", ["steamwebhelper"] = "Steam (janela)",
        ["EpicGamesLauncher"] = "Epic Games", ["EADesktop"] = "EA app", ["Battle.net"] = "Battle.net", ["RiotClientServices"] = "Riot Client",
        ["ArmouryCrate"] = "Armoury Crate", ["ArmouryCrate.Service"] = "Armoury Crate (serviço)", ["ArmouryCrateControlInterface"] = "Armoury Crate",
        ["LightingService"] = "Aura (luzes da ASUS)", ["AsusCertService"] = "ASUS (serviço)",
        ["NVDisplay.Container"] = "NVIDIA (driver)", ["nvcontainer"] = "NVIDIA", ["NVIDIA Share"] = "NVIDIA (overlay)", ["NVIDIA Overlay"] = "NVIDIA (overlay)",
        ["OneDrive"] = "OneDrive", ["Spotify"] = "Spotify", ["obs64"] = "OBS Studio", ["obs"] = "OBS Studio", ["Teams"] = "Microsoft Teams", ["ms-teams"] = "Microsoft Teams",
        ["CentralDoPC"] = "Central do PC", ["centraldopc"] = "Central do PC", ["centraldopc-servico"] = "Central do PC (serviço)",
        ["Xorg"] = "Xorg (tela)", ["Xwayland"] = "Xwayland (tela)", ["gnome-shell"] = "GNOME", ["kwin_x11"] = "KDE (janelas)", ["kwin_wayland"] = "KDE (janelas)",
        ["plasmashell"] = "KDE Plasma", ["pipewire"] = "PipeWire (áudio)", ["pulseaudio"] = "PulseAudio (áudio)", ["wireplumber"] = "PipeWire (áudio)",
        ["wineserver"] = "Wine (Proton)", ["kswapd0"] = "Memória do Linux (troca)", ["tracker-miner-f"] = "Indexação de arquivos (GNOME)",
        ["baloo_file"] = "Indexação de arquivos (KDE)", ["packagekitd"] = "Atualizações do sistema", ["snapd"] = "Snap", ["systemd-journal"] = "Registro do sistema",
    };
}
