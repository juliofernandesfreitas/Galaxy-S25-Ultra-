using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace ControleVentoinhas;

/// <summary>
/// Monitor por DDC/CI no Windows (3.30): API de configuração de monitores (dxva2.dll), sem programa extra e sem administrador.
/// Cada chamada acha o monitor de novo (o identificador físico do Windows só vale enquanto está aberto).
/// Só compilado aqui: nunca rodou num Windows com monitor de verdade.
/// </summary>
public static class MonitorBackend
{
    public const string Name = "dxva2";
    public static bool ScreenPowerSupported => true;

    // ---------- Windows ----------
    delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdc, ref RECT rect, IntPtr data);

    [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct MONITORINFOEX
    {
        public int cbSize; public RECT rcMonitor; public RECT rcWork; public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szDevice;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct DISPLAY_DEVICE
    {
        public int cb;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceString;
        public int StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceID;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceKey;
    }

    // PHYSICAL_MONITOR é empacotado de 1 em 1 byte no cabeçalho do Windows
    [StructLayout(LayoutKind.Sequential, Pack = 1, CharSet = CharSet.Unicode)]
    struct PHYSICAL_MONITOR
    {
        public IntPtr hPhysicalMonitor;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szPhysicalMonitorDescription;
    }

    [DllImport("user32.dll")] static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc proc, IntPtr data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFOEX info);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool EnumDisplayDevices(string? device, uint index, ref DISPLAY_DEVICE dd, uint flags);
    [DllImport("user32.dll", SetLastError = true)] static extern IntPtr SendMessageTimeout(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, uint flags, uint timeout, out IntPtr result);
    [DllImport("user32.dll")] static extern void mouse_event(uint flags, int dx, int dy, uint data, UIntPtr extra);
    [DllImport("dxva2.dll")] static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(IntPtr hMonitor, out uint count);
    [DllImport("dxva2.dll")] static extern bool GetPhysicalMonitorsFromHMONITOR(IntPtr hMonitor, uint count, [Out] PHYSICAL_MONITOR[] monitors);
    [DllImport("dxva2.dll")] static extern bool DestroyPhysicalMonitors(uint count, PHYSICAL_MONITOR[] monitors);
    [DllImport("dxva2.dll", SetLastError = true)] static extern bool GetVCPFeatureAndVCPFeatureReply(IntPtr hMonitor, byte code, out uint type, out uint current, out uint max);
    [DllImport("dxva2.dll", SetLastError = true)] static extern bool SetVCPFeature(IntPtr hMonitor, byte code, uint value);
    [DllImport("dxva2.dll", SetLastError = true)] static extern bool GetCapabilitiesStringLength(IntPtr hMonitor, out uint length);
    [DllImport("dxva2.dll", SetLastError = true)] static extern bool CapabilitiesRequestAndCapabilitiesReply(IntPtr hMonitor, [Out] byte[] buffer, uint length);

    static List<(IntPtr Handle, MONITORINFOEX Info)> Displays()
    {
        var list = new List<(IntPtr, MONITORINFOEX)>();
        MonitorEnumProc cb = (IntPtr h, IntPtr dc, ref RECT r, IntPtr d) =>
        {
            var mi = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>(), szDevice = "" };
            if (GetMonitorInfo(h, ref mi)) list.Add((h, mi));
            return true;
        };
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, cb, IntPtr.Zero);
        GC.KeepAlive(cb);
        return list;
    }

    static PHYSICAL_MONITOR[] Physical(IntPtr h)
    {
        if (!GetNumberOfPhysicalMonitorsFromHMONITOR(h, out uint n) || n == 0) return [];
        var arr = new PHYSICAL_MONITOR[n];
        return GetPhysicalMonitorsFromHMONITOR(h, n, arr) ? arr : [];
    }

    /// <summary>Abre o monitor da chave ("\\.\DISPLAY1|0"), roda `f` e fecha.</summary>
    static T With<T>(string key, Func<IntPtr, T> f)
    {
        int bar = key.LastIndexOf('|');
        string device = bar < 0 ? key : key[..bar];
        int index = bar < 0 || !int.TryParse(key[(bar + 1)..], out int i) ? 0 : i;
        foreach (var (h, info) in Displays())
        {
            if (!string.Equals(info.szDevice, device, StringComparison.OrdinalIgnoreCase)) continue;
            var arr = Physical(h);
            try
            {
                if (index < arr.Length) return f(arr[index].hPhysicalMonitor);
            }
            finally { if (arr.Length > 0) DestroyPhysicalMonitors((uint)arr.Length, arr); }
        }
        throw new InvalidOperationException("O monitor não está mais ligado.");
    }

    public static MonitorScanResult Scan()
    {
        var found = new List<RawMonitor>();
        foreach (var (h, info) in Displays())
        {
            var arr = Physical(h);
            try
            {
                for (int i = 0; i < arr.Length; i++)
                {
                    string? deviceString = null, deviceId = null;
                    try
                    {
                        var dd = new DISPLAY_DEVICE { cb = Marshal.SizeOf<DISPLAY_DEVICE>(), DeviceName = "", DeviceString = "", DeviceID = "", DeviceKey = "" };
                        if (EnumDisplayDevices(info.szDevice, (uint)i, ref dd, 0)) { deviceString = dd.DeviceString; deviceId = dd.DeviceID; }
                    }
                    catch { }
                    var edid = ReadEdid(deviceId);
                    string? model = edid?.Name ?? (string.IsNullOrWhiteSpace(deviceString) ? arr[i].szPhysicalMonitorDescription : deviceString);
                    found.Add(new RawMonitor(info.szDevice + "|" + i, edid?.Mfg, model, edid?.ProductCode, edid?.Serial, info.szDevice.TrimStart('\\', '.'), (info.dwFlags & 1) != 0));
                }
            }
            finally { if (arr.Length > 0) DestroyPhysicalMonitors((uint)arr.Length, arr); }
        }
        return new(MonitorScanStatus.Ok, found.Count == 0 ? "O Windows não listou nenhum monitor com DDC/CI." : null, found, []);
    }

    /// <summary>EDID do monitor pelo registro: DeviceID "MONITOR\GSM5B7F\{guid}\0001" → Enum\DISPLAY\GSM5B7F\*\Device Parameters\EDID.</summary>
    static EdidInfo? ReadEdid(string? deviceId)
    {
        try
        {
            if (string.IsNullOrEmpty(deviceId)) return null;
            var parts = deviceId.Split('\\');
            if (parts.Length < 4) return null;
            string driver = parts[2] + "\\" + parts[3];
            using var root = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\DISPLAY\" + parts[1]);
            if (root == null) return null;
            EdidInfo? any = null;
            foreach (string inst in root.GetSubKeyNames())
            {
                using var k = root.OpenSubKey(inst);
                using var dp = k?.OpenSubKey("Device Parameters");
                if (dp?.GetValue("EDID") is not byte[] bytes) continue;
                var info = MonitorModel.ParseEdid(bytes);
                if (info == null) continue;
                if (string.Equals(k!.GetValue("Driver") as string, driver, StringComparison.OrdinalIgnoreCase)) return info;
                any ??= info;
            }
            return any;
        }
        catch { return null; }
    }

    public static Dictionary<int, VcpReading> Get(string key, int[] codes, out string? error)
    {
        string? err = null;
        var r = With(key, h =>
        {
            var d = new Dictionary<int, VcpReading>();
            foreach (int code in codes)
            {
                if (GetVCPFeatureAndVCPFeatureReply(h, (byte)code, out _, out uint cur, out uint max)) d[code] = new VcpReading((int)cur, (int)max);
                else err ??= "erro " + Marshal.GetLastWin32Error();
                Thread.Sleep(40);   // o DDC/CI pede uma pausa entre comandos
            }
            return d;
        });
        error = r.Count > 0 ? null : "o monitor não respondeu (" + err + ")";
        return r;
    }

    public static bool Set(string key, int code, int value, out string? error)
    {
        string? err = null;
        bool ok = With(key, h =>
        {
            bool done = SetVCPFeature(h, (byte)code, (uint)value);
            if (!done) err = "erro " + Marshal.GetLastWin32Error();
            Thread.Sleep(50);
            return done;
        });
        error = err;
        return ok;
    }

    public static Dictionary<int, List<int>>? Caps(string key)
    {
        string? text = With<string?>(key, h =>
        {
            for (int attempt = 0; attempt < 2; attempt++)
            {
                if (!GetCapabilitiesStringLength(h, out uint len) || len == 0) { Thread.Sleep(100); continue; }
                var buf = new byte[len + 1];
                if (CapabilitiesRequestAndCapabilitiesReply(h, buf, len)) return Encoding.ASCII.GetString(buf).TrimEnd('\0');
                Thread.Sleep(100);
            }
            return null;
        });
        var r = MonitorModel.ParseMccsCapabilities(text);
        return r.Count > 0 ? r : null;
    }

    /// <summary>
    /// Apaga ou acende as telas pelo Windows (como o tempo de tela do Painel de Controle): o computador deixa de mandar sinal e
    /// qualquer mexida no mouse ou no teclado acende de novo. Diferente de desligar pelo DDC/CI, volta sozinho.
    /// </summary>
    public static string? ScreenPower(bool on)
    {
        try
        {
            const uint WM_SYSCOMMAND = 0x0112, SMTO_ABORTIFHUNG = 0x0002;
            var hwndBroadcast = new IntPtr(0xFFFF);
            var scMonitorPower = new IntPtr(0xF170);
            SendMessageTimeout(hwndBroadcast, WM_SYSCOMMAND, scMonitorPower, new IntPtr(on ? -1 : 2), SMTO_ABORTIFHUNG, 1500, out _);
            if (on)   // um empurrãozinho no mouse (1 pixel para lá e para cá) garante que a tela acenda
            {
                mouse_event(0x0001 /* MOUSEEVENTF_MOVE */, 1, 0, 0, UIntPtr.Zero);
                mouse_event(0x0001, -1, 0, 0, UIntPtr.Zero);
            }
            return null;
        }
        catch (Exception ex) { return ex.Message; }
    }
}
