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
        // Um canal por tipo de alerta, cada um com a sua vibração (dá para saber o que é sem olhar)
        foreach (var (kind, name, pattern) in Kinds)
        {
            var ch = new NotificationChannel(ChannelAlerts + "_" + kind, name, kind is "ses" or "pc" ? NotificationImportance.Default : NotificationImportance.High)
            {
                Description = "Vibração própria: " + name.ToLowerInvariant(),
            };
            ch.EnableVibration(true);
            ch.SetVibrationPattern(pattern);
            nm.CreateNotificationChannel(ch);
        }
        nm.CreateNotificationChannel(new NotificationChannel(ChannelMonitor, "Monitor em segundo plano", NotificationImportance.Low)
        {
            Description = "Notificação fixa com as temperaturas enquanto o app vigia o PC com a tela desligada",
        });
        _created = true;
    }

    /// <summary>Tipos de alerta: canal, nome e vibração (pausa, vibra, pausa, vibra… em ms).</summary>
    public static readonly (string Kind, string Name, long[] Pattern)[] Kinds =
    {
        ("temp", "Temperatura alta", new long[] { 0, 600, 200, 600, 200, 600 }),      // três longas: urgente
        ("fan", "Ventoinha parada", new long[] { 0, 150, 100, 150, 100, 150, 100, 150 }), // quatro curtinhas
        ("off", "PC desconectado", new long[] { 0, 800, 400, 800 }),                  // duas longas e lentas
        ("disk", "Disco com problema", new long[] { 0, 200, 150, 700 }),              // curta e longa
        ("ses", "Fim de sessão", new long[] { 0, 120 }),                              // um toque leve
        ("pc", "Avisos do PC (download, render, jogo)", new long[] { 0, 120, 120, 120 }), // dois toques leves
        ("pair", "Novo aparelho pareado", new long[] { 0, 300, 150, 300, 150, 300 }),    // três médias: segurança
        ("rel", "Relatórios de erro do relógio", new long[] { 0, 100, 80, 100 }),        // dois toques curtos
    };

    public static PendingIntent OpenApp(Context ctx)
    {
        var intent = new Intent(ctx, typeof(MainActivity));
        intent.SetFlags(ActivityFlags.SingleTop | ActivityFlags.ClearTop);
        return PendingIntent.GetActivity(ctx, 0, intent, PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent)!;
    }

    public static void Alert(Context ctx, string title, string text, int level, string kind = "")
    {
        EnsureChannels(ctx);
        int k = Array.FindIndex(Kinds, x => x.Kind == kind);
        string channel = k >= 0 ? ChannelAlerts + "_" + kind : ChannelAlerts;
        var b = new NotificationCompat.Builder(ctx, channel);
        if (k >= 0) b.SetVibrate(Kinds[k].Pattern);   // Android 7 (sem canais) usa direto
        var n = b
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

    public static Notification Monitor(Context ctx, string title, string text, bool live = false, DateTime? countdownTo = null)
    {
        EnsureChannels(ctx);
        // Android 16 / One UI 8: "atualização ao vivo" promovida = aparece na Now Bar da tela de bloqueio
        var extras = new Bundle();
        if (live) extras.PutBoolean("android.requestPromotedOngoing", true);
        var b = new NotificationCompat.Builder(ctx, ChannelMonitor);
        // Desligamento agendado: a contagem regressiva anda sozinha na notificação (e na Now Bar)
        if (countdownTo is DateTime end)
            b.SetShowWhen(true).SetWhen(new DateTimeOffset(end).ToUnixTimeMilliseconds()).SetUsesChronometer(true).SetChronometerCountDown(true);
        else
            b.SetShowWhen(false);
        return b
            .AddExtras(extras)
            .SetSmallIcon(Resource.Drawable.ic_stat_fan)
            .SetContentTitle(title)
            .SetContentText(text)
            .SetOngoing(true)
            .SetOnlyAlertOnce(true)
            .SetColor(unchecked((int)0xFF38BDF8))
            .SetContentIntent(OpenApp(ctx))
            .Build();
    }
}
