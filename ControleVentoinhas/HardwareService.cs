using System.Diagnostics;
using LibreHardwareMonitor.Hardware;

namespace ControleVentoinhas;

public class FanChannel
{
    public required string Id { get; init; }
    /// <summary>Posição desta ventoinha em <see cref="HardwareService.Fans"/> e em <see cref="HardwareSnapshot.Fans"/>.</summary>
    public required int Index { get; init; }
    public required ISensor ControlSensor { get; init; }
    public ISensor? RpmSensor { get; init; }
    public required FanInfo Info { get; init; }
    public bool IsGpu { get; init; }

    // Estado de controle: só a thread de hardware lê e escreve estes campos.
    // A interface deve usar HardwareService.Latest (snapshot imutável).
    /// <summary>Último valor (%) aplicado; null = controle devolvido à BIOS/driver.</summary>
    internal float? Applied;
    internal string Status = "";
    internal bool Alert;
    internal float? TempUsed;
    internal int ZeroRpmMs;
    internal bool StopNotified;
    long _identifyUntilTicks;

    internal DateTime IdentifyUntil
    {
        get => new(Interlocked.Read(ref _identifyUntilTicks));
        set => Interlocked.Exchange(ref _identifyUntilTicks, value.Ticks);
    }

    public float HwMin => ControlSensor.Control?.MinSoftwareValue ?? 0;
    public float HwMax => ControlSensor.Control?.MaxSoftwareValue ?? 100;
}

public class TempSource
{
    public required string Id { get; init; }
    public required string Label { get; init; }
    public ISensor? Sensor { get; init; }
    public override string ToString() => Label;
}

/// <summary>Leitura de uma ventoinha num instante (imutável, pode ser lida de qualquer thread).</summary>
public sealed record FanReading(
    string Id, string Name, bool Visible, bool IsGpu,
    float? Rpm, float? Applied, float? ControlPercent, string Status, bool Alert);

/// <summary>Tudo o que a interface (ou o servidor do celular) precisa mostrar, num instante. Imutável.</summary>
public sealed class HardwareSnapshot
{
    public required DateTime Time { get; init; }
    public required float? Cpu { get; init; }
    public required float? Gpu { get; init; }
    public required bool SafetyActive { get; init; }
    public required bool Paused { get; init; }
    public required string ActiveProfile { get; init; }
    /// <summary>Mesma ordem de <see cref="HardwareService.Fans"/>.</summary>
    public required FanReading[] Fans { get; init; }
    /// <summary>Temperaturas dos sensores reais que estão sendo lidos (id do sensor → °C).</summary>
    public required IReadOnlyDictionary<string, float?> Temps { get; init; }

    public float? ReadTemp(string id) =>
        HardwareService.Virtual(id, Cpu, Gpu, out var v) ? v : Temps.TryGetValue(id, out var t) ? t : null;
}

/// <summary>
/// Cópia da configuração que a thread de hardware usa. A interface cria uma nova a cada mudança
/// (<see cref="From"/>) e entrega com <see cref="HardwareService.Publish"/>; assim as duas threads
/// nunca mexem nos mesmos objetos ao mesmo tempo.
/// </summary>
public sealed class ControlPlan
{
    public required int IntervalMs { get; init; }
    public required float SafetyTemp { get; init; }
    public required float SafetyHysteresis { get; init; }
    public required string ActiveProfile { get; init; }
    /// <summary>Ajustes do perfil ativo por ventoinha, com a curva já ordenada por temperatura.</summary>
    public required IReadOnlyDictionary<string, FanSettings> Fans { get; init; }

    public static ControlPlan From(AppConfig cfg, IEnumerable<FanChannel> fans)
    {
        var dict = new Dictionary<string, FanSettings>();
        foreach (var f in fans)
        {
            var s = cfg.Settings(f.Id).Clone();
            s.Curve.Sort((a, b) => a.Temp.CompareTo(b.Temp));
            dict[f.Id] = s;
        }
        return new ControlPlan
        {
            IntervalMs = cfg.IntervalMs,
            SafetyTemp = cfg.SafetyTemp,
            SafetyHysteresis = cfg.SafetyHysteresis,
            ActiveProfile = cfg.ActiveProfile,
            Fans = dict,
        };
    }
}

public sealed class HardwareService : IDisposable
{
    readonly Computer _pc = new()
    {
        IsCpuEnabled = true,
        IsGpuEnabled = true,
        IsMotherboardEnabled = true,
        IsControllerEnabled = true,
    };

    public List<FanChannel> Fans { get; } = new();
    public List<TempSource> Temps { get; } = new();
    /// <summary>Sensores da placa-mãe mostrados no gráfico de temperaturas (até 3).</summary>
    public List<TempSource> ChartTemps { get; } = new();
    public ISensor? CpuTemp { get; private set; }
    public ISensor? GpuTemp { get; private set; }

    /// <summary>Última leitura publicada pela thread de hardware. Seguro de ler de qualquer thread.</summary>
    public HardwareSnapshot Latest => _latest;

    /// <summary>Quando true, todas as ventoinhas ficam com a BIOS (programa só monitora).</summary>
    public bool Paused
    {
        get => _paused;
        set { _paused = value; RequestUpdate(); }
    }

    // Todos os eventos abaixo disparam na thread de hardware. Quem mexe na interface deve usar BeginInvoke.
    public event Action? SafetyTriggered;
    public event Action<FanChannel>? FanStopped;
    public event Action<HardwareSnapshot>? Updated;

    // Uma só thread conversa com o hardware de cada vez (leitura, SetSoftware, SetDefault).
    readonly object _hwLock = new();
    readonly AutoResetEvent _wake = new(false);
    readonly Dictionary<string, TempSource> _tempById = new();

    volatile HardwareSnapshot _latest = null!;
    volatile ControlPlan? _plan;
    volatile bool _paused, _running;
    Thread? _thread;
    bool _opened, _safetyActive;
    List<IHardware> _all = new();

    // Só a thread de hardware usa:
    ControlPlan? _usedFor;
    IHardware[] _used = Array.Empty<IHardware>();
    TempSource[] _usedTemps = Array.Empty<TempSource>();

    static bool IsGpuHw(IHardware h) =>
        h.HardwareType is HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel;

    public void Open(AppConfig cfg)
    {
        _pc.Open();
        _opened = true;
        IEnumerable<IHardware> Walk(IHardware h) => new[] { h }.Concat(h.SubHardware.SelectMany(Walk));
        _all = _pc.Hardware.SelectMany(Walk).ToList();
        foreach (var hw in _all)
        {
            try { hw.Update(); } catch { }
        }

        var cpu = _all.FirstOrDefault(h => h.HardwareType == HardwareType.Cpu);
        CpuTemp = cpu?.Sensors.FirstOrDefault(s => s.SensorType == SensorType.Temperature && s.Name.Contains("Tctl"))
               ?? cpu?.Sensors.FirstOrDefault(s => s.SensorType == SensorType.Temperature && s.Name.Contains("Package"))
               ?? cpu?.Sensors.FirstOrDefault(s => s.SensorType == SensorType.Temperature);
        var gpu = _all.FirstOrDefault(IsGpuHw);
        GpuTemp = gpu?.Sensors.FirstOrDefault(s => s.SensorType == SensorType.Temperature && s.Name == "GPU Core")
               ?? gpu?.Sensors.FirstOrDefault(s => s.SensorType == SensorType.Temperature);

        Temps.Add(new TempSource { Id = TempIds.Cpu, Label = "★ Processador (CPU)" });
        Temps.Add(new TempSource { Id = TempIds.Gpu, Label = "★ Placa de vídeo (GPU)" });
        Temps.Add(new TempSource { Id = TempIds.Max, Label = "★ A maior entre CPU e GPU" });
        Temps.Add(new TempSource { Id = TempIds.Media, Label = "★ Média entre CPU e GPU" });
        foreach (var hw in _all)
        {
            foreach (var s in hw.Sensors.Where(s => s.SensorType == SensorType.Temperature))
            {
                string prefix = hw.HardwareType switch
                {
                    HardwareType.Cpu => "CPU",
                    HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel => "GPU",
                    HardwareType.SuperIO or HardwareType.Motherboard => "Placa-mãe",
                    _ => hw.Name
                };
                Temps.Add(new TempSource { Id = s.Identifier.ToString(), Label = $"{prefix}: {s.Name}", Sensor = s });
            }
        }
        foreach (var t in Temps) _tempById.TryAdd(t.Id, t);
        ChartTemps.AddRange(Temps.Where(t => t.Sensor != null && t.Label.StartsWith("Placa-mãe")).Take(3));

        foreach (var hw in _all)
        {
            var fanSensors = hw.Sensors.Where(s => s.SensorType == SensorType.Fan).ToList();
            foreach (var ctl in hw.Sensors.Where(s => s.SensorType == SensorType.Control && s.Control != null))
            {
                bool isGpu = IsGpuHw(hw);
                var rpm = fanSensors.FirstOrDefault(f => f.Index == ctl.Index)
                          ?? (fanSensors.Count == 1 ? fanSensors[0] : null);
                string id = ctl.Identifier.ToString();
                if (!cfg.FanInfo.TryGetValue(id, out var info))
                {
                    info = new FanInfo
                    {
                        Name = isGpu ? "Placa de vídeo" : $"Ventoinha {ctl.Index + 1}",
                        Visible = isGpu || (rpm?.Value ?? 0) > 0,
                    };
                    cfg.FanInfo[id] = info;
                }
                Fans.Add(new FanChannel { Id = id, Index = Fans.Count, ControlSensor = ctl, RpmSensor = rpm, Info = info, IsGpu = isGpu });
            }
        }
        foreach (var p in cfg.Profiles)
            foreach (var f in Fans) AppConfig.SettingsIn(p, f.Id);
        cfg.Save();

        _plan = ControlPlan.From(cfg, Fans);
        lock (_hwLock)
        {
            RefreshUsed(_plan);
            _latest = BuildSnapshot(_plan);
        }
    }

    // ================= Thread de hardware =================

    /// <summary>Começa a ler sensores e controlar as ventoinhas numa thread própria.</summary>
    public void Start(ControlPlan plan)
    {
        _plan = plan;
        if (_thread != null) return;
        _running = true;
        _thread = new Thread(Loop) { IsBackground = true, Name = "Leitura de hardware", Priority = ThreadPriority.AboveNormal };
        _thread.Start();
    }

    /// <summary>Entrega uma nova configuração para a thread de hardware e pede uma atualização imediata.</summary>
    public void Publish(ControlPlan plan)
    {
        _plan = plan;
        RequestUpdate();
    }

    /// <summary>Acorda a thread de hardware agora, sem esperar o intervalo.</summary>
    public void RequestUpdate() => _wake.Set();

    /// <summary>Coloca a ventoinha em 100% por alguns segundos para o usuário descobrir qual é.</summary>
    public void Identify(FanChannel fan, double seconds = 5)
    {
        fan.IdentifyUntil = DateTime.Now.AddSeconds(seconds);
        RequestUpdate();
    }

    void Loop()
    {
        var clock = Stopwatch.StartNew();
        long last = -1;
        while (_running)
        {
            var plan = _plan!;
            long now = clock.ElapsedMilliseconds;
            // Tempo real desde a última volta (o timer da interface atrasava quando a janela estava ocupada).
            int dtMs = last < 0 ? plan.IntervalMs : (int)Math.Clamp(now - last, 1, 10_000);
            last = now;

            try { Step(plan, dtMs); } catch { }

            int wait = plan.IntervalMs - (int)(clock.ElapsedMilliseconds - now);
            if (wait > 0) _wake.WaitOne(wait);
        }
    }

    void Step(ControlPlan plan, int dtMs)
    {
        bool safetyStarted = false;
        List<FanChannel>? stopped = null;
        HardwareSnapshot snap;

        lock (_hwLock)
        {
            if (!_running) return;
            if (!ReferenceEquals(plan, _usedFor)) RefreshUsed(plan);

            foreach (var hw in _used)
            {
                try { hw.Update(); } catch { }
            }

            float cpuT = CpuTemp?.Value ?? 0, gpuT = GpuTemp?.Value ?? 0;
            float hottest = Math.Max(cpuT, gpuT);
            bool was = _safetyActive;
            if (!_safetyActive && hottest >= plan.SafetyTemp) _safetyActive = true;
            else if (_safetyActive && hottest < plan.SafetyTemp - plan.SafetyHysteresis) _safetyActive = false;
            safetyStarted = _safetyActive && !was;

            float sec = dtMs / 1000f;
            foreach (var fan in Fans)
            {
                var st = plan.Fans.TryGetValue(fan.Id, out var s) ? s : AppConfig.DefaultFor(plan.ActiveProfile, fan.IsGpu);
                try { ApplyFan(fan, st, sec); }
                catch (Exception ex) { fan.Status = "Erro: " + ex.Message; fan.Alert = true; }
                if (CheckStopped(fan, dtMs)) (stopped ??= new()).Add(fan);
            }

            snap = BuildSnapshot(plan);
            _latest = snap;
        }

        // Eventos fora do lock, para quem ouvir não travar o hardware.
        if (safetyStarted) Raise(() => SafetyTriggered?.Invoke());
        if (stopped != null) foreach (var f in stopped) Raise(() => FanStopped?.Invoke(f));
        Raise(() => Updated?.Invoke(snap));
    }

    static void Raise(Action a)
    {
        try { a(); } catch { }
    }

    /// <summary>
    /// Descobre quais hardwares precisam ser lidos: os que têm CPU/GPU principal, as ventoinhas,
    /// as temperaturas usadas nas curvas do perfil ativo e as do gráfico. O resto não é atualizado.
    /// </summary>
    void RefreshUsed(ControlPlan plan)
    {
        var sensors = new List<ISensor>();
        if (CpuTemp != null) sensors.Add(CpuTemp);
        if (GpuTemp != null) sensors.Add(GpuTemp);
        foreach (var f in Fans)
        {
            sensors.Add(f.ControlSensor);
            if (f.RpmSensor != null) sensors.Add(f.RpmSensor);
        }
        var temps = new List<TempSource>(ChartTemps);
        foreach (var st in plan.Fans.Values)
            if (_tempById.TryGetValue(st.TempSource, out var t) && t.Sensor != null && !temps.Contains(t))
                temps.Add(t);
        sensors.AddRange(temps.Select(t => t.Sensor!));

        var used = new HashSet<IHardware>();
        foreach (var s in sensors) used.Add(s.Hardware);
        // Mantém a ordem original de atualização (pai antes de sub-hardware).
        _used = _all.Where(used.Contains).ToArray();
        _usedTemps = temps.ToArray();
        _usedFor = plan;
    }

    HardwareSnapshot BuildSnapshot(ControlPlan plan)
    {
        var fans = new FanReading[Fans.Count];
        foreach (var f in Fans)
            fans[f.Index] = new FanReading(f.Id, f.Info.Name, f.Info.Visible, f.IsGpu,
                f.RpmSensor?.Value, f.Applied, f.ControlSensor.Value, f.Status, f.Alert);
        var temps = new Dictionary<string, float?>(_usedTemps.Length);
        foreach (var t in _usedTemps) temps[t.Id] = t.Sensor!.Value;
        return new HardwareSnapshot
        {
            Time = DateTime.Now,
            Cpu = CpuTemp?.Value,
            Gpu = GpuTemp?.Value,
            SafetyActive = _safetyActive,
            Paused = _paused,
            ActiveProfile = plan.ActiveProfile,
            Fans = fans,
            Temps = temps,
        };
    }

    // ================= Temperaturas =================

    /// <summary>Resolve as fontes "virtuais" (CPU, GPU, maior, média). Retorna false para sensores reais.</summary>
    internal static bool Virtual(string id, float? cpu, float? gpu, out float? value)
    {
        switch (id)
        {
            case TempIds.Cpu: value = cpu; return true;
            case TempIds.Gpu: value = gpu; return true;
            case TempIds.Max: value = cpu is null ? gpu : gpu is null ? cpu : Math.Max(cpu.Value, gpu.Value); return true;
            case TempIds.Media: value = cpu is null ? gpu : gpu is null ? cpu : (cpu.Value + gpu.Value) / 2; return true;
            default: value = null; return false;
        }
    }

    /// <summary>Leitura direta do sensor. Só para a thread de hardware; a interface usa Latest.ReadTemp.</summary>
    float? ReadTemp(string id) =>
        Virtual(id, CpuTemp?.Value, GpuTemp?.Value, out var v) ? v : _tempById.TryGetValue(id, out var t) ? t.Sensor?.Value : null;

    public string TempLabel(string id) => _tempById.TryGetValue(id, out var t) ? t.Label : "?";

    public TempSource? FindTemp(string id) => _tempById.GetValueOrDefault(id);

    // ================= Controle =================

    /// <summary>Retorna true quando a ventoinha acabou de ser detectada parada.</summary>
    static bool CheckStopped(FanChannel fan, int dtMs)
    {
        if (fan.RpmSensor == null) return false;
        float rpm = fan.RpmSensor.Value ?? 0;
        bool shouldSpin = fan.Applied is >= 30;
        if (shouldSpin && rpm < 1)
        {
            fan.ZeroRpmMs += dtMs;
            if (fan.ZeroRpmMs >= 6000 && !fan.StopNotified && fan.Info.Visible)
            {
                fan.StopNotified = true;
                return true;
            }
        }
        else
        {
            fan.ZeroRpmMs = 0;
            if (rpm > 0) fan.StopNotified = false;
        }
        return false;
    }

    void ApplyFan(FanChannel fan, FanSettings st, float sec)
    {
        var control = fan.ControlSensor.Control!;
        float? target = null;
        bool forced = false;
        string status;
        fan.Alert = false;

        if (DateTime.Now < fan.IdentifyUntil)
        {
            target = 100; forced = true; status = "Identificando…";
        }
        else if (_paused)
        {
            status = "Pausado (BIOS)";
        }
        else switch (st.Mode)
        {
            case FanMode.Manual:
                target = st.ManualPercent;
                status = "Manual";
                break;
            case FanMode.Curva:
                var t = ReadTemp(st.TempSource);
                if (t is null || float.IsNaN(t.Value))
                {
                    target = 100; forced = true; fan.Alert = true;
                    status = "Sensor indisponível → 100%";
                }
                else
                {
                    // Histerese: sobe na hora, só desce depois de cair X °C
                    if (fan.TempUsed is null || t > fan.TempUsed || t <= fan.TempUsed - st.Hysteresis)
                        fan.TempUsed = t;
                    target = AppConfig.EvalSortedCurve(st.Curve, fan.TempUsed.Value);
                    status = $"Curva · {t:0} °C";
                }
                break;
            default:
                status = "Automático (BIOS)";
                break;
        }

        if (_safetyActive)
        {
            target = 100; forced = true; fan.Alert = true;
            status = "SEGURANÇA → 100%";
        }

        if (target is null)
        {
            if (fan.Applied != null)
            {
                control.SetDefault();
                fan.Applied = null;
            }
            fan.TempUsed = null;
            fan.Status = status;
            return;
        }

        float goal = target.Value;
        if (!forced) goal = Math.Clamp(goal, Math.Min(st.MinPercent, st.MaxPercent), st.MaxPercent);
        goal = Math.Clamp(goal, fan.HwMin, fan.HwMax);

        float next;
        if (fan.Applied is null || forced || st.Mode == FanMode.Manual)
            next = goal;
        else
        {
            float diff = goal - fan.Applied.Value;
            next = fan.Applied.Value + Math.Clamp(diff, -st.RampDown * sec, st.RampUp * sec);
        }

        if (fan.Applied is null || Math.Abs(next - fan.Applied.Value) >= 0.5f || (next != fan.Applied && next == goal))
        {
            control.SetSoftware(next);
            fan.Applied = next;
        }
        fan.Status = status;
    }

    /// <summary>Devolve todas as ventoinhas ao controle da BIOS/driver (a thread continua rodando).</summary>
    public void RestoreAll()
    {
        if (!_opened) return;
        lock (_hwLock)
        {
            foreach (var fan in Fans)
            {
                try
                {
                    if (fan.Applied != null) fan.ControlSensor.Control?.SetDefault();
                    fan.Applied = null;
                }
                catch { }
            }
        }
    }

    /// <summary>Para a thread de hardware e devolve tudo à BIOS. Usado ao sair do programa ou do Windows.</summary>
    public void Shutdown()
    {
        _running = false;
        _wake.Set();
        var t = _thread;
        if (t != null && t != Thread.CurrentThread) t.Join(3000);
        RestoreAll();
    }

    public void Dispose()
    {
        if (!_opened) return;
        Shutdown();
        lock (_hwLock)
        {
            try { _pc.Close(); } catch { }
            _opened = false;
        }
    }
}
