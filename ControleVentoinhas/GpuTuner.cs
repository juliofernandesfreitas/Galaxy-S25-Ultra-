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
    /// <summary>Caminho do Afterburner (NVAPI) para os clocks; null = usa a NVML.</summary>
    readonly NvApiOc? _api;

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
        _err = Fn<FnErr>("nvmlErrorString");
        if (init == null || init() != NVML_SUCCESS) { why = "Não consegui iniciar a NVML."; return; }
        _shutdown = Fn<FnVoid>("nvmlShutdown");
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
        _dev = dev;
        // Clocks: primeiro a NVAPI (funciona em todas as GeForce no Windows, inclusive GTX 10xx); se não der, a NVML.
        _api = NvApiOc.TryOpen();
        if (_api != null)
        {
            CoreRange = _api.CoreRange; MemRange = _api.MemRange;
            CanCore = _api.CanCore; CanMem = _api.CanMem;
        }
        else
        {
            CoreRange = OffsetRange(dev, CLOCK_GRAPHICS, "nvmlDeviceGetGpcClkMinMaxVfOffset");
            MemRange = OffsetRange(dev, CLOCK_MEM, "nvmlDeviceGetMemClkMinMaxVfOffset");
            CanCore = CoreRange.Max > 0 && (_setOffsets != null || _setGpcOld != null);
            CanMem = MemRange.Max > 0 && (_setOffsets != null || _setMemOld != null);
        }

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
        if (_api != null && _api.Read() is { } r) return type == CLOCK_GRAPHICS ? r.Core : r.Mem;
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
        if (_api != null)
            return _api.Set(type == CLOCK_GRAPHICS ? mhz : null, type == CLOCK_MEM ? mhz : null) == 0 ? NVML_SUCCESS : NVML_ERROR_NOT_SUPPORTED;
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

/// <summary>
/// Offsets de clock pela NVAPI (nvapi64.dll), o mesmo caminho do MSI Afterburner. Funciona nas GeForce
/// antigas (Pascal: GTX 10xx) em que a NVML do Windows não deixa mudar o clock.
/// Usa só o P-state 0 e os domínios núcleo (0) e memória (4). Não mexe em tensão.
/// </summary>
public sealed class NvApiOc
{
    const uint ID_Initialize = 0x0150E828, ID_EnumPhysicalGPUs = 0xE5AC921F, ID_GetPstates20 = 0x6FF81213, ID_SetPstates20 = 0x0F4DAE6B;
    const int DOMAIN_GRAPHICS = 0, DOMAIN_MEMORY = 4;
    // NV_GPU_PERF_PSTATES20_INFO_V1: cabeçalho de 20 bytes + 16 P-states de 456 bytes.
    const int InfoSize = 20 + 16 * 456, PstateSize = 456, ClockSize = 44;
    const uint InfoVersion1 = InfoSize | (1u << 16);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate IntPtr FnQuery(uint id);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int FnInit();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int FnEnum([Out] IntPtr[] handles, out int count);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int FnPstates(IntPtr gpu, IntPtr info);

    readonly IntPtr _gpu;
    readonly FnPstates _get, _set;

    public (int Min, int Max) CoreRange { get; private set; }
    public (int Min, int Max) MemRange { get; private set; }
    public bool CanCore => CoreRange.Max > 0;
    public bool CanMem => MemRange.Max > 0;

    NvApiOc(IntPtr gpu, FnPstates get, FnPstates set) { _gpu = gpu; _get = get; _set = set; }

    // Os delegates consultados vivem enquanto o módulo permanecer carregado.
    static readonly Lazy<IntPtr> Module = new(() =>
        NativeLibrary.TryLoad(Path.Combine(Environment.SystemDirectory, "nvapi64.dll"), out var lib) ? lib : IntPtr.Zero);

    public static NvApiOc? TryOpen()
    {
        try
        {
            var lib = Module.Value;
            if (lib == IntPtr.Zero || !NativeLibrary.TryGetExport(lib, "nvapi_QueryInterface", out var q)) return null;
            var query = Marshal.GetDelegateForFunctionPointer<FnQuery>(q);
            T? F<T>(uint id) where T : Delegate { var p = query(id); return p == IntPtr.Zero ? null : Marshal.GetDelegateForFunctionPointer<T>(p); }
            var init = F<FnInit>(ID_Initialize); var en = F<FnEnum>(ID_EnumPhysicalGPUs);
            var get = F<FnPstates>(ID_GetPstates20); var set = F<FnPstates>(ID_SetPstates20);
            if (init == null || en == null || get == null || set == null || init() != 0) return null;
            var handles = new IntPtr[64];
            if (en(handles, out int n) != 0 || n < 1) return null;
            var o = new NvApiOc(handles[0], get, set);
            o.ReadRanges();
            return o.CanCore || o.CanMem ? o : null;
        }
        catch { return null; }
    }

    /// <summary>Lê os P-states. Devolve (offset atual, mín, máx) em MHz por domínio.</summary>
    Dictionary<int, (int Cur, int Min, int Max)>? ReadP0()
    {
        IntPtr buf = Marshal.AllocHGlobal(InfoSize);
        try
        {
            unsafe { new Span<byte>((void*)buf, InfoSize).Clear(); }
            Marshal.WriteInt32(buf, 0, (int)InfoVersion1);
            if (_get(_gpu, buf) != 0) return null;
            int numPstates = Marshal.ReadInt32(buf, 8), numClocks = Marshal.ReadInt32(buf, 12);
            var res = new Dictionary<int, (int, int, int)>();
            for (int p = 0; p < Math.Min(numPstates, 16); p++)
            {
                int pb = 20 + p * PstateSize;
                if (Marshal.ReadInt32(buf, pb) != 0) continue;     // só P0
                for (int c = 0; c < Math.Min(numClocks, 8); c++)
                {
                    int cb = pb + 8 + c * ClockSize;
                    int domain = Marshal.ReadInt32(buf, cb);
                    bool editable = (Marshal.ReadInt32(buf, cb + 8) & 1) != 0;
                    if (!editable) continue;
                    res[domain] = (Marshal.ReadInt32(buf, cb + 12) / 1000, Marshal.ReadInt32(buf, cb + 16) / 1000, Marshal.ReadInt32(buf, cb + 20) / 1000);
                }
            }
            return res;
        }
        finally { Marshal.FreeHGlobal(buf); }
    }

    void ReadRanges()
    {
        var d = ReadP0();
        if (d == null) return;
        if (d.TryGetValue(DOMAIN_GRAPHICS, out var g) && g.Max > g.Min) CoreRange = (g.Min, g.Max);
        if (d.TryGetValue(DOMAIN_MEMORY, out var m) && m.Max > m.Min) MemRange = (m.Min, m.Max);
    }

    public (int Core, int Mem)? Read()
    {
        var d = ReadP0();
        if (d == null) return null;
        return (d.TryGetValue(DOMAIN_GRAPHICS, out var g) ? g.Cur : 0, d.TryGetValue(DOMAIN_MEMORY, out var m) ? m.Cur : 0);
    }

    /// <summary>Aplica os offsets (MHz) no P0. Devolve o código da NVAPI (0 = deu certo).</summary>
    public int Set(int? coreMhz, int? memMhz)
    {
        var clocks = new List<(int Domain, int KHz)>();
        if (coreMhz is int c && CanCore) clocks.Add((DOMAIN_GRAPHICS, Math.Clamp(c, CoreRange.Min, CoreRange.Max) * 1000));
        if (memMhz is int m && CanMem) clocks.Add((DOMAIN_MEMORY, Math.Clamp(m, MemRange.Min, MemRange.Max) * 1000));
        if (clocks.Count == 0) return 0;
        IntPtr buf = Marshal.AllocHGlobal(InfoSize);
        try
        {
            unsafe { new Span<byte>((void*)buf, InfoSize).Clear(); }
            Marshal.WriteInt32(buf, 0, (int)InfoVersion1);
            Marshal.WriteInt32(buf, 8, 1);                 // numPstates
            Marshal.WriteInt32(buf, 12, clocks.Count);     // numClocks
            Marshal.WriteInt32(buf, 16, 0);                // numBaseVoltages
            Marshal.WriteInt32(buf, 20, 0);                // pstates[0].pstateId = P0
            for (int i = 0; i < clocks.Count; i++)
            {
                int cb = 20 + 8 + i * ClockSize;
                Marshal.WriteInt32(buf, cb, clocks[i].Domain);
                Marshal.WriteInt32(buf, cb + 12, clocks[i].KHz);
            }
            return _set(_gpu, buf);
        }
        finally { Marshal.FreeHGlobal(buf); }
    }
}
