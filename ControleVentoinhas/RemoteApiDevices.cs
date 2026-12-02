using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace ControleVentoinhas;

// =====================================================================================
//  Aparelhos pareados (3.25.0): lista com último acesso, desconectar um só, e o registro
//  na linha do tempo dos comandos perigosos que vêm de fora (com o nome do aparelho).
// =====================================================================================

public sealed partial class RemoteServer
{
    void MapDevicesApi(WebApplication app)
    {
        app.MapGet("/api/devices", (HttpRequest req) => Api(async () =>
        {
            var me = Caller(req.HttpContext)?.Id;
            return Ok(await OnUi(() => DevicesJson(me)));
        }));
        app.MapDelete("/api/devices/{id}", (string id, HttpRequest req) => Api(async () =>
        {
            var ctx = req.HttpContext;
            string did = Uri.UnescapeDataString(id).Trim();
            var me = Caller(ctx)?.Id;
            return Ok(await OnUi(() =>
            {
                var d = _cfg.PairedDevices.FirstOrDefault(x => x.Id == did) ?? throw NotFound("Esse aparelho já não está pareado.");
                string name = d.Name;
                ForgetDevice(did);
                Audit(ctx, did == me ? $"{name} saiu do pareamento" : $"Aparelho desconectado: {name}",
                      did == me ? "O próprio aparelho pediu para esquecer o pareamento." : null, 1);
                return DevicesJson(me);
            }));
        }));
    }

    /// <summary>Lista para o celular e a janela do Linux. "you" marca o aparelho que perguntou.</summary>
    object DevicesJson(string? me) => new
    {
        devices = _cfg.PairedDevices
            .OrderByDescending(d => d.LastSeen ?? d.PairedAt)
            .Select(d => new
            {
                id = d.Id,
                name = d.Name,
                pairedAt = Iso(d.PairedAt),
                lastSeen = Iso(d.LastSeen),
                lastIp = d.LastIp,
                lastAway = d.LastAway,
                online = DeviceOnline(d.Id),
                you = d.Id == me,
            }).ToList(),
    };

    /// <summary>Linha do tempo das telas: "agora", "há 5 min", "ontem 21:10", "12/11 08:00".</summary>
    public static string SeenText(DateTime? when)
    {
        if (when is not DateTime w) return "ainda não usou";
        var now = DateTime.Now;
        var ago = now - w;
        if (ago.TotalMinutes < 2) return "agora";
        if (ago.TotalMinutes < 60) return $"há {(int)ago.TotalMinutes} min";
        if (w.Date == now.Date) return "hoje " + w.ToString("HH:mm");
        if (w.Date == now.Date.AddDays(-1)) return "ontem " + w.ToString("HH:mm");
        return w.ToString("dd/MM/yyyy HH:mm");
    }

    /// <summary>
    /// Registra na linha do tempo um comando perigoso que veio de fora, com o nome de quem mandou.
    /// Pode ser chamado de qualquer thread.
    /// </summary>
    void Audit(HttpContext ctx, string title, string? detail = null, int level = 1)
    {
        string who = CallerName(ctx);
        string text = string.IsNullOrEmpty(detail) ? $"Pedido por {who}." : $"Pedido por {who}. {detail}";
        _ui.Post(_ =>
        {
            try { Timeline?.RemoteCommand(title, text, level); } catch { }
        }, null);
    }

    static string PowerTitle(string action) => action switch
    {
        "sleep" => "Pedido para o PC dormir",
        "lock" => "Pedido para bloquear a tela",
        "restart" => "Pedido para reiniciar o PC",
        "shutdown" => "Pedido para desligar o PC",
        "cancel" => "Desligamento cancelado",
        _ => "Pedido de energia: " + action,
    };
}
