using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace ControleVentoinhas;

/// <summary>
/// Ligar e desligar pelo celular: suspender, bloquear a tela, reiniciar e desligar (com aviso de 30 s na tela
/// do PC, que pode ser cancelado lá), desligar num horário e desligar quando a internet ficar parada
/// (fim do download). Tudo na thread da interface.
/// </summary>
public sealed class PowerControl : IDisposable
{
    public const int CountdownSec = 30;
    static readonly TimeSpan IdleNeeded = TimeSpan.FromMinutes(10);
    /// <summary>Acima disso (KB/s recebidos) a internet está "em uso": zera a contagem do download.</summary>
    const double BusyKBps = 150;

    readonly AppConfig _cfg;
    readonly Func<bool> _gameRunning;
    CountdownWindow? _win;
    DateTime? _firedFor;          // dia em que o horário agendado já disparou
    long _lastBytes;
    DateTime _lastSample, _idleSince;

    /// <summary>"restart" ou "shutdown" esperando o aviso de 30 s (null = nada).</summary>
    public string? PendingAction { get; private set; }
    public DateTime? PendingAt { get; private set; }
    public string? PendingReason { get; private set; }
    /// <summary>Desligar quando a internet ficar parada por 10 min. Vale só até desligar (não fica salvo).</summary>
    public bool AfterIdleNetwork { get; private set; }
    /// <summary>Download agora (KB/s), medido só com "desligar quando terminar o download" ligado.</summary>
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

    /// <summary>Aviso para a tela (bandeja): título e texto. Sempre na thread da interface.</summary>
    public event Action<string, string>? Notice;
    readonly SynchronizationContext? _ui = SynchronizationContext.Current;

    /// <summary>Liga (minutos) ou desliga (null) o timer de desligar.</summary>
    public void SetTimer(int? minutes)
    {
        TimerMinutes = minutes;
        TimerAt = minutes is int m ? DateTime.Now.AddMinutes(m) : null;
    }

    public int? NetworkIdleSec => AfterIdleNetwork ? (int)Math.Max(0, (DateTime.Now - _idleSince).TotalSeconds) : null;

    public PowerControl(AppConfig cfg, Func<bool> gameRunning)
    {
        _cfg = cfg;
        _gameRunning = gameRunning;
    }

    public static readonly string[] Actions = { "sleep", "lock", "restart", "shutdown", "cancel" };

    /// <summary>Pedido do celular. Suspender espera 1,5 s para a resposta chegar ao celular antes da rede cair.</summary>
    public void Request(string action)
    {
        switch (action)
        {
            case "cancel": Cancel(); break;
            case "lock": LockWorkStation(); break;
            case "sleep": Later(1500, () => Application.SetSuspendState(PowerState.Suspend, false, false)); break;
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
            // Hoje ou ontem (horário perto da meia-noite), com 2 minutos de tolerância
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
        if (_cfg.Power.SkipIfGame && _gameRunning()) return;   // espera o jogo fechar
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
        // Já está contando o mesmo pedido (com "sem aviso" ligado e um aviso de 30 s em andamento, o pedido novo vale)
        if (PendingAction == action && _boot?.Id == boot?.Id && !(fromCommand && _cfg.Power.SkipTimer && _win != null)) return;
        CloseWindow();
        _boot = boot; _bootLabel = bootLabel;
        if (fromCommand && _cfg.Power.SkipTimer)
        {
            // Sem a janela de 30 s: executa em 2 s (a resposta ao celular sai antes da rede cair; "cancelar" ainda vale nesse tempo)
            PendingAction = action;
            PendingAt = DateTime.Now.AddMilliseconds(ImmediateMs);
            PendingReason = reason;
            var at = PendingAt;
            Later(ImmediateMs, () => { if (PendingAction == action && PendingAt == at) Execute(action); });
            return;
        }
        if (Program.BeforeLogin)
        {
            // Sem janela (antes do login, conta SYSTEM, sessão 0): o aviso de 30 s existe só na API, e cancelar pelo celular vale
            PendingAction = action;
            PendingAt = DateTime.Now.AddSeconds(CountdownSec);
            PendingReason = reason;
            var due = PendingAt;
            Later(CountdownSec * 1000, () => { if (PendingAction == action && PendingAt == due) Execute(action); });
            return;
        }
        PendingAction = action;
        PendingAt = DateTime.Now.AddSeconds(CountdownSec);
        PendingReason = reason;
        var win = new CountdownWindow(action, reason, PendingAt.Value);
        win.Cancelled += () => { if (_win == win) { _win = null; Cancel(); } };
        win.Elapsed += () => { if (_win == win) Execute(action); };
        _win = win;
        win.Show();
        win.Activate();
    }

    public void Cancel()
    {
        CloseWindow();
        PendingAction = null;
        PendingAt = null;
        PendingReason = null;
        _boot = null; _bootLabel = null;
    }

    void CloseWindow()
    {
        var w = _win;
        _win = null;
        if (w != null && !w.IsDisposed) { w.Finish(); w.Close(); }
    }

    void Execute(string action)
    {
        var boot = _boot; var label = _bootLabel;
        CloseWindow();
        PendingAction = null; PendingAt = null; PendingReason = null;
        _boot = null; _bootLabel = null;
        if (boot != null)
        {
            // Só agora arma o BootNext (cancelar o aviso nunca deixa o boot armado). Programas lentos: fora da interface.
            _ = Task.Run(() =>
            {
                string? err = BootSwitch.Prepare(boot);
                if (err != null)
                {
                    void Fail() => Notice?.Invoke("Não reiniciei no " + label, err);
                    if (_ui != null) _ui.Post(_ => Fail(), null); else Fail();
                    return;
                }
                try
                {
                    Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "shutdown.exe"), "/r /t 3")
                        { UseShellExecute = false, CreateNoWindow = true });
                }
                catch { }
            });
            return;
        }
        // Sem /f: programa com trabalho não salvo pode segurar o desligamento (melhor do que perder o trabalho)
        try
        {
            Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "shutdown.exe"),
                action == "restart" ? "/r /t 0" : "/s /t 0") { UseShellExecute = false, CreateNoWindow = true });
        }
        catch { }
    }

    static void Later(int ms, Action a)
    {
        var t = new System.Windows.Forms.Timer { Interval = ms };
        t.Tick += (_, _) => { t.Stop(); t.Dispose(); try { a(); } catch { } };
        t.Start();
    }

    [DllImport("user32.dll")] static extern bool LockWorkStation();

    public void Dispose() => CloseWindow();

    // ================= Placa de rede (para ligar pelo celular com Wake-on-LAN) =================

    public sealed record NicInfo(string? Mac, string? Broadcast, bool Wired, string? Adapter);

    /// <summary>Placa de rede que tem o IP por onde o celular falou com o PC.</summary>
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
            // Pedido do próprio PC (ou endereço não encontrado): a placa com gateway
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
            if (addr.Address.AddressFamily == AddressFamily.InterNetwork && addr.IPv4Mask is { } mask)
            {
                var ip = addr.Address.GetAddressBytes(); var m = mask.GetAddressBytes();
                if (ip.Length == 4 && m.Length == 4)
                    broadcast = new IPAddress(ip.Select((b, i) => (byte)(b | ~m[i])).ToArray()).ToString();
            }
            bool wired = ni.NetworkInterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet or NetworkInterfaceType.FastEthernetT or NetworkInterfaceType.FastEthernetFx or NetworkInterfaceType.Ethernet3Megabit;
            return new NicInfo(mac, broadcast, wired, ni.Description);
        }
        catch { return null; }
    }

    public static string OsName()
    {
        var v = Environment.OSVersion.Version;
        return v.Major >= 10 ? (v.Build >= 22000 ? "Windows 11" : "Windows 10") : "Windows";
    }
}

/// <summary>Aviso na tela do PC: "vai desligar em 30 s", com Cancelar e Desligar agora.</summary>
sealed class CountdownWindow : Form
{
    readonly System.Windows.Forms.Timer _tick = new() { Interval = 250 };
    readonly Label _big;
    readonly DateTime _at;
    readonly string _verb;
    bool _done;

    public event Action? Cancelled;
    public event Action? Elapsed;

    public CountdownWindow(string action, string reason, DateTime at)
    {
        _at = at;
        _verb = action == "restart" ? "reiniciar" : "desligar";
        Text = "Central do PC";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false; MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        TopMost = true;
        ShowInTaskbar = true;
        ClientSize = new Size(440, 190);
        Font = Ui.F(9.5f);
        BackColor = Theme.Back;
        ForeColor = Theme.Text;

        _big = new Label { AutoSize = false, Location = new Point(20, 18), Size = new Size(400, 40), Font = Ui.Hud(17f), ForeColor = action == "restart" ? Theme.Warn : Theme.Danger };
        var why = new Label { AutoSize = false, Location = new Point(20, 64), Size = new Size(400, 60), ForeColor = Theme.SubText,
            Text = reason + "\nSalve o que estiver aberto, ou cancele aqui." };
        var cancel = new NiceButton("Cancelar", NiceButton.Kind.Primary) { Location = new Point(20, 136), Width = 190, Height = 36 };
        var now = new NiceButton(action == "restart" ? "Reiniciar agora" : "Desligar agora", NiceButton.Kind.Danger) { Location = new Point(230, 136), Width = 190, Height = 36 };
        cancel.Click += (_, _) => Close();
        now.Click += (_, _) => { if (_done) return; _done = true; Elapsed?.Invoke(); };
        Controls.AddRange(new Control[] { _big, why, cancel, now });
        CancelButton = cancel;
        HandleCreated += (_, _) => AppInfo.StyleTitleBar(this);

        _tick.Tick += (_, _) => UpdateText();
        UpdateText();
        _tick.Start();
    }

    void UpdateText()
    {
        if (_done) return;
        int left = (int)Math.Ceiling((_at - DateTime.Now).TotalSeconds);
        if (left <= 0) { _done = true; _tick.Stop(); Elapsed?.Invoke(); return; }
        _big.Text = $"O PC vai {_verb} em {left} s";
    }

    /// <summary>Fecha sem contar como cancelamento (já executou, ou outro aviso tomou o lugar).</summary>
    public void Finish() { _done = true; _tick.Stop(); }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _tick.Stop();
        _tick.Dispose();
        if (!_done) { _done = true; Cancelled?.Invoke(); }
        base.OnFormClosed(e);
    }
}
