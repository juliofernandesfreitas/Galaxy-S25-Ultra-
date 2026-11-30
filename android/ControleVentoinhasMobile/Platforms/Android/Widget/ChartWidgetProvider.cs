using System.Text.Json;
using Android.App;
using Android.Appwidget;
using Android.Content;
using Android.Graphics;
using Android.OS;
using Android.Widget;
using ControleVentoinhasMobile.Services;
using AColor = Android.Graphics.Color;
using Paint = Android.Graphics.Paint;
using Canvas = Android.Graphics.Canvas;

namespace ControleVentoinhasMobile.Widgets;

/// <summary>
/// Widget grande: temperatura de CPU e GPU na última hora, em gráfico. Busca o histórico no PC a cada
/// 5 minutos (e ao tocar no ⟳); o gráfico é desenhado pelo app numa imagem.
/// </summary>
[BroadcastReceiver(Label = "Central do PC · gráfico", Exported = true)]
[IntentFilter(new[] { AppWidgetManager.ActionAppwidgetUpdate })]
[MetaData("android.appwidget.provider", Resource = "@xml/widget_chart_info")]
public class ChartWidgetProvider : AppWidgetProvider
{
    public const string ActionRefresh = "com.juliofreitas.controleventoinhas.CHART_REFRESH";
    const string KData = "widget_chart", KTime = "widget_chart_time";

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
        Render(context);
        ScheduleAlarm(context, true);
        Fetch(context);
    }

    public override void OnAppWidgetOptionsChanged(Context? context, AppWidgetManager? manager, int appWidgetId, Bundle? newOptions)
    {
        base.OnAppWidgetOptionsChanged(context, manager, appWidgetId, newOptions);
        if (context != null) Render(context);   // mudou de tamanho: redesenha na medida nova
    }

    public override void OnReceive(Context? context, Intent? intent)
    {
        base.OnReceive(context, intent);
        if (context != null && intent?.Action == ActionRefresh) Fetch(context);
    }

    void Fetch(Context context)
    {
        var pending = GoAsync();
        Task.Run(async () =>
        {
            try
            {
                if (!ConnectionStore.HasPc) return;
                // Acha o PC se ele mudou de IP ou se está no outro sistema (Windows/Linux)
                var h = await LiveService.CallAnyAsync((api, ct) => api.GetAsync<HistoryDto>("/api/history?minutes=60&points=120", ct));
                var cpu = Pick(h, "t:virtual:cpu");
                var gpu = Pick(h, "t:virtual:gpu");
                Preferences.Set(KData, JsonSerializer.Serialize(new[] { cpu, gpu }));
                Preferences.Set(KTime, DateTime.Now.Ticks);
            }
            catch { }
            finally
            {
                try { Render(context); } catch { }
                pending?.Finish();
            }
        });
    }

    static List<float?> Pick(HistoryDto h, string key) =>
        h.Series.FirstOrDefault(s => s.Key == key || "t:" + s.Key == key)?.Values ?? new List<float?>();

    static PendingIntent Broadcast(Context ctx, int request)
    {
        var i = new Intent(ctx, typeof(ChartWidgetProvider)).SetAction(ActionRefresh);
        return PendingIntent.GetBroadcast(ctx, request, i, PendingIntentFlags.UpdateCurrent | PendingIntentFlags.Immutable)!;
    }

    static void ScheduleAlarm(Context ctx, bool on)
    {
        if (ctx.GetSystemService(Context.AlarmService) is not AlarmManager am) return;
        var pi = Broadcast(ctx, 3000);
        am.Cancel(pi);
        if (on) am.SetInexactRepeating(AlarmType.ElapsedRealtime, SystemClock.ElapsedRealtime() + 300_000, 300_000, pi);
    }

    public static void Render(Context ctx)
    {
        var mgr = AppWidgetManager.GetInstance(ctx);
        var ids = mgr?.GetAppWidgetIds(new ComponentName(ctx, Java.Lang.Class.FromType(typeof(ChartWidgetProvider))));
        if (mgr == null || ids == null || ids.Length == 0) return;

        List<float?>[]? data = null;
        try
        {
            var json = Preferences.Get(KData, (string?)null);
            if (json != null) data = JsonSerializer.Deserialize<List<float?>[]>(json);
        }
        catch { }
        var when = new DateTime(Preferences.Get(KTime, 0L));
        float dens = ctx.Resources?.DisplayMetrics?.Density ?? 3;

        foreach (int id in ids)
        {
            var v = new RemoteViews(ctx.PackageName, Resource.Layout.widget_chart);
            var open = ctx.PackageManager?.GetLaunchIntentForPackage(ctx.PackageName!);
            if (open != null)
                v.SetOnClickPendingIntent(Resource.Id.wc_chart, PendingIntent.GetActivity(ctx, 3001, open, PendingIntentFlags.UpdateCurrent | PendingIntentFlags.Immutable));
            v.SetOnClickPendingIntent(Resource.Id.wc_refresh, Broadcast(ctx, 3002));
            v.SetTextViewText(Resource.Id.wc_title, (ConnectionStore.HasPc ? ConnectionStore.Name : "Central do PC").ToUpperInvariant() + " · ÚLTIMA HORA");
            float? lastCpu = data?[0].LastOrDefault(x => x != null), lastGpu = data?.Length > 1 ? data[1].LastOrDefault(x => x != null) : null;
            v.SetTextViewText(Resource.Id.wc_cpu, lastCpu is { } c ? $"CPU {c:0}°" : "CPU --°");
            v.SetTextViewText(Resource.Id.wc_gpu, lastGpu is { } g ? $"GPU {g:0}°" : "GPU --°");
            v.SetTextViewText(Resource.Id.wc_time, when.Ticks == 0 ? (ConnectionStore.HasPc ? "toque em ⟳ para buscar" : "abra o app para conectar")
                : (DateTime.Now - when).TotalMinutes > 12 ? $"sem conexão · último às {when:HH:mm}" : $"atualizado {when:HH:mm}");

            // Tamanho do widget (dp) para o gráfico sair nítido
            var opt = mgr.GetAppWidgetOptions(id);
            int wDp = Math.Max(180, opt?.GetInt(AppWidgetManager.OptionAppwidgetMaxWidth) ?? 300);
            int hDp = Math.Max(110, opt?.GetInt(AppWidgetManager.OptionAppwidgetMinHeight) ?? 180);
            int w = (int)Math.Clamp((wDp - 20) * dens, 200, 1600), h = (int)Math.Clamp((hDp - 60) * dens, 120, 1000);
            using var bmp = Chart(data, w, h, dens);
            v.SetImageViewBitmap(Resource.Id.wc_chart, bmp);
            mgr.UpdateAppWidget(id, v);
        }
    }

    static Bitmap Chart(List<float?>[]? data, int w, int h, float dens)
    {
        var bmp = Bitmap.CreateBitmap(w, h, Bitmap.Config.Argb8888!)!;
        using var c = new Canvas(bmp);
        using var grid = new Paint(PaintFlags.AntiAlias) { Color = AColor.ParseColor("#1B293A"), StrokeWidth = 1 * dens };
        using var text = new Paint(PaintFlags.AntiAlias) { Color = AColor.ParseColor("#94A3B8"), TextSize = 10 * dens };
        float left = 30 * dens, bottom = h - 2 * dens, top = 6 * dens, right = w - 2 * dens;

        float lo = float.MaxValue, hi = float.MinValue;
        if (data != null)
            foreach (var s in data) foreach (var x in s) if (x is { } f) { lo = Math.Min(lo, f); hi = Math.Max(hi, f); }
        if (lo > hi) { lo = 30; hi = 80; }
        lo = MathF.Floor((lo - 3) / 10) * 10; hi = MathF.Ceiling((hi + 3) / 10) * 10;
        if (hi - lo < 20) hi = lo + 20;

        for (int i = 0; i <= 2; i++)
        {
            float val = lo + (hi - lo) * i / 2, y = bottom - (bottom - top) * i / 2;
            c.DrawLine(left, y, right, y, grid);
            c.DrawText($"{val:0}°", 0, y + 4 * dens, text);
        }
        if (data == null) return bmp;

        string[] colors = { "#38BDF8", "#FB923C" };
        for (int k = 0; k < data.Length && k < 2; k++)
        {
            var s = data[k];
            if (s.Count < 2) continue;
            using var p = new Paint(PaintFlags.AntiAlias) { Color = AColor.ParseColor(colors[k]), StrokeWidth = 2.2f * dens, StrokeJoin = Paint.Join.Round, StrokeCap = Paint.Cap.Round };
            p.SetStyle(Paint.Style.Stroke);
            using var path = new Android.Graphics.Path();
            bool pen = false;
            for (int i = 0; i < s.Count; i++)
            {
                if (s[i] is not { } f) { pen = false; continue; }
                float x = left + (right - left) * i / (s.Count - 1), y = bottom - (f - lo) / (hi - lo) * (bottom - top);
                if (pen) path.LineTo(x, y); else path.MoveTo(x, y);
                pen = true;
            }
            c.DrawPath(path, p);
        }
        return bmp;
    }
}
