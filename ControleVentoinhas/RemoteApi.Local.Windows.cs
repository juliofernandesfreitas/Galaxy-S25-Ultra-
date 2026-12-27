using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace ControleVentoinhas;

// Parte do Windows das rotas /api/local (janela nova, ainda em teste). O que ela não faz aqui
// responde "use a tela atual".
public sealed partial class RemoteServer
{
    partial void MapPlatformLocal(RouteGroupBuilder g)
    {
        g.MapGet("/info", () => Api(async () => Ok(await LocalInfo())));
        g.MapGet("/update", () => Ok(new { current = Version }));
        foreach (var path in new[] { "/update/check", "/update/install" })
            g.MapPost(path, () => Error(409, "Atualize pela tela atual."));
        g.MapPost("/remote", () => Error(409, "Ligue ou desligue o celular pela tela atual."));
        g.MapGet("/events", () => Ok(new { last = 0, events = Array.Empty<object>() }));
        g.MapPost("/sensors/watch", () => Api(async () =>
        {
            await OnUi(() => { _host.WatchSensors(); return 0; });
            return Ok(new { ok = true });
        }));
        g.MapGet("/case", () => Error(409, "Gabinete: use a tela atual."));
        g.MapPost("/case", () => Error(409, "Gabinete: use a tela atual."));
    }

    Task<object> LocalInfo() => OnUi(() => (object)new
    {
        app = AppId, version = Version, name = PcName, os = PowerControl.OsName(), pid = Environment.ProcessId,
        simulated = false,
        remote = new
        {
            enabled = _cfg.RemoteEnabled, port = _cfg.RemotePort, running = IsRunning && !LoopbackOnly, error = LastError,
            code = _cfg.RemoteEnabled ? PairingCode : null, clients = ClientCount, id = ServerId,
            addresses = _cfg.RemoteEnabled ? LocalAddresses() : new List<string>(),
            devices = _cfg.PairedDevices.OrderByDescending(d => d.LastSeen ?? d.PairedAt).Select(d => new
            {
                id = d.Id, name = d.Name, pairedAt = Iso(d.PairedAt), lastSeen = Iso(d.LastSeen), seen = SeenText(d.LastSeen),
                lastAway = d.LastAway, online = DeviceOnline(d.Id),
            }).ToList(),
        },
        notes = Array.Empty<string>(), drivers = Array.Empty<string>(), lastEvent = 0,
    });
}
