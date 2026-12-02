using Android.App;
using Android.Content;
using AndroidX.Wear.WatchFace.Complications.Data;
using AndroidX.Wear.WatchFace.Complications.Datasource;

namespace CentralRelogio;

/// <summary>
/// Base das complicações do mostrador (uma por dado): temperatura da GPU, rotação do exaustor traseiro, estado online/offline e
/// sistema ativo (Win ou Debian). Todas mostram da última leitura guardada (nunca esperam a rede de cara); se a leitura está
/// velha tentam o PC uma vez, bem rápido. Um toque abre o app. A CPU continua em <see cref="CpuComplicationService"/>.
/// </summary>
public abstract class PcComplicationBase : ComplicationDataSourceService
{
    /// <summary>Monta o dado para o tipo pedido (null = tipo não suportado).</summary>
    internal abstract ComplicationData? Make(Context ctx, ComplicationType? type, PcStore.Snapshot s, bool fresh);

    /// <summary>Leitura útil: o PC respondeu há menos de 15 min.</summary>
    internal static bool Fresh(PcStore.Snapshot s) => s.Online && s.AgeMs < 15 * 60_000;

    public override void OnComplicationRequest(ComplicationRequest request, IComplicationRequestListener listener)
    {
        var ctx = ApplicationContext!;
        var type = request.ComplicationType;
        Task.Run(async () =>
        {
            var s = PcStore.Load(ctx);
            if (PcStore.Paired(ctx) && s.AgeMs > 120_000)
            {
                try { await PcStore.RefreshAsync(ctx, 4000); } catch { }
                s = PcStore.Load(ctx);
            }
            try { listener.OnComplicationData(Make(ctx, type, s, Fresh(s))); } catch { }
        });
    }

    public override ComplicationData? GetPreviewData(ComplicationType type) =>
        Make(this, type, new PcStore.Snapshot { Online = true, Cpu = 54, Gpu = 61, Fan = 1180, Os = "linux", Name = "FREITAS04", At = Java.Lang.JavaSystem.CurrentTimeMillis() }, true);

    protected static PlainComplicationText T(string t) => new PlainComplicationText.Builder(t).Build();

    /// <summary>Texto curto com título, ou texto longo, conforme o tipo; sem valor numérico.</summary>
    protected static ComplicationData? TextData(Context ctx, ComplicationType? type, string value, string title, string longText, string desc)
    {
        var tap = CpuComplicationService.OpenApp(ctx);
        if (type == ComplicationType.ShortText)
            return new ShortTextComplicationData.Builder(T(value), T(desc)).SetTitle(T(title)).SetTapAction(tap).Build();
        if (type == ComplicationType.LongText)
            return new LongTextComplicationData.Builder(T(longText), T(desc)).SetTitle(T(title)).SetTapAction(tap).Build();
        return null;
    }

    /// <summary>Valor com barra (RANGED_VALUE), texto curto ou texto longo.</summary>
    protected static ComplicationData? RangedData(Context ctx, ComplicationType? type, float? value, float min, float max, string text, string title, string longText, string desc)
    {
        if (type == ComplicationType.RangedValue)
            return new RangedValueComplicationData.Builder(Math.Clamp(value ?? min, min, max), min, max, T(desc))
                .SetText(T(text)).SetTitle(T(title)).SetTapAction(CpuComplicationService.OpenApp(ctx)).Build();
        return TextData(ctx, type, text, title, longText, desc);
    }

    /// <summary>Pede o redesenho de todas as complicações do app.</summary>
    public static void RequestAll(Context ctx)
    {
        foreach (var t in new[] { typeof(CpuComplicationService), typeof(GpuComplicationService), typeof(FanComplicationService),
                     typeof(StatusComplicationService), typeof(SystemComplicationService) })
        {
            try { ComplicationDataSourceUpdateRequester.Create(ctx, new ComponentName(ctx, Java.Lang.Class.FromType(t))).RequestUpdateAll(); } catch { }
        }
    }
}

/// <summary>Complicação "GPU do PC": temperatura da placa de vídeo (30 a 95 °C).</summary>
[Service(Name = "com.juliofreitas.controleventoinhas.relogio.GpuComplicationService", Exported = true,
    Label = "GPU do PC", Icon = "@mipmap/icone", Permission = "com.google.android.wearable.permission.BIND_COMPLICATION_PROVIDER")]
[IntentFilter(new[] { "android.support.wearable.complications.ACTION_COMPLICATION_UPDATE_REQUEST" })]
[MetaData("android.support.wearable.complications.SUPPORTED_TYPES", Value = "SHORT_TEXT,RANGED_VALUE,LONG_TEXT")]
[MetaData("android.support.wearable.complications.UPDATE_PERIOD_SECONDS", Value = "300")]
public class GpuComplicationService : PcComplicationBase
{
    internal override ComplicationData? Make(Context ctx, ComplicationType? type, PcStore.Snapshot s, bool fresh)
    {
        bool ok = fresh && s.Gpu != null;
        string temp = ok ? $"{s.Gpu:0}°" : "--";
        return RangedData(ctx, type, ok ? s.Gpu : null, 30, 95, temp, "GPU",
            ok ? $"GPU {s.Gpu:0}° · CPU {s.Cpu:0}°" : "PC desligado", ok ? $"GPU do PC a {s.Gpu:0} graus" : "PC desligado ou fora da rede");
    }
}

/// <summary>Complicação "Exaustor do PC": rotação do exaustor traseiro (RPM).</summary>
[Service(Name = "com.juliofreitas.controleventoinhas.relogio.FanComplicationService", Exported = true,
    Label = "Exaustor do PC", Icon = "@mipmap/icone", Permission = "com.google.android.wearable.permission.BIND_COMPLICATION_PROVIDER")]
[IntentFilter(new[] { "android.support.wearable.complications.ACTION_COMPLICATION_UPDATE_REQUEST" })]
[MetaData("android.support.wearable.complications.SUPPORTED_TYPES", Value = "SHORT_TEXT,RANGED_VALUE,LONG_TEXT")]
[MetaData("android.support.wearable.complications.UPDATE_PERIOD_SECONDS", Value = "300")]
public class FanComplicationService : PcComplicationBase
{
    internal override ComplicationData? Make(Context ctx, ComplicationType? type, PcStore.Snapshot s, bool fresh)
    {
        bool ok = fresh && s.Fan != null;
        string rpm = ok ? $"{s.Fan:0}" : "--";
        return RangedData(ctx, type, ok ? s.Fan : null, 0, 3000, rpm, "RPM",
            ok ? $"Exaustor traseiro {s.Fan:0} RPM" : "PC desligado", ok ? $"Exaustor traseiro a {s.Fan:0} rotações por minuto" : "PC desligado ou fora da rede");
    }
}

/// <summary>Complicação "PC online": online ou offline.</summary>
[Service(Name = "com.juliofreitas.controleventoinhas.relogio.StatusComplicationService", Exported = true,
    Label = "PC online", Icon = "@mipmap/icone", Permission = "com.google.android.wearable.permission.BIND_COMPLICATION_PROVIDER")]
[IntentFilter(new[] { "android.support.wearable.complications.ACTION_COMPLICATION_UPDATE_REQUEST" })]
[MetaData("android.support.wearable.complications.SUPPORTED_TYPES", Value = "SHORT_TEXT,LONG_TEXT")]
[MetaData("android.support.wearable.complications.UPDATE_PERIOD_SECONDS", Value = "300")]
public class StatusComplicationService : PcComplicationBase
{
    internal override ComplicationData? Make(Context ctx, ComplicationType? type, PcStore.Snapshot s, bool fresh)
    {
        bool on = s.Online && s.AgeMs < 5 * 60_000;
        string value = on ? (s.Alert ? "Alerta" : "Online") : "Offline";
        string name = string.IsNullOrEmpty(s.Name) ? "PC" : s.Name;
        string line = on ? $"{name} online" + (s.Alert ? " · alerta" : "") + (PcStore.ShutdownLine(s) is { } sd ? " · " + sd : "") : $"{name} offline";
        return TextData(ctx, type, value, name.Length > 10 ? name[..10] : name, line, on ? $"{name} está online" : $"{name} está offline ou fora da rede");
    }
}

/// <summary>Complicação "Sistema do PC": Win ou Debian, conforme o que está ligado.</summary>
[Service(Name = "com.juliofreitas.controleventoinhas.relogio.SystemComplicationService", Exported = true,
    Label = "Sistema do PC", Icon = "@mipmap/icone", Permission = "com.google.android.wearable.permission.BIND_COMPLICATION_PROVIDER")]
[IntentFilter(new[] { "android.support.wearable.complications.ACTION_COMPLICATION_UPDATE_REQUEST" })]
[MetaData("android.support.wearable.complications.SUPPORTED_TYPES", Value = "SHORT_TEXT,LONG_TEXT")]
[MetaData("android.support.wearable.complications.UPDATE_PERIOD_SECONDS", Value = "300")]
public class SystemComplicationService : PcComplicationBase
{
    internal override ComplicationData? Make(Context ctx, ComplicationType? type, PcStore.Snapshot s, bool fresh)
    {
        bool ok = fresh && s.Os != "";
        string name = string.IsNullOrEmpty(s.Name) ? "PC" : s.Name;
        string value = ok ? (s.Os == "windows" ? "Win" : "Debian") : "--";
        string full = ok ? BootSwitch.OsName(s.Os) : "desligado";
        return TextData(ctx, type, value, name.Length > 10 ? name[..10] : name, $"{name} no {full}", ok ? $"{name} está no {full}" : "PC desligado ou fora da rede");
    }
}
