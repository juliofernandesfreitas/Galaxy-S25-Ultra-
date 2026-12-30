using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;
using ControleVentoinhas.Linux;

namespace ControleVentoinhas;

/// <summary>
/// A "thread da interface" do serviço: o código comum (RemoteServer, ConfigSaver, GameWatcher...) foi feito
/// para rodar numa thread só, como a janela do Windows. Aqui é uma fila de tarefas numa thread dedicada.
/// </summary>
sealed class LoopContext : SynchronizationContext
{
    readonly BlockingCollection<(SendOrPostCallback Cb, object? State)> _queue = new();
    Thread? _thread;

    public void Run()
    {
        _thread = Thread.CurrentThread;
        SetSynchronizationContext(this);
        foreach (var (cb, state) in _queue.GetConsumingEnumerable())
        {
            try { cb(state); }
            catch (Exception ex) { Console.Error.WriteLine("[erro] " + ex); }
        }
    }

    public override void Post(SendOrPostCallback d, object? state)
    {
        try { _queue.Add((d, state)); } catch (InvalidOperationException) { /* encerrando */ }
    }

    public override void Send(SendOrPostCallback d, object? state)
    {
        if (Thread.CurrentThread == _thread) { d(state); return; }
        using var done = new ManualResetEventSlim();
        Exception? error = null;
        Post(_ => { try { d(state); } catch (Exception e) { error = e; } finally { done.Set(); } }, null);
        done.Wait();
        if (error != null) throw error;
    }

    public void Complete() => _queue.CompleteAdding();
}

/// <summary>
/// O serviço no Linux: faz o que a janela principal faz no Windows (MainForm), sem janela.
/// Liga a leitura do hardware ao histórico, à energia, às sessões, ao servidor (janela e celular),
/// à troca automática de perfil e aos avisos. Tudo na thread do <see cref="LoopContext"/>.
/// </summary>
sealed class ServiceHost : IRemoteHost
{
    public static ServiceHost? Current { get; private set; }

    readonly AppConfig _cfg;
    readonly HardwareService _hw;
    readonly ConfigSaver _saver;
    readonly History _history = new();
    readonly RemoteServer _remote;
    readonly SessionController _sessions;
    readonly EventTimeline _timeline;
    readonly EnergyTracker _energy;
    readonly CoolingHealth _saude;
    readonly PowerControl _power;
    readonly ClimaService _clima;
    readonly RgbService _rgb;
    readonly ThemeMode _themeAtStart;
    readonly UiTimer _clock = new() { Interval = 20_000 };
    readonly UiTimer _keep = new() { Interval = 10 * 60_000 };
    readonly UiTimer _sensorsWatch = new() { Interval = 30_000 };
    readonly Dictionary<string, float?> _sample = new();
    readonly DateTime _started = DateTime.Now;
    IReadOnlyList<DiskHealth>? _seenDisks;
    bool _paused, _stopping, _sensorsWatched;
    int _uiPending;

    public AppConfig Config => _cfg;
    public HardwareService Hardware => _hw;
    public RemoteServer Remote => _remote;
    public DateTime Started => _started;
    public string LocalToken { get; }

    public ServiceHost(AppConfig cfg, HardwareService hw)
    {
        Current = this;
        _cfg = cfg; _hw = hw;
        _history.Load(cfg.IntervalMs);
        _themeAtStart = cfg.Theme;
        _saver = new ConfigSaver(cfg);
        LocalToken = LoadLocalToken();
        RemoteServer.LocalTokenHash = Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(LocalToken)));
        _remote = new RemoteServer(_cfg, _hw, this, () => _saver.Request(), () => _saver.Flush()) { LoopbackOnly = !cfg.RemoteEnabled };
        _sessions = new SessionController(_cfg, _hw);
        _remote.GamePid = () => _sessions.Current?.Pid;
        _timeline = new EventTimeline(_cfg, _hw, _sessions, _remote.Fps);
        _remote.Timeline = _timeline;
        _energy = new EnergyTracker(_cfg, _hw);
        _power = new PowerControl(_cfg, () => _sessions.GameRunning);
        _clima = new ClimaService(_cfg, _hw);
        _saude = new CoolingHealth(_cfg, _hw, _energy, () => _cfg.Clima.Enabled ? _clima.Last?.Temp : null);
        _remote.Saude = _saude;
        _saude.Warn += (t, x) => OnLoop(() => Desktop.Notify(t, x, page: "saude"));
        _saude.TestFinished += (t, x) => OnLoop(() => Desktop.Notify(t, x, page: "saude"));
        _saude.PrefsChanged += () => _saver.Request();
        _power.Notify += (t, x) => Desktop.Notify(t, x, urgent: true, page: "power");
        _rgb = new RgbService(_hw, _cfg.Rgb);

        _hw.SafetyTriggered += () => OnLoop(() =>
        {
            if (_cfg.NotifyHighTemp)
                Desktop.Notify("Temperatura alta!", $"Passou de {_cfg.SafetyTemp:0} °C. Todas as ventoinhas foram para 100%.", urgent: true);
        });
        _hw.FanStopped += f => OnLoop(() =>
        {
            if (_cfg.NotifyFanStop)
                Desktop.Notify("Ventoinha parada?", $"\"{f.Info.Name}\" deveria estar girando, mas está em 0 RPM.", urgent: true);
        });
        _hw.SensorAlert += (id, t) => OnLoop(() =>
        {
            bool full = _cfg.Sensors.TryGetValue(id, out var p) && p.AlertFullSpeed;
            Desktop.Notify("Temperatura alta!", $"{_hw.TempLabel(id)} chegou a {t:0} °C." + (full ? " Ventoinhas em 100%." : ""), urgent: true, page: "sensores");
        });
        _hw.CalibrationFinished += (f, result, msg) => OnLoop(() =>
        {
            if (result != null)
            {
                f.Info.Calibration = result;
                ConfigChanged();
            }
            Desktop.Notify(f.Info.Name, msg, page: "ventoinhas");
        });
        _hw.Updated += OnHardwareUpdated;
        _sessions.StateChanged += () =>
        {
            UpdateReadAll();
            if (_sessions.Current is { } rec && rec.Pid != null)
                Desktop.Notify("Gravando datalog", $"{rec.Name}: as temperaturas desta sessão estão sendo gravadas.", page: "sessoes");
        };
        _sessions.Finished += r =>
        {
            _energy.AddGame(r);
            int n = r.Problems;
            Desktop.Notify($"{r.Name}: sessão analisada",
                n == 0 ? $"{r.Duration} gravados. Tudo certo, nada fora do normal." : $"{r.Duration} gravados. {n} ponto(s) de atenção: veja as recomendações na aba Sessões.",
                page: "sessoes");
        };
        _sessions.GameChanged += RememberGame;
        _sessions.GameChanged += EvaluateAutoProfile;
        _energy.Warn += (title, text) => Desktop.Notify(title, text, page: "energia");
        _energy.PrefsChanged += () => _saver.Request();
        _clock.Tick += (_, _) =>
        {
            if (_stopping) return;
            EvaluateAutoProfile();
            _power.Tick();
        };
        _keep.Tick += (_, _) => { _history.Save(_cfg.IntervalMs); _energy.Save(); };
        _sensorsWatch.Tick += (_, _) => { _sensorsWatch.Stop(); _sensorsWatched = false; UpdateReadAll(); };
    }

    public void Start()
    {
        RefreshUi(_hw.Latest, pushHistory: false);
        _hw.Start(ControlPlan.From(_cfg, _hw));
        _clock.Start();
        _keep.Start();
        _clima.Start();
        _ = StartServerAsync();
    }

    async Task StartServerAsync()
    {
        // Reiniciando o serviço: a porta pode ainda estar presa pelo processo anterior por alguns segundos.
        // Continua tentando sozinho (2, 4, 8 s... até 1 min entre tentativas): antes desistia depois de 8 s
        // e o celular ficava sem PC até reiniciar o serviço. A janela recebe a chave logo, com o erro se houver.
        var start = _remote.StartWithRetryAsync();
        await Task.WhenAny(start, Task.Delay(TimeSpan.FromSeconds(8)));
        RemoteError = _remote.IsRunning ? null : _remote.LastError;
        WriteTokenFile();
        if (RemoteError is string err) Console.Error.WriteLine("[servidor] " + err + " (tentando de novo sozinho)");
        if (_remote.IsRunning) return;
        await start;
        if (_remote.IsRunning)
        {
            RemoteError = null;
            WriteTokenFile();
            Console.WriteLine($"[servidor] porta {_remote.Port} aberta.");
        }
    }

    /// <summary>Último erro do servidor (porta ocupada...), para a janela mostrar.</summary>
    public string? RemoteError { get; private set; }

    /// <summary>Fecha tudo e devolve as ventoinhas à BIOS (systemctl stop, desligar o PC, atualizar).</summary>
    public void Stop()
    {
        if (_stopping) return;
        _stopping = true;
        _clock.Stop(); _keep.Stop();
        _power.Dispose();
        _clima.Dispose();
        _rgb.Dispose();
        _timeline.Dispose();
        _saude.Dispose();
        _sessions.Dispose();
        _energy.Save();
        _history.Save(_cfg.IntervalMs);
        _saver.Flush();
        _remote.Dispose();
        _hw.Shutdown();
    }

    /// <summary>
    /// Backup vindo do celular: espera a resposta chegar, fecha tudo (as ventoinhas voltam à BIOS), grava o backup
    /// e sai com erro de propósito: o systemd (Restart=on-failure) abre o serviço de novo em 5 s, já com o backup.
    /// </summary>
    public void RestoreConfig(AppConfig imported)
    {
        _saver.Cancel();
        var t = new UiTimer { Interval = 1500 };
        t.Tick += (_, _) =>
        {
            t.Dispose();
            if (_stopping) return;
            Console.WriteLine("[backup] restaurando o backup do celular e reiniciando o serviço.");
            Stop();
            imported.SaveTo(AppConfig.FilePath);
            Environment.ExitCode = 75;
            Program.Loop.Complete();
        };
        t.Start();
    }

    void OnLoop(Action a) => Program.Loop.Post(_ => { if (!_stopping) a(); }, null);

    /// <summary>Depois de qualquer mudança na configuração: a thread de hardware recebe a nova e o config.json é gravado.</summary>
    public void ConfigChanged()
    {
        _hw.Publish(ControlPlan.From(_cfg, _hw));
        _saver.Request();
    }

    void OnHardwareUpdated(HardwareSnapshot _)
    {
        if (Interlocked.Exchange(ref _uiPending, 1) == 1) return;
        Program.Loop.Post(_ =>
        {
            Volatile.Write(ref _uiPending, 0);
            if (!_stopping) RefreshUi(_hw.Latest, pushHistory: true);
        }, null);
    }

    List<TempSource> ChartTemps() => _hw.Temps.Where(t =>
        t.Sensor != null && !t.IsLimit && !_cfg.SensorHidden(t.Id) && (_cfg.Sensors.TryGetValue(t.Id, out var p) && p.InChart is bool b ? b : _hw.DefaultChartTemps.Contains(t))).ToList();

    void RefreshUi(HardwareSnapshot snap, bool pushHistory)
    {
        if (!pushHistory) return;
        _sample.Clear();
        _sample["cpu"] = snap.Cpu;
        _sample["gpu"] = snap.Gpu;
        foreach (var t in ChartTemps()) _sample["t:" + t.Id] = snap.Temps.GetValueOrDefault(t.Id);
        foreach (var f in snap.Fans) _sample["rpm:" + f.Id] = f.Rpm;
        var pw = _energy.Add(snap);
        _sample["pw:wall"] = pw.Wall;
        _sample["pw:cpu"] = pw.Cpu;
        _sample["pw:gpu"] = _energy.HasGpu ? pw.Gpu : null;
        _history.Push(_sample);
        _sessions.OnSnapshot(snap, pw);
        _timeline.OnSnapshot(snap, pw);
        _saude.OnSnapshot(snap);
        if (!ReferenceEquals(_hw.Disks, _seenDisks)) { _seenDisks = _hw.Disks; CheckDiskHealth(_seenDisks); }
        CheckAuxSensors();
        _remote.Publish(snap, _energy.HasReading ? _energy.Now : null);
    }

    // ================= Comandos (celular e janela) =================

    void SwitchProfile(string name)
    {
        _cfg.ActiveProfile = name;
        foreach (var f in _hw.Fans) AppConfig.SettingsIn(_cfg.Active, f.Id);
        ConfigChanged();
    }

    public bool SetProfile(string name)
    {
        var p = _cfg.Profiles.FirstOrDefault(x => x.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (p == null) return false;
        if (p.Name != _cfg.ActiveProfile) SwitchProfile(p.Name);
        return true;
    }

    public string? CycleProfile()
    {
        var list = _cfg.Profiles.Select(p => p.Name).Where(n => n != AppConfig.BiosProfile).ToList();
        if (list.Count == 0) return null;
        int i = list.IndexOf(_cfg.ActiveProfile);
        string next = list[(i + 1) % list.Count];
        if (next == _cfg.ActiveProfile) return null;
        SwitchProfile(next);
        return next;
    }

    public void SetPaused(bool paused)
    {
        _paused = paused;
        _hw.Paused = paused;
    }

    public bool SetFanMode(string fanId, FanMode mode, float? manualPercent)
    {
        var fan = _hw.Fans.FirstOrDefault(f => f.Id == fanId);
        if (fan == null) return false;
        var st = _cfg.Settings(fan.Id);
        st.Mode = mode;
        if (manualPercent is float pct && !float.IsNaN(pct)) st.ManualPercent = Math.Clamp(pct, AppConfig.MinManualPercent, 100);
        ConfigChanged();
        _hw.RequestUpdate();
        return true;
    }

    public EnergyTracker Energy => _energy;
    public History History => _history;
    public SessionController Sessions => _sessions;
    public GpuOcPage? GpuOc => null;
    public ThemeMode ThemeAtStart => _themeAtStart;
    public PowerControl Power => _power;
    public RgbService? Rgb => _rgb;
    /// <summary>Preferências de RGB mudaram (pela janela ou pelo celular): aplica nas luzes e grava.</summary>
    public void RgbChanged()
    {
        _rgb.Apply(_cfg.Rgb);
        _saver.Request();
    }
    public bool Paused => _paused;

    public IEnumerable<(string Key, string Label, string Unit, string Group)> ChartSeries()
    {
        yield return ("cpu", "CPU", "°C", "temp");
        yield return ("gpu", "GPU", "°C", "temp");
        foreach (var t in ChartTemps()) yield return ("t:" + t.Id, t.Label.Replace("Placa-mãe: ", ""), "°C", "temp");
        foreach (var f in _hw.Fans.Where(f => f.RpmSensor != null && (f.Info.Visible || _cfg.ShowHidden)))
            yield return ("rpm:" + f.Id, f.Info.Name, "RPM", "rpm");
        yield return ("pw:wall", "PC na tomada", "W", "power");
        yield return ("pw:cpu", "Processador", "W", "power");
        if (_energy.HasGpu) yield return ("pw:gpu", "Placa de vídeo", "W", "power");
    }

    public void SensorsChanged()
    {
        _hw.ApplySensorNames(_cfg);
        ConfigChanged();
    }

    public void FanChanged(FanChannel fan)
    {
        ConfigChanged();
        _hw.RequestUpdate();
    }

    public void EnergyChanged() => _saver.Request();

    public ClimaService Clima => _clima;

    public void ClimaChanged()
    {
        _clima.PrefsChanged();
        _saver.Request();
    }

    public string? ApplySettings(SettingsChange c)
    {
        string? error = null;
        bool plan = false, save = false;
        if (c.IntervalMs is int iv && iv != _cfg.IntervalMs) { _cfg.IntervalMs = iv; plan = true; }
        if (c.SafetyTemp is float st && st != _cfg.SafetyTemp) { _cfg.SafetyTemp = st; plan = true; }
        if (c.SafetyHysteresis is float sh && sh != _cfg.SafetyHysteresis) { _cfg.SafetyHysteresis = sh; plan = true; }
        if (c.CpuShown is string cs && cs != CpuChoice.Normalize(_cfg.CpuShown)) { _cfg.CpuShown = cs; plan = true; }
        if (c.CpuOffset is float co && co != _cfg.CpuOffset) { _cfg.CpuOffset = co; plan = true; }
        if (c.ChartMinutes is int cm && cm != _cfg.ChartMinutes) { _cfg.ChartMinutes = cm; save = true; }
        if (c.NotifyHighTemp is bool nh) { _cfg.NotifyHighTemp = nh; save = true; }
        if (c.NotifyFanStop is bool ns) { _cfg.NotifyFanStop = ns; save = true; }
        if (c.Theme is ThemeMode tm) { _cfg.Theme = tm; save = true; }
        if (c.ShowHidden is bool sh2) { _cfg.ShowHidden = sh2; save = true; }
        if (c.Autostart is bool au && !(au ? Autostart.Enable() : Autostart.Disable()))
            error = "O Linux não deixou mudar a inicialização automática do serviço.";
        if (plan) ConfigChanged(); else if (save) _saver.Request();
        return error;
    }

    public void ActivateProfile(Profile prof)
    {
        _cfg.Profiles.RemoveAll(p => p.Name == prof.Name);
        _cfg.Profiles.Add(prof);
        SwitchProfile(prof.Name);
    }

    public void AddProfile(Profile profile)
    {
        _cfg.Profiles.Add(profile);
        ConfigChanged();
    }

    public void RenameProfile(Profile profile, string newName)
    {
        string old = profile.Name;
        profile.Name = newName;
        if (_cfg.ActiveProfile == old) _cfg.ActiveProfile = newName;
        _cfg.AutoProfile.ProfileRenamed(old, newName);
        ConfigChanged();
    }

    public void DeleteProfile(Profile profile)
    {
        string name = profile.Name;
        _cfg.Profiles.Remove(profile);
        _cfg.AutoProfile.ProfileRemoved(name);
        if (_cfg.ActiveProfile == name) SwitchProfile(_cfg.Profiles[0].Name);
        else ConfigChanged();
    }

    public void AutoProfileChanged()
    {
        _saver.Request();
        EvaluateAutoProfile();
    }

    public (string? Profile, string? Reason) AutoProfileNow
    {
        get
        {
            var want = WantedAutoProfile(out var reason);
            return want != null && want == _cfg.AutoProfile.Applied ? (want, reason) : (null, null);
        }
    }

    // ---------- Troca automática (jogo aberto e horário da noite), igual ao Windows ----------

    /// <summary>Guarda o jogo que abriu na lista dos vistos (para escolher o perfil dele sem digitar).</summary>
    void RememberGame()
    {
        if (_sessions.Game is { } g && _cfg.AutoProfile.Remember(g.Exe, g.Name)) _saver.Request();
    }

    bool ProfileExists(string? name) => name != null && _cfg.Profiles.Any(p => p.Name == name);

    string? WantedAutoProfile(out string? reason)
    {
        reason = null;
        var a = _cfg.AutoProfile;
        if (!a.Enabled) return null;
        if (_sessions.GameRunning)
        {
            // Perfil do próprio jogo (3.25) vence o perfil geral de jogo
            if (a.For(_sessions.Game?.Exe) is { } gp && ProfileExists(gp.Profile)) { reason = "game"; return gp.Profile; }
            if (ProfileExists(a.Game)) { reason = "game"; return a.Game; }
        }
        if (a.Night is { } n && ProfileExists(n.Profile) && InWindow(DateTime.Now.TimeOfDay, n.From, n.To)) { reason = "night"; return n.Profile; }
        return null;
    }

    static bool InWindow(TimeSpan now, string from, string to)
    {
        if (!PowerPrefs.TryTime(from, out var f) || !PowerPrefs.TryTime(to, out var t) || f == t) return false;
        return f < t ? now >= f && now < t : now >= f || now < t;
    }

    void EvaluateAutoProfile()
    {
        if (_stopping) return;
        var a = _cfg.AutoProfile;
        string? want = WantedAutoProfile(out var reason);
        if (want == a.Applied) return;
        string? prev = a.Applied;
        bool userTookOver = prev != null && _cfg.ActiveProfile != prev;
        a.Applied = want;
        if (want != null)
        {
            if (prev == null || userTookOver) a.ReturnTo = _cfg.ActiveProfile;
            if (_cfg.ActiveProfile != want)
            {
                SwitchProfile(want);
                Desktop.Notify("Perfil " + want, reason == "game" ? "Jogo aberto: troquei o perfil sozinho." : "Horário da noite: troquei o perfil sozinho.");
                return;
            }
        }
        else
        {
            string? back = a.ReturnTo;
            a.ReturnTo = null;
            if (!userTookOver && ProfileExists(back) && _cfg.ActiveProfile != back)
            {
                SwitchProfile(back!);
                Desktop.Notify("Perfil " + back, "A troca automática terminou: voltei ao perfil de antes.");
                return;
            }
        }
        _saver.Request();
    }

    // ---------- Avisos de SSD e sensores soltos, igual ao Windows ----------

    void CheckDiskHealth(IReadOnlyList<DiskHealth> disks)
    {
        bool changed = false;
        foreach (var d in disks)
        {
            int wear = d.Level == 2 ? 2 : d.LifePercent is float l && l < 25 ? 1 : 0;
            int prev = _cfg.DiskWarned.GetValueOrDefault(d.Id);
            if (wear == prev) continue;
            _cfg.DiskWarned[d.Id] = wear;
            changed = true;
            if (wear < prev) continue;
            string name = d.Name.Length > 40 ? d.Name[..40] : d.Name;
            if (wear == 2)
                Desktop.Notify("SSD perto do fim: faça backup", $"{name}: {d.Reason}. Copie seus arquivos importantes para outro disco e planeje a troca.", urgent: true, page: "sensores");
            else
                Desktop.Notify("Atenção com o SSD", $"{name}: {d.Reason}. Ainda funciona, mas vale acompanhar na aba Sensores e manter backup.", page: "sensores");
        }
        if (changed) _saver.Request();
    }

    readonly Dictionary<string, (float Min, float Max)> _auxSeen = new();
    bool _auxDone;

    void CheckAuxSensors()
    {
        if (_auxDone) return;
        foreach (var t in _hw.Temps)
        {
            if (t.Sensor == null || !t.DefaultLabel.Contains("AUXTIN") || t.Sensor.Value is not float v || float.IsNaN(v)) continue;
            _auxSeen[t.Id] = _auxSeen.TryGetValue(t.Id, out var mm) ? (Math.Min(mm.Min, v), Math.Max(mm.Max, v)) : (v, v);
        }
        if ((DateTime.Now - _started).TotalMinutes < 3) return;
        _auxDone = true;
        bool changed = false;
        foreach (var (id, mm) in _auxSeen)
            if (mm.Max - mm.Min < 0.5f && !_cfg.Sensors.ContainsKey(id))
            {
                _cfg.Sensors[id] = new SensorPrefs { Hidden = true };
                changed = true;
            }
        if (changed) SensorsChanged();
    }

    // ================= Só para a janela do Linux =================

    /// <summary>A aba Sensores está aberta: lê todos os sensores por 30 s (a janela repete o pedido enquanto estiver aberta).</summary>
    public void WatchSensors()
    {
        _sensorsWatched = true;
        _sensorsWatch.Stop(); _sensorsWatch.Start();
        UpdateReadAll();
    }

    void UpdateReadAll() => _hw.ReadAllSensors = _sessions.Current != null || _sensorsWatched;

    /// <summary>Liga/desliga o celular e muda a porta. Devolve true quando o servidor precisa reiniciar
    /// (a janela recebe a resposta antes, porque o pedido dela vem pelo próprio servidor).</summary>
    public bool SetRemote(bool enabled, int? port)
    {
        bool changed = enabled != _cfg.RemoteEnabled || (port is int p && p != _cfg.RemotePort);
        _cfg.RemoteEnabled = enabled;
        if (port is int np) _cfg.RemotePort = Math.Clamp(np, 1024, 65534);
        _saver.Request();
        return changed;
    }

    /// <summary>Reinicia o servidor com a configuração nova. Se a porta nova estiver ocupada, volta para a anterior
    /// (senão a janela perderia o contato com o serviço) e guarda o erro para mostrar.</summary>
    public async Task RestartServerAsync(int oldPort, bool oldEnabled)
    {
        _remote.LoopbackOnly = !_cfg.RemoteEnabled;
        await _remote.RestartAsync();
        string? error = _remote.LastError;
        if (!_remote.IsRunning)
        {
            _cfg.RemotePort = oldPort;
            _cfg.RemoteEnabled = oldEnabled;
            _saver.Request();
            _remote.LoopbackOnly = !oldEnabled;
            await _remote.RestartAsync();
        }
        RemoteError = error;
        WriteTokenFile();
    }

    public bool Identify(string fanId)
    {
        var fan = _hw.Fans.FirstOrDefault(f => f.Id == fanId);
        if (fan == null) return false;
        _hw.Identify(fan);
        return true;
    }

    public string? Calibrate(string fanId, bool cancel)
    {
        var fan = _hw.Fans.FirstOrDefault(f => f.Id == fanId);
        if (fan == null) return "Ventoinha não encontrada.";
        if (cancel) { _hw.CancelCalibration(fan); return null; }
        return _hw.StartCalibration(fan) ? null : "Esta ventoinha não informa a rotação (RPM), então não dá para calibrar.";
    }

    public void SetDatalog(bool? autoRecord, bool? detect, List<string>? apps, int? keep)
    {
        var d = _cfg.Datalog;
        if (autoRecord is bool a) d.AutoRecord = a;
        if (detect is bool de) d.DetectGames = de;
        if (apps != null) d.Apps = apps;
        if (keep is int k) d.Keep = Math.Clamp(k, 5, 500);
        _sessions.PrefsChanged();
        _saver.Request();
    }

    public void SetCase(CaseSetup? setup, int? layers, int? view, int? airStyle = null, bool? showNames = null, bool? showFanSpeeds = null)
    {
        if (setup != null) _cfg.Case = setup;
        if (layers is int l) _cfg.CaseLayers = l;
        if (view is int v) _cfg.ChassisView = v;
        if (airStyle is int st) _cfg.CaseAirStyle = st;
        if (showNames is bool n) _cfg.CaseShowNames = n;
        if (showFanSpeeds is bool f) _cfg.CaseShowFanSpeeds = f;
        _saver.Request();
    }

    public void SetFanInfo(string fanId, string? name, bool? visible)
    {
        var fan = _hw.Fans.FirstOrDefault(f => f.Id == fanId);
        if (fan == null) return;
        if (name is { Length: > 0 }) fan.Info.Name = name.Trim();
        if (visible is bool v) fan.Info.Visible = v;
        ConfigChanged();
    }

    public void SaveNow() => _saver.Request();

    // ---------- Chave da janela ----------

    static string LocalTokenFile => Path.Combine(AppConfig.Folder, "janela.token");
    public static string TokenPath => Path.Combine(LinuxPaths.Run, "janela.json");

    /// <summary>A chave da janela fica guardada (não muda a cada reinício) num arquivo só do root.</summary>
    static string LoadLocalToken()
    {
        try
        {
            if (File.Exists(LocalTokenFile) && File.ReadAllText(LocalTokenFile).Trim() is { Length: >= 32 } t) return t;
        }
        catch { }
        string token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        try { Unix.WritePrivate(LocalTokenFile, token); } catch { }
        return token;
    }

    /// <summary>Porta e chave para a janela, legíveis pelos administradores do PC (grupo sudo/wheel).</summary>
    void WriteTokenFile()
    {
        try
        {
            Unix.WriteForAdmins(TokenPath, JsonSerializer.Serialize(new
            {
                port = _remote.IsRunning ? _remote.Port : _cfg.RemotePort, token = LocalToken, version = RemoteServer.Version, pid = Environment.ProcessId,
                error = RemoteError,
            }));
        }
        catch (Exception ex) { Console.Error.WriteLine("[token] " + ex.Message); }
    }
}
