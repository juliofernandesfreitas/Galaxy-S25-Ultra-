using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace ControleVentoinhas;

// =====================================================================================
//  Rotas /api/local/*: só a janela do próprio PC (Avalonia, no Linux e no Windows) usa.
//  Exigem a chave local vinda do 127.0.0.1; a chave de um celular não vale aqui.
//  O que é de cada sistema fica em MapPlatformLocal.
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

        // ---------- Celular e pareamento ----------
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
            bool ok = await OnUi(() => _host.Identify(fid));
            if (!ok) throw NotFound("Ventoinha não encontrada.");
            return Ok(new { ok = true });
        }));
        g.MapPost("/fans/{id}/calibrate", (string id, HttpRequest req) => Api(async () =>
        {
            var b = await Body(req, optional: true);
            string fid = Uri.UnescapeDataString(id);
            string? err = await OnUi(() => _host.Calibrate(fid, Bool(b, "cancel") == true));
            if (err != null) throw Conflict(err);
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
                _host.SetDatalog(Bool(b, "autoRecord"), Bool(b, "detectGames"), apps, keep);
                return DatalogJson();
            }));
        }));

        MapPlatformLocal(g);
    }

    partial void MapPlatformLocal(RouteGroupBuilder g);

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
        _saveNow();
    }

    object DatalogJson()
    {
        var d = _cfg.Datalog;
        return new { autoRecord = d.AutoRecord, detectGames = d.DetectGames, apps = d.Apps, keep = d.Keep };
    }
}
