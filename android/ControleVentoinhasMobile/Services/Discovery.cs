using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace ControleVentoinhasMobile.Services;

/// <summary>Procura PCs na rede com broadcast UDP ("CV_DISCOVER" na porta 5578).</summary>
public static class Discovery
{
    public const int DefaultPort = 5577;

    /// <summary>Endereços a mais para perguntar (só nos testes: a máquina de teste não tem broadcast numa rede privada).</summary>
    public static IReadOnlyList<IPAddress> ExtraTargets { get; set; } = Array.Empty<IPAddress>();

    public static async Task<List<DiscoveredPc>> FindAsync(TimeSpan duration, Action<DiscoveredPc>? onFound = null,
        CancellationToken ct = default)
    {
        var found = new Dictionary<string, DiscoveredPc>();
        object? multicastLock = AcquireMulticastLock();
        try
        {
            using var udp = new UdpClient(new IPEndPoint(IPAddress.Any, 0)) { EnableBroadcast = true };
            byte[] msg = Encoding.ASCII.GetBytes("CV_DISCOVER");
            var targets = BroadcastAddresses().Append(IPAddress.Broadcast).Concat(ExtraTargets).Distinct().ToList();

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(duration);

            // Repete o envio algumas vezes (UDP pode perder pacotes no Wi‑Fi)
            _ = Task.Run(async () =>
            {
                for (int i = 0; i < 3 && !cts.IsCancellationRequested; i++)
                {
                    foreach (var t in targets)
                        try { await udp.SendAsync(msg, new IPEndPoint(t, DefaultPort + 1), cts.Token); } catch { }
                    try { await Task.Delay(700, cts.Token); } catch { }
                }
            });

            while (!cts.IsCancellationRequested)
            {
                UdpReceiveResult r;
                try { r = await udp.ReceiveAsync(cts.Token); }
                catch { break; }
                try
                {
                    var pc = JsonSerializer.Deserialize<DiscoveredPc>(r.Buffer, Json.Options);
                    using var doc = JsonDocument.Parse(r.Buffer);
                    if (pc == null || !doc.RootElement.TryGetProperty("app", out var app) ||
                        app.GetString() != "ControleVentoinhas") continue;
                    var addr = r.RemoteEndPoint.Address;
                    pc.Host = (addr.IsIPv4MappedToIPv6 ? addr.MapToIPv4() : addr).ToString();
                    if (pc.Port <= 0) pc.Port = DefaultPort;
                    if (found.TryAdd(pc.Host, pc)) onFound?.Invoke(pc);
                }
                catch { }
            }
        }
        catch { }
        finally { ReleaseMulticastLock(multicastLock); }
        return found.Values.ToList();
    }

    static IEnumerable<IPAddress> BroadcastAddresses()
    {
        var list = new List<IPAddress>();
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                {
                    if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                    int prefix = ua.PrefixLength is > 0 and <= 32 ? ua.PrefixLength : 24;
                    uint ip = BitConverter.ToUInt32(ua.Address.GetAddressBytes().Reverse().ToArray());
                    uint mask = prefix == 32 ? uint.MaxValue : ~(uint.MaxValue >> prefix);
                    uint bc = ip | ~mask;
                    list.Add(new IPAddress(BitConverter.GetBytes(bc).Reverse().ToArray()));
                }
            }
        }
        catch { }
        return list;
    }

    static object? AcquireMulticastLock()
    {
#if ANDROID
        try
        {
            var wifi = (Android.Net.Wifi.WifiManager?)Android.App.Application.Context
                .GetSystemService(Android.Content.Context.WifiService);
            var l = wifi?.CreateMulticastLock("cv_discovery");
            l?.SetReferenceCounted(false);
            l?.Acquire();
            return l;
        }
        catch { return null; }
#else
        return null;
#endif
    }

    static void ReleaseMulticastLock(object? l)
    {
#if ANDROID
        try { (l as Android.Net.Wifi.WifiManager.MulticastLock)?.Release(); } catch { }
#endif
    }

    /// <summary>Aceita "192.168.0.15", "192.168.0.15:5577" ou "meu-pc.local".</summary>
    public static bool TryParseAddress(string text, out string host, out int port)
    {
        host = ""; port = DefaultPort;
        text = text.Trim();
        if (text.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) text = text[7..];
        text = text.TrimEnd('/');
        if (text.Length == 0) return false;
        int colon = text.LastIndexOf(':');
        if (colon > 0 && text.IndexOf(':') == colon)
        {
            if (!int.TryParse(text[(colon + 1)..], out port) || port is <= 0 or > 65535) return false;
            text = text[..colon];
        }
        host = text;
        return Uri.CheckHostName(host) != UriHostNameType.Unknown;
    }
}
