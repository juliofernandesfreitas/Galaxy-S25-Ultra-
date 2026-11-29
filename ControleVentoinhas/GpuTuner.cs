using System.Runtime.InteropServices;
using System.Text;

namespace ControleVentoinhas;

/// <summary>Ajustes de overclock da placa de vídeo. Tudo relativo ao padrão de fábrica (0 / 100% = padrão).</summary>
public sealed record GpuOcSettings(int CoreOffset, int MemOffset, int PowerPercent)
{
    public static readonly GpuOcSettings Stock = new(0, 0, 100);
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsStock => CoreOffset == 0 && MemOffset == 0 && PowerPercent == 100;
    public override string ToString() =>
        IsStock ? "padrão de fábrica" : $"núcleo {CoreOffset:+0;-0;0} MHz, memória {MemOffset:+0;-0;0} MHz, energia {PowerPercent}%";
}

/// <summary>Leitura da placa num instante.</summary>
public sealed record GpuState(
    float? TempC, float? CoreMHz, float? MemMHz, float? PowerW, float? UtilPct,
    bool PowerCapped, bool ThermalCapped, bool Lost, string? Error);

/// <summary>Placa de vídeo que o programa consegue ajustar.</summary>
public interface IGpuTuner : IDisposable
{
    string Name { get; }
    string Vendor { get; }
    string Driver { get; }
    bool CanCore { get; }
    bool CanMem { get; }
    bool CanPower { get; }
    /// <summary>Faixas que o driver aceita (offset em MHz; energia em % do padrão).</summary>
    (int Min, int Max) CoreRange { get; }
    (int Min, int Max) MemRange { get; }
    (int Min, int Max) PowerRange { get; }
    float DefaultPowerW { get; }
    GpuOcSettings Current { get; }
    GpuState Read();
    /// <summary>Aplica os ajustes. Devolve null se deu certo, ou a mensagem de erro.</summary>
    string? Apply(GpuOcSettings s);
}

public static class GpuTuners
{
    /// <summary>Procura uma placa que dê para ajustar. <paramref name="why"/> explica quando não acha.</summary>
    public static IGpuTuner? Detect(string? gpuName, out string why)
    {
        why = "";
        if (!OperatingSystem.IsWindows()) { why = "Só funciona no Windows."; return null; }
        string n = gpuName ?? "";
        bool amd = n.Contains("Radeon", StringComparison.OrdinalIgnoreCase) || n.Contains("AMD", StringComparison.OrdinalIgnoreCase);
        bool intel = n.Contains("Intel", StringComparison.OrdinalIgnoreCase) || n.Contains("Arc", StringComparison.OrdinalIgnoreCase);
        try
        {
            var nv = NvmlTuner.TryOpen(out why);
            if (nv != null) return nv;
        }
        catch (Exception ex) { why = "Erro ao abrir o driver da NVIDIA: " + ex.Message; }
        if (amd) why = $"Placa AMD ({n}): o overclock pela AMD ainda não foi feito neste programa.";
        else if (intel) why = $"Placa Intel ({n}): overclock não suportado.";
        else if (string.IsNullOrEmpty(why)) why = "Nenhuma placa de vídeo compatível encontrada.";
        return null;
    }
}

/// <summary>
/// Placas NVIDIA, pela NVML (nvml.dll, vem com o driver). É a biblioteca oficial que o nvidia-smi usa.
/// Não mexe em tensão: só offset de clock (núcleo e memória) e limite de energia, que o driver
/// mantém dentro do que o vBIOS da placa permite.
/// </summary>
public sealed class NvmlTuner : IGpuTuner
{
    // ---- Códigos e tipos da NVML ----
    const int NVML_SUCCESS = 0, NVML_ERROR_NOT_SUPPORTED = 3, NVML_ERROR_NO_PERMISSION = 4, NVML_ERROR_GPU_IS_LOST = 15;
    const int CLOCK_GRAPHICS = 0, CLOCK_MEM = 2;
    const ulong REASON_SW_POWER_CAP = 0x4, REASON_HW_SLOWDOWN = 0x8, REASON_SW_THERMAL = 0x20, REASON_HW_THERMAL = 0x40, REASON_HW_POWER_BRAKE = 0x80;

    [StructLayout(LayoutKind.Sequential)]
    struct NvmlUtilization { public uint Gpu; public uint Memory; }

    [StructLayout(LayoutKind.Sequential)]
    struct NvmlClockOffset
    {
        public uint Version;
        public int Type;          // nvmlClockType_t
        public int PState;        // nvmlPstates_t (0 = P0)
        public int ClockOffsetMHz;
        public int MinClockOffsetMHz;
        public int MaxClockOffsetMHz;
    }
    static readonly uint ClockOffsetV1 = (uint)Marshal.SizeOf<NvmlClockOffset>() | (1u << 24);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int FnVoid();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int FnHandleByIndex(uint i, out IntPtr dev);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int FnUint(out uint v);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int FnStr(IntPtr dev, byte[] buf, uint len);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int FnSysStr(byte[] buf, uint len);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int FnDevUint(IntPtr dev, out uint v);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int FnDevArgUint(IntPtr dev, int arg, out uint v);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int FnDevUint2(IntPtr dev, out uint a, out uint b);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int FnDevSetUint(IntPtr dev, uint v);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int FnDevInt(IntPtr dev, out int v);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int FnDevInt2(IntPtr dev, out int a, out int b);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int FnDevSetInt(IntPtr dev, int v);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int FnDevUtil(IntPtr dev, out NvmlUtilization u);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int FnDevUlong(IntPtr dev, out ulong v);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int FnDevOffset(IntPtr dev, ref NvmlClockOffset o);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate IntPtr FnErr(int code);

    readonly IntPtr _lib, _dev;
    readonly object _lock = new();
    bool _disposed;

    T? Fn<T>(string name) where T : Delegate =>
        NativeLibrary.TryGetExport(_lib, name, out var p) ? Marshal.GetDelegateForFunctionPointer<T>(p) : null;

    readonly FnDevArgUint? _temp, _clock;
    readonly FnDevUint? _power, _powerLimit;
    readonly FnDevSetUint? _setPower;
    readonly FnDevUtil? _util;
    readonly FnDevUlong? _reasons;
    readonly FnDevOffset? _getOffsets, _setOffsets;
    readonly FnDevSetInt? _setGpcOld, _setMemOld;
    readonly FnDevInt? _getGpcOld, _getMemOld;
    readonly FnErr? _err;
    readonly FnVoid? _shutdown;
    readonly uint _powerMinMw, _powerMaxMw, _powerDefMw;

    public string Name { get; } = "NVIDIA";
    public string Vendor => "NVIDIA";
    public string Driver { get; } = "";
    public bool CanCore { get; }
    public bool CanMem { get; }
    public bool CanPower { get; }
    public (int Min, int Max) CoreRange { get; }
    public (int Min, int Max) MemRange { get; }
    public (int Min, int Max) PowerRange { get; }
    public float DefaultPowerW => _powerDefMw / 1000f;
    public GpuOcSettings Current { get; private set; } = GpuOcSettings.Stock;

    public static NvmlTuner? TryOpen(out string why)
    {
        why = "";
        IntPtr lib = IntPtr.Zero;
        foreach (var path in new[]
        {
            "nvml.dll",
            Path.Combine(Environment.SystemDirectory, "nvml.dll"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "NVIDIA Corporation", "NVSMI", "nvml.dll"),
        })
            if (NativeLibrary.TryLoad(path, out lib)) break;
        if (lib == IntPtr.Zero) { why = "Driver da NVIDIA não encontrado (nvml.dll)."; return null; }
        try
        {
            var t = new NvmlTuner(lib, out why);
            if (t._dev != IntPtr.Zero) return t;
            t.Dispose();
        }
        catch (Exception ex) { why = "Erro na NVML: " + ex.Message; }
        return null;
    }

    NvmlTuner(IntPtr lib, out string why)
    {
        _lib = lib;
        why = "";
        var init = Fn<FnVoid>("nvmlInit_v2") ?? Fn<FnVoid>("nvmlInit");
        _shutdown = Fn<FnVoid>("nvmlShutdown");
        _err = Fn<FnErr>("nvmlErrorString");
        if (init == null || init() != NVML_SUCCESS) { why = "Não consegui iniciar a NVML."; return; }
        var count = Fn<FnUint>("nvmlDeviceGetCount_v2") ?? Fn<FnUint>("nvmlDeviceGetCount");
        if (count == null || count(out uint n) != NVML_SUCCESS || n == 0) { why = "Nenhuma placa NVIDIA encontrada."; return; }
        var byIndex = Fn<FnHandleByIndex>("nvmlDeviceGetHandleByIndex_v2") ?? Fn<FnHandleByIndex>("nvmlDeviceGetHandleByIndex");
        if (byIndex == null || byIndex(0, out var dev) != NVML_SUCCESS) { why = "Não consegui abrir a placa NVIDIA."; return; }

        var name = new byte[96];
        if (Fn<FnStr>("nvmlDeviceGetName") is { } gn && gn(dev, name, (uint)name.Length) == NVML_SUCCESS) Name = CStr(name);
        var drv = new byte[80];
        if (Fn<FnSysStr>("nvmlSystemGetDriverVersion") is { } gd && gd(drv, (uint)drv.Length) == NVML_SUCCESS) Driver = CStr(drv);

        _temp = Fn<FnDevArgUint>("nvmlDeviceGetTemperature");
        _clock = Fn<FnDevArgUint>("nvmlDeviceGetClockInfo");
        _power = Fn<FnDevUint>("nvmlDeviceGetPowerUsage");
        _powerLimit = Fn<FnDevUint>("nvmlDeviceGetPowerManagementLimit");
        _setPower = Fn<FnDevSetUint>("nvmlDeviceSetPowerManagementLimit");
        _util = Fn<FnDevUtil>("nvmlDeviceGetUtilizationRates");
        _reasons = Fn<FnDevUlong>("nvmlDeviceGetCurrentClocksEventReasons") ?? Fn<FnDevUlong>("nvmlDeviceGetCurrentClocksThrottleReasons");
        _getOffsets = Fn<FnDevOffset>("nvmlDeviceGetClockOffsets");
        _setOffsets = Fn<FnDevOffset>("nvmlDeviceSetClockOffsets");
        _getGpcOld = Fn<FnDevInt>("nvmlDeviceGetGpcClkVfOffset");
        _setGpcOld = Fn<FnDevSetInt>("nvmlDeviceSetGpcClkVfOffset");
        _getMemOld = Fn<FnDevInt>("nvmlDeviceGetMemClkVfOffset");
        _setMemOld = Fn<FnDevSetInt>("nvmlDeviceSetMemClkVfOffset");

        // Limite de energia
        if (Fn<FnDevUint2>("nvmlDeviceGetPowerManagementLimitConstraints") is { } lc && lc(dev, out _powerMinMw, out _powerMaxMw) == NVML_SUCCESS &&
            Fn<FnDevUint>("nvmlDeviceGetPowerManagementDefaultLimit") is { } dl && dl(dev, out _powerDefMw) == NVML_SUCCESS && _powerDefMw > 0 && _setPower != null)
        {
            CanPower = _powerMaxMw > _powerMinMw;
            PowerRange = ((int)Math.Ceiling(_powerMinMw * 100.0 / _powerDefMw), (int)Math.Floor(_powerMaxMw * 100.0 / _powerDefMw));
        }

        // Faixa de offset de clock (driver novo: GetClockOffsets; antigo: GetGpcClkMinMaxVfOffset)
        CoreRange = OffsetRange(dev, CLOCK_GRAPHICS, "nvmlDeviceGetGpcClkMinMaxVfOffset");
        MemRange = OffsetRange(dev, CLOCK_MEM, "nvmlDeviceGetMemClkMinMaxVfOffset");
        CanCore = CoreRange.Max > 0 && (_setOffsets != null || _setGpcOld != null);
        CanMem = MemRange.Max > 0 && (_setOffsets != null || _setMemOld != null);

        _dev = dev;
        Current = new GpuOcSettings(ReadOffset(CLOCK_GRAPHICS) ?? 0, ReadOffset(CLOCK_MEM) ?? 0,
            _powerLimit != null && _powerDefMw > 0 && _powerLimit(dev, out uint pl) == NVML_SUCCESS ? (int)Math.Round(pl * 100.0 / _powerDefMw) : 100);
        if (!CanCore && !CanMem && !CanPower) why = $"{Name}: o driver não deixa ajustar clock nem energia (driver {Driver}). Atualize o driver da NVIDIA.";
    }

    (int, int) OffsetRange(IntPtr dev, int type, string oldFn)
    {
        if (_getOffsets != null)
        {
            var o = new NvmlClockOffset { Version = ClockOffsetV1, Type = type, PState = 0 };
            if (_getOffsets(dev, ref o) == NVML_SUCCESS && o.MaxClockOffsetMHz > o.MinClockOffsetMHz) return (o.MinClockOffsetMHz, o.MaxClockOffsetMHz);
        }
        if (Fn<FnDevInt2>(oldFn) is { } mm && mm(dev, out int min, out int max) == NVML_SUCCESS && max > min) return (min, max);
        return (0, 0);
    }

    int? ReadOffset(int type)
    {
        if (_getOffsets != null)
        {
            var o = new NvmlClockOffset { Version = ClockOffsetV1, Type = type, PState = 0 };
            if (_getOffsets(_dev, ref o) == NVML_SUCCESS) return o.ClockOffsetMHz;
        }
        var old = type == CLOCK_GRAPHICS ? _getGpcOld : _getMemOld;
        return old != null && old(_dev, out int v) == NVML_SUCCESS ? v : null;
    }

    int SetOffset(int type, int mhz)
    {
        if (_setOffsets != null)
        {
            var o = new NvmlClockOffset { Version = ClockOffsetV1, Type = type, PState = 0, ClockOffsetMHz = mhz };
            int r = _setOffsets(_dev, ref o);
            if (r == NVML_SUCCESS) return r;
            var oldFn = type == CLOCK_GRAPHICS ? _setGpcOld : _setMemOld;
            if (oldFn == null) return r;
        }
        var old = type == CLOCK_GRAPHICS ? _setGpcOld : _setMemOld;
        return old?.Invoke(_dev, mhz) ?? NVML_ERROR_NOT_SUPPORTED;
    }

    static string CStr(byte[] b) { int z = Array.IndexOf(b, (byte)0); return Encoding.UTF8.GetString(b, 0, z < 0 ? b.Length : z).Trim(); }

    string Err(int code)
    {
        string? s = null;
        try { if (_err != null) s = Marshal.PtrToStringAnsi(_err(code)); } catch { }
        return code switch
        {
            NVML_ERROR_NO_PERMISSION => "sem permissão (o programa precisa rodar como administrador)",
            NVML_ERROR_NOT_SUPPORTED => "o driver não suporta este ajuste nesta placa",
            NVML_ERROR_GPU_IS_LOST => "a placa de vídeo parou de responder",
            _ => s ?? $"erro {code}"
        };
    }

    public GpuState Read()
    {
        lock (_lock)
        {
            if (_disposed) return new GpuState(null, null, null, null, null, false, false, true, "fechado");
            bool lost = false;
            float? U(Func<(int, uint)> f) { var (r, v) = f(); if (r == NVML_ERROR_GPU_IS_LOST) lost = true; return r == NVML_SUCCESS ? v : null; }
            float? temp = _temp == null ? null : U(() => (_temp(_dev, 0, out uint v), v));
            float? core = _clock == null ? null : U(() => (_clock(_dev, CLOCK_GRAPHICS, out uint v), v));
            float? mem = _clock == null ? null : U(() => (_clock(_dev, CLOCK_MEM, out uint v), v));
            float? pw = _power == null ? null : U(() => (_power(_dev, out uint v), v)) / 1000f;
            float? util = null;
            if (_util != null) { int r = _util(_dev, out var u); if (r == NVML_SUCCESS) util = u.Gpu; else if (r == NVML_ERROR_GPU_IS_LOST) lost = true; }
            bool powerCap = false, thermal = false;
            if (_reasons != null && _reasons(_dev, out ulong rs) == NVML_SUCCESS)
            {
                powerCap = (rs & (REASON_SW_POWER_CAP | REASON_HW_POWER_BRAKE)) != 0;
                thermal = (rs & (REASON_SW_THERMAL | REASON_HW_THERMAL | REASON_HW_SLOWDOWN)) != 0;
            }
            return new GpuState(temp, core, mem, pw, util, powerCap, thermal, lost, lost ? "a placa de vídeo parou de responder" : null);
        }
    }

    public string? Apply(GpuOcSettings s)
    {
        lock (_lock)
        {
            if (_disposed) return "fechado";
            var errors = new List<string>();
            // Ordem segura: ao subir, primeiro energia, depois clocks; ao descer, o contrário não importa (offsets são aplicados na hora).
            if (CanPower && s.PowerPercent != Current.PowerPercent)
            {
                int pct = Math.Clamp(s.PowerPercent, PowerRange.Min, PowerRange.Max);
                uint mw = (uint)Math.Clamp(_powerDefMw * pct / 100.0, _powerMinMw, _powerMaxMw);
                int r = _setPower!(_dev, mw);
                if (r != NVML_SUCCESS) errors.Add("energia: " + Err(r));
            }
            if (CanCore && s.CoreOffset != Current.CoreOffset)
            {
                int r = SetOffset(CLOCK_GRAPHICS, Math.Clamp(s.CoreOffset, CoreRange.Min, CoreRange.Max));
                if (r != NVML_SUCCESS) errors.Add("núcleo: " + Err(r));
            }
            if (CanMem && s.MemOffset != Current.MemOffset)
            {
                int r = SetOffset(CLOCK_MEM, Math.Clamp(s.MemOffset, MemRange.Min, MemRange.Max));
                if (r != NVML_SUCCESS) errors.Add("memória: " + Err(r));
            }
            int pNow = _powerLimit != null && _powerDefMw > 0 && _powerLimit(_dev, out uint pl) == NVML_SUCCESS ? (int)Math.Round(pl * 100.0 / _powerDefMw) : s.PowerPercent;
            Current = new GpuOcSettings(ReadOffset(CLOCK_GRAPHICS) ?? s.CoreOffset, ReadOffset(CLOCK_MEM) ?? s.MemOffset, pNow);
            return errors.Count == 0 ? null : string.Join("; ", errors);
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            try { _shutdown?.Invoke(); } catch { }
            try { NativeLibrary.Free(_lib); } catch { }
        }
    }
}
