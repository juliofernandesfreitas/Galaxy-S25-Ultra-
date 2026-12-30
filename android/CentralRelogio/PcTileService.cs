#nullable disable warnings // a ligação C# das bibliotecas do Wear marca quase tudo como "pode ser nulo"
using Android.App;
using Android.Runtime;
using Android.Content;
using AndroidX.Concurrent.Futures;
using AndroidX.Wear.ProtoLayout;
using AndroidX.Wear.Tiles;
using Google.Common.Util.Concurrent;
using ResourceBuilders = AndroidX.Wear.ProtoLayout.ResourceBuilders;

namespace CentralRelogio;

/// <summary>
/// Bloco (Tile) "Central do PC". Desenha SEMPRE na hora, a partir da última leitura guardada (SharedPreferences),
/// sem esperar a rede: temperaturas de CPU e GPU, perfil ativo e dois botões que funcionam (próximo perfil e
/// desligar em 30 min; com contagem ativa, Cancelar e +15). A leitura nova vem em segundo plano e pede um
/// redesenho do bloco quando chega. O desenho em si é feito em Java (Java/PcTile.java), com a API original da
/// ProtoLayout: a ligação C# dela devolvia objetos nulos no aparelho real. Aqui só se juntam os textos e as cores.
/// Se algo der errado, mostra o erro em texto simples (e grava em tile-erro.txt) em vez de abrir preto.
/// </summary>
[Service(Name = "com.juliofreitas.controleventoinhas.relogio.PcTileService", Exported = true,
    Label = "Central do PC", Icon = "@mipmap/icone",
    Permission = "com.google.android.wearable.permission.BIND_TILE_PROVIDER")]
[IntentFilter(new[] { "androidx.wear.tiles.action.BIND_TILE_PROVIDER" })]
[MetaData("androidx.wear.tiles.PREVIEW", Resource = "@mipmap/icone")]
public class PcTileService : TileService
{
    const string ResVersion = "3";
    /// <summary>Validade do desenho: depois disso o sistema pede outro (leitura nova a cada 5 s com o bloco aberto).</summary>
    const int FreshMs = 5_000;
    const string JavaTile = "com.juliofreitas.controleventoinhas.relogio.PcTile";
    static int Argb(Android.Graphics.Color c) => c.ToArgb();

    static string _note;
    static long _noteAt;

    public static void RequestUpdate(Context ctx) =>
        GetUpdater(ctx).RequestUpdate(Java.Lang.Class.FromType(typeof(PcTileService)));

    protected override IListenableFuture OnTileRequest(RequestBuilders.TileRequest request)
    {
        var ctx = ApplicationContext;
        string click = null;
        try { click = LastClick(request); } catch { }
        var future = ResolvableFuture.Create();
        try
        {
            if (click != null) RunClick(ctx, click);
            else if (PcStore.Paired(ctx) && PcStore.Load(ctx).AgeMs > 8_000 && !PcStore.TileLive)
                // Leitura velha: busca em segundo plano; quando chegar, o bloco é redesenhado. O desenho de agora não espera.
                Task.Run(async () => { try { await PcStore.RefreshAsync(ctx, 5000); PcStore.NotifyViews(ctx, force: true); } catch { } });
        }
        catch { }
        future.Set(Safe(ctx));
        return future;
    }

    // ---------- Bloco aberto na tela: acompanha o PC em tempo real ----------

    static CancellationTokenSource _live;

    /// <summary>
    /// O bloco entrou na tela: modo ao vivo. Pede leitura já e repete a cada 1,5 s (ritmo fixo: se uma leitura
    /// demora, a próxima não espera nem se acumula). Cada leitura redesenha o bloco quase sem espera, e se o
    /// celular passar de 2 s o Wi‑Fi direto entra na corrida (AutoLink). Ao sair, volta ao ciclo econômico.
    /// </summary>
    protected override void OnTileEnterEvent(EventBuilders.TileEnterEvent requestParams)
    {
        base.OnTileEnterEvent(requestParams);
        var ctx = ApplicationContext;
        CancellationToken ct;
        lock (typeof(PcTileService)) { _live?.Cancel(); _live = new CancellationTokenSource(); ct = _live.Token; }
        PcStore.TileLive = true;
        try { PcStore.NotifyViews(ctx, force: true); } catch { }
        Task.Run(async () =>
        {
            long end = Java.Lang.JavaSystem.CurrentTimeMillis() + 5 * 60_000; // segurança: se o aviso de saída se perder, para sozinho
            int busy = 0;
            try
            {
                while (!ct.IsCancellationRequested && Java.Lang.JavaSystem.CurrentTimeMillis() < end)
                {
                    if (PcStore.Paired(ctx) && Interlocked.Exchange(ref busy, 1) == 0)
                        _ = Task.Run(async () => { try { await PcStore.RefreshAsync(ctx, 2500); } catch { } finally { Interlocked.Exchange(ref busy, 0); } });
                    try { await Task.Delay(1500, ct); } catch { return; }
                }
            }
            finally { lock (typeof(PcTileService)) { if (_live != null && _live.Token == ct) PcStore.TileLive = false; } } // fim por tempo
        });
    }

    protected override void OnTileLeaveEvent(EventBuilders.TileLeaveEvent requestParams)
    {
        base.OnTileLeaveEvent(requestParams);
        lock (typeof(PcTileService)) { _live?.Cancel(); _live = null; }
        PcStore.TileLive = false;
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

    // ---------- Ponte para o Java (reflexão com o carregador de classes do app) ----------

    static Java.Lang.Class JavaClass() =>
        Java.Lang.Class.ForName(JavaTile, true, Java.Lang.Class.FromType(typeof(PcTileService)).ClassLoader);

    static Java.Lang.Class StringClass => Java.Lang.Class.ForName("java.lang.String");

    static string LastClick(Java.Lang.Object request)
    {
        var id = JavaClass().GetMethod("lastClick", Java.Lang.Class.ForName("java.lang.Object")).Invoke(null, request)?.ToString();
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
            return JavaClass().GetMethod("simple", StringClass, StringClass)
                .Invoke(null, new Java.Lang.String(ResVersion), new Java.Lang.String(msg.Length > 120 ? msg[..120] : msg));
        }
    }

    static Java.Lang.Object BuildTile(Context ctx)
    {
        Pal.Load(ctx);
        var s = PcStore.Load(ctx);
        bool paired = PcStore.Paired(ctx);
        bool have = s.At > 0 && s.Online && s.AgeMs < 10 * 60_000;
        int text = Argb(Pal.Text), sub = Argb(Pal.Sub), bad = Argb(Pal.Bad), warn = Argb(Pal.Warn), acc = Argb(Pal.Accent);

        int mode = !paired ? 0 : have ? 2 : 1;
        string cpu = s.Cpu is float c ? $"{c:0}°" : "--", gpu = s.Gpu is float g ? $"{g:0}°" : "--";
        int cpuC = !have ? sub : s.CpuRaw >= 85 ? bad : Argb(Pal.Primary), gpuC = !have ? sub : s.Gpu >= 85 ? bad : Argb(Pal.Secondary);
        string status; int statusC;
        if (!have) { status = s.At > 0 ? "PC fora da rede" : "Buscando o PC…"; statusC = s.At > 0 ? bad : sub; }
        else if (s.Alert) { status = "⚠ Alerta no PC"; statusC = bad; }
        else if (s.Paused) { status = "BIOS (auto)"; statusC = warn; }
        else { status = s.Profile.Length > 0 ? s.Profile : "Perfil"; statusC = acc; }

        string line = _note != null && Java.Lang.JavaSystem.CurrentTimeMillis() - _noteAt < 6000 ? _note
            : have && PcStore.ShutdownLine(s) is { } sl ? Minutes(s, sl) : "";
        string buttons = have && s.ShutdownKind is "pending" or "timer" or "download" ? (s.ShutdownKind == "timer" ? "timer" : "cancel") : "normal";

        string[] f =
        {
            ResVersion, ctx.PackageName ?? "", Java.Lang.Class.FromType(typeof(MainActivity)).Name, string.IsNullOrEmpty(s.Name) ? "PC" : s.Name,
            mode.ToString(), cpu, gpu, cpuC.ToString(), gpuC.ToString(), status, statusC.ToString(), line, warn.ToString(), buttons,
            acc.ToString(), text.ToString(), sub.ToString(), warn.ToString(), bad.ToString(), FreshMs.ToString(),
        };
        return JavaClass().GetMethod("build", StringClass).Invoke(null, new Java.Lang.String(string.Join("\u001f", f)));
    }

    /// <summary>No bloco o texto não anda sozinho: mostra minutos em vez de segundos.</summary>
    static string Minutes(PcStore.Snapshot s, string line)
    {
        if (s.ShutdownLeft is not int left) return line;
        string verb = line.StartsWith("Reinicia") ? "Reinicia" : "Desliga";
        return left < 90 ? $"{verb} em instantes" : $"{verb} em {(left + 59) / 60} min";
    }
}
