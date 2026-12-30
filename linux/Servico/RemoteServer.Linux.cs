using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ControleVentoinhas.Linux;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace ControleVentoinhas;

// =====================================================================================
//  Linux: a janela do próprio PC é um programa separado (o serviço roda como root, sem tela).
//  Ela usa as mesmas rotas do celular, com a chave local, e mais as rotas /api/local/*,
//  que só aceitam a chave local vinda do 127.0.0.1 (a chave de um celular não vale aqui).
// =====================================================================================

public sealed partial class RemoteServer
{
    static ServiceHost Host => ServiceHost.Current ?? throw new ApiException(503, "O serviço ainda está abrindo.");

    partial void MapPlatformLocal(RouteGroupBuilder g)
    {
        // ---------- Serviço, celular e pareamento ----------
        g.MapGet("/info", () => Api(async () => Ok(await LocalInfo())));
        // O servidor reinicia depois de responder (o pedido da janela chega por ele mesmo). A janela espera e pergunta de novo.
        g.MapPost("/remote", (HttpRequest req) => Api(async () =>
        {
            var ctx = req.HttpContext;
            var b = await Body(req);
            bool enabled = Bool(b, "enabled") ?? throw Bad("Mande {\"enabled\": true ou false}.");
            int? port = Num(b, "port", 1024, 65534) is float p ? (int)p : null;
            var (changed, oldPort, oldEnabled) = await OnUi(() =>
            {
                int op = _cfg.RemotePort; bool oe = _cfg.RemoteEnabled;
                return (Host.SetRemote(enabled, port), op, oe);
            });
            if (changed)
                ctx.Response.OnCompleted(() =>
                {
                    _ = Task.Run(async () =>
                    {
                        await Task.Delay(250);
                        await await OnUi(() => Host.RestartServerAsync(oldPort, oldEnabled));
                    });
                    return Task.CompletedTask;
                });
            return Accepted(new { restarting = changed, enabled, port = port ?? oldPort });
        }));
        // ---------- Versão nova (Releases do GitHub) ----------
        g.MapGet("/update", () => Api(async () => Ok(await Atualizacao.EstadoAsync(forcar: false))));
        g.MapPost("/update/check", () => Api(async () => Ok(await Atualizacao.EstadoAsync(forcar: true))));
        g.MapPost("/update/install", () => Api(async () =>
        {
            string? err = await Atualizacao.InstalarAsync();
            if (err != null) throw Conflict(err);
            return Accepted(new { ok = true });
        }));

        // ---------- Avisos (a janela mostra e a área de trabalho já recebeu a notificação) ----------
        g.MapGet("/events", (HttpRequest req) =>
        {
            long since = long.TryParse(req.Query["since"].FirstOrDefault(), out var s) ? s : 0;
            var list = Desktop.Since(since);
            return Ok(new
            {
                last = Desktop.LastId,
                events = list.Select(e => new { id = e.Id, at = Iso(e.Time), title = e.Title, text = e.Text, urgent = e.Urgent, page = e.Page }),
            });
        });

        // ---------- Sensores: a aba aberta pede a leitura de todos (por 30 s) ----------
        g.MapPost("/sensors/watch", () => Api(async () =>
        {
            await OnUi(() => { Host.WatchSensors(); return 0; });
            return Ok(new { ok = true });
        }));

        // ---------- Gabinete 3D: ventoinhas do gabinete, camadas e vista ----------
        g.MapGet("/case", () => Api(async () => Ok(await OnUi(CaseJson))));
        g.MapPost("/case", (HttpRequest req) => Api(async () =>
        {
            var b = await Body(req);
            CaseSetup? setup = null;
            if (Has(b, "case", out var cv) && cv.ValueKind == JsonValueKind.Object)
            {
                try { setup = cv.Deserialize<CaseSetup>(Json); }
                catch (JsonException) { throw Bad("Gabinete inválido."); }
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
            return Ok(await OnUi(() => { Host.SetCase(setup, layers, view, style, names, speeds); return CaseJson(); }));
        }));
    }

    async Task<object> LocalInfo()
    {
        var devices = await OnUi(() => _cfg.PairedDevices.OrderByDescending(d => d.LastSeen ?? d.PairedAt).Select(d => new
        {
            id = d.Id, name = d.Name, pairedAt = Iso(d.PairedAt), lastSeen = Iso(d.LastSeen), seen = SeenText(d.LastSeen),
            lastAway = d.LastAway, online = DeviceOnline(d.Id),
        }).ToList());
        var host = Host;
        string[] notes, drivers;
        try { notes = LinuxHardware.Notes.ToArray(); drivers = LinuxHardware.Drivers.ToArray(); }
        catch { notes = []; drivers = []; }
        return await OnUi(() => (object)new
        {
            app = AppId, version = Version, name = PcName, os = PowerControl.OsName(), pid = Environment.ProcessId,
            startedAt = Iso(host.Started), simulated = Sysfs.Simulated,
            remote = new
            {
                enabled = _cfg.RemoteEnabled, port = _cfg.RemotePort, running = IsRunning && !LoopbackOnly, error = host.RemoteError,
                code = _cfg.RemoteEnabled ? PairingCode : null, clients = ClientCount, id = ServerId,
                addresses = _cfg.RemoteEnabled ? LocalAddresses() : new List<string>(), devices,
            },
            notes, drivers, lastEvent = Desktop.LastId,
        });
    }

    object CaseJson() => new
    {
        @case = _cfg.Case ?? DefaultCase, custom = _cfg.Case != null, layers = _cfg.CaseLayers, view = _cfg.ChassisView,
        airStyle = _cfg.CaseAirStyle, showNames = _cfg.CaseShowNames, showFanSpeeds = _cfg.CaseShowFanSpeeds,
    };
}
