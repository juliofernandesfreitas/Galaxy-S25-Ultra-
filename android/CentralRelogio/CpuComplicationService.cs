using Android.App;
using Android.Content;
using AndroidX.Wear.WatchFace.Complications.Data;
using AndroidX.Wear.WatchFace.Complications.Datasource;

namespace CentralRelogio;

/// <summary>
/// Complicação "CPU do PC": a temperatura da CPU num cantinho do mostrador. Texto curto ("54°"), barra
/// (de 30 a 95 °C) ou texto longo ("CPU 54° · GPU 61° · Jogo"). Um toque abre o app.
/// O mostrador pede de 5 em 5 min; o monitor em segundo plano e o app pedem na hora quando a leitura muda.
/// </summary>
[Service(Name = "com.juliofreitas.controleventoinhas.relogio.CpuComplicationService", Exported = true,
    Label = "CPU do PC", Icon = "@mipmap/icone",
    Permission = "com.google.android.wearable.permission.BIND_COMPLICATION_PROVIDER")]
[IntentFilter(new[] { "android.support.wearable.complications.ACTION_COMPLICATION_UPDATE_REQUEST" })]
[MetaData("android.support.wearable.complications.SUPPORTED_TYPES", Value = "SHORT_TEXT,RANGED_VALUE,LONG_TEXT")]
[MetaData("android.support.wearable.complications.UPDATE_PERIOD_SECONDS", Value = "300")]
public class CpuComplicationService : ComplicationDataSourceService
{
    const float Min = 30, Max = 95;

    public static void RequestUpdate(Context ctx)
    {
        var cn = new ComponentName(ctx, Java.Lang.Class.FromType(typeof(CpuComplicationService)));
        ComplicationDataSourceUpdateRequester.Create(ctx, cn).RequestUpdateAll();
    }

    public override void OnComplicationRequest(ComplicationRequest request, IComplicationRequestListener listener)
    {
        var ctx = ApplicationContext!;
        var type = request.ComplicationType;
        Task.Run(async () =>
        {
            var s = PcStore.Load(ctx);
            // Leitura velha (mais de 2 min) e ninguém lendo agora: tenta o PC uma vez, bem rápido.
            if (PcStore.Paired(ctx) && s.AgeMs > 120_000)
            {
                try
                {
                    await PcStore.WifiReadyAsync(ctx, 3000);
                    await PcStore.RefreshAsync(ctx, 4000);
                }
                catch { }
                finally { PcStore.ReleaseWifi(); }
                s = PcStore.Load(ctx);
            }
            try { listener.OnComplicationData(Build(ctx, type, s)); } catch { }
        });
    }

    public override ComplicationData? GetPreviewData(ComplicationType type) =>
        Build(this, type, new PcStore.Snapshot { Online = true, Cpu = 54, Gpu = 61, Profile = "Jogo", At = Java.Lang.JavaSystem.CurrentTimeMillis() });

    static ComplicationData? Build(Context ctx, ComplicationType? type, PcStore.Snapshot s)
    {
        // Sem leitura nova há 15 min = PC desligado ou longe: mostra traço.
        bool fresh = s.Online && s.Cpu != null && s.AgeMs < 15 * 60_000;
        string temp = fresh ? $"{s.Cpu:0}°" : "--";
        var desc = Text(fresh ? $"CPU do PC a {s.Cpu:0} graus" : "PC desligado ou fora da rede");
        var tap = OpenApp(ctx);

        if (type == ComplicationType.RangedValue)
        {
            float v = fresh ? Math.Clamp(s.Cpu!.Value, Min, Max) : Min;
            return new RangedValueComplicationData.Builder(v, Min, Max, desc)
                .SetText(Text(temp))
                .SetTitle(Text(s.Alert && fresh ? "⚠CPU" : "CPU"))
                .SetTapAction(tap)
                .Build();
        }
        if (type == ComplicationType.LongText)
        {
            string line = !fresh ? "PC desligado"
                : $"CPU {s.Cpu:0}°" + (s.Gpu is float g ? $" · GPU {g:0}°" : "") + (s.Paused || s.Profile == "" ? "" : " · " + s.Profile);
            if (fresh && PcStore.ShutdownLine(s) is { } sd) line += " · " + sd;
            return new LongTextComplicationData.Builder(Text(line), desc)
                .SetTitle(Text(s.Alert && fresh ? "⚠ " + s.Name : s.Name))
                .SetTapAction(tap)
                .Build();
        }
        if (type == ComplicationType.ShortText)
            return new ShortTextComplicationData.Builder(Text(temp), desc)
                .SetTitle(Text(s.Alert && fresh ? "⚠CPU" : "CPU"))
                .SetTapAction(tap)
                .Build();
        return null;
    }

    static PlainComplicationText Text(string t) => new PlainComplicationText.Builder(t).Build();

    internal static PendingIntent OpenApp(Context ctx)
    {
        var i = new Intent(ctx, typeof(MainActivity)).AddFlags(ActivityFlags.NewTask | ActivityFlags.SingleTop);
        return PendingIntent.GetActivity(ctx, 0, i, PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent)!;
    }
}
