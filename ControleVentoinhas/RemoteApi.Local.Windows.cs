using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using System.Text.Json;
using Microsoft.AspNetCore.Routing;

namespace ControleVentoinhas;

// Parte do Windows das rotas /api/local (janela nova, ainda em teste). O que ela não faz aqui
// responde "use a tela atual".
public sealed partial class RemoteServer
{
    partial void MapPlatformLocal(RouteGroupBuilder g)
    {
        g.MapGet("/info", () => Api(async () => Ok(await LocalInfo())));
        g.MapGet("/update", () => Api(async () => Ok(await OnUi(UpdateJson))));
        g.MapPost("/update/auto", (HttpRequest req) => Api(async () =>
        {
            var b = await Body(req);
            if (Bool(b, "auto") is not bool auto) throw Bad("Diga auto: true ou false.");
            if (!Installer.IsInstalled) return Error(409, "Para atualizar sozinha, a Central precisa estar instalada. Instale pela tela atual, em Configurações › Instalação.");
            return Ok(await OnUi(() => { _cfg.Update.Auto = auto; _save(); return UpdateJson(); }));
        }));
        foreach (var path in new[] { "/update/check", "/update/install" })
            g.MapPost(path, () => Error(409, "Atualize pela tela atual."));
        g.MapPost("/remote", () => Error(409, "Ligue ou desligue o celular pela tela atual."));
        g.MapGet("/events", () => Ok(new { last = 0, events = Array.Empty<object>() }));
        g.MapPost("/sensors/watch", () => Api(async () =>
        {
            await OnUi(() => { _host.WatchSensors(); return 0; });
            return Ok(new { ok = true });
        }));
        // Gabinete 3D: as mesmas regras do serviço do Linux
        g.MapGet("/case", () => Api(async () => Ok(await OnUi(CaseJson))));
        g.MapPost("/case", (HttpRequest req) => Api(async () =>
        {
            var b = await Body(req);
            CaseSetup? setup = null;
            if (Has(b, "case", out var cv) && cv.ValueKind == System.Text.Json.JsonValueKind.Object)
            {
                try { setup = cv.Deserialize<CaseSetup>(Json); }
                catch (System.Text.Json.JsonException) { throw Bad("Gabinete inválido."); }
                if (setup == null || setup.Fans.Count > 16) throw Bad("O gabinete pode ter no máximo 16 ventoinhas.");
                foreach (var f in setup.Fans)
                {
                    f.Name = (f.Name ?? "").Trim();
                    if (f.Name.Length is 0 or > 40) throw Bad("Cada ventoinha do gabinete precisa de um nome (até 40 letras).");
                    if (!float.IsFinite(f.Cfm) || f.Cfm is < 0 or > 400 || !float.IsFinite(f.Pos)) throw Bad("Valores inválidos na ventoinha " + f.Name + ".");
                    f.Pos = Math.Clamp(f.Pos, 0, 1);
                }
            }
            int? layers = Num(b, "layers", 0, 15) is float l ? (int)l : null;
            int? view = Num(b, "view", 0, 3) is float v ? (int)v : null;
            int? style = Num(b, "airStyle", 0, 3) is float st ? (int)st : null;
            bool? names = Bool(b, "showNames"), speeds = Bool(b, "showFanSpeeds");
            return Ok(await OnUi(() => { _host.SetCase(setup, layers, view, style, names, speeds); return CaseJson(); }));
        }));
    }

    object UpdateJson() => new
    {
        current = Version, installed = Installer.IsInstalled, auto = Installer.IsInstalled && _cfg.Update.Auto,
    };

    object CaseJson() => new
    {
        @case = _cfg.Case ?? DefaultCase, custom = _cfg.Case != null, layers = _cfg.CaseLayers, view = _cfg.ChassisView,
        airStyle = _cfg.CaseAirStyle, showNames = _cfg.CaseShowNames, showFanSpeeds = _cfg.CaseShowFanSpeeds,
    };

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
