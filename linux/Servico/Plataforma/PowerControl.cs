using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace ControleVentoinhas;

/// <summary>
/// Ligar e desligar pelo celular, versão Linux (mesmos comandos e regras do Windows): suspender, bloquear a
/// tela, reiniciar e desligar com aviso de 30 s (na janela e nas notificações da área de trabalho, com
/// Cancelar), desligar num horário e quando a internet ficar parada (fim do download).
/// Tudo na thread do serviço.
/// </summary>
public sealed class PowerControl : IDisposable
{
    public const int CountdownSec = 30;
    static readonly TimeSpan IdleNeeded = TimeSpan.FromMinutes(10);
    const double BusyKBps = 150;

    readonly AppConfig _cfg;
    readonly Func<bool> _gameRunning;
    readonly UiTimer _countdown = new() { Interval = 1000 };
    DateTime? _firedFor;
    long _lastBytes;
    DateTime _lastSample, _idleSince;

    public string? PendingAction { get; private set; }
    public DateTime? PendingAt { get; private set; }
    public string? PendingReason { get; private set; }
    public bool AfterIdleNetwork { get; private set; }
    public double? DownKBps { get; private set; }
    /// <summary>Timer "desligar daqui a N minutos" (null = desligado). Vale só até desligar (não fica salvo).</summary>
    public DateTime? TimerAt { get; private set; }
    public int? TimerMinutes { get; private set; }

    /// <summary>Reiniciar no outro sistema (3.26): entrada do firmware que será armada só no fim do aviso de 30 s.</summary>
    BootEntry? _boot;
    string? _bootLabel;
    /// <summary>"linux" ou "windows" quando o reinício pendente é para o outro sistema (null = reinício normal).</summary>
    public string? PendingTarget => _boot == null ? null : BootSwitch.OsKey == "windows" ? "linux" : "windows";
    public string? PendingTargetLabel => _boot == null ? null : _bootLabel;

    /// <summary>Reinicia no outro sistema depois do aviso de 30 s (que dá para cancelar; só no fim o BootNext é armado).</summary>
    public void RestartInto(BootEntry entry, string label, string reason) => StartCountdown("restart", reason, entry, label, fromCommand: true);

    /// <summary>Espera antes de executar quando "sem aviso de 30 s" está ligado: dá tempo da resposta HTTP chegar e de cancelar.</summary>
    public const int ImmediateMs = 2000;


    /// <summary>Liga (minutos) ou desliga (null) o timer de desligar.</summary>
    public void SetTimer(int? minutes)
    {
        TimerMinutes = minutes;
        TimerAt = minutes is int m ? DateTime.Now.AddMinutes(m) : null;
    }

    public int? NetworkIdleSec => AfterIdleNetwork ? (int)Math.Max(0, (DateTime.Now - _idleSince).TotalSeconds) : null;

    /// <summary>Avisos para a área de trabalho (título, texto).</summary>
    public event Action<string, string>? Notify;

    public PowerControl(AppConfig cfg, Func<bool> gameRunning)
    {
        _cfg = cfg;
        _gameRunning = gameRunning;
        _countdown.Tick += (_, _) =>
        {
            if (PendingAction is string a && PendingAt is DateTime at && DateTime.Now >= at) Execute(a);
        };
    }

    public static readonly string[] Actions = { "sleep", "lock", "restart", "shutdown", "cancel" };

    public void Request(string action)
    {
        switch (action)
        {
            case "cancel": Cancel(); break;
            case "lock": Run("loginctl", "lock-sessions"); break;
            case "sleep": Later(1500, () => Run("systemctl", "suspend")); break;
            case "restart": StartCountdown("restart", "Pedido pelo celular.", fromCommand: true); break;
            case "shutdown": StartCountdown("shutdown", "Pedido pelo celular.", fromCommand: true); break;
        }
    }

    public void SetAfterIdleNetwork(bool on)
    {
        if (on && !AfterIdleNetwork)
        {
            _idleSince = DateTime.Now;
            _lastSample = default;
            DownKBps = null;
        }
        if (!on) DownKBps = null;
        AfterIdleNetwork = on;
    }

    /// <summary>Chamado a cada 20 s: horário agendado e fim do download.</summary>
    public void Tick()
    {
        var now = DateTime.Now;
        if (PowerPrefs.TryTime(_cfg.Power.ShutdownAt, out var at))
        {
            foreach (var day in new[] { now.Date, now.Date.AddDays(-1) })
            {
                var target = day + at;
                if (now < target || now >= target.AddMinutes(2) || _firedFor == day) continue;
                _firedFor = day;
                if (!(_cfg.Power.SkipIfGame && _gameRunning()))
                    StartCountdown("shutdown", $"Desligamento agendado para as {_cfg.Power.ShutdownAt}.");
            }
        }
        if (TimerAt is DateTime ta && now >= ta)
        {
            int min = TimerMinutes ?? 0;
            SetTimer(null);
            StartCountdown("shutdown", $"O timer de {min} min terminou.");
        }
        if (AfterIdleNetwork) SampleNetwork(now);
    }

    void SampleNetwork(DateTime now)
    {
        long bytes = ReceivedBytes();
        if (_lastSample != default && bytes >= _lastBytes)
        {
            double secs = (now - _lastSample).TotalSeconds;
            if (secs > 1)
            {
                DownKBps = Math.Round((bytes - _lastBytes) / 1024.0 / secs, 1);
                if (DownKBps > BusyKBps) _idleSince = now;
            }
        }
        _lastBytes = bytes;
        _lastSample = now;
        if (now - _idleSince < IdleNeeded || PendingAction != null) return;
        if (_cfg.Power.SkipIfGame && _gameRunning()) return;
        SetAfterIdleNetwork(false);
        StartCountdown("shutdown", "A internet ficou parada por 10 minutos: o download terminou.");
    }

    static long ReceivedBytes()
    {
        long sum = 0;
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up ||
                    ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                try { sum += ni.GetIPStatistics().BytesReceived; } catch { }
            }
        }
        catch { }
        return sum;
    }

    void StartCountdown(string action, string reason, BootEntry? boot = null, string? bootLabel = null, bool fromCommand = false)
    {
        bool now = fromCommand && _cfg.Power.SkipTimer;
        // Mesmo pedido já contando: ignora (com "sem aviso" ligado, o pedido novo troca o aviso de 30 s pela execução)
        if (PendingAction == action && _boot?.Id == boot?.Id && !(now && PendingAt is DateTime p && p > DateTime.Now.AddMilliseconds(ImmediateMs + 500))) return;
        _boot = boot; _bootLabel = bootLabel;
        PendingAction = action;
        if (now)
        {
            // Sem aviso de 30 s: executa em 2 s (a resposta ao celular sai antes da rede cair; "cancelar" ainda vale nesse tempo)
            PendingAt = DateTime.Now.AddMilliseconds(ImmediateMs);
            PendingReason = reason;
            _countdown.Start();
            return;
        }
        // CENTRALDOPC_COUNTDOWN: só para os testes (aviso mais curto)
        int sec = int.TryParse(Environment.GetEnvironmentVariable("CENTRALDOPC_COUNTDOWN"), out var t) && t is >= 1 and <= 30 ? t : CountdownSec;
        PendingAt = DateTime.Now.AddSeconds(sec);
        PendingReason = reason;
        _countdown.Start();
        string what = action == "restart" ? "reiniciar" : "desligar";
        Notify?.Invoke($"O PC vai {what} em {CountdownSec} s", reason + " Para cancelar, abra a Central do PC ou use o celular.");
    }

    public void Cancel()
    {
        bool had = PendingAction != null;
        _countdown.Stop();
        PendingAction = null;
        PendingAt = null;
        PendingReason = null;
        _boot = null; _bootLabel = null;
        if (had) Notify?.Invoke("Cancelado", "O PC não vai mais desligar.");
    }

    void Execute(string action)
    {
        var boot = _boot; var label = _bootLabel;
        _countdown.Stop();
        PendingAction = null; PendingAt = null; PendingReason = null;
        _boot = null; _bootLabel = null;
        if (boot != null)
        {
            // Só agora arma o BootNext (cancelar o aviso nunca deixa o boot armado)
            string? err = BootSwitch.Prepare(boot);
            if (err != null) Notify?.Invoke("Não reiniciei no " + label, err);
            else BootSwitch.Reboot();
            return;
        }
        Run("systemctl", action == "restart" ? "reboot" : "poweroff");
    }

    static void Later(int ms, Action a)
    {
        var t = new UiTimer { Interval = ms };
        t.Tick += (_, _) => { t.Dispose(); try { a(); } catch { } };
        t.Start();
    }

    static void Run(string file, string args)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo(file, args) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true });
            p?.WaitForExit(5000);
        }
        catch { }
    }

    public void Dispose() => _countdown.Dispose();

    // ================= Placa de rede (para ligar pelo celular com Wake-on-LAN) =================

    public sealed record NicInfo(string? Mac, string? Broadcast, bool Wired, string? Adapter);

    public static NicInfo? Nic(IPAddress? local)
    {
        if (local != null && local.IsIPv4MappedToIPv6) local = local.MapToIPv4();
        try
        {
            var all = NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up &&
                n.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)).ToList();
            NetworkInterface? ni = null;
            UnicastIPAddressInformation? addr = null;
            // Pelo Tailscale (celular fora de casa) a placa do pedido é a virtual: usa a de casa, com gateway, para o
            // celular guardar o endereço certo para ligar o PC quando voltar para o Wi‑Fi
            if (local != null && !IPAddress.IsLoopback(local) && !Tailnet.InRange(local))
                foreach (var n in all)
                    foreach (var ua in n.GetIPProperties().UnicastAddresses)
                        if (ni == null && ua.Address.Equals(local)) { ni = n; addr = ua; }
            if (ni == null)
                foreach (var n in all)
                {
                    var props = n.GetIPProperties();
                    if (!props.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork)) continue;
                    var ua = props.UnicastAddresses.FirstOrDefault(u => u.Address.AddressFamily == AddressFamily.InterNetwork);
                    if (ua != null) { ni = n; addr = ua; break; }
                }
            if (ni == null || addr == null) return null;

            var macBytes = ni.GetPhysicalAddress().GetAddressBytes();
            string? mac = macBytes.Length == 6 ? string.Join(":", macBytes.Select(b => b.ToString("X2"))) : null;
            string? broadcast = null;
            try
            {
                if (addr.Address.AddressFamily == AddressFamily.InterNetwork && addr.IPv4Mask is { } mask)
                {
                    var ip = addr.Address.GetAddressBytes(); var m = mask.GetAddressBytes();
                    if (ip.Length == 4 && m.Length == 4)
                        broadcast = new IPAddress(ip.Select((b, i) => (byte)(b | ~m[i])).ToArray()).ToString();
                }
            }
            catch { }
            bool wired = ni.NetworkInterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet
                         || ni.Name.StartsWith("en", StringComparison.Ordinal) || ni.Name.StartsWith("eth", StringComparison.Ordinal);
            if (ni.Name.StartsWith("wl", StringComparison.Ordinal)) wired = false;
            return new NicInfo(mac, broadcast, wired, ni.Name);
        }
        catch { return null; }
    }

    /// <summary>"Ubuntu 24.04.1 LTS", "Linux Mint 22"... (do /etc/os-release).</summary>
    public static string OsName()
    {
        try
        {
            foreach (var line in File.ReadLines("/etc/os-release"))
                if (line.StartsWith("PRETTY_NAME=", StringComparison.Ordinal)) return line[12..].Trim('"');
        }
        catch { }
        return "Linux";
    }
}
