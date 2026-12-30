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
try { await off.GetInfoAsync(); } catch (ApiException e) { Check(e.Status == null && e.Failure == NetFailure.Refused && e.Message.Contains("Central do PC"), $"PC sem o programa -> mensagem amigável ({e.Message})"); }

// Identidade do sistema (programa 3.10): QR, regras de qual pareamento vale para quem respondeu
Check(QrPairing.TryParse("cventoinhas://pair?hosts=192.168.0.15&port=5577&code=123456&name=PC&id=9f2c00aa11bb22cc&os=Linux", out var qrId)
      && qrId.Id == "9f2c00aa11bb22cc" && qrId.Os == "Linux", "QR com identidade e sistema");
Check(QrPairing.TryParse("cventoinhas://pair?hosts=192.168.0.15&port=5577&code=123456&name=PC&id=a%3Cb", out var qrBad) && qrBad.Id == null, "QR com identidade inválida: ignora só ela");
var idPc = new PairedPc("id:aaaaaaaaaaaaaaaa", "aaaaaaaaaaaaaaaa", "192.168.0.10", 5577, new[] { "192.168.0.30" });
var oldPc = new PairedPc("192.168.0.10:5577", null, "192.168.0.10", 5577, Array.Empty<string>());
var pairedList = new[] { idPc, oldPc };
Check(PcFinder.Match(pairedList, "192.168.0.99", 5577, new PcInfo { App = "ControleVentoinhas", Id = "aaaaaaaaaaaaaaaa" }).Paired == idPc, "acha pela identidade em qualquer IP");
var other = PcFinder.Match(pairedList, "192.168.0.10", 5577, new PcInfo { App = "ControleVentoinhas", Id = "bbbbbbbbbbbbbbbb" });
Check(other.Paired == oldPc && other.Guess, "outro sistema no mesmo endereço: tenta o pareamento antigo dali");
Check(PcFinder.Match(pairedList, "192.168.0.50", 5577, new PcInfo { App = "ControleVentoinhas", Id = "bbbbbbbbbbbbbbbb" }).Paired == null, "sistema desconhecido em outro endereço: sem pareamento");
Check(PcFinder.Match(pairedList, "192.168.0.10", 5577, new PcInfo { App = "ControleVentoinhas" }) is { Paired: var poOld, Guess: false } && poOld == oldPc, "programa antigo: pelo endereço");
Check(ApiClient.Classify(new HttpRequestException("x", new Exception("failed to connect to /192.168.0.10 (port 5577) after 6000ms: isConnected failed: EHOSTUNREACH (No route to host)"))) == NetFailure.Unreachable, "erro do Android: sem rota -> PC fora da rede");
Check(ApiClient.Classify(new HttpRequestException("x", new Exception("java.net.SocketTimeoutException: failed to connect"))) == NetFailure.Timeout, "erro do Android: tempo esgotado");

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

// ---------- v3.5: tudo do PC (as mesmas chamadas das telas novas) ----------
s = await api.GetStatusAsync();
Check(s.Hardware?.Cpu?.Contains("5700X") == true && s.Fans[0].Role == "cpu" && s.Fans[1].Role == "gpu", "status: hardware e role");
var en = await api.GetAsync<EnergyDto>("/api/energy");
Check(en.Now.WallW == 189 && en.Tariff.Company == "Cemig" && en.Days.Count == 30 && en.Games.Count == 1 && en.Prefs.PsuEfficiency == 85 && en.Tariff.FlagChecked != null, "energia: GET");
en = await api.PostAsync<EnergyDto>("/api/energy/settings", new { monthlyGoal = 60f });
Check(en.Prefs.MonthlyGoal == 60 && en.Month.Goal == 60, "energia: salvar meta");
var states = await api.GetAsync<EnergyStatesDto>("/api/energy/states");
Check(states.States.Count == 2 && states.Flags[1].Kwh > 0, "energia: estados e bandeiras");
await api.PostAsync("/api/energy/ai");
Check((await api.GetAsync<EnergyDto>("/api/energy")).AiBusy, "energia: pedir dicas da IA (202 sem corpo)");
var hist = await api.GetAsync<HistoryDto>("/api/history?minutes=5&points=150");
Check(hist.Series.Count == 4 && hist.Series[0].Values.Count == 150 && hist.Series[0].Values[3] == null && hist.Series.Any(x => x.Group == "power"), "histórico com nulls");
var sens = await api.GetAsync<SensorsDto>("/api/sensors");
Check(sens.Sensors.Count == 3 && sens.Sensors[2].Value == null && sens.Sensors[1].AlertTemp == 90, "sensores: GET");
var body = new Dictionary<string, object?> { ["name"] = "VRM novo", ["inChart"] = false, ["alertTemp"] = null, ["alertFull"] = true, ["hidden"] = false };
sens = await api.PostAsync<SensorsDto>("/api/sensors/" + ApiClient.Id("/lpc/nct6798d/temperature/2"), body);
var vrm = sens.Sensors[1];
Check(vrm.Label == "VRM novo" && vrm.AlertTemp == null && vrm.AlertFull && !vrm.InChart, "sensores: salvar (alertTemp null desliga)");
var fd = await api.GetAsync<FanDetailDto>("/api/fans/" + ApiClient.Id("/lpc/nct6798d/control/0"));
Check(fd.Settings.Curve.Count == 3 && fd.Sources.Count == 2 && fd.Settings.ZeroRpmBelow == null && fd.StopPercent == 18 && fd.Settings.ExtraCurves.Count == 1, "ventoinha: detalhe");
fd.Settings.Curve.Add(new CurvePointDto { Temp = 90, Percent = 100 });
fd.Settings.RampUp = 12.5f;
fd = await api.PutAsync<FanDetailDto>("/api/fans/" + ApiClient.Id(fd.Id) + "/settings", fd.Settings);
Check(fd.Settings.Curve.Count == 4 && fd.Settings.RampUp == 12.5f, "ventoinha: salvar curva e rampa");
fd.Settings.Curve = fd.Settings.Curve.Take(1).ToList();
try { await api.PutAsync<FanDetailDto>("/api/fans/" + ApiClient.Id(fd.Id) + "/settings", fd.Settings); Check(false, "curva com 1 ponto"); }
catch (ApiException e) { Check(e.Status == HttpStatusCode.BadRequest && e.Message.Contains("2 a 12"), "ventoinha: 400 com o motivo do PC"); }
var presets = await api.GetAsync<PresetsDto>("/api/presets");
Check(presets.Presets.Count == 2 && presets.Presets[0].Curve.Count == 2, "predefinições");
var ses = await api.GetAsync<SessionsDto>("/api/sessions");
Check(ses.Sessions.Count == 1 && ses.Sessions[0].Stats[0].Max == 87 && ses.AutoRecord && ses.Recording == null, "sessões: GET");
ses = await api.PostAsync<SessionsDto>("/api/sessions/record", new { on = true });
Check(ses.Recording != null && (await api.GetStatusAsync()).Recording != null, "sessões: gravar agora (e status.recording)");
ses = await api.PostAsync<SessionsDto>("/api/sessions/record", new { on = false });
var sid = ApiClient.Id(ses.Sessions[0].Id);
var csv = System.Text.Encoding.UTF8.GetString(await api.GetBytesAsync($"/api/sessions/{sid}/csv"));
Check(ses.Recording == null && csv.StartsWith("Hora;CPU") && csv.Contains("70,5"), "sessões: parar e baixar o CSV (id com espaço)");
await api.DeleteAsync($"/api/sessions/{sid}");
Check(true, "sessões: apagar (204)");
var oc = await api.GetAsync<GpuOcDto>("/api/gpuoc");
Check(oc.Available && oc.Profiles[0].Stable?.CoreMhz == 120 && oc.Live?.UtilPct == 41 && oc.Limits?.PowerMax == null, "overclock: GET");
oc = await api.PostAsync<GpuOcDto>("/api/gpuoc/apply", new { key = "geral" });
Check(oc.ActiveKey == "geral" && !oc.Current.Stock, "overclock: aplicar");
try { await api.PostAsync<GpuOcDto>("/api/gpuoc/apply", new { key = "jogos" }); Check(false, "409"); }
catch (ApiException e) { Check(e.Status == HttpStatusCode.Conflict && e.Message.Contains("estável"), "overclock: 409 com mensagem"); }
oc = await api.PostAsync<GpuOcDto>("/api/gpuoc/reset");
Check(oc.Current.Stock, "overclock: padrão de fábrica");
var st = await api.PostAsync<PcSettingsDto>("/api/settings", new { safetyTemp = 90f });
Check(st.SafetyTemp == 90 && st.Theme == "Escuro" && st.AiConfigured == true && st.AiName != null, "configurações: salvar");
await api.PostAsync("/api/ai/profile", new { use = "jogar", priority = "frio" });
var aist = await api.GetAsync<AiStateDto>("/api/ai");
Check(aist.Busy && aist.Configured == true, "IA: gerar perfil (202) e ficar pensando");
await Task.Delay(1600);
aist = await api.GetAsync<AiStateDto>("/api/ai");
Check(!aist.Busy && aist.Suggestion?.Fans.Count == 1 && aist.Suggestion.Fans[0].Reason != null, "IA: sugestão chega");
s = await api.PostAsync<StatusDto>("/api/ai/profile/apply", new { name = aist.Suggestion!.Name });
Check(s.ActiveProfile == "IA · Jogos", "IA: criar e ativar");
await api.PostAsync("/api/ai/ask", new { question = "Por que a GPU esquenta?" });
Check((await api.GetAsync<AiStateDto>("/api/ai")).Text?.Contains("GPU") == true, "IA: pergunta");

// Atualizar o app pelo PC
var up = await api.GetAsync<AppUpdateDto>("/api/app");
var file = Path.Combine(Path.GetTempPath(), "teste-update.apk");
double lastProgress = 0;
await api.DownloadToFileAsync("/api/app/apk", file, up.Size, p => lastProgress = p);
var sha = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(file)));
Check(up.VersionCode == 99 && new FileInfo(file).Length == up.Size && sha == up.Sha256 && lastProgress == 1, "atualização: versão, download com progresso e sha256");
try { await old.GetAsync<AppUpdateDto>("/api/app"); Check(false, "servidor antigo /api/app"); }
catch (ApiException e) { Check(e.Status == HttpStatusCode.NotFound, "atualização: servidor sem APK -> 404 (o app esconde)"); }

// Menu do celular (servidor 3.5.1): perfis e ligar/desligar
var pf = await api.GetAsync<ProfilesDto>("/api/profiles");
Check(pf.Profiles.Count >= 4 && pf.Profiles.First(p => p.Name == "Silencioso") is { Builtin: true, CanRename: false } && pf.Auto?.Enabled == false && pf.Auto.Night == null, "perfis: lista");
pf = await api.PostAsync<ProfilesDto>("/api/profiles", new System.Text.Json.Nodes.JsonObject { ["name"] = "Noite / leve", ["copyFrom"] = "Silencioso" });
Check(pf.Profiles.Any(p => p.Name == "Noite / leve" && p.CanRename && p.CanDelete), "perfis: criar (copia)");
try { await api.PostAsync<ProfilesDto>("/api/profiles", new { name = "noite / LEVE" }); Check(false, "nome repetido"); }
catch (ApiException e) { Check(e.Status == HttpStatusCode.Conflict && e.Message.Contains("nome"), "perfis: nome repetido -> 409 com mensagem"); }
pf = await api.PostAsync<ProfilesDto>("/api/profiles/rename", new { from = "Noite / leve", to = "Madrugada" });
Check(pf.Profiles.Any(p => p.Name == "Madrugada") && pf.Profiles.All(p => p.Name != "Noite / leve"), "perfis: renomear");
var autoBody = new System.Text.Json.Nodes.JsonObject { ["enabled"] = true, ["game"] = "Desempenho", ["night"] = new System.Text.Json.Nodes.JsonObject { ["profile"] = "Madrugada", ["from"] = "23:00", ["to"] = "07:00" } };
pf = await api.PostAsync<ProfilesDto>("/api/profiles/auto", autoBody);
Check(pf.Auto is { Enabled: true, Game: "Desempenho" } && pf.Auto.Night?.Profile == "Madrugada" && pf.Auto.Night.To == "07:00", "perfis: troca automática");
pf = await api.PostAsync<ProfilesDto>("/api/profiles/auto", new System.Text.Json.Nodes.JsonObject { ["game"] = null });
Check(pf.Auto?.Game == null && pf.Auto?.Night != null, "perfis: game:null desliga só a troca do jogo (null vai no JSON)");
pf = await api.PostAsync<ProfilesDto>("/api/profiles/auto", new System.Text.Json.Nodes.JsonObject { ["night"] = null });
pf = await api.DeleteAsync<ProfilesDto>("/api/profiles/" + ApiClient.Id("Madrugada"));
Check(pf.Profiles.All(p => p.Name != "Madrugada"), "perfis: apagar (nome codificado)");
try { await api.DeleteAsync<ProfilesDto>("/api/profiles/" + ApiClient.Id("Silencioso")); Check(false, "apagar do programa"); }
catch (ApiException e) { Check(e.Status == HttpStatusCode.Conflict, "perfis: apagar perfil do programa -> 409"); }
var pw = await api.GetAsync<PowerDto>("/api/power");
Check(pw.UptimeSec == 11520 && pw.Wired == true && WakeOnLan.TryParseMac(pw.Mac, out _) && pw.Pending == null && pw.Schedule?.SkipIfGame == true, "energia do PC: estado");
pw = await api.PostAsync<PowerDto>("/api/power", new { action = "shutdown" });
Check(pw.Pending is { Action: "shutdown", SecondsLeft: 30 } && pw.Pending.At != null, "energia do PC: desligar (202 com contagem)");
pw = await api.PostAsync<PowerDto>("/api/power", new { action = "cancel" });
Check(pw.Pending == null, "energia do PC: cancelar");
pw = await api.PostAsync<PowerDto>("/api/power/schedule", new System.Text.Json.Nodes.JsonObject { ["shutdownAt"] = "01:00", ["afterIdleNetwork"] = true });
Check(pw.Schedule is { ShutdownAt: "01:00", AfterIdleNetwork: true } && pw.Network != null && pw.Network.DownKBps == null, "energia do PC: agendar");
pw = await api.PostAsync<PowerDto>("/api/power/schedule", new System.Text.Json.Nodes.JsonObject { ["shutdownAt"] = null });
Check(pw.Schedule?.ShutdownAt == null && pw.Schedule.AfterIdleNetwork, "energia do PC: shutdownAt:null desliga só o horário");
s = await api.GetStatusAsync();
Check(s.UptimeSec == 11520 && s.Disks[0].Reason == null, "status 3.5.1: uptimeSec");
try { await old.GetAsync<ProfilesDto>("/api/profiles"); Check(false, "servidor antigo /api/profiles"); }
catch (ApiException e) { Check(e.Status == HttpStatusCode.NotFound, "perfis: servidor antigo -> 404 (o app avisa para atualizar o PC)"); }
var magic = WakeOnLan.MagicPacket("a8-a1-59-3c-0f-22");
Check(magic.Length == 102 && magic.Take(6).All(x => x == 0xFF) && magic[6] == 0xA8 && magic[101] == 0x22 && !WakeOnLan.TryParseMac("A8:A1:59:3C:0F", out _) && !WakeOnLan.TryParseMac("zz:a1:59:3c:0f:22", out _), "ligar pela rede: pacote mágico");

// Atualizar o app pela nuvem (Releases do GitHub): escolhe o release do celular, não o do PC
var releases = """
[
  { "tag_name": "v3.5.1", "draft": false, "prerelease": false, "assets": [ { "name": "CentralDoPC-v3.5.1.zip", "browser_download_url": "https://x/pc.zip", "size": 1 } ] },
  { "tag_name": "celular-v2.3.0", "draft": true, "prerelease": false, "assets": [ { "name": "CentralDoPC.apk", "browser_download_url": "https://x/rascunho.apk", "size": 1 }, { "name": "CentralDoPC.apk.json", "browser_download_url": "https://x/r.json", "size": 1 } ] },
  { "tag_name": "celular-v2.2.1", "draft": false, "prerelease": true, "assets": [] },
  { "tag_name": "celular-v2.2.0", "draft": false, "prerelease": false, "assets": [ { "name": "CentralDoPC.apk" , "browser_download_url": "https://x/sem-json.apk", "size": 5 } ] },
  { "tag_name": "celular-v2.1.2", "draft": false, "prerelease": false, "body": "## Novidades\r\n- **Atualiza pela nuvem**\r\n\r\n- Instala sozinho", "html_url": "https://x/rel",
    "assets": [ { "name": "CentralDoPC.apk.json", "browser_download_url": "https://x/a.json", "size": 70 }, { "name": "CentralDoPC.apk", "browser_download_url": "https://x/a.apk", "size": 17484497 } ] },
  { "tag_name": "v3.5.0", "assets": [] }
]
""";
var rel = CloudRelease.Pick(releases);
Check(rel?.Tag == "celular-v2.1.2" && rel.ApkUrl == "https://x/a.apk" && rel.InfoUrl == "https://x/a.json" && rel.Size == 17484497,
    "nuvem: pula release do PC, rascunho, pré-versão e release sem .json");
Check(CloudRelease.ShortNotes(rel?.Notes) == "Novidades\nAtualiza pela nuvem\nInstala sozinho", "nuvem: notas curtas sem marcação");
Check(CloudRelease.Pick("[]") == null && CloudRelease.Pick("""{"message":"API rate limit exceeded"}""") == null, "nuvem: lista vazia ou erro do GitHub -> nada");
var infoJson = System.Text.Json.JsonSerializer.Deserialize<AppUpdateDto>("""{"versionCode":6,"versionName":"2.1.2","size":17484497,"sha256":"AB12"}""", Json.Options)!;
Check(infoJson.VersionCode == 6 && infoJson.VersionName == "2.1.2" && infoJson.Size == 17484497 && infoJson.Sha256 == "AB12" && !infoJson.FromCloud, "nuvem: CentralDoPC.apk.json");
try
{
    using var gh = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
    gh.DefaultRequestHeaders.UserAgent.ParseAdd("CentralDoPC-teste");
    var live = CloudRelease.Pick(await gh.GetStringAsync(CloudRelease.ListUrl));
    Console.WriteLine($"info  GitHub de verdade: {(live == null ? "nenhum release do celular ainda" : live.Tag + " " + live.Size + " bytes")}");
}
catch (Exception e) { Console.WriteLine("info  GitHub de verdade inacessível: " + e.Message); }
Check(CloudRelease.RawInfoUrl.StartsWith("https://raw.githubusercontent.com/") && CloudRelease.FileUrl("2.2.0", CloudRelease.ApkAsset).EndsWith("/releases/download/celular-v2.2.0/CentralDoPC.apk"), "nuvem: caminho sem a API (quando o GitHub dá 403)");

// Pacote 3.27: pcId, Tailscale, visitas, sem aviso de 30 s
var st327 = System.Text.Json.JsonSerializer.Deserialize<StatusDto>("""{"name":"FREITAS04","pcId":"pc0123456789abcd","os":"linux","activeProfile":"Silencioso"}""", Json.Options)!;
Check(st327.PcId == "pc0123456789abcd" && st327.Os == "linux", "3.27: status traz pcId e os");
var ts = System.Text.Json.JsonSerializer.Deserialize<TailscaleDiagDto>("""{"installed":true,"daemonRunning":true,"authenticated":false,"state":"NeedsLogin","level":1,"summary":"Entre no Tailscale.","authUrl":"https://login.tailscale.com/a/1","reachable":false,"os":"Linux"}""", Json.Options)!;
Check(ts.State == "NeedsLogin" && ts.Level == 1 && ts.AuthUrl != null && !ts.Reachable && ts.DaemonRunning, "3.27: /api/tailscale");
var gl = System.Text.Json.JsonSerializer.Deserialize<GuestListDto>("""{"guests":[{"id":"g1","name":"Visita Ana","expiresAt":"2026-12-02T12:00:00","secondsLeft":3600,"online":true}]}""", Json.Options)!;
Check(gl.Guests.Count == 1 && gl.Guests[0].SecondsLeft == 3600 && gl.Guests[0].Online && gl.Guests[0].Token == null, "3.27: lista de visitas (sem token)");
var gc = System.Text.Json.JsonSerializer.Deserialize<GuestDto>("""{"id":"g1","name":"Ana","token":"abc","hours":4,"link":"cventoinhas://guest?x"}""", Json.Options)!;
Check(gc.Token == "abc" && gc.Hours == 4 && gc.Link!.StartsWith("cventoinhas://guest"), "3.27: criação de visita traz token e link");
var pw327 = System.Text.Json.JsonSerializer.Deserialize<PowerDto>("""{"schedule":{"skipTimer":true}}""", Json.Options)!;
Check(pw327.Schedule?.SkipTimer == true, "3.27: schedule.skipTimer");
var pr327 = System.Text.Json.JsonSerializer.Deserialize<PairResult>("""{"token":"t","name":"PC","id":"i","os":"Linux","pcId":"pc0123456789abcd"}""", Json.Options)!;
Check(pr327.PcId == "pc0123456789abcd", "3.27: pareamento traz pcId");

// Pacote 3.30: monitor (DDC/CI) e gasto por sistema
var mon = System.Text.Json.JsonSerializer.Deserialize<MonitorsDto>("""
{"scanning":false,"supported":true,"backend":"ddcutil","reason":null,"screenOffSupported":true,"invalid":["AOC Q27G2"],
 "monitors":[{"id":"3f9a1c2e","name":"LG ULTRAGEAR","connector":"DP-1","primary":true,"ok":true,"settling":false,
 "brightness":{"value":60,"raw":60,"max":100},"contrast":{"value":50,"raw":50,"max":100},"volume":null,
 "input":{"value":15,"name":"DisplayPort-1","optionsKnown":true,"options":[{"value":15,"name":"DisplayPort-1"},{"value":17,"name":"HDMI-1"}]},
 "power":{"state":"on","raw":1}}]}
""", Json.Options)!;
Check(mon.Supported && mon.ScreenOffSupported && mon.Invalid.Count == 1 && mon.Monitors.Count == 1, "3.30: /api/monitors lê a lista");
var mm = mon.Monitors[0];
Check(mm.Brightness!.Value == 60 && mm.Volume == null && mm.Input!.Options.Count == 2 && mm.Input.Options[1].Name == "HDMI-1" && mm.Power!.State == "on", "3.30: brilho, entrada e energia do monitor");
var en330 = System.Text.Json.JsonSerializer.Deserialize<EnergyDto>("""
{"systems":[{"os":"Linux","self":true,"monthKwh":1.54,"monthCost":1.82,"todayKwh":0.13,"todayCost":0.15,"last30Kwh":1.54,"last30Cost":1.82,"onHours30":16.2},
 {"os":"Windows","self":false,"monthKwh":3.24,"monthCost":3.82,"todayKwh":0.12,"todayCost":0.14,"last30Kwh":3.24,"last30Cost":3.82,"onHours30":27,"updated":"2026-12-01T02:53:22"}]}
""", Json.Options)!;
Check(en330.Systems.Count == 2 && en330.Systems[1].TodayCost == 0.14f && en330.Systems[0].Last30Cost == 1.82f && en330.Systems[1].Updated != null, "3.30: gasto por sistema traz R$ de hoje e 30 dias");

// Pacote 3.31: temperatura da CPU na tela
var st331 = System.Text.Json.JsonSerializer.Deserialize<PcSettingsDto>("""
{"cpuShown":"ccd","cpuOffset":-11,"cpuShownNames":["Tctl (ponto mais quente)","CCD1 (chip dos núcleos)","Soquete (sensor da placa)"],
 "cpuOptions":[{"id":"tctl","name":"Tctl","value":67.0},{"id":"ccd","name":"CCD1","value":61.5},{"id":"socket","name":"Soquete","value":null}]}
""", Json.Options)!;
Check(st331.CpuShown == "ccd" && st331.CpuOffset == -11 && st331.CpuOptions!.Count == 3 && st331.CpuOptions[2].Value == null && st331.CpuShownNames!.Count == 3, "3.31: /api/settings traz cpuShown, cpuOffset e cpuOptions");

var st331b = System.Text.Json.JsonSerializer.Deserialize<StatusDto>("""
{"temps":[{"id":"virtual:cpu","label":"CPU","value":67.0}],"cpuShown":{"id":"cpu:shown","label":"CCD1","value":56.0}}
""", Json.Options)!;
var st331c = System.Text.Json.JsonSerializer.Deserialize<StatusDto>("""{"temps":[{"id":"virtual:cpu","label":"CPU","value":67.0}]}""", Json.Options)!;
Check(st331b.CpuDisplay == 56f && st331b.Temp("virtual:cpu")!.Value == 67f && st331c.CpuDisplay == 67f, "3.31: CPU mostrada vem de cpuShown; sem ele (PC antigo) cai no Tctl e o virtual:cpu segue puro");

// Pacote 3.32: modo de imagem e ajustes do fabricante
var mon332 = System.Text.Json.JsonSerializer.Deserialize<MonitorsDto>("""
{"supported":true,"monitors":[{"id":"a1","name":"LG ULTRAWIDE","ok":true,
 "mode":{"value":8,"name":"Leitura","optionsKnown":true,"options":[{"value":0,"name":"Personalizado"},{"value":3,"name":"Cinema"},{"value":8,"name":"Leitura"}]},
 "extras":[{"code":"E2","label":"Tempo de resposta","value":2,"max":3,"options":[1,2,3]},{"code":"E5","label":null,"value":50,"max":100,"options":[]}]}]}
""", Json.Options)!;
var m332 = mon332.Monitors[0];
Check(m332.Mode!.Value == 8 && m332.Mode.OptionsKnown && m332.Mode.Options.Count == 3 && m332.Mode.Options[1].Name == "Cinema", "3.32: modo de imagem traz as opções com nome");
Check(m332.Extras!.Count == 2 && m332.Extras[0].Code == "E2" && m332.Extras[0].Label == "Tempo de resposta" && m332.Extras[0].Options.Count == 3 && m332.Extras[1].Label == null && m332.Extras[1].Max == 100, "3.32: ajustes do fabricante (código, nome, valor, máximo)");

Console.WriteLine(failures == 0 ? "TUDO OK" : $"{failures} FALHA(S)");
return failures;
