using Android.Content;
using Android.Net;
using ControleVentoinhasMobile.Services;

namespace CentralRelogio;

/// <summary>
/// Diagnóstico de rede para a última aba: o que cada caminho (bt, cloud, wifi, tailscale) respondeu por último, o último erro
/// com a mensagem exata, se o celular está ligado ao relógio e se o Android enxerga o túnel VPN do Tailscale.
/// </summary>
static class Diag
{
    public sealed record Res(bool Ok, string? Error, long At);

    static readonly Dictionary<string, Res> R = new();
    public static string? LastError;
    public static long LastErrorAt;
    public static volatile bool NodeKnown, NodeConnected;

    static long Now => Java.Lang.JavaSystem.CurrentTimeMillis();

    public static void Ok(string kind) { lock (R) R[kind] = new(true, null, Now); }

    public static void Fail(string kind, string name, Exception ex) => Fail(kind, name, Describe(ex));

    public static void Fail(string kind, string name, string msg)
    {
        lock (R) { R[kind] = new(false, msg, Now); LastError = name + ": " + msg; LastErrorAt = Now; }
    }

    public static Res? Get(string kind) { lock (R) return R.TryGetValue(kind, out var r) ? r : null; }

    /// <summary>A mensagem mais exata que se tem: tipo da falha de rede, texto do cliente e código HTTP.</summary>
    public static string Describe(Exception ex)
    {
        for (var e = ex; e != null; e = e.InnerException)
        {
            if (e is ApiException ae)
            {
                string kind = ae.Failure switch
                {
                    NetFailure.Timeout => "Timeout", NetFailure.Refused => "Connection refused",
                    NetFailure.Unreachable => "Network unreachable", NetFailure.Other => "Falha de rede", _ => "",
                };
                if (ae.Status is { } st)
                    return $"HTTP {(int)st}" + (st == System.Net.HttpStatusCode.Forbidden ? " (ligue o \"fora de casa\" no PC)" : "") + ": " + ae.Message;
                return kind.Length > 0 ? kind + ": " + ae.Message : ae.Message;
            }
            if (e is TimeoutException || e is OperationCanceledException) return "Timeout: " + e.Message;
        }
        string m = ex.Message ?? ex.GetType().Name;
        return m.Length > 120 ? m[..120] : m;
    }

    /// <summary>A rede VPN (o túnel do Tailscale) que o Android enxerga, ou null se não há. Prefere a que tem internet; aceita qualquer VPN.</summary>
    public static Network? VpnNetwork(Context ctx)
    {
        Network? any = null;
        try
        {
            var cm = (ConnectivityManager?)ctx.ApplicationContext!.GetSystemService(Context.ConnectivityService);
            if (cm == null) return null;
#pragma warning disable CA1422
            foreach (var n in cm.GetAllNetworks() ?? Array.Empty<Network>())
            {
                var c = cm.GetNetworkCapabilities(n);
                if (c == null || !c.HasTransport(TransportType.Vpn)) continue;
                if (c.HasCapability(NetCapability.Internet)) return n;
                any ??= n;
            }
            // A rede padrão do app pode ser a própria VPN sem aparecer na lista.
            var act = cm.ActiveNetwork;
            if (any == null && act != null && cm.GetNetworkCapabilities(act) is { } ac && ac.HasTransport(TransportType.Vpn)) any = act;
#pragma warning restore CA1422
        }
        catch { }
        return any;
    }

    /// <summary>Existe uma interface de túnel (tun/tailscale) no sistema, mesmo que o Android não liste a rede VPN?</summary>
    public static bool TunnelInterface()
    {
        try
        {
            var all = Java.Net.NetworkInterface.NetworkInterfaces;
            while (all != null && all.HasMoreElements)
            {
                var ni = (Java.Net.NetworkInterface?)all.NextElement();
                string n = ni?.Name ?? "";
                if ((n.StartsWith("tun") || n.StartsWith("tailscale")) && ni!.IsUp) return true;
            }
        }
        catch { }
        return false;
    }

    /// <summary>O app Tailscale está instalado no relógio? (null = não deu para saber)</summary>
    public static bool? TailscaleInstalled(Context ctx)
    {
        try { ctx.PackageManager!.GetPackageInfo("com.tailscale.ipn", 0); return true; }
        catch (Android.Content.PM.PackageManager.NameNotFoundException) { return false; }
        catch { return null; }
    }

    /// <summary>Texto do estado do túnel: o que o Android vê e, se não vê, o que fazer.</summary>
    public static (string Text, bool Ok) VpnState(Context ctx)
    {
        if (VpnNetwork(ctx) != null) return ("Túnel VPN (Tailscale): ligado", true);
        if (TunnelInterface()) return ("Túnel VPN: existe, mas o Android não o lista", false);
        return TailscaleInstalled(ctx) switch
        {
            false => ("Tailscale não está instalado no relógio", false),
            true => ("Tailscale desligado: ligue no app Tailscale do relógio", false),
            _ => ("Túnel VPN (Tailscale): não detectado", false),
        };
    }

    /// <summary>Por que os caminhos diretos (Wi‑Fi e Tailscale) nem são tentados, ou null se estão em condições de tentar.</summary>
    public static string? DirectReason(Context ctx)
    {
        var p = PcStore.P(ctx);
        if (p.GetString("token", null) == null || p.GetString("host", null) == null)
            return "Sem pareamento direto: Ajustes › Parear › Pelo Tailscale";
        string host = p.GetString("host", "") ?? "";
        string? ts = (p.GetString("pc_id", null) is { } id ? p.GetString("host_ts_" + id, null) : null) ?? p.GetString("host_ts", null);
        if (PcStore.DirectKind(host) != "tailscale" && string.IsNullOrEmpty(ts)) return "Sem endereço do PC no Tailscale: Parear › Pelo Tailscale";
        return null;
    }

    /// <summary>"v1.9.1 (build 13)", lido do pacote instalado.</summary>
    public static string Version(Context ctx)
    {
        try
        {
            var pi = ctx.PackageManager!.GetPackageInfo(ctx.PackageName!, 0)!;
            return $"v{pi.VersionName} (build {pi.LongVersionCode})";
        }
        catch { return "versão desconhecida"; }
    }
}
