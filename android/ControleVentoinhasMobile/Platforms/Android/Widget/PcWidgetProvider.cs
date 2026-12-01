using Android.App;
using Android.Appwidget;
using Android.Content;
using Android.OS;
using Android.Widget;
using ControleVentoinhasMobile.Services;

namespace ControleVentoinhasMobile.Widgets;

/// <summary>
/// Widget da tela inicial: temperatura e uso de CPU/GPU, FPS, perfil ativo e quatro botões de perfil.
/// Atualiza a cada minuto sozinho (alarme) e a cada 3 s enquanto o app está aberto.
/// </summary>
[BroadcastReceiver(Label = "Central do PC", Exported = true)]
[IntentFilter(new[] { AppWidgetManager.ActionAppwidgetUpdate })]
[MetaData("android.appwidget.provider", Resource = "@xml/widget_pc_info")]
public class PcWidgetProvider : AppWidgetProvider
{
    public const string ActionRefresh = "com.juliofreitas.controleventoinhas.WIDGET_REFRESH";
    public const string ActionProfile = "com.juliofreitas.controleventoinhas.WIDGET_PROFILE";
    const string ExtraProfile = "profile";
    static readonly int[] ProfileIds = { Resource.Id.w_p0, Resource.Id.w_p1, Resource.Id.w_p2, Resource.Id.w_p3 };

    public override void OnEnabled(Context? context)
    {
        base.OnEnabled(context);
        if (context != null) ScheduleAlarm(context, true);
    }

    public override void OnDisabled(Context? context)
    {
        base.OnDisabled(context);
        if (context != null) ScheduleAlarm(context, false);
    }

    public override void OnUpdate(Context? context, AppWidgetManager? manager, int[]? ids)
    {
        if (context == null) return;
        Render(context, null);
        ScheduleAlarm(context, true);
        FetchAsync(context, null);
    }

    public override void OnReceive(Context? context, Intent? intent)
    {
        base.OnReceive(context, intent);
        if (context == null || intent == null) return;
        switch (intent.Action)
        {
            case ActionRefresh:
                FetchAsync(context, null);
                break;
            case ActionProfile:
                if (intent.GetStringExtra(ExtraProfile) is { } name)
                {
                    Render(context, name); // mostra a escolha na hora
                    FetchAsync(context, name);
                }
                break;
        }
    }

    /// <summary>Busca o status (e troca o perfil, se pedido) em segundo plano e redesenha o widget.</summary>
    void FetchAsync(Context context, string? profile)
    {
        var pending = GoAsync();
        Task.Run(async () =>
        {
            try
            {
                if (!ConnectionStore.HasPc) return;
                // Acha o PC se ele mudou de IP ou se está no outro sistema (Windows/Linux)
                var s = await LiveService.CallAnyAsync((api, ct) => profile != null ? api.SetProfileAsync(profile, ct) : api.GetStatusAsync(ct));
                WidgetBridge.Save(s);
                Preferences.Set("widget_offline", false);
            }
            catch
            {
                Preferences.Set("widget_offline", true);
            }
            finally
            {
                try { Render(context, null); ShutdownWidgetProvider.Render(context); } catch { }
                pending?.Finish();
            }
        });
    }

    static PendingIntent Broadcast(Context ctx, string action, int request, string? profile = null)
    {
        var i = new Intent(ctx, typeof(PcWidgetProvider)).SetAction(action);
        if (profile != null) i.PutExtra(ExtraProfile, profile);
        return PendingIntent.GetBroadcast(ctx, request, i, PendingIntentFlags.UpdateCurrent | PendingIntentFlags.Immutable)!;
    }

    static void ScheduleAlarm(Context ctx, bool on)
    {
        var am = (AlarmManager?)ctx.GetSystemService(Context.AlarmService);
        if (am == null) return;
        var pi = Broadcast(ctx, ActionRefresh, 1000);
        am.Cancel(pi);
        if (on)
            am.SetRepeating(AlarmType.ElapsedRealtime, SystemClock.ElapsedRealtime() + 60_000, 60_000, pi);
    }

    /// <summary>Redesenha todos os widgets com o último status salvo.</summary>
    public static void Render(Context ctx, string? pendingProfile)
    {
        var mgr = AppWidgetManager.GetInstance(ctx);
        var ids = mgr?.GetAppWidgetIds(new ComponentName(ctx, Java.Lang.Class.FromType(typeof(PcWidgetProvider))));
        if (mgr == null || ids == null || ids.Length == 0) return;

        var v = new RemoteViews(ctx.PackageName, Resource.Layout.widget_pc);
        var (s, when) = WidgetBridge.Load();
        bool offline = Preferences.Get("widget_offline", false) || (DateTime.Now - when).TotalMinutes > 3;

        // Abrir o app ao tocar no corpo do widget
        var open = MainActivity.OpenIntent(ctx);
        if (open != null)
            v.SetOnClickPendingIntent(Resource.Id.w_values,
                PendingIntent.GetActivity(ctx, 2000, open, PendingIntentFlags.UpdateCurrent | PendingIntentFlags.Immutable));
        v.SetOnClickPendingIntent(Resource.Id.w_refresh, Broadcast(ctx, ActionRefresh, 1001));

        if (!ConnectionStore.HasPc || s == null)
        {
            v.SetTextViewText(Resource.Id.w_title, ConnectionStore.HasPc ? "CENTRAL DO PC · SEM DADOS" : "ABRA O APP PARA CONECTAR");
            v.SetTextColor(Resource.Id.w_dot, Android.Graphics.Color.ParseColor("#94A3B8"));
            foreach (var id in ProfileIds) v.SetViewVisibility(id, Android.Views.ViewStates.Invisible);
            mgr.UpdateAppWidget(ids, v);
            return;
        }

        v.SetTextViewText(Resource.Id.w_title, (s.Name is { Length: > 0 } n ? n : ConnectionStore.Name).ToUpperInvariant());
        v.SetTextColor(Resource.Id.w_dot, Android.Graphics.Color.ParseColor(
            s.SafetyActive || s.Fans.Any(f => f.Alert) ? "#F85A64" : offline ? "#94A3B8" : s.Paused ? "#F59E0B" : "#10B981"));
        v.SetTextViewText(Resource.Id.w_time, offline ? $"offline · {when:HH:mm}" : when.ToString("HH:mm"));

        float? cpu = s.Temp("virtual:cpu")?.Value, gpu = s.Temp("virtual:gpu")?.Value;
        v.SetTextViewText(Resource.Id.w_cpu_temp, cpu is { } c ? $"{c:0}°" : "--°");
        v.SetTextColor(Resource.Id.w_cpu_temp, HeatColor(cpu));
        v.SetTextViewText(Resource.Id.w_gpu_temp, gpu is { } g ? $"{g:0}°" : "--°");
        v.SetTextColor(Resource.Id.w_gpu_temp, HeatColor(gpu));
        v.SetTextViewText(Resource.Id.w_cpu_load, s.Perf?.CpuLoad is { } cl ? $"{cl:0}% uso" : "");
        v.SetTextViewText(Resource.Id.w_gpu_load, s.Perf?.GpuLoad is { } gl ? $"{gl:0}% uso" : "");
        v.SetTextViewText(Resource.Id.w_fps, s.Perf?.Fps is { } fps && !offline ? $"{fps:0}" : "--");

        string active = pendingProfile ?? s.ActiveProfile;
        v.SetTextViewText(Resource.Id.w_profile, s.Paused ? "pausado (BIOS)" : active);

        // Até 4 perfis; o "BIOS (automático)" fica por último se não couber
        var profiles = s.Profiles.Where(p => !p.StartsWith("BIOS", StringComparison.OrdinalIgnoreCase))
            .Concat(s.Profiles.Where(p => p.StartsWith("BIOS", StringComparison.OrdinalIgnoreCase)))
            .Take(ProfileIds.Length).ToList();
        for (int i = 0; i < ProfileIds.Length; i++)
        {
            int id = ProfileIds[i];
            if (i >= profiles.Count) { v.SetViewVisibility(id, Android.Views.ViewStates.Gone); continue; }
            string p = profiles[i];
            bool on = p == active;
            v.SetViewVisibility(id, Android.Views.ViewStates.Visible);
            v.SetTextViewText(id, Short(p));
            v.SetInt(id, "setBackgroundResource", on ? Resource.Drawable.widget_btn_on : Resource.Drawable.widget_btn);
            v.SetTextColor(id, Android.Graphics.Color.ParseColor(on ? "#04121C" : "#F1F5F9"));
            v.SetOnClickPendingIntent(id, Broadcast(ctx, ActionProfile, 1100 + i, p));
        }
        mgr.UpdateAppWidget(ids, v);
    }

    static string Short(string profile) => profile.StartsWith("BIOS", StringComparison.OrdinalIgnoreCase)
        ? "BIOS" : profile.ToUpperInvariant();

    static Android.Graphics.Color HeatColor(float? t) => Android.Graphics.Color.ParseColor(t switch
    {
        null => "#94A3B8",
        < 60 => "#10B981",
        < 75 => "#F59E0B",
        _ => "#F85A64"
    });
}
