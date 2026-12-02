using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using AndroidX.Core.App;
using AndroidX.Wear.Ongoing;
using ControleVentoinhasMobile.Services;

namespace CentralRelogio;

/// <summary>
/// "Avisos no pulso": em segundo plano, lê o PC (pelo celular ou pelo Wi‑Fi do relógio) a cada 30 s (60 s com a tela apagada) e
///  - vibra forte quando aparece um alerta (temperatura no limite ou ventoinha parada);
///  - mostra os avisos do PC (download terminado, render pronto, jogo atualizado);
///  - avisa quando o PC vai desligar, com o botão Cancelar;
///  - mantém o bloco e a complicação em dia.
/// Liga e desliga pela chave do app; volta sozinho depois de reiniciar o relógio.
/// </summary>
[Service(Name = "com.juliofreitas.controleventoinhas.relogio.MonitorService", Exported = false,
    ForegroundServiceType = ForegroundService.TypeSpecialUse)]
[MetaData("android.app.PROPERTY_SPECIAL_USE_FGS_SUBTYPE", Value = "Avisos de temperatura e desligamento do PC da casa no pulso")]
public class MonitorService : Service
{
    public const string PrefOn = "monitor_on";
    const string ChOngoing = "monitor", ChAlert = "alerta", ChNotice = "avisos";
    const int IdOngoing = 1, IdAlert = 2, IdShutdown = 3, IdOffline = 4, IdOp = 5, IdNoticeBase = 100;
    const string ChOp = "atividade";
    const string ActionCancel = "com.juliofreitas.controleventoinhas.relogio.CANCELAR";

    CancellationTokenSource? _cts;
    bool _lastAlert, _offlineAlerted;
    string? _lastShutdownKey, _opKey;
    int _noticeSlot;

    static volatile TaskCompletionSource _nudge = new();

    /// <summary>Acorda o laço agora (um comando acabou de sair): o aviso de 30 s e a atividade no mostrador não podem esperar 30 s.</summary>
    public static void Nudge() { var t = _nudge; _nudge = new TaskCompletionSource(); t.TrySetResult(); }

    public static bool Enabled(Context ctx) => PcStore.P(ctx).GetBoolean(PrefOn, true);

    /// <summary>Liga ou desliga conforme a chave (e se o relógio está pareado).</summary>
    public static void Sync(Context ctx)
    {
        var i = new Intent(ctx, typeof(MonitorService));
        if (Enabled(ctx) && PcStore.Paired(ctx))
        {
            try
            {
                if (Build.VERSION.SdkInt >= BuildVersionCodes.O) ctx.StartForegroundService(i); else ctx.StartService(i);
            }
            catch { } // Android pode recusar começar do fundo; o app tenta de novo ao abrir.
        }
        else ctx.StopService(i);
    }

    public override IBinder? OnBind(Intent? intent) => null;

    public override StartCommandResult OnStartCommand(Intent? intent, StartCommandFlags flags, int startId)
    {
        ErrorReport.Install(this);
        Channels(this);
        var n = new Notification.Builder(this, ChOngoing)
            .SetSmallIcon(Resource.Mipmap.icone)
            .SetContentTitle("Central do PC")
            .SetContentText("Avisos do PC no pulso")
            .SetOngoing(true)
            .SetContentIntent(CpuComplicationService.OpenApp(this))
            .Build();
        try
        {
            if (Build.VERSION.SdkInt >= BuildVersionCodes.UpsideDownCake)
                StartForeground(IdOngoing, n, ForegroundService.TypeSpecialUse);
            else StartForeground(IdOngoing, n);
        }
        catch { StopSelf(); return StartCommandResult.NotSticky; }

        if (intent?.Action == ActionCancel)
            Task.Run(async () =>
            {
                try
                {
                    await PcStore.ShutdownAsync(this, "cancel");
                    BootSwitch.End(this);
                    Nm(this).Cancel(IdShutdown); Nm(this).Cancel(IdOp); _opKey = null;
                    Vibrate(this, new long[] { 0, 60 });
                    await PcStore.RefreshAsync(this);
                }
                catch { }
            });

        if (_cts == null)
        {
            _cts = new CancellationTokenSource();
            var s = PcStore.Load(this);
            _lastAlert = s.Alert;
            var ct = _cts.Token;
            Task.Run(() => Loop(ct));
        }
        return StartCommandResult.Sticky;
    }

    public override void OnDestroy()
    {
        _cts?.Cancel();
        _cts = null;
        base.OnDestroy();
    }

    async Task Loop(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                if (!PcStore.Paired(this)) { StopSelf(); return; }
                try
                {
                    var (s, unauth) = await PcStore.RefreshAsync(this, 8000);
                    if (unauth && !BootSwitch.Active(this)) { StopSelf(); return; }
                    if (s != null) { BootSwitch.ArrivedAt(this, s.Os); BootSwitch.WakeArrived(this, s.Name, s.Os); Check(s); }
                    OfflineWatch(s != null);
                    _ = ErrorReport.FlushAsync();
                    Operation();
                    await PcStore.RevertProfileIfDueAsync(this);
                }
                catch { }
                var pm = (PowerManager?)GetSystemService(PowerService);
                bool screenOn = pm?.IsInteractive ?? true;
                // Com um aviso de 30 s contando, olha a cada 4 s; esperando o PC ligar ou trocar de sistema, a cada 8 s.
                var now = PcStore.Load(this);
                int wait = now.ShutdownKind == "pending" ? 4_000 : BootSwitch.Active(this) || BootSwitch.Waking(this) ? 8_000
                    : now.ShutdownKind == "timer" ? 20_000 : screenOn ? 30_000 : 60_000;
                try { await Task.WhenAny(Task.Delay(wait, ct), _nudge.Task); ct.ThrowIfCancellationRequested(); } catch (System.OperationCanceledException) { return; }
            }
        }
        finally { }
    }

    /// <summary>
    /// Nenhum caminho (Bluetooth, Wi‑Fi, Tailscale) entregou leitura por 2 min seguidos: um único aviso, que some sozinho quando
    /// a conexão volta. Trocas rápidas de rota não avisam nada. Se o PC acabou de ser desligado de propósito (desligamento marcado
    /// ou comando do relógio nos últimos 20 min), é esperado e não avisa.
    /// </summary>
    void OfflineWatch(bool ok)
    {
        var nm = Nm(this);
        if (ok)
        {
            if (_offlineAlerted) { nm.Cancel(IdOffline); _offlineAlerted = false; }
            return;
        }
        var p = PcStore.P(this);
        long now = Java.Lang.JavaSystem.CurrentTimeMillis(), okAt = p.GetLong("s_okat", 0), seen = p.GetLong("sd_seen", 0);
        if (_offlineAlerted || okAt == 0 || now - okAt < 120_000 || now - seen < 20 * 60_000) return;
        _offlineAlerted = true;
        ErrorReport.Add("offline", "Relógio sem conexão com o PC há mais de 2 min", "Nenhum caminho (Bluetooth, Wi‑Fi ou Tailscale) entregou leitura.");
        nm.Notify(IdOffline, Note(ChAlert, "PC fora de alcance", "Nenhum caminho (Bluetooth, Wi‑Fi ou Tailscale) responde há mais de 2 minutos.").Build());
        Vibrate(this, new long[] { 0, 200, 120, 200 });
    }

    void Check(StatusDto s)
    {
        var nm = Nm(this);

        // Alerta: vibra forte só quando começa (não a cada leitura)
        bool alert = s.SafetyActive || s.Fans.Any(f => f.Alert);
        if (alert && !_lastAlert)
        {
            string what = s.SafetyActive ? "Temperatura no limite: ventoinhas no máximo."
                : "Ventoinha parada: " + string.Join(", ", s.Fans.Where(f => f.Alert).Select(f => f.Name));
            float? cpu = s.Temp("virtual:cpu")?.Value, gpu = s.Temp("virtual:gpu")?.Value;
            if (cpu != null || gpu != null) what += $" CPU {cpu:0}° · GPU {gpu:0}°";
            nm.Notify(IdAlert, Note(ChAlert, "⚠ Alerta no PC", what).Build());
            Vibrate(this, new long[] { 0, 400, 150, 400, 150, 400 });
        }
        else if (!alert && _lastAlert) nm.Cancel(IdAlert);
        _lastAlert = alert;

        // Avisos do PC: só os novos (id maior que o último visto) e de até 15 min atrás
        if (s.Notices is { Count: > 0 } notices)
        {
            var p = PcStore.P(this);
            long last = p.GetLong("notice_last", 0);
            bool first = last == 0;
            long max = last;
            foreach (var n in notices.OrderBy(n => n.Id))
            {
                if (n.Id <= last) continue;
                max = Math.Max(max, n.Id);
                // Na primeira vez só marca o que já existe, para não despejar avisos antigos.
                if (first || n.AgeSec > 15 * 60) continue;
                nm.Notify(IdNoticeBase + _noticeSlot++ % 8, Note(ChNotice, n.Title, n.Text).Build());
                Vibrate(this, new long[] { 0, 120, 100, 120 });
            }
            if (max != last) p.Edit()!.PutLong("notice_last", max)!.Apply();
        }

        // Desligamento: avisa uma vez por desligamento marcado, com Cancelar
        var sd = s.Shutdown;
        string? key = sd == null ? null : sd.Kind + "|" + (sd.Kind == "pending" ? sd.Action : sd.At ?? "");
        if (key != _lastShutdownKey)
        {
            _lastShutdownKey = key;
            if (sd == null || sd.Kind == "schedule") nm.Cancel(IdShutdown);
            else
            {
                var cancel = new Intent(this, typeof(MonitorService)).SetAction(ActionCancel);
                var pi = PendingIntent.GetForegroundService(this, 1, cancel, PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent);
                string title = sd.Kind == "pending" ? (sd.Action == "restart" ? "O PC vai reiniciar" : "O PC vai desligar") : "Desligamento marcado";
                var b = Note(sd.Kind == "pending" ? ChAlert : ChNotice, title, string.IsNullOrEmpty(sd.Text) ? PcStore.ShutdownLine(PcStore.Load(this)) ?? "" : sd.Text)
                    .AddAction(new Notification.Action.Builder(null, "Cancelar", pi).Build());
                if (sd.Kind == "pending" && sd.SecondsLeft is int left)
                    b.SetUsesChronometer(true).SetChronometerCountDown(true)
                     .SetWhen(Java.Lang.JavaSystem.CurrentTimeMillis() + left * 1000L).SetShowWhen(true);
                nm.Notify(IdShutdown, b.Build());
                Vibrate(this, sd.Kind == "pending" ? new long[] { 0, 250, 120, 250 } : new long[] { 0, 80 });
            }
        }
    }

    /// <summary>
    /// Atividade em andamento (Ongoing Activity) no mostrador, enquanto algo acontece no PC: contagem do desligamento ou do
    /// reinício (com o relógio da contagem), "Reiniciando no Debian 13…" e "Ligando FREITAS04…". Um toque abre o app na tela
    /// Energia, onde dá para cancelar; a notificação também traz o botão Cancelar. Some sozinha quando a operação termina.
    /// </summary>
    void Operation()
    {
        var nm = Nm(this);
        var s = PcStore.Load(this);
        string? text = null;
        long until = 0;
        bool cancel = false;
        if (s.Online && s.ShutdownKind is "pending" or "timer" && s.ShutdownUntil > Java.Lang.JavaSystem.CurrentTimeMillis())
        {
            until = s.ShutdownUntil;
            cancel = true;
            var sw = BootSwitch.Pending(this);
            text = s.ShutdownAction == "restart" ? (sw is { } w ? $"Reinicia no {BootSwitch.Show(w.Label)} em #t#" : "Reinicia em #t#") : "Desliga em #t#";
        }
        else if (BootSwitch.Pending(this) is { } p) text = $"Reiniciando no {BootSwitch.Show(p.Label)}…";
        else if (BootSwitch.Waking(this) && !s.Online) text = $"Ligando {s.Name}…";

        if (text == null) { if (_opKey != null) { nm.Cancel(IdOp); _opKey = null; } return; }
        string key = text + "|" + until / 1000;
        if (key == _opKey) return;
        _opKey = key;
        try
        {
            var open = new Intent(this, typeof(MainActivity)).AddFlags(ActivityFlags.NewTask | ActivityFlags.SingleTop).PutExtra("go", 2);
            var touch = PendingIntent.GetActivity(this, 2, open, PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent)!;
            var b = new NotificationCompat.Builder(this, ChOp)
                .SetSmallIcon(Resource.Mipmap.icone)!
                .SetContentTitle(text.Replace(" #t#", "").Replace("#t#", ""))!
                .SetCategory(NotificationCompat.CategoryProgress)!
                .SetOngoing(true)!
                .SetOnlyAlertOnce(true)!
                .SetContentIntent(touch)!;
            if (cancel)
            {
                var ci = new Intent(this, typeof(MonitorService)).SetAction(ActionCancel);
                b.AddAction(0, "Cancelar", PendingIntent.GetForegroundService(this, 1, ci, PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent));
            }
            var st = new Status.Builder().AddTemplate(text)!;
            if (until > 0) st.AddPart("t", new Status.TimerPart(until));
            new OngoingActivity.Builder(this, IdOp, b)
                .SetStaticIcon(Resource.Mipmap.icone)!
                .SetTouchIntent(touch)!
                .SetStatus(st.Build()!)!
                .Build()!
                .Apply(this);
            nm.Notify(IdOp, b.Build());
        }
        catch { /* sem a biblioteca ou o sistema recusou: o resto do aviso (notificação do desligamento) continua */ }
    }

    Notification.Builder Note(string channel, string title, string text) =>
        new Notification.Builder(this, channel)
            .SetSmallIcon(Resource.Mipmap.icone)
            .SetContentTitle(title)
            .SetContentText(text)
            .SetStyle(new Notification.BigTextStyle().BigText(text))
            .SetAutoCancel(true)
            .SetContentIntent(CpuComplicationService.OpenApp(this));

    static NotificationManager Nm(Context ctx) => (NotificationManager)ctx.GetSystemService(NotificationService)!;

    public static void Channels(Context ctx)
    {
        if (Build.VERSION.SdkInt < BuildVersionCodes.O) return;
        var nm = Nm(ctx);
        nm.CreateNotificationChannel(new NotificationChannel(ChOngoing, "Monitor em segundo plano", NotificationImportance.Min));
        var a = new NotificationChannel(ChAlert, "Alertas do PC", NotificationImportance.High);
        a.EnableVibration(false); // a vibração é nossa, com o padrão de cada aviso
        nm.CreateNotificationChannel(a);
        nm.CreateNotificationChannel(new NotificationChannel(ChOp, "Atividade no PC", NotificationImportance.Low));
        var n = new NotificationChannel(ChNotice, "Avisos do PC", NotificationImportance.Default);
        n.EnableVibration(false);
        nm.CreateNotificationChannel(n);
    }

    public static void Vibrate(Context ctx, long[] pattern)
    {
        try
        {
            Vibrator? v = Build.VERSION.SdkInt >= BuildVersionCodes.S
                ? ((VibratorManager?)ctx.GetSystemService(VibratorManagerService))?.DefaultVibrator
                : (Vibrator?)ctx.GetSystemService(VibratorService);
            v?.Vibrate(VibrationEffect.CreateWaveform(pattern, -1));
        }
        catch { }
    }
}

/// <summary>Religa o monitor depois que o relógio reinicia (se a chave estiver ligada).</summary>
[BroadcastReceiver(Name = "com.juliofreitas.controleventoinhas.relogio.BootReceiver", Exported = true)]
[IntentFilter(new[] { Intent.ActionBootCompleted, Intent.ActionMyPackageReplaced })]
public class BootReceiver : BroadcastReceiver
{
    public override void OnReceive(Context? context, Intent? intent)
    {
        if (context != null) MonitorService.Sync(context);
    }
}
