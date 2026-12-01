using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ControleVentoinhas.Linux;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace ControleVentoinhas;

// =====================================================================================
//  Linux: a janela do próprio PC é um programa separado (o serviço roda como root, sem tela).
//  Ela usa as mesmas rotas do celular, com a chave local, e mais as rotas /api/local/*,
//  que só aceitam a chave local vinda do 127.0.0.1 (a chave de um celular não vale aqui).
// =====================================================================================

public sealed partial class RemoteServer
{
    /// <summary>SHA-256 (hex) da chave da janela. O serviço define antes de criar o servidor.</summary>
    internal static string? LocalTokenHash { get; set; }

    static bool FromThisPc(HttpContext ctx)
    {
        var ip = ctx.Connection.RemoteIpAddress;
        if (ip == null) return false;
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        return IPAddress.IsLoopback(ip);
    }

    static bool IsLocalHash(string hash) => LocalTokenHash is string h &&
        CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(hash), Encoding.ASCII.GetBytes(h));

    partial void PlatformAuthorized(HttpContext ctx, string tokenHash, ref bool authorized)
    {
        if (FromThisPc(ctx) && IsLocalHash(tokenHash)) authorized = true;
    }

    static bool IsLocalUi(HttpContext ctx)
    {
        if (!FromThisPc(ctx)) return false;
        string? token = ctx.Request.Headers["X-Token"].FirstOrDefault();
        if (string.IsNullOrEmpty(token)) token = ctx.Request.Query["token"].FirstOrDefault();
        return !string.IsNullOrEmpty(token) && token.Length <= 200 && IsLocalHash(Hash(token));
    }

    static ServiceHost Host => ServiceHost.Current ?? throw new ApiException(503, "O serviço ainda está abrindo.");

    partial void MapPlatform(WebApplication app)
    {
        // Só a janela do próprio PC (vale para qualquer rota que comece com /api/local)
        app.Use(async (ctx, next) =>
        {
            if (ctx.Request.Path.StartsWithSegments("/api/local", StringComparison.OrdinalIgnoreCase) && !IsLocalUi(ctx))
            {
                await Error(403, "Só a janela do próprio PC usa estas rotas.").ExecuteAsync(ctx);
                return;
            }
            await next(ctx);
        });
        var g = app.MapGroup("/api/local");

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
        g.MapPost("/pair/new", () => Api(async () =>
        {
            await OnUi(() => { NewPairingCode(); return 0; });
            return Ok(await LocalInfo());
        }));
        g.MapPost("/devices/forget", () => Api(async () =>
        {
            await OnUi(() => { ForgetAllDevices(); return 0; });
            return Ok(await LocalInfo());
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

        // ---------- Ventoinhas: todas (com as escondidas), identificar e calibrar ----------
        g.MapGet("/fans", () => Api(async () => Ok(await OnUi(() => (object)new
        {
            showHidden = _cfg.ShowHidden,
            fans = _hw.Fans.Select(FanJson).ToList(),
            calibrating = _hw.Latest.Fans.Where(f => f.Calibrating).Select(f => f.Id).ToList(),
        }))));
        g.MapPost("/fans/{id}/identify", (string id) => Api(async () =>
        {
            string fid = Uri.UnescapeDataString(id);
            bool ok = await OnUi(() => Host.Identify(fid));
            if (!ok) throw NotFound("Ventoinha não encontrada.");
            return Ok(new { ok = true });
        }));
        g.MapPost("/fans/{id}/calibrate", (string id, HttpRequest req) => Api(async () =>
        {
            var b = await Body(req, optional: true);
            string fid = Uri.UnescapeDataString(id);
            string? err = await OnUi(() => Host.Calibrate(fid, Bool(b, "cancel") == true));
            if (err != null) throw Conflict(err);
            return Ok(new { ok = true });
        }));

        // ---------- Sensores: a aba aberta pede a leitura de todos (por 30 s) ----------
        g.MapPost("/sensors/watch", () => Api(async () =>
        {
            await OnUi(() => { Host.WatchSensors(); return 0; });
            return Ok(new { ok = true });
        }));

        // ---------- Assistente de IA: provedor e chave (a chave nunca volta) ----------
        g.MapGet("/ai", () => Api(async () => Ok(await OnUi(LocalAiJson))));
        g.MapPost("/ai", (HttpRequest req) => Api(async () =>
        {
            var b = await Body(req);
            return Ok(await OnUi(() => { LocalAiSettings(b); return LocalAiJson(); }));
        }));

        // ---------- Datalog (gravação das sessões) ----------
        g.MapGet("/datalog", () => Api(async () => Ok(await OnUi(DatalogJson))));
        g.MapPost("/datalog", (HttpRequest req) => Api(async () =>
        {
            var b = await Body(req);
            return Ok(await OnUi(() =>
            {
                List<string>? apps = null;
                if (Has(b, "apps", out var av))
                {
                    if (av.ValueKind != JsonValueKind.Array) throw Bad("\"apps\" precisa ser uma lista de nomes.");
                    apps = av.EnumerateArray().Select(Str).Where(x => !string.IsNullOrWhiteSpace(x))
                        .Select(x => x!.Trim()).Where(x => x.Length <= 80).Distinct(StringComparer.OrdinalIgnoreCase).Take(50).ToList();
                }
                int? keep = Num(b, "keep", 5, 500) is float k ? (int)k : null;
                Host.SetDatalog(Bool(b, "autoRecord"), Bool(b, "detectGames"), apps, keep);
                return DatalogJson();
            }));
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
        var devices = await OnUi(() => _cfg.RemoteDevices.OrderByDescending(d => d.LastSeen ?? d.PairedAt).Select(d => new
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

    object LocalAiJson()
    {
        var ai = AiSettings.From(_cfg);
        return new
        {
            provider = _cfg.AiProvider.ToString(), aiName = ai.Display, configured = ai.Missing == null, missing = ai.Missing,
            hasClaudeKey = AiKeyStore.Has(_cfg, AiProvider.Claude), hasGeminiKey = AiKeyStore.Has(_cfg, AiProvider.Gemini),
            geminiModel = _cfg.GeminiModel, ollamaUrl = _cfg.OllamaUrl, ollamaModel = _cfg.OllamaModel,
            defaults = new { geminiModel = AiClient.DefaultGeminiModel, ollamaUrl = AiClient.DefaultLocalUrl, ollamaModel = AiClient.DefaultLocalModel },
        };
    }

    void LocalAiSettings(JsonElement b)
    {
        if (StrOf(b, "provider") is string ps)
        {
            if (!Enum.TryParse(ps, true, out AiProvider p) || !Enum.IsDefined(p)) throw Bad("\"provider\" precisa ser Gemini, Claude ou Local.");
            _cfg.AiProvider = p;
        }
        // A chave vale para o provedor mandado (ou o atual). "" apaga.
        if (Has(b, "key", out var kv))
        {
            var p = StrOf(b, "keyFor") is string kf && Enum.TryParse(kf, true, out AiProvider kp) ? kp : _cfg.AiProvider;
            if (p == AiProvider.Local) throw Bad("A IA local não usa chave.");
            string key = (Str(kv) ?? "").Trim();
            if (key.Length > 300) throw Bad("Chave grande demais.");
            if (key.Length == 0) AiKeyStore.Clear(_cfg, p); else AiKeyStore.Save(_cfg, p, key);
        }
        if (StrOf(b, "geminiModel") is string gm)
        {
            gm = gm.Trim();
            if (gm.Length > 80) throw Bad("Nome do modelo grande demais.");
            _cfg.GeminiModel = gm.Length == 0 ? AiClient.DefaultGeminiModel : gm;
        }
        if (StrOf(b, "ollamaUrl") is string ou)
        {
            ou = ou.Trim();
            if (ou.Length == 0) ou = AiClient.DefaultLocalUrl;
            if (!Uri.TryCreate(ou, UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https")) throw Bad("Endereço da IA local inválido (ex.: http://localhost:11434).");
            _cfg.OllamaUrl = ou;
        }
        if (StrOf(b, "ollamaModel") is string om)
        {
            om = om.Trim();
            if (om.Length > 80) throw Bad("Nome do modelo grande demais.");
            _cfg.OllamaModel = om.Length == 0 ? AiClient.DefaultLocalModel : om;
        }
        Host.SaveNow();
    }

    object DatalogJson()
    {
        var d = _cfg.Datalog;
        return new { autoRecord = d.AutoRecord, detectGames = d.DetectGames, apps = d.Apps, keep = d.Keep };
    }

    object CaseJson() => new
    {
        @case = _cfg.Case ?? DefaultCase, custom = _cfg.Case != null, layers = _cfg.CaseLayers, view = _cfg.ChassisView,
        airStyle = _cfg.CaseAirStyle, showNames = _cfg.CaseShowNames, showFanSpeeds = _cfg.CaseShowFanSpeeds,
    };
}
