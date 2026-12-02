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

    /// <summary>A rede VPN (o túnel do Tailscale) que o Android enxerga, ou null se não há.</summary>
    public static Network? VpnNetwork(Context ctx)
    {
        try
        {
            var cm = (ConnectivityManager?)ctx.ApplicationContext!.GetSystemService(Context.ConnectivityService);
            if (cm == null) return null;
#pragma warning disable CA1422
            foreach (var n in cm.GetAllNetworks() ?? Array.Empty<Network>())
            {
                var c = cm.GetNetworkCapabilities(n);
                if (c != null && c.HasTransport(TransportType.Vpn) && c.HasCapability(NetCapability.Internet)) return n;
            }
#pragma warning restore CA1422
        }
        catch { }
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
