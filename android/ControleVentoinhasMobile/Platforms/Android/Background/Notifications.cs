using Android.App;
using Android.Content;
using Android.OS;
using AndroidX.Core.App;

namespace ControleVentoinhasMobile.Background;

/// <summary>Canais e notificações do app (alertas e a notificação fixa do monitor).</summary>
static class Notifications
{
    public const string ChannelAlerts = "alertas", ChannelMonitor = "monitor";
    public const int MonitorId = 1001;
    static int _next = 2000;
    static bool _created;

    public static void EnsureChannels(Context ctx)
    {
        if (_created || !OperatingSystem.IsAndroidVersionAtLeast(26)) { _created = true; return; }
        var nm = (NotificationManager)ctx.GetSystemService(Context.NotificationService)!;
        nm.CreateNotificationChannel(new NotificationChannel(ChannelAlerts, "Alertas do PC", NotificationImportance.High)
        {
            Description = "Temperatura alta, ventoinha parada, disco com problema, PC desconectado e fim de sessão",
        });
        nm.CreateNotificationChannel(new NotificationChannel(ChannelMonitor, "Monitor em segundo plano", NotificationImportance.Low)
        {
            Description = "Notificação fixa com as temperaturas enquanto o app vigia o PC com a tela desligada",
        });
        _created = true;
    }

    public static PendingIntent OpenApp(Context ctx)
    {
        var intent = new Intent(ctx, typeof(MainActivity));
        intent.SetFlags(ActivityFlags.SingleTop | ActivityFlags.ClearTop);
        return PendingIntent.GetActivity(ctx, 0, intent, PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent)!;
    }

    public static void Alert(Context ctx, string title, string text, int level)
    {
        EnsureChannels(ctx);
        var n = new NotificationCompat.Builder(ctx, ChannelAlerts)
            .SetSmallIcon(Resource.Drawable.ic_stat_fan)
            .SetContentTitle(title)
            .SetContentText(text)
            .SetStyle(new NotificationCompat.BigTextStyle().BigText(text))
            .SetColor(level >= 2 ? unchecked((int)0xFFF85A64) : level == 1 ? unchecked((int)0xFFF59E0B) : unchecked((int)0xFF10B981))
            .SetPriority(level >= 1 ? NotificationCompat.PriorityHigh : NotificationCompat.PriorityDefault)
            .SetAutoCancel(true)
            .SetContentIntent(OpenApp(ctx))
            .Build();
        try { NotificationManagerCompat.From(ctx).Notify(_next++, n); } catch { } // sem permissão: ignora
    }

    public static Notification Monitor(Context ctx, string title, string text, bool live = false)
    {
        EnsureChannels(ctx);
        // Android 16 / One UI 8: "atualização ao vivo" promovida = aparece na Now Bar da tela de bloqueio
        var extras = new Bundle();
        if (live) extras.PutBoolean("android.requestPromotedOngoing", true);
        return new NotificationCompat.Builder(ctx, ChannelMonitor)
            .AddExtras(extras)
            .SetSmallIcon(Resource.Drawable.ic_stat_fan)
            .SetContentTitle(title)
            .SetContentText(text)
            .SetOngoing(true)
            .SetOnlyAlertOnce(true)
            .SetShowWhen(false)
            .SetColor(unchecked((int)0xFF38BDF8))
            .SetContentIntent(OpenApp(ctx))
            .Build();
    }
}
