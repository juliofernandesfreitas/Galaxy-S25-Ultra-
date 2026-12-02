using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Android.Runtime;
using ControleVentoinhasMobile.Services;

namespace ControleVentoinhasMobile.Background;

/// <summary>
/// Serviço em primeiro plano que mantém a conexão com o PC com o app fechado, para os alertas chegarem.
/// O Android exige uma notificação fixa: ela mostra CPU, GPU, consumo e o perfil.
/// </summary>
[Register("com.juliofreitas.controleventoinhas.AlertService")]
public class AlertService : Service
{
    Timer? _timer;
    DateTime _lastUpdate;

    public static void Start(Context ctx)
    {
        var i = new Intent(ctx, typeof(AlertService));
        if (OperatingSystem.IsAndroidVersionAtLeast(26)) ctx.StartForegroundService(i);
        else ctx.StartService(i);
    }

    public static void Stop(Context ctx) => ctx.StopService(new Intent(ctx, typeof(AlertService)));

    public override IBinder? OnBind(Intent? intent) => null;

    public override StartCommandResult OnStartCommand(Intent? intent, StartCommandFlags flags, int startId)
    {
        var n = Notifications.Monitor(this, ConnectionStore.Name, "Conectando…");
        if (OperatingSystem.IsAndroidVersionAtLeast(34))
            StartForeground(Notifications.MonitorId, n, ForegroundService.TypeSpecialUse);
        else
            StartForeground(Notifications.MonitorId, n);
        if (!ConnectionStore.BackgroundWanted)
        {
            StopSelf();
            return StartCommandResult.NotSticky;
        }

        LiveService.Instance.Changed -= OnChanged;
        LiveService.Instance.Changed += OnChanged;
        if (!LiveService.Instance.Running) _ = LiveService.Instance.StartAsync();
        _timer ??= new Timer(_ =>
        {
            AlertMonitor.Tick();
            if (!LiveService.Instance.Running && ConnectionStore.HasPc) _ = LiveService.Instance.StartAsync();
            OnChanged();
        }, null, 5000, 15000);
        OnChanged();
        return StartCommandResult.Sticky;
    }

    void OnChanged()
    {
        if ((DateTime.UtcNow - _lastUpdate).TotalSeconds < 5) return;
        _lastUpdate = DateTime.UtcNow;
        var live = LiveService.Instance;
        var s = live.Status;
        string? text0 = null;
        string title = (s?.Name is { Length: > 0 } name ? name : ConnectionStore.Name) + (s?.ActiveProfile is { Length: > 0 } p ? $" · {p}" : "");
        if (!ConnectionStore.PersistentTemps)
        {
            title = ConnectionStore.Name;
            text0 = live.State == LinkState.Online ? "Avisos do PC ligados. Toque para abrir." : "Avisos ligados · sem conexão com o PC, tentando de novo…";
        }
        string text = text0 ?? (live.State != LinkState.Online || s == null
            ? (live.State == LinkState.Connecting ? "Conectando…" : "Sem conexão com o PC. Tentando de novo…")
            : string.Join(" · ", new[]
            {
                s.Temp("virtual:cpu")?.Value is { } c ? $"CPU {c:0}°" : null,
                s.Temp("virtual:gpu")?.Value is { } g ? $"GPU {g:0}°" : null,
                s.Perf?.PcPowerW is { } w ? $"{w:0} W" : null,
                s.Recording != null ? "● gravando" : null,
            }.Where(x => x != null)));
        // Desligamento nas próximas 2 horas: contagem regressiva na notificação fixa
        DateTime? end = null;
        if (live.State == LinkState.Online && s?.Shutdown is { SecondsLeft: int left } sd && left <= 2 * 3600)
        {
            end = DateTime.Now.AddSeconds(left);
            text = (sd.Kind == "pending" ? (sd.Action == "restart" ? "Reinicia" : "Desliga") + " em instantes" : $"Desliga às {end:HH:mm}") + (text.Length > 0 ? " · " + text : "");
        }
        try
        {
            var nm = (NotificationManager)GetSystemService(NotificationService)!;
            nm.Notify(Notifications.MonitorId, Notifications.Monitor(this, title, text, live: ConnectionStore.PersistentTemps && text0 == null, countdownTo: end));
        }
        catch { }
    }

    public override void OnDestroy()
    {
        LiveService.Instance.Changed -= OnChanged;
        _timer?.Dispose();
        _timer = null;
        base.OnDestroy();
    }
}
