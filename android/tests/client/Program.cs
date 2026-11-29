using System.Net;
using System.Net.WebSockets;
using System.Text;
using ControleVentoinhasMobile.Services;

int failures = 0;
void Check(bool ok, string what) { Console.WriteLine((ok ? "OK   " : "FALHA ") + what); if (!ok) failures++; }

var found = await Discovery.FindAsync(TimeSpan.FromSeconds(2));
Check(found.Any(p => p.Name == "MEU-PC" && p.Port == 5577), $"descoberta UDP ({found.Count} PC: {string.Join(",", found.Select(f => f.Host))})");
Check(Discovery.TryParseAddress("192.168.0.15:5577", out var h, out var po) && h == "192.168.0.15" && po == 5577, "endereço com porta");
Check(Discovery.TryParseAddress(" http://192.168.0.15/ ", out h, out po) && h == "192.168.0.15" && po == 5577, "endereço com http://");
Check(!Discovery.TryParseAddress("abc:xyz", out _, out _), "endereço inválido recusado");

var api = new ApiClient("127.0.0.1", 5577);
var info = await api.GetInfoAsync();
Check(info.App == "ControleVentoinhas" && info.PairingRequired, "GET /api/info");
try { await api.GetStatusAsync(); Check(false, "status sem token deveria dar 401"); }
catch (ApiException e) { Check(e.Unauthorized, "status sem token -> 401"); }
try { await api.PairAsync("000000", "teste"); Check(false, "código errado"); }
catch (ApiException e) { Check(e.Status == HttpStatusCode.Unauthorized && e.Message == "Código errado.", "pareamento com código errado -> 401 com mensagem do PC"); }
var pr = await api.PairAsync("123456", "Galaxy S25 Ultra");
Check(pr.Token.Length > 0 && pr.Name == "MEU-PC", "pareamento ok");
api.Token = pr.Token;
var s = await api.GetStatusAsync();
Check(s.Fans.Count == 2 && s.Fans[1].Rpm == null && s.Fans[0].Mode == "Curva" && s.Temp("virtual:gpu")?.Value == null, "status com nulls e enums");
s = await api.SetProfileAsync("Silencioso");
Check(s.ActiveProfile == "Silencioso", "trocar perfil");
try { await api.SetProfileAsync("Nada"); Check(false, "perfil inexistente"); }
catch (ApiException e) { Check(e.Status == HttpStatusCode.NotFound, "perfil inexistente -> 404"); }
s = await api.SetPauseAsync(true);
Check(s.Paused, "pausar");
s = await api.SetFanModeAsync("/lpc/nct6798d/control/0", "Manual", 61.4f);
Check(s.Fans[0].Mode == "Manual" && s.Fans[0].ManualPercent == 61, "modo Manual 61% com id contendo /");
s = await api.SetFanModeAsync("/gpu-nvidia/0/control/1", "Curva", null);
Check(s.Fans[1].Mode == "Curva", "modo Curva sem porcentagem");

// WebSocket igual ao LiveService
using (var ws = new ClientWebSocket())
{
    ws.Options.CollectHttpResponseDetails = true;
    ws.Options.SetRequestHeader("X-Token", api.Token);
    await ws.ConnectAsync(api.WebSocketUri, default);
    var buf = new byte[65536];
    var r = await ws.ReceiveAsync(buf, default);
    var text = Encoding.UTF8.GetString(buf, 0, r.Count);
    Check(text.Contains("\"type\":\"status\"") && text.Contains("MEU-PC"), "WebSocket recebe status");
}
using (var ws = new ClientWebSocket())
{
    ws.Options.CollectHttpResponseDetails = true;
    try { await ws.ConnectAsync(new Uri("ws://127.0.0.1:5577/ws?token=errado"), default); Check(false, "ws token errado"); }
    catch { Check(ws.HttpStatusCode == HttpStatusCode.Unauthorized, $"WebSocket com token errado -> {ws.HttpStatusCode}"); }
}
var off = new ApiClient("127.0.0.1", 5999);
try { await off.GetInfoAsync(); } catch (ApiException e) { Check(e.Status == null && e.Message.StartsWith("Não foi possível"), "PC desligado -> mensagem amigável"); }

Console.WriteLine(failures == 0 ? "TUDO OK" : $"{failures} FALHA(S)");
return failures;
