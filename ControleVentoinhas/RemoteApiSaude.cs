using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace ControleVentoinhas;

// =====================================================================================
//  Rotas da aba Saúde (3.20): desgaste das ventoinhas, teste antes e depois, Silêncio
//  (barulho medido pelo celular) e horas por mês. Contrato em docs/API-celular.md.
// =====================================================================================

public sealed partial class RemoteServer
{
    /// <summary>A saúde do resfriamento (o programa liga depois de criar o servidor).</summary>
    public CoolingHealth? Saude { get; set; }

    CoolingHealth Sd => Saude ?? throw Conflict("A aba Saúde ainda está abrindo.");

    void MapSaudeApi(WebApplication app)
    {
        app.MapGet("/api/saude", () => Api(async () => Ok(await OnUi(() => Sd.Info()))));

        // Teste de resfriamento: {"label":"Antes da limpeza","kind":"antes|depois|outro","room":24}
        app.MapPost("/api/saude/teste", (HttpRequest req) => Api(async () =>
        {
            var b = await Body(req, optional: true);
            string? label = StrOf(b, "label"), kind = StrOf(b, "kind");
            float? room = Num(b, "room", 0, 50);
            return Ok(await OnUi(() =>
            {
                if (Sd.StartTest(label, kind, room) is string err) throw Conflict(err);
                return Sd.Info();
            }));
        }));
        app.MapDelete("/api/saude/teste", () => Api(async () => Ok(await OnUi(() => { Sd.CancelTest(); return Sd.Info(); }))));
        app.MapDelete("/api/saude/teste/{id:long}", (long id) => Api(async () => Ok(await OnUi(() =>
        {
            if (!Sd.DeleteTest(id)) throw NotFound("Teste não encontrado.");
            return Sd.Info();
        }))));

        // Silêncio: {"enabled":true,"limitDb":38,"releaseTemp":80,"points":[{"pct":30,"db":31.5},...]}
        app.MapPost("/api/saude/ruido", (HttpRequest req) => Api(async () =>
        {
            var b = await Body(req);
            bool? on = Bool(b, "enabled");
            float? limit = Num(b, "limitDb", 15, 90), release = Num(b, "releaseTemp", 60, 95);
            List<NoisePoint>? pts = null;
            if (Has(b, "points", out var arr) && arr.ValueKind == JsonValueKind.Array)
            {
                pts = new();
                foreach (var p in arr.EnumerateArray())
                {
                    float? pct = Num(p, "pct", 0, 100), db = Num(p, "db", 0, 140);
                    if (pct is float x && db is float y) pts.Add(new NoisePoint { Pct = x, Db = y });
                }
            }
            return Ok(await OnUi(() =>
            {
                if (Sd.SetNoise(on, limit, pts, release) is string err) throw Bad(err);
                _save();
                return Sd.Info();
            }));
        }));
        // Prende as ventoinhas num % enquanto o celular mede: {"percent":50,"seconds":12} ou {"percent":null}
        app.MapPost("/api/saude/ruido/segurar", (HttpRequest req) => Api(async () =>
        {
            var b = await Body(req);
            float? pct = Num(b, "percent", 0, 100);
            float sec = Num(b, "seconds", 1, 20) ?? 12;
            return Ok(await OnUi(() =>
            {
                if (Sd.Hold(pct, sec) is string err) throw Conflict(err);
                return Sd.Noise();
            }));
        }));
        // Barulho medido agora: {"db":36.2} (a cada 1 a 3 s enquanto a tela do Silêncio está aberta)
        app.MapPost("/api/saude/ruido/ao-vivo", (HttpRequest req) => Api(async () =>
        {
            var b = await Body(req);
            float db = Num(b, "db", 0, 140) ?? throw Bad("Mande {\"db\":36.2}.");
            return Ok(await OnUi(() => { Sd.Live(db); return Sd.Noise(); }));
        }));
    }
}
