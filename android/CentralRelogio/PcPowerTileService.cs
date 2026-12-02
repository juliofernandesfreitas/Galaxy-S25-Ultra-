#nullable disable warnings // a ligação C# das bibliotecas do Wear marca quase tudo como "pode ser nulo"
using Android.App;
using Android.Runtime;
using Android.Content;
using AndroidX.Concurrent.Futures;
using AndroidX.Wear.ProtoLayout;
using AndroidX.Wear.Tiles;
using ControleVentoinhasMobile.Services;
using Google.Common.Util.Concurrent;
using ResourceBuilders = AndroidX.Wear.ProtoLayout.ResourceBuilders;

namespace CentralRelogio;

/// <summary>
/// Bloco "Ventoinhas e energia": perfil anterior/próximo e os botões Suspender, Ligar (Wake-on-LAN) e Reiniciar no outro sistema.
/// Os três botões de energia pedem um segundo toque em 3 s (o primeiro "arma" e o botão vira "Confirmar"); Suspender e Reiniciar
/// no outro sistema só valem com o relógio no pulso. Desenha sempre da última leitura guardada, como o outro Bloco, e o desenho em
/// si é em Java (Java/PcPowerTile.java). O Bloco "Central do PC" (PcTileService) continua como estava.
/// </summary>
[Service(Name = "com.juliofreitas.controleventoinhas.relogio.PcPowerTileService", Exported = true,
    Label = "Ventoinhas e energia", Icon = "@mipmap/icone",
    Permission = "com.google.android.wearable.permission.BIND_TILE_PROVIDER")]
[IntentFilter(new[] { "androidx.wear.tiles.action.BIND_TILE_PROVIDER" })]
[MetaData("androidx.wear.tiles.PREVIEW", Resource = "@mipmap/icone")]
public class PcPowerTileService : TileService
{
    const string ResVersion = "3";
    const int FreshMs = 10_000;
    const string JavaTile = "com.juliofreitas.controleventoinhas.relogio.PcPowerTile";
    const string JavaSimple = "com.juliofreitas.controleventoinhas.relogio.PcTile";
    static int Argb(Android.Graphics.Color c) => c.ToArgb();

    static string _armed, _note;
    static long _armedAt, _noteAt;

    public static void RequestUpdate(Context ctx) =>
        GetUpdater(ctx).RequestUpdate(Java.Lang.Class.FromType(typeof(PcPowerTileService)));

    protected override IListenableFuture OnTileRequest(RequestBuilders.TileRequest request)
    {
        var ctx = ApplicationContext;
        string click = null;
        try { click = LastClick(request); } catch { }
        var future = ResolvableFuture.Create();
        try
        {
            if (click != null) RunClick(ctx, click);
            else if (PcStore.Paired(ctx) && PcStore.Load(ctx).AgeMs > 8_000)
                Task.Run(async () => { try { await PcStore.RefreshAsync(ctx, 5000); await MaybeBoot(ctx); RequestUpdate(ctx); } catch { } });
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

    /// <summary>A função de reiniciar no outro sistema muda pouco: lê o PC de novo no máximo a cada 2 min.</summary>
    static async Task MaybeBoot(Context ctx)
    {
        var p = PcStore.P(ctx);
        long now = Java.Lang.JavaSystem.CurrentTimeMillis();
        if (now - p.GetLong("bs_read", 0) < 120_000 || PcStore.Link(ctx) is not { } link) return;
        await BootSwitch.RefreshAsync(ctx, link);
        p.Edit()!.PutLong("bs_read", now)!.Apply();
    }

    static void SetNote(string note)
    {
        _note = note;
        _noteAt = Java.Lang.JavaSystem.CurrentTimeMillis();
    }

    /// <summary>Toque num botão: perfil age na hora; energia pede um segundo toque em 3 s.</summary>
    static void RunClick(Context ctx, string id)
    {
        long now = Java.Lang.JavaSystem.CurrentTimeMillis();
        bool power = id is "sleep" or "wake" or "bootswitch";
        if (power && !(_armed == id && now - _armedAt < 3000))
        {
            _armed = id; _armedAt = now;
            SetNote("Toque de novo para confirmar");
            new Android.OS.Handler(Android.OS.Looper.MainLooper).PostDelayed(() => { if (_armed == id) { _armed = null; _note = null; RequestUpdate(ctx); } }, 3100);
            return; // o desenho que o sistema pede logo depois já mostra o botão armado
        }
        _armed = null;
        SetNote(id switch { "prof_prev" or "prof_next" => "Trocando perfil…", "sleep" => "Suspendendo…", "wake" => "Pedido enviado…", _ => "Pedindo…" });
        Task.Run(async () =>
        {
            string done;
            try
            {
                var s = PcStore.Load(ctx);
                if (Wrist.Critical(id == "sleep" ? "sleep" : id == "bootswitch" ? "bootswitch" : "") && !await Wrist.OnWristAsync(ctx)) done = Wrist.Refused;
                else switch (id)
                {
                    case "prof_prev": done = await PcStore.StepProfileAsync(ctx, -1); break;
                    case "prof_next": done = await PcStore.StepProfileAsync(ctx, +1); break;
                    case "sleep":
                        await PcStore.Link(ctx)!.PostAsync("/api/power", new { action = "sleep" });
                        PcStore.P(ctx).Edit()!.PutLong("sd_seen", Java.Lang.JavaSystem.CurrentTimeMillis())!.Apply();
                        done = "PC suspenso";
                        break;
                    case "wake":
                        await PcStore.Link(ctx)!.WakeAsync();
                        BootSwitch.WakeStart(ctx);
                        done = $"Ligando {s.Name}…";
                        break;
                    default:
                        var info = BootSwitch.Load(ctx);
                        await BootSwitch.RequestAsync(ctx, PcStore.Link(ctx)!, info);
                        done = $"Reiniciando {s.Name} no {BootSwitch.Show(info.Label)}…";
                        break;
                }
            }
            catch (Exception ex) { done = ex is ApiException { Status: not null } ? "O PC recusou" : "Sem conexão com o PC"; }
            SetNote(done);
            MonitorService.Nudge();
            try { await PcStore.RefreshAsync(ctx, 5000); } catch { }
            PcStore.NotifyViews(ctx, force: true);
            RequestUpdate(ctx);
            await Task.Delay(5000);
            if (Java.Lang.JavaSystem.CurrentTimeMillis() - _noteAt >= 4900) { _note = null; RequestUpdate(ctx); }
        });
    }

    // ---------- Ponte para o Java ----------

    static Java.Lang.Class JavaClass(string name) =>
        Java.Lang.Class.ForName(name, true, Java.Lang.Class.FromType(typeof(PcPowerTileService)).ClassLoader);

    static Java.Lang.Class StringClass => Java.Lang.Class.ForName("java.lang.String");

    static string LastClick(Java.Lang.Object request)
    {
        var id = JavaClass(JavaSimple).GetMethod("lastClick", Java.Lang.Class.ForName("java.lang.Object")).Invoke(null, request)?.ToString();
        return string.IsNullOrEmpty(id) ? null : id;
    }

    static Java.Lang.Object Safe(Context ctx)
    {
        try { return BuildTile(ctx); }
        catch (Exception ex)
        {
            try { System.IO.File.WriteAllText(System.IO.Path.Combine(ctx.FilesDir.AbsolutePath, "tile-erro.txt"), DateTime.Now + "\n" + ex); } catch { }
            ErrorReport.Install(ctx);
            ErrorReport.Add("bloco", "Erro ao desenhar o Bloco", ex.ToString());
            string msg = "Bloco: " + ex.GetType().Name + " " + ex.Message;
            return JavaClass(JavaSimple).GetMethod("simple", StringClass, StringClass)
                .Invoke(null, new Java.Lang.String(ResVersion), new Java.Lang.String(msg.Length > 120 ? msg[..120] : msg));
        }
    }

    static Java.Lang.Object BuildTile(Context ctx)
    {
        Pal.Load(ctx);
        var s = PcStore.Load(ctx);
        bool paired = PcStore.Paired(ctx);
        bool have = s.At > 0 && s.Online && s.AgeMs < 10 * 60_000;
        int mode = !paired ? 0 : have ? 2 : 1;
        string sys = have && s.Os != "" ? (s.Os == "windows" ? "Win" : "Debian") : "";
        string name = (string.IsNullOrEmpty(s.Name) ? "PC" : s.Name) + (sys != "" ? " · " + sys : "");
        string profile = !have ? (s.At > 0 ? "PC fora da rede" : "Buscando…") : s.Paused ? "BIOS (auto)" : s.Profile.Length > 0 ? s.Profile : "Perfil";
        int profileC = !have ? Argb(Pal.Sub) : s.Paused ? Argb(Pal.Warn) : Argb(Pal.Accent);
        var boot = BootSwitch.Load(ctx);
        string bootText = boot.Known && boot.Available && have ? boot.Button : "";
        long now = Java.Lang.JavaSystem.CurrentTimeMillis();
        string line = _note != null && now - _noteAt < 6000 ? _note : BootSwitch.Waking(ctx) && !have ? $"Ligando {s.Name}…" : "";
        string armed = _armed != null && now - _armedAt < 3000 ? _armed : "";
        string[] f =
        {
            ResVersion, ctx.PackageName ?? "", Java.Lang.Class.FromType(typeof(MainActivity)).Name, name, mode.ToString(), profile, profileC.ToString(),
            armed, bootText, line, Argb(Pal.Sub).ToString(), Argb(Pal.Accent).ToString(), Argb(Pal.Text).ToString(), Argb(Pal.Sub).ToString(),
            Argb(Pal.Warn).ToString(), Argb(Pal.Bad).ToString(), FreshMs.ToString(),
        };
        return JavaClass(JavaTile).GetMethod("build", StringClass).Invoke(null, new Java.Lang.String(string.Join("\u001f", f)));
    }
}
