// Servidor falso que segue docs/API-celular.md, só para testar o cliente Android.
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Nodes;
using System.Security.Cryptography;

var json = new JsonSerializerOptions(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };
string code = "123456";
var tokens = new HashSet<string>();
int fails = 0;
var profiles = new List<string> { "BIOS (automático)", "Silencioso", "Equilibrado", "Desempenho" };
string active = "Equilibrado"; bool paused = false; bool recording = false;
var fans = new List<Dictionary<string, object?>> {
  new() { ["id"]="/lpc/nct6798d/control/0", ["name"]="CPU Fan", ["isGpu"]=false, ["rpm"]=1184f, ["applied"]=47f, ["mode"]="Curva", ["manualPercent"]=50f, ["status"]="Curva · 58 °C", ["alert"]=false, ["role"]="cpu" },
  new() { ["id"]="/gpu-nvidia/0/control/1", ["name"]="GPU", ["isGpu"]=true, ["rpm"]=null, ["applied"]=null, ["mode"]="Auto", ["manualPercent"]=50f, ["status"]="BIOS", ["alert"]=false, ["role"]="gpu" },
};
bool legacy = args.Contains("--antigo");
object Status() => legacy
  ? new { app="ControleVentoinhas", version="2.1.0", name="MEU-PC", safetyActive=false, paused, activeProfile=active, profiles,
      temps=new object[]{ new{id="virtual:cpu",label="Processador (CPU)",value=58.2f} }, fans }
  : new { app="ControleVentoinhas", version="3.5.1", name="MEU-PC", safetyActive=false, paused, activeProfile=active, profiles, intervalMs=1000, uptimeSec=11520,
  perf=new { cpuLoad=37.5f, gpuLoad=82f, ramLoad=55f, cpuClockMhz=4800f, gpuClockMhz=(float?)null, cpuPowerW=65.2f, gpuPowerW=221f, pcPowerW=340f, fps=143.2f, frameTimeMs=6.98f, fpsApp="cs2" },
  disks=new object[]{ new{id="/nvme/0",name="Samsung SSD 970 EVO",lifePercent=92f,writtenTb=12.3f,temp=41f,health="Boa",alert=false,reason=(string?)null} },
  temps=new object[]{ new{id="virtual:cpu",label="Processador (CPU)",value=58.2f}, new{id="virtual:gpu",label="Placa de vídeo (GPU)",value=(float?)null} }, fans,
  recording=recording ? new { name="Counter-Strike 2", seconds=754 } : null,
  hardware=new { cpu="AMD Ryzen 7 5700X 8-Core Processor", gpu="NVIDIA GeForce GTX 1050 Ti", board="ROG STRIX B550-F GAMING WIFI II", ram="32 GB" } };

var b = WebApplication.CreateBuilder(args);
b.WebHost.UseUrls(args.Contains("--antigo") ? "http://127.0.0.1:5580" : "http://127.0.0.1:5577");
b.Logging.ClearProviders();
var app = b.Build();
app.UseWebSockets();
bool Auth(HttpContext c) => tokens.Contains(c.Request.Headers["X-Token"].ToString()) || tokens.Contains(c.Request.Query["token"].ToString());
IResult Err(int s, string m) => Results.Json(new { error = m }, statusCode: s);

app.MapGet("/api/info", () => Results.Json(new { app="ControleVentoinhas", version="2.1.0", name="MEU-PC", pairingRequired=true }));
app.MapPost("/api/pair", async (HttpContext c) => {
  var r = await JsonDocument.ParseAsync(c.Request.Body);
  if (fails >= 5) return Err(429, "Muitas tentativas. Espere 1 minuto.");
  if (r.RootElement.GetProperty("code").GetString() != code) { fails++; return Err(401, "Código errado."); }
  var t = Guid.NewGuid().ToString("N"); tokens.Add(t); Console.WriteLine($"PAIR device={r.RootElement.GetProperty("device")}");
  return Results.Json(new { token=t, name="MEU-PC" });
});
app.MapGet("/api/status", (HttpContext c) => Auth(c) ? Results.Json(Status(), json) : Err(401, "Token inválido"));
app.MapPost("/api/profile", async (HttpContext c) => {
  if (!Auth(c)) return Err(401, "Token inválido");
  var n = (await JsonDocument.ParseAsync(c.Request.Body)).RootElement.GetProperty("name").GetString()!;
  if (!profiles.Contains(n)) return Err(404, "Perfil não existe"); active = n; return Results.Json(Status(), json); });
app.MapPost("/api/profile/next", (HttpContext c) => {
  if (legacy) return Results.NotFound();
  if (!Auth(c)) return Err(401, "Token inválido");
  var list = profiles.Where(p => !p.StartsWith("BIOS")).ToList();
  active = list[(list.IndexOf(active) + 1) % list.Count]; return Results.Json(Status(), json); });
app.MapPost("/api/pause", async (HttpContext c) => {
  if (!Auth(c)) return Err(401, "Token inválido");
  paused = (await JsonDocument.ParseAsync(c.Request.Body)).RootElement.GetProperty("paused").GetBoolean(); return Results.Json(Status(), json); });
app.MapPost("/api/fans/{id}/mode", async (HttpContext c, string id) => {
  if (!Auth(c)) return Err(401, "Token inválido");
  id = Uri.UnescapeDataString(id);
  var f = fans.FirstOrDefault(x => (string)x["id"]! == id); if (f == null) return Err(404, "Ventoinha não existe: " + id);
  var body = (await JsonDocument.ParseAsync(c.Request.Body)).RootElement;
  Console.WriteLine($"MODE {id} {body}");
  f["mode"] = body.GetProperty("mode").GetString();
  if (body.TryGetProperty("manualPercent", out var p) && p.ValueKind == JsonValueKind.Number) f["manualPercent"] = p.GetSingle();
  return Results.Json(Status(), json); });
app.Map("/ws", async (HttpContext c) => {
  if (!Auth(c)) { c.Response.StatusCode = 401; return; }
  if (!c.WebSockets.IsWebSocketRequest) { c.Response.StatusCode = 400; return; }
  using var ws = await c.WebSockets.AcceptWebSocketAsync();
  _ = Task.Run(async () => { var buf = new byte[4096]; try { while (ws.State == WebSocketState.Open) { var r = await ws.ReceiveAsync(buf, default); if (r.Count > 0) Console.WriteLine("WS recv " + Encoding.UTF8.GetString(buf, 0, r.Count)); } } catch { } });
  Console.WriteLine("WS connected header=" + (c.Request.Headers.ContainsKey("X-Token")));
  for (int i = 0; i < 3 && ws.State == WebSocketState.Open; i++) {
    var msg = JsonSerializer.Serialize(new { type="status", data=Status() }, json);
    await ws.SendAsync(Encoding.UTF8.GetBytes(msg), WebSocketMessageType.Text, true, default);
    await Task.Delay(300);
  }
  await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "fim", default);
});

// ---------- v3.5: tudo do PC ----------
JsonNode J(string s) => JsonNode.Parse(s)!;
var energy = J("""
{ "now": { "wallW": 189, "cpuW": 65.2, "gpuW": 71.0, "restW": 40, "lossW": 13.0, "monitorW": 0, "cpuSource": "sensor", "gpuSource": "estimado pela carga", "hasGpu": true },
  "tariff": { "kwh": 1.18, "state": "MG", "company": "Cemig", "baseKwh": 0.903, "taxesPercent": 23.5, "flag": "verde", "flagName": "Verde", "flagKwh": 0, "flagAuto": true, "flagMonth": "2026-11", "flagNext": "verde", "flagChecked": "2026-11-29T15:40:00", "flagBusy": false, "flagError": null },
  "today": { "kwh": 1.23, "cost": 1.45, "onHours": 5.2, "lightHours": 3.1, "avgW": 236, "peakW": 260 },
  "month": { "start": "2026-11-01", "end": "2026-11-30", "kwh": 31.4, "cost": 37.05, "forecastKwh": 32.5, "forecastCost": 38.35, "forecastRough": false, "goal": 0 },
  "last30": { "kwh": 30.2, "cost": 35.6, "trackedDays": 12.4, "perDayKwh": 1.0, "perDayCost": 1.19, "onHoursPerDay": 6.1, "lightHoursPerDay": 2.0, "lightShare": 0.31, "peakW": 280 },
  "days": [], "games": [{ "name": "Counter-Strike 2", "sessions": 3, "hours": 4.2, "kwh": 0.8, "cost": 0.94, "avgW": 190 }],
  "tips": [{ "level": 1, "title": "PC parado", "detail": "Suspender depois de 20 min." }],
  "aiTips": null, "aiTipsAt": null, "aiBusy": false, "aiError": null,
  "prefs": { "state": "MG", "tariffKwh": 1.18, "flagAuto": true, "flag": "verde", "billingDay": 1, "monthlyGoal": 0, "restWatts": 40, "psuEfficiency": 85, "monitorWatts": 0, "cpuMaxWatts": 76, "gpuMaxWatts": 75 } }
""");
var days = new JsonArray();
for (int i = 29; i >= 0; i--) days.Add(J($$"""{ "date": "{{DateTime.Today.AddDays(-i):yyyy-MM-dd}}", "kwh": {{(1 + (i % 5) * 0.2).ToString(System.Globalization.CultureInfo.InvariantCulture)}}, "cost": 1.2, "lightKwh": 0.4, "onHours": 4.5, "peakW": 250 }"""));
energy["days"] = days;
var sensors = J("""
{ "sensors": [
 { "id": "virtual:cpu", "label": "Tctl/Tdie", "defaultLabel": "Processador (CPU)", "group": "CPU", "value": 58.2, "inChart": true, "alertTemp": null, "alertFull": false, "hidden": false, "alertActive": false },
 { "id": "/lpc/nct6798d/temperature/2", "label": "VRM", "defaultLabel": "Placa-mãe: VRM MOS", "group": "Placa-mãe", "value": 61.0, "inChart": true, "alertTemp": 90, "alertFull": false, "hidden": false, "alertActive": false },
 { "id": "/nvme/0/temperature/0", "label": "Samsung SSD 970 EVO", "defaultLabel": null, "group": "Armazenamento", "value": null, "inChart": false, "alertTemp": null, "alertFull": false, "hidden": false, "alertActive": false } ] }
""");
var fanDetail = J("""
{ "id": "/lpc/nct6798d/control/0", "name": "CPU Fan", "visible": true, "isGpu": false, "profile": "Equilibrado",
  "rpm": 1200, "applied": 45, "status": "Curva · 52 °C", "calibrated": true, "maxRpm": 1650, "stopPercent": 18, "hwMinPercent": 0,
  "settings": { "mode": "Curva", "manualPercent": 50, "tempSource": "virtual:cpu",
    "curve": [{ "temp": 30, "percent": 25 }, { "temp": 60, "percent": 50 }, { "temp": 80, "percent": 100 }],
    "minPercent": 0, "maxPercent": 100, "rampUp": 8, "rampDown": 2, "hysteresis": 2, "smoothingSec": 3,
    "extraCurves": [{ "tempSource": "virtual:gpu", "curve": [] }], "zeroRpmBelow": null },
  "sources": [{ "id": "virtual:cpu", "label": "Processador (CPU)" }, { "id": "virtual:gpu", "label": "Placa de vídeo (GPU)" }] }
""");
var sessions = J("""
{ "recording": null, "autoRecord": true,
  "sessions": [{ "id": "20261129-120000 Counter-Strike 2", "name": "Counter-Strike 2", "exe": "cs2",
    "start": "2026-11-29T12:00:00", "seconds": 2520, "duration": "42 min", "profile": "Equilibrado → Desempenho",
    "level": 1, "problems": 1, "energyWh": 132.4, "avgW": 189, "peakW": 241, "cost": 0.16,
    "stats": [{ "label": "CPU", "avg": 71, "max": 87, "unit": "°C" }],
    "findings": [{ "level": 1, "title": "CPU quente", "detail": "Chegou a 87 °C." }],
    "aiText": null, "aiBusy": false, "aiError": null, "hasPdf": true }] }
""");
var gpuoc = J("""
{ "available": true, "why": null, "gpu": "NVIDIA GeForce GTX 1050 Ti",
  "current": { "coreMhz": 0, "memMhz": 0, "powerPercent": 100, "stock": true },
  "phase": "padrao", "activeKey": null, "testRunning": false, "testText": null, "testStep": null, "testSteps": null,
  "limits": { "coreMin": -200, "coreMax": 200, "memMin": -500, "memMax": 1000, "powerMin": null, "powerMax": null },
  "live": { "tempC": 53, "coreMhz": 1733, "memMhz": 3504, "powerW": 62, "utilPct": 41 },
  "profiles": [{ "key": "geral", "name": "Uso geral", "priority": "Equilibrado", "status": "Estável", "suspect": false,
                 "stable": { "coreMhz": 120, "memMhz": 450, "powerPercent": 100 }, "updated": "2026-11-28T21:00:00" }] }
""");
var settings = J("""{"intervalMs":1000,"safetyTemp":85,"safetyHysteresis":5,"chartMinutes":5,"showHidden":false,"notifyHighTemp":true,"notifyFanStop":true,"theme":"Escuro","autostart":true,"aiProvider":"Gemini","aiName":"Gemini · gemini-flash-lite-latest","aiConfigured":true,"restartNeeded":false}""");
var ai = J("""{ "configured": true, "aiName": "Gemini · gemini-flash-lite-latest", "missing": null, "kind": null, "busy": false, "request": null, "text": null, "at": null, "error": null, "suggestion": null }""");
var apk = new byte[300_000]; new Random(1).NextBytes(apk);
string apkSha = Convert.ToHexString(SHA256.HashData(apk));

IResult Node(JsonNode n) => Results.Content(n.ToJsonString(), "application/json");
async Task<JsonObject> Body(HttpContext c) => (JsonNode.Parse(await new StreamReader(c.Request.Body).ReadToEndAsync()) as JsonObject) ?? new JsonObject();
void Merge(JsonNode target, JsonObject body) { foreach (var (k, v) in body) target[k] = v?.DeepClone(); }
RouteHandlerBuilder Get(string path, Func<HttpContext, IResult> f) => app.MapGet(path, (HttpContext c) => Auth(c) ? f(c) : Err(401, "Token inválido"));

Get("/api/energy", _ => Node(energy));
app.MapPost("/api/energy/settings", async (HttpContext c) => { if (!Auth(c)) return Err(401, "x"); var b = await Body(c); Console.WriteLine("ENERGY " + b.ToJsonString()); Merge(energy["prefs"]!, b); if (b["monthlyGoal"] is { } g) energy["month"]!["goal"] = g.DeepClone(); return Node(energy); });
app.MapPost("/api/energy/flag/check", (HttpContext c) => Auth(c) ? Results.StatusCode(202) : Err(401, "x"));
app.MapPost("/api/energy/ai", (HttpContext c) => { if (!Auth(c)) return Err(401, "x"); energy["aiBusy"] = true; _ = Task.Delay(1500).ContinueWith(_ => { energy["aiBusy"] = false; energy["aiTips"] = "Dica da IA."; }); return Results.StatusCode(202); });
Get("/api/energy/states", _ => Node(J("""{"states":[{"uf":"MG","name":"Minas Gerais","company":"Cemig"},{"uf":"SP","name":"São Paulo","company":"Enel SP"}],"flags":[{"id":"verde","name":"Verde","kwh":0},{"id":"amarela","name":"Amarela","kwh":0.01885}]}""")));
Get("/api/history", c => {
  int minutes = int.TryParse(c.Request.Query["minutes"], out var m) ? m : 5, points = int.TryParse(c.Request.Query["points"], out var p) ? p : 300;
  JsonArray Wave(float baseV, float amp) { var a = new JsonArray(); for (int i = 0; i < points; i++) a.Add(i == 3 ? null : (JsonNode)(baseV + amp * MathF.Sin(i / 9f))); return a; }
  return Node(new JsonObject { ["intervalMs"] = 1000, ["stepMs"] = minutes * 60000 / points, ["end"] = DateTime.Now.ToString("s"), ["series"] = new JsonArray(
    new JsonObject { ["key"] = "cpu", ["label"] = "CPU", ["unit"] = "°C", ["group"] = "temp", ["values"] = Wave(58, 6) },
    new JsonObject { ["key"] = "t:/lpc/nct6798d/temperature/2", ["label"] = "VRM", ["unit"] = "°C", ["group"] = "temp", ["values"] = Wave(61, 2) },
    new JsonObject { ["key"] = "rpm:/lpc/nct6798d/control/0", ["label"] = "CPU Fan", ["unit"] = "RPM", ["group"] = "rpm", ["values"] = Wave(1200, 150) },
    new JsonObject { ["key"] = "pw:wall", ["label"] = "PC na tomada", ["unit"] = "W", ["group"] = "power", ["values"] = Wave(190, 30) }) });
});
Get("/api/sessions", _ => { sessions["recording"] = recording ? J("""{"name":"Counter-Strike 2","seconds":754}""") : null; return Node(sessions); });
app.MapPost("/api/sessions/record", async (HttpContext c) => { if (!Auth(c)) return Err(401, "x"); recording = (await Body(c))["on"]!.GetValue<bool>(); sessions["recording"] = recording ? J("""{"name":"Gravação manual","seconds":0}""") : null; return Node(sessions); });
app.MapGet("/api/sessions/{id}/csv", (HttpContext c, string id) => !Auth(c) ? Err(401, "x") : Uri.UnescapeDataString(id) != "20261129-120000 Counter-Strike 2" ? Err(404, "Sessão não existe") :
  Results.Text("Hora;CPU (°C);GPU (°C);Ventoinha (RPM)\n12:00:00;70,5;60,1;1200\n12:00:01;71,0;61,2;1210\n12:00:02;72,5;62,0;1230\n", "text/csv"));
app.MapGet("/api/sessions/{id}/pdf", (HttpContext c, string id) => Auth(c) ? Results.Bytes(Encoding.ASCII.GetBytes("%PDF-1.4 teste"), "application/pdf") : Err(401, "x"));
app.MapPost("/api/sessions/{id}/ai", (HttpContext c, string id) => Auth(c) ? Results.StatusCode(202) : Err(401, "x"));
app.MapDelete("/api/sessions/{id}", (HttpContext c, string id) => { if (!Auth(c)) return Err(401, "x"); Console.WriteLine("DELETE " + Uri.UnescapeDataString(id)); return Results.NoContent(); });
Get("/api/sensors", _ => Node(sensors));
app.MapPost("/api/sensors/{id}", async (HttpContext c, string id) => {
  if (!Auth(c)) return Err(401, "x"); id = Uri.UnescapeDataString(id);
  var sn = sensors["sensors"]!.AsArray().FirstOrDefault(x => (string)x!["id"]! == id); if (sn == null) return Err(404, "Sensor não existe");
  var b = await Body(c); Console.WriteLine("SENSOR " + b.ToJsonString());
  if (b.ContainsKey("name")) sn["label"] = string.IsNullOrEmpty((string?)b["name"]) ? sn["defaultLabel"]?.DeepClone() : b["name"]!.DeepClone();
  foreach (var k in new[] { "inChart", "alertTemp", "alertFull", "hidden" }) if (b.ContainsKey(k)) sn[k] = b[k]?.DeepClone();
  return Node(sensors); });
app.MapGet("/api/fans/{id}", (HttpContext c, string id) => !Auth(c) ? Err(401, "x") : Uri.UnescapeDataString(id) == "/lpc/nct6798d/control/0" ? Node(fanDetail) : Err(404, "Ventoinha não existe"));
app.MapPut("/api/fans/{id}/settings", async (HttpContext c, string id) => {
  if (!Auth(c)) return Err(401, "x");
  var b = await Body(c); Console.WriteLine("FANSET " + b.ToJsonString());
  if (b["curve"] is JsonArray cv && (cv.Count < 2 || cv.Count > 12)) return Err(400, "A curva precisa de 2 a 12 pontos.");
  Merge(fanDetail["settings"]!, b); return Node(fanDetail); });
app.MapPost("/api/fans/{id}/info", async (HttpContext c, string id) => { if (!Auth(c)) return Err(401, "x"); var b = await Body(c); if (b["name"] is { } n) fanDetail["name"] = n.DeepClone(); if (b["visible"] is { } v) fanDetail["visible"] = v.DeepClone(); return Node(fanDetail); });
Get("/api/presets", _ => Node(J("""{"presets":[{"name":"Silenciosa","curve":[{"temp":30,"percent":20},{"temp":70,"percent":60}]},{"name":"Agressiva","curve":[{"temp":30,"percent":40},{"temp":60,"percent":100}]}]}""")));
Get("/api/gpuoc", _ => Node(gpuoc));
app.MapPost("/api/gpuoc/apply", async (HttpContext c) => { if (!Auth(c)) return Err(401, "x"); var k = (string?)(await Body(c))["key"]; if (k != "geral") return Err(409, "Este perfil ainda não tem ajuste estável."); gpuoc["activeKey"] = k; gpuoc["current"] = J("""{"coreMhz":120,"memMhz":450,"powerPercent":100,"stock":false}"""); return Node(gpuoc); });
app.MapPost("/api/gpuoc/reset", (HttpContext c) => { if (!Auth(c)) return Err(401, "x"); gpuoc["activeKey"] = null; gpuoc["current"] = J("""{"coreMhz":0,"memMhz":0,"powerPercent":100,"stock":true}"""); return Node(gpuoc); });
app.MapPost("/api/gpuoc/stop", (HttpContext c) => Auth(c) ? Node(gpuoc) : Err(401, "x"));
Get("/api/settings", _ => Node(settings));
app.MapPost("/api/settings", async (HttpContext c) => { if (!Auth(c)) return Err(401, "x"); var b = await Body(c); Console.WriteLine("SETTINGS " + b.ToJsonString()); Merge(settings, b); return Node(settings); });
Get("/api/ai", _ => Node(ai));
app.MapPost("/api/ai/profile", async (HttpContext c) => {
  if (!Auth(c)) return Err(401, "x"); var b = await Body(c); Console.WriteLine("AI " + b.ToJsonString());
  if ((bool)ai["busy"]!) return Err(409, "A IA ainda está pensando.");
  ai["busy"] = true;
  _ = Task.Delay(1200).ContinueWith(_ => { ai["busy"] = false; ai["kind"] = "profile"; ai["text"] = "Montei o perfil IA · Jogos."; ai["at"] = DateTime.Now.ToString("s");
    ai["suggestion"] = J("""{"name":"IA · Jogos","explanation":"…","applied":false,"fans":[{"id":"/lpc/nct6798d/control/0","name":"CPU Fan","summary":"Curva · 45→100%","reason":"CPU esquenta","settings":{"mode":"Curva","curve":[]}}]}"""); });
  return Results.Json(ai, statusCode: 202); });
app.MapPost("/api/ai/profile/apply", (HttpContext c) => { if (!Auth(c)) return Err(401, "x"); if (ai["suggestion"] is not JsonObject sg) return Err(409, "Nenhuma sugestão."); sg["applied"] = true; profiles.Add("IA · Jogos"); active = "IA · Jogos"; return Results.Json(Status(), json); });
app.MapPost("/api/ai/ask", async (HttpContext c) => { if (!Auth(c)) return Err(401, "x"); var q = (string?)(await Body(c))["question"]; ai["text"] = "Resposta: " + q; ai["kind"] = "ask"; return Results.Json(ai, statusCode: 202); });
app.MapGet("/api/app", (HttpContext c) => !Auth(c) ? Err(401, "x") : legacy ? Results.NotFound() : Results.Json(new { versionCode = 99, versionName = "9.9.9", size = apk.Length, sha256 = apkSha }));
app.MapGet("/api/app/apk", (HttpContext c) => Auth(c) ? Results.Bytes(apk, "application/vnd.android.package-archive") : Err(401, "x"));

// ---------- 3.5.1: perfis e ligar/desligar ----------
var builtin = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "BIOS (automático)", "Silencioso", "Equilibrado", "Desempenho" };
var auto = J("""{"enabled":false,"game":null,"night":null,"applied":null,"reason":null}""").AsObject();
JsonNode ProfilesNode() => new JsonObject {
  ["active"] = active,
  ["profiles"] = new JsonArray(profiles.Select(n => (JsonNode)new JsonObject { ["name"] = n, ["summary"] = "Tudo em curva", ["builtin"] = builtin.Contains(n), ["canRename"] = !builtin.Contains(n), ["canDelete"] = !builtin.Contains(n) && n != active }).ToArray()),
  ["auto"] = auto.DeepClone() };
bool Exists(string n) => profiles.Any(p => string.Equals(p, n, StringComparison.OrdinalIgnoreCase));
if (!legacy) {
Get("/api/profiles", c => Node(ProfilesNode()));
app.MapPost("/api/profiles", async (HttpContext c) => { if (!Auth(c)) return Err(401, "x"); var b = await Body(c); var n = ((string?)b["name"])?.Trim() ?? "";
  if (n.Length is < 1 or > 40) return Err(400, "Nome inválido."); if (Exists(n) || profiles.Count >= 20) return Err(409, "Já existe um perfil com esse nome.");
  if (b["copyFrom"] is { } cf && !Exists((string)cf!)) return Err(404, "Perfil não existe"); profiles.Add(n); if (b["activate"]?.GetValue<bool>() == true) active = n; return Node(ProfilesNode()); });
app.MapPost("/api/profiles/rename", async (HttpContext c) => { if (!Auth(c)) return Err(401, "x"); var b = await Body(c); var from = (string)b["from"]!; var to = ((string)b["to"]!).Trim();
  if (!Exists(from)) return Err(404, "Perfil não existe"); if (builtin.Contains(from)) return Err(409, "Os perfis do programa não podem ser renomeados."); if (Exists(to)) return Err(409, "Já existe um perfil com esse nome.");
  profiles[profiles.FindIndex(p => p == from)] = to; if (active == from) active = to; return Node(ProfilesNode()); });
app.MapDelete("/api/profiles/{name}", (HttpContext c, string name) => { if (!Auth(c)) return Err(401, "x"); var n = Uri.UnescapeDataString(name);
  if (!Exists(n)) return Err(404, "Perfil não existe"); if (builtin.Contains(n) || n == active) return Err(409, "Esse perfil não pode ser apagado."); profiles.Remove(n); return Node(ProfilesNode()); });
app.MapPost("/api/profiles/auto", async (HttpContext c) => { if (!Auth(c)) return Err(401, "x"); var b = await Body(c); Console.WriteLine("AUTO " + b.ToJsonString());
  if (b.ContainsKey("game") && b["game"] is { } g && !Exists((string)g!)) return Err(400, "Perfil não existe");
  if (b["night"] is JsonObject nt && (!Exists((string)nt["profile"]!) || !TimeSpan.TryParse((string?)nt["from"], out _))) return Err(400, "Horário inválido");
  foreach (var k in new[] { "enabled", "game", "night" }) if (b.ContainsKey(k)) auto[k] = b[k]?.DeepClone(); return Node(ProfilesNode()); });

var power = J("""{"uptimeSec":11520,"os":"Windows 11","name":"MEU-PC","mac":"A8:A1:59:3C:0F:22","broadcast":"192.168.0.255","wired":true,"adapter":"Realtek Gaming 2.5GbE","gameRunning":false,"pending":null,"schedule":{"shutdownAt":null,"skipIfGame":true,"afterIdleNetwork":false},"network":null}""").AsObject();
Get("/api/power", c => Node(power));
app.MapPost("/api/power", async (HttpContext c) => { if (!Auth(c)) return Err(401, "x"); var a = (string?)(await Body(c))["action"];
  if (a is "restart" or "shutdown") power["pending"] = J($$"""{"action":"{{a}}","at":"2026-11-29T23:10:30","secondsLeft":30,"reason":"Pedido pelo celular."}""");
  else if (a == "cancel") power["pending"] = null; else if (a is not ("sleep" or "lock")) return Err(400, "Ação inválida");
  return Results.Content(power.ToJsonString(), "application/json", statusCode: 202); });
app.MapPost("/api/power/schedule", async (HttpContext c) => { if (!Auth(c)) return Err(401, "x"); var b = await Body(c); Console.WriteLine("SCHEDULE " + b.ToJsonString());
  var sc = power["schedule"]!.AsObject(); foreach (var (k, v) in b) sc[k] = v?.DeepClone();
  power["network"] = sc["afterIdleNetwork"]?.GetValue<bool>() == true ? J("""{"downKBps":null,"idleSec":0}""") : null; return Node(power); });
}

app.MapPost("/test/revoke", () => { tokens.Clear(); return "ok"; });

_ = Task.Run(async () => {
  if (legacy) return;
  using var udp = new UdpClient(new IPEndPoint(IPAddress.Any, 5578));
  while (true) { var r = await udp.ReceiveAsync();
    if (Encoding.ASCII.GetString(r.Buffer) == "CV_DISCOVER")
      await udp.SendAsync(Encoding.UTF8.GetBytes("{\"app\":\"ControleVentoinhas\",\"name\":\"MEU-PC\",\"port\":5577,\"version\":\"2.1.0\"}"), r.RemoteEndPoint); }
});
Console.WriteLine("mock pronto");
app.Run();
