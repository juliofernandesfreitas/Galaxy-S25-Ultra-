// Pacote 2.29: fila de comandos sem sinal, esperar o PC (reiniciar/ligar), Wake-on-LAN pelo PcId e QR de visita.
// Roda sem celular nem PC: o "PC" é um HttpListener dentro do teste.
using System.Net;
using System.Text;
using ControleVentoinhasMobile.Services;

int failures = 0;
void Check(bool ok, string what) { Console.WriteLine((ok ? "OK    " : "FALHA ") + what); if (!ok) failures++; }

// ---- Fila de comandos ----
var t0 = new DateTime(2026, 12, 2, 10, 0, 0);
CommandQueue.Clear();
CommandQueue.ExpireMinutes = 30;
Check(CommandQueue.TryEnqueue("profile", "Silencioso", t0), "fila: aceita troca de perfil");
Check(!CommandQueue.TryEnqueue("shutdown", "", t0) && !CommandQueue.TryEnqueue("restart", "x", t0) && !CommandQueue.TryEnqueue("bootswitch", "linux", t0) && !CommandQueue.TryEnqueue("overclock", "x", t0),
    "fila: desligar, reiniciar, trocar de sistema e overclock nunca entram");
Check(!CommandQueue.TryEnqueue("profile", "  ", t0), "fila: perfil vazio recusado");
CommandQueue.TryEnqueue("profile", "Desempenho", t0.AddMinutes(1));
var items = CommandQueue.Items();
Check(items.Count == 1 && items[0].Arg == "Desempenho" && items[0].Expires == t0.AddMinutes(31), "fila: vale o último perfil pedido e vence em 30 min");
Check(CommandQueue.Prune(t0.AddMinutes(30)).Count == 1 && CommandQueue.Prune(t0.AddMinutes(32)).Count == 0 && CommandQueue.Items().Count == 0, "fila: vencido sai da fila");
CommandQueue.ExpireMinutes = 0;
Check(!CommandQueue.TryEnqueue("profile", "Silencioso", t0), "fila desligada (0 min): nada é guardado");
CommandQueue.ExpireMinutes = 30;
Check(CommandQueue.Describe(0) == "Desligada" && CommandQueue.Describe(15) == "15 min" && CommandQueue.Describe(240) == "4 h", "fila: textos das opções");

// ---- Disparo ao voltar: "PC" de mentira que aceita POST /api/profile ----
var posted = new List<string>();
using var http = new HttpListener();
http.Prefixes.Add("http://127.0.0.1:5987/");
http.Start();
_ = Task.Run(async () =>
{
    while (http.IsListening)
    {
        try
        {
            var c = await http.GetContextAsync();
            string body = await new StreamReader(c.Request.InputStream).ReadToEndAsync();
            posted.Add(c.Request.HttpMethod + " " + c.Request.Url!.AbsolutePath + " " + body);
            bool bad = body.Contains("Inexistente");
            c.Response.StatusCode = bad ? 404 : 200;
            c.Response.ContentType = "application/json";
            var bytes = Encoding.UTF8.GetBytes(bad ? """{"error":"Perfil não existe"}""" : """{"app":"ControleVentoinhas","name":"FREITAS04","activeProfile":"Silencioso","profiles":["Silencioso"],"os":"windows"}""");
            await c.Response.OutputStream.WriteAsync(bytes);
            c.Response.Close();
        }
        catch { }
    }
});
var api = new ApiClient("127.0.0.1", 5987, "tok");
CommandQueue.TryEnqueue("profile", "Silencioso");
var st = await CommandQueue.FlushAsync(api);
Check(st?.ActiveProfile == "Silencioso" && posted.Count == 1 && posted[0].StartsWith("POST /api/profile") && posted[0].Contains("Silencioso"), "fila: ao voltar, troca o perfil no PC");
Check(CommandQueue.Items().Count == 0, "fila: esvazia depois de disparar");
CommandQueue.TryEnqueue("profile", "Inexistente");
await CommandQueue.FlushAsync(api);
lock (AlertMonitor.Notices) Check(AlertMonitor.Notices.Any(n => n.Contains("Não deu para trocar para Inexistente")), "fila: perfil que o PC não tem vira aviso (sem travar)");
CommandQueue.TryEnqueue("profile", "Silencioso", DateTime.Now.AddHours(-2));   // venceu faz tempo
posted.Clear();
await CommandQueue.FlushAsync(api);
Check(posted.Count == 0, "fila: comando vencido não é enviado");
http.Stop();

// ---- Esperando o PC (reiniciar no outro sistema / ligar pela rede) ----
Preferences.Clear();
ConnectionStore.Forget();
Check(!BootSwitch.Active && BootSwitch.Message == null, "espera: nada pendente no começo");
BootSwitch.Begin("linux");
Check(BootSwitch.Active && BootSwitch.Waiting == "linux" && BootSwitch.TargetName("linux") == "Debian 13" && BootSwitch.TargetName("windows") == "Windows", "espera: reiniciar no Linux espera o Debian 13");
Check(BootSwitch.OnStatus(new StatusDto { Os = "windows" }) == null && BootSwitch.Active, "espera: ainda no Windows, continua esperando");
Check(BootSwitch.OnStatus(new StatusDto { Os = "linux" }) is { } up && up.Contains("Debian 13") && !BootSwitch.Active, "espera: subiu no Debian 13, avisa e para");
BootSwitch.BeginWake();
Check(BootSwitch.WakeWaiting && BootSwitch.Active && BootSwitch.Message!.StartsWith("Ligando"), "ligar: espera o PC responder");
Check(BootSwitch.OnStatus(new StatusDto { Os = "windows" }) is { } on && on.EndsWith("ligou no Windows") && !BootSwitch.Active, "ligar: avisa qual sistema subiu (Windows)");
BootSwitch.BeginWake();
Check(BootSwitch.OnStatus(new StatusDto()) is { } on2 && on2.EndsWith("ligou"), "ligar: servidor antigo (sem os) avisa só que ligou");
Check(BootSwitch.ButtonText("windows") == "Reiniciar no Linux" && BootSwitch.ButtonText("linux") == "Reiniciar no Windows", "botão: o outro sistema");

// ---- Wake-on-LAN: a placa de rede é a mesma nos dois sistemas do PC (pcId) ----
Preferences.Clear();
await ConnectionStore.SaveAsync("192.168.0.15", 5577, "FREITAS04", "tokW", "idwindows0000001", "Windows", "pc0123456789abcd");
await ConnectionStore.SaveAsync("192.168.0.15", 5577, "fernandes", "tokL", "iddebian00000001", "Linux", "pc0123456789abcd");
Check(ConnectionStore.WakeTarget() == null, "wol: sem MAC ainda, nada para ligar");
ConnectionStore.UpdateCurrent(p => { p.Mac = "AA:BB:CC:DD:EE:FF"; p.Broadcast = "192.168.0.255"; });
var w = ConnectionStore.WakeTarget();
Check(w?.Mac == "AA:BB:CC:DD:EE:FF", "wol: MAC aprendido no Debian");
await ConnectionStore.SwitchToAsync(ConnectionStore.FindById("idwindows0000001")!);
Check(ConnectionStore.CurrentId == "idwindows0000001" && ConnectionStore.WakeTarget()?.Mac == "AA:BB:CC:DD:EE:FF" && ConnectionStore.Current?.Mac == "AA:BB:CC:DD:EE:FF",
    "wol: o Windows usa o MAC aprendido no Debian (mesmo pcId)");
Check(ConnectionStore.SameComputer(ConnectionStore.Current!).Count == 2, "pcId: os dois sistemas aparecem como o mesmo computador");
await ConnectionStore.SaveAsync("10.0.0.9", 5577, "OUTRO", "tok3", "idoutropc0000001", "Windows", "pcffffffffffffff");
Check(ConnectionStore.SameComputer(ConnectionStore.Current!).Count == 1 && ConnectionStore.WakeTarget() == null, "pcId: outro computador não empresta o MAC");

// ---- Visita por QR ----
const string link = "cventoinhas://guest?hosts=192.168.0.15,100.101.102.103&port=5577&token=abcDEF123456789&name=FREITAS04&id=idwindows0000001&os=Windows&pc=pc0123456789abcd&exp=1796200000&visit=Visita%20Ana";
Check(QrPairing.TryParseGuest(link, out var g) && g.Hosts.Count == 2 && g.Token == "abcDEF123456789" && g.Visit == "Visita Ana" && g.PcId == "pc0123456789abcd" && g.Expires != null && g.Id == "idwindows0000001",
    "QR de visita: lê endereços, token, nome, identidade e validade");
Check(!QrPairing.TryParseGuest("cventoinhas://guest?hosts=192.168.0.15&token=x", out _), "QR de visita: token curto recusado");
Check(!QrPairing.TryParseGuest("cventoinhas://guest?token=abcDEF123456789", out _), "QR de visita: sem endereço recusado");
Check(!QrPairing.TryParseGuest("cventoinhas://pair?hosts=192.168.0.15&code=123456", out _) && !QrPairing.TryParse(link, out _), "QR: pareamento e visita não se misturam");

// ---- Desempenho Plus: ordem, ocultar, cartão/texto ----
{
    var ids = new[] { "cpu", "gpu", "ram", "temp:virtual:cpu", "chart" };
    var d = DashLayout.Parse(null);
    d.Sync(ids);
    Check(d.Items.Select(i => i.Id).SequenceEqual(ids) && d.Items.Where(i => i.Card).Select(i => i.Id).SequenceEqual(new[] { "cpu", "gpu", "chart" }), "painel: ordem e formatos de fábrica");
    d.Move("temp:virtual:cpu", -1, new[] { "cpu", "gpu", "temp:virtual:cpu" });
    Check(d.Items.Select(i => i.Id).SequenceEqual(new[] { "cpu", "temp:virtual:cpu", "gpu", "ram", "chart" }), "painel: subir pula o item que não está na tela");
    Check(!d.Move("cpu", -1, ids) && !d.Move("chart", 1, ids), "painel: não passa das pontas");
    d.Find("gpu")!.Hidden = true;
    d.Find("ram")!.Card = true;
    var r = DashLayout.Parse(d.Serialize());
    Check(r.Items.Select(i => (i.Id, i.Hidden, i.Card)).SequenceEqual(d.Items.Select(i => (i.Id, i.Hidden, i.Card))), "painel: salva e lê igual");
    r.Sync(new[] { "cpu", "fan:1", "gpu", "ram", "temp:virtual:cpu", "chart" });
    Check(r.Items.Select(i => i.Id).ToList().IndexOf("fan:1") == 1 && !r.Find("fan:1")!.Card, "painel: item novo entra depois do vizinho");
    r.SetAll(true);
    r.Sync(new[] { "cpu", "disk:a" });
    Check(r.Items.All(i => i.Card), "painel: tudo em cartões vale também para item novo");
    Check(DashLayout.Parse(r.Serialize()).AllCards == true, "painel: a escolha de todos fica salva");
    Check(DashLayout.Parse("lixo\n\t\n\tx").Items.Count == 0, "painel: texto estragado não derruba");
}

Console.WriteLine(failures == 0 ? "TUDO OK" : $"{failures} FALHA(S)");
return failures;
