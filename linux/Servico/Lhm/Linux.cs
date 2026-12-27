using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using LibreHardwareMonitor.Hardware;

namespace ControleVentoinhas.Linux;

// =====================================================================================
//  Hardware no Linux: tudo vem dos arquivos do kernel. Nada de driver próprio.
//   - Ventoinhas e sensores da placa-mãe: hwmon (nct6775 nas ASUS com Nuvoton, it87, asus-ec-sensors...)
//   - Processador: k10temp (Ryzen) ou coretemp (Intel), /proc/stat, cpufreq e RAPL (watts)
//   - Placa de vídeo NVIDIA: NVML (libnvidia-ml.so.1, vem com o driver); AMD: hwmon do amdgpu
//   - SSD/HD: hwmon do nvme e do drivetemp; saúde (SMART) do NVMe pelo ioctl de administração
// =====================================================================================

/// <summary>Onde ler (dá para apontar para uma pasta de teste com CENTRALDOPC_SYSFS).</summary>
static class Sysfs
{
    public static readonly string Root = Environment.GetEnvironmentVariable("CENTRALDOPC_SYSFS") is { Length: > 0 } r ? r : "/sys";
    public static bool Simulated => Root != "/sys";
    public static string P(string rel) => Path.Combine(Root, rel);

    public static string? Text(string path)
    {
        try { return File.ReadAllText(path).Trim(); }
        catch { return null; }
    }

    public static long? Long(string path) =>
        long.TryParse(Text(path), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : null;

    public static bool Write(string path, string value)
    {
        try { File.WriteAllText(path, value); return true; }
        catch { return false; }
    }

    /// <summary>Caminho de verdade (segue os links do /sys pelo kernel; o .NET resolve link relativo só no texto).</summary>
    public static string? RealPath(string path)
    {
        IntPtr p = realpath(path, IntPtr.Zero);
        if (p == IntPtr.Zero) return null;
        try { return System.Runtime.InteropServices.Marshal.PtrToStringUTF8(p); }
        finally { free(p); }
    }

    /// <summary>/proc/cpuinfo (o PC simulado pode trazer o seu).</summary>
    public static string CpuInfo => Simulated && File.Exists(P("proc/cpuinfo")) ? P("proc/cpuinfo") : "/proc/cpuinfo";

    [System.Runtime.InteropServices.DllImport("libc", SetLastError = true)]
    static extern IntPtr realpath([System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.LPUTF8Str)] string path, IntPtr resolved);

    [System.Runtime.InteropServices.DllImport("libc")]
    static extern void free(IntPtr p);
}

static class LinuxPaths
{
    /// <summary>Pasta que some quando o PC desliga (o systemd cria): token da janela e estado das ventoinhas.</summary>
    public static readonly string Run = Environment.GetEnvironmentVariable("CENTRALDOPC_RUN") is { Length: > 0 } r ? r : "/run/centraldopc";
}

// ------------------------------------ Sensores e hardware ------------------------------------

sealed class Sensor : ISensor
{
    readonly Func<float?> _read;

    public Sensor(IHardware hw, string name, int index, SensorType type, Func<float?> read)
    {
        Hardware = hw; Name = name; Index = index; SensorType = type; _read = read;
        Identifier = new Identifier(hw.Identifier, type.ToString().ToLowerInvariant(), index.ToString(CultureInfo.InvariantCulture));
    }

    public IControl? Control { get; set; }
    public IHardware Hardware { get; }
    public Identifier Identifier { get; }
    public int Index { get; }
    public string Name { get; }
    public SensorType SensorType { get; }
    public float? Value { get; private set; }

    public void Read()
    {
        try
        {
            var v = _read();
            Value = v is float f && (float.IsNaN(f) || float.IsInfinity(f)) ? null : v;
        }
        catch { Value = null; }
    }
}

abstract class Hw : IHardware
{
    protected readonly List<Sensor> List = new();
    ISensor[]? _array;

    protected Hw(string name, HardwareType type, Identifier id) { Name = name; HardwareType = type; Identifier = id; }

    public HardwareType HardwareType { get; }
    public Identifier Identifier { get; }
    public string Name { get; protected set; }
    public ISensor[] Sensors => _array ??= List.ToArray<ISensor>();
    public IHardware[] SubHardware { get; set; } = Array.Empty<IHardware>();

    protected Sensor Add(string name, int index, SensorType type, Func<float?> read)
    {
        var s = new Sensor(this, name, index, type, read);
        s.Read();
        List.Add(s);
        _array = null;
        return s;
    }

    public virtual void Update()
    {
        foreach (var s in List) s.Read();
    }

    public virtual void Close() { }
}

/// <summary>Placa-mãe: só o nome; os sensores ficam no chip (SuperIO) e no controlador da ASUS (EC).</summary>
sealed class Board : Hw
{
    public Board(string name) : base(name, HardwareType.Motherboard, new Identifier("motherboard")) { }
}

// ------------------------------------ hwmon ------------------------------------

sealed record HwmonDir(string Path, string Name, string? Device);

static class Hwmon
{
    public static List<HwmonDir> All()
    {
        var list = new List<HwmonDir>();
        var root = Sysfs.P("class/hwmon");
        if (!Directory.Exists(root)) return list;
        foreach (var d in Directory.GetDirectories(root).OrderBy(Num))
        {
            string? name = Sysfs.Text(Path.Combine(d, "name")) ?? Sysfs.Text(Path.Combine(d, "device", "name"));
            if (string.IsNullOrEmpty(name)) continue;
            string? dev = null;
            try
            {
                var link = Path.Combine(d, "device");
                if (Directory.Exists(link)) dev = Sysfs.RealPath(link) ?? link;
            }
            catch { }
            list.Add(new HwmonDir(d, name, dev));
        }
        return list;
    }

    static int Num(string dir) => int.TryParse(Regex.Match(Path.GetFileName(dir), @"\d+$").Value, out int n) ? n : 0;

    /// <summary>Entradas "temp3_input", "fan2_input"... com o número e o rótulo (temp3_label), em ordem.</summary>
    public static List<(int N, string Input, string? Label)> Inputs(string dir, string prefix)
    {
        var list = new List<(int, string, string?)>();
        try
        {
            foreach (var f in Directory.GetFiles(dir, prefix + "*_input"))
            {
                var m = Regex.Match(Path.GetFileName(f), "^" + prefix + @"(\d+)_input$");
                if (!m.Success) continue;
                int n = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                list.Add((n, f, Sysfs.Text(Path.Combine(dir, $"{prefix}{n}_label"))));
            }
        }
        catch { }
        list.Sort((a, b) => a.Item1.CompareTo(b.Item1));
        return list;
    }

    public static List<int> Pwms(string dir)
    {
        var list = new List<int>();
        try
        {
            foreach (var f in Directory.GetFiles(dir, "pwm*"))
            {
                var m = Regex.Match(Path.GetFileName(f), @"^pwm(\d+)$");
                if (m.Success) list.Add(int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture));
            }
        }
        catch { }
        list.Sort();
        return list;
    }

    public static float? Milli(string path) => Sysfs.Long(path) is long v ? v / 1000f : null;
}

/// <summary>Chip de sensores (hwmon): SuperIO da placa, controlador da ASUS, placa de vídeo AMD...</summary>
sealed class HwmonChip : Hw
{
    readonly HwmonDir _dir;
    readonly List<PwmControl> _pwms = new();

    HwmonChip(HwmonDir dir, string name, HardwareType type, Identifier id) : base(name, type, id) => _dir = dir;

    /// <summary>Chips que leem a placa-mãe e controlam as ventoinhas do gabinete.</summary>
    public static bool IsSuperIo(string n) => Regex.IsMatch(n, @"^(nct\d{4}|it8\d{3}\w*|it87\w*|f71\w+|w83\w+|nct6683|nct6687)$");
    public static bool IsEc(string n) => n is "asusec" or "asus_wmi_sensors" or "gigabyte_wmi" or "dell_smm" or "thinkpad" or "asus";

    public static HwmonChip SuperIo(HwmonDir d, int instance)
    {
        string chip = ChipName(d.Name);
        var c = new HwmonChip(d, chip, HardwareType.SuperIO, new Identifier("lpc", d.Name.ToLowerInvariant() + (d.Name.StartsWith("nct6") && !d.Name.EndsWith('d') ? "d" : ""), instance.ToString(CultureInfo.InvariantCulture)));
        bool nuvoton = d.Name.StartsWith("nct", StringComparison.Ordinal);
        var used = new HashSet<int>();
        foreach (var (n, input, label) in Hwmon.Inputs(d.Path, "temp"))
        {
            var v = Hwmon.Milli(input);
            if (v is not float t || t <= -20 || t > 125 || t == 0) continue;   // entrada solta ou desligada
            string name = nuvoton ? NuvotonName(label, n) : label ?? $"Temperature #{n}";
            // Índice estável (o id do sensor fica no config.json): o mesmo para o mesmo rótulo
            int index = nuvoton && NuvotonIndex(label) is int ni && !used.Contains(ni) ? ni : 50 + n;
            used.Add(index);
            c.Add(name, index, SensorType.Temperature, () => Hwmon.Milli(input));
        }
        c.AddFans(fanName: n => $"Fan #{n}", autoMode: 5);
        return c;
    }

    public static HwmonChip Ec(HwmonDir d, int instance)
    {
        var c = new HwmonChip(d, d.Name == "asusec" ? "Asus EC" : d.Name, HardwareType.EmbeddedController, new Identifier("ec", d.Name, instance.ToString(CultureInfo.InvariantCulture)));
        int idx = 0;
        foreach (var (n, input, label) in Hwmon.Inputs(d.Path, "temp"))
        {
            var v = Hwmon.Milli(input);
            if (v is not float t || t <= -20 || t > 125) continue;
            string name = (label ?? $"Temperature #{n}") switch { "T_Sensor" => "T Sensor", var l => l.Replace('_', ' ') };
            c.Add(name, idx++, SensorType.Temperature, () => Hwmon.Milli(input));
        }
        c.AddFans(fanName: n => Sysfs.Text(Path.Combine(d.Path, $"fan{n}_label"))?.Replace('_', ' ') ?? $"Fan #{n}", autoMode: 2);
        return c;
    }

    public static HwmonChip AmdGpu(HwmonDir d, int instance)
    {
        string name = "AMD Radeon";
        if (d.Device != null && Sysfs.Text(Path.Combine(d.Device, "product_name")) is { Length: > 0 } pn) name = pn;
        var c = new HwmonChip(d, name, HardwareType.GpuAmd, new Identifier("gpu-amd", instance.ToString(CultureInfo.InvariantCulture)));
        foreach (var (n, input, label) in Hwmon.Inputs(d.Path, "temp"))
        {
            string tn = label switch { "edge" => "GPU Core", "junction" => "GPU Hot Spot", "mem" => "GPU Memory", _ => label ?? $"GPU #{n}" };
            c.Add(tn, n - 1, SensorType.Temperature, () => Hwmon.Milli(input));
        }
        string power = File.Exists(Path.Combine(d.Path, "power1_average")) ? "power1_average" : "power1_input";
        if (File.Exists(Path.Combine(d.Path, power)))
            c.Add("GPU Package", 0, SensorType.Power, () => Sysfs.Long(Path.Combine(d.Path, power)) is long uw ? uw / 1_000_000f : null);
        if (d.Device != null && File.Exists(Path.Combine(d.Device, "gpu_busy_percent")))
            c.Add("GPU Core", 0, SensorType.Load, () => Sysfs.Long(Path.Combine(d.Device, "gpu_busy_percent")));
        if (File.Exists(Path.Combine(d.Path, "freq1_input")))
            c.Add("GPU Core", 0, SensorType.Clock, () => Sysfs.Long(Path.Combine(d.Path, "freq1_input")) is long hz ? hz / 1_000_000f : null);
        // Memória da placa: clock (freq2 = mclk) e VRAM em uso/total (bytes, na pasta do dispositivo).
        if (File.Exists(Path.Combine(d.Path, "freq2_input")))
            c.Add("GPU Memory", 1, SensorType.Clock, () => Sysfs.Long(Path.Combine(d.Path, "freq2_input")) is long hz ? hz / 1_000_000f : null);
        if (d.Device != null)
            foreach (var (nome, arquivo, i) in new[] { ("GPU Memory Used", "mem_info_vram_used", 0), ("GPU Memory Total", "mem_info_vram_total", 1) })
            {
                var caminho = Path.Combine(d.Device, arquivo);
                if (File.Exists(caminho)) c.Add(nome, i, SensorType.SmallData, () => Sysfs.Long(caminho) is long b ? b / 1048576f : null);
            }
        c.AddFans(fanName: _ => "GPU Fan", autoMode: 2);
        return c;
    }

    /// <summary>
    /// Placa NVIDIA com o driver nouveau (sem a NVML): só a temperatura e a RPM, se o kernel mostrar.
    /// Sem controle: na linha GTX 10 o nouveau não mexe na ventoinha (fica no automático da placa).
    /// </summary>
    public static HwmonChip Nouveau(HwmonDir d, int instance)
    {
        string name = d.Device != null && LinuxHardware.NvidiaNome(Sysfs.Text(Path.Combine(d.Device, "device"))) is { } n0 ? n0 : "NVIDIA";
        var c = new HwmonChip(d, name, HardwareType.GpuNvidia, new Identifier("gpu-nvidia", instance.ToString(CultureInfo.InvariantCulture)));
        foreach (var (n, input, label) in Hwmon.Inputs(d.Path, "temp"))
            c.Add(n == 1 ? "GPU Core" : label ?? $"GPU #{n}", n - 1, SensorType.Temperature, () => Hwmon.Milli(input));
        foreach (var (n, input, _) in Hwmon.Inputs(d.Path, "fan"))
            c.Add("GPU Fan", n - 1, SensorType.Fan, () => Sysfs.Long(input));
        return c;
    }

    void AddFans(Func<int, string> fanName, int autoMode)
    {
        foreach (var (n, input, _) in Hwmon.Inputs(_dir.Path, "fan"))
            Add(fanName(n), n - 1, SensorType.Fan, () => Sysfs.Long(input));
        foreach (int n in Hwmon.Pwms(_dir.Path))
        {
            var ctl = new PwmControl(_dir.Path, n, autoMode);
            _pwms.Add(ctl);
            var s = Add(fanName(n), n - 1, SensorType.Control, () => ctl.Percent);
            s.Control = ctl;
        }
    }

    public override void Close()
    {
        foreach (var p in _pwms) try { p.SetDefault(); } catch { }
    }

    /// <summary>"nct6798" → "Nuvoton NCT6798D" (o nome que a biblioteca do Windows usa).</summary>
    static string ChipName(string n)
    {
        if (n.StartsWith("nct", StringComparison.Ordinal))
        {
            string up = n.ToUpperInvariant();
            if (Regex.IsMatch(up, @"^NCT67\d\d$")) up += up is "NCT6775" or "NCT6776" ? "F" : "D";
            return "Nuvoton " + up;
        }
        if (n.StartsWith("it8", StringComparison.Ordinal)) return "ITE " + n.ToUpperInvariant();
        if (n.StartsWith("f71", StringComparison.Ordinal)) return "Fintek " + n.ToUpperInvariant();
        if (n.StartsWith("w83", StringComparison.Ordinal)) return "Winbond " + n.ToUpperInvariant();
        return n;
    }

    /// <summary>Nos Nuvoton a biblioteca do Windows chama CPUTIN, SYSTIN e AUXTIN0..3 de "Temperature #1..#6".</summary>
    static int? NuvotonIndex(string? label) => label switch
    {
        "CPUTIN" => 0, "SYSTIN" => 1, "AUXTIN0" => 2, "AUXTIN1" => 3, "AUXTIN2" => 4, "AUXTIN3" => 5, "AUXTIN4" => 6,
        "TSI0_TEMP" or "PECI Agent 0" => 20, "PECI Agent 0 Calibration" => 25,
        "PCH_CHIP_TEMP" => 21, "PCH_CPU_TEMP" => 22, "PCH_MCH_TEMP" => 23, "PCH_CHIP_CPU_MAX_TEMP" => 24,
        _ => null
    };

    static string NuvotonName(string? label, int n) => label switch
    {
        "CPUTIN" => "Temperature #1", "SYSTIN" => "Temperature #2",
        "AUXTIN0" => "Temperature #3", "AUXTIN1" => "Temperature #4", "AUXTIN2" => "Temperature #5", "AUXTIN3" => "Temperature #6",
        "AUXTIN4" => "Temperature #7",
        "TSI0_TEMP" or "PECI Agent 0" => "CPU Core",
        "PECI Agent 0 Calibration" => "CPU PECI",
        "PCH_CHIP_TEMP" => "PCH Chip",
        null => $"Temperature #{n}",
        _ => label
    };
}

// ------------------------------------ Controle das ventoinhas ------------------------------------

/// <summary>
/// Uma saída PWM do hwmon (0..255). Para controlar põe pwmN_enable em 1 (manual); para devolver, volta o
/// modo que a BIOS tinha (no Nuvoton costuma ser 5, Smart Fan IV). O modo original fica anotado em
/// /run/centraldopc para o serviço devolver mesmo se for fechado à força.
/// </summary>
sealed class PwmControl : IControl
{
    readonly string _pwm, _enable;
    readonly int _autoMode;
    int? _origMode;
    long? _origPwm;
    bool _manual;

    public PwmControl(string dir, int n, int autoMode)
    {
        _pwm = Path.Combine(dir, $"pwm{n}");
        _enable = Path.Combine(dir, $"pwm{n}_enable");
        _autoMode = autoMode;
    }

    public float MinSoftwareValue => 0;
    public float MaxSoftwareValue => 100;
    public float? Percent => Sysfs.Long(_pwm) is long v ? MathF.Round(v / 2.55f, 1) : null;

    public void SetSoftware(float value)
    {
        if (!_manual)
        {
            bool hasEnable = File.Exists(_enable);
            if (hasEnable)
            {
                _origMode ??= (int?)Sysfs.Long(_enable) ?? _autoMode;
                if (_origMode == 1) _origPwm ??= Sysfs.Long(_pwm);
                PwmOriginals.Set(_enable, _origMode.Value == 1 ? _autoMode : _origMode.Value);
                if (!Sysfs.Write(_enable, "1")) throw new IOException("o Linux não deixou assumir esta ventoinha (pwm_enable)");
            }
            _manual = true;
        }
        int raw = (int)MathF.Round(Math.Clamp(value, 0, 100) * 2.55f);
        if (!Sysfs.Write(_pwm, raw.ToString(CultureInfo.InvariantCulture)))
            throw new IOException("o Linux não deixou mudar a velocidade (pwm)");
    }

    public void SetDefault()
    {
        if (!_manual) return;
        _manual = false;
        if (!File.Exists(_enable)) return;
        int mode = _origMode ?? _autoMode;
        Sysfs.Write(_enable, mode.ToString(CultureInfo.InvariantCulture));
        if (mode == 1 && _origPwm is long p) Sysfs.Write(_pwm, p.ToString(CultureInfo.InvariantCulture));
        PwmOriginals.Remove(_enable);
    }
}

/// <summary>Modo original de cada ventoinha assumida, guardado em arquivo (vale até o PC desligar).</summary>
static class PwmOriginals
{
    static readonly object Lock = new();
    static readonly Dictionary<string, int> Map = new();
    static string FilePath => Path.Combine(LinuxPaths.Run, "ventoinhas-originais.json");

    public static void Set(string enablePath, int mode)
    {
        lock (Lock) { Map[enablePath] = mode; Save(); }
    }

    public static void Remove(string enablePath)
    {
        lock (Lock) { if (Map.Remove(enablePath)) Save(); }
    }

    static void Save()
    {
        try
        {
            Directory.CreateDirectory(LinuxPaths.Run);
            if (Map.Count == 0) { File.Delete(FilePath); return; }
            File.WriteAllText(FilePath, JsonSerializer.Serialize(Map));
        }
        catch { }
    }

    /// <summary>Devolve à BIOS tudo o que ficou anotado (serviço fechado à força). Retorna quantas voltaram.</summary>
    public static int RestoreFromDisk()
    {
        int n = 0;
        lock (Lock)
        {
            try
            {
                if (!File.Exists(FilePath)) return 0;
                var map = JsonSerializer.Deserialize<Dictionary<string, int>>(File.ReadAllText(FilePath)) ?? new();
                foreach (var (path, mode) in map)
                {
                    if (path.StartsWith("nvml:", StringComparison.Ordinal))
                    {
                        if (int.TryParse(path.AsSpan(5), out int gi)) { NvidiaGpu.RestoreFan(gi); n++; }
                        continue;
                    }
                    if (path.EndsWith("_enable", StringComparison.Ordinal) && Sysfs.Write(path, mode.ToString(CultureInfo.InvariantCulture))) n++;
                }
                File.Delete(FilePath);
                Map.Clear();
            }
            catch { }
        }
        return n;
    }
}

// ------------------------------------ Processador ------------------------------------

sealed class LinuxCpu : Hw
{
    long _lastIdle, _lastTotal;
    long? _lastEnergy;
    long _lastEnergyTicks;
    readonly string? _rapl;
    readonly long _raplRange;
    float? _load, _watts;

    LinuxCpu(string name, Identifier id, string? rapl, long raplRange) : base(name, HardwareType.Cpu, id)
    {
        _rapl = rapl; _raplRange = raplRange;
    }

    public static LinuxCpu Create(List<HwmonDir> dirs)
    {
        string model = "Processador", vendor = "";
        try
        {
            foreach (var line in File.ReadLines(Sysfs.CpuInfo))
            {
                if (line.StartsWith("model name", StringComparison.Ordinal) && model == "Processador") model = line[(line.IndexOf(':') + 1)..].Trim();
                else if (line.StartsWith("vendor_id", StringComparison.Ordinal) && vendor == "") vendor = line[(line.IndexOf(':') + 1)..].Trim();
                if (model != "Processador" && vendor != "") break;
            }
        }
        catch { }
        bool amd = vendor == "AuthenticAMD" || model.StartsWith("AMD", StringComparison.Ordinal);
        string? rapl = null; long range = 0;
        try
        {
            var cap = Sysfs.P("class/powercap");
            if (Directory.Exists(cap))
                foreach (var d in Directory.GetDirectories(cap).Order())
                    if (Sysfs.Text(Path.Combine(d, "name")) == "package-0" && File.Exists(Path.Combine(d, "energy_uj")))
                    {
                        rapl = Path.Combine(d, "energy_uj");
                        range = Sysfs.Long(Path.Combine(d, "max_energy_range_uj")) ?? 0;
                        break;
                    }
        }
        catch { }

        var cpu = new LinuxCpu(CleanName(model), new Identifier(amd ? "amdcpu" : "intelcpu", "0"), rapl, range);
        int ti = 0;
        foreach (var d in dirs.Where(d => d.Name is "k10temp" or "zenpower" or "coretemp"))
        {
            foreach (var (n, input, label) in Hwmon.Inputs(d.Path, "temp"))
            {
                string name = label switch
                {
                    "Tctl" => "Core (Tctl/Tdie)",
                    "Tdie" => "Core (Tdie)",
                    { } l when l.StartsWith("Tccd", StringComparison.Ordinal) => $"CCD{l[4..]} (Tdie)",
                    { } l when l.StartsWith("Package id", StringComparison.Ordinal) => "CPU Package",
                    { } l when l.StartsWith("Core ", StringComparison.Ordinal) && int.TryParse(l[5..], out int c) => $"CPU Core #{c + 1}",
                    null => $"Temperature #{n}",
                    _ => label
                };
                cpu.Add(name, ti++, SensorType.Temperature, () => Hwmon.Milli(input));
            }
        }
        cpu.Add("CPU Total", 0, SensorType.Load, () => cpu._load);
        int cores = 0;
        try
        {
            var root = Sysfs.P("devices/system/cpu");
            for (int i = 0; i < 256; i++)
            {
                string f = Path.Combine(root, $"cpu{i}", "cpufreq", "scaling_cur_freq");
                if (!File.Exists(f)) { if (i > 0) break; continue; }
                cpu.Add($"Core #{++cores}", cores - 1, SensorType.Clock, () => Sysfs.Long(f) is long khz ? khz / 1000f : null);
            }
        }
        catch { }
        if (rapl != null) cpu.Add("Package", 0, SensorType.Power, () => cpu._watts);
        return cpu;
    }

    /// <summary>"AMD Ryzen 7 5700X 8-Core Processor" → "AMD Ryzen 7 5700X"; "Intel(R) Core(TM) i5-9600K CPU @ 3.70GHz" → "Intel Core i5-9600K".</summary>
    public static string CleanName(string n)
    {
        n = Regex.Replace(n, @"\((R|TM|tm|r)\)", "");
        n = Regex.Replace(n, @"\s+CPU\s+@.*$", "");
        n = Regex.Replace(n, @"\s+@\s*[\d.]+\s*GHz\s*$", "", RegexOptions.IgnoreCase);
        n = Regex.Replace(n, @"\s+\d+-Core Processor\s*$", "", RegexOptions.IgnoreCase);
        n = Regex.Replace(n, @"\s+with Radeon.*$", "", RegexOptions.IgnoreCase);
        n = Regex.Replace(n, @"\s+Processor\s*$", "", RegexOptions.IgnoreCase);
        return Regex.Replace(n, @"\s+", " ").Trim();
    }

    public override void Update()
    {
        ReadLoad();
        ReadPower();
        base.Update();
    }

    void ReadLoad()
    {
        try
        {
            using var r = new StreamReader("/proc/stat");
            var line = r.ReadLine();
            if (line == null || !line.StartsWith("cpu ", StringComparison.Ordinal)) return;
            var p = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            long total = 0;
            for (int i = 1; i < p.Length && i <= 8; i++) total += long.Parse(p[i], CultureInfo.InvariantCulture);
            long idle = long.Parse(p[4], CultureInfo.InvariantCulture) + (p.Length > 5 ? long.Parse(p[5], CultureInfo.InvariantCulture) : 0);
            if (_lastTotal > 0 && total > _lastTotal)
                _load = MathF.Round(100f * (1 - (float)(idle - _lastIdle) / (total - _lastTotal)), 1);
            _lastIdle = idle; _lastTotal = total;
        }
        catch { _load = null; }
    }

    void ReadPower()
    {
        if (_rapl == null) return;
        long? e = Sysfs.Long(_rapl);
        long now = Stopwatch.GetTimestamp();
        if (e is long cur && _lastEnergy is long prev)
        {
            long diff = cur - prev;
            if (diff < 0 && _raplRange > 0) diff += _raplRange;   // contador deu a volta
            double sec = (now - _lastEnergyTicks) / (double)Stopwatch.Frequency;
            if (diff >= 0 && sec > 0.05) _watts = (float)Math.Round(diff / 1e6 / sec, 1);
        }
        _lastEnergy = e; _lastEnergyTicks = now;
    }
}

// ------------------------------------ SSD e HD ------------------------------------

sealed class Drive : Hw
{
    readonly string? _nvmeDev;
    byte[]? _smart;
    DateTime _smartAt;

    Drive(string name, Identifier id, string? nvmeDev) : base(name, HardwareType.Storage, id) => _nvmeDev = nvmeDev;

    public static IEnumerable<Drive> All(List<HwmonDir> dirs)
    {
        int nv = 0, hd = 0;
        foreach (var d in dirs.Where(d => d.Name == "nvme").OrderBy(d => d.Device))
        {
            string ctrl = d.Device != null ? Path.GetFileName(d.Device) : $"nvme{nv}";
            int index = int.TryParse(Regex.Match(ctrl, @"\d+$").Value, out int ci) ? ci : nv;
            string model = (d.Device != null ? Sysfs.Text(Path.Combine(d.Device, "model")) : null) ?? "SSD NVMe";
            string dev = Sysfs.Simulated ? Path.Combine(Sysfs.Root, "dev", ctrl) : "/dev/" + ctrl;
            var drive = new Drive(model, new Identifier("nvme", index.ToString(CultureInfo.InvariantCulture)), dev);
            int i = 0;
            foreach (var (n, input, label) in Hwmon.Inputs(d.Path, "temp"))
            {
                string name = label switch
                {
                    "Composite" => "Composite Temperature",
                    { } l when l.StartsWith("Sensor ", StringComparison.Ordinal) => "Temperature #" + l[7..],
                    null => n == 1 ? "Composite Temperature" : $"Temperature #{n - 1}",
                    _ => label
                };
                drive.Add(name, i++, SensorType.Temperature, () => Hwmon.Milli(input));
                if (n == 1)
                {
                    // Limites do fabricante (fixos): o programa mostra à parte, não como leitura
                    if (Hwmon.Milli(Path.Combine(d.Path, "temp1_max")) is float w && w is > 30 and < 120)
                        drive.Add("Warning Temperature", 90, SensorType.Temperature, () => w);
                    if (Hwmon.Milli(Path.Combine(d.Path, "temp1_crit")) is float c && c is > 30 and < 130)
                        drive.Add("Critical Temperature", 91, SensorType.Temperature, () => c);
                }
            }
            drive.AddSmart();
            nv++;
            yield return drive;
        }
        foreach (var d in dirs.Where(d => d.Name == "drivetemp").OrderBy(d => d.Device))
        {
            string model = (d.Device != null ? Sysfs.Text(Path.Combine(d.Device, "model")) : null) ?? "Disco";
            var drive = new Drive(model, new Identifier("hdd", (hd++).ToString(CultureInfo.InvariantCulture)), null);
            var input = Path.Combine(d.Path, "temp1_input");
            drive.Add("Temperature", 0, SensorType.Temperature, () => Hwmon.Milli(input));
            yield return drive;
        }
    }

    void AddSmart()
    {
        if (_nvmeDev == null || !ReadSmart()) return;
        Add("Available Spare", 0, SensorType.Level, () => _smart?[3]);
        Add("Available Spare Threshold", 1, SensorType.Level, () => _smart?[4]);
        Add("Percentage Used", 2, SensorType.Level, () => _smart?[5]);
        Add("Data Read", 0, SensorType.Data, () => _smart == null ? null : Units(_smart, 32));
        Add("Data Written", 1, SensorType.Data, () => _smart == null ? null : Units(_smart, 48));
    }

    /// <summary>"Data units" do NVMe: cada um vale 1000 setores de 512 bytes. Devolve GB.</summary>
    static float Units(byte[] b, int at) => (float)(BitConverter.ToUInt64(b, at) * 512_000.0 / 1e9);

    public override void Update()
    {
        if (_nvmeDev != null && _smart != null && DateTime.UtcNow - _smartAt > TimeSpan.FromMinutes(1)) ReadSmart();
        base.Update();
    }

    bool ReadSmart()
    {
        _smartAt = DateTime.UtcNow;
        var log = NvmeSmart.Read(_nvmeDev!);
        if (log != null) _smart = log;
        return log != null;
    }
}

// ------------------------------------ Descoberta ------------------------------------

static class LinuxHardware
{
    /// <summary>O que faltou para a janela avisar (driver não carregado, NVML sem controle da ventoinha...).</summary>
    public static readonly List<string> Notes = new();
    /// <summary>Drivers achados (para a tela Sobre e para diagnóstico).</summary>
    public static readonly List<string> Drivers = new();

    public static void Discover(List<IHardware> list, bool cpu, bool gpu, bool board, bool storage)
    {
        Notes.Clear(); Drivers.Clear();
        if (board || storage) LoadModules();
        var dirs = Hwmon.All();
        Drivers.AddRange(dirs.Select(d => d.Name).Distinct());
        if (cpu) list.Add(LinuxCpu.Create(dirs));
        if (gpu)
        {
            var nvml = NvidiaGpu.All();
            list.AddRange(nvml);
            int a = 0;
            foreach (var d in dirs.Where(d => d.Name == "amdgpu")) list.Add(HwmonChip.AmdGpu(d, a++));
            if (nvml.Count == 0) NvidiaSemNvml(dirs, list);
        }
        if (board) list.Add(BuildBoard(dirs));
        if (storage) list.AddRange(Drive.All(dirs));
    }

    /// <summary>
    /// Placa NVIDIA que a NVML não achou: com o driver nouveau (o que já vem no Linux) mostra a temperatura pelo
    /// hwmon dele e avisa para instalar o da NVIDIA. No nouveau a linha GTX 10 fica presa no clock baixo
    /// (ele não consegue subir o clock dessas placas) e não há consumo nem controle da ventoinha.
    /// </summary>
    static void NvidiaSemNvml(List<HwmonDir> dirs, List<IHardware> list)
    {
        var placas = PlacasNvidia();
        if (placas.Count == 0) return;
        int i = 0;
        foreach (var d in dirs.Where(d => d.Name == "nouveau")) list.Add(HwmonChip.Nouveau(d, i++));
        var (id, driver) = placas[0];
        string placa = NvidiaNome(id) is { } nome ? "A " + nome.Replace("NVIDIA GeForce ", "") : "A placa de vídeo NVIDIA";
        // Maxwell, Pascal (GTX 9xx e 10xx) e Volta: a série 580 do driver é a última que tem suporte a elas
        string serie = int.TryParse(id?.Replace("0x", ""), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int dev) && dev >= 0x1300 && dev < 0x1e00
            ? " (série 580, a última que suporta essa linha)" : "";
        string comoInstalar = "No Ubuntu e no Mint: Drivers adicionais, ou \"sudo ubuntu-drivers install\". Depois reinicie o PC.";
        Notes.Add(driver switch
        {
            "nouveau" => $"{placa} está com o driver nouveau: ela fica em clock baixo e o programa não lê o consumo nem controla a ventoinha dela. Instale o driver da NVIDIA{serie}. {comoInstalar}",
            "nvidia" => "O driver da NVIDIA está carregado, mas a parte de leitura dele (NVML, libnvidia-ml.so.1) não respondeu. Reinstale o pacote do driver (nvidia-utils) e reinicie o PC.",
            _ => $"{placa} está sem driver de vídeo. Instale o driver da NVIDIA{serie}. {comoInstalar}",
        });
    }

    /// <summary>Placas NVIDIA no barramento PCI: (id do modelo, driver em uso).</summary>
    static List<(string? Id, string? Driver)> PlacasNvidia()
    {
        var list = new List<(string?, string?)>();
        try
        {
            var root = Sysfs.P("bus/pci/devices");
            if (!Directory.Exists(root)) return list;
            foreach (var d in Directory.GetDirectories(root).Order())
            {
                if (Sysfs.Text(Path.Combine(d, "vendor")) != "0x10de") continue;
                // 0x0300 VGA, 0x0302 3D (o áudio HDMI da mesma placa é 0x0403)
                if (Sysfs.Text(Path.Combine(d, "class")) is not { } cls || !(cls.StartsWith("0x0300") || cls.StartsWith("0x0302"))) continue;
                string? driver = null;
                var link = Path.Combine(d, "driver");
                if (Directory.Exists(link)) driver = Path.GetFileName(Sysfs.RealPath(link) ?? "");
                list.Add((Sysfs.Text(Path.Combine(d, "device")), string.IsNullOrEmpty(driver) ? null : driver));
            }
        }
        catch { }
        return list;
    }

    /// <summary>Nome do modelo pelo id do PCI (só os da linha GTX 10 mais comuns; os outros ficam "NVIDIA").</summary>
    internal static string? NvidiaNome(string? id) => id?.ToLowerInvariant() switch
    {
        "0x1c82" => "NVIDIA GeForce GTX 1050 Ti",
        "0x1c81" => "NVIDIA GeForce GTX 1050",
        "0x1c83" => "NVIDIA GeForce GTX 1050 3GB",
        "0x1c03" => "NVIDIA GeForce GTX 1060 6GB",
        "0x1c02" => "NVIDIA GeForce GTX 1060 3GB",
        "0x1b81" => "NVIDIA GeForce GTX 1070",
        "0x1b80" => "NVIDIA GeForce GTX 1080",
        "0x1d01" => "NVIDIA GeForce GT 1030",
        _ => null,
    };

    static Board BuildBoard(List<HwmonDir> dirs)
    {
        string vendor = Sysfs.Text(Sysfs.P("class/dmi/id/board_vendor")) ?? "";
        string name = Sysfs.Text(Sysfs.P("class/dmi/id/board_name")) ?? "";
        var b = new Board(string.IsNullOrWhiteSpace(name) ? "Placa-mãe" : name.Trim());
        var subs = new List<IHardware>();
        var count = new Dictionary<string, int>();
        foreach (var d in dirs)
        {
            int inst = count.TryGetValue(d.Name, out var c) ? c : 0;
            if (HwmonChip.IsSuperIo(d.Name)) { subs.Add(HwmonChip.SuperIo(d, inst)); count[d.Name] = inst + 1; }
            else if (HwmonChip.IsEc(d.Name)) { subs.Add(HwmonChip.Ec(d, inst)); count[d.Name] = inst + 1; }
        }
        b.SubHardware = subs.ToArray();
        if (!subs.Any(s => s.HardwareType == HardwareType.SuperIO))
            Notes.Add(vendor.Contains("ASUS", StringComparison.OrdinalIgnoreCase)
                ? "O chip da placa-mãe não apareceu. Confira se o driver nct6775 carregou (sudo modprobe nct6775). Em placas ASUS antigas ou com o kernel antigo, pode ser preciso o parâmetro acpi_enforce_resources=lax."
                : "O chip da placa-mãe não apareceu. Rode \"sudo sensors-detect\" (pacote lm-sensors) para descobrir qual driver carregar.");
        return b;
    }

    public static void RescanBoard(List<IHardware> list)
    {
        int i = list.FindIndex(h => h.HardwareType == HardwareType.Motherboard);
        if (i < 0) return;
        foreach (var s in list[i].SubHardware.OfType<Hw>()) s.Close();
        Notes.RemoveAll(n => n.StartsWith("O chip da placa-mãe", StringComparison.Ordinal));
        list[i] = BuildBoard(Hwmon.All());
    }

    public static void Close(List<IHardware> list)
    {
        foreach (var h in list)
        {
            foreach (var s in h.SubHardware.OfType<Hw>()) try { s.Close(); } catch { }
            if (h is Hw hw) try { hw.Close(); } catch { }
        }
        NvidiaGpu.Shutdown();
    }

    static bool _modulesTried;

    /// <summary>Carrega os drivers que costumam faltar (o serviço é root). Só uma vez e só no PC de verdade.</summary>
    static void LoadModules()
    {
        if (_modulesTried || Sysfs.Simulated || Environment.UserName != "root") return;
        _modulesTried = true;
        var names = Hwmon.All().Select(d => d.Name).ToHashSet();
        var want = new List<string>();
        if (!names.Any(HwmonChip.IsSuperIo)) want.Add("nct6775");
        if (!names.Contains("asusec")) want.Add("asus_ec_sensors");
        if (!names.Contains("drivetemp")) want.Add("drivetemp");
        foreach (var m in want)
        {
            try
            {
                using var p = Process.Start(new ProcessStartInfo("modprobe", "-q " + m) { UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true });
                p?.WaitForExit(5000);
            }
            catch { }
        }
        if (want.Count > 0) Thread.Sleep(700);   // tempo para o hwmon aparecer
    }
}
