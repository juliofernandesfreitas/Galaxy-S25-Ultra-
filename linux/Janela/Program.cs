using System.Diagnostics;
using System.Globalization;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Threading;

namespace CentralDoPC.Janela;

public static class AppInfo
{
    public static string Version { get; } = Ver();

    static string Ver()
    {
        var v = typeof(AppInfo).Assembly.GetName().Version;
        return v == null ? "0.0.0" : $"{v.Major}.{v.Minor}.{Math.Max(0, v.Build)}";
    }
}

public static class Program
{
    public static InstanciaUnica? InstanciaUnica { get; private set; }
    /// <summary>Aba pedida na linha de comando (--pagina Sensores).</summary>
    public static string? PaginaInicial { get; private set; }

    [STAThread]
    public static int Main(string[] args)
    {
        var br = CultureInfo.GetCultureInfo("pt-BR");
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.DefaultThreadCurrentUICulture = br;
        CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = br;

        if (args.Contains("--versao") || args.Contains("--version")) { Console.WriteLine(AppInfo.Version); return 0; }
        int pi = Array.IndexOf(args, "--pagina");
        if (pi >= 0 && pi + 1 < args.Length) PaginaInicial = args[pi + 1];
        Hud.Dark = args.Contains("--claro") ? false : args.Contains("--escuro") || Prefs.Escuro(Prefs.Tema);

        int pr = Array.IndexOf(args, "--prints");
        if (pr >= 0) return Fotos(pr + 1 < args.Length ? args[pr + 1] : "prints", args);

        // Uma janela só: abrir de novo traz a que já está aberta para a frente
        InstanciaUnica = InstanciaUnica.Tentar();
        if (InstanciaUnica == null) return 0;
        try
        {
            return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        }
        finally { InstanciaUnica.Dispose(); }
    }

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>()
        .UsePlatformDetect()
        .WithInterFont()
        .With(new FontManagerOptions { DefaultFamilyName = "fonts:Inter#Inter" })
        .With(new X11PlatformOptions { WmClass = "centraldopc" })
        .LogToTrace();

    // ================= Fotos de prévia (sem tela) =================

    /// <summary>Abre a janela sem tela, conecta no serviço e salva uma foto de cada aba.</summary>
    static int Fotos(string dir, string[] args)
    {
        int Arg(string name, int def) { int i = Array.IndexOf(args, name); return i >= 0 && i + 1 < args.Length && int.TryParse(args[i + 1], out var v) ? v : def; }
        int w = Arg("--largura", 1600), h = Arg("--altura", 940);
        int ai = Array.IndexOf(args, "--abas");
        string[]? only = ai >= 0 && ai + 1 < args.Length ? args[ai + 1].Split(',') : null;
        Directory.CreateDirectory(dir);
        App.Prints = true;
        AppBuilder.Configure<App>()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
            .WithInterFont()
            .With(new FontManagerOptions { DefaultFamilyName = "fonts:Inter#Inter" })
            .SetupWithoutStarting();
        AvaloniaSynchronizationContext.InstallIfNeeded();

        var win = new JanelaPrincipal { Width = w, Height = h };
        win.Show();
        bool ok = Bombear(() => Conexao.Atual.State == Conexao.Estado.Conectado && Conexao.Atual.Status != null, 20000);
        Console.WriteLine(ok ? "Conectado ao serviço." : "Sem serviço: as fotos mostram o aviso.");
        Bombear(null, 2500);
        int n = 1;
        foreach (var page in JanelaPrincipal.NomesPaginas)
        {
            if (only != null && !only.Any(o => page.StartsWith(o, StringComparison.OrdinalIgnoreCase))) { n++; continue; }
            win.Mostrar(page);
            Bombear(null, page is "Gabinete" ? 6000 : 3000);
            var frame = win.CaptureRenderedFrame();
            string file = Path.Combine(dir, $"{n++}-{Arquivo(page)}.png");
            frame?.Save(file);
            Console.WriteLine(file);
        }
        if (args.Contains("--montagem") && win.Pagina("Gabinete") is PaginaGabinete gab)
        {
            win.Mostrar("Gabinete");
            Bombear(null, 2000);
            _ = gab.ComecarMontagem();
            Bombear(() => gab.MontagemPronta, 240000);
            gab.MostrarMelhor();
            Bombear(null, 5000);
            string file = Path.Combine(dir, $"{n++}-montagem.png");
            win.CaptureRenderedFrame()?.Save(file);
            Console.WriteLine(file);
        }
        if (args.Contains("--diagnostico"))
        {
            var dj = new DiagnosticoJanela { Width = 780, Height = Arg("--altura-diag", 1100) };
            dj.Show();
            Bombear(null, 1500);
            Bombear(() => dj.Pronto, 240000);
            Bombear(null, 1200);
            string file = Path.Combine(dir, $"{n++}-diagnostico.png");
            dj.CaptureRenderedFrame()?.Save(file);
            Console.WriteLine(file);
            dj.Close();
        }
        if (args.Contains("--estados"))
        {
            foreach (var (estado, erro, nome) in new[] { (Conexao.Estado.SemServico, "parado", "sem-servico"), (Conexao.Estado.SemPermissao, (string?)null, "sem-permissao") })
            {
                win.SimularEstado(estado, erro);
                Bombear(null, 800);
                var frame = win.CaptureRenderedFrame();
                string file = Path.Combine(dir, $"{n++}-{nome}.png");
                frame?.Save(file);
                Console.WriteLine(file);
            }
        }
        Conexao.Atual.Stop();
        return 0;
    }

    static string Arquivo(string s)
    {
        var norm = s.Normalize(NormalizationForm.FormD);
        var chars = norm.Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark).ToArray();
        return new string(chars).ToLowerInvariant().Replace(' ', '-');
    }

    static bool Bombear(Func<bool>? done, int ms)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < ms)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            if (done?.Invoke() == true) return true;
            Thread.Sleep(15);
        }
        Dispatcher.UIThread.RunJobs();
        return done?.Invoke() ?? true;
    }
}

/// <summary>Garante uma janela só por usuário (um socket em XDG_RUNTIME_DIR).</summary>
public sealed class InstanciaUnica : IDisposable
{
    readonly Socket _sock;
    readonly string _path;

    InstanciaUnica(Socket s, string path) { _sock = s; _path = path; }

    public static InstanciaUnica? Tentar()
    {
        string dir = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR") is { Length: > 0 } x && Directory.Exists(x) ? x : Path.GetTempPath();
        string path = Path.Combine(dir, $"centraldopc-janela-{Environment.UserName}.sock");
        try
        {
            using var c = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            c.Connect(new UnixDomainSocketEndPoint(path));
            c.Send("mostrar\n"u8);
            return null;
        }
        catch { }
        try { File.Delete(path); } catch { }
        try
        {
            var s = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            s.Bind(new UnixDomainSocketEndPoint(path));
            s.Listen(4);
            return new InstanciaUnica(s, path);
        }
        catch
        {
            // Sem como garantir: abre assim mesmo
            return new InstanciaUnica(new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified), "");
        }
    }

    public void Ouvir(Action mostrar)
    {
        if (_path.Length == 0) return;
        _ = Task.Run(async () =>
        {
            while (true)
            {
                try
                {
                    using var c = await _sock.AcceptAsync();
                    Dispatcher.UIThread.Post(mostrar);
                }
                catch (ObjectDisposedException) { return; }
                catch { await Task.Delay(200); }
            }
        });
    }

    public void Dispose()
    {
        try { _sock.Dispose(); } catch { }
        if (_path.Length > 0) try { File.Delete(_path); } catch { }
    }
}
