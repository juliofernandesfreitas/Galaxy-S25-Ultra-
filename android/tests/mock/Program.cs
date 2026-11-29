// Servidor falso que segue docs/API-celular.md, só para testar o cliente Android.
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

var json = new JsonSerializerOptions(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };
string code = "123456";
var tokens = new HashSet<string>();
int fails = 0;
var profiles = new List<string> { "BIOS (automático)", "Silencioso", "Equilibrado", "Desempenho" };
string active = "Equilibrado"; bool paused = false;
var fans = new List<Dictionary<string, object?>> {
  new() { ["id"]="/lpc/nct6798d/control/0", ["name"]="CPU Fan", ["isGpu"]=false, ["rpm"]=1184f, ["applied"]=47f, ["mode"]="Curva", ["manualPercent"]=50f, ["status"]="Curva · 58 °C", ["alert"]=false },
  new() { ["id"]="/gpu-nvidia/0/control/1", ["name"]="GPU", ["isGpu"]=true, ["rpm"]=null, ["applied"]=null, ["mode"]="Auto", ["manualPercent"]=50f, ["status"]="BIOS", ["alert"]=false },
};
bool legacy = args.Contains("--antigo");
object Status() => legacy
  ? new { app="ControleVentoinhas", version="2.1.0", name="MEU-PC", safetyActive=false, paused, activeProfile=active, profiles,
      temps=new object[]{ new{id="virtual:cpu",label="Processador (CPU)",value=58.2f} }, fans }
  : new { app="ControleVentoinhas", version="3.5.0", name="MEU-PC", safetyActive=false, paused, activeProfile=active, profiles, intervalMs=1000,
  perf=new { cpuLoad=37.5f, gpuLoad=82f, ramLoad=55f, cpuClockMhz=4800f, gpuClockMhz=(float?)null, cpuPowerW=65.2f, gpuPowerW=221f, pcPowerW=340f, fps=143.2f, frameTimeMs=6.98f, fpsApp="cs2" },
  disks=new object[]{ new{id="/nvme/0",name="Samsung SSD 970 EVO",lifePercent=92f,writtenTb=12.3f,temp=41f,health="Boa",alert=false} },
  temps=new object[]{ new{id="virtual:cpu",label="Processador (CPU)",value=58.2f}, new{id="virtual:gpu",label="Placa de vídeo (GPU)",value=(float?)null} }, fans };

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
