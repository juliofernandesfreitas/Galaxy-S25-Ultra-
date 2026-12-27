using System.Runtime.InteropServices;
using System.Text;
using LibreHardwareMonitor.Hardware;

namespace ControleVentoinhas.Linux;

/// <summary>
/// Placa de vídeo NVIDIA pela NVML (libnvidia-ml.so.1, instalada junto com o driver da NVIDIA).
/// Lê temperatura, uso, consumo, frequência e ventoinha. Controlar a ventoinha precisa do driver 520 ou
/// mais novo; se a placa não aceitar, a ventoinha dela fica só no automático do driver.
/// </summary>
sealed class NvidiaGpu : Hw
{
    const string Lib = "libnvidia-ml.so.1";
    const int Ok = 0;

    [DllImport(Lib)] static extern int nvmlInit_v2();
    [DllImport(Lib)] static extern int nvmlShutdown();
    [DllImport(Lib)] static extern int nvmlDeviceGetCount_v2(out uint count);
    [DllImport(Lib)] static extern int nvmlDeviceGetHandleByIndex_v2(uint index, out IntPtr device);
    [DllImport(Lib)] static extern int nvmlDeviceGetName(IntPtr device, byte[] name, uint length);
    [DllImport(Lib)] static extern int nvmlDeviceGetTemperature(IntPtr device, int sensor, out uint temp);
    [DllImport(Lib)] static extern int nvmlDeviceGetPowerUsage(IntPtr device, out uint milliwatts);
    [DllImport(Lib)] static extern int nvmlDeviceGetEnforcedPowerLimit(IntPtr device, out uint milliwatts);
    [DllImport(Lib)] static extern int nvmlDeviceGetUtilizationRates(IntPtr device, out Utilization util);
    [DllImport(Lib)] static extern int nvmlDeviceGetClockInfo(IntPtr device, int type, out uint mhz);
    [DllImport(Lib)] static extern int nvmlDeviceGetMemoryInfo(IntPtr device, out Memory mem);
    [DllImport(Lib)] static extern int nvmlDeviceGetNumFans(IntPtr device, out uint count);
    [DllImport(Lib)] static extern int nvmlDeviceGetFanSpeed_v2(IntPtr device, uint fan, out uint percent);
    [DllImport(Lib)] static extern int nvmlDeviceGetFanSpeed(IntPtr device, out uint percent);
    [DllImport(Lib)] static extern int nvmlDeviceGetFanSpeedRPM(IntPtr device, ref FanSpeedInfo info);
    [DllImport(Lib)] static extern int nvmlDeviceGetMinMaxFanSpeed(IntPtr device, out uint min, out uint max);
    [DllImport(Lib)] static extern int nvmlDeviceSetFanSpeed_v2(IntPtr device, uint fan, uint percent);
    [DllImport(Lib)] static extern int nvmlDeviceSetDefaultFanSpeed_v2(IntPtr device, uint fan);
    [DllImport(Lib)] static extern int nvmlSystemGetDriverVersion(byte[] version, uint length);
    [DllImport(Lib)] static extern IntPtr nvmlErrorString(int result);

    [StructLayout(LayoutKind.Sequential)] struct Utilization { public uint Gpu, Memory; }
    [StructLayout(LayoutKind.Sequential)] struct Memory { public ulong Total, Free, Used; }
    [StructLayout(LayoutKind.Sequential)] struct FanSpeedInfo { public uint Version, Fan, Speed; }

    static bool _init;
    public static string? Driver { get; private set; }

    readonly IntPtr _dev;
    readonly int _index;
    readonly uint _fans;
    bool _rpmWorks = true;
    float? _temp, _load, _watts, _powerPct, _clock, _memClock, _memUsed, _memTotal, _fanPct, _rpm;
    uint _limitMw;

    NvidiaGpu(IntPtr dev, int index, string name) : base(name, HardwareType.GpuNvidia, new Identifier("gpu-nvidia", index.ToString()))
    {
        _dev = dev; _index = index;
        try { if (nvmlDeviceGetNumFans(dev, out var n) == Ok) _fans = n; } catch { _fans = 0; }
        try { if (nvmlDeviceGetEnforcedPowerLimit(dev, out var mw) == Ok) _limitMw = mw; } catch { }
        Read();
        Add("GPU Core", 0, SensorType.Temperature, () => _temp);
        Add("GPU Core", 0, SensorType.Load, () => _load);
        Add("GPU Package", 0, SensorType.Power, () => _watts);
        if (_limitMw > 0) Add("GPU Power", 1, SensorType.Load, () => _powerPct);
        Add("GPU Core", 0, SensorType.Clock, () => _clock);
        Add("GPU Memory", 1, SensorType.Clock, () => _memClock);
        Add("GPU Memory Used", 0, SensorType.SmallData, () => _memUsed);
        Add("GPU Memory Total", 1, SensorType.SmallData, () => _memTotal);
        if (_fans > 0 || _fanPct != null)
        {
            if (_rpm != null) Add("GPU Fan", 0, SensorType.Fan, () => _rpm);
            var ctl = FanControl.TryCreate(this);
            var s = Add("GPU Fan", 0, SensorType.Control, () => _fanPct);
            if (ctl != null) s.Control = ctl;
            else LinuxHardware.Notes.Add("A placa de vídeo não deixa o Linux controlar a ventoinha dela (precisa do driver NVIDIA 520 ou mais novo). Ela fica no automático do driver.");
        }
    }

    public static List<NvidiaGpu> All()
    {
        var list = new List<NvidiaGpu>();
        if (Sysfs.Simulated && Environment.GetEnvironmentVariable("CENTRALDOPC_NVML") != "1") return list;
        try
        {
            if (!_init)
            {
                if (nvmlInit_v2() != Ok) return list;
                _init = true;
                var v = new byte[96];
                if (nvmlSystemGetDriverVersion(v, (uint)v.Length) == Ok) Driver = Str(v);
            }
            if (nvmlDeviceGetCount_v2(out var count) != Ok) return list;
            for (uint i = 0; i < count; i++)
            {
                if (nvmlDeviceGetHandleByIndex_v2(i, out var dev) != Ok) continue;
                var name = new byte[96];
                string n = nvmlDeviceGetName(dev, name, (uint)name.Length) == Ok ? Str(name) : "NVIDIA";
                list.Add(new NvidiaGpu(dev, (int)i, n));
            }
        }
        catch (DllNotFoundException) { }      // sem driver da NVIDIA
        catch (EntryPointNotFoundException) { }
        return list;
    }

    static string Str(byte[] b) => Encoding.UTF8.GetString(b, 0, Math.Max(0, Array.IndexOf(b, (byte)0) is int z && z >= 0 ? z : b.Length)).Trim();

    public static string Error(int code)
    {
        try { return Marshal.PtrToStringAnsi(nvmlErrorString(code)) ?? code.ToString(); }
        catch { return code.ToString(); }
    }

    public override void Update()
    {
        Read();
        base.Update();
    }

    void Read()
    {
        try { _temp = nvmlDeviceGetTemperature(_dev, 0, out var t) == Ok ? t : null; } catch { _temp = null; }
        try { _load = nvmlDeviceGetUtilizationRates(_dev, out var u) == Ok ? u.Gpu : null; } catch { _load = null; }
        try
        {
            if (nvmlDeviceGetPowerUsage(_dev, out var mw) == Ok)
            {
                _watts = MathF.Round(mw / 1000f, 1);
                _powerPct = _limitMw > 0 ? MathF.Round(100f * mw / _limitMw, 1) : null;
            }
            else _watts = _powerPct = null;
        }
        catch { _watts = _powerPct = null; }
        try { _clock = nvmlDeviceGetClockInfo(_dev, 0, out var c) == Ok ? c : null; } catch { _clock = null; }
        try { _memClock = nvmlDeviceGetClockInfo(_dev, 2, out var c) == Ok ? c : null; } catch { _memClock = null; }
        try
        {
            if (nvmlDeviceGetMemoryInfo(_dev, out var m) == Ok) { _memUsed = m.Used / 1048576f; _memTotal = m.Total / 1048576f; }
            else _memUsed = _memTotal = null;
        }
        catch { _memUsed = _memTotal = null; }
        try
        {
            if (_fans > 0 && nvmlDeviceGetFanSpeed_v2(_dev, 0, out var p) == Ok) _fanPct = p;
            else _fanPct = nvmlDeviceGetFanSpeed(_dev, out var p2) == Ok ? p2 : null;
        }
        catch { _fanPct = null; }
        if (_rpmWorks)
        {
            try
            {
                var info = new FanSpeedInfo { Version = (uint)Marshal.SizeOf<FanSpeedInfo>() | (1u << 24), Fan = 0 };
                if (nvmlDeviceGetFanSpeedRPM(_dev, ref info) == Ok) _rpm = info.Speed;
                else { _rpm = null; _rpmWorks = false; }
            }
            catch { _rpm = null; _rpmWorks = false; }   // driver antigo: sem RPM, só a porcentagem
        }
    }

    public static void Shutdown()
    {
        if (!_init) return;
        try { nvmlShutdown(); } catch { }
        _init = false;
    }

    /// <summary>Devolve a ventoinha da placa ao driver (usado ao abrir, se o serviço caiu com ela assumida).</summary>
    public static void RestoreFan(int index)
    {
        try
        {
            bool mine = !_init;
            if (mine && nvmlInit_v2() != Ok) return;
            if (nvmlDeviceGetHandleByIndex_v2((uint)index, out var dev) == Ok && nvmlDeviceGetNumFans(dev, out var n) == Ok)
                for (uint f = 0; f < n; f++) nvmlDeviceSetDefaultFanSpeed_v2(dev, f);
            if (mine) nvmlShutdown();
        }
        catch { }
    }

    sealed class FanControl : IControl
    {
        readonly NvidiaGpu _gpu;
        readonly float _min, _max;
        bool _manual;

        FanControl(NvidiaGpu gpu, float min, float max) { _gpu = gpu; _min = min; _max = max; }

        public static FanControl? TryCreate(NvidiaGpu gpu)
        {
            try
            {
                if (gpu._fans == 0 || nvmlDeviceGetMinMaxFanSpeed(gpu._dev, out var min, out var max) != Ok || max == 0) return null;
                return new FanControl(gpu, min, max);
            }
            catch { return null; }
        }

        public float MinSoftwareValue => _min;
        public float MaxSoftwareValue => _max;

        public void SetSoftware(float value)
        {
            uint pct = (uint)Math.Clamp(MathF.Round(value), _min, _max);
            if (!_manual) PwmOriginals.Set("nvml:" + _gpu._index, 0);
            for (uint f = 0; f < _gpu._fans; f++)
            {
                int r = nvmlDeviceSetFanSpeed_v2(_gpu._dev, f, pct);
                if (r != Ok) throw new IOException("a NVML recusou: " + Error(r));
            }
            _manual = true;
        }

        public void SetDefault()
        {
            if (!_manual) return;
            _manual = false;
            for (uint f = 0; f < _gpu._fans; f++)
                try { nvmlDeviceSetDefaultFanSpeed_v2(_gpu._dev, f); } catch { }
            PwmOriginals.Remove("nvml:" + _gpu._index);
        }
    }
}

/// <summary>SMART do NVMe (vida útil, reserva, total gravado) pelo comando de administração "Get Log Page".</summary>
static class NvmeSmart
{
    [StructLayout(LayoutKind.Sequential)]
    struct AdminCmd
    {
        public byte Opcode, Flags;
        public ushort Rsvd1;
        public uint Nsid, Cdw2, Cdw3;
        public ulong Metadata, Addr;
        public uint MetadataLen, DataLen, Cdw10, Cdw11, Cdw12, Cdw13, Cdw14, Cdw15, TimeoutMs, Result;
    }

    const ulong NvmeIoctlAdminCmd = 0xC0484E41;   // _IOWR('N', 0x41, struct nvme_admin_cmd) com 72 bytes
    [DllImport("libc", SetLastError = true)] static extern int open([MarshalAs(UnmanagedType.LPStr)] string path, int flags);
    [DllImport("libc", SetLastError = true)] static extern int close(int fd);
    [DllImport("libc", SetLastError = true)] static extern unsafe int ioctl(int fd, ulong request, AdminCmd* cmd);

    public static byte[]? Read(string device)
    {
        // Teste: um arquivo com os 512 bytes do log no lugar do dispositivo
        if (Sysfs.Simulated) { try { var b = File.ReadAllBytes(device + ".smart"); return b.Length >= 512 ? b : null; } catch { return null; } }
        if (Marshal.SizeOf<AdminCmd>() != 72) return null;
        int fd = -1;
        try
        {
            fd = open(device, 0 /* O_RDONLY */);
            if (fd < 0) return null;
            var buf = new byte[512];
            unsafe
            {
                fixed (byte* p = buf)
                {
                    var cmd = new AdminCmd
                    {
                        Opcode = 0x02, Nsid = 0xFFFFFFFF, Addr = (ulong)p, DataLen = 512,
                        Cdw10 = (127u << 16) | 0x02,   // 128 palavras do log 02h (SMART / Health Information)
                    };
                    if (ioctl(fd, NvmeIoctlAdminCmd, &cmd) != 0) return null;
                }
            }
            return buf;
        }
        catch { return null; }
        finally { if (fd >= 0) close(fd); }
    }
}
