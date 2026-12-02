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
    Task<JsonElement> GetAsync(string path);
    Task<JsonElement> PostAsync(string path, object body);
    Task WakeAsync();
}

sealed class UnauthorizedLinkException(string msg) : Exception(msg);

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
            if (n.IsNearby) break;
        }
        return id;
    }

    async Task<JsonElement> SendAsync(object req, string id, int timeoutMs = 12000)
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
        PcStore.Channel = "bt";
        return res;
    }

    static string NewId() => Guid.NewGuid().ToString("N")[..12];

    public Task<JsonElement> GetAsync(string path) { var id = NewId(); return SendAsync(new { id, m = "GET", p = path }, id); }
    public Task<JsonElement> PostAsync(string path, object body) { var id = NewId(); return SendAsync(new { id, m = "POST", p = path, b = body }, id); }
    public async Task WakeAsync() { var id = NewId(); await SendAsync(new { id, wol = true }, id); }
}

/// <summary>Direto pelo Wi‑Fi do relógio, com o pareamento por código do próprio relógio.</summary>
sealed class DirectLink(Context ctx, string host, int port, string token) : IPcLink
{
    readonly ApiClient _api = new(host, port, token);

    public string Name => "Wi‑Fi do relógio";

    async Task<JsonElement> Run(Func<CancellationToken, Task<JsonElement>> call)
    {
        await PcStore.WifiReadyAsync(ctx, 3000);
        try
        {
            using var cts = new CancellationTokenSource(8000);
            var r = await call(cts.Token);
            PcStore.Channel = PcStore.DirectKind(host);
            return r;
        }
        catch (ApiException ex) when (ex.Unauthorized) { throw new UnauthorizedLinkException("O PC não reconhece mais o relógio. Pareie de novo."); }
        finally { PcStore.ReleaseWifi(); }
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
/// Modo "auto" (padrão): tenta pelo celular e, se ele não estiver por perto ou não responder, vai direto pelo Wi‑Fi
/// (quando o relógio também foi pareado por código). Lembra o caminho que deu certo por 2 min.
/// </summary>
sealed class AutoLink(IPcLink phone, IPcLink? direct) : IPcLink
{
    static string _last = "";
    static long _lastAt;

    public string Name => _last == "" ? phone.Name : _last;

    /// <summary>Bloco à vista: o celular tem 2 s; passou disso, o Wi‑Fi direto entra na corrida e vale quem responder primeiro.</summary>
    const int LivePhoneMs = 2000;

    async Task<T> Try<T>(Func<IPcLink, Task<T>> f)
    {
        if (direct == null) return await f(phone);
        bool directFirst = _last == direct.Name && Java.Lang.JavaSystem.CurrentTimeMillis() - _lastAt < 120_000;
        var (a, b) = directFirst ? (direct, phone) : (phone, direct);
        if (PcStore.TileLive && !directFirst)
        {
            var ta = f(a);
            if (await Task.WhenAny(ta, Task.Delay(LivePhoneMs)) == ta)
            {
                try { var r0 = await ta; Mark(a); return r0; }
                catch (UnauthorizedLinkException) { throw; }
                catch { var r1 = await f(b); Mark(b); return r1; }
            }
            var tb = f(b);
            var first = await Task.WhenAny(ta, tb);
            var other = first == ta ? tb : ta;
            try { var r = await first; Mark(first == ta ? a : b); Quiet(other); return r; }
            catch (UnauthorizedLinkException) { Quiet(other); throw; }
            catch { var r = await other; Mark(first == ta ? b : a); return r; }
        }
        try { var r = await f(a); Mark(a); return r; }
        catch (UnauthorizedLinkException) { throw; }
        catch
        {
            var r = await f(b);
            Mark(b);
            return r;
        }
    }

    /// <summary>A resposta que chegou depois da vencedora é descartada sem estourar erro não observado.</summary>
    static void Quiet<T>(Task<T> t) => t.ContinueWith(x => { _ = x.Exception; }, TaskContinuationOptions.OnlyOnFaulted);

    static void Mark(IPcLink l) { _last = l.Name; _lastAt = Java.Lang.JavaSystem.CurrentTimeMillis(); }

    public Task<JsonElement> GetAsync(string path) => Try(l => l.GetAsync(path));
    public Task<JsonElement> PostAsync(string path, object body) => Try(l => l.PostAsync(path, body));
    public Task WakeAsync() => Try(async l => { await l.WakeAsync(); return 0; });
}
