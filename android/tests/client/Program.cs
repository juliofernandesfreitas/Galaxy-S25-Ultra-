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

// Dados novos do servidor v3.5 (perf, discos) e próximo perfil
s = await api.GetStatusAsync();
Check(s.Perf?.Fps == 143.2f && s.Perf.GpuClockMhz == null && s.Perf.FpsApp == "cs2" && s.IntervalMs == 1000, "status v3.5: perf");
Check(s.Disks.Count == 1 && s.Disks[0].LifePercent == 92f && s.Disks[0].Health == "Boa", "status v3.5: discos");
await api.SetProfileAsync("Silencioso");
s = await api.NextProfileAsync();
Check(s.ActiveProfile == "Equilibrado", "próximo perfil (servidor novo)");
s = await api.NextProfileAsync(); s = await api.NextProfileAsync();
Check(s.ActiveProfile == "Silencioso", "próximo perfil dá a volta e pula a BIOS");

// Servidor antigo (sem perf e sem /api/profile/next)
var old = new ApiClient("127.0.0.1", 5580);
old.Token = (await old.PairAsync("123456", "teste")).Token;
var so = await old.GetStatusAsync();
Check(so.Perf == null && so.Disks.Count == 0, "servidor antigo: sem perf/discos, sem erro");
await old.SetProfileAsync("Desempenho");
so = await old.NextProfileAsync();
Check(so.ActiveProfile == "Silencioso", "servidor antigo: próximo perfil calculado no celular");

// WebSocket igual ao LiveService
using (var ws = new ClientWebSocket())
{
    ws.Options.CollectHttpResponseDetails = true;
    ws.Options.SetRequestHeader("X-Token", api.Token);
    await ws.ConnectAsync(api.WebSocketUri, default);
    var buf = new byte[65536];
    var r = await ws.ReceiveAsync(buf, default);
    var text = Encoding.UTF8.GetString(buf, 0, r.Count);
    await ws.SendAsync(Encoding.UTF8.GetBytes("{\"type\":\"setRate\",\"ms\":250}"), WebSocketMessageType.Text, true, default);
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

// QR code (formato gerado pelo RemotePanel do PC)
Check(QrPairing.TryParse("cventoinhas://pair?hosts=192.168.0.15%2C10.0.0.5&port=5577&code=654321&name=MEU%20PC", out var qr)
      && qr.Hosts.Count == 2 && qr.Hosts[1] == "10.0.0.5" && qr.Port == 5577 && qr.Code == "654321" && qr.Name == "MEU PC", "QR: leitura do link");
Check(!QrPairing.TryParse("https://exemplo.com/?code=123456", out _), "QR: link de outro app recusado");
Check(!QrPairing.TryParse("cventoinhas://pair?hosts=1.2.3.4&code=12", out _), "QR: código incompleto recusado");
Check(!QrPairing.TryParse("cventoinhas://pair?code=123456", out _), "QR: sem endereço recusado");
// Primeiro endereço não responde (outra placa de rede do PC); o segundo é o certo.
QrPairing.TryParse("cventoinhas://pair?hosts=192.0.2.250,127.0.0.1&port=5577&code=123456&name=MEU-PC", out qr);
var sw = System.Diagnostics.Stopwatch.StartNew();
var (qhost, qres) = await QrPairing.PairAsync(qr, "Galaxy S25 Ultra");
Check(qhost == "127.0.0.1" && qres.Token.Length > 0, $"QR: pareia pelo endereço que responde ({sw.ElapsedMilliseconds} ms)");
try { await QrPairing.PairAsync(qr with { Hosts = new[] { "127.0.0.1" }, Port = 5999 }, "x"); Check(false, "QR: PC inalcançável"); }
catch (ApiException e) { Check(e.Message.StartsWith("Não consegui falar com MEU-PC"), "QR: PC inalcançável -> mensagem amigável"); }

Console.WriteLine(failures == 0 ? "TUDO OK" : $"{failures} FALHA(S)");
return failures;
