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
        string node = await NodeAsync() ?? throw new InvalidOperationException("O relógio não está ligado ao celular.");
        var tcs = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        _wait[id] = tcs;
        await WearableClass.GetMessageClient(_ctx).SendMessage(node, PathReq, Encoding.UTF8.GetBytes(JsonSerializer.Serialize(req))).AsAsync<Java.Lang.Object>();
        if (await Task.WhenAny(tcs.Task, Task.Delay(timeoutMs)) != tcs.Task)
        {
            _wait.TryRemove(id, out _);
            throw new TimeoutException("O celular não respondeu. Veja se o app Central do PC está instalado nele (2.26 ou mais novo).");
        }
        return await tcs.Task;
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
            return await call(cts.Token);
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

    async Task<T> Try<T>(Func<IPcLink, Task<T>> f)
    {
        if (direct == null) return await f(phone);
        bool directFirst = _last == direct.Name && Java.Lang.JavaSystem.CurrentTimeMillis() - _lastAt < 120_000;
        var (a, b) = directFirst ? (direct, phone) : (phone, direct);
        try { var r = await f(a); Mark(a); return r; }
        catch (UnauthorizedLinkException) { throw; }
        catch
        {
            var r = await f(b);
            Mark(b);
            return r;
        }
    }

    static void Mark(IPcLink l) { _last = l.Name; _lastAt = Java.Lang.JavaSystem.CurrentTimeMillis(); }

    public Task<JsonElement> GetAsync(string path) => Try(l => l.GetAsync(path));
    public Task<JsonElement> PostAsync(string path, object body) => Try(l => l.PostAsync(path, body));
    public Task WakeAsync() => Try(async l => { await l.WakeAsync(); return 0; });
}
