// Fora de casa pelo Tailscale: o app de verdade (LiveService/ConnectionStore/PcFinder) contra o serviço de verdade
// do programa do PC (versão Linux, com o PC simulado). A máquina de teste ganha placas de rede falsas:
//   lan0       10.77.0.2/32        = o PC no Wi‑Fi de casa
//   tailscale0 100.101.102.103/32  = o PC no Tailscale
//   wan0       100.64.5.5/32       = um 100.x que NÃO é do Tailscale (CGNAT da operadora direto no PC)
// "Sair de casa" = tirar o 10.77.0.2 e dizer ao app que o celular está nos dados móveis com o Tailscale ligado.
//
// Uso (root, com iproute2): dotnet run -- PASTA_DO_SIMULADOR CAMINHO/centraldopc-servico
//   (PASTA com pcsys/ do linux/teste/pc-simulado.py; o teste cria T/ lá dentro)
using System.Diagnostics;
using System.Net;
using System.Net.WebSockets;
using System.Text.Json;
using ControleVentoinhasMobile;
using ControleVentoinhasMobile.Services;

string sim = Path.GetFullPath(args.Length > 0 ? args[0] : "/tmp/claude-0/sim");
string exe = args.Length > 1 ? args[1] : "/home/user/Galaxy-S25-Ultra-/linux/Servico/bin/Release/net10.0/centraldopc-servico";
const string Lan = "10.77.0.2", Ts = "100.101.102.103", Cgnat = "100.64.5.5", Local = "127.0.0.1";
const int Port = 5577;

int failures = 0;
void Check(bool ok, string what) { Console.WriteLine((ok ? "OK    " : "FALHA ") + what); if (!ok) failures++; }

void Ip(string args)
{
    var p = Process.Start(new ProcessStartInfo("ip", args) { RedirectStandardError = true, RedirectStandardOutput = true })!;
    p.WaitForExit();
}
void Nic(string name, string addr)
{
    Ip($"tuntap add dev {name} mode tun");
    Ip($"addr add {addr}/32 dev {name}");
    Ip($"link set {name} up");
}
Nic("lan0", Lan); Nic("tailscale0", Ts); Nic("wan0", Cgnat);

var cfgDir = Path.Combine(sim, "T", "config", "ControleVentoinhas");
if (Directory.Exists(Path.Combine(sim, "T"))) Directory.Delete(Path.Combine(sim, "T"), true);
Directory.CreateDirectory(cfgDir);
Directory.CreateDirectory(Path.Combine(sim, "T", "run"));
File.WriteAllText(Path.Combine(cfgDir, "config.json"), """{ "RemoteEnabled": true, "RemotePort": 5577 }""");

Process? proc = null;
async Task Start()
{
    var psi = new ProcessStartInfo(exe) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
    psi.Environment["CENTRALDOPC_SYSFS"] = Path.Combine(sim, "pcsys");
    psi.Environment["CENTRALDOPC_RUN"] = Path.Combine(sim, "T", "run");
    psi.Environment["XDG_CONFIG_HOME"] = Path.Combine(sim, "T", "config");
    proc = Process.Start(psi)!;
    proc.OutputDataReceived += (_, _) => { };
    proc.ErrorDataReceived += (_, e) => { if (e.Data != null) Console.WriteLine("   [pc] " + e.Data); };
    proc.BeginOutputReadLine(); proc.BeginErrorReadLine();
    for (int i = 0; i < 60; i++)
    {
        try { if ((await new ApiClient(Local, Port).GetInfoAsync()).Id != null) break; } catch { }
        await Task.Delay(250);
    }
}
async Task Stop()
{
    if (proc == null) return;
    try { proc.Kill(); } catch { }
    await proc.WaitForExitAsync();
    proc = null;
}

ApiClient Admin()
{
    var local = JsonDocument.Parse(File.ReadAllText(Path.Combine(sim, "T", "run", "janela.json"))).RootElement;
    return new ApiClient(Local, Port, local.GetProperty("token").GetString());
}

async Task<bool> WaitFor(Func<bool> cond, double seconds)
{
    var until = DateTime.UtcNow.AddSeconds(seconds);
    while (DateTime.UtcNow < until) { if (cond()) return true; await Task.Delay(100); }
    return cond();
}

async Task<HttpStatusCode?> Code(string host, string? token = null)
{
    try { await new ApiClient(host, Port, token).GetAsync<JsonElement>("/api/info"); return HttpStatusCode.OK; }
    catch (ApiException ex) { return ex.Status; }
}

var live = LiveService.Instance;
var sw = Stopwatch.StartNew();
string T() => $"{sw.Elapsed.TotalSeconds,5:0.0}s";
bool tailscaleOnPhone = true;
AwayRoute.TestTailscale = () => tailscaleOnPhone;
void Phone(bool wifi) { Connectivity.Current.ConnectionProfiles = new[] { wifi ? ConnectionProfile.WiFi : ConnectionProfile.Cellular }; Connectivity.Current.Raise(); }

try
{
    Console.WriteLine("\n== 1) O PC: quem pode entrar ==");
    await Start();
    Check(await Code(Lan) == HttpStatusCode.OK, "Wi‑Fi de casa (10.77.0.2): entra");
    Check(await Code(Ts) == HttpStatusCode.OK, "Tailscale (100.101.102.103): entra");
    Check(await Code(Cgnat) == HttpStatusCode.Forbidden, "100.x que não é do Tailscale (CGNAT da operadora): recusado (403)");

    var info = await Admin().GetAsync<JsonElement>("/api/local/info");
    var pair = await new ApiClient(Lan, Port).PairAsync(info.GetProperty("remote").GetProperty("code").GetString()!, "Galaxy S25 Ultra (teste)");
    var r = await new ApiClient(Lan, Port, pair.Token).GetAsync<RemoteAccessDto>("/api/remote");
    Check(r.Away && r.Via == "lan" && r.Tailscale?.Running == true && r.Tailscale.Ip == Ts, $"/api/remote em casa: away={r.Away} via={r.Via} ip={r.Tailscale?.Ip}");
    r = await new ApiClient(Ts, Port, pair.Token).GetAsync<RemoteAccessDto>("/api/remote");
    Check(r.Via == "tailscale", "/api/remote pelo Tailscale: via=tailscale");
    try { await new ApiClient(Ts, Port).GetStatusAsync(); Check(false, "sem token pelo Tailscale"); }
    catch (ApiException ex) { Check(ex.Unauthorized, "pelo Tailscale o pareamento continua exigido (401 sem token)"); }

    // Compressão: WebSocket (permessage-deflate) e HTTP (gzip)
    using (var ws = new ClientWebSocket())
    {
        ws.Options.CollectHttpResponseDetails = true;
        ws.Options.DangerousDeflateOptions = new WebSocketDeflateOptions();
        ws.Options.SetRequestHeader("X-Token", pair.Token);
        await ws.ConnectAsync(new Uri($"ws://{Ts}:{Port}/ws"), CancellationToken.None);
        string ext = ws.HttpResponseHeaders?.FirstOrDefault(h => h.Key.Equals("Sec-WebSocket-Extensions", StringComparison.OrdinalIgnoreCase)).Value?.FirstOrDefault() ?? "";
        Check(ext.Contains("permessage-deflate"), $"WebSocket comprimido ({ext})");
        await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "", CancellationToken.None);
    }
    using (var raw = new HttpClient())
    {
        var req = new HttpRequestMessage(HttpMethod.Get, $"http://{Ts}:{Port}/api/status");
        req.Headers.Add("X-Token", pair.Token);
        req.Headers.Add("Accept-Encoding", "gzip");
        var res = await raw.SendAsync(req);
        long zipped = (await res.Content.ReadAsByteArrayAsync()).Length;
        Check(res.Content.Headers.ContentEncoding.Contains("gzip"), $"HTTP em gzip ({zipped} bytes comprimido)");
    }

    Console.WriteLine("\n== 2) Em casa, com o Tailscale ligado no celular ==");
    Phone(wifi: true);
    await ConnectionStore.SaveAsync(Lan, Port, "PC", pair.Token, pair.Id, pair.Os);
    await live.StartAsync();
    Check(await WaitFor(() => live.State == LinkState.Online, 15), $"{T()} conecta pelo Wi‑Fi");
    Check(await WaitFor(() => ConnectionStore.Current?.Away?.Contains(Ts) == true, 10), $"{T()} aprende o endereço do PC no Tailscale ({string.Join(",", ConnectionStore.Current?.Away ?? new())})");
    Check(!live.Away && live.Api?.Host == Lan, "em casa usa o Wi‑Fi, mesmo com o Tailscale ligado");

    Console.WriteLine("\n== 3) Saiu de casa (dados móveis) ==");
    Ip($"addr del {Lan}/32 dev lan0");
    var t0 = sw.Elapsed;
    Phone(wifi: false);
    Check(await WaitFor(() => live.State == LinkState.Online && live.Away && live.Api?.Host == Ts && live.Status != null && live.LastUpdate > DateTime.Now.AddSeconds(-2), 20),
        $"{T()} continua conectado, agora pelo Tailscale ({(sw.Elapsed - t0).TotalSeconds:0.0} s)");
    Check(ConnectionStore.Host == Lan, "o endereço de casa continua guardado como o principal");
    await live.SetPauseAsync(true);
    Check(await WaitFor(() => live.Status?.Paused == true, 5), "comando pelo Tailscale funciona (pausar)");
    await live.SetPauseAsync(false);

    Console.WriteLine("\n== 4) Tailscale desligado no celular ==");
    tailscaleOnPhone = false;
    await Stop(); await Start();   // a conexão pelo Tailscale cai (como quando a VPN desliga)
    Check(await WaitFor(() => live.State == LinkState.Offline && live.LastError?.Contains("Ligue o Tailscale") == true, 25), $"{T()} avisa: \"{live.LastError}\"");
    tailscaleOnPhone = true;
    t0 = sw.Elapsed;
    Phone(wifi: false);
    Check(await WaitFor(() => live.State == LinkState.Online && live.Away, 20), $"{T()} Tailscale ligado de novo: reconecta ({(sw.Elapsed - t0).TotalSeconds:0.0} s)");

    Console.WriteLine("\n== 5) \"Também fora de casa\" desligado no PC ==");
    await Admin().PostAsync<RemoteAccessDto>("/api/remote", new { away = false });
    Check(await WaitFor(() => live.State == LinkState.Offline && live.LastError?.Contains("recusou") == true, 30), $"{T()} a conexão cai e avisa: \"{live.LastError}\"");
    await Admin().PostAsync<RemoteAccessDto>("/api/remote", new { away = true });
    t0 = sw.Elapsed;
    live.RetryNow();
    Check(await WaitFor(() => live.State == LinkState.Online && live.Away, 20), $"{T()} ligado de novo: reconecta ({(sw.Elapsed - t0).TotalSeconds:0.0} s)");

    Console.WriteLine("\n== 6) Widget com o app fechado, fora de casa ==");
    live.Stop();
    var st = await LiveService.CallAnyAsync((api, ct) => api.GetStatusAsync(ct));
    Check(st != null && ConnectionStore.Host == Lan, "widget busca pelo Tailscale e não troca o endereço de casa");
    await live.StartAsync();
    Check(await WaitFor(() => live.State == LinkState.Online && live.Away, 10), $"{T()} abrir o app fora de casa já começa pelo Tailscale");

    Console.WriteLine("\n== 7) Sem o Tailscale, nada vai para um 100.x ==");
    var paired = new List<PairedPc> { new("id:x", pair.Id, "10.255.255.9", Port, Array.Empty<string>(), default, new[] { Ts }) };
    var none = await PcFinder.FindAsync(paired, TimeSpan.FromSeconds(1.5), "id:x", false, default, away: false);
    var some = await PcFinder.FindAsync(paired, TimeSpan.FromSeconds(1.5), "id:x", false, default, away: true);
    Check(none.Count == 0 && some.Count == 1 && some[0].Away, $"busca sem o Tailscale não pergunta no 100.x ({none.Count}); com ele acha ({some.Count})");

    Console.WriteLine("\n== 8) Voltou para casa ==");
    Ip($"addr add {Lan}/32 dev lan0");
    t0 = sw.Elapsed;
    Phone(wifi: true);
    Check(await WaitFor(() => live.State == LinkState.Online && !live.Away && live.Api?.Host == Lan, 20), $"{T()} volta sozinho para o Wi‑Fi de casa ({(sw.Elapsed - t0).TotalSeconds:0.0} s)");
}
finally
{
    live.Stop();
    await Stop();
    Ip($"addr add {Lan}/32 dev lan0");
}

Console.WriteLine(failures == 0 ? "\nTUDO OK" : $"\n{failures} FALHA(S)");
return failures == 0 ? 0 : 1;
