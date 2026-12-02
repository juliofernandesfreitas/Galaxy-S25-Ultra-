using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace ControleVentoinhas;

// =====================================================================================
//  Reiniciar no outro sistema (3.26.0): Windows <-> Linux pelo BootNext do UEFI.
//  Contrato em docs/API-celular.md.
// =====================================================================================

public sealed partial class RemoteServer
{
    void MapBootApi(WebApplication app)
    {
        app.MapGet("/api/bootswitch", () => Api(async () => Ok(BootJson(await ReadBoot()))));

        // Comando perigoso: precisa de {"confirm":true}, passa pelo aviso de 30 s no PC (cancelável) e vai para a Linha do tempo
        app.MapPost("/api/bootswitch", (HttpRequest req) => Api(async () =>
        {
            var ctx = req.HttpContext;
            var b = await Body(req);
            if (Bool(b, "confirm") != true) throw Bad("Mande {\"confirm\": true} para reiniciar no outro sistema.");
            var st = await ReadBoot();
            if (!st.Available || st.Entry == null) throw Conflict(st.Reason ?? "Não dá para reiniciar no outro sistema agora.");
            var entry = st.Entry;
            await OnUi(() =>
            {
                if (_host.Power.PendingAction != null) throw Conflict("Já tem um reinício ou desligamento contando. Cancele antes.");
                _host.Power.RestartInto(entry, st.TargetLabel, $"Reiniciar no {st.TargetLabel}. Pedido por {CallerName(ctx)}.");
                return 0;
            });
            Audit(ctx, $"Pedido para reiniciar no {st.TargetLabel}", $"Entrada do firmware: {entry.Name}. " + (_cfg.Power.SkipTimer ? "Sem aviso de 30 s (opção ligada): reinicia em 2 s." : "O PC avisa 30 s antes."), 2);
            return Accepted(await PowerJson(ctx));
        }));

        // Escolher na mão qual entrada do firmware é o outro sistema (null = achar sozinho)
        app.MapPost("/api/bootswitch/entry", (HttpRequest req) => Api(async () =>
        {
            var ctx = req.HttpContext;
            var b = await Body(req);
            // "id" ausente ou null = achar sozinho (alguns clientes não mandam campo nulo)
            string? id = Has(b, "id", out var idv) && idv.ValueKind != JsonValueKind.Null ? Str(idv)?.Trim() : null;
            if (id != null && id.Length == 0) id = null;
            if (id != null)
            {
                var all = await ReadBoot(null);
                var hit = all.Entries.FirstOrDefault(e => e.Id.Equals(id, StringComparison.OrdinalIgnoreCase))
                    ?? throw NotFound("Essa entrada não existe no firmware deste PC.");
                id = hit.Id;
            }
            await OnUi(() => { _cfg.BootSwitch.Entry = id; _save(); return 0; });
            Audit(ctx, id == null ? "Entrada do outro sistema: automática" : "Entrada do outro sistema escolhida", id, 0);
            return Ok(BootJson(await ReadBoot()));
        }));
    }

    /// <summary>Lê o firmware (programas externos, fora da thread da interface). `chosen`: a escolha guardada.</summary>
    async Task<BootState> ReadBoot() => await ReadBoot(await OnUi(() => _cfg.BootSwitch.Entry));

    static Task<BootState> ReadBoot(string? chosen) => Task.Run(() => BootSwitch.Read(chosen));

    static object BootJson(BootState s) => new
    {
        os = s.Os,
        target = s.Target,
        targetLabel = s.TargetLabel,
        available = s.Available,
        reason = s.Reason,
        entry = s.Entry == null ? null : new { id = s.Entry.Id, name = s.Entry.Name, auto = s.Auto },
        entries = s.Entries.Select(e => new { id = e.Id, name = e.Name }),
        bitlocker = s.BitLocker,
    };
}
