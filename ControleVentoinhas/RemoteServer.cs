using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Runtime.InteropServices;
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
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace ControleVentoinhas;

// ---------- Formato do JSON enviado ao celular ----------

public record TempDto(string Id, string Label, float? Value);

/// <summary>Role: intake, exhaust, cpu, gpu ou other (deduzido do nome; o PC não guarda a posição).</summary>
public record FanDto(string Id, string Name, bool IsGpu, float? Rpm, float? Applied,
    FanMode Mode, float ManualPercent, string Status, bool Alert, string Role = "other");

/// <summary>Modo jogo: uso, frequências, consumo e FPS. Qualquer campo pode ser null (sensor ou recurso indisponível).</summary>
public record PerfDto(float? CpuLoad, float? GpuLoad, float? RamLoad, float? CpuClockMhz, float? GpuClockMhz,
    float? CpuPowerW, float? GpuPowerW, float? PcPowerW, float? Fps, float? FrameTimeMs, string? FpsApp,
    float? GpuMemClockMhz = null, float? GpuMemUsedMb = null, float? GpuMemTotalMb = null);

/// <summary>Saúde de um SSD/HD (SMART). Health: "Boa", "Atenção" ou "Crítica".</summary>
public record DiskDto(string Id, string Name, float? LifePercent, float? WrittenTb, float? Temp, string Health, bool Alert, string? Reason);

/// <summary>Sessão (datalog) sendo gravada agora.</summary>
public record RecordingDto(string Name, int Seconds);

/// <summary>Nomes do hardware (para o gabinete e os títulos no celular). RAM: só o total ("32 GB").</summary>
public record HardwareDto(string? Cpu, string? Gpu, string? Board, string? Ram);

/// <summary>O que as luzes RGB mostram agora, para o desenho do gabinete acompanhar (3.12+).
/// Effect: Free, Off, Static, Breathing, Temperature ou Wave. Brightness e Speed de 0 a 1.
/// Clock: relógio das luzes no PC (segundos), para a respiração e a onda andarem no mesmo passo.</summary>
public record RgbLookDto(RgbEffect Effect, string Color, float Brightness, float Speed, float? Temp, bool Alert, bool Dark, double Clock)
{
    public static RgbLookDto? From(RgbLook? l) =>
        l == null ? null : new(l.Effect, l.Color.Hex, MathF.Round(l.Brightness, 2), MathF.Round(l.Speed, 2), l.Temp, l.Alert, l.Dark,
            Math.Round(CaseLights.Now, 3));
}

public record StatusDto(string App, string Version, string Name, bool SafetyActive, bool Paused,
    string ActiveProfile, List<string> Profiles, List<TempDto> Temps, List<FanDto> Fans,
    int? IntervalMs = null, PerfDto? Perf = null, List<DiskDto>? Disks = null,
    RecordingDto? Recording = null, HardwareDto? Hardware = null, long? UptimeSec = null,
    CaseSetup? Case = null, RgbLookDto? Rgb = null, ClimaDto? Clima = null,
    ShutdownDto? Shutdown = null, List<NoticeDto>? Notices = null,
    string? Os = null, string? PcId = null, TempDto? CpuShown = null);

record PairRequest(string? Code, string? Device);
record NameRequest(string? Name);
record PauseRequest(bool Paused);
record ModeRequest(string? Mode, float? ManualPercent);

/// <summary>Ações que mexem na janela; sempre chamadas na thread da interface.</summary>
public interface IRemoteHost
{
    bool SetProfile(string name);
    /// <summary>Passa para o próximo perfil (pula o da BIOS). Devolve o nome do perfil novo.</summary>
    string? CycleProfile();
    void SetPaused(bool paused);
    bool SetFanMode(string fanId, FanMode mode, float? manualPercent);

    // ---- Tudo o que o PC tem (versão 3.5.0) ----
    EnergyTracker Energy { get; }
    History History { get; }
    SessionController Sessions { get; }
    GpuOcPage? GpuOc { get; }
    /// <summary>Tema com que o programa abriu (o tema novo só vale depois de reiniciar).</summary>
    ThemeMode ThemeAtStart { get; }
    /// <summary>Séries dos gráficos do PC: chave no histórico, nome, unidade e grupo (temp, rpm, power).</summary>
    IEnumerable<(string Key, string Label, string Unit, string Group)> ChartSeries();
    /// <summary>As preferências de sensores mudaram (nome, gráfico, aviso, oculto).</summary>
    void SensorsChanged();
    /// <summary>Os ajustes de uma ventoinha mudaram (curva, nome, visível).</summary>
    void FanChanged(FanChannel fan);
    /// <summary>Os ajustes de energia mudaram.</summary>
    void EnergyChanged();
    /// <summary>Muda as configurações gerais (já validadas; null = não muda). Devolve o erro (ou null).</summary>
    string? ApplySettings(SettingsChange change);
    /// <summary>Cria (ou substitui) e ativa um perfil.</summary>
    void ActivateProfile(Profile profile);

    // ---- Menu do celular (versão 3.5.1) ----
    /// <summary>Acrescenta um perfil (já validado) e atualiza a janela.</summary>
    void AddProfile(Profile profile);
    /// <summary>Renomeia (já validado), acompanhando o perfil ativo e a troca automática.</summary>
    void RenameProfile(Profile profile, string newName);
    /// <summary>Apaga (já validado), tirando o perfil da troca automática.</summary>
    void DeleteProfile(Profile profile);
    /// <summary>A troca automática de perfil mudou: salva e confere agora.</summary>
    void AutoProfileChanged();
    /// <summary>Troca automática agora: o perfil que ela colocou e por quê ("game" ou "night"), ou nulls.</summary>
    (string? Profile, string? Reason) AutoProfileNow { get; }
    PowerControl Power { get; }

    // ---- Luzes RGB pelo OpenRGB (3.12) ----
    /// <summary>Linha das luzes (null = a plataforma não tem).</summary>
    RgbService? Rgb { get; }
    /// <summary>As preferências de RGB (cfg.Rgb) mudaram: salva, aplica nas luzes e atualiza a tela.</summary>
    void RgbChanged();

    // ---- Clima lá fora (versão 3.14.0) ----
    ClimaService Clima { get; }
    /// <summary>As preferências do clima mudaram (já validadas): salva, recalcula o reforço e atualiza a janela.</summary>
    void ClimaChanged();

    // ---- Backup pelo celular (3.21) ----
    /// <summary>Troca toda a configuração (já validada, com o pareamento e a rede daqui) e reabre o programa/serviço.</summary>
    void RestoreConfig(AppConfig imported);

    // ---- Janela do próprio PC (/api/local) ----
    bool Identify(string fanId);
    /// <summary>null = começou (ou cancelou); senão o motivo.</summary>
    string? Calibrate(string fanId, bool cancel);
    void SetDatalog(bool? autoRecord, bool? detect, List<string>? apps, int? keep);
    /// <summary>A aba Sensores da janela está aberta: lê todos os sensores por 30 s.</summary>
    void WatchSensors();
    /// <summary>Gabinete 3D: grava o desenho do gabinete e as opções da tela (null = não muda).</summary>
    void SetCase(CaseSetup? setup, int? layers, int? view, int? airStyle = null, bool? showNames = null, bool? showFanSpeeds = null);
}

/// <summary>Configurações gerais pedidas pelo celular; null = não muda.</summary>
public sealed record SettingsChange(int? IntervalMs, float? SafetyTemp, float? SafetyHysteresis, int? ChartMinutes, bool? ShowHidden,
    bool? NotifyHighTemp, bool? NotifyFanStop, ThemeMode? Theme, bool? Autostart, string? CpuShown = null, float? CpuOffset = null);

/// <summary>
/// Servidor HTTP + WebSocket na rede local para o app do celular.
/// Toda leitura/escrita de AppConfig e HardwareService acontece na thread da interface
/// (via SynchronizationContext); o servidor só guarda o último estado publicado.
/// </summary>
public sealed partial class RemoteServer : IDisposable
{
    public const string AppId = "ControleVentoinhas";
    /// <summary>Porta UDP da descoberta: sempre a mesma (o app pergunta nela), mesmo se a porta TCP mudar.</summary>
    public const int DiscoveryPort = 5578;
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
    readonly Action _saveNow;
    readonly SynchronizationContext _ui;
    readonly SemaphoreSlim _gate = new(1, 1);
    readonly ConcurrentDictionary<WsClient, byte> _clients = new();
    readonly ConcurrentDictionary<IPAddress, (int Fails, DateTime Until)> _failures = new();

    WebApplication? _app;
    CancellationTokenSource? _stopping;
    Task? _discovery;
    volatile Dictionary<string, RemoteDevice> _tokenHashes = new();
    volatile StatusDto? _last;
    volatile string? _lastMessage;
    volatile string _code = "";
    PowerReading? _power;
    readonly FpsMonitor _fps = new();

    /// <summary>Processo do jogo que está sendo gravado (para o FPS quando ele não está em primeiro plano).</summary>
    public Func<int?>? GamePid { get; set; }

    public static string Version =>
        (System.Reflection.CustomAttributeExtensions.GetCustomAttribute<System.Reflection.AssemblyInformationalVersionAttribute>(typeof(RemoteServer).Assembly)
            ?.InformationalVersion ?? "0").Split('+')[0];
    public static string PcName => Environment.MachineName;
    /// <summary>Sistema, para o celular separar o Windows e o Linux do mesmo PC.</summary>
    public static string OsFamily => OperatingSystem.IsWindows() ? "Windows" : "Linux";

    /// <summary>Identidade fixa deste sistema (vai no QR, na descoberta e no cabeçalho X-CV-Id de toda resposta).</summary>
    public string ServerId { get; }

    public bool IsRunning => _app != null;
    /// <summary>Só aceita conexões do próprio PC (Linux: a janela fala com o serviço mesmo com o celular desligado).</summary>
    public bool LoopbackOnly { get; set; }
    /// <summary>A janela nova do próprio PC está aberta: desligar o celular só fecha o acesso de fora, o servidor continua para ela.</summary>
    public Func<bool>? LocalClientOpen { get; set; }
    public int Port { get; private set; }
    public string? LastError { get; private set; }
    public string PairingCode => _code;
    /// <summary>Celulares conectados agora (a janela do próprio PC, no Linux, não conta).</summary>
    public int ClientCount => _clients.Keys.Count(c => !c.Local);

    /// <summary>Disparado na thread da interface quando algo que a tela mostra mudou.</summary>
    public event Action? StateChanged;

    /// <param name="save">Agenda a gravação do config.json (chamado na thread da interface).</param>
    /// <param name="saveNow">Grava o config.json já (pareamento e identidade: desligar o PC logo depois não pode perder).</param>
    public RemoteServer(AppConfig cfg, HardwareService hw, IRemoteHost host, Action save, Action? saveNow = null)
    {
        _cfg = cfg; _hw = hw; _host = host; _save = save; _saveNow = saveNow ?? save;
        // Criado na thread da interface: os comandos do celular são executados nela.
#if WINDOWS
        _ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
#else
        _ui = SynchronizationContext.Current ?? throw new InvalidOperationException("Crie o servidor na thread do serviço.");
#endif
        if (string.IsNullOrEmpty(_cfg.RemoteId))
        {
            // Uma vez só: a partir daqui o celular reconhece este sistema mesmo se o IP mudar.
            _cfg.RemoteId = Convert.ToHexString(RandomNumberGenerator.GetBytes(8)).ToLowerInvariant();
            _saveNow();
        }
        ServerId = _cfg.RemoteId;
#if WINDOWS
        if (!hw.Preview)
#endif
        PcIdentity.Warm();
        _guestSweep = new System.Threading.Timer(_ => SweepGuests(), null, 30_000, 30_000);
        Notices = new PcNotices(cfg, () => _host.Sessions.GameRunning, () => _hw.Latest.GpuLoad)
        {
            Active = () => _app != null && !LoopbackOnly,
        };
        _away = _cfg.RemoteAway;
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
#if WINDOWS
                var start = System.Diagnostics.Stopwatch.GetTimestamp();
                StartupLog.Write("INICIO Kestrel");
#endif
                await app.StartAsync();
#if WINDOWS
                StartupLog.Write($"OK Kestrel {System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds:F1} ms");
#endif
                _app = app; _stopping = stopping; Port = port;
                if (!LoopbackOnly)
                {
                    _discovery = Task.Run(() => DiscoveryLoop(stopping.Token));
                    bool away = _cfg.RemoteAway;
                    _ = Task.Run(() => OpenFirewall(port, away));
                }
            }
            catch (Exception ex)
            {
                stopping.Dispose();
#if WINDOWS
                StartupLog.Error("Kestrel", ex);
#endif
                LastError = BindError(ex, port);
            }
        }
        finally { _gate.Release(); RaiseChanged(); }
    }

    /// <summary>Mensagem para a tela quando a porta não abre.</summary>
    static string BindError(Exception ex, int port)
    {
        for (var e = ex; e != null; e = e.InnerException)
        {
            if (e is SocketException { SocketErrorCode: SocketError.AccessDenied })
                return $"O Windows reservou a porta {port} para outro recurso (Hyper-V, WSL ou Docker). Escolha outra porta, por exemplo 5590.";
            if (e is SocketException { SocketErrorCode: SocketError.AddressAlreadyInUse } || e.GetType().Name == "AddressInUseException")
                return $"A porta {port} está em uso por outro programa. Tentando de novo sozinho; se continuar, escolha outra porta.";
        }
        return ex is IOException ? $"A porta {port} não abriu ({ex.Message})." : ex.Message;
    }

    int _retryGen;

    /// <summary>
    /// Liga o servidor e, se a porta não abrir (o programa anterior ainda fechando depois de atualizar ou reiniciar,
    /// a rede ainda subindo no começo do Windows), tenta de novo sozinho: 2, 4, 8, 16, 32 s e depois a cada minuto.
    /// Para quando ligar, ou quando o servidor for desligado ou reiniciado por outro caminho.
    /// </summary>
    public async Task StartWithRetryAsync()
    {
        int gen = Interlocked.Increment(ref _retryGen);
        for (int attempt = 0; ; attempt++)
        {
            await StartAsync();
            if (IsRunning || gen != Volatile.Read(ref _retryGen)) return;
            await Task.Delay(TimeSpan.FromSeconds(Math.Min(60, 2 << Math.Min(attempt, 5))));
            if (IsRunning || gen != Volatile.Read(ref _retryGen)) return;
        }
    }

    public async Task StopAsync()
    {
        Interlocked.Increment(ref _retryGen);   // cancela as novas tentativas pendentes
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
        Interlocked.Increment(ref _retryGen);
        _stopping?.Cancel();
        var app = _app; _app = null;
        if (app != null) _ = app.StopAsync(new CancellationTokenSource(TimeSpan.FromSeconds(1)).Token);
        _fps.Dispose();
        Notices.Dispose();
        _guestSweep.Dispose();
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
        _saveNow();
        ReloadTokens();
        foreach (var c in _clients.Keys) c.Abort();
        RaiseChanged();
    }

    /// <summary>Esquece um aparelho só (os outros continuam pareados). Chamar na thread da interface.</summary>
    public bool ForgetDevice(string id)
    {
        var d = _cfg.RemoteDevices.FirstOrDefault(x => x.Id == id);
        if (d == null) return false;
        _cfg.RemoteDevices.Remove(d);
        _saveNow();
        ReloadTokens();
        foreach (var c in _clients.Keys) if (c.DeviceId == id) c.Abort();
        RaiseChanged();
        return true;
    }

    /// <summary>Aparelhos com o WebSocket aberto agora (pelo id).</summary>
    public bool DeviceOnline(string id) => _clients.Keys.Any(c => c.DeviceId == id);

    void ReloadTokens()
    {
        var map = new Dictionary<string, RemoteDevice>(StringComparer.Ordinal);
        foreach (var d in _cfg.RemoteDevices) map.TryAdd(d.TokenHash, d);
        _tokenHashes = map;
    }

    const string CallerKey = "cv.device";
    readonly ConcurrentDictionary<string, long> _touched = new();

    /// <summary>O aparelho pareado que fez este pedido (null = a janela do próprio PC no Linux).</summary>
    static RemoteDevice? Caller(HttpContext ctx) => ctx.Items.TryGetValue(CallerKey, out var d) ? d as RemoteDevice : null;

    /// <summary>Nome do aparelho que fez o pedido, para a linha do tempo ("Galaxy S25 Ultra" ou "a janela do PC").</summary>
    static string CallerName(HttpContext ctx) => Caller(ctx)?.Name is { Length: > 0 } n ? n : "a janela do PC";

    /// <summary>Guarda o último acesso (no máximo 1 vez por minuto, na thread da interface, gravação com atraso).</summary>
    void Touch(RemoteDevice d, HttpContext ctx)
    {
        long tick = Environment.TickCount64;
        if (_touched.TryGetValue(d.Id, out var last) && tick - last < 60_000) return;
        _touched[d.Id] = tick;   // marca já para não postar de novo no mesmo minuto
        var now = DateTime.Now;
        var ip = ctx.Connection.RemoteIpAddress;
        string? ipText = ip == null ? null : (ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip).ToString();
        bool away = Tailnet.InRange(ip);
        _ui.Post(_ =>
        {
            d.LastSeen = now;
            d.LastIp = ipText;
            d.LastAway = away;
            _save();
        }, null);
    }

    static string Hash(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    bool IsAuthorized(HttpContext ctx)
    {
        string? token = ctx.Request.Headers["X-Token"].FirstOrDefault();
        if (string.IsNullOrEmpty(token)) token = ctx.Request.Query["token"].FirstOrDefault();
        if (string.IsNullOrEmpty(token) || token.Length > 200) return false;
        string hash = Hash(token);
        if (_tokenHashes.TryGetValue(hash, out var dev))
        {
            if (dev.Guest && (dev.ExpiresAt is not DateTime exp || exp <= DateTime.Now))
            {
                ctx.Items["cv.guestExpired"] = true;   // a visita acabou: 401 com mensagem própria
                return false;
            }
            ctx.Items[CallerKey] = dev;
            Touch(dev, ctx);
            return true;
        }
        bool other = false;
        PlatformAuthorized(ctx, hash, ref other);
        return other;
    }

    /// <summary>Chaves que não são de celulares (no Linux: a da janela do próprio PC, só pelo 127.0.0.1). No Windows não há nenhuma.</summary>
    partial void PlatformAuthorized(HttpContext ctx, string tokenHash, ref bool authorized);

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
            _cfg.RemoteDevices.Add(new RemoteDevice
            {
                Name = device, TokenHash = Hash(t), PairedAt = DateTime.Now, LastSeen = DateTime.Now,
                Id = Convert.ToHexString(RandomNumberGenerator.GetBytes(6)).ToLowerInvariant(),
            });
            // Grava já: antes esperava 1,5 s, e reiniciar no outro sistema logo depois de parear perdia o pareamento
            _saveNow();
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
        // Os outros celulares pareados recebem o aviso (campo "notices" do status) e a linha do tempo registra
        Notices.Add("paired", "Novo celular pareado", $"{device} às {DateTime.Now:HH:mm}");
        _ui.Post(_ => { try { Timeline?.RemoteCommand("Novo aparelho pareado: " + device, $"Pareado pelo código, do endereço {ip}.", 1); } catch { } }, null);
        return Results.Json(new { token, name = PcName, id = ServerId, os = OsFamily, pcId = PcIdentity.Id }, Json);
    }

    static string Base64Url(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    // ================= Estado =================

    /// <summary>Monta o estado atual a partir da última leitura. Chamar na thread da interface (lê a config).</summary>
    public StatusDto BuildStatus() => BuildStatus(_hw.Latest);

    StatusDto BuildStatus(HardwareSnapshot snap)
    {
        static float? Clean(float? v, int digits = 1) =>
            v is null || float.IsNaN(v.Value) || float.IsInfinity(v.Value) ? null : MathF.Round(v.Value, digits);

        var pw = _power;
        var fps = _fps.Read(GamePid?.Invoke());
        var perf = new PerfDto(
            Clean(snap.CpuLoad), Clean(snap.GpuLoad), Clean(SystemInfo.RamLoad()),
            Clean(snap.CpuClockMhz, 0), Clean(snap.GpuClockMhz, 0),
            Clean(pw?.Cpu ?? snap.CpuW), Clean(pw?.Gpu ?? snap.GpuW), Clean(pw?.Wall, 0),
            fps?.Fps, fps?.FrameMs, fps?.App,
            Clean(snap.GpuMemClockMhz, 0), Clean(snap.GpuMemUsedMb, 0), Clean(snap.GpuMemTotalMb, 0));
        var disks = _hw.Disks.Select(d => new DiskDto(d.Id, d.Name, Clean(d.LifePercent, 0), Clean(d.WrittenTb, 2), Clean(d.Temp, 0),
            d.HealthText, d.Level > 0, d.Level > 0 ? d.Reason : null)).ToList();

        var rec = _host.Sessions.Current;
        return new StatusDto(
            AppId, Version, PcName, snap.SafetyActive, snap.Paused, _cfg.ActiveProfile,
            _cfg.Profiles.Select(p => p.Name).ToList(),
            // Virtuais (CPU/GPU/maior/média) + sensores que a thread de hardware está lendo (sem os limites fixos do SSD).
            _hw.Temps.Where(t => !t.IsLimit && (t.Sensor == null || snap.Temps.ContainsKey(t.Id)))
                // virtual:cpu fica sempre o Tctl puro (os alertas do celular comparam com ele); o valor da tela vem em CpuShown.
                .Select(t => new TempDto(t.Id, t.Label.TrimStart('★', ' '), Clean(snap.ReadTemp(t.Id)))).ToList(),
            snap.Fans.Where(f => f.Visible).Select(f =>
            {
                var s = _cfg.Settings(f.Id);
                return new FanDto(f.Id, f.Name, f.IsGpu, Clean(f.Rpm, 0), Clean(f.Applied),
                    s.Mode, s.ManualPercent, f.Status, f.Alert, FanRole(f));
            }).ToList(),
            _cfg.IntervalMs, perf, disks,
            rec == null ? null : new RecordingDto(rec.Name, (int)rec.Seconds),
            _hardware ??= HardwareInfo(),
            Environment.TickCount64 / 1000,
            _cfg.Case ?? DefaultCase,
            RgbLookDto.From(_host.Rgb?.CaseLook),
            _host.Clima.ToDto(),
            ShutdownPlan.Next(_host.Power, _cfg, _host.Sessions.GameRunning),
            Notices.Recent() is { Count: > 0 } n ? n : null,
            BootSwitch.OsKey, PcIdentity.Id,
            // CPU como aparece na tela do PC (Configurações › Temperatura da CPU na tela), com o ajuste.
            new TempDto("cpu:shown", $"Processador (CPU): {snap.CpuShownName}", Clean(snap.CpuDisplay)));
    }

    HardwareDto? _hardware;
    static readonly CaseSetup DefaultCase = CaseSetup.Default();

    HardwareDto? HardwareInfo()
    {
        // Só guarda depois que os sensores foram abertos (antes disso os nomes ainda não existem)
        if (_hw.CpuTemp == null && string.IsNullOrEmpty(_hw.BoardName)) return null;
        var ram = SystemInfo.TotalRamGb();
        return new HardwareDto(_hw.CpuTemp?.Hardware.Name, _hw.GpuTemp?.Hardware.Name,
            string.IsNullOrEmpty(_hw.BoardName) ? null : _hw.BoardName, ram is int gb ? $"{gb} GB" : null);
    }

    /// <summary>Posição provável da ventoinha pelo nome (o usuário pode renomear) e pelo sensor da placa.</summary>
    string FanRole(FanReading f)
    {
        if (f.IsGpu) return "gpu";
        string sensor = _hw.Fans.FirstOrDefault(c => c.Id == f.Id)?.ControlSensor.Name ?? "";
        static bool Any(string text, params string[] words) => words.Any(w => text.Contains(w, StringComparison.OrdinalIgnoreCase));
        string n = f.Name;
        if (Any(n, "cpu", "pump", "bomba", "aio", "water", "radiador")) return "cpu";
        if (Any(n, "front", "frente", "frontal", "intake", "entrada", "baixo", "bottom", "inferior")) return "intake";
        if (Any(n, "rear", "trás", "tras", "traseira", "exhaust", "saída", "saida", "top", "topo", "cima", "superior")) return "exhaust";
        if (Any(sensor, "cpu", "pump", "aio")) return "cpu";
        return "other";
    }

    /// <summary>Chamado a cada leitura (thread da interface): guarda o estado e envia pelos WebSockets.</summary>
    public void Publish(HardwareSnapshot snap, PowerReading? power = null)
    {
        if (power != null) _power = power;
        if (_app == null) return;
        var status = BuildStatus(snap);
        _last = status;
        string msg = JsonSerializer.Serialize(new { type = "status", data = status }, Json);
        _lastMessage = msg;
        long now = Environment.TickCount64;
        foreach (var c in _clients.Keys)
        {
            // setRate: o celular pode pedir menos mensagens (economia de bateria); nunca mais rápido que o PC lê.
            if (c.MinMs > 0 && now - c.LastSent < c.MinMs - 40) continue;
            c.LastSent = now;
            c.Enqueue(msg);
        }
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
            if (LoopbackOnly) o.ListenLocalhost(port); else o.ListenAnyIP(port);
            o.Limits.MaxRequestBodySize = 16 * 1024;
            o.Limits.MaxConcurrentConnections = 32;
            o.AddServerHeader = false;
        });
        // Respostas em JSON comprimidas (gzip) quando o celular aceita: fora de casa, pelos dados móveis, gasta bem menos
        b.Services.AddResponseCompression(o =>
        {
            o.Providers.Add<GzipCompressionProvider>();
            o.MimeTypes = new[] { "application/json", "text/plain", "text/csv" };
        });
        b.Services.Configure<GzipCompressionProviderOptions>(o => o.Level = System.IO.Compression.CompressionLevel.Fastest);
        b.Services.ConfigureHttpJsonOptions(o =>
        {
            o.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
            o.SerializerOptions.NumberHandling = JsonNumberHandling.AllowReadingFromString;
            o.SerializerOptions.Encoder = Json.Encoder;
        });

        var app = b.Build();

        // Só aceita quem está na rede local (ou no Tailscale, com "fora de casa" ligado); e tudo, menos info/pareamento, exige token.
        app.Use(async (ctx, next) =>
        {
            if (!IsAllowedPeer(ctx.Connection))
            {
                ctx.Response.StatusCode = 403;
                return;
            }
            // Quem está respondendo neste endereço (vai também no 401 e no WebSocket): com o Windows e o Linux no mesmo PC,
            // o celular vê que é o outro sistema e usa o pareamento dele, sem pedir o código de novo.
            ctx.Response.Headers["X-CV-Id"] = ServerId;
            ctx.Response.Headers["X-CV-Os"] = OsFamily;
            if (PcIdentity.Id is { } pc) ctx.Response.Headers["X-CV-Pc"] = pc;   // o mesmo no Windows e no Linux do mesmo PC
            var path = ctx.Request.Path;
            bool open = path.Equals("/api/info", StringComparison.OrdinalIgnoreCase)
                        || path.Equals("/api/pair", StringComparison.OrdinalIgnoreCase);
            if (!open && !IsAuthorized(ctx))
            {
                await Error(401, ctx.Items.ContainsKey("cv.guestExpired") ? "O acesso de visita acabou. Peça um QR code novo."
                    : "Celular não pareado. Digite o código que aparece no PC.").ExecuteAsync(ctx);
                return;
            }
            // Visita: só ver e trocar o perfil (nada de desligar, trocar de sistema, curvas, configurações, lista de aparelhos)
            if (!open && Caller(ctx) is { Guest: true } && !GuestAllowed(ctx.Request.Method, ctx.Request.Path))
            {
                await Error(403, "Acesso de visita: só dá para ver o PC e trocar o perfil de ventoinhas.").ExecuteAsync(ctx);
                return;
            }
            await next(ctx);
        });
        app.UseResponseCompression();
        app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(20) });

        app.MapGet("/api/info", () => Results.Json(new { app = AppId, version = Version, name = PcName, pairingRequired = true, id = ServerId, os = OsFamily, pcId = PcIdentity.Id }, Json));
        app.MapPost("/api/pair", Pair);
        app.MapGet("/api/status", async () => Results.Json(_last ?? await OnUi(BuildStatus), Json));

        app.MapPost("/api/profile", async (NameRequest r) =>
            await Command(() => _host.SetProfile(r.Name ?? "") ? null : "Perfil não encontrado.", 404));

        // Widget: passa para o próximo perfil (pula o da BIOS)
        app.MapPost("/api/profile/next", async () =>
            await Command(() => _host.CycleProfile() != null ? null : "Não há outro perfil para trocar.", 409));

        app.MapPost("/api/pause", async (PauseRequest r) =>
            await Command(() => { _host.SetPaused(r.Paused); return null; }, 400));

        app.MapPost("/api/fans/{id}/mode", async (string id, ModeRequest r) =>
        {
            if (!TryMode(r.Mode, out var mode)) return Error(400, "Modo inválido. Use Auto, Manual ou Curva.");
            return await Command(() => _host.SetFanMode(Uri.UnescapeDataString(id), mode, r.ManualPercent)
                ? null : "Ventoinha não encontrada.", 404);
        });

        MapApi(app);
        MapAway(app);
        MapPlatform(app);
        app.Map("/ws", ctx => WebSocketSession(ctx, stopping));
        return app;
    }

    /// <summary>Rotas a mais de cada sistema (no Linux: as da janela do próprio PC). No Windows não há nenhuma.</summary>
    partial void MapPlatform(WebApplication app);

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
        // permessage-deflate (o celular pede; app antigo não pede e segue sem): cada leitura de ~3 KB vira ~100 bytes,
        // porque o contexto da compressão continua de uma mensagem para a outra. Importa nos dados móveis.
        using var ws = await ctx.WebSockets.AcceptWebSocketAsync(new WebSocketAcceptContext { DangerousEnableCompression = true });
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(stopping, ctx.RequestAborted);
        var remoteIp = ctx.Connection.RemoteIpAddress;
        var client = new WsClient(ws, cts)
        {
            Local = remoteIp != null && System.Net.IPAddress.IsLoopback(remoteIp.IsIPv4MappedToIPv6 ? remoteIp.MapToIPv4() : remoteIp),
            ViaTailscale = Tailnet.InRange(remoteIp),
            DeviceId = Caller(ctx)?.Id,
            Guest = Caller(ctx)?.Guest == true,
        };
        _clients[client] = 0;
        _fps.Acquire();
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
            _fps.Release();
            client.Complete();
            try { await sender; } catch { }
            if (ws.State is WebSocketState.Open or WebSocketState.CloseReceived)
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

            string? error = await HandleWsCommand(text, client);
            if (error != null)
                client.Enqueue(JsonSerializer.Serialize(new { type = "error", message = error }, Json));
        }
    }

    async Task<string?> HandleWsCommand(string text, WsClient client)
    {
        JsonElement root;
        try { root = JsonDocument.Parse(text).RootElement; }
        catch { return "JSON inválido."; }

        string? Str(string name) => root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

        if (client.Guest && Str("type") is not ("setProfile" or "cycleProfile" or "setRate" or "ping"))
            return "Acesso de visita: só dá para ver o PC e trocar o perfil de ventoinhas.";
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
            case "cycleProfile":
                return await OnUi(() => _host.CycleProfile() != null ? null : "Não há outro perfil para trocar.");
            case "setRate":
                // Intervalo mínimo entre mensagens para este celular (250 ms a 10 s). Volta ao normal quando o socket fecha.
                int ms = root.TryGetProperty("ms", out var rv) && rv.ValueKind == JsonValueKind.Number && rv.TryGetInt32(out var iv) ? iv : 0;
                client.MinMs = ms <= 0 ? 0 : Math.Clamp(ms, 250, 10_000);
                return null;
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
        /// <summary>Conexão do próprio PC (127.0.0.1).</summary>
        public bool Local { get; init; }
        /// <summary>Celular fora de casa, pelo Tailscale (cai se o "fora de casa" for desligado).</summary>
        public bool ViaTailscale { get; init; }
        /// <summary>Aparelho pareado desta conexão (null = janela do próprio PC). Desconectar o aparelho derruba a conexão.</summary>
        public string? DeviceId { get; init; }
        /// <summary>Conexão de uma visita (3.27): só vê e troca o perfil.</summary>
        public bool Guest { get; init; }
        /// <summary>Intervalo mínimo entre status (setRate); 0 = a cada leitura do PC.</summary>
        public volatile int MinMs;
        public long LastSent;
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

    async Task DiscoveryLoop(CancellationToken ct)
    {
        // O celular também usa a resposta para achar este PC quando o IP muda (pela identidade, não pelo endereço).
        for (int attempt = 0; !ct.IsCancellationRequested; attempt++)
        {
            try
            {
                using var udp = new UdpClient(AddressFamily.InterNetwork);
                udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                if (OperatingSystem.IsWindows())
                {
                    // Sem isto, o Windows faz o próximo Receive falhar quando o celular já fechou a porta da busca
                    // (ICMP "porta inalcançável") e a descoberta parava de responder até reabrir o programa.
                    const int SIO_UDP_CONNRESET = -1744830452;
                    try { udp.Client.IOControl(SIO_UDP_CONNRESET, new byte[] { 0, 0, 0, 0 }, null); } catch { }
                }
                udp.Client.Bind(new IPEndPoint(IPAddress.Any, DiscoveryPort));
                byte[] reply = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(
                    new { app = AppId, name = PcName, port = Port, version = Version, id = ServerId, os = OsFamily, pcId = PcIdentity.Id }, Json));
                attempt = 0;
                int errors = 0;
                while (!ct.IsCancellationRequested)
                {
                    UdpReceiveResult r;
                    try { r = await udp.ReceiveAsync(ct); errors = 0; }
                    catch (SocketException) when (++errors < 10) { continue; }   // erro solto (ICMP de uma resposta anterior)
                    if (r.Buffer.Length > 64 || !IsLocalNetwork(r.RemoteEndPoint.Address)) continue;
                    if (Encoding.ASCII.GetString(r.Buffer).Trim() == "CV_DISCOVER")
                        try { await udp.SendAsync(reply, r.RemoteEndPoint, ct); } catch (SocketException) { }
                }
            }
            catch (OperationCanceledException) { return; }
            catch { /* porta UDP presa: tenta de novo (a descoberta é opcional, o celular ainda acha pelo último endereço) */ }
            try { await Task.Delay(TimeSpan.FromSeconds(Math.Min(60, 2 << Math.Min(attempt, 5))), ct); }
            catch { return; }
        }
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
            // O IPv6 do Tailscale (fd7a:115c:a1e0::/48) também é "único local", mas só vale com "fora de casa" ligado
            return (ip.IsIPv6LinkLocal || ip.IsIPv6UniqueLocal || ip.IsIPv6SiteLocal) && !Tailnet.InRange(ip);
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
    static void Netsh(string args)
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            using var p = Process.Start(new ProcessStartInfo("netsh.exe", args)
            { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true });
            p?.WaitForExit(10000);
        }
        catch { }
    }

    /// <summary>Tira as regras do firewall (ao desinstalar).</summary>
    public static void CloseFirewall()
    {
        Netsh($"advfirewall firewall delete rule name=\"{FirewallRule}\"");
        Netsh($"advfirewall firewall delete rule name=\"{FirewallAwayRule}\"");
    }

    static void OpenFirewall(int port, bool away)
    {
        CloseFirewall();
        string common = $"advfirewall firewall add rule name=\"{FirewallRule}\" dir=in action=allow profile=private,domain remoteip=localsubnet program=\"{Environment.ProcessPath}\"";
        Netsh($"{common} protocol=TCP localport={port}");
        Netsh($"{common} protocol=UDP localport={DiscoveryPort}");
        if (!away) return;
        // Fora de casa: só a porta TCP e só para os endereços do Tailscale, em qualquer perfil (o Windows pode marcar a
        // rede do Tailscale como Pública). O servidor ainda confere se a conexão chegou pela placa do Tailscale.
        string ts = $"advfirewall firewall add rule name=\"{FirewallAwayRule}\" dir=in action=allow profile=any program=\"{Environment.ProcessPath}\" protocol=TCP localport={port}";
        Netsh($"{ts} remoteip=100.64.0.0/10");
        Netsh($"{ts} remoteip=fd7a:115c:a1e0::/48");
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

#if WINDOWS
/// <summary>Uso da memória RAM pelo Windows (sem passar pelo LibreHardwareMonitor).</summary>
static class SystemInfo
{
    [StructLayout(LayoutKind.Sequential)]
    struct MemoryStatusEx
    {
        public uint Length, MemoryLoad;
        public ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, AvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx m);

    /// <summary>Memória RAM total em GB (arredondada), ou null.</summary>
    public static int? TotalRamGb()
    {
        var m = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        if (!GlobalMemoryStatusEx(ref m) || m.TotalPhys == 0) return null;
        // O Windows reserva um pouco para o vídeo integrado/firmware: arredonda para o tamanho comum mais próximo
        double gb = m.TotalPhys / 1073741824.0;
        int[] sizes = { 2, 4, 6, 8, 12, 16, 24, 32, 48, 64, 96, 128, 192, 256 };
        return sizes.FirstOrDefault(sz => sz >= gb - 0.01, (int)Math.Ceiling(gb));
    }

    /// <summary>Porcentagem da RAM em uso (com uma casa), ou null se o Windows não responder.</summary>
    public static float? RamLoad()
    {
        var m = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        if (!GlobalMemoryStatusEx(ref m) || m.TotalPhys == 0) return null;
        return (float)(100.0 * (m.TotalPhys - m.AvailPhys) / m.TotalPhys);
    }
}
#endif
