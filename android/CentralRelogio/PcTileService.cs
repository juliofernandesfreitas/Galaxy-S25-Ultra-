#nullable disable warnings // a ligação C# das bibliotecas do Wear marca quase tudo como "pode ser nulo"
using Android.App;
using Android.Runtime;
using Android.Content;
using AndroidX.Concurrent.Futures;
using AndroidX.Wear.ProtoLayout;
using AndroidX.Wear.Tiles;
using Google.Common.Util.Concurrent;
using ActionBuilders = AndroidX.Wear.ProtoLayout.ActionBuilders;
using ColorBuilders = AndroidX.Wear.ProtoLayout.ColorBuilders;
using Layout = AndroidX.Wear.ProtoLayout.LayoutElementBuilders;
using Mods = AndroidX.Wear.ProtoLayout.ModifiersBuilders;
using ResourceBuilders = AndroidX.Wear.ProtoLayout.ResourceBuilders;
using TimelineBuilders = AndroidX.Wear.ProtoLayout.TimelineBuilders;

namespace CentralRelogio;

/// <summary>
/// Bloco (Tile) "Central do PC". Desenha SEMPRE na hora, a partir da última leitura guardada (SharedPreferences),
/// sem esperar a rede: temperaturas de CPU e GPU, perfil ativo e dois botões que funcionam (próximo perfil e
/// desligar em 30 min; com contagem ativa, Cancelar e +15). A leitura nova vem em segundo plano e pede um
/// redesenho do bloco quando chega. Se algo der errado ao montar o desenho, mostra o erro em texto simples
/// (e grava em tile-erro.txt) em vez de abrir preto.
/// </summary>
[Service(Name = "com.juliofreitas.controleventoinhas.relogio.PcTileService", Exported = true,
    Label = "Central do PC", Icon = "@mipmap/icone",
    Permission = "com.google.android.wearable.permission.BIND_TILE_PROVIDER")]
[IntentFilter(new[] { "androidx.wear.tiles.action.BIND_TILE_PROVIDER" })]
[MetaData("androidx.wear.tiles.PREVIEW", Resource = "@mipmap/icone")]
public class PcTileService : TileService
{
    const string ResVersion = "2";
    static readonly int Text = Argb(Pal.Text), Sub = Argb(Pal.Sub), Bad = Argb(Pal.Bad), Good = Argb(Pal.Good), Warn = Argb(Pal.Warn),
        Card = unchecked((int)0xFF0B131D);
    static int Argb(Android.Graphics.Color c) => c.ToArgb();

    static string _note;
    static long _noteAt;

    public static void RequestUpdate(Context ctx) =>
        GetUpdater(ctx).RequestUpdate(Java.Lang.Class.FromType(typeof(PcTileService)));

    protected override IListenableFuture OnTileRequest(RequestBuilders.TileRequest request)
    {
        var ctx = ApplicationContext;
        string click = null;
        try { click = Dim.LastClick(request); } catch { }
        var future = ResolvableFuture.Create();
        try
        {
            if (click != null) RunClick(ctx, click);
            else if (PcStore.Paired(ctx) && PcStore.Load(ctx).AgeMs > 20_000)
                // Leitura velha: busca em segundo plano; quando chegar, o bloco é redesenhado. O desenho de agora não espera.
                Task.Run(async () => { try { await PcStore.RefreshAsync(ctx, 5000); PcStore.NotifyViews(ctx, force: true); } catch { } });
        }
        catch { }
        future.Set(Safe(ctx));
        return future;
    }

#pragma warning disable CS0618, CS0672
    protected override IListenableFuture OnTileResourcesRequest(RequestBuilders.ResourcesRequest request)
    {
        var f = ResolvableFuture.Create();
        f.Set(new ResourceBuilders.Resources.Builder().SetVersion(ResVersion).Build());
        return f;
    }
#pragma warning restore CS0618, CS0672

    /// <summary>Executa o botão tocado em segundo plano e redesenha o bloco quando termina.</summary>
    static void RunClick(Context ctx, string id)
    {
        _note = id switch { "cancel" => "Cancelando…", "plus15" => "Mais 15 min…", "t30" => "Desligar em 30 min…", "next" => "Trocando perfil…", _ => null };
        _noteAt = Java.Lang.JavaSystem.CurrentTimeMillis();
        Task.Run(async () =>
        {
            string done;
            try
            {
                if (id == "next") await PcStore.NextProfileAsync(ctx); else await PcStore.ShutdownAsync(ctx, id);
                done = id switch { "cancel" => "Cancelado", "plus15" => "+15 min", "t30" => "Desliga em 30 min", _ => "Perfil trocado" };
            }
            catch { done = "Sem conexão com o PC"; }
            _note = done;
            _noteAt = Java.Lang.JavaSystem.CurrentTimeMillis();
            try { await PcStore.RefreshAsync(ctx, 5000); } catch { }
            PcStore.NotifyViews(ctx, force: true);
            await Task.Delay(4000);
            if (Java.Lang.JavaSystem.CurrentTimeMillis() - _noteAt >= 3900) { _note = null; PcStore.NotifyViews(ctx, force: true); }
        });
    }

    static TileBuilders.Tile Safe(Context ctx)
    {
        try { return BuildTile(ctx); }
        catch (Exception ex)
        {
            try { System.IO.File.WriteAllText(System.IO.Path.Combine(ctx.FilesDir.AbsolutePath, "tile-erro.txt"), DateTime.Now + "\n" + ex); } catch { }
            // Desenho mínimo, sem medidas nem JNI: só texto.
            string msg = "Bloco: " + ex.GetType().Name + " " + ex.Message;
            var t = new Layout.Text.Builder().SetText(msg.Length > 90 ? msg[..90] : msg).SetMaxLines(4).Build();
            return new TileBuilders.Tile.Builder().SetResourcesVersion(ResVersion)
                .SetTileTimeline(TimelineBuilders.Timeline.FromLayoutElement(t)).Build();
        }
    }

    static TileBuilders.Tile BuildTile(Context ctx)
    {
        Pal.Load(ctx);
        int cpuC = Argb(Pal.Primary), gpuC = Argb(Pal.Secondary), acc = Argb(Pal.Accent);
        var s = PcStore.Load(ctx);
        bool paired = PcStore.Paired(ctx);
        bool have = s.At > 0 && s.Online && s.AgeMs < 10 * 60_000;
        var col = new Layout.Column.Builder().SetHorizontalAlignment(Layout.HorizontalAlignCenter);

        col.AddContent(Label(s.Name, 12, Sub));
        if (!paired) col.AddContent(Label("Abra o app para conectar", 13, Sub));
        else if (!have)
        {
            // Sem leitura recente: mostra o último número que havia, apagado, em vez de uma tela vazia.
            var row0 = new Layout.Row.Builder().SetVerticalAlignment(Layout.VerticalAlignCenter);
            row0.AddContent(Metric(s.Cpu, "CPU", Sub, Sub));
            row0.AddContent(Spacer(22, true));
            row0.AddContent(Metric(s.Gpu, "GPU", Sub, Sub));
            col.AddContent(row0.Build());
            col.AddContent(Label(s.At > 0 ? "PC fora da rede" : "Buscando o PC…", 13, s.At > 0 ? Bad : Sub, true));
        }
        else
        {
            var row = new Layout.Row.Builder().SetVerticalAlignment(Layout.VerticalAlignCenter);
            row.AddContent(Metric(s.Cpu, "CPU", cpuC, cpuC));
            row.AddContent(Spacer(22, true));
            row.AddContent(Metric(s.Gpu, "GPU", gpuC, gpuC));
            col.AddContent(row.Build());
            string status = s.Alert ? "⚠ Alerta no PC" : s.Paused ? "BIOS (auto)" : s.Profile;
            col.AddContent(Label(status, 13, s.Alert ? Bad : s.Paused ? Warn : acc, true));
        }

        string line = _note != null && Java.Lang.JavaSystem.CurrentTimeMillis() - _noteAt < 6000 ? _note
            : have && PcStore.ShutdownLine(s) is { } sl ? Minutes(s, sl) : null;
        if (line != null) col.AddContent(Label(line, 12, Warn));

        if (paired)
        {
            col.AddContent(Spacer(6, false));
            var buttons = new Layout.Row.Builder();
            if (have && s.ShutdownKind is "pending" or "timer" or "download")
            {
                if (s.ShutdownKind == "timer") { buttons.AddContent(Chip("+15", "plus15", Warn)); buttons.AddContent(Spacer(6, true)); }
                buttons.AddContent(Chip("Cancelar", "cancel", Bad));
            }
            else
            {
                buttons.AddContent(Chip("Perfil", "next", acc));
                buttons.AddContent(Spacer(6, true));
                buttons.AddContent(Chip("⏻ 30 min", "t30", Warn));
            }
            col.AddContent(buttons.Build());
        }

        // Tocar fora dos botões abre o app
        var open = new ActionBuilders.LaunchAction.Builder()
            .SetAndroidActivity(new ActionBuilders.AndroidActivity.Builder()
                .SetPackageName(ctx.PackageName)
                .SetClassName(Java.Lang.Class.FromType(typeof(MainActivity)).Name)
                .Build())
            .Build();
        var rootB = new Layout.Box.Builder();
        try { Dim.Set(rootB, "setWidth", Dim.Container, Dim.Expand()); Dim.Set(rootB, "setHeight", Dim.Container, Dim.Expand()); } catch { }
        var root = rootB
            .SetModifiers(new Mods.Modifiers.Builder()
                .SetClickable(new Mods.Clickable.Builder().SetId("open").SetOnClick(open).Build())
                .Build())
            .AddContent(col.Build())
            .Build();

        return new TileBuilders.Tile.Builder()
            .SetResourcesVersion(ResVersion)
            .SetFreshnessIntervalMillis(s.ShutdownKind != null ? 30_000 : 120_000)
            .SetTileTimeline(TimelineBuilders.Timeline.FromLayoutElement(root))
            .Build();
    }

    /// <summary>No bloco o texto não anda sozinho: mostra minutos em vez de segundos.</summary>
    static string Minutes(PcStore.Snapshot s, string line)
    {
        if (s.ShutdownLeft is not int left) return line;
        string verb = line.StartsWith("Reinicia") ? "Reinicia" : "Desliga";
        return left < 90 ? $"{verb} em instantes" : $"{verb} em {(left + 59) / 60} min";
    }

    static Layout.ILayoutElement Metric(float? v, string name, int numColor, int nameColor)
    {
        var c = new Layout.Column.Builder().SetHorizontalAlignment(Layout.HorizontalAlignCenter);
        c.AddContent(Label(v is float f ? $"{f:0}°" : "--", 30, v >= 85 ? Bad : numColor == Sub ? Sub : Text, true));
        c.AddContent(Label(name, 11, nameColor));
        return c.Build();
    }

    static Layout.ILayoutElement Label(string text, float sp, int color, bool bold = false)
    {
        var font = new Layout.FontStyle.Builder();
        font.SetColor(ColorBuilders.Argb(color));
        font.SetWeight(bold ? Layout.FontWeightBold : Layout.FontWeightNormal);
        try { Dim.Set(font, "setSize", Dim.SpProp, Dim.Sp(sp)); } catch { }
        return new Layout.Text.Builder().SetText(text).SetMaxLines(2).SetFontStyle(font.Build().JavaCast<Layout.FontStyle>()).Build();
    }

    static Layout.ILayoutElement Spacer(float dp, bool width)
    {
        var b = new Layout.Spacer.Builder();
        try { Dim.Set(b, width ? "setWidth" : "setHeight", Dim.SpacerDim, Dim.Dp(dp)); } catch { }
        return b.Build();
    }

    static Layout.ILayoutElement Chip(string text, string id, int color)
    {
        var corner = new Mods.Corner.Builder();
        var border = new Mods.Border.Builder().SetColor(ColorBuilders.Argb(color));
        var pad = new Mods.Padding.Builder();
        try
        {
            Dim.Set(corner, "setRadius", Dim.DpProp, Dim.Dp(18));
            Dim.Set(border, "setWidth", Dim.DpProp, Dim.Dp(1.5f));
            Dim.Set(pad, "setStart", Dim.DpProp, Dim.Dp(12));
            Dim.Set(pad, "setEnd", Dim.DpProp, Dim.Dp(12));
            Dim.Set(pad, "setTop", Dim.DpProp, Dim.Dp(7));
            Dim.Set(pad, "setBottom", Dim.DpProp, Dim.Dp(7));
        }
        catch { }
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
    /// Medidas (dp, sp, expandir) e o id do último botão tocado. A ligação C# da ProtoLayout 1.4 veio sem a classe
    /// DimensionBuilders nem os métodos que recebem medidas, então chamamos o Java por reflexão (sem JNI cru, que
    /// exige cuidar de referências locais e já derrubou o bloco).
    /// </summary>
    static class Dim
    {
        const string D = "androidx.wear.protolayout.DimensionBuilders";
        public const string DpProp = D + "$DpProp", SpProp = D + "$SpProp", SpacerDim = D + "$SpacerDimension", Container = D + "$ContainerDimension";

        static Java.Lang.ClassLoader Loader => Java.Lang.Class.FromType(typeof(PcTileService)).ClassLoader;
        static Java.Lang.Class C(string name) => Java.Lang.Class.ForName(name, true, Loader);

        public static Java.Lang.Object Dp(float v) => C(D).GetMethod("dp", Java.Lang.Float.Type).Invoke(null, new Java.Lang.Float(v));
        public static Java.Lang.Object Sp(float v) => C(D).GetMethod("sp", Java.Lang.Float.Type).Invoke(null, new Java.Lang.Float(v));
        public static Java.Lang.Object Expand() => C(D).GetMethod("expand").Invoke(null);

        /// <summary>builder.metodo(valor), com o tipo do parâmetro dado pelo nome da classe Java.</summary>
        public static void Set(Java.Lang.Object builder, string method, string argClass, Java.Lang.Object value) =>
            builder.Class.GetMethod(method, C(argClass)).Invoke(builder, value);

        /// <summary>Qual botão do bloco foi tocado: request.getCurrentState().getLastClickableId().</summary>
        public static string LastClick(Java.Lang.Object request)
        {
            var state = request.Class.GetMethod("getCurrentState").Invoke(request);
            if (state == null) return null;
            string id = state.Class.GetMethod("getLastClickableId").Invoke(state)?.ToString();
            return string.IsNullOrEmpty(id) || id == "open" ? null : id;
        }
    }
}
