// Teste do serviço do Linux: o mesmo ApiClient do app do celular contra o serviço rodando no PC simulado.
// Uso: dotnet run -- PASTA_RUN   (a pasta onde o serviço grava janela.json)
using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using ControleVentoinhasMobile.Services;

int failures = 0;
void Check(bool ok, string what) { Console.WriteLine((ok ? "OK    " : "FALHA ") + what); if (!ok) failures++; }

string run = args.Length > 0 ? args[0] : "/run/centraldopc";
var janela = JsonDocument.Parse(File.ReadAllText(Path.Combine(run, "janela.json"))).RootElement;
int port = janela.GetProperty("port").GetInt32();
string localToken = janela.GetProperty("token").GetString()!;

var anon = new ApiClient("127.0.0.1", port);
var info = await anon.GetInfoAsync();
Check(info.App == "ControleVentoinhas" && info.PairingRequired, "GET /api/info sem chave");

// ---------- Identidade do PC físico (3.27) ----------
{
    using var raw = new HttpClient();
    using var resp = await raw.GetAsync($"http://127.0.0.1:{port}/api/info");
    var infoJson = JsonDocument.Parse(await resp.Content.ReadAsStringAsync()).RootElement;
    string? pcId = infoJson.TryGetProperty("pcId", out var pv) && pv.ValueKind == JsonValueKind.String ? pv.GetString() : null;
    bool hex16 = pcId is { Length: 16 } && pcId.All(c => "0123456789abcdef".Contains(c));
    Check(hex16, $"pcId: /api/info traz 16 letras/números minúsculos ({pcId})");
    Check(resp.Headers.TryGetValues("X-CV-Pc", out var hv) && hv.First() == pcId, "pcId: o cabeçalho X-CV-Pc é o mesmo");
    Check(ControleVentoinhas.PcIdentity.Id == pcId, "pcId: o servidor usa a mesma identidade deste PC");
    var a = ControleVentoinhas.PcIdentity.FromUuid("{4C4C4544-0042-5710-8031-B4C04F4D3532}");
    var b = ControleVentoinhas.PcIdentity.FromUuid("4c4c4544-0042-5710-8031-b4c04f4d3532");
    Check(a != null && a == b && a.Length == 16, "pcId: o UUID da placa-mãe vira o mesmo id (maiúscula, chaves e traços não importam)");
    Check(ControleVentoinhas.PcIdentity.FromUuid("00000000-0000-0000-0000-000000000000") == null
          && ControleVentoinhas.PcIdentity.FromUuid("FFFFFFFF-FFFF-FFFF-FFFF-FFFFFFFFFFFF") == null
          && ControleVentoinhas.PcIdentity.FromUuid("") == null && ControleVentoinhas.PcIdentity.FromUuid(null) == null,
          "pcId: UUID vazio, só zeros ou só F não vale");
    Check(ControleVentoinhas.PcIdentity.FromMac("AA:BB:CC:00:11:22") == ControleVentoinhas.PcIdentity.FromMac("aabbcc001122")
          && ControleVentoinhas.PcIdentity.FromMac("AA:BB:CC:00:11:22") != a, "pcId: o MAC (reserva) tem o seu próprio id, estável");
}
try { await anon.GetStatusAsync(); Check(false, "status sem chave deveria dar 401"); }
catch (ApiException e) { Check(e.Unauthorized, "status sem chave -> 401"); }

// ---------- Janela (chave local) ----------
var ui = new ApiClient("127.0.0.1", port, localToken);
var li = await ui.GetAsync<JsonElement>("/api/local/info");
Check(li.GetProperty("simulated").GetBoolean() && li.GetProperty("drivers").GetArrayLength() >= 3, "janela: /api/local/info");
var st = await ui.GetStatusAsync();
Check(st.Fans.Count >= 4 && st.Temps.Any(t => t.Id == "virtual:cpu" && t.Value > 20), "janela: status com ventoinhas e CPU");
Check(st.Hardware?.Board == "ROG STRIX B550-F GAMING WIFI II" && st.Hardware.Cpu == "AMD Ryzen 7 5700X", "janela: nomes do hardware");
Check(st.Disks.Count == 1 && st.Disks[0].Name.Contains("S70") && st.Disks[0].LifePercent == 97, "janela: SSD com SMART (97% de vida)");

// Celular ligado: código de pareamento (começa desligado, como no PC novo)
if (li.GetProperty("remote").GetProperty("enabled").GetBoolean())
{
    await ui.PostAsync<JsonElement>("/api/local/remote", new { enabled = false });
    await LocalInfoAfterRestart();
}
var req = await ui.PostAsync<JsonElement>("/api/local/remote", new { enabled = true });
Check(req.GetProperty("restarting").GetBoolean(), "janela: pedido para ligar o celular (servidor reinicia depois de responder)");
var on = await LocalInfoAfterRestart();
string? code = on.GetProperty("remote").GetProperty("code").GetString();
Check(on.GetProperty("remote").GetProperty("running").GetBoolean() && code?.Length == 6, "janela: liga o celular e mostra o código");
await Task.Delay(600);
// Descoberta: o celular manda "CV_DISCOVER" na porta seguinte (aqui direto para o próprio PC, sem broadcast)
using (var udp = new System.Net.Sockets.UdpClient())
{
    await udp.SendAsync(Encoding.ASCII.GetBytes("CV_DISCOVER"), new IPEndPoint(IPAddress.Loopback, port + 1));
    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
    var rr = await udp.ReceiveAsync(cts.Token);
    var d = JsonDocument.Parse(rr.Buffer).RootElement;
    Check(d.GetProperty("app").GetString() == "ControleVentoinhas" && d.GetProperty("port").GetInt32() == port, "celular: descoberta UDP responde");
}

// ---------- Celular ----------
try { await anon.PairAsync("000000", "teste"); Check(false, "código errado"); }
catch (ApiException e) { Check(e.Status == HttpStatusCode.Unauthorized, "celular: código errado -> 401"); }
var pr = await anon.PairAsync(code!, "Galaxy S25 Ultra");
Check(pr.Token.Length > 20, "celular: pareamento");
var phone = new ApiClient("127.0.0.1", port, pr.Token);
var s = await phone.GetStatusAsync();
Check(s.App == "ControleVentoinhas" && s.Profiles.Count >= 3 && s.Perf?.CpuLoad != null, "celular: status");
try { await phone.GetAsync<JsonElement>("/api/local/info"); Check(false, "chave do celular nas rotas da janela"); }
catch (ApiException e) { Check(e.Status == HttpStatusCode.Forbidden, "celular: rotas da janela recusadas (403)"); }

s = await phone.SetProfileAsync("Silencioso");
Check(s.ActiveProfile == "Silencioso", "celular: trocar perfil");
s = await phone.NextProfileAsync();
Check(s.ActiveProfile == "Equilibrado", "celular: próximo perfil");
string fanId = s.Fans[1].Id;
s = await phone.SetFanModeAsync(fanId, "Manual", 70);
Check(s.Fans[1].Mode == "Manual" && s.Fans[1].ManualPercent == 70, "celular: ventoinha em Manual 70% (id com /)");
await phone.SetPauseAsync(true);
await Task.Delay(1500);
Check((await phone.GetStatusAsync()).Paused, "celular: pausar");
await phone.SetPauseAsync(false);
await Task.Delay(1500);
Check(!(await phone.GetStatusAsync()).Paused, "celular: voltar");

var energy = await phone.GetAsync<EnergyDto>("/api/energy");
Check(energy.Now.WallW > 0 && energy.Tariff.Kwh > 0, $"celular: energia ({energy.Now.WallW:0} W na tomada)");
var hist = await phone.GetAsync<HistoryDto>("/api/history?minutes=5&points=60");
Check(hist.Series.Any(x => x.Key == "cpu") && hist.Series.Any(x => x.Group == "rpm"), $"celular: gráficos ({hist.Series.Count} séries)");
var sens = await phone.GetAsync<SensorsDto>("/api/sensors");
Check(sens.Sensors.Count >= 10, $"celular: sensores ({sens.Sensors.Count})");
var fan = await phone.GetAsync<FanDetailDto>("/api/fans/" + Uri.EscapeDataString(fanId));
Check(fan.Id == fanId && fan.Sources.Count > 3, "celular: detalhes da ventoinha");
var curve = new[] { new { temp = 30, percent = 25 }, new { temp = 60, percent = 55 }, new { temp = 80, percent = 100 } };
var fan2 = await phone.PutAsync<FanDetailDto>("/api/fans/" + Uri.EscapeDataString(fanId) + "/settings", new { mode = "Curva", curve });
Check(fan2.Settings.Mode == "Curva" && fan2.Settings.Curve.Count == 3, "celular: curva nova");
var presets = await phone.GetAsync<PresetsDto>("/api/presets");
Check(presets.Presets.Count > 0, "celular: curvas prontas");
var oc = await phone.GetAsync<GpuOcDto>("/api/gpuoc");
Check(!oc.Available && oc.Why != null, "celular: overclock indisponível no Linux (com o motivo)");
var set = await phone.GetAsync<PcSettingsDto>("/api/settings");
Check(set.IntervalMs > 0 && set.AiProvider != null, "celular: configurações");
// Temperatura da CPU na tela (3.31): Tctl por padrão, soquete/CCD1 e ajuste só na tela; a segurança segue no Tctl.
Check(set.CpuShown == "tctl" && (set.CpuOffset ?? 0) == 0, "cpu na tela: padrão é o Tctl, sem ajuste");
var cpuRaw = await phone.GetAsync<JsonElement>("/api/settings");
var cpuOpts = cpuRaw.GetProperty("cpuOptions").EnumerateArray().ToDictionary(o => o.GetProperty("id").GetString()!, o => o.GetProperty("value"));
Check(cpuOpts.ContainsKey("tctl") && cpuOpts["tctl"].ValueKind == JsonValueKind.Number, "cpu na tela: leitura de cada opção");
var cpuBase = (await phone.GetAsync<StatusDto>("/api/status")).Temps.First(t => t.Id == "virtual:cpu").Value ?? 0;
var cpuSt0 = await phone.GetAsync<StatusDto>("/api/status");
Check(cpuSt0.CpuShown != null && cpuSt0.CpuShown.Value != null, "cpu na tela: status traz cpuShown");
var cpuOff = await phone.PostAsync<JsonElement>("/api/settings", new { cpuOffset = -11 });
Check(cpuOff.GetProperty("cpuOffset").GetDouble() == -11, "cpu na tela: ajuste gravado");
await Task.Delay(2500);
var cpuStN = await phone.GetAsync<StatusDto>("/api/status");
var cpuNew = cpuStN.CpuShown!;
var cpuRawN = cpuStN.Temps.First(t => t.Id == "virtual:cpu");
Check(cpuNew.Value is float cv && cv < cpuBase - 5 && cpuNew.Label.Contains("−11"), $"cpu na tela: o ajuste vale na tela ({cpuBase:0} → {cpuNew.Value:0})");
Check(cpuRawN.Value is float rv && Math.Abs(rv - cpuBase) < 12 && !cpuRawN.Label.Contains("−"), "cpu na tela: virtual:cpu segue o Tctl puro (alertas do celular)");
Check(cpuRaw.GetProperty("cpuOptions").EnumerateArray().Count() == 3, "cpu na tela: cpuOptions com as 3 opções");
try { await phone.PostAsync<JsonElement>("/api/settings", new { cpuShown = "auto" }); Check(false, "cpu na tela: opção inválida deveria dar 400"); }
catch (Exception e) { Check(e.Message.Contains("cpuShown"), "cpu na tela: opção inválida dá 400"); }
await phone.PostAsync<JsonElement>("/api/settings", new { cpuOffset = 0, cpuShown = "socket" });
var cpuSock = await phone.GetAsync<JsonElement>("/api/settings");
Check(cpuSock.GetProperty("cpuShown").GetString() == "socket" && cpuSock.GetProperty("cpuOffset").GetDouble() == 0, "cpu na tela: soquete escolhido");
await phone.PostAsync<JsonElement>("/api/settings", new { cpuShown = "tctl" });
var ai = await phone.GetAsync<AiStateDto>("/api/ai");
Check(ai.Configured == false && ai.Missing != null, "celular: assistente (sem chave)");
var ses = await phone.GetAsync<SessionsDto>("/api/sessions");
Check(ses.Sessions != null, $"celular: sessões ({ses.Sessions.Count})");
var profs = await phone.GetAsync<ProfilesDto>("/api/profiles");
Check(profs.Active == "Equilibrado" && profs.Profiles.Count >= 3, "celular: lista de perfis");
var power = await phone.GetAsync<PowerDto>("/api/power");
Check(power.Os != null && power.Os.Length > 0 && power.UptimeSec > 0, $"celular: ligar/desligar ({power.Os})");
var states = await phone.GetAsync<EnergyStatesDto>("/api/energy/states");
Check(states.States.Any(x => x.Uf == "MG"), "celular: tarifas por estado");

// ---------- Aparelhos pareados, perfil por jogo e registro de comandos (3.25) ----------
var devs = await phone.GetAsync<JsonElement>("/api/devices");
var meDev = devs.GetProperty("devices").EnumerateArray().FirstOrDefault(d => d.GetProperty("you").GetBoolean());
Check(meDev.ValueKind == JsonValueKind.Object && meDev.GetProperty("name").GetString() == "Galaxy S25 Ultra" && meDev.GetProperty("lastSeen").GetString() != null,
    "aparelhos: lista com o próprio celular marcado e último acesso");
var li2 = await ui.PostAsync<JsonElement>("/api/local/pair/new");
string code2 = li2.GetProperty("remote").GetProperty("code").GetString()!;
var pr2 = await anon.PairAsync(code2, "Tablet da casa");
var tablet = new ApiClient("127.0.0.1", port, pr2.Token);
await tablet.GetStatusAsync();
bool avisou = false;
for (int i = 0; i < 20 && !avisou; i++)
{
    await Task.Delay(250);
    avisou = (await phone.GetStatusAsync()).Notices?.Any(n => n.Title == "Novo celular pareado" && n.Text.Contains("Tablet da casa")) == true;
}
Check(avisou, "aparelhos: aviso de pareamento novo no status");
var devs2 = await ui.GetAsync<JsonElement>("/api/devices");
var tabId = devs2.GetProperty("devices").EnumerateArray().First(d => d.GetProperty("name").GetString() == "Tablet da casa").GetProperty("id").GetString()!;
Check(devs2.GetProperty("devices").GetArrayLength() == 2, "aparelhos: dois pareados");
var devs3 = await phone.DeleteAsync<JsonElement>("/api/devices/" + tabId);
Check(devs3.GetProperty("devices").GetArrayLength() == 1, "aparelhos: desconectar só um");
try { await tablet.GetStatusAsync(); Check(false, "aparelho desconectado deveria dar 401"); }
catch (ApiException e) { Check(e.Unauthorized, "aparelhos: o desconectado perde o acesso (401)"); }
Check((await phone.GetStatusAsync()).Name.Length > 0, "aparelhos: o outro continua conectado");
try { await phone.DeleteAsync<JsonElement>("/api/devices/naoexiste"); Check(false, "id que não existe"); }
catch (ApiException e) { Check(e.Status == HttpStatusCode.NotFound, "aparelhos: id que não existe -> 404"); }
var li3 = await ui.GetAsync<JsonElement>("/api/local/info");
Check(li3.GetProperty("remote").GetProperty("devices").EnumerateArray().All(d => d.TryGetProperty("id", out _) && d.TryGetProperty("seen", out _)), "aparelhos: janela recebe id e último acesso");

// Perfil por jogo
var pg = await phone.PostAsync<JsonElement>("/api/profiles/auto", new { enabled = true, games = new[] { new { exe = "eldenring.exe", name = "Elden Ring", profile = "desempenho" } } });
var games = pg.GetProperty("auto").GetProperty("games");
Check(games.GetArrayLength() == 1 && games[0].GetProperty("exe").GetString() == "eldenring" && games[0].GetProperty("profile").GetString() == "Desempenho",
    "perfil por jogo: grava (tira .exe, acerta maiúsculas)");
try { await phone.PostAsync<JsonElement>("/api/profiles/auto", new { games = new[] { new { exe = "x", profile = "Nao Existe" } } }); Check(false, "perfil inexistente"); }
catch (ApiException e) { Check(e.Status == HttpStatusCode.BadRequest, "perfil por jogo: perfil que não existe -> 400"); }
Check(pg.GetProperty("auto").TryGetProperty("seen", out var seen) && seen.ValueKind == JsonValueKind.Array, "perfil por jogo: lista dos jogos vistos");
var pg2 = await phone.PostAsync<JsonElement>("/api/profiles/auto", new { enabled = false, games = Array.Empty<object>() });
Check(pg2.GetProperty("auto").GetProperty("games").GetArrayLength() == 0, "perfil por jogo: limpar a lista");

// Registro: cancelar o desligamento vira evento com o nome do aparelho
await phone.PostAsync<JsonElement>("/api/power", new { action = "cancel" });
JsonElement rev = default;
for (int i = 0; i < 20 && rev.ValueKind != JsonValueKind.Object; i++)
{
    await Task.Delay(200);
    var l = await ui.GetAsync<JsonElement>("/api/timeline?days=1");
    rev = l.GetProperty("events").EnumerateArray().FirstOrDefault(e => e.GetProperty("kind").GetString() == "remote" && e.GetProperty("title").GetString() == "Desligamento cancelado");
}
Check(rev.ValueKind == JsonValueKind.Object && (rev.GetProperty("detail").GetString() ?? "").Contains("Galaxy S25 Ultra"), "registro: comando do celular na linha do tempo com o nome do aparelho");
var tlAll = await ui.GetAsync<JsonElement>("/api/timeline?days=1");
Check(tlAll.GetProperty("events").EnumerateArray().Any(e => e.GetProperty("title").GetString() == "Novo aparelho pareado: Tablet da casa")
      && tlAll.GetProperty("events").EnumerateArray().Any(e => e.GetProperty("title").GetString() == "Aparelho desconectado: Tablet da casa"),
    "registro: pareamento e desconexão na linha do tempo");

// ---------- Reiniciar no outro sistema: leitura do bcdedit do Windows (inglês e português) ----------
const string bcdEn = "Firmware Boot Manager\r\n---------------------\r\nidentifier              {fwbootmgr}\r\ndisplayorder            {bootmgr}\r\n                        {11111111-2222-3333-4444-555555555555}\r\ntimeout                 0\r\n\r\nWindows Boot Manager\r\n--------------------\r\nidentifier              {bootmgr}\r\ndescription             Windows Boot Manager\r\n\r\nFirmware Application (101fffff)\r\n-------------------------------\r\nidentifier              {11111111-2222-3333-4444-555555555555}\r\ndevice                  partition=\\Device\\HarddiskVolume1\r\ndescription             debian\r\n\r\nFirmware Application (101fffff)\r\n-------------------------------\r\nidentifier              {aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee}\r\ndescription             UEFI: PXE IPv4\r\n";
var bcdPt = bcdEn.Replace("identifier ", "identificador").Replace("description", "descrição   ").Replace("Firmware Application", "Aplicativo de firmware");
foreach (var (nome, txt) in new[] { ("inglês", bcdEn), ("português", bcdPt) })
{
    var ents = ControleVentoinhas.BootSwitch.ParseBcd(txt);
    Check(ents.Count == 2 && ents[0].Name == "debian" && ents[0].Id == "{11111111-2222-3333-4444-555555555555}", $"boot: bcdedit em {nome} (só entradas com GUID)");
    var stw = ControleVentoinhas.BootSwitch.Build("windows", ents, null, "on", null);
    Check(stw.Available && stw.Entry!.Name == "debian" && stw.TargetLabel == "Debian" && stw.BitLocker == "on", $"boot: Windows acha o Debian sozinho ({nome})");
}
var dois = ControleVentoinhas.BootSwitch.Build("windows", new() { new("{11111111-2222-3333-4444-555555555555}", "Debian 13"), new("{22222222-2222-3333-4444-555555555555}", "Debian GNU/Linux") }, null, null, null);
Check(!dois.Available && dois.Reason!.Contains("mais de uma"), "boot: duas entradas Debian no Windows -> pede a escolha");
Check(dois.Reason!.Contains("\"Debian 13\"") && dois.Reason.Contains("Debian GNU/Linux"), "boot: o aviso mostra os nomes das entradas parecidas");
var desempate = ControleVentoinhas.BootSwitch.Build("windows", new() { new("{11111111-2222-3333-4444-555555555555}", "debian"), new("{22222222-2222-3333-4444-555555555555}", "UEFI: Debian GNU/Linux sda") }, null, null, null);
Check(desempate.Available && desempate.Entry!.Id.StartsWith("{1111"), "boot: desempata pela entrada de nome exatamente igual a debian");
var doisIguais = ControleVentoinhas.BootSwitch.Build("windows", new() { new("{11111111-2222-3333-4444-555555555555}", "debian"), new("{22222222-2222-3333-4444-555555555555}", "debian") }, null, null, null);
Check(doisIguais.Available && doisIguais.Entry!.Id.StartsWith("{1111"), "boot: duas entradas com o MESMO nome (cópias) -> usa a primeira do firmware");
Check(ControleVentoinhas.BootSwitch.Build("windows", new(), null, null, "erro").Available == false, "boot: sem firmware UEFI -> indisponível com o motivo");
Check(ControleVentoinhas.BootSwitch.ValidId("{11111111-2222-3333-4444-555555555555}") && ControleVentoinhas.BootSwitch.ValidId("0003") && !ControleVentoinhas.BootSwitch.ValidId("0003; rm -rf /") && !ControleVentoinhas.BootSwitch.ValidId("{x}"),
    "boot: só aceita id em GUID ou 4 hex (nada vai solto para a linha de comando)");

// ---------- Reiniciar no outro sistema (3.26): só com o efibootmgr falso (CENTRALDOPC_EFI_STATE) ----------
var efi = Environment.GetEnvironmentVariable("CENTRALDOPC_EFI_STATE");
if (efi != null)
{
    await phone.PostAsync<JsonElement>("/api/bootswitch/entry", new { });   // começa no automático (o config do teste pode ter sobrado)
    var stOs = await phone.GetAsync<JsonElement>("/api/status");
    Check(stOs.GetProperty("os").GetString() == "linux", "boot: status informa os = linux");
    var bs = await phone.GetAsync<JsonElement>("/api/bootswitch");
    Check(bs.GetProperty("available").GetBoolean() && bs.GetProperty("target").GetString() == "windows"
          && bs.GetProperty("entry").GetProperty("id").GetString() == "0001" && bs.GetProperty("entry").GetProperty("auto").GetBoolean()
          && bs.GetProperty("entries").GetArrayLength() == 3, "boot: acha o Windows Boot Manager (0001) sozinho");
    try { await phone.PostAsync<JsonElement>("/api/bootswitch", new { }); Check(false, "sem confirm"); }
    catch (ApiException e) { Check(e.Status == HttpStatusCode.BadRequest, "boot: sem confirm -> 400"); }
    // Pedido: entra no aviso de 30 s com o alvo, vai para a linha do tempo e cancelar não deixa o BootNext armado
    File.Delete(Path.Combine(efi, "bootnext"));
    var pw = await phone.PostAsync<JsonElement>("/api/bootswitch", new { confirm = true });
    var pend = pw.GetProperty("pending");
    Check(pend.GetProperty("action").GetString() == "restart" && pend.GetProperty("target").GetString() == "windows" && pend.GetProperty("targetLabel").GetString() == "Windows",
        "boot: pedido vira aviso de reinício com alvo windows");
    try { await phone.PostAsync<JsonElement>("/api/bootswitch", new { confirm = true }); Check(false, "segundo pedido"); }
    catch (ApiException e) { Check(e.Status == HttpStatusCode.Conflict, "boot: segundo pedido com aviso contando -> 409"); }
    await phone.PostAsync<PowerDto>("/api/power", new { action = "cancel" });
    Check(!File.Exists(Path.Combine(efi, "bootnext")) && (await phone.GetAsync<JsonElement>("/api/power")).GetProperty("pending").ValueKind == JsonValueKind.Null,
        "boot: cancelar o aviso não arma o BootNext");
    JsonElement bev = default;
    for (int i = 0; i < 20 && bev.ValueKind != JsonValueKind.Object; i++)
    {
        await Task.Delay(200);
        var l = await ui.GetAsync<JsonElement>("/api/timeline?days=1");
        bev = l.GetProperty("events").EnumerateArray().FirstOrDefault(e => e.GetProperty("kind").GetString() == "remote" && e.GetProperty("title").GetString() == "Pedido para reiniciar no Windows");
    }
    Check(bev.ValueKind == JsonValueKind.Object && bev.GetProperty("level").GetInt32() == 2 && (bev.GetProperty("detail").GetString() ?? "").Contains("Galaxy S25 Ultra"),
        "boot: pedido na linha do tempo (nível 2) com o nome do aparelho");
    // Escolha na mão
    var ch = await phone.PostAsync<JsonElement>("/api/bootswitch/entry", new { id = "0000" });
    Check(ch.GetProperty("entry").GetProperty("id").GetString() == "0000" && !ch.GetProperty("entry").GetProperty("auto").GetBoolean(), "boot: escolher a entrada na mão");
    try { await phone.PostAsync<JsonElement>("/api/bootswitch/entry", new { id = "ZZZZ" }); Check(false, "entrada que não existe"); }
    catch (ApiException e) { Check(e.Status == HttpStatusCode.NotFound, "boot: entrada que não existe -> 404"); }
    var back = await phone.PostAsync<JsonElement>("/api/bootswitch/entry", new { id = (string?)null });
    Check(back.GetProperty("entry").GetProperty("id").GetString() == "0001", "boot: voltar para automático");
    // Duas entradas de Windows: não adivinha
    File.WriteAllText(Path.Combine(efi, "dupla"), "");
    var amb = await phone.GetAsync<JsonElement>("/api/bootswitch");
    Check(!amb.GetProperty("available").GetBoolean() && (amb.GetProperty("reason").GetString() ?? "").Contains("mais de uma"), "boot: duas entradas parecidas -> pede a escolha");
    try { await phone.PostAsync<JsonElement>("/api/bootswitch", new { confirm = true }); Check(false, "entrada ambígua"); }
    catch (ApiException e) { Check(e.Status == HttpStatusCode.Conflict, "boot: pedido com entrada ambígua -> 409"); }
    File.Delete(Path.Combine(efi, "dupla"));
    // Até o fim (aviso curto pelo CENTRALDOPC_COUNTDOWN): arma o BootNext 0001 e reinicia (reinício falso anotado em "reboot")
    string rb = Path.Combine(efi, "reboot");
    File.Delete(rb);
    await phone.PostAsync<JsonElement>("/api/bootswitch", new { confirm = true });
    bool fim = false;
    for (int i = 0; i < 40 && !fim; i++) { await Task.Delay(250); fim = File.Exists(rb); }
    Check(fim && File.ReadAllText(Path.Combine(efi, "bootnext")).Trim() == "0001", "boot: no fim do aviso arma o BootNext 0001 e reinicia");
    File.Delete(Path.Combine(efi, "bootnext"));

    // ---- 3.27: sem o aviso de 30 s (skipTimer) ----
    var pwSkip0 = await phone.GetAsync<JsonElement>("/api/power");
    Check(pwSkip0.GetProperty("schedule").GetProperty("skipTimer").GetBoolean() == false, "energia: skipTimer vem desligado");
    var pwSkip1 = await phone.PostAsync<JsonElement>("/api/power/schedule", new { skipTimer = true });
    Check(pwSkip1.GetProperty("schedule").GetProperty("skipTimer").GetBoolean(), "energia: skipTimer ligado aparece no schedule");
    // Cancelar nos 2 s do pedido imediato ainda cancela e não arma o BootNext
    File.Delete(rb);
    await phone.PostAsync<JsonElement>("/api/bootswitch", new { confirm = true });
    var pendSk = await phone.GetAsync<JsonElement>("/api/power");
    Check(pendSk.GetProperty("pending").ValueKind == JsonValueKind.Object && pendSk.GetProperty("pending").GetProperty("secondsLeft").GetInt32() <= 2, "energia: skipTimer -> o pedido sai em até 2 s (não 30)");
    await phone.PostAsync<JsonElement>("/api/power", new { action = "cancel" });
    await Task.Delay(3500);
    Check(!File.Exists(rb) && !File.Exists(Path.Combine(efi, "bootnext")), "energia: cancelar dentro dos 2 s impede o reinício e não arma o BootNext");
    // Sem cancelar: executa em poucos segundos, bem antes do aviso de 6 s do teste
    await phone.PostAsync<JsonElement>("/api/bootswitch", new { confirm = true });
    var t0 = DateTime.UtcNow;
    bool imediato = false;
    for (int i = 0; i < 24 && !imediato; i++) { await Task.Delay(250); imediato = File.Exists(rb); }
    Check(imediato && (DateTime.UtcNow - t0).TotalSeconds < 5.5, "energia: skipTimer -> reinicia no outro sistema em ~2 s, sem esperar o aviso");
    File.Delete(Path.Combine(efi, "bootnext")); File.Delete(rb);
    await phone.PostAsync<JsonElement>("/api/power/schedule", new { skipTimer = false });
    // Com ele desligado, volta o aviso de 30 s (no teste, o aviso é de CENTRALDOPC_COUNTDOWN)
    await phone.PostAsync<JsonElement>("/api/bootswitch", new { confirm = true });
    await Task.Delay(3200);
    Check(!File.Exists(rb), "energia: skipTimer desligado -> continua esperando o aviso");
    await phone.PostAsync<JsonElement>("/api/power", new { action = "cancel" });
    File.Delete(Path.Combine(efi, "bootnext"));
}

// ---------- Diagnóstico do Tailscale (3.27) ----------
{
    string ts = Environment.GetEnvironmentVariable("CENTRALDOPC_TS_STATE") ?? "";
    // Função pura, com os textos que o `tailscale status --json` devolve
    string okJson = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "../../../../tailscale-ok.json"));
    var rOk = ControleVentoinhas.TailscaleDiag.Parse(0, okJson, "");
    Check(rOk is { Ok: true, DaemonRunning: true, Authenticated: true, Ip: "100.101.102.103", Ipv6: "fd7a:115c:a1e0::1", HostName: "fernandes", PeersOnline: 2, PeersTotal: 3 }
          && rOk.DnsName == "fernandes.tail1234.ts.net" && rOk.Version == "1.78.1" && rOk.Summary.Contains("100.101.102.103"), "tailscale: Running com IP, nome e aparelhos online");
    var rLogin = ControleVentoinhas.TailscaleDiag.Parse(0, "{\"BackendState\":\"NeedsLogin\",\"HaveNodeKey\":false,\"AuthURL\":\"https://login.tailscale.com/a/x\"}", "");
    Check(rLogin is { Level: 2, Authenticated: false, DaemonRunning: true, State: "NeedsLogin" } && rLogin.AuthUrl != null && rLogin.Summary.Contains("login"), "tailscale: sem login (com o endereço para entrar)");
    var rStop = ControleVentoinhas.TailscaleDiag.Parse(0, "{\"BackendState\":\"Stopped\",\"HaveNodeKey\":true}", "");
    Check(rStop is { Level: 2, Authenticated: true, State: "Stopped" }, "tailscale: desligado mas com a chave guardada");
    var rDaemon = ControleVentoinhas.TailscaleDiag.Parse(1, "", "failed to connect to local tailscaled; it doesn't appear to be running");
    Check(rDaemon is { Installed: true, DaemonRunning: false, Level: 2, State: "DaemonStopped" } && rDaemon.Summary.Contains("tailscaled"), "tailscale: serviço parado (tailscaled)");
    var rNone = ControleVentoinhas.TailscaleDiag.Parse(-2, "", "");
    Check(rNone is { Installed: false, Level: 2 } && rNone.Summary.Contains("não está instalado"), "tailscale: não instalado");
    var rBad = ControleVentoinhas.TailscaleDiag.Parse(0, "isto não é json", "");
    Check(rBad.Level == 1 && !rBad.Ok, "tailscale: resposta que não entendo vira aviso, nunca exceção");
    Check(ControleVentoinhas.TailscaleDiag.Parse(0, okJson.Replace("\"Health\":[]", "\"Health\":[\"DERP fora do ar\"]"), "") is { Level: 1 } rh && rh.Summary.Contains("DERP"), "tailscale: Running com aviso de saúde vira atenção");

    if (ts.Length > 0)
    {
        async Task<JsonElement> Ts(string caso)
        {
            File.WriteAllText(Path.Combine(ts, "caso"), caso);
            return await phone.GetAsync<JsonElement>("/api/tailscale?fresh=1");
        }
        var a1 = await Ts("ok");
        Check(a1.GetProperty("ok").GetBoolean() && a1.GetProperty("ip").GetString() == "100.101.102.103" && a1.GetProperty("authenticated").GetBoolean()
              && a1.GetProperty("daemonRunning").GetBoolean() && a1.GetProperty("os").GetString() == "Linux", "tailscale: GET /api/tailscale com o Tailscale ligado");
        var a2 = await Ts("daemon");
        Check(!a2.GetProperty("daemonRunning").GetBoolean() && a2.GetProperty("level").GetInt32() == 2 && a2.GetProperty("reachable").GetBoolean() == false, "tailscale: GET /api/tailscale com o serviço parado");
        var a3 = await Ts("login");
        Check(!a3.GetProperty("authenticated").GetBoolean() && a3.GetProperty("authUrl").GetString()!.StartsWith("https://login.tailscale.com"), "tailscale: GET /api/tailscale sem login traz o endereço de entrada");
        File.WriteAllText(Path.Combine(ts, "caso"), "ok");
    }
}

// ---------- Monitor por DDC/CI (3.30) ----------
{
    var MM = typeof(ControleVentoinhas.MonitorModel);
    // Leitores de texto (funções puras), com saídas de exemplo do ddcutil, do Windows e da EDID
    string detect = "Display 1\n   I2C bus:  /dev/i2c-5\n   DRM connector:  card1-DP-1\n   EDID synopsis:\n      Mfg id:  GSM - Goldstar Company Ltd\n      Model:  LG ULTRAGEAR\n      Product code:  23456  (0x5ba0)\n      Serial number:  ABC123\n   VCP version:  2.1\n\n"
        + "Invalid display\n   I2C bus:  /dev/i2c-7\n   EDID synopsis:\n      Mfg id:  AOC - Philips\n      Model:  Q27G2\n   DDC communication failed\n\nPhantom display\n   Fantasma\n";
    var (dGood, dBad) = ControleVentoinhas.MonitorModel.ParseDdcutilDetect(detect);
    Check(dGood.Count == 1 && dGood[0] is { Key: "5", Mfg: "GSM", Model: "LG ULTRAGEAR", ProductCode: 23456, Serial: "ABC123", Connector: "DP-1", Primary: true } && dBad.SequenceEqual(new[] { "AOC Q27G2" }),
          "monitor: ddcutil detect separa os monitores que respondem dos que não");
    Check(ControleVentoinhas.MonitorModel.ParseDdcutilDetect("No displays found.\n") is ({ Count: 0 }, { Count: 0 }), "monitor: detect sem monitores");
    var g1 = ControleVentoinhas.MonitorModel.ParseDdcutilGetvcp("VCP code 0x10 (Brightness                    ): current value =    50, max value =   100\nVCP code 0x12 (Contrast ): Unsupported feature code\nVCP code 0x60 (Input Source                  ): HDMI-1 (sl=0x11)\nVCP code 0xd6 (Power mode                    ): DPM: On,  DPMS: Off (sl=0x01)\n");
    Check(g1.Count == 3 && g1[0x10] == new ControleVentoinhas.VcpReading(50, 100) && g1[0x60].Current == 0x11 && g1[0xD6].Current == 1 && !g1.ContainsKey(0x12), "monitor: getvcp normal (recurso sem suporte não aparece)");
    var g2 = ControleVentoinhas.MonitorModel.ParseDdcutilGetvcp("VCP 10 C 70 100\nVCP 60 SNC x0f\nVCP 12 ERR\n");
    Check(g2.Count == 2 && g2[0x10] == new ControleVentoinhas.VcpReading(70, 100) && g2[0x60].Current == 0x0F, "monitor: getvcp curto (-t)");
    var cp = ControleVentoinhas.MonitorModel.ParseDdcutilCapabilities("Model: X\nVCP Features:\n   Feature: 10 (Brightness)\n   Feature: 60 (Input Source)\n      Values:\n         0f: DisplayPort-1\n         11: HDMI-1\n   Feature: D6 (Power mode)\n      Values:\n         01: DPM: On,  DPMS: Off\n");
    Check(cp[0x10].Count == 0 && cp[0x60].SequenceEqual(new[] { 0x0F, 0x11 }) && cp[0xD6].SequenceEqual(new[] { 1 }), "monitor: capabilities do ddcutil (entradas aceitas)");
    var mc = ControleVentoinhas.MonitorModel.ParseMccsCapabilities("(prot(monitor)type(LCD)model(X)cmds(01 02 03 07 0C F3)vcp(02 04 10 12 14(01 05 08 0B) 60(01 03 11 0F) 62 D6(01 04) E0(01(00 01) 02) DF)mccs_ver(2.2)asset_eep(40))");
    Check(mc[0x10].Count == 0 && mc[0x14].SequenceEqual(new[] { 1, 5, 8, 0x0B }) && mc[0x60].SequenceEqual(new[] { 1, 3, 0x11, 0x0F }) && mc[0xD6].SequenceEqual(new[] { 1, 4 }) && mc[0xE0].SequenceEqual(new[] { 1, 2 }) && mc.ContainsKey(0xDF) && !mc.ContainsKey(0x0C),
          "monitor: texto de capacidades do Windows (MCCS), com grupos dentro de grupos");
    Check(ControleVentoinhas.MonitorModel.ParseMccsCapabilities(null).Count == 0 && ControleVentoinhas.MonitorModel.ParseMccsCapabilities("lixo ((( vcp(10 60(01").Count >= 0, "monitor: texto estragado não lança");
    var edid = new byte[128];
    new byte[] { 0, 255, 255, 255, 255, 255, 255, 0, 0x1E, 0x6D, 0xA0, 0x5B }.CopyTo(edid, 0);
    void Desc(int off, byte tag, string text) { edid[off + 3] = tag; var t = System.Text.Encoding.ASCII.GetBytes(text + "\n"); t.CopyTo(edid, off + 5); for (int i = off + 5 + t.Length; i < off + 18; i++) edid[i] = 0x20; }
    Desc(54, 0xFC, "LG ULTRAGEAR"); Desc(72, 0xFF, "ABC123");
    Check(ControleVentoinhas.MonitorModel.ParseEdid(edid) is { Mfg: "GSM", ProductCode: 0x5BA0, Name: "LG ULTRAGEAR", Serial: "ABC123" } && ControleVentoinhas.MonitorModel.ParseEdid(new byte[128]) == null && ControleVentoinhas.MonitorModel.ParseEdid(null) == null, "monitor: EDID (fabricante, modelo, série)");
    Check(ControleVentoinhas.MonitorModel.ToPercent(60, 100) == 60 && ControleVentoinhas.MonitorModel.ToPercent(1, 3) == 33 && ControleVentoinhas.MonitorModel.ToPercent(5, 0) == 0
          && ControleVentoinhas.MonitorModel.FromPercent(50, 255) == 128 && ControleVentoinhas.MonitorModel.FromPercent(100, 40) == 40 && ControleVentoinhas.MonitorModel.FromPercent(0, 40) == 0, "monitor: porcentagem de e para o valor do monitor");
    Check(ControleVentoinhas.MonitorModel.InputFromName("HDMI-1") == 0x11 && ControleVentoinhas.MonitorModel.InputFromName("dp 1") == 0x0F && ControleVentoinhas.MonitorModel.InputFromName("DisplayPort-2") == 0x10 && ControleVentoinhas.MonitorModel.InputFromName("0x1b") == 0x1B
          && ControleVentoinhas.MonitorModel.InputFromName("nada") == null && ControleVentoinhas.MonitorModel.InputName(0x1B) == "Entrada 0x1B" && ControleVentoinhas.MonitorModel.PowerName(4) == "off", "monitor: nomes das entradas");
    var used = new HashSet<string>();
    var rm = new ControleVentoinhas.RawMonitor("5", "GSM", "LG", 1, null, null, true);
    string id1 = ControleVentoinhas.MonitorModel.MakeId(rm, used), id2 = ControleVentoinhas.MonitorModel.MakeId(rm, used);
    Check(id1.Length == 8 && id2 == id1 + "-2" && ControleVentoinhas.MonitorModel.MakeId(rm with { Key = "9" }, new HashSet<string>()) == id1, "monitor: id estável (não depende do barramento) e dois iguais ganham -2");

    string ddc = Environment.GetEnvironmentVariable("CENTRALDOPC_DDC_STATE") ?? "";
    if (ddc.Length > 0)
    {
        Directory.CreateDirectory(ddc);
        File.Delete(Path.Combine(ddc, "caso"));
        File.Delete(Path.Combine(ddc, "chamadas"));
        foreach (var f in Directory.GetFiles(ddc, "b*")) File.Delete(f);
        async Task<int> Cod(Func<Task> f) { try { await f(); return 200; } catch (ApiException e) { return (int)e.Status; } }
        async Task<string> Msg(Func<Task> f) { try { await f(); return ""; } catch (ApiException e) { return e.Message; } }
        var mons = await phone.GetAsync<JsonElement>("/api/monitors?fresh=1");
        var lm = mons.GetProperty("monitors");
        string lgId = lm[0].GetProperty("id").GetString()!, dellId = lm[1].GetProperty("id").GetString()!;
        var lg = lm[0]; var dell = lm[1];
        Check(mons.GetProperty("supported").GetBoolean() && mons.GetProperty("backend").GetString() == "ddcutil" && lm.GetArrayLength() == 2 && !mons.GetProperty("screenOffSupported").GetBoolean(), "monitor: GET /api/monitors acha os dois monitores");
        Check(lg.GetProperty("name").GetString() == "LG ULTRAGEAR" && lg.GetProperty("primary").GetBoolean() && lg.GetProperty("ok").GetBoolean() && lg.GetProperty("connector").GetString() == "DP-1"
              && lg.GetProperty("brightness").GetProperty("value").GetInt32() == 60 && lg.GetProperty("contrast").GetProperty("value").GetInt32() == 50 && lg.GetProperty("volume").GetProperty("value").GetInt32() == 30
              && lg.GetProperty("power").GetProperty("state").GetString() == "on", "monitor: o LG traz brilho, contraste, volume e energia");
        var lgIn = lg.GetProperty("input");
        Check(lgIn.GetProperty("value").GetInt32() == 15 && lgIn.GetProperty("name").GetString() == "DisplayPort-1" && lgIn.GetProperty("optionsKnown").GetBoolean()
              && lgIn.GetProperty("options").EnumerateArray().Select(o => o.GetProperty("name").GetString()).SequenceEqual(new[] { "DisplayPort-1", "HDMI-1" }), "monitor: entrada atual e as entradas que o monitor aceita");
        Check(dell.GetProperty("brightness").GetProperty("value").GetInt32() == 40 && dell.GetProperty("contrast").ValueKind == JsonValueKind.Null && dell.GetProperty("input").ValueKind == JsonValueKind.Null && !dell.GetProperty("primary").GetBoolean(), "monitor: o Dell só tem brilho (o resto vem null)");

        var b1 = await phone.PostAsync<JsonElement>("/api/monitors/" + lgId, new { brightness = 80, contrast = 35 });
        Check(b1.GetProperty("brightness").GetProperty("value").GetInt32() == 80 && b1.GetProperty("contrast").GetProperty("value").GetInt32() == 35 && File.ReadAllText(Path.Combine(ddc, "chamadas")).Contains("--bus 5 setvcp 10 80 --noverify"), "monitor: POST muda brilho e contraste");
        Check(await Cod(() => phone.PostAsync<JsonElement>("/api/monitors/" + lgId, new { brightness = 101 })) == 400 && await Cod(() => phone.PostAsync<JsonElement>("/api/monitors/" + lgId, new { brightness = -1 })) == 400
              && await Cod(() => phone.PostAsync<JsonElement>("/api/monitors/" + lgId, new { })) == 400 && await Cod(() => phone.PostAsync<JsonElement>("/api/monitors/" + lgId, new { power = "dormir" })) == 400, "monitor: valor fora da faixa, pedido vazio e energia inválida -> 400");
        Check(await Cod(() => phone.PostAsync<JsonElement>("/api/monitors/" + dellId, new { contrast = 30 })) == 409 && await Cod(() => phone.PostAsync<JsonElement>("/api/monitors/nao-existe", new { brightness = 10 })) == 404, "monitor: recurso que o monitor não tem -> 409; monitor que não existe -> 404");
        // Nada muda se um dos pedidos falha (valida tudo antes)
        int Escritas() => File.ReadAllLines(Path.Combine(ddc, "chamadas")).Count(l => l.Contains("setvcp"));
        int antes = Escritas();
        await Cod(() => phone.PostAsync<JsonElement>("/api/monitors/" + dellId, new { brightness = 20, contrast = 30 }));
        Check(Escritas() == antes, "monitor: um pedido inválido no meio não muda nada");
        var d1 = await phone.PostAsync<JsonElement>("/api/monitors/" + dellId, new { brightness = 55 });
        Check(d1.GetProperty("brightness").GetProperty("value").GetInt32() == 55, "monitor: POST no segundo monitor");

        // Modo de imagem (0xDC) e ajustes do fabricante (0xE0..0xFF)
        var lgMode = lg.GetProperty("mode");
        Check(lgMode.GetProperty("value").GetInt32() == 5 && lgMode.GetProperty("name").GetString() == "Jogos" && lgMode.GetProperty("optionsKnown").GetBoolean()
              && lgMode.GetProperty("options").EnumerateArray().Select(o => o.GetProperty("value").GetInt32()).SequenceEqual(new[] { 0, 3, 5 })
              && lg.GetProperty("extras").GetArrayLength() == 1 && lg.GetProperty("extras")[0].GetProperty("code").GetString() == "E2" && lg.GetProperty("extras")[0].GetProperty("max").GetInt32() == 3
              && dell.GetProperty("mode").ValueKind == JsonValueKind.Null && dell.GetProperty("extras").GetArrayLength() == 0, "monitor: modo de imagem e ajustes do fabricante na lista");
        var m1 = await phone.PostAsync<JsonElement>("/api/monitors/" + lgId, new { mode = 3 });
        Check(m1.GetProperty("mode").GetProperty("value").GetInt32() == 3 && m1.GetProperty("mode").GetProperty("name").GetString() == "Filme" && File.ReadAllText(Path.Combine(ddc, "chamadas")).Contains("setvcp dc 3"), "monitor: troca o modo de imagem");
        Check(await Cod(() => phone.PostAsync<JsonElement>("/api/monitors/" + lgId, new { mode = 4 })) == 409
              && await Cod(() => phone.PostAsync<JsonElement>("/api/monitors/" + lgId, new { mode = "cinema" })) == 400
              && await Cod(() => phone.PostAsync<JsonElement>("/api/monitors/" + dellId, new { mode = 3 })) == 409, "monitor: modo que o monitor não listou, modo inválido e monitor sem modo");
        Check(await Cod(() => phone.PostAsync<JsonElement>("/api/monitors/" + lgId, new { extras = new { E2 = 2 } })) == 400
              && await Cod(() => phone.PostAsync<JsonElement>("/api/monitors/" + lgId, new { extras = new { E2 = 9 }, confirm = true })) == 400
              && await Cod(() => phone.PostAsync<JsonElement>("/api/monitors/" + lgId, new { extras = new { E3 = 1 }, confirm = true })) == 409
              && await Cod(() => phone.PostAsync<JsonElement>("/api/monitors/" + lgId, new { extras = new { C0 = 1 }, confirm = true })) == 400, "monitor: ajuste do fabricante pede confirm e valida o valor");
        var x1 = await phone.PostAsync<JsonElement>("/api/monitors/" + lgId, new { extras = new { E2 = 2 }, confirm = true });
        Check(x1.GetProperty("extras")[0].GetProperty("value").GetInt32() == 2, "monitor: muda um ajuste do fabricante");
        var l1 = await phone.PostAsync<JsonElement>("/api/monitors/" + lgId, new { labels = new Dictionary<string, string> { ["E2"] = "Tempo de resposta", ["DC:03"] = "Cinema" } });
        Check(l1.GetProperty("extras")[0].GetProperty("label").GetString() == "Tempo de resposta" && l1.GetProperty("mode").GetProperty("name").GetString() == "Cinema"
              && l1.GetProperty("mode").GetProperty("options").EnumerateArray().Select(o => o.GetProperty("name").GetString()).SequenceEqual(new[] { "Padrão", "Cinema", "Jogos" }), "monitor: nomes dados pela pessoa aos modos e ajustes");
        Check(await Cod(() => phone.PostAsync<JsonElement>("/api/monitors/" + lgId, new { labels = new Dictionary<string, string> { ["10"] = "x" } })) == 400, "monitor: nome só para código do fabricante");
        var l2 = await phone.PostAsync<JsonElement>("/api/monitors/" + lgId, new { labels = new Dictionary<string, string> { ["E2"] = "", ["DC:03"] = "" } });
        Check(l2.GetProperty("extras")[0].GetProperty("label").ValueKind == JsonValueKind.Null && l2.GetProperty("mode").GetProperty("name").GetString() == "Filme", "monitor: texto vazio apaga o nome");
        await phone.PostAsync<JsonElement>("/api/monitors/" + lgId, new { mode = 5 });

        // Entrada: pede confirmação, só aceita o que o monitor listou (ou force)
        Check(await Cod(() => phone.PostAsync<JsonElement>("/api/monitors/" + lgId, new { input = "HDMI-1" })) == 400, "monitor: trocar a entrada sem confirm -> 400");
        string msgIn = await Msg(() => phone.PostAsync<JsonElement>("/api/monitors/" + lgId, new { input = "HDMI-2", confirm = true }));
        Check(msgIn.Contains("HDMI-1") && msgIn.Contains("DisplayPort-1"), "monitor: entrada que o monitor não listou -> 409 dizendo as que aceita");
        var i1 = await phone.PostAsync<JsonElement>("/api/monitors/" + lgId, new { input = "HDMI-1", confirm = true });
        Check(i1.GetProperty("input").GetProperty("value").GetInt32() == 0x11 && i1.GetProperty("input").GetProperty("name").GetString() == "HDMI-1" && !i1.GetProperty("settling").GetBoolean(), "monitor: trocou para HDMI-1 e o monitor confirmou");
        var i2 = await phone.PostAsync<JsonElement>("/api/monitors/" + lgId, new { input = 15, confirm = true });
        Check(i2.GetProperty("input").GetProperty("value").GetInt32() == 15, "monitor: volta para a DisplayPort pelo código");
        // Alguém mudou a entrada pelos botões do monitor: pedir a que o PC achava que era a atual ainda manda o comando
        File.WriteAllText(Path.Combine(ddc, "b5.60"), "17");
        var iStale = await phone.PostAsync<JsonElement>("/api/monitors/" + lgId, new { input = 15, confirm = true });
        Check(iStale.GetProperty("input").GetProperty("value").GetInt32() == 15, "monitor: entrada mudada pelos botões do monitor não faz o pedido virar 'nada a fazer'");
        var i3 = await phone.PostAsync<JsonElement>("/api/monitors/" + lgId, new { input = "HDMI-2", confirm = true, force = true });
        Check(i3.GetProperty("input").GetProperty("value").GetInt32() == 0x12, "monitor: force manda uma entrada que o monitor não listou");
        await phone.PostAsync<JsonElement>("/api/monitors/" + lgId, new { input = 15, confirm = true });

        // Energia do monitor: desligar pede confirmação; monitor desligado não responde, mas "on" liga de novo
        Check(await Cod(() => phone.PostAsync<JsonElement>("/api/monitors/" + lgId, new { power = "off" })) == 400, "monitor: desligar sem confirm -> 400");
        var po = await phone.PostAsync<JsonElement>("/api/monitors/" + lgId, new { power = "off", confirm = true });
        Check(po.GetProperty("settling").GetBoolean() && po.GetProperty("power").GetProperty("state").GetString() == "off", "monitor: desligar devolve 'off' e settling (o monitor para de responder)");
        var offList = await phone.GetAsync<JsonElement>("/api/monitors");
        Check(!offList.GetProperty("monitors")[0].GetProperty("ok").GetBoolean() && offList.GetProperty("monitors")[0].GetProperty("error").GetString()!.Length > 0 && offList.GetProperty("monitors")[1].GetProperty("ok").GetBoolean(), "monitor: monitor desligado vira ok=false com o motivo, o outro segue");
        var pon = await phone.PostAsync<JsonElement>("/api/monitors/" + lgId, new { power = "on" });
        Check(pon.GetProperty("ok").GetBoolean() && pon.GetProperty("power").GetProperty("state").GetString() == "on", "monitor: power on volta (sem confirm)");
        var tl2 = await phone.GetAsync<JsonElement>("/api/timeline?days=1");
        Check(tl2.GetRawText().Contains("entrada trocada para HDMI-1") && tl2.GetRawText().Contains("tela desligada pelo DDC/CI"), "monitor: trocar a entrada e desligar a tela vão para a Linha do tempo");

        Check(await Cod(() => phone.PostAsync<JsonElement>("/api/monitors/screen", new { state = "off" })) == 409 && await Cod(() => phone.PostAsync<JsonElement>("/api/monitors/screen", new { state = "talvez" })) == 400, "monitor: apagar só a tela no Linux -> 409 (só no Windows); estado inválido -> 400");

        // Erros de cada ambiente: nunca exceção, sempre um texto
        async Task<JsonElement> Caso(string caso) { File.WriteAllText(Path.Combine(ddc, "caso"), caso); return await phone.GetAsync<JsonElement>("/api/monitors?fresh=1"); }
        var e1 = await Caso("semi2c");
        Check(!e1.GetProperty("supported").GetBoolean() && e1.GetProperty("reason").GetString()!.Contains("i2c-dev") && e1.GetProperty("monitors").GetArrayLength() == 0, "monitor: sem o módulo i2c-dev explica como carregar");
        var e2 = await Caso("vazio");
        Check(!e2.GetProperty("supported").GetBoolean() && e2.GetProperty("reason").GetString()!.Contains("Nenhum monitor"), "monitor: nenhum monitor com DDC/CI");
        var e3 = await Caso("invalido");
        Check(e3.GetProperty("supported").GetBoolean() && e3.GetProperty("monitors").GetArrayLength() == 2 && e3.GetProperty("invalid")[0].GetString() == "AOC Q27G2", "monitor: monitor que não responde ao DDC/CI aparece em 'invalid'");
        Check(await Cod(() => phone.PostAsync<JsonElement>("/api/monitors/" + lgId, new { brightness = 10 })) == 200, "monitor: o mesmo id continua valendo depois de procurar de novo");
        var e4 = await Caso("ok");
        Check(e4.GetProperty("monitors").GetArrayLength() == 2, "monitor: voltou ao normal");
    }
}

// ---------- Gasto por sistema (3.30): Windows e Linux separados na estimativa ----------
{
    var e0 = await phone.GetAsync<JsonElement>("/api/energy");
    var s0 = e0.GetProperty("systems");
    Check(s0.GetArrayLength() == 1 && s0[0].GetProperty("self").GetBoolean() && s0[0].GetProperty("os").GetString() == "Linux" && s0[0].TryGetProperty("todayCost", out _) && s0[0].TryGetProperty("last30Cost", out _) && s0[0].TryGetProperty("monthCost", out _),
          "energia: sem cópia do outro sistema, systems traz só este (com custo de hoje, do mês e dos 30 dias)");
    string hoje = DateTime.Today.ToString("yyyy-MM-dd");
    var imp = await phone.PostAsync<JsonElement>("/api/energy/import", new
    {
        id = "abcdef0123456789", os = "Windows", updated = DateTime.Now,
        days = new[] { new { date = hoje, wh = 500.0, onSec = 7200.0 } },
    });
    var s1 = imp.GetProperty("systems");
    var win = s1.EnumerateArray().FirstOrDefault(x => x.GetProperty("os").GetString() == "Windows");
    Check(s1.GetArrayLength() == 2 && win.ValueKind == JsonValueKind.Object && !win.GetProperty("self").GetBoolean() && Math.Abs(win.GetProperty("todayKwh").GetDouble() - 0.5) < 0.01
          && win.GetProperty("todayCost").GetDouble() > 0 && win.GetProperty("last30Cost").GetDouble() > 0 && win.GetProperty("updated").ValueKind == JsonValueKind.String,
          "energia: depois da cópia do Windows, systems separa o que cada sistema gastou (kWh e R$)");
    Check(Math.Abs(imp.GetProperty("today").GetProperty("kwh").GetDouble() - s1.EnumerateArray().Sum(x => x.GetProperty("todayKwh").GetDouble())) < 0.02, "energia: o total de hoje é a soma dos dois sistemas");
}

// ---------- Acesso de visita (3.27) ----------
{
    // O serviço de teste roda com CENTRALDOPC_GUEST_SECONDS=6: toda visita dura 6 s
    var bad1 = 0;
    try { await phone.PostAsync<JsonElement>("/api/guests", new { hours = 2 }); } catch (ApiException e) { bad1 = (int)e.Status; }
    var bad2 = 0;
    try { await phone.PostAsync<JsonElement>("/api/guests", new { name = "sem horas" }); } catch (ApiException e) { bad2 = (int)e.Status; }
    Check(bad1 == 400 && bad2 == 400, "visita: horas que não sejam 1, 4 ou 24 -> 400");

    var gc = await phone.PostAsync<JsonElement>("/api/guests", new { hours = 1, name = "Visita Ana" });
    string gtoken = gc.GetProperty("token").GetString()!, gid = gc.GetProperty("id").GetString()!, glink = gc.GetProperty("link").GetString()!;
    Check(gtoken.Length >= 40 && gc.GetProperty("hours").GetInt32() == 1 && glink.StartsWith("cventoinhas://guest?") && glink.Contains("token=" + Uri.EscapeDataString(gtoken))
          && glink.Contains("&exp=") && glink.Contains("visit=Visita%20Ana") && glink.Contains("&port="), "visita: criar devolve token e o link do QR (cventoinhas://guest?...)");
    var glist = await phone.GetAsync<JsonElement>("/api/guests");
    Check(glist.GetProperty("guests").GetArrayLength() == 1 && !glist.GetRawText().Contains(gtoken) && glist.GetProperty("guests")[0].GetProperty("secondsLeft").GetInt32() <= 6, "visita: GET /api/guests lista sem mostrar o token");
    var devsLista = await phone.GetAsync<JsonElement>("/api/devices");
    Check(!devsLista.GetRawText().Contains("Visita Ana"), "visita: não aparece na lista de aparelhos pareados");

    var g = new ApiClient("127.0.0.1", port, gtoken);
    var gst = await g.GetStatusAsync();
    Check(gst.Profiles.Count > 0, "visita: pode ver o status");
    var me = await g.GetAsync<JsonElement>("/api/guests/me");
    Check(me.GetProperty("guest").GetBoolean() && me.GetProperty("name").GetString() == "Visita Ana", "visita: /api/guests/me diz que é visita");
    Check((await phone.GetAsync<JsonElement>("/api/guests/me")).GetProperty("guest").GetBoolean() == false, "visita: aparelho pareado não é visita");
    await g.GetAsync<JsonElement>("/api/sensors");
    await g.GetAsync<JsonElement>("/api/profiles");
    string prof = gst.ActiveProfile;
    var swp = await g.PostAsync<JsonElement>("/api/profile", new { name = prof });
    Check(swp.ValueKind == JsonValueKind.Object, "visita: pode trocar o perfil");

    async Task<int> Code(Func<Task> f) { try { await f(); return 200; } catch (ApiException e) { return (int)e.Status; } }
    var denied = new (string, Func<Task>)[]
    {
        ("POST /api/power", () => g.PostAsync<JsonElement>("/api/power", new { action = "cancel" })),
        ("POST /api/bootswitch", () => g.PostAsync<JsonElement>("/api/bootswitch", new { confirm = false })),
        ("POST /api/bootswitch/entry", () => g.PostAsync<JsonElement>("/api/bootswitch/entry", new { id = (string?)null })),
        ("POST /api/power/schedule", () => g.PostAsync<JsonElement>("/api/power/schedule", new { skipTimer = true })),
        ("GET /api/power", () => g.GetAsync<JsonElement>("/api/power")),
        ("GET /api/devices", () => g.GetAsync<JsonElement>("/api/devices")),
        ("GET /api/guests", () => g.GetAsync<JsonElement>("/api/guests")),
        ("POST /api/guests", () => g.PostAsync<JsonElement>("/api/guests", new { hours = 1 })),
        ("DELETE /api/guests", () => g.DeleteAsync<JsonElement>("/api/guests")),
        ("GET /api/settings", () => g.GetAsync<JsonElement>("/api/settings")),
        ("POST /api/settings", () => g.PostAsync<JsonElement>("/api/settings", new { })),
        ("PUT /api/fans/x/settings", () => g.PutAsync<JsonElement>("/api/fans/x/settings", new { })),
        ("POST /api/pause", () => g.PostAsync<JsonElement>("/api/pause", new { paused = true })),
        ("POST /api/fans/x/mode", () => g.PostAsync<JsonElement>("/api/fans/x/mode", new { mode = "Manual" })),
        ("POST /api/profiles", () => g.PostAsync<JsonElement>("/api/profiles", new { name = "x" })),
        ("GET /api/backup", () => g.GetAsync<JsonElement>("/api/backup")),
        ("GET /api/remote", () => g.GetAsync<JsonElement>("/api/remote")),
        ("GET /api/tailscale", () => g.GetAsync<JsonElement>("/api/tailscale")),
        ("GET /api/monitors", () => g.GetAsync<JsonElement>("/api/monitors")),
        ("POST /api/monitors/x", () => g.PostAsync<JsonElement>("/api/monitors/x", new { brightness = 10 })),
        ("POST /api/monitors/screen", () => g.PostAsync<JsonElement>("/api/monitors/screen", new { state = "off" })),
        ("GET /api/screen", () => g.GetAsync<JsonElement>("/api/screen/info")),
    };
    var notDenied = new List<string>();
    foreach (var (nome, f) in denied) { int c = await Code(f); if (c != 403) notDenied.Add($"{nome}={c}"); }
    Check(notDenied.Count == 0, "visita: tudo que não é ver ou trocar o perfil dá 403" + (notDenied.Count > 0 ? " (falhou: " + string.Join(", ", notDenied) + ")" : ""));

    // WebSocket da visita: ver e trocar o perfil sim, pausar não
    using (var ws = new ClientWebSocket())
    {
        await ws.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/ws?token={Uri.EscapeDataString(gtoken)}"), CancellationToken.None);
        await ws.SendAsync(Encoding.UTF8.GetBytes("{\"type\":\"setPause\",\"paused\":true}"), WebSocketMessageType.Text, true, CancellationToken.None);
        bool refused = false;
        var buf = new byte[65536];
        using var cts = new CancellationTokenSource(3000);
        try
        {
            while (!refused)
            {
                var r = await ws.ReceiveAsync(buf, cts.Token);
                string m = Encoding.UTF8.GetString(buf, 0, r.Count);
                if (m.Contains("\"error\"") && m.Contains("Acesso de visita")) refused = true;
            }
        }
        catch { }
        Check(refused, "visita: WebSocket recusa pausar (só ver e trocar o perfil)");
        try { await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "", CancellationToken.None); } catch { }
    }

    // Revogar com 1 toque: o token para de valer na hora
    var after = await phone.DeleteAsync<JsonElement>("/api/guests/" + gid);
    Check(after.GetProperty("guests").GetArrayLength() == 0, "visita: revogar tira da lista");
    Check(await Code(() => g.GetStatusAsync()) == 401, "visita: depois de revogada, o token dá 401");
    Check(await Code(() => phone.DeleteAsync<JsonElement>("/api/guests/" + gid)) == 404, "visita: revogar de novo -> 404");

    // Vencer sozinha (6 s no teste)
    var g2c = await phone.PostAsync<JsonElement>("/api/guests", new { hours = 4 });
    var g2 = new ApiClient("127.0.0.1", port, g2c.GetProperty("token").GetString()!);
    Check(await Code(() => g2.GetStatusAsync()) == 200, "visita: antes de vencer funciona");
    await Task.Delay(7500);
    string? expiredMsg = null;
    try { await g2.GetStatusAsync(); } catch (ApiException e) { expiredMsg = e.Message; Check((int)e.Status == 401, "visita: vencida -> 401"); }
    Check(expiredMsg != null && expiredMsg.Contains("visita"), "visita: vencida diz que o acesso de visita acabou");
    Check((await phone.GetAsync<JsonElement>("/api/guests")).GetProperty("guests").GetArrayLength() == 0, "visita: vencida some da lista");
    // Revogar todas
    await phone.PostAsync<JsonElement>("/api/guests", new { hours = 1 });
    await phone.PostAsync<JsonElement>("/api/guests", new { hours = 24 });
    var none = await phone.DeleteAsync<JsonElement>("/api/guests");
    Check(none.GetProperty("guests").GetArrayLength() == 0, "visita: DELETE /api/guests revoga todas");
    var tlVisita = await phone.GetAsync<JsonElement>("/api/timeline?limit=50");
    Check(tlVisita.GetRawText().Contains("Acesso de visita criado"), "visita: criar e revogar vão para a linha do tempo");
}

// ---------- Servidor antes do login, só a parte pura (3.27) ----------
{
    string exe = @"C:\Program Files\Central do PC & Cia\CentralDoPC.exe";
    string pasta = @"C:\Users\Júlio <Freitas>\AppData\Roaming\ControleVentoinhas\";
    string xml = ControleVentoinhas.PreLoginTask.TaskXml(exe, pasta);
    System.Xml.Linq.XDocument? doc = null;
    try { doc = System.Xml.Linq.XDocument.Parse(xml); } catch { }
    Check(doc != null, "antes do login: o XML da tarefa é válido mesmo com & < > e acentos no caminho");
    string ns = "{http://schemas.microsoft.com/windows/2004/02/mit/task}";
    var root = doc?.Root;
    Check(root?.Descendants(ns + "BootTrigger").Any() == true && root.Descendants(ns + "LogonTrigger").Any() == false, "antes do login: dispara na inicialização do PC (BootTrigger), não no logon");
    Check(root?.Descendants(ns + "UserId").FirstOrDefault()?.Value == "S-1-5-18" && root.Descendants(ns + "RunLevel").FirstOrDefault()?.Value == "HighestAvailable", "antes do login: roda como SYSTEM (S-1-5-18) com o nível mais alto");
    Check(root?.Descendants(ns + "Command").FirstOrDefault()?.Value == exe, "antes do login: o comando é o exe exatamente como veio");
    string args2 = root?.Descendants(ns + "Arguments").FirstOrDefault()?.Value ?? "";
    Check(args2.StartsWith("--antes-do-login ") && args2.EndsWith("--config=\"C:\\Users\\Júlio <Freitas>\\AppData\\Roaming\\ControleVentoinhas\""), "antes do login: argumentos com a pasta do usuário entre aspas, sem barra no fim");
    var parsed = ControleVentoinhas.PreLoginTask.ConfigArg(new[] { "--antes-do-login", "--config=\"C:\\Users\\Ana\\AppData\\Roaming\\ControleVentoinhas\"" });
    Check(parsed == @"C:\Users\Ana\AppData\Roaming\ControleVentoinhas", "antes do login: lê --config=\"...\"");
    Check(ControleVentoinhas.PreLoginTask.ConfigArg(new[] { "--minimizado" }) == null, "antes do login: sem --config devolve null (a instância sem janela não abre)");
}

// ---------- Luzes RGB (OpenRGB) ----------
var rgb = await phone.GetAsync<RgbStateDto>("/api/rgb");
Check(rgb.Effects.Count == 6 && rgb.Presets.Count >= 8 && rgb.TempSources.Count == 3 && !rgb.Effects.Any(e => e.Name.Contains("Arco")), "celular: RGB (efeitos, cores prontas)");
try { await phone.PostAsync<RgbStateDto>("/api/rgb", new { effect = "Rainbow" }); Check(false, "efeito que não existe"); }
catch (ApiException e) { Check(e.Status == HttpStatusCode.BadRequest, "celular: RGB recusa efeito que não existe (400)"); }
bool openRgb = false;
try { using var tcp = new System.Net.Sockets.TcpClient(); openRgb = tcp.ConnectAsync("127.0.0.1", 6742).Wait(500) && tcp.Connected; } catch { }
if (openRgb)
{
    // Um OpenRGB com o servidor SDK está aberto neste PC: liga de verdade
    await phone.PostAsync<RgbStateDto>("/api/rgb", new { enabled = true, effect = "Static", color = "#009739", brightness = 100 });
    for (int i = 0; i < 40 && !(rgb = await phone.GetAsync<RgbStateDto>("/api/rgb")).Connected; i++) await Task.Delay(250);
    Check(rgb.Connected && rgb.Devices.Count > 0 && rgb.Controlling, $"celular: RGB conectado ao OpenRGB ({rgb.Devices.Count} aparelho(s))");
    var argb = rgb.Devices.SelectMany(d => d.Zones.Where(z => z.Resizable).Select(z => (d, z))).FirstOrDefault();
    if (argb.d != null)
    {
        rgb = await phone.PostAsync<RgbStateDto>("/api/rgb/zone", new { device = argb.d.Key, zone = argb.z.Index, leds = 30 });
        Check(rgb.Devices.First(d => d.Key == argb.d.Key).Zones[argb.z.Index].Leds == 30, "celular: RGB muda os LEDs do conector ARGB");
    }
    // O status é montado a cada leitura dos sensores (~1 s): espera o próximo
    async Task<RgbLookDto?> RgbInStatus(Func<RgbLookDto?, bool> ok)
    {
        RgbLookDto? r = null;
        for (int i = 0; i < 16 && !ok(r = (await phone.GetStatusAsync()).Rgb); i++) await Task.Delay(250);
        return r;
    }
    var look = await RgbInStatus(r => r?.Effect == "Static");
    Check(look?.Effect == "Static" && look.Color == "#009739" && look.Clock > 0, "celular: status traz as luzes (gabinete acompanha)");
    await phone.PostAsync<RgbStateDto>("/api/rgb", new { effect = "Wave", speed = 60 });
    Check((await RgbInStatus(r => r?.Effect == "Wave"))?.Speed == 0.6f, "celular: RGB efeito Onda");
    rgb = await phone.PostAsync<RgbStateDto>("/api/rgb", new { enabled = false });
    Check(await RgbInStatus(r => r == null) == null, "celular: RGB desligado (gabinete volta às cores de sempre)");
}
else
{
    Check(rgb.State == "off" || rgb.State != "connected", "celular: RGB sem OpenRGB (não conecta)");
    Console.WriteLine("      (sem OpenRGB na porta 6742: pulando o teste das luzes de verdade)");
}

// WebSocket (igual ao LiveService do app)
using (var ws = new ClientWebSocket())
{
    await ws.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/ws?token={Uri.EscapeDataString(pr.Token)}"), CancellationToken.None);
    var buf = new byte[256 * 1024];
    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
    var r = await ws.ReceiveAsync(buf, cts.Token);
    var text = Encoding.UTF8.GetString(buf, 0, r.Count);
    Check(text.Contains("\"type\":\"status\""), "celular: WebSocket manda o status");
    await ws.SendAsync(Encoding.UTF8.GetBytes("{\"type\":\"setProfile\",\"name\":\"Desempenho\"}"), WebSocketMessageType.Text, true, CancellationToken.None);
    await Task.Delay(800);
    Check((await phone.GetStatusAsync()).ActiveProfile == "Desempenho", "celular: comando pelo WebSocket");
    await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "", CancellationToken.None);
}

// ---------- Rotas só da janela ----------
var fans = await ui.GetAsync<JsonElement>("/api/local/fans");
Check(fans.GetProperty("fans").GetArrayLength() == 7, "janela: todas as ventoinhas (com as escondidas)");
await ui.PostAsync("/api/local/fans/" + Uri.EscapeDataString(fanId) + "/identify");
Check(true, "janela: identificar ventoinha");
await ui.PostAsync("/api/local/fans/" + Uri.EscapeDataString(fanId) + "/calibrate");
await Task.Delay(1500);
var cal = await ui.GetAsync<JsonElement>("/api/local/fans");
bool calibrating = cal.GetProperty("calibrating").EnumerateArray().Any(x => x.GetString() == fanId);
await ui.PostAsync("/api/local/fans/" + Uri.EscapeDataString(fanId) + "/calibrate", new { cancel = true });
Check(calibrating, "janela: calibrar e cancelar");
await ui.PostAsync("/api/local/sensors/watch");
var aiSet = await ui.PostAsync<JsonElement>("/api/local/ai", new { provider = "Gemini", key = "chave-de-teste-123" });
Check(aiSet.GetProperty("hasGeminiKey").GetBoolean() && !aiSet.ToString().Contains("chave-de-teste"), "janela: chave da IA guardada (e nunca devolvida)");
Check((await phone.GetAsync<AiStateDto>("/api/ai")).Configured == true, "celular: assistente configurado pela janela");
aiSet = await ui.PostAsync<JsonElement>("/api/local/ai", new { key = "" });
Check(!aiSet.GetProperty("hasGeminiKey").GetBoolean(), "janela: apagar chave da IA");
var dl = await ui.PostAsync<JsonElement>("/api/local/datalog", new { autoRecord = false, apps = new[] { "blender", "obs" }, keep = 60 });
Check(!dl.GetProperty("autoRecord").GetBoolean() && dl.GetProperty("apps").GetArrayLength() == 2 && dl.GetProperty("keep").GetInt32() == 60, "janela: datalog");
var cs = await ui.GetAsync<JsonElement>("/api/local/case");
Check(cs.GetProperty("case").GetProperty("fans").GetArrayLength() == 4, "janela: gabinete (padrão do Júlio)");
var cs2 = await ui.PostAsync<JsonElement>("/api/local/case", new { layers = 3, view = 1 });
Check(cs2.GetProperty("layers").GetInt32() == 3 && cs2.GetProperty("view").GetInt32() == 1, "janela: camadas do gabinete");
var ev = await ui.GetAsync<JsonElement>("/api/local/events?since=0");
Check(ev.GetProperty("last").GetInt64() >= 0, $"janela: avisos ({ev.GetProperty("events").GetArrayLength()})");

// Desliga o celular de novo: a chave do celular para de valer fora do PC, a janela continua
await ui.PostAsync<JsonElement>("/api/local/remote", new { enabled = false });
var off = await LocalInfoAfterRestart();
Check(!off.GetProperty("remote").GetProperty("running").GetBoolean(), "janela: desliga o celular");
Check((await ui.GetStatusAsync()).Fans.Count >= 4, "janela: continua funcionando com o celular desligado");
await ui.PostAsync("/api/local/devices/forget");
try { await phone.GetStatusAsync(); Check(false, "celular esquecido"); }
catch (ApiException e) { Check(e.Unauthorized, "janela: esquecer celulares"); }
await ui.SetProfileAsync("BIOS (automático)");

// ---------- Linha do tempo (3.18) ----------
var kmsg = Environment.GetEnvironmentVariable("CENTRALDOPC_KMSG");
var tl = await ui.GetAsync<JsonElement>("/api/timeline?days=30");
Check(tl.GetProperty("events").ValueKind == JsonValueKind.Array && !tl.GetProperty("fps").GetProperty("available").GetBoolean(), "linha do tempo: lista (sem FPS no Linux)");
if (kmsg != null)
{
    await File.AppendAllTextAsync(kmsg, "3,9,9,-;Out of memory: Killed process 777 (jogo-teste) total-vm:1kB\n");
    JsonElement tev = default;
    for (int i = 0; i < 20 && tev.ValueKind != JsonValueKind.Object; i++)
    {
        await Task.Delay(300);
        var l = await ui.GetAsync<JsonElement>("/api/timeline?filter=erro");
        tev = l.GetProperty("events").EnumerateArray().FirstOrDefault(e => e.GetProperty("title").GetString()!.Contains("jogo-teste"));
    }
    Check(tev.ValueKind == JsonValueKind.Object && tev.GetProperty("kind").GetString() == "memory", "linha do tempo: mensagem do kernel vira evento");
    if (tev.ValueKind == JsonValueKind.Object)
    {
        var full = await ui.GetAsync<JsonElement>($"/api/timeline/{tev.GetProperty("id").GetInt64()}");
        Check(full.GetProperty("procs").GetArrayLength() > 0 && full.GetProperty("state").ValueKind == JsonValueKind.Object, "linha do tempo: evento com programas e leituras");
    }
}
var histTl = await ui.GetAsync<JsonElement>("/api/history?minutes=5");
Check(histTl.TryGetProperty("events", out var marks) && marks.ValueKind == JsonValueKind.Array, "linha do tempo: marcas no /api/history");

// ---------- Saúde (3.20) ----------
var sd = await ui.GetAsync<JsonElement>("/api/saude");
Check(sd.GetProperty("fans").ValueKind == JsonValueKind.Array && sd.GetProperty("months").ValueKind == JsonValueKind.Array
      && sd.GetProperty("thisOs").GetString() == "Linux", "saúde: GET /api/saude");
if (sd.GetProperty("noise").GetProperty("points").GetArrayLength() < 2)
{
    try { await ui.PostAsync<JsonElement>("/api/saude/ruido", new { enabled = true }); Check(false, "saúde: ligar sem medir deveria dar 400"); }
    catch (ApiException e) { Check(e.Status == HttpStatusCode.BadRequest, "saúde: ligar o limite sem medir -> 400"); }
}
// Medição do celular: segura as ventoinhas num %
var hold = await ui.PostAsync<JsonElement>("/api/saude/ruido/segurar", new { percent = 70, seconds = 6 });
await Task.Delay(1500);
var stHold = await ui.GetStatusAsync();
Check(hold.GetProperty("holdPercent").GetSingle() == 70 && stHold.Fans.Where(f => !f.Status.StartsWith("Identificando")).All(f => f.Applied == 70 && f.Status.StartsWith("Medindo o barulho")), "saúde: segurar todas as ventoinhas em 70% para medir");
await ui.PostAsync<JsonElement>("/api/saude/ruido/segurar", new { percent = (float?)null });
await Task.Delay(1200);
Check((await ui.GetStatusAsync()).Fans.All(f => !f.Status.StartsWith("Medindo")), "saúde: soltar as ventoinhas");
// Grava a medição e o limite: teto = maior % abaixo de 34 dB
var noise = await ui.PostAsync<JsonElement>("/api/saude/ruido", new
{
    enabled = true, limitDb = 34,
    points = new[] { new { pct = 20, db = 30.0 }, new { pct = 30, db = 40.0 }, new { pct = 100, db = 60.0 } },
});
var nz = noise.GetProperty("noise");
Check(nz.GetProperty("enabled").GetBoolean() && nz.GetProperty("capPercent").GetSingle() == 24, "saúde: limite de 34 dB vira teto de 24%");
var curveFan = st.Fans.First(f => !f.IsGpu);
await ui.SetFanModeAsync(curveFan.Id, "Curva", null);
await Task.Delay(1500);
var stCap = await ui.GetStatusAsync();
Check(stCap.Fans.First(f => f.Id == curveFan.Id).Status.Contains("silêncio"), "saúde: curva segurada pelo limite de barulho");
// Ao vivo: barulho acima do limite baixa o teto
var live = await ui.PostAsync<JsonElement>("/api/saude/ruido/ao-vivo", new { db = 40 });
Check(live.GetProperty("trim").GetSingle() < 0 && live.GetProperty("liveDb").GetSingle() == 40, "saúde: barulho ao vivo acima do limite baixa o teto");
await ui.PostAsync<JsonElement>("/api/saude/ruido", new { enabled = false });
bool solto = false;
for (int i = 0; i < 12 && !solto; i++) { solto = (await ui.GetStatusAsync()).Fans.All(f => !f.Status.Contains("silêncio")); if (!solto) await Task.Delay(250); }
Check(solto, "saúde: desligar o limite solta as curvas");
// Teste de resfriamento: começa, não deixa começar outro, cancela
var t1 = await ui.PostAsync<JsonElement>("/api/saude/teste", new { kind = "antes", room = 24 });
Check(t1.GetProperty("running").GetProperty("phase").GetString() == "repouso", "saúde: começa o teste de resfriamento");
try { await ui.PostAsync<JsonElement>("/api/saude/teste", new { kind = "depois" }); Check(false, "dois testes"); }
catch (ApiException e) { Check(e.Status == HttpStatusCode.Conflict, "saúde: segundo teste ao mesmo tempo -> 409"); }
await Task.Delay(1500);
Check((await ui.GetStatusAsync()).Fans.All(f => f.Applied == 60), "saúde: teste prende as ventoinhas em 60%");
var t2 = await ui.DeleteAsync<JsonElement>("/api/saude/teste");
Check(t2.GetProperty("running").ValueKind == JsonValueKind.Null, "saúde: cancelar o teste");
await ui.SetProfileAsync("BIOS (automático)");

Console.WriteLine(failures == 0 ? "\nTudo certo." : $"\n{failures} falha(s).");
return failures == 0 ? 0 : 1;

async Task<JsonElement> LocalInfoAfterRestart()
{
    await Task.Delay(700);
    for (int i = 0; ; i++)
    {
        try { return await ui.GetAsync<JsonElement>("/api/local/info"); }
        catch (ApiException) when (i < 20) { await Task.Delay(250); }
    }
}
