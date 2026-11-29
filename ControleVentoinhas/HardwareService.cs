using LibreHardwareMonitor.Hardware;

namespace ControleVentoinhas;

public class FanChannel
{
    public required string Id { get; init; }
    public required ISensor ControlSensor { get; init; }
    public ISensor? RpmSensor { get; init; }
    public required FanInfo Info { get; init; }
    public bool IsGpu { get; init; }

    /// <summary>Último valor (%) aplicado; null = controle devolvido à BIOS/driver.</summary>
    public float? Applied { get; set; }
    public string Status { get; set; } = "";
    public bool Alert { get; set; }
    public float? TempUsed { get; set; }
    public DateTime IdentifyUntil { get; set; }
    internal int ZeroRpmMs;
    internal bool StopNotified;

    public float HwMin => ControlSensor.Control?.MinSoftwareValue ?? 0;
    public float HwMax => ControlSensor.Control?.MaxSoftwareValue ?? 100;
    public float? Rpm => RpmSensor?.Value;
}

public class TempSource
{
    public required string Id { get; init; }
    public required string Label { get; init; }
    public ISensor? Sensor { get; init; }
    public override string ToString() => Label;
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
    public ISensor? CpuTemp { get; private set; }
    public ISensor? GpuTemp { get; private set; }
    public bool SafetyActive { get; private set; }
    /// <summary>Quando true, todas as ventoinhas ficam com a BIOS (programa só monitora).</summary>
    public bool Paused { get; set; }

    public event Action? SafetyTriggered;
    public event Action<FanChannel>? FanStopped;

    bool _opened;
    List<IHardware> _all = new();

    static bool IsGpuHw(IHardware h) =>
        h.HardwareType is HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel;

    public void Open(AppConfig cfg)
    {
        _pc.Open();
        _opened = true;
        IEnumerable<IHardware> Walk(IHardware h) => new[] { h }.Concat(h.SubHardware.SelectMany(Walk));
        _all = _pc.Hardware.SelectMany(Walk).ToList();
        foreach (var hw in _all) hw.Update();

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
                Fans.Add(new FanChannel { Id = id, ControlSensor = ctl, RpmSensor = rpm, Info = info, IsGpu = isGpu });
            }
        }
        foreach (var p in cfg.Profiles)
            foreach (var f in Fans) AppConfig.SettingsIn(p, f.Id);
        cfg.Save();
    }

    public float? ReadTemp(string id)
    {
        float? cpu = CpuTemp?.Value, gpu = GpuTemp?.Value;
        return id switch
        {
            TempIds.Cpu => cpu,
            TempIds.Gpu => gpu,
            TempIds.Max => cpu is null ? gpu : gpu is null ? cpu : Math.Max(cpu.Value, gpu.Value),
            TempIds.Media => cpu is null ? gpu : gpu is null ? cpu : (cpu.Value + gpu.Value) / 2,
            _ => Temps.FirstOrDefault(t => t.Id == id)?.Sensor?.Value
        };
    }

    public string TempLabel(string id) => Temps.FirstOrDefault(t => t.Id == id)?.Label ?? "?";

    public void Update(AppConfig cfg)
    {
        foreach (var hw in _all)
        {
            try { hw.Update(); } catch { }
        }

        float cpuT = CpuTemp?.Value ?? 0, gpuT = GpuTemp?.Value ?? 0;
        float hottest = Math.Max(cpuT, gpuT);
        bool was = SafetyActive;
        if (!SafetyActive && hottest >= cfg.SafetyTemp) SafetyActive = true;
        else if (SafetyActive && hottest < cfg.SafetyTemp - cfg.SafetyHysteresis) SafetyActive = false;
        if (SafetyActive && !was) SafetyTriggered?.Invoke();

        foreach (var fan in Fans)
        {
            try { ApplyFan(fan, cfg); }
            catch (Exception ex) { fan.Status = "Erro: " + ex.Message; fan.Alert = true; }
            CheckStopped(fan, cfg);
        }
    }

    void CheckStopped(FanChannel fan, AppConfig cfg)
    {
        if (fan.RpmSensor == null) return;
        bool shouldSpin = fan.Applied is >= 30;
        if (shouldSpin && (fan.Rpm ?? 0) < 1)
        {
            fan.ZeroRpmMs += cfg.IntervalMs;
            if (fan.ZeroRpmMs >= 6000 && !fan.StopNotified && fan.Info.Visible)
            {
                fan.StopNotified = true;
                FanStopped?.Invoke(fan);
            }
        }
        else
        {
            fan.ZeroRpmMs = 0;
            if ((fan.Rpm ?? 0) > 0) fan.StopNotified = false;
        }
    }

    void ApplyFan(FanChannel fan, AppConfig cfg)
    {
        var control = fan.ControlSensor.Control!;
        var st = cfg.Settings(fan.Id);
        float? target = null;
        bool forced = false;
        string status;
        fan.Alert = false;

        if (DateTime.Now < fan.IdentifyUntil)
        {
            target = 100; forced = true; status = "Identificando…";
        }
        else if (Paused)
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
                    target = AppConfig.EvalCurve(st.Curve, fan.TempUsed.Value);
                    status = $"Curva · {t:0} °C";
                }
                break;
            default:
                status = "Automático (BIOS)";
                break;
        }

        if (SafetyActive)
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
            float sec = cfg.IntervalMs / 1000f;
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

    /// <summary>Devolve todas as ventoinhas ao controle da BIOS/driver.</summary>
    public void RestoreAll()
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

    public void Dispose()
    {
        if (!_opened) return;
        RestoreAll();
        try { _pc.Close(); } catch { }
        _opened = false;
    }
}
