using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Unicode;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Channels;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace ControleVentoinhas;

// ---------- Formato do JSON enviado ao celular ----------

public record TempDto(string Id, string Label, float? Value);

public record FanDto(string Id, string Name, bool IsGpu, float? Rpm, float? Applied,
    FanMode Mode, float ManualPercent, string Status, bool Alert);

public record StatusDto(string App, string Version, string Name, bool SafetyActive, bool Paused,
    string ActiveProfile, List<string> Profiles, List<TempDto> Temps, List<FanDto> Fans);

record PairRequest(string? Code, string? Device);
record NameRequest(string? Name);
record PauseRequest(bool Paused);
record ModeRequest(string? Mode, float? ManualPercent);

/// <summary>Ações que mexem na janela; sempre chamadas na thread da interface.</summary>
public interface IRemoteHost
{
    bool SetProfile(string name);
    void SetPaused(bool paused);
    bool SetFanMode(string fanId, FanMode mode, float? manualPercent);
}

/// <summary>
/// Servidor HTTP + WebSocket na rede local para o app do celular.
/// Toda leitura/escrita de AppConfig e HardwareService acontece na thread da interface
/// (via SynchronizationContext); o servidor só guarda o último estado publicado.
/// </summary>
public sealed class RemoteServer : IDisposable
{
    public const string AppId = "ControleVentoinhas";
    const string FirewallRule = "Controle de Ventoinhas (celular)";
    const int MaxFailures = 5;
    static readonly TimeSpan LockTime = TimeSpan.FromSeconds(60);

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.All), // acentos sem \u00E3
    };

    readonly AppConfig _cfg;
    readonly HardwareService _hw;
    readonly IRemoteHost _host;
    readonly Action _save;
    readonly SynchronizationContext _ui;
    readonly SemaphoreSlim _gate = new(1, 1);
    readonly ConcurrentDictionary<WsClient, byte> _clients = new();
    readonly ConcurrentDictionary<IPAddress, (int Fails, DateTime Until)> _failures = new();

    WebApplication? _app;
    CancellationTokenSource? _stopping;
    Task? _discovery;
    volatile HashSet<string> _tokenHashes = new();
    volatile StatusDto? _last;
    volatile string? _lastMessage;
    volatile string _code = "";

    public static string Version => Application.ProductVersion.Split('+')[0];
    public static string PcName => Environment.MachineName;

    public bool IsRunning => _app != null;
    public int Port { get; private set; }
    public string? LastError { get; private set; }
    public string PairingCode => _code;
    public int ClientCount => _clients.Count;

    /// <summary>Disparado na thread da interface quando algo que a tela mostra mudou.</summary>
    public event Action? StateChanged;

    /// <param name="save">Agenda a gravação do config.json (chamado na thread da interface).</param>
    public RemoteServer(AppConfig cfg, HardwareService hw, IRemoteHost host, Action save)
    {
        _cfg = cfg; _hw = hw; _host = host; _save = save;
        // Criado na thread da interface: os comandos do celular são executados nela.
        _ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
        NewPairingCode();
        ReloadTokens();
    }

    // ================= Ligar / desligar =================

    public async Task StartAsync()
    {
        await _gate.WaitAsync();
        try
        {
            if (_app != null) return;
            LastError = null;
            int port = _cfg.RemotePort;
            var stopping = new CancellationTokenSource();
            try
            {
                var app = Build(port, stopping.Token);
                await app.StartAsync();
                _app = app; _stopping = stopping; Port = port;
                _discovery = Task.Run(() => DiscoveryLoop(port + 1, stopping.Token));
                _ = Task.Run(() => OpenFirewall(port));
            }
            catch (Exception ex)
            {
                stopping.Dispose();
                LastError = ex is IOException || ex.InnerException is SocketException
                    ? $"A porta {port} já está em uso por outro programa. Escolha outra."
                    : ex.Message;
            }
        }
        finally { _gate.Release(); RaiseChanged(); }
    }

    public async Task StopAsync()
    {
        await _gate.WaitAsync();
        try
        {
            if (_app == null) return;
            var app = _app; _app = null;
            _stopping?.Cancel();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            try { await app.StopAsync(timeout.Token); } catch { }
            try { await app.DisposeAsync(); } catch { }
            if (_discovery != null) try { await _discovery.WaitAsync(TimeSpan.FromSeconds(1)); } catch { }
            _stopping?.Dispose(); _stopping = null; _discovery = null;
            _clients.Clear();
        }
        finally { _gate.Release(); RaiseChanged(); }
    }

    public async Task RestartAsync() { await StopAsync(); await StartAsync(); }

    public void Dispose()
    {
        // Saída do programa: não espera os clientes (o processo vai acabar).
        _stopping?.Cancel();
        var app = _app; _app = null;
        if (app != null) _ = app.StopAsync(new CancellationTokenSource(TimeSpan.FromSeconds(1)).Token);
    }

    // ================= Pareamento =================

    /// <summary>Gera um novo código de 6 dígitos (o anterior para de valer).</summary>
    public void NewPairingCode()
    {
        _code = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");
        RaiseChanged();
    }

    /// <summary>Esquece todos os celulares: eles vão precisar parear de novo.</summary>
    public void ForgetAllDevices()
    {
        _cfg.RemoteDevices.Clear();
        _save();
        ReloadTokens();
        foreach (var c in _clients.Keys) c.Abort();
        RaiseChanged();
    }

    void ReloadTokens() =>
        _tokenHashes = _cfg.RemoteDevices.Select(d => d.TokenHash).ToHashSet(StringComparer.Ordinal);

    static string Hash(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    bool IsAuthorized(HttpContext ctx)
    {
        string? token = ctx.Request.Headers["X-Token"].FirstOrDefault();
        if (string.IsNullOrEmpty(token)) token = ctx.Request.Query["token"].FirstOrDefault();
        return !string.IsNullOrEmpty(token) && token.Length <= 200 && _tokenHashes.Contains(Hash(token));
    }

    async Task<IResult> Pair(HttpContext ctx, PairRequest req)
    {
        var ip = Normalize(ctx.Connection.RemoteIpAddress);
        if (_failures.TryGetValue(ip, out var f) && f.Until > DateTime.UtcNow)
            return Error(429, $"Muitas tentativas erradas. Tente de novo em {(int)(f.Until - DateTime.UtcNow).TotalSeconds + 1} s.");

        string device = string.IsNullOrWhiteSpace(req.Device) ? "Celular" : req.Device.Trim();
        if (device.Length > 60) device = device[..60];

        // Conferência e troca do código na thread da interface: dois pedidos ao mesmo tempo não usam o mesmo código.
        string? token = await OnUi(() =>
        {
            var given = Encoding.UTF8.GetBytes((req.Code ?? "").Trim());
            var expected = Encoding.UTF8.GetBytes(_code);
            if (!CryptographicOperations.FixedTimeEquals(given, expected)) return null;

            string t = Base64Url(RandomNumberGenerator.GetBytes(32));
            _cfg.RemoteDevices.Add(new RemoteDevice { Name = device, TokenHash = Hash(t), PairedAt = DateTime.Now });
            _save();
            ReloadTokens();
            NewPairingCode();
            return t;
        });

        if (token == null)
        {
            _failures.AddOrUpdate(ip, _ => (1, DateTime.MinValue), (_, old) =>
            {
                int n = old.Until > DateTime.MinValue && old.Until <= DateTime.UtcNow ? 1 : old.Fails + 1;
                return n >= MaxFailures ? (0, DateTime.UtcNow + LockTime) : (n, DateTime.MinValue);
            });
            return Error(401, "Código de pareamento errado.");
        }
        _failures.TryRemove(ip, out _);
        return Results.Json(new { token, name = PcName }, Json);
    }

    static string Base64Url(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    // ================= Estado =================

    /// <summary>Monta o estado atual a partir da última leitura. Chamar na thread da interface (lê a config).</summary>
    public StatusDto BuildStatus() => BuildStatus(_hw.Latest);

    StatusDto BuildStatus(HardwareSnapshot snap)
    {
        static float? Clean(float? v, int digits = 1) =>
            v is null || float.IsNaN(v.Value) || float.IsInfinity(v.Value) ? null : MathF.Round(v.Value, digits);

        return new StatusDto(
            AppId, Version, PcName, snap.SafetyActive, snap.Paused, _cfg.ActiveProfile,
            _cfg.Profiles.Select(p => p.Name).ToList(),
            // Virtuais (CPU/GPU/maior/média) + sensores que a thread de hardware está lendo.
            _hw.Temps.Where(t => t.Sensor == null || snap.Temps.ContainsKey(t.Id))
                .Select(t => new TempDto(t.Id, t.Label.TrimStart('★', ' '), Clean(snap.ReadTemp(t.Id)))).ToList(),
            snap.Fans.Where(f => f.Visible).Select(f =>
            {
                var s = _cfg.Settings(f.Id);
                return new FanDto(f.Id, f.Name, f.IsGpu, Clean(f.Rpm, 0), Clean(f.Applied),
                    s.Mode, s.ManualPercent, f.Status, f.Alert);
            }).ToList());
    }

    /// <summary>Chamado a cada leitura (thread da interface): guarda o estado e envia pelos WebSockets.</summary>
    public void Publish(HardwareSnapshot snap)
    {
        if (_app == null) return;
        var status = BuildStatus(snap);
        _last = status;
        string msg = JsonSerializer.Serialize(new { type = "status", data = status }, Json);
        _lastMessage = msg;
        foreach (var c in _clients.Keys) c.Enqueue(msg);
    }

    // ================= HTTP =================

    WebApplication Build(int port, CancellationToken stopping)
    {
        var b = WebApplication.CreateSlimBuilder(new WebApplicationOptions
        {
            ContentRootPath = AppContext.BaseDirectory,
            EnvironmentName = "Production",
        });
        b.Logging.ClearProviders();
        b.WebHost.ConfigureKestrel(o =>
        {
            o.ListenAnyIP(port);
            o.Limits.MaxRequestBodySize = 16 * 1024;
            o.Limits.MaxConcurrentConnections = 32;
            o.AddServerHeader = false;
        });
        b.Services.ConfigureHttpJsonOptions(o =>
        {
            o.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
            o.SerializerOptions.NumberHandling = JsonNumberHandling.AllowReadingFromString;
            o.SerializerOptions.Encoder = Json.Encoder;
        });

        var app = b.Build();

        // Só aceita quem está na rede local; e tudo, menos info/pareamento, exige token.
        app.Use(async (ctx, next) =>
        {
            if (!IsLocalNetwork(ctx.Connection.RemoteIpAddress))
            {
                ctx.Response.StatusCode = 403;
                return;
            }
            var path = ctx.Request.Path;
            bool open = path.Equals("/api/info", StringComparison.OrdinalIgnoreCase)
                        || path.Equals("/api/pair", StringComparison.OrdinalIgnoreCase);
            if (!open && !IsAuthorized(ctx))
            {
                await Error(401, "Celular não pareado. Digite o código que aparece no PC.").ExecuteAsync(ctx);
                return;
            }
            await next(ctx);
        });
        app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(20) });

        app.MapGet("/api/info", () => Results.Json(new { app = AppId, version = Version, name = PcName, pairingRequired = true }, Json));
        app.MapPost("/api/pair", Pair);
        app.MapGet("/api/status", async () => Results.Json(_last ?? await OnUi(BuildStatus), Json));

        app.MapPost("/api/profile", async (NameRequest r) =>
            await Command(() => _host.SetProfile(r.Name ?? "") ? null : "Perfil não encontrado.", 404));

        app.MapPost("/api/pause", async (PauseRequest r) =>
            await Command(() => { _host.SetPaused(r.Paused); return null; }, 400));

        app.MapPost("/api/fans/{id}/mode", async (string id, ModeRequest r) =>
        {
            if (!TryMode(r.Mode, out var mode)) return Error(400, "Modo inválido. Use Auto, Manual ou Curva.");
            return await Command(() => _host.SetFanMode(Uri.UnescapeDataString(id), mode, r.ManualPercent)
                ? null : "Ventoinha não encontrada.", 404);
        });

        app.Map("/ws", ctx => WebSocketSession(ctx, stopping));
        return app;
    }

    async Task<IResult> Command(Func<string?> action, int failCode)
    {
        var (error, status) = await OnUi(() =>
        {
            var e = action();
            return (e, e == null ? BuildStatus() : null);
        });
        return error == null ? Results.Json(status, Json) : Error(failCode, error);
    }

    static bool TryMode(string? s, out FanMode mode) =>
        Enum.TryParse(s, true, out mode) && Enum.IsDefined(mode);

    static IResult Error(int code, string message) => Results.Json(new { error = message }, Json, statusCode: code);

    // ================= WebSocket =================

    async Task WebSocketSession(HttpContext ctx, CancellationToken stopping)
    {
        if (!ctx.WebSockets.IsWebSocketRequest) { ctx.Response.StatusCode = 400; return; }
        using var ws = await ctx.WebSockets.AcceptWebSocketAsync();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(stopping, ctx.RequestAborted);
        var client = new WsClient(ws, cts);
        _clients[client] = 0;
        _ui.Post(_ => RaiseChanged(), null);
        var sender = client.SendLoop();
        try
        {
            if (_lastMessage is string first) client.Enqueue(first);
            await ReceiveLoop(client, cts.Token);
        }
        catch { }
        finally
        {
            _clients.TryRemove(client, out _);
            client.Complete();
            try { await sender; } catch { }
            if (ws.State == WebSocketState.Open)
                try { await ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "", CancellationToken.None); } catch { }
            _ui.Post(_ => RaiseChanged(), null);
        }
    }

    async Task ReceiveLoop(WsClient client, CancellationToken ct)
    {
        var buf = new byte[8192];
        using var ms = new MemoryStream();
        while (!ct.IsCancellationRequested && client.Socket.State == WebSocketState.Open)
        {
            var r = await client.Socket.ReceiveAsync(buf, ct);
            if (r.MessageType == WebSocketMessageType.Close) break;
            ms.Write(buf, 0, r.Count);
            if (ms.Length > 64 * 1024) break;
            if (!r.EndOfMessage) continue;
            string text = Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length);
            ms.SetLength(0);
            if (r.MessageType != WebSocketMessageType.Text) continue;

            string? error = await HandleWsCommand(text);
            if (error != null)
                client.Enqueue(JsonSerializer.Serialize(new { type = "error", message = error }, Json));
        }
    }

    async Task<string?> HandleWsCommand(string text)
    {
        JsonElement root;
        try { root = JsonDocument.Parse(text).RootElement; }
        catch { return "JSON inválido."; }

        string? Str(string name) => root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

        switch (Str("type"))
        {
            case "setProfile":
                string name = Str("name") ?? "";
                return await OnUi(() => _host.SetProfile(name) ? null : "Perfil não encontrado.");
            case "setPause":
                bool paused = root.TryGetProperty("paused", out var p) && p.ValueKind == JsonValueKind.True;
                return await OnUi(() => { _host.SetPaused(paused); return (string?)null; });
            case "setFanMode":
                string id = Str("id") ?? "";
                if (!TryMode(Str("mode"), out var mode)) return "Modo inválido. Use Auto, Manual ou Curva.";
                float? pct = root.TryGetProperty("manualPercent", out var m) && m.ValueKind == JsonValueKind.Number ? m.GetSingle() : null;
                return await OnUi(() => _host.SetFanMode(id, mode, pct) ? null : "Ventoinha não encontrada.");
            case "ping":
                return null;
            default:
                return "Comando desconhecido.";
        }
    }

    sealed class WsClient(WebSocket socket, CancellationTokenSource cts)
    {
        // Fila curta: se o celular estiver lento, descarta as leituras mais antigas.
        readonly Channel<string> _queue = Channel.CreateBounded<string>(
            new BoundedChannelOptions(4) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });

        public WebSocket Socket => socket;
        public void Enqueue(string msg) => _queue.Writer.TryWrite(msg);
        public void Complete() => _queue.Writer.TryComplete();
        public void Abort() { try { cts.Cancel(); } catch { } }

        public async Task SendLoop()
        {
            await foreach (var msg in _queue.Reader.ReadAllAsync(cts.Token))
                await socket.SendAsync(Encoding.UTF8.GetBytes(msg), WebSocketMessageType.Text, true, cts.Token);
        }
    }

    // ================= Descoberta (UDP) =================

    async Task DiscoveryLoop(int port, CancellationToken ct)
    {
        try
        {
            using var udp = new UdpClient(AddressFamily.InterNetwork);
            udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            udp.Client.Bind(new IPEndPoint(IPAddress.Any, port));
            byte[] reply = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(
                new { app = AppId, name = PcName, port = port - 1, version = Version }, Json));
            while (!ct.IsCancellationRequested)
            {
                var r = await udp.ReceiveAsync(ct);
                if (r.Buffer.Length > 64 || !IsLocalNetwork(r.RemoteEndPoint.Address)) continue;
                if (Encoding.ASCII.GetString(r.Buffer).Trim() == "CV_DISCOVER")
                    await udp.SendAsync(reply, r.RemoteEndPoint, ct);
            }
        }
        catch { /* Descoberta é opcional: o celular ainda pode digitar o IP. */ }
    }

    // ================= Rede =================

    static IPAddress Normalize(IPAddress? ip) =>
        ip == null ? IPAddress.None : ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip;

    /// <summary>Endereços de rede privada (casa/escritório): 10.x, 172.16–31.x, 192.168.x, link-local e o próprio PC.</summary>
    public static bool IsLocalNetwork(IPAddress? address)
    {
        var ip = Normalize(address);
        if (IPAddress.IsLoopback(ip)) return true;
        if (ip.AddressFamily == AddressFamily.InterNetwork)
        {
            var b = ip.GetAddressBytes();
            return b[0] == 10 || (b[0] == 172 && b[1] is >= 16 and <= 31) || (b[0] == 192 && b[1] == 168)
                   || (b[0] == 169 && b[1] == 254);
        }
        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
            return ip.IsIPv6LinkLocal || ip.IsIPv6UniqueLocal || ip.IsIPv6SiteLocal;
        return false;
    }

    /// <summary>Endereços IPv4 deste PC na rede local, para mostrar na tela.</summary>
    public static List<string> LocalAddresses()
    {
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                .Select(n => n.GetIPProperties())
                .Where(p => p.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork))
                .SelectMany(p => p.UnicastAddresses)
                .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork && IsLocalNetwork(a.Address))
                .Select(a => a.Address.ToString())
                .Distinct().ToList();
        }
        catch { return new(); }
    }

    /// <summary>Libera as portas no Firewall do Windows só para a rede local (o programa já roda como administrador).</summary>
    static void OpenFirewall(int port)
    {
        static void Netsh(string args)
        {
            try
            {
                using var p = Process.Start(new ProcessStartInfo("netsh.exe", args)
                { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true });
                p?.WaitForExit(10000);
            }
            catch { }
        }
        Netsh($"advfirewall firewall delete rule name=\"{FirewallRule}\"");
        string common = $"advfirewall firewall add rule name=\"{FirewallRule}\" dir=in action=allow profile=private,domain remoteip=localsubnet program=\"{Environment.ProcessPath}\"";
        Netsh($"{common} protocol=TCP localport={port}");
        Netsh($"{common} protocol=UDP localport={port + 1}");
    }

    // ================= Utilitários =================

    Task<T> OnUi<T>(Func<T> f)
    {
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        _ui.Post(_ =>
        {
            try { tcs.SetResult(f()); }
            catch (Exception ex) { tcs.SetException(ex); }
        }, null);
        return tcs.Task;
    }

    void RaiseChanged()
    {
        if (SynchronizationContext.Current == _ui) StateChanged?.Invoke();
        else _ui.Post(_ => StateChanged?.Invoke(), null);
    }
}
