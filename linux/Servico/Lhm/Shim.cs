// Versão Linux da parte da LibreHardwareMonitor que a Central do PC usa.
// O HardwareService (o mesmo arquivo do Windows) enxerga os sensores por estas interfaces;
// aqui elas são preenchidas com o hwmon do kernel (/sys/class/hwmon), o /proc, o RAPL e a NVML.
using ControleVentoinhas.Linux;

namespace LibreHardwareMonitor.Hardware;

public enum SensorType
{
    Voltage, Current, Power, Clock, Temperature, Load, Frequency, Fan, Flow, Control, Level, Factor, Data, SmallData, Throughput, Energy
}

public enum HardwareType
{
    Motherboard, SuperIO, Cpu, Memory, GpuNvidia, GpuAmd, GpuIntel, Storage, Network, Cooler, EmbeddedController, Psu, Battery
}

/// <summary>Caminho estável do sensor, no mesmo formato da biblioteca do Windows ("/lpc/nct6798d/0/fan/1").</summary>
public sealed class Identifier
{
    readonly string _path;

    public Identifier(params string[] parts) => _path = "/" + string.Join('/', parts);
    public Identifier(Identifier parent, params string[] parts) => _path = parent._path + "/" + string.Join('/', parts);

    public override string ToString() => _path;
    public override bool Equals(object? obj) => obj is Identifier o && o._path == _path;
    public override int GetHashCode() => _path.GetHashCode();
}

public interface IControl
{
    float MinSoftwareValue { get; }
    float MaxSoftwareValue { get; }
    /// <summary>Assume a ventoinha e coloca na porcentagem pedida.</summary>
    void SetSoftware(float value);
    /// <summary>Devolve a ventoinha para a BIOS (ou para o driver da placa de vídeo).</summary>
    void SetDefault();
}

public interface ISensor
{
    IControl? Control { get; }
    IHardware Hardware { get; }
    Identifier Identifier { get; }
    int Index { get; }
    string Name { get; }
    SensorType SensorType { get; }
    float? Value { get; }
}

public interface IHardware
{
    HardwareType HardwareType { get; }
    Identifier Identifier { get; }
    string Name { get; }
    ISensor[] Sensors { get; }
    IHardware[] SubHardware { get; }
    void Update();
}

/// <summary>O computador: acha o hardware no Open() e entrega a lista em <see cref="Hardware"/>.</summary>
public sealed class Computer
{
    readonly List<IHardware> _list = new();
    bool _open, _board;

    public bool IsCpuEnabled { get; set; }
    public bool IsGpuEnabled { get; set; }
    public bool IsControllerEnabled { get; set; }
    public bool IsStorageEnabled { get; set; }

    /// <summary>Ligar de novo depois de aberto procura o chip da placa outra vez (o HardwareService faz isso quando não acha).</summary>
    public bool IsMotherboardEnabled
    {
        get => _board;
        set
        {
            _board = value;
            if (_open && value) LinuxHardware.RescanBoard(_list);
        }
    }

    public IList<IHardware> Hardware => _list;

    public void Open()
    {
        if (_open) return;
        _open = true;
        LinuxHardware.Discover(_list, IsCpuEnabled, IsGpuEnabled, _board, IsStorageEnabled);
    }

    public void Close()
    {
        _open = false;
        LinuxHardware.Close(_list);
        _list.Clear();
    }
}
