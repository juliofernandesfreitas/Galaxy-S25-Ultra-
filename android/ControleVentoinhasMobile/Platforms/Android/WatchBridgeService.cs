using System.Text;
using System.Text.Json;
using Android.App;
using Android.Content;
using Android.Gms.Extensions;
using Android.Gms.Wearable;
using ControleVentoinhasMobile.Services;

namespace ControleVentoinhasMobile;

/// <summary>
/// Ponte do relógio (Central do PC Relógio 1.3+): o relógio manda /cv/req pelo Bluetooth, o celular chama o PC
/// com o pareamento dele e devolve /cv/resp. Pedido: {id, m: GET|POST, p: "/api/...", b?} ou {id, wol: true}.
/// Resposta: {id, ok, b} ou {id, ok: false, e, unauth}. Só rotas /api/.
/// </summary>
[Service(Exported = true)]
[IntentFilter(new[] { "com.google.android.gms.wearable.MESSAGE_RECEIVED" }, DataScheme = "wear", DataHost = "*", DataPathPrefix = "/cv")]
public class WatchBridgeService : WearableListenerService
{
    public const string PathReq = "/cv/req", PathResp = "/cv/resp";

    public override void OnMessageReceived(IMessageEvent? e)
    {
        if (e?.Path == WatchErrors.Path && e.GetData() is { } err) { WatchErrors.Receive(ApplicationContext!, err); return; }
        if (e?.Path != PathReq || e.GetData() is not { } data) return;
        string node = e.SourceNodeId!;
        var ctx = ApplicationContext!;
        Task.Run(async () =>
        {
            string id = "";
            string reply;
            try
            {
                using var doc = JsonDocument.Parse(data);
                var r = doc.RootElement;
                id = r.TryGetProperty("id", out var idv) ? idv.GetString() ?? "" : "";
                if (!ConnectionStore.HasPc) throw new InvalidOperationException("O celular não está pareado com nenhum PC.");
                JsonElement b;
                if (r.TryGetProperty("wol", out _))
                {
                    var pc = ConnectionStore.Current;
                    if (pc == null || !WakeOnLan.TryParseMac(pc.Mac, out _))
                        throw new InvalidOperationException("O celular ainda não sabe a placa de rede do PC. Abra Ligar/desligar no celular com o PC ligado.");
                    await WakeOnLan.SendAsync(pc.Mac!, pc.Broadcast);
                    b = JsonDocument.Parse("{}").RootElement.Clone();
                }
                else
                {
                    string method = r.TryGetProperty("m", out var mv) ? mv.GetString() ?? "GET" : "GET";
                    string path = r.GetProperty("p").GetString() ?? "/api/status";
                    if (!path.StartsWith("/api/", StringComparison.Ordinal)) throw new InvalidOperationException("Rota inválida.");
                    object body = r.TryGetProperty("b", out var bv) ? bv.Clone() : new { };
                    b = await LiveService.CallAnyAsync((api, ct) => method == "POST" ? api.PostAsync<JsonElement>(path, body, ct) : api.GetAsync<JsonElement>(path, ct));
                }
                reply = JsonSerializer.Serialize(new { id, ok = true, b });
            }
            catch (ApiException ex) { reply = JsonSerializer.Serialize(new { id, ok = false, e = ex.Message, unauth = ex.Unauthorized }); }
            catch (Exception ex) { reply = JsonSerializer.Serialize(new { id, ok = false, e = ex.Message, unauth = false }); }
            try { await WearableClass.GetMessageClient(ctx).SendMessage(node, PathResp, Encoding.UTF8.GetBytes(reply)).AsAsync<Java.Lang.Object>(); }
            catch { }
        });
    }
}
