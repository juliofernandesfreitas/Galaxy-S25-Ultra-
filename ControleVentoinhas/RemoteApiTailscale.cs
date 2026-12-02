using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace ControleVentoinhas;

// =====================================================================================
//  Diagnóstico do Tailscale (3.27.0): GET /api/tailscale. Contrato em docs/API-celular.md.
// =====================================================================================

public sealed partial class RemoteServer
{
    void MapTailscaleApi(WebApplication app)
    {
        app.MapGet("/api/tailscale", (HttpRequest req) => Api(async () =>
        {
            bool fresh = req.Query["fresh"].FirstOrDefault() is "1" or "true";
            var r = await Task.Run(() => TailscaleDiag.Check(fresh));
            bool away = _cfg.RemoteAway;
            return Ok(new
            {
                installed = r.Installed,
                daemonRunning = r.DaemonRunning,
                authenticated = r.Authenticated,
                state = r.State,
                ip = r.Ip,
                ipv6 = r.Ipv6,
                hostName = r.HostName,
                dnsName = r.DnsName,
                version = r.Version,
                health = r.Health,
                peersOnline = r.PeersOnline,
                peersTotal = r.PeersTotal,
                ok = r.Ok,
                level = r.Level,
                summary = r.Summary,
                authUrl = r.AuthUrl,
                awayAllowed = away,                                   // "fora de casa" ligado neste PC (GET/POST /api/remote)
                reachable = r.Ok && away && r.Ip != null,             // o celular consegue chegar por 100.x agora
                os = OsFamily,
                checkedAt = Iso(DateTime.Now),
            });
        }));
    }
}
