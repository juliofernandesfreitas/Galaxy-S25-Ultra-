using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;

namespace ControleVentoinhas;

// =====================================================================================
//  3.21: backup das configurações pelo celular, a tela do PC vista no celular e os avisos
//  do PC (download, render, jogo atualizado). Contrato em docs/API-celular.md.
// =====================================================================================

public sealed partial class RemoteServer
{
    /// <summary>Avisos do PC para o celular (download terminou, render pronto, jogo atualizado).</summary>
    public PcNotices Notices { get; }

    /// <summary>O que não vai no backup: é deste sistema (o pareamento dos celulares e a identidade).</summary>
    static readonly string[] NotInBackup = { nameof(AppConfig.RemoteDevices), nameof(AppConfig.RemoteId) };
    const int MaxBackupBytes = 4 * 1024 * 1024;
    readonly SemaphoreSlim _screenGate = new(1, 1);

    void MapBackupApi(WebApplication app)
    {
        // ---------- Backup ----------
        app.MapGet("/api/backup", () => Api(async () => Ok(await OnUi(BackupJson))));
        app.MapPost("/api/backup/restore", (HttpRequest req) => Api(async () =>
        {
            if (req.HttpContext.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } lim) lim.MaxRequestBodySize = MaxBackupBytes;
            var b = await Body(req);
            if (!Has(b, "config", out var c) || c.ValueKind != JsonValueKind.Object) throw Bad("Mande o backup: {\"config\":{...}}.");
            var imported = AppConfig.FromJson(c.GetRawText());
            if (imported == null || imported.Profiles == null) throw Bad("Esse arquivo não é um backup da Central do PC.");
            string from = StrOf(b, "from") ?? "";
            return Accepted(await OnUi(() =>
            {
                // A rede e o pareamento continuam os daqui: senão o celular perderia a conexão no meio
                imported.RemoteId = _cfg.RemoteId;
                imported.RemoteDevices = _cfg.RemoteDevices.ToList();
                imported.RemoteEnabled = _cfg.RemoteEnabled;
                imported.RemotePort = _cfg.RemotePort;
                imported.RemoteAway = _cfg.RemoteAway;
                imported.EnsureDefaults();
                Audit(req.HttpContext, "Backup das configurações restaurado", from.Length > 0 ? $"Arquivo de {from}." : null);
                _host.RestoreConfig(imported);
                return new
                {
                    restarting = true,
                    profiles = imported.Profiles.Count,
                    message = (OsFamily == "Windows" ? "A Central do PC vai fechar e abrir de novo" : "O serviço da Central do PC vai reiniciar")
                              + " com o backup" + (from.Length > 0 ? $" de {from}" : "") + ". O celular reconecta sozinho em alguns segundos.",
                };
            }));
        }));

        // ---------- Tela do PC ----------
        app.MapGet("/api/screen/info", () => Api(async () => Ok(await Task.Run(() => new
        {
            supported = ScreenCapture.Supported,
            problem = ScreenCapture.Problem,
            screens = ScreenCapture.Screens(),
        }))));
        app.MapGet("/api/screen", async (HttpContext ctx) =>
        {
            var q = ctx.Request.Query;
            int w = int.TryParse(q["w"], out var ww) ? Math.Clamp(ww, 160, 3840) : 1280;
            int quality = int.TryParse(q["q"], out var qq) ? Math.Clamp(qq, 20, 95) : 70;
            int screen = int.TryParse(q["screen"], out var ss) ? Math.Max(-1, ss) : -1;
            if (!await _screenGate.WaitAsync(TimeSpan.FromSeconds(8))) return Error(503, "O PC ainda está tirando a foto anterior.");
            try
            {
                var shot = await Task.Run(() => ScreenCapture.Capture(screen, w, quality));
                if (shot == null) return Error(501, ScreenCapture.Problem ?? "Não deu para tirar a foto da tela do PC.");
                ctx.Response.Headers["X-Screen-Width"] = shot.SourceWidth.ToString();
                ctx.Response.Headers["X-Screen-Height"] = shot.SourceHeight.ToString();
                ctx.Response.Headers["Cache-Control"] = "no-store";
                return Results.Bytes(shot.Data, shot.Mime);
            }
            catch (Exception ex) { return Error(500, "Não deu para tirar a foto da tela: " + ex.Message); }
            finally { _screenGate.Release(); }
        });

        // ---------- Avisos do PC ----------
        app.MapGet("/api/notices", () => Api(async () => Ok(await OnUi(NoticesJson))));
        app.MapPost("/api/notices", (HttpRequest req) => Api(async () =>
        {
            var b = await Body(req);
            List<string>? extra = null;
            if (Has(b, "extraRenderApps", out var ex) && ex.ValueKind != JsonValueKind.Null)
            {
                if (ex.ValueKind != JsonValueKind.Array) throw Bad("\"extraRenderApps\" precisa ser uma lista de nomes de programa.");
                extra = ex.EnumerateArray().Select(e => (Str(e) ?? "").Trim()).Where(s => s.Length > 0).Select(s => Path.GetFileNameWithoutExtension(s))
                    .Where(s => s.Length <= 60 && !s.Any(char.IsControl)).Distinct(StringComparer.OrdinalIgnoreCase).Take(20).ToList();
            }
            return Ok(await OnUi(() =>
            {
                var p = _cfg.Notices;
                if (Bool(b, "download") is bool d) p.Download = d;
                if (Bool(b, "render") is bool r) p.Render = r;
                if (Bool(b, "gameUpdate") is bool g) p.GameUpdate = g;
                if (extra != null) p.ExtraRenderApps = extra;
                _save();
                return NoticesJson();
            }));
        }));
        app.MapPost("/api/notices/test", () => Api(async () =>
        {
            Notices.Add("test", "Teste da Central do PC", "Os avisos do PC estão chegando no celular.");
            return Ok(await OnUi(NoticesJson));
        }));
    }

    object BackupJson()
    {
        var node = JsonNode.Parse(_cfg.ToJson())!.AsObject();
        foreach (var k in NotInBackup) node.Remove(k);
        return new
        {
            app = AppId,
            kind = "backup",
            version = Version,
            os = OsFamily,
            name = PcName,
            id = ServerId,
            createdAt = Iso(DateTime.Now),
            profiles = _cfg.Profiles.Count,
            config = node,
        };
    }

    object NoticesJson()
    {
        var p = _cfg.Notices;
        return new
        {
            download = p.Download,
            render = p.Render,
            gameUpdate = p.GameUpdate,
            extraRenderApps = p.ExtraRenderApps,
            downloadDirs = NoticePaths.DownloadDirs().ToList(),
            steamLibraries = NoticePaths.SteamLibraries().Count,
            recent = Notices.Recent(),
        };
    }
}

/// <summary>Foto da tela: bytes (JPEG, ou PNG quando não dá para converter), tamanho original da tela.</summary>
public sealed record ScreenShot(byte[] Data, string Mime, int SourceWidth, int SourceHeight);
public sealed record ScreenInfo(int Index, string Name, int Width, int Height, bool Primary);
