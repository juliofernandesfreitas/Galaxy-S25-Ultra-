using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace ControleVentoinhasMobile.Services;

/// <summary>
/// Fora de casa pelo Tailscale. Com o Tailscale ligado no celular e no PC (mesma conta), o app chega no endereço
/// 100.x do PC pelos dados móveis ou pelo Wi‑Fi de outro lugar, sem porta aberta no roteador. O celular aprende esse
/// endereço no Wi‑Fi de casa (GET /api/remote) e só usa endereços 100.x com o Tailscale ligado: nos dados móveis,
/// sem o Tailscale, um 100.x pode ser de outro cliente da operadora (CGNAT).
/// </summary>
public static class AwayRoute
{
    public const string TailscalePackage = "com.tailscale.ipn";

    /// <summary>O endereço é do Tailscale (100.64.0.0/10 ou fd7a:115c:a1e0::/48).</summary>
    public static bool IsTailnet(string? host) =>
        host != null && IPAddress.TryParse(host.Trim('[', ']'), out var ip) && InRange(ip);

    public static bool InRange(IPAddress address)
    {
        var ip = address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
        var b = ip.GetAddressBytes();
        return ip.AddressFamily switch
        {
            AddressFamily.InterNetwork => b[0] == 100 && (b[1] & 0xC0) == 64,
            AddressFamily.InterNetworkV6 => b[0] == 0xfd && b[1] == 0x7a && b[2] == 0x11 && b[3] == 0x5c && b[4] == 0xa1 && b[5] == 0xe0,
            _ => false,
        };
    }

    /// <summary>Só nos testes: no lugar de olhar o Wi‑Fi e o Tailscale do aparelho.</summary>
    public static Func<bool>? TestTailscale { get; set; }

    /// <summary>O Tailscale está ligado neste celular (uma VPN com endereço 100.x).</summary>
    public static bool PhoneHasTailscale()
    {
        if (TestTailscale is { } test) return test();
#if ANDROID
        try
        {
            if (Android.App.Application.Context.GetSystemService(Android.Content.Context.ConnectivityService) is Android.Net.ConnectivityManager cm)
            {
#pragma warning disable CA1422 // GetAllNetworks: obsoleto no Android 12, mas ainda o jeito simples de listar as redes
                foreach (var n in cm.GetAllNetworks())
#pragma warning restore CA1422
                {
                    var caps = cm.GetNetworkCapabilities(n);
                    if (caps == null || !caps.HasTransport(Android.Net.TransportType.Vpn)) continue;
                    var lp = cm.GetLinkProperties(n);
                    if (lp == null) continue;
                    foreach (var la in lp.LinkAddresses)
                        if (la.Address?.GetAddress() is byte[] raw && raw.Length is 4 or 16 && InRange(new IPAddress(raw))) return true;
                }
            }
        }
        catch { }
#endif
        return VpnInterface();
    }

    /// <summary>Placa de VPN (tun0, tailscale0) com endereço do Tailscale.</summary>
    static bool VpnInterface()
    {
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                string name = ni.Name ?? "";
                if (!name.StartsWith("tun", StringComparison.OrdinalIgnoreCase) && !name.Contains("tailscale", StringComparison.OrdinalIgnoreCase)) continue;
                foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                    if (InRange(ua.Address)) return true;
            }
        }
        catch { }
        return false;
    }

    /// <summary>O app do Tailscale está instalado neste celular.</summary>
    public static bool TailscaleInstalled()
    {
#if ANDROID
        try
        {
            var pm = Android.App.Application.Context.PackageManager;
            return pm?.GetLaunchIntentForPackage(TailscalePackage) != null;
        }
        catch { return false; }
#else
        return false;
#endif
    }

    /// <summary>Abre o Tailscale (ou a página dele na Play Store, se ainda não estiver instalado).</summary>
    public static async Task OpenTailscaleAsync()
    {
#if ANDROID
        try
        {
            var ctx = Android.App.Application.Context;
            if (ctx.PackageManager?.GetLaunchIntentForPackage(TailscalePackage) is { } open)
            {
                open.AddFlags(Android.Content.ActivityFlags.NewTask);
                ctx.StartActivity(open);
                return;
            }
            var store = new Android.Content.Intent(Android.Content.Intent.ActionView, Android.Net.Uri.Parse("market://details?id=" + TailscalePackage));
            store.AddFlags(Android.Content.ActivityFlags.NewTask);
            ctx.StartActivity(store);
            return;
        }
        catch { }
        try { await Launcher.OpenAsync("https://play.google.com/store/apps/details?id=" + TailscalePackage); } catch { }
#else
        await Task.CompletedTask;
#endif
    }
}
