using Android.App;
using Android.Appwidget;
using Android.Content;
using Android.OS;
using Android.Widget;
using ControleVentoinhasMobile.Services;

namespace ControleVentoinhasMobile.Widgets;

/// <summary>
/// Widget da contagem regressiva do desligamento (PC 3.21+): timer, horário de todo dia, aviso de 30 s e
/// "quando o download acabar". A contagem anda sozinha (Chronometer), sem gastar bateria; os botões ligam
/// um timer de 30 min, 1 h ou 2 h, somam 30 min ou cancelam.
/// </summary>
[BroadcastReceiver(Label = "Desligamento do PC", Exported = true)]
[IntentFilter(new[] { AppWidgetManager.ActionAppwidgetUpdate })]
[MetaData("android.appwidget.provider", Resource = "@xml/widget_shutdown_info")]
public class ShutdownWidgetProvider : AppWidgetProvider
{
    const string ActionRefresh = "com.juliofreitas.controleventoinhas.SHUTDOWN_REFRESH";
    const string ActionDo = "com.juliofreitas.controleventoinhas.SHUTDOWN_DO";
    const string ExtraWhat = "what";
    static readonly int[] Buttons = { Resource.Id.sd_b0, Resource.Id.sd_b1, Resource.Id.sd_b2 };

    public override void OnEnabled(Context? context)
    {
        base.OnEnabled(context);
        if (context != null) Alarm(context, true);
    }

    public override void OnDisabled(Context? context)
    {
        base.OnDisabled(context);
        if (context != null) Alarm(context, false);
    }

    public override void OnUpdate(Context? context, AppWidgetManager? manager, int[]? ids)
    {
        if (context == null) return;
        Render(context);
        Alarm(context, true);
        Fetch(context, null);
    }

    public override void OnReceive(Context? context, Intent? intent)
    {
        base.OnReceive(context, intent);
        if (context == null || intent == null) return;
        if (intent.Action == ActionRefresh) Fetch(context, null);
        else if (intent.Action == ActionDo && intent.GetStringExtra(ExtraWhat) is { } what) Fetch(context, what);
    }

    /// <summary>Faz a ação pedida (timer, +30 min, cancelar), busca o status e redesenha.</summary>
    void Fetch(Context context, string? what)
    {
        var pending = GoAsync();
        Task.Run(async () =>
        {
            string? error = null;
            try
            {
                if (!ConnectionStore.HasPc) return;
                if (what != null) await DoAsync(what);
                var s = await LiveService.CallAnyAsync((api, ct) => api.GetStatusAsync(ct));
                WidgetBridge.Save(s);
                Preferences.Set("widget_offline", false);
            }
            catch (Exception ex)
            {
                Preferences.Set("widget_offline", true);
                if (what != null) error = ex is ApiException { Status: System.Net.HttpStatusCode.NotFound } or ApiException { Status: System.Net.HttpStatusCode.BadRequest }
                    ? "Atualize a Central do PC (3.21 ou mais nova)" : "Sem conexão com o PC";
            }
            finally
            {
                try { Render(context, error); PcWidgetProvider.Render(context, null); } catch { }
                pending?.Finish();
            }
        });
    }

    static async Task DoAsync(string what)
    {
        var (s, when) = WidgetBridge.Load();
        var sd = s?.Shutdown;
        object body;
        string path = "/api/power/schedule";
        switch (what)
        {
            case "t30": body = new { timerMinutes = 30 }; break;
            case "t60": body = new { timerMinutes = 60 }; break;
            case "t120": body = new { timerMinutes = 120 }; break;
            case "plus30":
                int left = Remaining(sd, when) is TimeSpan r ? (int)Math.Ceiling(r.TotalMinutes) : 0;
                body = new { timerMinutes = Math.Clamp(left + 30, 1, 1440) };
                break;
            case "cancel":
                if (sd?.Kind == "pending") { path = "/api/power"; body = new { action = "cancel" }; }
                else if (sd?.Kind == "download") body = new { afterIdleNetwork = false };
                else body = new { timerMinutes = (int?)null };
                break;
            default: return;
        }
        await LiveService.CallAnyAsync((api, ct) => api.PostAsync<PowerDto>(path, body, ct));
    }

    /// <summary>Quanto falta, contando a partir de quando o status chegou (o relógio do PC pode estar diferente).</summary>
    static TimeSpan? Remaining(ShutdownDto? sd, DateTime when) =>
        sd?.SecondsLeft is int secs ? TimeSpan.FromSeconds(secs) - (DateTime.Now - when) : null;

    static PendingIntent Broadcast(Context ctx, string action, int request, string? what = null)
    {
        var i = new Intent(ctx, typeof(ShutdownWidgetProvider)).SetAction(action);
        if (what != null) i.PutExtra(ExtraWhat, what);
        return PendingIntent.GetBroadcast(ctx, request, i, PendingIntentFlags.UpdateCurrent | PendingIntentFlags.Immutable)!;
    }

    /// <summary>Confere o PC a cada 15 min (o Android junta com outros alarmes; a contagem anda sozinha no meio).</summary>
    static void Alarm(Context ctx, bool on)
    {
        if (ctx.GetSystemService(Context.AlarmService) is not AlarmManager am) return;
        var pi = Broadcast(ctx, ActionRefresh, 3000);
        am.Cancel(pi);
        if (on) am.SetInexactRepeating(AlarmType.ElapsedRealtime, SystemClock.ElapsedRealtime() + 15 * 60_000, AlarmManager.IntervalFifteenMinutes, pi);
    }

    /// <summary>Quando a contagem chega a zero: redesenha (mostra "desligando") e confere o PC.</summary>
    static void AlarmAtEnd(Context ctx, long elapsedAt)
    {
        if (ctx.GetSystemService(Context.AlarmService) is not AlarmManager am) return;
        var pi = Broadcast(ctx, ActionRefresh, 3001);
        am.Cancel(pi);
        if (elapsedAt > 0) am.Set(AlarmType.ElapsedRealtime, elapsedAt + 2000, pi);
    }

    static Android.Graphics.Color C(string hex) => Android.Graphics.Color.ParseColor(hex);

    /// <summary>Redesenha todos os widgets de desligamento com o último status salvo.</summary>
    public static void Render(Context ctx, string? error = null)
    {
        var mgr = AppWidgetManager.GetInstance(ctx);
        var ids = mgr?.GetAppWidgetIds(new ComponentName(ctx, Java.Lang.Class.FromType(typeof(ShutdownWidgetProvider))));
        if (mgr == null || ids == null || ids.Length == 0) return;

        var v = new RemoteViews(ctx.PackageName, Resource.Layout.widget_shutdown);
        var (s, when) = WidgetBridge.Load();
        bool offline = Preferences.Get("widget_offline", false) || (DateTime.Now - when).TotalMinutes > 20;
        // Toque na contagem: abre a tela Ligar e desligar o PC
        var open = new Intent(Intent.ActionView, Android.Net.Uri.Parse("cventoinhas://abrir?rota=//mais/ligar"))
            .SetPackage(ctx.PackageName)!.AddFlags(ActivityFlags.NewTask | ActivityFlags.SingleTop)!;
        v.SetOnClickPendingIntent(Resource.Id.sd_body, PendingIntent.GetActivity(ctx, 3100, open, PendingIntentFlags.UpdateCurrent | PendingIntentFlags.Immutable));
        v.SetOnClickPendingIntent(Resource.Id.sd_refresh, Broadcast(ctx, ActionRefresh, 3002));
        v.SetTextViewText(Resource.Id.sd_title, s?.Name is { Length: > 0 } n ? "DESLIGA · " + n.ToUpperInvariant() : "DESLIGAMENTO DO PC");

        void Big(string text, string color)
        {
            v.SetViewVisibility(Resource.Id.sd_clock, Android.Views.ViewStates.Gone);
            v.SetViewVisibility(Resource.Id.sd_big, Android.Views.ViewStates.Visible);
            v.SetTextViewText(Resource.Id.sd_big, text);
            v.SetTextColor(Resource.Id.sd_big, C(color));
        }
        void SetButtons(params (string Label, string What, string Color)[] list)
        {
            for (int i = 0; i < Buttons.Length; i++)
            {
                if (i >= list.Length) { v.SetViewVisibility(Buttons[i], Android.Views.ViewStates.Gone); continue; }
                v.SetViewVisibility(Buttons[i], Android.Views.ViewStates.Visible);
                v.SetTextViewText(Buttons[i], list[i].Label);
                v.SetTextColor(Buttons[i], C(list[i].Color));
                v.SetOnClickPendingIntent(Buttons[i], Broadcast(ctx, ActionDo, 3200 + i * 10 + list[i].What.Length, list[i].What));
            }
        }

        long endAt = 0;
        var sd = s?.Shutdown;
        if (!ConnectionStore.HasPc || s == null)
        {
            Big("--:--", "#64748B");
            v.SetTextViewText(Resource.Id.sd_text, ConnectionStore.HasPc ? "Sem dados do PC ainda" : "Abra o app para conectar no PC");
            SetButtons();
        }
        else if (sd == null)
        {
            Big("--:--", "#64748B");
            v.SetTextViewText(Resource.Id.sd_text, error ?? (offline ? $"PC sem conexão desde {when:HH:mm}" : "Nada agendado · desligar daqui a:"));
            SetButtons(("30 MIN", "t30", "#F59E0B"), ("1 H", "t60", "#F59E0B"), ("2 H", "t120", "#F59E0B"));
        }
        else
        {
            string color = sd.Kind == "pending" ? "#F85A64" : sd.Kind == "download" ? "#38BDF8" : "#F59E0B";
            v.SetTextColor(Resource.Id.sd_icon, C(color));
            if (Remaining(sd, when) is TimeSpan left)
            {
                if (left <= TimeSpan.Zero)
                {
                    Big(offline ? "OFF" : "00:00", color);
                    v.SetTextViewText(Resource.Id.sd_text, error ?? (offline ? "O PC desligou (ou saiu da rede)" : "Desligando…"));
                }
                else
                {
                    endAt = SystemClock.ElapsedRealtime() + (long)left.TotalMilliseconds;
                    v.SetViewVisibility(Resource.Id.sd_big, Android.Views.ViewStates.Gone);
                    v.SetViewVisibility(Resource.Id.sd_clock, Android.Views.ViewStates.Visible);
                    v.SetChronometer(Resource.Id.sd_clock, endAt, null, true);
                    if (OperatingSystem.IsAndroidVersionAtLeast(24)) v.SetChronometerCountDown(Resource.Id.sd_clock, true);
                    v.SetTextColor(Resource.Id.sd_clock, C(color));
                    v.SetTextViewText(Resource.Id.sd_text, error ?? sd.Text);
                }
            }
            else
            {
                Big("⇣", color);
                v.SetTextViewText(Resource.Id.sd_text, error ?? sd.Text);
            }
            switch (sd.Kind)
            {
                case "pending": SetButtons(("CANCELAR", "cancel", "#F85A64")); break;
                case "timer": SetButtons(("+30 MIN", "plus30", "#F59E0B"), ("CANCELAR", "cancel", "#F1F5F9")); break;
                case "download": SetButtons(("CANCELAR", "cancel", "#F1F5F9")); break;
                default: SetButtons(("30 MIN", "t30", "#F59E0B"), ("1 H", "t60", "#F59E0B"), ("2 H", "t120", "#F59E0B")); break;
            }
        }
        mgr.UpdateAppWidget(ids, v);
        AlarmAtEnd(ctx, endAt);
    }
}
