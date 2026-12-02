using Android.Net;
using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using Android.Content;
using Android.Gms.Extensions;
using Android.Gms.Wearable;
using ControleVentoinhasMobile.Services;

namespace CentralRelogio;

/// <summary>Caminho até o PC: pelo celular (Bluetooth, Wear Data Layer) ou direto pelo Wi‑Fi do relógio.</summary>
interface IPcLink
{
    string Name { get; }
    /// <summary>Caminho: bt, cloud (celular fora do alcance do Bluetooth), wifi ou tailscale.</summary>
    string Kind { get; }
    Task<JsonElement> GetAsync(string path);
    Task<JsonElement> PostAsync(string path, object body);
    Task WakeAsync();
}

sealed class UnauthorizedLinkException(string msg) : Exception(msg)
{
    /// <summary>Quem recusou o token (cabeçalhos X-CV-Id e X-CV-Os): o outro sistema do PC responde com outra identidade.</summary>
    public string? ServerId { get; init; }
    public string? ServerOs { get; init; }
}

/// <summary>
/// Pelo celular: manda /cv/req ao WatchBridgeService do app do celular, que chama o PC com o pareamento dele e
/// responde em /cv/resp. Exige o mesmo nome de pacote e a mesma assinatura nos dois apps.
/// </summary>
sealed class PhoneLink : Java.Lang.Object, IPcLink, MessageClient.IOnMessageReceivedListener
{
    const string PathReq = "/cv/req", PathResp = "/cv/resp";
    static PhoneLink? _shared;
    readonly Context _ctx;
    readonly ConcurrentDictionary<string, TaskCompletionSource<JsonElement>> _wait = new();
    bool _listening;
    string? _node;
    long _nodeAt;

    public static PhoneLink Shared(Context ctx) => _shared ??= new PhoneLink(ctx.ApplicationContext!);

    PhoneLink(Context ctx) { _ctx = ctx; }

    public string Name => "celular";
    public string Kind => PcStore.PhoneKind();

    void Start()
    {
        lock (this)
        {
            if (_listening) return;
            WearableClass.GetMessageClient(_ctx).AddListener(this);
            _listening = true;
        }
    }

    public void OnMessageReceived(IMessageEvent e)
    {
        if (e.Path != PathResp || e.GetData() is not { } data) return;
        try
        {
            using var doc = JsonDocument.Parse(data);
            var r = doc.RootElement;
            string id = r.GetProperty("id").GetString() ?? "";
            if (!_wait.TryRemove(id, out var tcs)) return;
            if (r.GetProperty("ok").GetBoolean()) { tcs.TrySetResult(r.GetProperty("b").Clone()); return; }
            string msg = r.TryGetProperty("e", out var ev) ? ev.GetString() ?? "erro" : "erro";
            bool unauth = r.TryGetProperty("unauth", out var u) && u.GetBoolean();
            tcs.TrySetException(unauth ? new UnauthorizedLinkException("O celular perdeu o pareamento com o PC. Pareie de novo no celular.") : new InvalidOperationException(msg));
        }
        catch { }
    }

    /// <summary>Há um celular ligado ao relógio agora?</summary>
    public async Task<string?> NodeAsync()
    {
        var nodes = await WearableClass.GetNodeClient(_ctx).GetConnectedNodes().AsAsync<Android.Runtime.JavaList>();
        string? id = null;
        foreach (var o in nodes)
        {
            if (o is not Java.Lang.Object jo || Android.Runtime.Extensions.JavaCast<INode>(jo) is not { } n) continue;
            id = n.Id;
            PcStore.PhoneNearby = n.IsNearby;
            if (n.IsNearby) break;
        }
        Diag.NodeKnown = true;
        Diag.NodeConnected = id != null;
        return id;
    }

    async Task<JsonElement> SendAsync(object req, string id, int timeoutMs = 12000)
    {
        try { var r = await SendCore(req, id, timeoutMs); Diag.Ok(Kind); return r; }
        catch (UnauthorizedLinkException) { Diag.Fail(Kind, "Celular", "o celular perdeu o pareamento com o PC"); throw; }
        catch (Exception ex) { Diag.Fail(Kind, "Celular", ex); throw; }
    }

    async Task<JsonElement> SendCore(object req, string id, int timeoutMs)
    {
        Start();
        // O nó do celular muda pouco: guarda por 20 s e poupa uma ida ao Google Play Services a cada leitura.
        long now = Java.Lang.JavaSystem.CurrentTimeMillis();
        string? node = _node != null && now - _nodeAt < 20_000 ? _node : null;
        if (node == null) { node = await NodeAsync() ?? throw new InvalidOperationException("O relógio não está ligado ao celular."); _node = node; _nodeAt = now; }
        var tcs = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        _wait[id] = tcs;
        try { await WearableClass.GetMessageClient(_ctx).SendMessage(node, PathReq, Encoding.UTF8.GetBytes(JsonSerializer.Serialize(req))).AsAsync<Java.Lang.Object>(); }
        catch { _node = null; _wait.TryRemove(id, out _); throw; }
        if (await Task.WhenAny(tcs.Task, Task.Delay(timeoutMs)) != tcs.Task)
        {
            _wait.TryRemove(id, out _);
            throw new TimeoutException("O celular não respondeu. Veja se o app Central do PC está instalado nele (2.26 ou mais novo).");
        }
        var res = await tcs.Task;
        PcStore.Channel = PcStore.PhoneKind();
        return res;
    }

    static string NewId() => Guid.NewGuid().ToString("N")[..12];

    public Task<JsonElement> GetAsync(string path) { var id = NewId(); return SendAsync(new { id, m = "GET", p = path }, id); }
    public Task<JsonElement> PostAsync(string path, object body) { var id = NewId(); return SendAsync(new { id, m = "POST", p = path, b = body }, id); }
    public async Task WakeAsync() { var id = NewId(); await SendAsync(new { id, wol = true }, id); }
}

/// <summary>Direto pelo Wi‑Fi do relógio, com o pareamento por código do próprio relógio.</summary>
sealed class DirectLink(Context ctx, string host, int port, string token, string? sysId = null) : IPcLink
{
    ApiClient _api = new(host, port, token);

    public string Name => PcStore.DirectKind(host) == "tailscale" ? "Tailscale" : "Wi‑Fi do relógio";
    public string Kind => PcStore.DirectKind(host);

    static readonly SemaphoreSlim Gate = new(1, 1);

    async Task<JsonElement> Run(Func<CancellationToken, Task<JsonElement>> call)
    {
        try { var r = await RunCore(call); Remember(); Diag.Ok(Kind); return r; }
        catch (UnauthorizedLinkException ex) when (SwitchSystem(ex))
        {
            // Era o outro sistema do PC (Windows ↔ Debian): o relógio já tem o pareamento dele e tenta de novo com ele.
            try { var r = await RunCore(call); Remember(); Diag.Ok(Kind); return r; }
            catch (Exception ex2) { Diag.Fail(Kind, Name, ex2); throw; }
        }
        catch (UnauthorizedLinkException ex)
        {
            Diag.Fail(Kind, Name, "o PC recusou o token (401): pareie de novo");
            var p = PcStore.P(ctx);
            if (ex.ServerId != null && p.GetString("pc_id", null) is { } cur && cur != ex.ServerId)
                throw new UnauthorizedLinkException($"O PC voltou em outro sistema ({(ex.ServerOs ?? "outro")}). Pareie o relógio com ele em Ajustes › Parear.") { ServerId = ex.ServerId, ServerOs = ex.ServerOs };
            throw;
        }
        catch (Exception ex) { Diag.Fail(Kind, Name, ex); throw; }
    }

    /// <summary>
    /// Windows e Debian do mesmo PC têm identidade e pareamento próprios (X-CV-Id). O relógio guarda um token por identidade
    /// (tok_ID): se o 401 veio de outro sistema que ele já conhece, troca o token e a identidade em uso.
    /// </summary>
    bool SwitchSystem(UnauthorizedLinkException ex)
    {
        if (ex.ServerId == null) return false;
        var p = PcStore.P(ctx);
        if (p.GetString("pc_id", null) == ex.ServerId) return false;
        if (p.GetString("tok_" + ex.ServerId, null) is not { Length: > 0 } tok) return false;
        p.Edit()!.PutString("token", tok)!.PutString("pc_id", ex.ServerId)!.Apply();
        _api = new ApiClient(host, port, tok);
        return true;
    }

    /// <summary>Primeiro sucesso de um pareamento antigo (sem identidade): guarda de quem é o token que valeu.</summary>
    void Remember()
    {
        var id = _api.ServerId ?? sysId;
        if (id == null) return;
        var p = PcStore.P(ctx);
        var cur = p.GetString("pc_id", null);
        if (cur == null) p.Edit()!.PutString("pc_id", id)!.PutString("tok_" + id, _api.Token)!.Apply();
        // Respondeu o sistema que não era o "atual" (o PC reiniciou no outro): passa a ser o atual.
        else if (cur != id && p.GetString("tok_" + id, null) == _api.Token) p.Edit()!.PutString("pc_id", id)!.PutString("token", _api.Token)!.Apply();
    }

    async Task<JsonElement> RunCore(Func<CancellationToken, Task<JsonElement>> call)
    {
        if (PcStore.DirectKind(host) == "tailscale") return await RunTailscale(call);
        await PcStore.WifiReadyAsync(ctx, 3000);
        try
        {
            using var cts = new CancellationTokenSource(8000);
            var r = await call(cts.Token);
            PcStore.Channel = "wifi";
            return r;
        }
        catch (ApiException ex) when (ex.Unauthorized) { throw new UnauthorizedLinkException("O PC não reconhece mais o relógio. Pareie de novo.") { ServerId = ex.ServerId, ServerOs = ex.ServerOs }; }
        finally { PcStore.ReleaseWifi(); }
    }

    /// <summary>
    /// Tailscale pelo 4G: pede a rede móvel e amarra o app ao túnel VPN (a rede VPN que o Android enxerga) só durante o pedido,
    /// para o tráfego não ficar na interface antiga (Bluetooth ou Wi‑Fi) nem fora do túnel. Um pedido por vez (Gate), porque
    /// a amarra vale para o app inteiro; ao terminar volta ao que estava (o Wi‑Fi do relógio, se preso, ou a rede padrão).
    /// </summary>
    Task<JsonElement> RunTailscale(Func<CancellationToken, Task<JsonElement>> call) => OnTailscale(ctx, async vpn =>
    {
        try
        {
            using var cts = new CancellationTokenSource(6500);
            var r = await call(cts.Token);
            PcStore.Channel = "tailscale";
            return r;
        }
        catch (ApiException ex) when (ex.Unauthorized) { throw new UnauthorizedLinkException("O PC não reconhece mais o relógio. Pareie de novo.") { ServerId = ex.ServerId, ServerOs = ex.ServerOs }; }
        catch (ApiException ex) when (vpn == null && ex.Status == null)
        {
            throw new ApiException(null, ex.Message + " (o Android não enxerga o túnel VPN do Tailscale no relógio)") { Failure = ex.Failure };
        }
    });

    /// <summary>
    /// Roda <paramref name="call"/> pelo túnel do Tailscale: pede a rede móvel e amarra o app à rede VPN que o Android enxerga só durante
    /// o pedido (um por vez, por causa do Gate); ao terminar volta ao que estava. Serve às leituras e ao pareamento "Pelo Tailscale".
    /// </summary>
    public static async Task<T> OnTailscale<T>(Context ctx, Func<Network?, Task<T>> call)
    {
        await Gate.WaitAsync();
        try
        {
            await PcStore.CellularReadyAsync(ctx, 2500);
            var vpn = Diag.VpnNetwork(ctx);
            PcStore.BindTo(ctx, vpn);
            try { return await call(vpn); }
            finally { PcStore.BindTo(ctx, PcStore.WifiNet); }
        }
        finally { Gate.Release(); }
    }

    public Task<JsonElement> GetAsync(string path) => Run(ct => _api.GetAsync<JsonElement>(path, ct));
    public Task<JsonElement> PostAsync(string path, object body) => Run(ct => _api.PostAsync<JsonElement>(path, body, ct));

    public Task WakeAsync()
    {
        var p = PcStore.P(ctx);
        var mac = p.GetString("mac", null);
        if (!WakeOnLan.TryParseMac(mac, out _)) throw new InvalidOperationException("Ainda não sei a placa de rede do PC. Abra o relógio uma vez com o PC ligado.");
        return WakeOnLan.SendAsync(mac!, p.GetString("bcast", null));
    }
}

/// <summary>
/// Saúde de cada caminho. Um caminho que falha entra em recuperação: sai da frente da fila e é testado em segundo
/// plano com espera crescente (3 s, 6 s, 12 s, e assim por diante até 12 s); quando responde, volta ao seu lugar.
/// </summary>
static class PathHealth
{
    static readonly Dictionary<string, (int Fails, long Until, bool Probing)> H = new();
    static long Now => Java.Lang.JavaSystem.CurrentTimeMillis();

    public static bool Healthy(string kind) { lock (H) return !H.TryGetValue(kind, out var h) || h.Fails == 0; }

    public static void Ok(string kind) { lock (H) H.Remove(kind); }

    public static void Fail(string kind)
    {
        lock (H)
        {
            H.TryGetValue(kind, out var h);
            int f = h.Fails + 1;
            H[kind] = (f, Now + Math.Min(3000L << Math.Min(f - 1, 2), 12000), false);
        }
    }

    /// <summary>O Bluetooth voltou (ou o celular apareceu): esquece as falhas dos caminhos do celular.</summary>
    public static void Reset(params string[] kinds) { lock (H) foreach (var k in kinds) H.Remove(k); }

    /// <summary>Caminho em recuperação cuja espera acabou e que ainda não está sendo testado: quem pegar testa.</summary>
    public static bool TryStartProbe(string kind)
    {
        lock (H)
        {
            if (!H.TryGetValue(kind, out var h) || h.Fails == 0 || h.Probing || h.Until > Now) return false;
            H[kind] = (h.Fails, h.Until, true);
            return true;
        }
    }
}

/// <summary>
/// Modo "auto" (padrão): escolhe o melhor caminho vivo, na ordem BT • Celular → Wi‑Fi Local → Tailscale. Se o celular
/// está fora do alcance do Bluetooth (ou o Bluetooth está desligado) a conversa seria pela nuvem do Google, que é lenta:
/// então os caminhos diretos vão na frente e a nuvem fica de último recurso. Cada tentativa tem tempo curto; quem
/// falha sai da fila e é testado em segundo plano até voltar (PathHealth).
/// </summary>
sealed class AutoLink(IPcLink? phone, IReadOnlyList<IPcLink> directs) : IPcLink
{
    public string Name => PcStore.Channel == "" ? (phone ?? directs[0]).Name : PcStore.Channel;
    public string Kind => PcStore.Channel;

    List<IPcLink> Order()
    {
        var l = new List<IPcLink>();
        bool bt = phone != null && PcStore.PhoneKind() == "bt";
        if (phone != null && bt) l.Add(phone);
        l.AddRange(directs);
        if (phone != null && !bt) l.Add(phone);
        return l;
    }

    async Task<T> Try<T>(Func<IPcLink, Task<T>> f, bool post)
    {
        var order = Order();
        if (order.Count == 1) return await f(order[0]);
        // Longe do celular (a conversa pela nuvem do Google é lenta e às vezes é a única que vale, com o PC fora de casa) e só leitura:
        // os caminhos diretos e a nuvem correm juntos e vale quem responder primeiro. Comando (POST) nunca corre em dobro.
        if (!post && phone != null && PcStore.PhoneKind() != "bt" && directs.Count > 0) return await Race(f);
        return await Chain(order, f, post);
    }

    /// <summary>Dois grupos ao mesmo tempo: os diretos (um depois do outro, por causa da rede amarrada) e o celular pela nuvem.</summary>
    async Task<T> Race<T>(Func<IPcLink, Task<T>> f)
    {
        var a = Chain(directs.ToList(), f, false);
        var b = Chain(new List<IPcLink> { phone! }, f, false);
        var first = await Task.WhenAny(a, b);
        var other = first == a ? b : a;
        Exception e1;
        try { var r = await first; Quiet(other); return r; }
        catch (Exception ex) { e1 = ex; }
        try { return await other; }
        catch (Exception e2) { throw e1 is UnauthorizedLinkException ? e1 : e2; }
    }

    async Task<T> Chain<T>(List<IPcLink> order, Func<IPcLink, Task<T>> f, bool post)
    {
        // Caminhos em recuperação: se a espera acabou, testa em segundo plano (não atrasa quem está esperando resposta).
        foreach (var l in order)
            if (!PathHealth.Healthy(l.Kind) && PathHealth.TryStartProbe(l.Kind)) _ = Probe(l);
        Exception? last = null;
        foreach (var l in order.Where(x => PathHealth.Healthy(x.Kind)).Concat(order.Where(x => !PathHealth.Healthy(x.Kind))))
        {
            try
            {
                var t = f(l);
                int ms = TimeoutFor(l, post);
                if (await Task.WhenAny(t, Task.Delay(ms)) != t) { Quiet(t); throw new TimeoutException($"Timeout: {l.Name} não respondeu em {ms / 1000.0:0.#} s"); }
                var r = await t;
                PathHealth.Ok(l.Kind);
                return r;
            }
            catch (UnauthorizedLinkException) { throw; }
            catch (Exception ex) { PathHealth.Fail(l.Kind); last = ex; }
        }
        throw last ?? new InvalidOperationException("Sem caminho até o PC.");
    }

    static async Task Probe(IPcLink l)
    {
        try
        {
            var t = l.GetAsync("/api/status");
            if (await Task.WhenAny(t, Task.Delay(TimeoutFor(l, false))) == t) { await t; PathHealth.Ok(l.Kind); return; }
            Quiet(t);
        }
        catch (UnauthorizedLinkException) { PathHealth.Ok(l.Kind); return; } // chegou: o caminho vive, só o pareamento é que não vale
        catch { }
        PathHealth.Fail(l.Kind);
    }

    static void Quiet(Task t) => t.ContinueWith(x => { _ = x.Exception; }, TaskContinuationOptions.OnlyOnFaulted);

    /// <summary>
    /// Tempo de cada caminho: o Bluetooth responde rápido; o Wi‑Fi precisa acordar o rádio; o Tailscale pelo 4G precisa ligar a
    /// rede móvel e fechar o túnel (pode levar alguns segundos na primeira vez), então não pode ter o mesmo prazo curto.
    /// </summary>
    static int TimeoutFor(IPcLink l, bool post) => post ? 9000 : l.Kind switch
    {
        "tailscale" => 7000, "wifi" => 4500, "cloud" => 9000, _ => PcStore.TileLive ? 2000 : 3500,
    };

    public Task<JsonElement> GetAsync(string path) => Try(l => l.GetAsync(path), false);
    public Task<JsonElement> PostAsync(string path, object body) => Try(l => l.PostAsync(path, body), true);
    public Task WakeAsync() => Try(async l => { await l.WakeAsync(); return 0; }, true);
}
