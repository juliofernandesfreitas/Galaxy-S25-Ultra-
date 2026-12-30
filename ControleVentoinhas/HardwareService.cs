using System.Diagnostics;
using LibreHardwareMonitor.Hardware;

namespace ControleVentoinhas;

public class FanChannel
{
    public required string Id { get; init; }
    /// <summary>Posição desta ventoinha em <see cref="HardwareService.Fans"/> e em <see cref="HardwareSnapshot.Fans"/>.</summary>
    public required int Index { get; init; }
    public required ISensor ControlSensor { get; init; }
    /// <summary>Sensor de RPM. Pode aparecer depois: o chip da placa só "liga" o sensor de RPM depois das primeiras leituras.</summary>
    public ISensor? RpmSensor { get; internal set; }
    public required FanInfo Info { get; init; }
    public bool IsGpu { get; init; }

    // Estado de controle: só a thread de hardware lê e escreve estes campos.
    // A interface deve usar HardwareService.Latest (snapshot imutável).
    /// <summary>Último valor (%) aplicado; null = controle devolvido à BIOS/driver.</summary>
    internal float? Applied;
    internal string Status = "";
    internal bool Alert;
    internal int ZeroRpmMs;
    internal bool StopNotified;
    /// <summary>Temperatura suavizada e temperatura usada (histerese), por fonte.</summary>
    internal readonly Dictionary<string, float> Smoothed = new();
    internal readonly Dictionary<string, float> TempUsedBy = new();
    internal bool InZeroRpm;
    internal CalibrationRun? Calibration;
    internal volatile bool CalibrationRequested, CalibrationCancel;
    long _identifyUntilTicks;

    internal DateTime IdentifyUntil
    {
        get => new(Interlocked.Read(ref _identifyUntilTicks));
        set => Interlocked.Exchange(ref _identifyUntilTicks, value.Ticks);
    }

    public float HwMin => ControlSensor.Control?.MinSoftwareValue ?? 0;

    float? _lastGoodRpm;
    /// <summary>
    /// RPM sem leituras impossíveis (o chip da placa às vezes solta um pico falso, ex.: 18.692 RPM):
    /// acima do limite repete a última leitura boa. Limite: 1,6 × o máximo da calibração, ou 9.000 RPM.
    /// </summary>
    public float? SaneRpm()
    {
        float? v = RpmSensor?.Value;
        if (v is not float r || float.IsNaN(r)) return v;
        float limit = Info.Calibration is { MaxRpm: > 0 } c ? Math.Max(3000, c.MaxRpm * 1.6f) : 9000;
        if (r > limit || r < 0) return _lastGoodRpm;
        _lastGoodRpm = r;
        return r;
    }
    public float HwMax => ControlSensor.Control?.MaxSoftwareValue ?? 100;
}

public class TempSource
{
    public required string Id { get; init; }
    /// <summary>Nome mostrado (pode ser trocado pelo usuário na aba Sensores; só a thread da interface muda).</summary>
    public required string Label { get; set; }
    /// <summary>Nome automático, antes de o usuário renomear.</summary>
    public string DefaultLabel { get; init; } = "";
    public ISensor? Sensor { get; init; }
    /// <summary>Limite fixo informado pelo SSD (aviso/crítico), não uma leitura. Fica fora das listas e do gabinete.</summary>
    public bool IsLimit { get; init; }
    public override string ToString() => Label;
}

/// <summary>Estado de uma calibração em andamento (só a thread de hardware usa).</summary>
internal sealed class CalibrationRun
{
    public int Phase;          // 0 = 100% (medir máximo), 1 = descendo, 2 = subindo a partir de parada
    public float Percent = 100;
    public int ElapsedMs;      // tempo no passo atual
    public int TotalMs;
    public readonly List<float> Samples = new();
    public readonly FanCalibration Result = new();
}

/// <summary>Leitura de uma ventoinha num instante (imutável, pode ser lida de qualquer thread).</summary>
public sealed record FanReading(
    string Id, string Name, bool Visible, bool IsGpu,
    float? Rpm, float? Applied, float? ControlPercent, string Status, bool Alert,
    bool Calibrating = false, bool ZeroRpm = false);

/// <summary>
/// Saúde de um SSD/HD lida do SMART. Level: 0 = boa, 1 = atenção, 2 = crítica.
/// LifePercent é a vida útil que resta (100 = novo); WrittenTb é o total já gravado.
/// </summary>
public sealed record DiskHealth(string Id, string Name, float? LifePercent, float? WrittenTb, float? Temp,
    float? Spare, float? SpareThreshold, float? WarnTemp, int Level, string Reason)
{
    public string HealthText => Level switch { 2 => "Crítica", 1 => "Atenção", _ => "Boa" };
}

/// <summary>Tudo o que a interface (ou o servidor do celular) precisa mostrar, num instante. Imutável.</summary>
public sealed class HardwareSnapshot
{
    public required DateTime Time { get; init; }
    /// <summary>Tctl (ponto mais quente do processador): usado na segurança, nas curvas e nos testes.</summary>
    public required float? Cpu { get; init; }
    public required float? Gpu { get; init; }
    /// <summary>Temperatura do processador que aparece na tela (a escolhida em Configurações; sem leitura = Tctl).</summary>
    public float? CpuShown { get; init; }
    /// <summary>Nome curto do sensor mostrado: "Tctl", "CCD1" ou "Soquete".</summary>
    public string CpuShownName { get; init; } = "Tctl";
    public float? CpuDisplay => CpuShown ?? Cpu;
    public required bool SafetyActive { get; init; }
    public required bool Paused { get; init; }
#if WINDOWS
    public bool ControlFault { get; init; }
#endif
    public required string ActiveProfile { get; init; }
    /// <summary>Mesma ordem de <see cref="HardwareService.Fans"/>.</summary>
    public required FanReading[] Fans { get; init; }
    /// <summary>Temperaturas dos sensores reais que estão sendo lidos (id do sensor → °C).</summary>
    public required IReadOnlyDictionary<string, float?> Temps { get; init; }
    /// <summary>Sensores acima do limite de aviso agora (id do sensor).</summary>
    public IReadOnlyCollection<string> AlertsActive { get; init; } = Array.Empty<string>();
    /// <summary>Potência lida dos sensores (W): pacote do processador e placa de vídeo. null = o sensor não informa.</summary>
    public float? CpuW { get; init; }
    public float? GpuW { get; init; }
    /// <summary>Placa de vídeo: uso do limite de energia (%), quando ela não informa os watts.</summary>
    public float? GpuPowerPct { get; init; }
    /// <summary>Carga do processador e da placa de vídeo (%), para estimar os watts quando não há leitura.</summary>
    public float? CpuLoad { get; init; }
    public float? GpuLoad { get; init; }
    /// <summary>Frequência média dos núcleos do processador e do núcleo da placa de vídeo (MHz).</summary>
    public float? CpuClockMhz { get; init; }
    public float? GpuClockMhz { get; init; }
    public float? GpuMemClockMhz { get; init; }
    public float? GpuMemUsedMb { get; init; }
    public float? GpuMemTotalMb { get; init; }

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
    /// <summary>Temperatura da CPU mostrada na tela: auto, tctl, ccd ou socket.</summary>
    public string CpuShown { get; init; } = CpuChoice.Tctl;
    public float CpuOffset { get; init; }
    public required string ActiveProfile { get; init; }
    /// <summary>Ajustes do perfil ativo por ventoinha, com a curva já ordenada por temperatura.</summary>
    public required IReadOnlyDictionary<string, FanSettings> Fans { get; init; }
    /// <summary>Calibração de cada ventoinha (se houver).</summary>
    public required IReadOnlyDictionary<string, FanCalibration?> Calibrations { get; init; }
    /// <summary>Sensores com aviso de temperatura: id → (limite, ventoinhas em 100%).</summary>
    public required IReadOnlyDictionary<string, (float Limit, bool Full)> Alerts { get; init; }
    /// <summary>Sensores reais mostrados no gráfico de temperatura.</summary>
    public required IReadOnlyList<string> ChartTemps { get; init; }
    /// <summary>Sensores da placa-mãe para o medidor PLACA (sempre lidos, mesmo fora do gráfico).</summary>
    public IReadOnlyList<string> BoardTemps { get; init; } = Array.Empty<string>();

    public static ControlPlan From(AppConfig cfg, HardwareService hw) => From(cfg, hw.Fans, hw);

    static ControlPlan From(AppConfig cfg, IEnumerable<FanChannel> fans, HardwareService hw)
    {
        var dict = new Dictionary<string, FanSettings>();
        var cals = new Dictionary<string, FanCalibration?>();
        foreach (var f in fans)
        {
            var s = cfg.Settings(f.Id).Clone();
            foreach (var c in s.AllCurves()) c.Curve.Sort((a, b) => a.Temp.CompareTo(b.Temp));
            dict[f.Id] = s;
            cals[f.Id] = f.Info.Calibration;
        }
        var alerts = new Dictionary<string, (float, bool)>();
        foreach (var (id, p) in cfg.Sensors)
            if (p.AlertTemp is float lim) alerts[id] = (lim, p.AlertFullSpeed);
        var chart = new List<string>();
        foreach (var t in hw.Temps)
        {
            if (t.Sensor == null) continue;
            bool on = cfg.Sensors.TryGetValue(t.Id, out var sp) && sp.InChart is bool b ? b : hw.DefaultChartTemps.Contains(t);
            if (on) chart.Add(t.Id);
        }
        // Medidor PLACA: sensores da placa que não estão ocultos. As entradas "Auxiliar" (AUXTIN)
        // costumam não ter nada ligado, então só entram se o usuário deu um nome a elas.
        var board = hw.Temps.Where(t => t.Sensor != null && SensorNames.IsBoard(t.Sensor.Hardware) && !cfg.SensorHidden(t.Id)
                && (!t.DefaultLabel.Contains("AUXTIN") || (cfg.Sensors.TryGetValue(t.Id, out var bp) && !string.IsNullOrWhiteSpace(bp.Name))))
            .Select(t => t.Id).ToList();
        return new ControlPlan
        {
            IntervalMs = cfg.IntervalMs,
            SafetyTemp = cfg.SafetyTemp,
            SafetyHysteresis = cfg.SafetyHysteresis,
            CpuShown = CpuChoice.Normalize(cfg.CpuShown),
            CpuOffset = Math.Clamp(float.IsFinite(cfg.CpuOffset) ? cfg.CpuOffset : 0, -30, 30),
            ActiveProfile = cfg.ActiveProfile,
            Fans = dict,
            Calibrations = cals,
            Alerts = alerts,
            ChartTemps = chart,
            BoardTemps = board,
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
        IsStorageEnabled = true,
    };
    DateTime _lastStorage = DateTime.MinValue;

    public List<FanChannel> Fans { get; } = new();
    public List<TempSource> Temps { get; } = new();
    /// <summary>Sensores da placa-mãe que vão para o gráfico quando o usuário não escolheu (até 3).</summary>
    public List<TempSource> DefaultChartTemps { get; } = new();
    /// <summary>Nome da placa-mãe como o Windows informa.</summary>
    public string BoardName { get; private set; } = "";
    /// <summary>A placa-mãe foi achada mas o chip que lê as ventoinhas e sensores dela não respondeu.</summary>
    public bool BoardChipMissing { get; private set; }
    /// <summary>Tctl do processador (ponto mais quente). A segurança e as curvas usam sempre este.</summary>
    public ISensor? CpuTemp { get; private set; }
    /// <summary>Outras leituras do processador que dá para mostrar na tela (podem não existir).</summary>
    public ISensor? CpuCcd { get; private set; }
    public ISensor? CpuSocket { get; private set; }
    ISensor? _cpuShown;
    float _cpuOffset;
    string _cpuShownName = "Tctl";
    public ISensor? GpuTemp { get; private set; }
    /// <summary>Sensores usados no medidor de energia (podem não existir; aí a aba Energia estima pela carga).</summary>
    public ISensor? CpuPower { get; private set; }
    public ISensor? GpuPower { get; private set; }
    public ISensor? GpuPowerPct { get; private set; }
    public ISensor? CpuLoad { get; private set; }
    public ISensor? GpuLoad { get; private set; }
    /// <summary>Frequências (para o modo jogo do celular).</summary>
    ISensor[] _cpuClocks = Array.Empty<ISensor>();
    ISensor? _gpuClock;
    ISensor? _gpuMemClock, _gpuMemUsed, _gpuMemTotal;
    /// <summary>Saúde dos discos (SMART), atualizada a cada 5 minutos. Seguro de ler de qualquer thread.</summary>
    public IReadOnlyList<DiskHealth> Disks => _disks;
    volatile IReadOnlyList<DiskHealth> _disks = Array.Empty<DiskHealth>();
    DateTime _lastHealth = DateTime.MinValue;

    /// <summary>Última leitura publicada pela thread de hardware. Seguro de ler de qualquer thread.</summary>
    public HardwareSnapshot Latest => _latest;

    /// <summary>Quando true, todas as ventoinhas ficam com a BIOS (programa só monitora).</summary>
    /// <summary>Reforço do clima (pontos de %) somado às curvas nos dias quentes. Vem do <see cref="ClimaService"/>.</summary>
    public float ClimateBoost
    {
        get => _climateBoost;
        set => _climateBoost = float.IsFinite(value) ? Math.Clamp(value, 0, ClimaService.MaxBoostLimit) : 0;
    }
    volatile float _climateBoost;

    /// <summary>
    /// Silêncio (3.20): teto das ventoinhas em modo Curva (%), calculado do barulho medido pelo celular.
    /// 100 = sem teto. Acima de <see cref="NoiseRelease"/> °C (processador ou placa de vídeo) o teto é ignorado.
    /// A segurança e os avisos de temperatura continuam mandando em 100%.
    /// </summary>
    public float NoiseCap
    {
        get => _noiseCap;
        set => _noiseCap = float.IsFinite(value) ? Math.Clamp(value, 0, 100) : 100;
    }
    volatile float _noiseCap = 100;
    public float NoiseRelease { get => _noiseRelease; set => _noiseRelease = float.IsFinite(value) ? Math.Clamp(value, 50, 100) : 80; }
    volatile float _noiseRelease = 80;
    /// <summary>true = o teto de barulho está valendo agora (não liberado pelo calor).</summary>
    public bool NoiseCapActive => _noiseCap < 99.5f && !_noiseReleased;
    public bool NoiseReleased => _noiseReleased;
    volatile bool _noiseReleased;

    // Todas as ventoinhas presas num % (medição do barulho e teste de resfriamento). Expira sozinho.
    long _holdUntilTicks;
    volatile float _holdPct;
    volatile string _holdLabel = "";

    /// <summary>
    /// Prende todas as ventoinhas controláveis num % por um tempo (null = solta agora).
    /// Expira sozinho, para nunca ficar preso se o celular cair. A segurança continua valendo.
    /// </summary>
    public void Hold(float? percent, TimeSpan duration, string label)
    {
        if (percent is float p && float.IsFinite(p))
        {
            _holdPct = Math.Clamp(p, 0, 100);
            _holdLabel = label;
            Interlocked.Exchange(ref _holdUntilTicks, DateTime.UtcNow.Add(duration).Ticks);
        }
        else Interlocked.Exchange(ref _holdUntilTicks, 0);
        RequestUpdate();
    }

    /// <summary>% em que as ventoinhas estão presas agora (null = nenhum).</summary>
    public float? HoldPercent => DateTime.UtcNow.Ticks < Interlocked.Read(ref _holdUntilTicks) ? _holdPct : null;

    public bool Paused
    {
        get => _paused;
        set { _paused = value; RequestUpdate(); }
    }

    /// <summary>Quando true, lê todos os sensores (aba Sensores aberta), não só os usados.</summary>
    public bool ReadAllSensors
    {
        get => _readAll;
        set { if (_readAll == value) return; _readAll = value; _usedFor = null; RequestUpdate(); }
    }

    // Todos os eventos abaixo disparam na thread de hardware. Quem mexe na interface deve usar BeginInvoke.
    public event Action? SafetyTriggered;
    public event Action<FanChannel>? FanStopped;
    public event Action<HardwareSnapshot>? Updated;
    /// <summary>Um sensor passou do limite de aviso (id do sensor, temperatura).</summary>
    public event Action<string, float>? SensorAlert;
    /// <summary>Calibração terminou: resultado, ou null se foi cancelada.</summary>
    public event Action<FanChannel, FanCalibration?, string>? CalibrationFinished;

    // Uma só thread conversa com o hardware de cada vez (leitura, SetSoftware, SetDefault).
    readonly object _hwLock = new();
    readonly AutoResetEvent _wake = new(false);
    readonly Dictionary<string, TempSource> _tempById = new();

    volatile HardwareSnapshot _latest = null!;
    volatile ControlPlan? _plan;
    volatile bool _paused, _running, _readAll;
    Thread? _thread;
    bool _opened, _safetyActive;
    List<IHardware> _all = new();

    // Só a thread de hardware usa:
    volatile ControlPlan? _usedFor;
    IHardware[] _used = Array.Empty<IHardware>();
    TempSource[] _usedTemps = Array.Empty<TempSource>();
    readonly HashSet<string> _alertsActive = new();
    bool _alertForcing;

    static bool IsGpuHw(IHardware h) =>
        h.HardwareType is HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel;

#if WINDOWS
    internal bool Preview { get; private init; }

    // Teste integrado: mantém os bloqueios do modo de prévia mesmo com sensores reais.
    internal static HardwareService ReadOnlyPreview(AppConfig cfg)
    {
        if (AppConfig.FolderOverride == null) throw new InvalidOperationException();
        var hw = new HardwareService { Preview = true };
        try { hw.OpenCore(cfg); return hw; }
        catch { hw.Dispose(); throw; }
    }

    internal static HardwareService Offline(AppConfig cfg)
    {
        var hw = new HardwareService { Preview = true };
        hw._latest = hw.BuildSnapshot(ControlPlan.From(cfg, hw));
        return hw;
    }
#endif

    public void Open(AppConfig cfg)
    {
#if WINDOWS
        if (Preview) throw new InvalidOperationException();
#endif
        OpenCore(cfg);
    }

    void OpenCore(AppConfig cfg)
    {
#if WINDOWS
        _opened = true; // Dispose também tenta fechar uma abertura parcial.
        StartupLog.Run("LibreHardwareMonitor.Open", _pc.Open);
#else
        _pc.Open();
        _opened = true;
#endif
        IEnumerable<IHardware> Walk(IHardware h) => new[] { h }.Concat(h.SubHardware.SelectMany(Walk));
        // O chip da placa-mãe (SuperIO) só é achado se nenhum outro programa estiver usando o barramento
        // naquele instante (programa antigo aberto, HWiNFO, Armoury Crate...). Tenta de novo algumas vezes.
        for (int i = 0; i < 4 && !_pc.Hardware.SelectMany(Walk).Any(h => h.HardwareType == HardwareType.SuperIO); i++)
        {
            Thread.Sleep(800);
            try { _pc.IsMotherboardEnabled = false; _pc.IsMotherboardEnabled = true; } catch { }
        }
        _all = _pc.Hardware.SelectMany(Walk).ToList();
        BoardChipMissing = _all.Any(h => h.HardwareType == HardwareType.Motherboard) && !_all.Any(h => h.HardwareType == HardwareType.SuperIO);
        foreach (var hw in _all)
        {
#if WINDOWS
            try { StartupLog.Run("sensor." + hw.HardwareType, hw.Update); }
            catch { } // já registrado, a leitura inicial é opcional
#else
            try { hw.Update(); } catch { }
#endif
        }
        BoardName = _all.FirstOrDefault(h => h.HardwareType == HardwareType.Motherboard)?.Name ?? "";

        var cpu = _all.FirstOrDefault(h => h.HardwareType == HardwareType.Cpu);
        CpuTemp = cpu?.Sensors.FirstOrDefault(s => s.SensorType == SensorType.Temperature && s.Name.Contains("Tctl"))
               ?? cpu?.Sensors.FirstOrDefault(s => s.SensorType == SensorType.Temperature && s.Name.Contains("Package"))
               ?? cpu?.Sensors.FirstOrDefault(s => s.SensorType == SensorType.Temperature);
        // CCD1 (Tdie): o sensor do chip dos núcleos. Soquete: o sensor da placa-mãe embaixo da CPU,
        // que é o "CPU" do Armoury Crate / BIOS da ASUS (lê mais baixo e muda mais devagar que o Tctl).
        CpuCcd = cpu?.Sensors.FirstOrDefault(s => s.SensorType == SensorType.Temperature && s.Name.StartsWith("CCD1", StringComparison.Ordinal))
              ?? cpu?.Sensors.FirstOrDefault(s => s.SensorType == SensorType.Temperature && s.Name.StartsWith("CCD", StringComparison.Ordinal) && s.Name.Contains("Tdie"));
        var board = _all.Where(SensorNames.IsBoard).ToList();
        CpuSocket = board.Where(h => h.HardwareType == HardwareType.EmbeddedController)
                        .SelectMany(h => h.Sensors).FirstOrDefault(s => s.SensorType == SensorType.Temperature && s.Name == "CPU")
                 ?? board.SelectMany(h => h.Sensors).FirstOrDefault(s => s.SensorType == SensorType.Temperature
                        && SensorNames.Friendly(s.Hardware, s).StartsWith("Placa-mãe: Soquete da CPU", StringComparison.Ordinal));
        var gpu = _all.FirstOrDefault(IsGpuHw);
        GpuTemp = gpu?.Sensors.FirstOrDefault(s => s.SensorType == SensorType.Temperature && s.Name == "GPU Core")
               ?? gpu?.Sensors.FirstOrDefault(s => s.SensorType == SensorType.Temperature);
        // Energia: ficam no mesmo hardware que já é lido para as temperaturas de CPU e GPU (não custa leitura a mais).
        CpuPower = cpu?.Sensors.FirstOrDefault(s => s.SensorType == SensorType.Power && (s.Name == "Package" || s.Name == "CPU Package"))
                ?? cpu?.Sensors.FirstOrDefault(s => s.SensorType == SensorType.Power && s.Name.Contains("Package"));
        CpuLoad = cpu?.Sensors.FirstOrDefault(s => s.SensorType == SensorType.Load && s.Name == "CPU Total");
        GpuPower = gpu?.Sensors.FirstOrDefault(s => s.SensorType == SensorType.Power && s.Name == "GPU Board Power")
                ?? gpu?.Sensors.FirstOrDefault(s => s.SensorType == SensorType.Power && (s.Name == "GPU Package" || s.Name == "GPU Power"))
                ?? gpu?.Sensors.FirstOrDefault(s => s.SensorType == SensorType.Power);
        GpuPowerPct = gpu?.Sensors.FirstOrDefault(s => s.SensorType == SensorType.Load && s.Name == "GPU Board Power")
                   ?? gpu?.Sensors.FirstOrDefault(s => s.SensorType == SensorType.Load && s.Name == "GPU Power");
        GpuLoad = gpu?.Sensors.FirstOrDefault(s => s.SensorType == SensorType.Load && s.Name == "GPU Core")
               ?? gpu?.Sensors.FirstOrDefault(s => s.SensorType == SensorType.Load && s.Name == "D3D 3D");
        _cpuClocks = cpu?.Sensors.Where(s => s.SensorType == SensorType.Clock && s.Name.StartsWith("Core #", StringComparison.Ordinal)).ToArray() ?? Array.Empty<ISensor>();
        if (_cpuClocks.Length == 0)
            _cpuClocks = cpu?.Sensors.Where(s => s.SensorType == SensorType.Clock && s.Name.Contains("Core", StringComparison.OrdinalIgnoreCase)).Take(1).ToArray() ?? Array.Empty<ISensor>();
        _gpuClock = gpu?.Sensors.FirstOrDefault(s => s.SensorType == SensorType.Clock && s.Name == "GPU Core")
                 ?? gpu?.Sensors.FirstOrDefault(s => s.SensorType == SensorType.Clock && s.Name != "GPU Memory");
        // Memória da placa (VRAM): clock e quanto está em uso (MB). Placas só com D3D informam só o usado.
        _gpuMemClock = gpu?.Sensors.FirstOrDefault(s => s.SensorType == SensorType.Clock && s.Name == "GPU Memory");
        _gpuMemUsed = gpu?.Sensors.FirstOrDefault(s => s.SensorType == SensorType.SmallData && s.Name == "GPU Memory Used")
                   ?? gpu?.Sensors.FirstOrDefault(s => s.SensorType == SensorType.SmallData && s.Name == "D3D Dedicated Memory Used");
        _gpuMemTotal = gpu?.Sensors.FirstOrDefault(s => s.SensorType == SensorType.SmallData && s.Name == "GPU Memory Total");

        Temps.Add(new TempSource { Id = TempIds.Cpu, Label = "★ Processador (CPU)" });
        Temps.Add(new TempSource { Id = TempIds.Gpu, Label = "★ Placa de vídeo (GPU)" });
        Temps.Add(new TempSource { Id = TempIds.Max, Label = "★ A maior entre CPU e GPU" });
        Temps.Add(new TempSource { Id = TempIds.Media, Label = "★ Média entre CPU e GPU" });
        foreach (var hw in _all)
        {
            foreach (var s in hw.Sensors.Where(s => s.SensorType == SensorType.Temperature))
            {
                string label = SensorNames.Friendly(hw, s);
                Temps.Add(new TempSource { Id = s.Identifier.ToString(), Label = label, DefaultLabel = label, Sensor = s, IsLimit = SensorNames.IsLimit(hw, s) });
            }
        }
        foreach (var t in Temps) _tempById.TryAdd(t.Id, t);
        // Entradas "Auxiliar" (AUXTIN) muitas vezes não têm nada ligado e mostram valores sem sentido: ficam fora do padrão.
        DefaultChartTemps.AddRange(Temps.Where(t => t.Sensor != null && SensorNames.IsBoard(t.Sensor.Hardware) && !t.DefaultLabel.Contains("AUXTIN")).Take(3));
        // Uma temperatura por SSD/HD (a principal) também entra no gráfico padrão.
        DefaultChartTemps.AddRange(Temps.Where(t => t.Sensor?.Hardware.HardwareType == HardwareType.Storage && !t.IsLimit)
            .GroupBy(t => t.Sensor!.Hardware).Select(g => g.FirstOrDefault(t => t.DefaultLabel.EndsWith(": Temperatura")) ?? g.First()));
        ApplySensorNames(cfg);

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
#if WINDOWS
        if (!Preview)
#endif
        cfg.Save();

        _plan = ControlPlan.From(cfg, this);
        lock (_hwLock)
        {
            RefreshUsed(_plan);
            _latest = BuildSnapshot(_plan);
        }
    }

    /// <summary>Aplica os nomes que o usuário deu aos sensores (thread da interface).</summary>
    public void ApplySensorNames(AppConfig cfg)
    {
        foreach (var t in Temps)
        {
            if (t.Sensor == null) continue;
            t.Label = cfg.Sensors.TryGetValue(t.Id, out var p) && !string.IsNullOrWhiteSpace(p.Name) ? p.Name!.Trim() : t.DefaultLabel;
        }
    }

    // ================= Thread de hardware =================

    /// <summary>Começa a ler sensores e controlar as ventoinhas numa thread própria.</summary>
    public void Start(ControlPlan plan)
    {
#if WINDOWS
        if (Preview || !_opened) throw new InvalidOperationException();
#endif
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

    /// <summary>Começa a calibração automática da ventoinha (leva cerca de 1 a 2 minutos).</summary>
    public bool StartCalibration(FanChannel fan)
    {
        if (fan.RpmSensor == null) return false;
        fan.CalibrationCancel = false;
        fan.CalibrationRequested = true;
        RequestUpdate();
        return true;
    }

    public void CancelCalibration(FanChannel fan)
    {
        fan.CalibrationCancel = true;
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

#if WINDOWS
            try
            {
                _controlFault = false;
                Step(plan, dtMs);
            }
            catch (Exception ex)
            {
                _controlFault = true;
                RestoreAll();
                ReportFault("hardware.ciclo", ex);
            }
            if (_controlFault) PublishFault(plan);
#else
            try { Step(plan, dtMs); } catch { }
#endif

            int wait = plan.IntervalMs - (int)(clock.ElapsedMilliseconds - now);
            if (wait > 0) _wake.WaitOne(wait);
        }
    }

    void Step(ControlPlan plan, int dtMs)
    {
        bool safetyStarted = false;
        List<FanChannel>? stopped = null;
        List<(string id, float t)>? alerts = null;
        List<(FanChannel f, FanCalibration? r, string msg)>? calDone = null;
        HardwareSnapshot snap;

        lock (_hwLock)
        {
            if (!_running) return;
            if (!ReferenceEquals(plan, _usedFor)) RefreshUsed(plan);

            // SSD/HD: a leitura (SMART) é mais lenta e a temperatura muda devagar; a cada 10 s basta.
            bool storageNow = DateTime.UtcNow - _lastStorage >= TimeSpan.FromSeconds(10);
            if (storageNow) _lastStorage = DateTime.UtcNow;
            foreach (var hw in _used)
            {
                if (hw.HardwareType == HardwareType.Storage && !storageNow) continue;
#if WINDOWS
                try { hw.Update(); }
                catch (Exception ex)
                {
                    // Não usar a última temperatura como se fosse uma amostra nova.
                    _controlFault = true;
                    RestoreAll();
                    ReportFault("sensor." + hw.HardwareType, ex);
                    return;
                }
#else
                try { hw.Update(); } catch { }
#endif
            }

            if (++_rpmLookupTick % 5 == 1 && FindMissingRpmSensors()) _usedFor = null;

            // Saúde dos discos (SMART): muda devagar; uma vez logo no começo e depois a cada 5 minutos.
            if (DateTime.UtcNow - _lastHealth >= TimeSpan.FromMinutes(5))
            {
                _lastHealth = DateTime.UtcNow;
                ReadDiskHealth();
            }

#if WINDOWS
            if (!ValidThermals(CpuTemp?.Value, GpuTemp?.Value, GpuTemp != null || Fans.Any(f => f.IsGpu)))
            {
                _controlFault = true;
                RestoreAll();
                ReportFault("temperatura.indisponivel");
                return;
            }
#endif
            float cpuT = CpuTemp?.Value ?? 0, gpuT = GpuTemp?.Value ?? 0;
            float hottest = Math.Max(cpuT, gpuT);
            bool was = _safetyActive;
            if (!_safetyActive && hottest >= plan.SafetyTemp) _safetyActive = true;
            else if (_safetyActive && hottest < plan.SafetyTemp - plan.SafetyHysteresis) _safetyActive = false;
            safetyStarted = _safetyActive && !was;
            // Silêncio: libera o teto quando esquenta, volta 5 °C abaixo
            if (!_noiseReleased && hottest >= _noiseRelease) _noiseReleased = true;
            else if (_noiseReleased && hottest < _noiseRelease - 5) _noiseReleased = false;

            // Avisos por sensor (VRM, chipset...): liga no limite, desliga 3 °C abaixo.
            _alertForcing = false;
            foreach (var (id, (limit, full)) in plan.Alerts)
            {
                float? t = ReadTemp(id);
                if (t is not float v || float.IsNaN(v)) continue;
                bool on = _alertsActive.Contains(id);
                if (!on && v >= limit) { _alertsActive.Add(id); (alerts ??= new()).Add((id, v)); on = true; }
                else if (on && v < limit - 3) { _alertsActive.Remove(id); on = false; }
                if (on && full) _alertForcing = true;
            }
            _alertsActive.RemoveWhere(id => !plan.Alerts.ContainsKey(id));

            float sec = dtMs / 1000f;
            foreach (var fan in Fans)
            {
                var st = plan.Fans.TryGetValue(fan.Id, out var s) ? s : AppConfig.DefaultFor(plan.ActiveProfile, fan.IsGpu);
                var cal = plan.Calibrations.GetValueOrDefault(fan.Id);
                try
                {
                    if (!StepCalibration(fan, plan, dtMs, out var done))
                        ApplyFan(fan, st, cal, sec);
                    if (done != null) (calDone ??= new()).Add(done.Value);
                }
                catch (Exception ex)
                {
                    fan.Status = "Erro: " + ex.Message; fan.Alert = true;
#if WINDOWS
                    _controlFault = true;
                    RestoreAll();
                    ReportFault("ventoinha.controle", ex);
                    return;
#endif
                }
                if (CheckStopped(fan, cal, dtMs)) (stopped ??= new()).Add(fan);
            }

            snap = BuildSnapshot(plan);
            _latest = snap;
        }

        // Eventos fora do lock, para quem ouvir não travar o hardware.
        if (safetyStarted) Raise(() => SafetyTriggered?.Invoke());
        if (stopped != null) foreach (var f in stopped) Raise(() => FanStopped?.Invoke(f));
        if (alerts != null) foreach (var (id, t) in alerts) Raise(() => SensorAlert?.Invoke(id, t));
        if (calDone != null) foreach (var (f, r, m) in calDone) Raise(() => CalibrationFinished?.Invoke(f, r, m));
        Raise(() => Updated?.Invoke(snap));
    }

    int _rpmLookupTick;

    /// <summary>
    /// Na placa-mãe (chip Nuvoton) o LibreHardwareMonitor só cria os sensores de RPM depois que eles
    /// leem um valor; se o programa procurou antes disso, a ventoinha ficava sem RPM. Procura de novo
    /// de tempos em tempos. Retorna true se achou algum.
    /// </summary>
    bool FindMissingRpmSensors()
    {
        bool found = false;
        foreach (var fan in Fans)
        {
            if (fan.RpmSensor != null && fan.RpmSensor.Value != null) continue;
            var fanSensors = fan.ControlSensor.Hardware.Sensors.Where(s => s.SensorType == SensorType.Fan).ToList();
            var rpm = fanSensors.FirstOrDefault(f => f.Index == fan.ControlSensor.Index)
                      ?? (fanSensors.Count == 1 ? fanSensors[0] : null);
            if (rpm != null && !ReferenceEquals(rpm, fan.RpmSensor)) { fan.RpmSensor = rpm; found = true; }
        }
        return found;
    }

    static void Raise(Action a)
    {
        try { a(); } catch { }
    }

    /// <summary>
    /// Descobre quais hardwares precisam ser lidos: os que têm CPU/GPU principal, as ventoinhas,
    /// as temperaturas usadas nas curvas do perfil ativo, nos avisos e no gráfico. O resto não é atualizado.
    /// </summary>
    void RefreshUsed(ControlPlan plan)
    {
        var sensors = new List<ISensor>();
        if (CpuTemp != null) sensors.Add(CpuTemp);
        (_cpuShown, _cpuShownName) = ShownCpu(plan.CpuShown);
        _cpuOffset = plan.CpuOffset;
        if (_cpuShown != null) sensors.Add(_cpuShown);
        if (GpuTemp != null) sensors.Add(GpuTemp);
        foreach (var e in new[] { CpuPower, GpuPower, GpuPowerPct, CpuLoad, GpuLoad, _gpuClock, _gpuMemClock, _gpuMemUsed, _gpuMemTotal })
            if (e != null) sensors.Add(e);
        sensors.AddRange(_cpuClocks);
        foreach (var f in Fans)
        {
            sensors.Add(f.ControlSensor);
            if (f.RpmSensor != null) sensors.Add(f.RpmSensor);
        }
        var ids = new List<string>(plan.ChartTemps);
        ids.AddRange(plan.BoardTemps);
        foreach (var st in plan.Fans.Values)
            foreach (var c in st.AllCurves()) ids.Add(c.TempSource);
        ids.AddRange(plan.Alerts.Keys);

        var temps = new List<TempSource>();
        if (_readAll) temps.AddRange(Temps.Where(t => t.Sensor != null));
        else
            foreach (var id in ids)
                if (_tempById.TryGetValue(id, out var t) && t.Sensor != null && !temps.Contains(t))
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
                f.SaneRpm(), f.Applied, f.ControlSensor.Value, f.Status, f.Alert,
                f.Calibration != null, f.InZeroRpm);
        var temps = new Dictionary<string, float?>(_usedTemps.Length);
        foreach (var t in _usedTemps) temps[t.Id] = t.Sensor!.Value;
        return new HardwareSnapshot
        {
            Time = DateTime.Now,
            Cpu = CpuTemp?.Value,
            CpuShown = Sane(_cpuShown?.Value) is float shown ? shown + _cpuOffset : CpuTemp?.Value + _cpuOffset,
            CpuShownName = (Sane(_cpuShown?.Value) != null ? _cpuShownName : "Tctl") + OffsetText(_cpuOffset),
            Gpu = GpuTemp?.Value,
            SafetyActive = _safetyActive || _alertForcing,
            Paused = _paused,
            ActiveProfile = plan.ActiveProfile,
            Fans = fans,
            Temps = temps,
            AlertsActive = _alertsActive.ToArray(),
            CpuW = CpuPower?.Value,
            GpuW = GpuPower?.Value,
            GpuPowerPct = GpuPowerPct?.Value,
            CpuLoad = CpuLoad?.Value,
            GpuLoad = GpuLoad?.Value,
            CpuClockMhz = AvgClock(),
            GpuClockMhz = _gpuClock?.Value is float gc && gc > 0 ? gc : null,
            GpuMemClockMhz = _gpuMemClock?.Value is float mc && mc > 0 ? mc : null,
            GpuMemUsedMb = _gpuMemUsed?.Value,
            GpuMemTotalMb = _gpuMemTotal?.Value is float mt && mt > 0 ? mt : null,
        };
    }

    /// <summary>Qual sensor aparece como "CPU" na tela. Sem o sensor pedido, mostra o Tctl.</summary>
    public (ISensor? Sensor, string Name) ShownCpu(string choice) => CpuChoice.Normalize(choice) switch
    {
        CpuChoice.Tctl => (CpuTemp, "Tctl"),
        CpuChoice.Ccd when CpuCcd != null => (CpuCcd, "CCD1"),
        CpuChoice.Socket when CpuSocket != null => (CpuSocket, "Soquete"),
        _ => (CpuTemp, "Tctl"),
    };

    static string OffsetText(float o) => Math.Abs(o) < 0.05f ? "" : (o > 0 ? " +" : " −") + Math.Abs(o).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Leitura com sentido (o soquete às vezes vem 0 ou -128 quando o chip da placa falha).</summary>
    static float? Sane(float? v) => v is float f && !float.IsNaN(f) && f is > 5 and < 115 ? f : null;

    float? AvgClock()
    {
        float sum = 0; int n = 0;
        foreach (var c in _cpuClocks) if (c.Value is float v && v > 0 && !float.IsNaN(v)) { sum += v; n++; }
        return n > 0 ? sum / n : null;
    }

    // ================= Saúde dos discos =================

    /// <summary>Lê o SMART de todos os SSD/HD (dentro da trava do hardware) e monta a lista de saúde.</summary>
    void ReadDiskHealth()
    {
        var list = new List<DiskHealth>();
        foreach (var hw in _all.Where(h => h.HardwareType == HardwareType.Storage))
        {
            try
            {
                if (!_used.Contains(hw)) hw.Update();
                list.Add(DiskHealthOf(hw));
            }
            catch { }
        }
        _disks = list;
    }

    internal static DiskHealth DiskHealthOf(IHardware hw)
    {
        ISensor? Find(SensorType t, params string[] names) =>
            hw.Sensors.FirstOrDefault(s => s.SensorType == t && names.Any(n => s.Name.Equals(n, StringComparison.OrdinalIgnoreCase)))
            ?? hw.Sensors.FirstOrDefault(s => s.SensorType == t && names.Any(n => s.Name.Contains(n, StringComparison.OrdinalIgnoreCase)));
        static float? Ok(ISensor? s) => s?.Value is float v && !float.IsNaN(v) && !float.IsInfinity(v) ? v : null;

        // NVMe: "Percentage Used" (quanto da vida já foi usado). SATA: "Remaining Life".
        float? life = Ok(Find(SensorType.Level, "Remaining Life"));
        if (life == null && Ok(Find(SensorType.Level, "Percentage Used")) is float used) life = Math.Max(0, 100 - used);
        if (life is float l) life = Math.Clamp(l, 0, 100);
        float? writtenGb = Ok(Find(SensorType.Data, "Data Written", "Total Bytes Written", "Host Writes", "Written"));
        float? spare = Ok(Find(SensorType.Level, "Available Spare"));
        var thrSensor = hw.Sensors.FirstOrDefault(s => s.SensorType == SensorType.Level && s.Name.Contains("Spare Threshold", StringComparison.OrdinalIgnoreCase));
        float? thr = Ok(thrSensor);
        if (spare != null && thrSensor != null && Find(SensorType.Level, "Available Spare") == thrSensor) spare = null;
        var temps = hw.Sensors.Where(s => s.SensorType == SensorType.Temperature).ToList();
        float? warn = Ok(temps.FirstOrDefault(s => s.Name.StartsWith("Warning Temp", StringComparison.OrdinalIgnoreCase)));
        float? temp = temps.Where(s => !SensorNames.IsLimit(hw, s)).Select(Ok).Where(v => v is > 0 and < 150).DefaultIfEmpty(null).Max();

        int level = 0; string reason = "";
        if (life is float lf && lf < 10) { level = 2; reason = $"vida útil em {lf:0}%"; }
        else if (spare is float sp && thr is float th && th > 0 && sp < th) { level = 2; reason = $"reserva de blocos em {sp:0}% (mínimo {th:0}%)"; }
        else if (life is float lf2 && lf2 < 25) { level = 1; reason = $"vida útil em {lf2:0}%"; }
        else if (temp is float t && t >= (warn is float w && w > 40 ? w : 70)) { level = 1; reason = $"temperatura alta ({t:0} °C)"; }
        return new DiskHealth(hw.Identifier.ToString(), hw.Name, life, writtenGb is float gb ? gb / 1000f : null, temp, spare, thr, warn, level, reason);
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
    static bool CheckStopped(FanChannel fan, FanCalibration? cal, int dtMs)
    {
        if (fan.RpmSensor == null || fan.Calibration != null) return false;
        float rpm = fan.RpmSensor.Value ?? 0;
        float spinAt = cal != null ? Math.Max(cal.StopPercent + 10, 20) : 30;
        bool shouldSpin = fan.Applied is float a && a >= spinAt && !fan.InZeroRpm;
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

    /// <summary>Temperatura de uma fonte depois da suavização (média móvel exponencial) e da histerese.</summary>
    float? CurveTemp(FanChannel fan, string source, FanSettings st, float sec)
    {
        var raw = ReadTemp(source);
        if (raw is not float t || !float.IsFinite(t)) return null;
        if (st.SmoothingSec > 0.1f && fan.Smoothed.TryGetValue(source, out var prev))
        {
            float alpha = 1 - MathF.Exp(-sec / st.SmoothingSec);
            // Subidas grandes (mais de 8 °C acima da média) entram mais rápido: suaviza picos, não esconde aquecimento real.
            if (t - prev > 8) alpha = Math.Max(alpha, 0.5f);
            t = prev + alpha * (t - prev);
        }
        fan.Smoothed[source] = t;

        // Histerese: sobe na hora, só desce depois de cair X °C
        if (!fan.TempUsedBy.TryGetValue(source, out var used) || t > used || t <= used - st.Hysteresis)
            fan.TempUsedBy[source] = used = t;
        return used;
    }

    void ApplyFan(FanChannel fan, FanSettings st, FanCalibration? cal, float sec)
    {
        var control = fan.ControlSensor.Control!;
        float? target = null;
        bool forced = false, zero = false;
        string status;
        fan.Alert = false;

        if (DateTime.Now < fan.IdentifyUntil)
        {
            target = 100; forced = true; status = "Identificando…";
        }
        else if (HoldPercent is float hold)
        {
            target = hold; forced = true; status = _holdLabel + $" · {hold:0}%";
        }
        else if (_paused)
        {
            status = "Pausado (BIOS)";
        }
        else switch (st.Mode)
        {
            case FanMode.Manual:
                target = Math.Max(st.ManualPercent, AppConfig.MinManualPercent);
                status = "Manual";
                break;
            case FanMode.Curva:
                float best = -1; string? bestLabel = null; float bestTemp = 0;
                bool missing = false;
                float hottestVsZero = float.NegativeInfinity;
                foreach (var c in st.AllCurves())
                {
                    var t = CurveTemp(fan, c.TempSource, st, sec);
                    if (t is not float v) { missing = true; continue; }
                    float p = AppConfig.EvalSortedCurve(c.Curve, v);
                    if (p > best) { best = p; bestTemp = v; bestLabel = c.TempSource; }
                    hottestVsZero = Math.Max(hottestVsZero, v);
                }
                if (missing && best < 0)
                {
                    target = 100; forced = true; fan.Alert = true;
                    status = "Sensor indisponível → 100%";
                    break;
                }
                if (missing) { fan.Alert = true; }

                // Modo 0 RPM: para abaixo do limite, volta a girar 3 °C acima dele.
                if (st.ZeroRpmBelow is float z && !missing)
                {
                    if (!fan.InZeroRpm && hottestVsZero < z) fan.InZeroRpm = true;
                    else if (fan.InZeroRpm && hottestVsZero >= z + 3) fan.InZeroRpm = false;
                }
                else fan.InZeroRpm = false;

                if (fan.InZeroRpm)
                {
                    target = 0; zero = true;
                    status = $"Parada (0 RPM) · {hottestVsZero:0} °C";
                }
                else
                {
                    float boost = _climateBoost;
                    target = boost > 0 ? Math.Min(100, best + boost) : best;
                    string who = st.ExtraCurves.Count > 0 ? ShortLabel(bestLabel!) + " " : "";
                    string quiet = "";
                    float cap = _noiseCap;
                    if (cap < 99.5f && !missing)
                    {
                        if (_noiseReleased) quiet = " · silêncio liberado (quente)";
                        else if (target > cap) { target = cap; quiet = $" · silêncio ≤{cap:0}%"; }
                    }
                    status = $"Curva · {who}{bestTemp:0} °C" + (boost > 0 ? $" · clima +{boost:0}%" : "") + quiet + (missing ? " · sensor faltando" : "");
                }
                break;
            default:
                status = "Automático (BIOS)";
                break;
        }
        if (st.Mode != FanMode.Curva || _paused) fan.InZeroRpm = false;

        if (_safetyActive || _alertForcing)
        {
            target = 100; forced = true; fan.Alert = true; zero = false; fan.InZeroRpm = false;
            status = _safetyActive ? "SEGURANÇA → 100%" : "AVISO DE TEMPERATURA → 100%";
        }

        if (target is null)
        {
            if (fan.Applied != null)
            {
                control.SetDefault();
                fan.Applied = null;
            }
            fan.TempUsedBy.Clear();
            fan.Smoothed.Clear();
            fan.Status = status;
            return;
        }

        float goal = target.Value;
        if (!forced && !zero) goal = Math.Clamp(goal, Math.Min(st.MinPercent, st.MaxPercent), st.MaxPercent);
        goal = Math.Clamp(goal, fan.HwMin, fan.HwMax);

        float next;
        if (fan.Applied is null || forced || zero || st.Mode == FanMode.Manual)
            next = goal;
        else
        {
            float diff = goal - fan.Applied.Value;
            next = fan.Applied.Value + Math.Clamp(diff, -st.RampDown * sec, st.RampUp * sec);
        }

        // Saindo de parada: dá um "empurrão" para a ventoinha conseguir voltar a girar.
        float kick = cal != null ? cal.StartPercent + 5 : 35;
        if (!zero && next > 0 && fan.Applied is float a0 && a0 < kick && (fan.RpmSensor?.Value ?? 1) < 1)
            next = Math.Max(next, Math.Min(kick, 100));

        if (fan.Applied is null || Math.Abs(next - fan.Applied.Value) >= 0.5f || (next != fan.Applied && next == goal))
        {
            if (!float.IsFinite(next)) throw new InvalidOperationException();
            fan.Applied = next; // Se a escrita falhar no meio, RestoreAll ainda tentará SetDefault.
            control.SetSoftware(next);
        }
        fan.Status = status;
    }

    string ShortLabel(string id) => id switch
    {
        TempIds.Cpu => "CPU",
        TempIds.Gpu => "GPU",
        TempIds.Max => "Maior",
        TempIds.Media => "Média",
        _ => TempLabel(id) is var l && l.Length > 14 ? l[..14] + "…" : TempLabel(id)
    };

    // ================= Calibração =================

    const int CalMaxHoldMs = 8000, CalStepHoldMs = 4000;

    /// <summary>
    /// Avança a calibração da ventoinha, se houver uma. Retorna true quando a calibração controlou a ventoinha neste passo.
    /// </summary>
    bool StepCalibration(FanChannel fan, ControlPlan plan, int dtMs, out (FanChannel, FanCalibration?, string)? done)
    {
        done = null;
        if (fan.CalibrationRequested)
        {
            fan.CalibrationRequested = false;
            fan.Calibration = new CalibrationRun();
        }
        var run = fan.Calibration;
        if (run == null) return false;

        string? abort = null;
        if (fan.CalibrationCancel) abort = "Calibração cancelada.";
        else if (_safetyActive || _alertForcing) abort = "Calibração interrompida: temperatura alta.";
        else if ((CpuTemp?.Value ?? 0) > plan.SafetyTemp - 10) abort = "Calibração interrompida: a CPU está quente demais. Tente com o PC em repouso.";
        if (abort != null)
        {
            fan.Calibration = null;
            fan.CalibrationCancel = false;
            done = (fan, null, abort);
            return false;
        }

        float rpm = fan.RpmSensor?.Value ?? 0;
        run.ElapsedMs += dtMs;
        run.TotalMs += dtMs;
        int hold = run.Phase == 0 ? CalMaxHoldMs : CalStepHoldMs;
        // Usa só a segunda metade do passo, quando a rotação já estabilizou.
        if (run.ElapsedMs > hold / 2) run.Samples.Add(rpm);

        if (run.ElapsedMs >= hold)
        {
            bool finished = false;
            float measured = run.Samples.Count > 0 ? run.Samples.Average() : rpm;
            run.Samples.Clear();
            run.ElapsedMs = 0;
            switch (run.Phase)
            {
                case 0:
                    run.Result.MaxRpm = measured;
                    run.Result.Points.Add(new CalPoint { Percent = 100, Rpm = measured });
                    run.Phase = 1; run.Percent = 90;
                    break;
                case 1:
                    run.Result.Points.Add(new CalPoint { Percent = run.Percent, Rpm = measured });
                    if (measured < 1 || run.Percent <= 0)
                    {
                        run.Result.StopPercent = measured < 1 ? run.Percent : 0;
                        if (measured >= 1) { finished = true; break; }   // gira até 0%: não para nunca
                        run.Phase = 2; run.Percent = 0;               // parou: agora sobe de 0 até voltar a girar
                    }
                    else run.Percent = run.Percent > 20 ? run.Percent - 10 : run.Percent - 5;
                    break;
                case 2:
                    if (measured >= 1 || run.Percent >= 100)
                    {
                        run.Result.StartPercent = run.Percent;
                        finished = true;
                    }
                    else run.Percent += 5;
                    break;
            }

            if (finished)
            {
                run.Result.When = DateTime.Now;
                run.Result.Points.Sort((a, b) => a.Percent.CompareTo(b.Percent));
                if (run.Result.StartPercent < run.Result.StopPercent) run.Result.StartPercent = run.Result.StopPercent;
                fan.Calibration = null;
                done = (fan, run.Result, $"Calibração concluída: máx. {run.Result.MaxRpm:0} RPM, para abaixo de {run.Result.StopPercent:0}%.");
            }
        }

        if (fan.Calibration == null)
        {
            // Terminou neste passo: devolve à BIOS por um instante; o próximo passo aplica o modo normal.
            if (fan.Applied != null) { fan.ControlSensor.Control!.SetDefault(); fan.Applied = null; }
            fan.Status = "Calibração concluída";
            return true;
        }

        float p = Math.Clamp(run.Percent, fan.HwMin, fan.HwMax);
        if (fan.Applied != p) { fan.Applied = p; fan.ControlSensor.Control!.SetSoftware(p); }
        string what = run.Phase == 0 ? "medindo rotação máxima" : run.Phase == 1 ? "descendo" : "procurando partida";
        fan.Status = $"Calibrando · {p:0}% · {what} ({run.TotalMs / 1000} s)";
        fan.Alert = false;
        return true;
    }

#if WINDOWS
    bool _controlFault;
    long _lastFault;

    // Depois de uma falha não exibir a amostra antiga como atual. Nenhum acesso
    // adicional ao dispositivo que acabou de falhar, nem eventos sob _hwLock.
    internal void PublishFault(ControlPlan plan)
    {
        Interlocked.Exchange(ref _holdUntilTicks, 0);
        foreach (var fan in Fans)
        {
            fan.IdentifyUntil = DateTime.MinValue;
            if (fan.Calibration == null && !fan.CalibrationRequested) continue;
            fan.Calibration = null;
            fan.CalibrationRequested = fan.CalibrationCancel = false;
            Raise(() => CalibrationFinished?.Invoke(fan, null, "Calibração interrompida por falha de leitura ou controle."));
        }
        var snap = new HardwareSnapshot
        {
            Time = DateTime.Now, Cpu = null, Gpu = null, SafetyActive = false, Paused = true,
            ControlFault = true, ActiveProfile = plan.ActiveProfile, Temps = new Dictionary<string, float?>(),
            Fans = Fans.Select(f => new FanReading(f.Id, f.Info.Name, f.Info.Visible, f.IsGpu,
                null, f.Applied, null, f.Applied == null ? "Falha de leitura ou controle" : "Falha ao devolver controle", true)).ToArray()
        };
        _latest = snap;
        Raise(() => Updated?.Invoke(snap));
    }

    internal static bool ValidThermals(float? cpu, float? gpu, bool requireGpu) =>
        cpu is > 0 and < 150 && (!requireGpu || gpu is > 0 and < 150);

    void ReportFault(string stage, Exception? error = null)
    {
        long now = Environment.TickCount64;
        if (_lastFault != 0 && now - _lastFault < 30000) return;
        _lastFault = now;
        if (error != null) StartupLog.Error(stage, error);
        else StartupLog.Write("INDISPONIVEL " + stage);
    }
#endif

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
                    if (fan.Applied != null)
                    {
                        var ctl = fan.ControlSensor.Control ?? throw new InvalidOperationException();
                        ctl.SetDefault();
                    }
                    fan.Applied = null;
                    fan.InZeroRpm = false;
                    fan.Smoothed.Clear();
                    fan.TempUsedBy.Clear();
                }
#if WINDOWS
                catch (Exception ex) { ReportFault("ventoinha.restaurar", ex); }
#else
                catch { }
#endif
            }
        }
    }

    /// <summary>Para a thread de hardware e devolve tudo à BIOS. Usado ao sair do programa ou do Windows.</summary>
    public void Shutdown()
    {
        _running = false;
        _wake.Set();
        var t = _thread;
        if (t != null && t.IsAlive && t != Thread.CurrentThread) t.Join(3000);
        RestoreAll();
    }

    public void Dispose()
    {
        if (!_opened) return;
        Shutdown();
        lock (_hwLock)
        {
#if WINDOWS
            try
            {
                long start = Stopwatch.GetTimestamp();
                StartupLog.Write("INICIO LibreHardwareMonitor.Close");
                _pc.Close();
                StartupLog.Write($"OK LibreHardwareMonitor.Close {Stopwatch.GetElapsedTime(start).TotalMilliseconds:F1} ms");
            }
            catch (Exception ex) { StartupLog.Error("LibreHardwareMonitor.Close", ex); }
#else
            try { _pc.Close(); } catch { }
#endif
            _opened = false;
        }
    }
}
