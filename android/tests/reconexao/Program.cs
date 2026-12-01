// Reconexão do app contra o serviço de verdade do programa do PC (versão Linux, com o PC simulado).
// Dois "sistemas" (A e B, cada um com a sua configuração, como o Windows e o Linux do mesmo PC) ligam e
// desligam na mesma porta 5577. O app real (LiveService/ConnectionStore/PcFinder) tem que:
//   - continuar conectado depois de religar o PC, sem pedir o código;
//   - pedir o código só na primeira vez de cada sistema e depois trocar sozinho entre eles;
//   - achar o PC pela identidade quando o IP muda;
//   - transformar pareamento antigo (sem identidade) em pareamento por identidade.
//
// Uso: dotnet run -- PASTA_DO_SIMULADOR CAMINHO/centraldopc-servico
//   (PASTA com pcsys/ do linux/teste/pc-simulado.py; o teste cria A/ e B/ lá dentro)
using System.Diagnostics;
using System.Net;
using System.Text.Json;
using ControleVentoinhasMobile;
using ControleVentoinhasMobile.Services;

string sim = Path.GetFullPath(args.Length > 0 ? args[0] : "/tmp/claude-0/sim");
string exe = args.Length > 1 ? args[1] : "/home/user/Galaxy-S25-Ultra-/linux/Servico/bin/Release/net10.0/centraldopc-servico";
const string Host = "127.0.0.1";
const int Port = 5577;

int failures = 0;
void Check(bool ok, string what) { Console.WriteLine((ok ? "OK    " : "FALHA ") + what); if (!ok) failures++; }

// Na máquina de teste não há broadcast numa rede privada: a busca pergunta também no 127.0.0.1
Discovery.ExtraTargets = new[] { IPAddress.Loopback };

var procs = new Dictionary<string, Process>();
foreach (var sys in new[] { "A", "B" })
{
    var cfg = Path.Combine(sim, sys, "config", "ControleVentoinhas");
    if (Directory.Exists(Path.Combine(sim, sys))) Directory.Delete(Path.Combine(sim, sys), true);
    Directory.CreateDirectory(cfg);
    Directory.CreateDirectory(Path.Combine(sim, sys, "run"));
    File.WriteAllText(Path.Combine(cfg, "config.json"), """{ "RemoteEnabled": true, "RemotePort": 5577 }""");
}

async Task Start(string sys, int port = Port)
{
    var psi = new ProcessStartInfo(exe) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
    psi.Environment["CENTRALDOPC_SYSFS"] = Path.Combine(sim, "pcsys");
    psi.Environment["CENTRALDOPC_RUN"] = Path.Combine(sim, sys, "run");
    psi.Environment["XDG_CONFIG_HOME"] = Path.Combine(sim, sys, "config");
    var p = Process.Start(psi)!;
    p.OutputDataReceived += (_, e) => { };
    p.ErrorDataReceived += (_, e) => { if (e.Data != null) Console.WriteLine($"   [{sys}] {e.Data}"); };
    p.BeginOutputReadLine(); p.BeginErrorReadLine();
    procs[sys] = p;
    for (int i = 0; i < 60; i++)
    {
        try { var info = await new ApiClient(Host, port).GetInfoAsync(); if (info.Id != null) break; } catch { }
        await Task.Delay(250);
    }
}

async Task Stop(string sys)
{
    if (!procs.Remove(sys, out var p)) return;
    try { p.Kill(entireProcessTree: false); } catch { }
    // SIGKILL de propósito: igual a desligar o PC no botão (nada de fechar com calma)
    await p.WaitForExitAsync();
}

async Task<(string Token, string Id, string Os)> Pair(string sys)
{
    var local = JsonDocument.Parse(File.ReadAllText(Path.Combine(sim, sys, "run", "janela.json"))).RootElement;
    var admin = new ApiClient(Host, Port, local.GetProperty("token").GetString());
    var info = await admin.GetAsync<JsonElement>("/api/local/info");
    string code = info.GetProperty("remote").GetProperty("code").GetString()!;
    var r = await new ApiClient(Host, Port).PairAsync(code, "Galaxy S25 Ultra (teste)");
    return (r.Token, r.Id!, r.Os!);
}

async Task<bool> WaitFor(Func<bool> cond, double seconds)
{
    var until = DateTime.UtcNow.AddSeconds(seconds);
    while (DateTime.UtcNow < until) { if (cond()) return true; await Task.Delay(100); }
    return cond();
}

void ResetPhone()
{
    LiveService.Instance.Stop();
    Preferences.Clear();
    SecureStorage.RemoveAll();
    lock (App.Pairings) App.Pairings.Clear();
}

AwayRoute.TestTailscale = () => false;   // sem Tailscale no celular (a máquina de teste pode ter uma placa tailscale0)
var live = LiveService.Instance;
var switched = new List<string>();
live.Switched += m => { lock (switched) switched.Add(m); };
bool Online(string id) => live.State == LinkState.Online && ConnectionStore.CurrentId == id && live.Api?.ServerId == id;
var sw = Stopwatch.StartNew();
string T() => $"{sw.Elapsed.TotalSeconds,5:0.0}s";

try
{
    // ---------- 1) Parear e religar o PC ----------
    Console.WriteLine("\n== 1) Parear no A e religar o PC ==");
    await Start("A");
    var a = await Pair("A");
    Check(a.Id.Length == 16 && a.Os == "Linux", $"pareamento devolve identidade e sistema ({a.Id}, {a.Os})");
    var infoA = await new ApiClient(Host, Port).GetInfoAsync();
    Check(infoA.Id == a.Id, "/api/info tem a mesma identidade");
    await ConnectionStore.SaveAsync(Host, Port, "PC", a.Token, a.Id, a.Os);
    await live.StartAsync();
    Check(await WaitFor(() => Online(a.Id), 15), $"{T()} conecta no A");
    await Stop("A");
    Check(await WaitFor(() => live.State == LinkState.Offline, 15), $"{T()} PC desligado: app fica 'sem conexão'");
    Check(live.LastError?.Contains("Central do PC não atendeu") == true, $"mensagem clara: \"{live.LastError}\"");
    await Start("A");
    var t0 = sw.Elapsed;
    Check(await WaitFor(() => Online(a.Id), 30), $"{T()} PC religado: volta sozinho em {(sw.Elapsed - t0).TotalSeconds:0.0} s");
    Check(App.Pairings.Count == 0, "religar o PC NÃO pede o código de novo");

    // ---------- 2) Windows e Linux no mesmo PC (A e B na mesma porta) ----------
    Console.WriteLine("\n== 2) Outro sistema no mesmo endereço ==");
    await Stop("A");
    await Start("B");
    Check(await WaitFor(() => App.Pairings.Count == 1, 30), $"{T()} B (ainda sem pareamento) pede o código uma vez");
    Check(App.Pairings.FirstOrDefault()?.Contains("ainda não conhece este celular") == true, $"motivo: \"{App.Pairings.FirstOrDefault()}\"");
    Check(live.PairTarget is (Host, Port, _), "pareia com quem está no endereço");
    var b = await Pair("B");
    Check(b.Id != a.Id, "B tem identidade própria");
    await ConnectionStore.SaveAsync(Host, Port, "PC", b.Token, b.Id, b.Os);
    await live.StartAsync();
    Check(await WaitFor(() => Online(b.Id), 15), $"{T()} conecta no B");
    Check(ConnectionStore.SavedPcs().Count == 2, "celular guarda os dois pareamentos (A e B)");

    for (int round = 1; round <= 2; round++)
    {
        await Stop("B"); await Start("A");
        t0 = sw.Elapsed;
        Check(await WaitFor(() => Online(a.Id), 40), $"{T()} rodada {round}: voltou para o A sozinho ({(sw.Elapsed - t0).TotalSeconds:0.0} s)");
        await Stop("A"); await Start("B");
        t0 = sw.Elapsed;
        Check(await WaitFor(() => Online(b.Id), 40), $"{T()} rodada {round}: voltou para o B sozinho ({(sw.Elapsed - t0).TotalSeconds:0.0} s)");
    }
    Check(App.Pairings.Count == 1, $"trocar de sistema não pede o código ({App.Pairings.Count} pedido no total)");
    Check(switched.Count >= 4, $"avisou cada troca ({switched.Count}: \"{switched.LastOrDefault()}\")");

    // Comando com o outro sistema ligado: usa o pareamento dele e repete o comando
    live.Stop();
    await ConnectionStore.SwitchToAsync(ConnectionStore.FindById(a.Id)!);   // app acha que é o A, mas o B está ligado
    await live.StartAsync();
    Check(await WaitFor(() => Online(b.Id), 20), $"{T()} abriu achando que era o A: troca para o B sem pedir código");

    // Widget/atalho com o app fechado
    live.Stop();
    await ConnectionStore.SwitchToAsync(ConnectionStore.FindById(a.Id)!);
    var ws = await LiveService.CallAnyAsync((api, ct) => api.GetStatusAsync(ct));
    Check(ws != null && ConnectionStore.CurrentId == b.Id, "widget com o app fechado: troca para o sistema ligado");

    // ---------- 3) IP mudou ----------
    Console.WriteLine("\n== 3) O IP do PC mudou ==");
    live.Stop();
    await ConnectionStore.SaveAsync("10.255.255.1", Port, "PC", b.Token, b.Id, b.Os);   // endereço velho que não existe mais
    await live.StartAsync();
    t0 = sw.Elapsed;
    Check(await WaitFor(() => Online(b.Id) && ConnectionStore.Host == Host, 40), $"{T()} achou o PC no endereço novo pela identidade ({(sw.Elapsed - t0).TotalSeconds:0.0} s)");
    Check(ConnectionStore.Current?.Hosts?.Contains("10.255.255.1") == true, "guarda o endereço antigo como alternativo");

    // ---------- 4) Pareamento antigo (app 2.9 e programa antigo) ----------
    Console.WriteLine("\n== 4) Pareamento antigo, sem identidade ==");
    ResetPhone();
    await ConnectionStore.SaveAsync(Host, Port, "PC", b.Token);           // como o app 2.9 guardava
    Check(ConnectionStore.CurrentId == null, "começa sem identidade");
    await live.StartAsync();
    Check(await WaitFor(() => Online(b.Id), 15), $"{T()} conecta e passa a valer pela identidade do B");
    Check(ConnectionStore.SavedPcs().Count == 1 && ConnectionStore.SavedPcs()[0].Id == b.Id, "sem pareamento repetido na lista");

    // O token antigo que sobrou no mesmo endereço é do outro sistema: vira o pareamento dele sem pedir código
    ResetPhone();
    await ConnectionStore.SaveAsync(Host, Port, "PC", a.Token);           // antigo: do A
    await ConnectionStore.SaveAsync(Host, Port, "PC", b.Token, b.Id, b.Os); // novo: B
    await Stop("B"); await Start("A");
    await live.StartAsync();
    Check(await WaitFor(() => Online(a.Id), 30), $"{T()} pareamento antigo do A aceito e convertido (sem pedir código)");
    Check(App.Pairings.Count == 0 && ConnectionStore.SavedPcs().All(p => p.Id != null), "lista só com identidades");

    // ---------- 6) Windows e Linux com endereços diferentes ----------
    Console.WriteLine("\n== 6) Os dois sistemas em endereços diferentes ==");
    live.Stop();
    ResetPhone();
    await Stop("A");
    // O B passa a atender em outra porta (como se o Linux pegasse outro IP do roteador)
    var cfgB = Path.Combine(sim, "B", "config", "ControleVentoinhas", "config.json");
    File.WriteAllText(cfgB, File.ReadAllText(cfgB).Replace("\"RemotePort\": 5577", "\"RemotePort\": 5579"));
    await Start("B", 5579);
    await ConnectionStore.SaveAsync(Host, 5579, "PC", b.Token, b.Id, b.Os);
    await Stop("B"); await Start("A");
    await ConnectionStore.SaveAsync(Host, Port, "PC", a.Token, a.Id, a.Os);
    await live.StartAsync();
    Check(await WaitFor(() => Online(a.Id), 15), $"{T()} conecta no A (porta 5577)");
    await Stop("A"); await Start("B", 5579);
    t0 = sw.Elapsed;
    Check(await WaitFor(() => Online(b.Id) && ConnectionStore.Port == 5579, 40), $"{T()} A desligou, B ligou em outro endereço: achou e trocou ({(sw.Elapsed - t0).TotalSeconds:0.0} s)");
    await Stop("B"); await Start("A");
    t0 = sw.Elapsed;
    Check(await WaitFor(() => Online(a.Id) && ConnectionStore.Port == Port, 40), $"{T()} e voltou para o A ({(sw.Elapsed - t0).TotalSeconds:0.0} s)");
    Check(App.Pairings.Count == 0, "sem pedir código");

    // ---------- 7) Celular fora do Wi‑Fi ----------
    Console.WriteLine("\n== 7) Celular fora do Wi‑Fi ==");
    await Stop("A");
    Connectivity.Current.ConnectionProfiles = new[] { ConnectionProfile.Cellular };
    Check(await WaitFor(() => live.State == LinkState.Offline && live.LastError?.Contains("Wi‑Fi de casa") == true, 20), $"{T()} avisa: \"{live.LastError}\"");
    Connectivity.Current.ConnectionProfiles = new[] { ConnectionProfile.WiFi };
    await Start("A");
    t0 = sw.Elapsed;
    Connectivity.Current.Raise();   // Wi‑Fi voltou: tenta na hora
    Check(await WaitFor(() => Online(a.Id), 15), $"{T()} Wi‑Fi voltou: reconecta na hora ({(sw.Elapsed - t0).TotalSeconds:0.0} s)");

    // ---------- 5) PC esqueceu o celular ----------
    Console.WriteLine("\n== 5) PC apagou o pareamento ==");
    live.Stop();
    var localA = JsonDocument.Parse(File.ReadAllText(Path.Combine(sim, "A", "run", "janela.json"))).RootElement;
    var adminA = new ApiClient(Host, Port, localA.GetProperty("token").GetString());
    try { await adminA.PostAsync("/api/local/devices/forget"); } catch (Exception ex) { Console.WriteLine("   (forget: " + ex.Message + ")"); }
    lock (App.Pairings) App.Pairings.Clear();
    await live.StartAsync();
    Check(await WaitFor(() => App.Pairings.Count == 1, 20), $"{T()} pede o código de novo");
    Check(App.Pairings.FirstOrDefault()?.Contains("não reconhece mais") == true, $"motivo: \"{App.Pairings.FirstOrDefault()}\"");
}
finally
{
    live.Stop();
    foreach (var s in procs.Keys.ToList()) await Stop(s);
}

Console.WriteLine(failures == 0 ? "\nTUDO OK" : $"\n{failures} FALHA(S)");
return failures == 0 ? 0 : 1;
