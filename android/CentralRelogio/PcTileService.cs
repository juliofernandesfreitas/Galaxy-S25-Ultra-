#nullable disable warnings // a ligação C# das bibliotecas do Wear marca quase tudo como "pode ser nulo"
using Android.App;
using Android.Content;
using AndroidX.Concurrent.Futures;
using AndroidX.Wear.ProtoLayout;
using AndroidX.Wear.Tiles;
using Google.Common.Util.Concurrent;
using Layout = AndroidX.Wear.ProtoLayout.LayoutElementBuilders;
using Mods = AndroidX.Wear.ProtoLayout.ModifiersBuilders;
using ActionBuilders = AndroidX.Wear.ProtoLayout.ActionBuilders;
using ColorBuilders = AndroidX.Wear.ProtoLayout.ColorBuilders;
using TimelineBuilders = AndroidX.Wear.ProtoLayout.TimelineBuilders;
using ResourceBuilders = AndroidX.Wear.ProtoLayout.ResourceBuilders;
using Android.Runtime;

namespace CentralRelogio;

/// <summary>
/// Bloco (Tile) "Central do PC": desliza no mostrador e vê CPU, GPU, perfil e o desligamento marcado, sem abrir
/// o app. Botões: desligar em 30 min ou cancelar o desligamento. Tocar no resto abre o app.
/// </summary>
[Service(Name = "com.juliofreitas.controleventoinhas.relogio.PcTileService", Exported = true,
    Label = "Central do PC", Icon = "@mipmap/icone",
    Permission = "com.google.android.wearable.permission.BIND_TILE_PROVIDER")]
[IntentFilter(new[] { "androidx.wear.tiles.action.BIND_TILE_PROVIDER" })]
[MetaData("androidx.wear.tiles.PREVIEW", Resource = "@mipmap/icone")]
public class PcTileService : TileService
{
    const string ResVersion = "1";
    // Cores do app (sem rosa nem roxo)
    const int Cyan = unchecked((int)0xFF38BDF8), Orange = unchecked((int)0xFFFB923C), Green = unchecked((int)0xFF10B981),
        Amber = unchecked((int)0xFFF59E0B), Red = unchecked((int)0xFFF85A64), Text = unchecked((int)0xFFF1F5F9),
        Sub = unchecked((int)0xFF94A3B8), Card = unchecked((int)0xFF15202E);

    public static void RequestUpdate(Context ctx) =>
        GetUpdater(ctx).RequestUpdate(Java.Lang.Class.FromType(typeof(PcTileService)));

    protected override IListenableFuture OnTileRequest(RequestBuilders.TileRequest request)
    {
        var future = ResolvableFuture.Create();
        var ctx = ApplicationContext!;
        string? click = null;
        try { click = Dim.LastClick(request); } catch { }
        Task.Run(async () =>
        {
            string? note = null;
            try
            {
                if (PcStore.Paired(ctx))
                {
                    if (click is "t30" or "cancel" or "plus15")
                    {
                        try
                        {
                            await PcStore.ShutdownAsync(ctx, click);
                            note = click == "cancel" ? "Cancelado" : click == "t30" ? "Desliga em 30 min" : "+15 min";
                        }
                        catch { note = "Não deu: PC fora da rede"; }
                    }
                    if (note != null || PcStore.Load(ctx).AgeMs > 20_000) await PcStore.RefreshAsync(ctx, 4000);
                }
            }
            catch { }
            try { future.Set(BuildTile(ctx, note)); }
            catch (Exception ex) { future.SetException(new Java.Lang.Exception(ex.Message)); }
        });
        return future;
    }

#pragma warning disable CS0618, CS0672 // o pedido de recursos antigo ainda é o que todo relógio chama
    protected override IListenableFuture OnTileResourcesRequest(RequestBuilders.ResourcesRequest request)
    {
        var f = ResolvableFuture.Create();
        f.Set(new ResourceBuilders.Resources.Builder().SetVersion(ResVersion).Build());
        return f;
    }
#pragma warning restore CS0618, CS0672

    static TileBuilders.Tile BuildTile(Context ctx, string? note)
    {
        var s = PcStore.Load(ctx);
        bool paired = PcStore.Paired(ctx);
        bool fresh = s.Online && s.AgeMs < 5 * 60_000;
        var col = new Layout.Column.Builder().SetHorizontalAlignment(Layout.HorizontalAlignCenter);

        col.AddContent(Label(s.Name, 12, Sub));
        if (!paired)
        {
            col.AddContent(Label("Abra o app para conectar", 13, Sub));
        }
        else if (!fresh)
        {
            col.AddContent(Label("PC fora da rede", 17, Red, true));
        }
        else
        {
            // Dois blocos iguais lado a lado: o número em cima, o nome do componente embaixo, na cor dele.
            var row = new Layout.Row.Builder().SetVerticalAlignment(Layout.VerticalAlignCenter);
            row.AddContent(Metric(s.Cpu, "CPU", Cyan));
            row.AddContent(Spacer(22, true));
            row.AddContent(Metric(s.Gpu, "GPU", Orange));
            col.AddContent(row.Build());
            string status = s.Alert ? "⚠ Alerta no PC" : s.Paused ? "Automático da placa" : s.Profile;
            col.AddContent(Label(status, 13, s.Alert ? Red : s.Paused ? Amber : Green, true));
        }

        if (note != null) col.AddContent(Label(note, 12, Amber));
        else if (fresh && PcStore.ShutdownLine(s) is { } line) col.AddContent(Label(MinutesLine(s, line), 12, Amber));

        if (paired && fresh)
        {
            col.AddContent(Spacer(6, false));
            var buttons = new Layout.Row.Builder();
            if (s.ShutdownKind is "pending" or "timer" or "download")
            {
                if (s.ShutdownKind == "timer")
                {
                    buttons.AddContent(Chip("+15", "plus15", Amber));
                    buttons.AddContent(Spacer(6, true));
                }
                buttons.AddContent(Chip("Cancelar", "cancel", Red));
            }
            else buttons.AddContent(Chip("⏻ 30 min", "t30", Amber));
            col.AddContent(buttons.Build());
        }

        // Tocar fora dos botões abre o app
        var open = new ActionBuilders.LaunchAction.Builder()
            .SetAndroidActivity(new ActionBuilders.AndroidActivity.Builder()
                .SetPackageName(ctx.PackageName!)
                .SetClassName(Java.Lang.Class.FromType(typeof(MainActivity)).Name)
                .Build())
            .Build();
        var rootB = new Layout.Box.Builder();
        Dim.Set(rootB, "setWidth", Dim.Container, Dim.Expand());
        Dim.Set(rootB, "setHeight", Dim.Container, Dim.Expand());
        var root = rootB
            .SetModifiers(new Mods.Modifiers.Builder()
                .SetClickable(new Mods.Clickable.Builder().SetId("open").SetOnClick(open).Build())
                .Build())
            .AddContent(col.Build())
            .Build();

        // Com contagem, atualiza a cada 30 s; sem, a cada 2 min (o monitor pede na hora quando algo muda).
        long fresh_ms = s.ShutdownKind != null ? 30_000 : 120_000;
        return new TileBuilders.Tile.Builder()
            .SetResourcesVersion(ResVersion)
            .SetFreshnessIntervalMillis(fresh_ms)
            .SetTileTimeline(TimelineBuilders.Timeline.FromLayoutElement(root))
            .Build();
    }

    /// <summary>No bloco o texto não anda sozinho: mostra minutos em vez de segundos.</summary>
    static string MinutesLine(PcStore.Snapshot s, string line)
    {
        if (s.ShutdownLeft is not int left) return line;
        string verb = line.StartsWith("Reinicia") ? "Reinicia" : "Desliga";
        return left < 90 ? $"{verb} em instantes" : $"{verb} em {(left + 59) / 60} min";
    }

    static Layout.ILayoutElement Label(string text, float sp, int color, bool bold = false)
    {
        var font = new Layout.FontStyle.Builder();
        font.SetColor(ColorBuilders.Argb(color));
        font.SetWeight(bold ? Layout.FontWeightBold : Layout.FontWeightNormal);
        Dim.Set(font, "setSize", Dim.SpProp, Dim.Sp(sp));
        return new Layout.Text.Builder().SetText(text).SetMaxLines(2).SetFontStyle(font.Build().JavaCast<Layout.FontStyle>()).Build();
    }

    static Layout.ILayoutElement Metric(float? v, string name, int color)
    {
        var c = new Layout.Column.Builder().SetHorizontalAlignment(Layout.HorizontalAlignCenter);
        c.AddContent(Label(v is float f ? $"{f:0}°" : "--", 30, color == Cyan && v >= 85 || color == Orange && v >= 85 ? Red : Text, true));
        c.AddContent(Label(name, 11, color));
        return c.Build();
    }

    static Layout.ILayoutElement Spacer(float dp, bool width)
    {
        var b = new Layout.Spacer.Builder();
        Dim.Set(b, width ? "setWidth" : "setHeight", Dim.SpacerDim, Dim.Dp(dp));
        return b.Build();
    }

    static Layout.ILayoutElement Chip(string text, string id, int color)
    {
        var corner = new Mods.Corner.Builder();
        Dim.Set(corner, "setRadius", Dim.DpProp, Dim.Dp(18));
        var border = new Mods.Border.Builder().SetColor(ColorBuilders.Argb(color));
        Dim.Set(border, "setWidth", Dim.DpProp, Dim.Dp(1.5f));
        var pad = new Mods.Padding.Builder();
        Dim.Set(pad, "setStart", Dim.DpProp, Dim.Dp(12));
        Dim.Set(pad, "setEnd", Dim.DpProp, Dim.Dp(12));
        Dim.Set(pad, "setTop", Dim.DpProp, Dim.Dp(7));
        Dim.Set(pad, "setBottom", Dim.DpProp, Dim.Dp(7));
        return new Layout.Box.Builder()
            .SetModifiers(new Mods.Modifiers.Builder()
                .SetClickable(new Mods.Clickable.Builder().SetId(id).SetOnClick(new ActionBuilders.LoadAction.Builder().Build()).Build())
                .SetBackground(new Mods.Background.Builder().SetColor(ColorBuilders.Argb(Card)).SetCorner(corner.Build()).Build())
                .SetBorder(border.Build())
                .SetPadding(pad.Build())
                .Build())
            .AddContent(Label(text, 13, color, true))
            .Build();
    }

    /// <summary>
    /// Medidas (dp, sp, expandir). A ligação C# da ProtoLayout 1.4 veio sem a classe DimensionBuilders nem os
    /// métodos que recebem medidas, então chamamos o Java direto pelo JNI.
    /// </summary>
    static class Dim
    {
        const string Cls = "androidx/wear/protolayout/DimensionBuilders";
        public const string DpProp = Cls + "$DpProp", SpProp = Cls + "$SpProp",
            SpacerDim = Cls + "$SpacerDimension", Container = Cls + "$ContainerDimension";

        public static Java.Lang.Object Dp(float v) => Static("dp", "(F)L" + DpProp + ";", new JValue(v));
        public static Java.Lang.Object Sp(float v) => Static("sp", "(F)L" + SpProp + ";", new JValue(v));
        public static Java.Lang.Object Expand() => Static("expand", "()L" + Cls + "$ExpandedDimensionProp;");

        static IntPtr _cls;

        static Java.Lang.Object Static(string name, string sig, params JValue[] args)
        {
            // FindClass devolve uma referência global: guardada uma vez só, vale enquanto o app viver.
            if (_cls == IntPtr.Zero) _cls = JNIEnv.FindClass(Cls);
            IntPtr id = JNIEnv.GetStaticMethodID(_cls, name, sig);
            IntPtr h = JNIEnv.CallStaticObjectMethod(_cls, id, args);
            return Java.Lang.Object.GetObject<Java.Lang.Object>(h, JniHandleOwnership.TransferLocalRef)!;
        }

        /// <summary>Qual botão do bloco foi tocado (request.getCurrentState().getLastClickableId()).</summary>
        public static string? LastClick(Java.Lang.Object request)
        {
            IntPtr cls = JNIEnv.GetObjectClass(request.Handle);
            IntPtr state = JNIEnv.CallObjectMethod(request.Handle, JNIEnv.GetMethodID(cls, "getCurrentState", "()Landroidx/wear/protolayout/StateBuilders$State;"));
            JNIEnv.DeleteLocalRef(cls);
            if (state == IntPtr.Zero) return null;
            IntPtr scls = JNIEnv.GetObjectClass(state);
            IntPtr str = JNIEnv.CallObjectMethod(state, JNIEnv.GetMethodID(scls, "getLastClickableId", "()Ljava/lang/String;"));
            JNIEnv.DeleteLocalRef(scls);
            JNIEnv.DeleteLocalRef(state);
            string? id = JNIEnv.GetString(str, JniHandleOwnership.TransferLocalRef);
            return string.IsNullOrEmpty(id) ? null : id;
        }

        /// <summary>Chama builder.metodo(medida). O tipo do parâmetro vem em argType (classe Java com /).</summary>
        public static void Set(Java.Lang.Object builder, string method, string argType, Java.Lang.Object value)
        {
            IntPtr cls = JNIEnv.GetObjectClass(builder.Handle);
            try
            {
                string self = JNIEnv.GetClassNameFromInstance(builder.Handle);
                IntPtr id = JNIEnv.GetMethodID(cls, method, $"(L{argType};)L{self};");
                IntPtr r = JNIEnv.CallObjectMethod(builder.Handle, id, new JValue(value));
                JNIEnv.DeleteLocalRef(r);
            }
            finally { JNIEnv.DeleteLocalRef(cls); }
        }
    }
}
