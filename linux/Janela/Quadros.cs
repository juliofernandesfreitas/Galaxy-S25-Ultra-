using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;

namespace CentralDoPC.Janela;

/// <summary>
/// Relógio único das animações, preso aos quadros da janela (RequestAnimationFrame): um passo por quadro desenhado,
/// no ritmo do monitor (75 Hz no PC do Júlio; <see cref="Tela"/>). O relógio antigo (timer de 16 ms) batia 62,5 vezes
/// por segundo contra os 60 quadros da janela e de vez em quando um passo se perdia.
/// Cada animação recebe o tempo do quadro (s) e devolve se ainda precisa de mais quadros. Para sozinho quando nada
/// se mexe e pausa enquanto outra janela cobre esta inteira (jogo em tela cheia, vídeo, janela maximizada na frente).
/// </summary>
public static class Anim
{
    static readonly Stopwatch Clock = Stopwatch.StartNew();
    static readonly List<Func<double, bool>> Items = new();
    static DispatcherTimer? _timer;      // fotos de prévia (sem quadros de verdade) e conferência da pausa
    static double _last;
    static TimeSpan? _lastFrame;
    static bool _pedido, _paused;
    static double _lastCover = -1;
    static bool _covered;
    // CENTRALDOPC_FPS=1: escreve quantos quadros por segundo as animações estão recebendo (para medir)
    static readonly bool Medir = Environment.GetEnvironmentVariable("CENTRALDOPC_FPS") == "1";
    static int _quadros;
    static double _medidoEm;

    public static double Now => Clock.Elapsed.TotalSeconds;

    /// <summary>Janela que dá o ritmo (os quadros dela). Sem ela (fotos de prévia), timer de 16 ms.</summary>
    public static TopLevel? Host { get; set; }

    /// <summary>Animações paradas porque outra janela cobre esta.</summary>
    public static bool Paused => _paused;

    /// <summary>Quadros por segundo que as animações receberam (o último segundo andando).</summary>
    public static double Passos { get; private set; }

    public static void Run(Func<double, bool> step)
    {
        if (Items.Contains(step)) return;
        Items.Add(step);
        if (_paused) return;
        if (Host != null && !App.Prints) Pedir();
        else
        {
            _timer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(16), DispatcherPriority.Render, (_, _) => TickTimer());
            if (!_timer.IsEnabled) { _last = Now; _timer.Start(); }
        }
    }

    static void Pedir()
    {
        if (_pedido || Host == null) return;
        if (Items.Count == 0) return;
        _pedido = true;
        Host.RequestAnimationFrame(OnFrame);
    }

    static void OnFrame(TimeSpan t)
    {
        _pedido = false;
        if (Covered()) { Pausar(); return; }
        // Tempo entre quadros pelo relógio da própria janela (passos iguais); o primeiro depois de parado vale 1 quadro
        double dt = _lastFrame is TimeSpan lf ? (t - lf).TotalSeconds : Tela.Quadro;
        if (dt <= 0 || dt > 0.25) dt = Tela.Quadro;
        _lastFrame = t;
        _quadros++;
        double agora = Now;
        if (agora - _medidoEm >= 1)
        {
            // Só vale um segundo andando direto (parado no meio não conta)
            if (_medidoEm > 0 && agora - _medidoEm < 1.5) Passos = _quadros / (agora - _medidoEm);
            if (Medir) Console.WriteLine($"[tela] {_quadros} quadros/s ({Items.Count} animações)");
            _quadros = 0; _medidoEm = agora;
        }
        Step(Math.Min(dt, 0.1));
        if (Items.Count > 0) Pedir();
        else _lastFrame = null;
    }

    static void TickTimer()
    {
        double now = Now;
        if (_paused)
        {
            if (!Covered()) Retomar();
            return;
        }
        double dt = Math.Clamp(now - _last, 0.001, 0.1);
        _last = now;
        Step(dt);
        if (Items.Count == 0) _timer?.Stop();
    }

    static void Step(double dt)
    {
        for (int i = Items.Count - 1; i >= 0; i--)
        {
            bool keep;
            try { keep = Items[i](dt); } catch { keep = false; }
            if (!keep && i < Items.Count) Items.RemoveAt(i);
        }
    }

    static void Pausar()
    {
        Console.WriteLine("[tela] animações em pausa: outra janela cobre a Central");
        _paused = true;
        _lastFrame = null;
        _timer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(250), DispatcherPriority.Background, (_, _) => TickTimer());
        _timer.Interval = TimeSpan.FromMilliseconds(250);
        _timer.Start();
    }

    static void Retomar()
    {
        Console.WriteLine("[tela] animações de volta");
        _paused = false;
        _timer?.Stop();
        if (_timer != null) _timer.Interval = TimeSpan.FromMilliseconds(16);
        Pedir();
    }

    static readonly CultureInfo Br = CultureInfo.GetCultureInfo("pt-BR");

    /// <summary>
    /// A conta da folga para Configurações › Sobre: taxa do monitor, quadros do relógio e quanto do quadro o desenho
    /// de cada gabinete usa (e quantos quadros por segundo ele daria).
    /// </summary>
    public static string Resumo()
    {
        var sb = new StringBuilder();
        string passos = Passos > 0 ? string.Create(Br, $" ({Passos:0} quadros por segundo agora)") : "";
        if (Tela.Lida)
            sb.Append(string.Create(Br, $"Tela: {Tela.Hz:0} Hz. As animações andam no ritmo do monitor{passos} e param quando um jogo em tela cheia cobre a Central."));
        else
            sb.Append(string.Create(Br, $"Tela: o Linux não informou a taxa do monitor; desenhando a {Tela.Hz:0} quadros por segundo{passos}."));
        bool algum = Linha(sb, CenaGabinete.Ultima3D, "Gabinete 3D");
        algum |= Linha(sb, CenaGabinete.Ultima2D, "Gabinete da aba Ventoinhas");
        if (!algum) sb.Append("\nGabinete: abra a aba Gabinete para medir o desenho.");
        return sb.ToString();
    }

    static bool Linha(StringBuilder sb, CenaGabinete? c, string nome)
    {
        if (c == null || c.DesenhosPorSegundo <= 0) return false;
        double quadro = 1000 / Tela.Hz, ms = c.DesenhoMs, ar = c.ArMs;
        // O que segura o quadro: o desenho ou a imagem do ar (montada em outras linhas), o maior
        double usado = Math.Max(ms, ar);
        sb.Append(string.Create(Br, $"\n{nome} (última vez na tela): {c.DesenhosPorSegundo:0} quadros por segundo; cada desenho leva {ms:0.0} ms"));
        if (ar > 0) sb.Append(string.Create(Br, $" e a imagem do ar {ar:0.0} ms (em {c.Nucleos} núcleos)"));
        sb.Append(string.Create(Br, $" de um quadro de {quadro:0.0} ms: "));
        sb.Append(usado < quadro ? string.Create(Br, $"sobram {quadro - usado:0.0} ms de folga.") : "não cabe em um quadro.");
        return true;
    }

    /// <summary>Confere (no máximo 4 vezes por segundo) se outra janela cobre esta.</summary>
    static bool Covered()
    {
        double now = Now;
        if (now - _lastCover < 0.25) return _covered;
        _lastCover = now;
        _covered = Host != null && !App.Prints && Cobertura.Coberta(Host);
        return _covered;
    }
}

/// <summary>
/// Ritmo da tela. O Avalonia no Linux desenha a 60 quadros por segundo fixos (SleepLoopRenderTimer(60) no X11);
/// aqui ele passa para a taxa do monitor onde a janela está (lida do XRandR, igual ao "xrandr": 75 Hz no PC do Júlio).
/// </summary>
public static class Tela
{
    /// <summary>Quadros por segundo da janela agora.</summary>
    public static double Hz { get; private set; } = 60;
    /// <summary>A taxa veio do monitor (XRandR ou CENTRALDOPC_HZ); false = 60 padrão do Avalonia.</summary>
    public static bool Lida { get; private set; }
    /// <summary>Tempo de um quadro (s).</summary>
    public static double Quadro => 1 / Hz;

    static double _aplicado;

    /// <summary>Lê a taxa do monitor da janela e ajusta o relógio de desenho do Avalonia. Pode chamar sempre que a janela mudar de lugar.</summary>
    public static void Ajustar(Window w)
    {
        try
        {
            var px = w.Position;
            double s = w.RenderScaling;
            int cx = px.X + (int)(w.Bounds.Width * s / 2), cy = px.Y + (int)(w.Bounds.Height * s / 2);
            double? hz = XRandR.Taxa(cx, cy);
            if (Environment.GetEnvironmentVariable("CENTRALDOPC_HZ") is { } env && double.TryParse(env, System.Globalization.CultureInfo.InvariantCulture, out var forcado)) hz = forcado;
            if (hz is not double v || v < 30 || v > 500) return;
            if (Math.Abs(v - _aplicado) < 0.5) return;
            if (!RelogioDoAvalonia(v)) return;
            _aplicado = v;
            Hz = v;
            Lida = true;
            Console.WriteLine($"[tela] desenhando a {v:0.##} quadros por segundo (monitor)");
        }
        catch { }
    }

    /// <summary>
    /// Troca o intervalo do relógio de desenho (o SleepLoopRenderTimer que o Avalonia criou com 60). É interno do
    /// Avalonia: se algo mudar numa versão nova, nada quebra, só continua em 60.
    /// </summary>
    static bool RelogioDoAvalonia(double hz)
    {
        var loc = Type.GetType("Avalonia.AvaloniaLocator, Avalonia.Base");
        var cur = loc?.GetProperty("Current", BindingFlags.Public | BindingFlags.Static)?.GetValue(null);
        var tipoTimer = Type.GetType("Avalonia.Rendering.IRenderTimer, Avalonia.Base");
        if (cur == null || tipoTimer == null) return false;
        var get = cur.GetType().GetMethod("GetService", new[] { typeof(Type) });
        var timer = get?.Invoke(cur, new object[] { tipoTimer });
        if (timer == null || timer.GetType().FullName != "Avalonia.Rendering.SleepLoopRenderTimer") return false;
        var f = timer.GetType().GetField("_timeBetweenTicks", BindingFlags.NonPublic | BindingFlags.Instance);
        if (f == null || f.FieldType != typeof(TimeSpan)) return false;
        f.SetValue(timer, TimeSpan.FromSeconds(1 / hz));
        return true;
    }
}

/// <summary>Taxa do monitor pelo XRandR (a mesma conta do programa xrandr: dotClock / (hTotal × vTotal)).</summary>
static class XRandR
{
    public static double? Taxa(int x, int y)
    {
        IntPtr d = XOpenDisplay(IntPtr.Zero);
        if (d == IntPtr.Zero) return null;
        IntPtr res = IntPtr.Zero;
        try
        {
            res = XRRGetScreenResourcesCurrent(d, XDefaultRootWindow(d));
            if (res == IntPtr.Zero) return null;
            int ncrtc = Marshal.ReadInt32(res, 16);
            IntPtr crtcs = Marshal.ReadIntPtr(res, 24);
            int nmode = Marshal.ReadInt32(res, 48);
            IntPtr modes = Marshal.ReadIntPtr(res, 56);
            double? melhor = null, primeiro = null;
            for (int i = 0; i < ncrtc; i++)
            {
                IntPtr info = XRRGetCrtcInfo(d, res, Marshal.ReadIntPtr(crtcs, i * 8));
                if (info == IntPtr.Zero) continue;
                try
                {
                    int cx = Marshal.ReadInt32(info, 8), cy = Marshal.ReadInt32(info, 12);
                    int cw = Marshal.ReadInt32(info, 16), ch = Marshal.ReadInt32(info, 20);
                    long mode = Marshal.ReadInt64(info, 24);
                    if (mode == 0 || cw <= 0 || ch <= 0) continue;   // monitor desligado
                    double? hz = null;
                    for (int m = 0; m < nmode; m++)
                    {
                        IntPtr mi = modes + m * 80;
                        if (Marshal.ReadInt64(mi, 0) != mode) continue;
                        double dot = (ulong)Marshal.ReadInt64(mi, 16);
                        double hTotal = (uint)Marshal.ReadInt32(mi, 32), vTotal = (uint)Marshal.ReadInt32(mi, 48);
                        long flags = Marshal.ReadInt64(mi, 72);
                        if ((flags & 0x20) != 0) vTotal *= 2;   // RR_DoubleScan
                        if ((flags & 0x10) != 0) vTotal /= 2;   // RR_Interlace
                        if (hTotal > 0 && vTotal > 0) hz = dot / (hTotal * vTotal);
                        break;
                    }
                    if (hz == null) continue;
                    primeiro ??= hz;
                    if (x >= cx && x < cx + cw && y >= cy && y < cy + ch) melhor = hz;
                }
                finally { XRRFreeCrtcInfo(info); }
            }
            return melhor ?? primeiro;
        }
        catch { return null; }
        finally
        {
            if (res != IntPtr.Zero) XRRFreeScreenResources(res);
            XCloseDisplay(d);
        }
    }

    [DllImport("libX11.so.6")] static extern IntPtr XOpenDisplay(IntPtr name);
    [DllImport("libX11.so.6")] static extern int XCloseDisplay(IntPtr d);
    [DllImport("libX11.so.6")] static extern IntPtr XDefaultRootWindow(IntPtr d);
    [DllImport("libXrandr.so.2")] static extern IntPtr XRRGetScreenResourcesCurrent(IntPtr d, IntPtr window);
    [DllImport("libXrandr.so.2")] static extern void XRRFreeScreenResources(IntPtr res);
    [DllImport("libXrandr.so.2")] static extern IntPtr XRRGetCrtcInfo(IntPtr d, IntPtr res, IntPtr crtc);
    [DllImport("libXrandr.so.2")] static extern void XRRFreeCrtcInfo(IntPtr info);
}

/// <summary>
/// Outra janela cobre esta inteira (jogo em tela cheia, vídeo, janela maximizada na frente)? Pela janela ativa do
/// X11 (_NET_ACTIVE_WINDOW). Fora do X11 (ou se algo falhar) responde "não" e nada pausa.
/// </summary>
static class Cobertura
{
    static IntPtr _dpy, _aAtiva, _aPid, _aTipo, _aDesktop, _aDock;
    static bool _falhou;

    public static bool Coberta(TopLevel janela)
    {
        if (_falhou) return false;
        try
        {
            if (janela.TryGetPlatformHandle() is not { HandleDescriptor: "XID" } h) return false;
            if (_dpy == IntPtr.Zero)
            {
                _dpy = XOpenDisplay(IntPtr.Zero);
                if (_dpy == IntPtr.Zero) { _falhou = true; return false; }
                _aAtiva = XInternAtom(_dpy, "_NET_ACTIVE_WINDOW", false);
                _aPid = XInternAtom(_dpy, "_NET_WM_PID", false);
                _aTipo = XInternAtom(_dpy, "_NET_WM_WINDOW_TYPE", false);
                _aDesktop = XInternAtom(_dpy, "_NET_WM_WINDOW_TYPE_DESKTOP", false);
                _aDock = XInternAtom(_dpy, "_NET_WM_WINDOW_TYPE_DOCK", false);
            }
            IntPtr root = XDefaultRootWindow(_dpy);
            IntPtr ativa = Prop(root, _aAtiva);
            if (ativa == IntPtr.Zero || ativa == h.Handle) return false;
            if (Prop(ativa, _aPid) == Environment.ProcessId) return false;     // janelas da própria Central
            IntPtr tipo = Prop(ativa, _aTipo);
            if (tipo == _aDesktop || tipo == _aDock) return false;              // área de trabalho e painéis
            if (!Retangulo(ativa, root, out var a) || !Retangulo(h.Handle, root, out var c)) return false;
            return a.X <= c.X && a.Y <= c.Y && a.Right >= c.Right && a.Bottom >= c.Bottom;
        }
        catch { _falhou = true; return false; }
    }

    /// <summary>Primeiro valor (32 bits do X = long do C) da propriedade, ou 0.</summary>
    static IntPtr Prop(IntPtr w, IntPtr atom)
    {
        if (XGetWindowProperty(_dpy, w, atom, IntPtr.Zero, (IntPtr)1, false, IntPtr.Zero /* AnyPropertyType */,
                out _, out int format, out IntPtr n, out _, out IntPtr data) != 0 || data == IntPtr.Zero) return IntPtr.Zero;
        try { return format == 32 && n != IntPtr.Zero ? Marshal.ReadIntPtr(data) : IntPtr.Zero; }
        finally { XFree(data); }
    }

    static bool Retangulo(IntPtr w, IntPtr root, out PixelRect r)
    {
        r = default;
        if (XGetGeometry(_dpy, w, out _, out _, out _, out uint width, out uint height, out _, out _) == 0) return false;
        if (!XTranslateCoordinates(_dpy, w, root, 0, 0, out int x, out int y, out _)) return false;
        r = new PixelRect(x, y, (int)width, (int)height);
        return width > 0 && height > 0;
    }

    [DllImport("libX11.so.6")] static extern IntPtr XOpenDisplay(IntPtr name);
    [DllImport("libX11.so.6")] static extern IntPtr XDefaultRootWindow(IntPtr d);
    [DllImport("libX11.so.6")] static extern IntPtr XInternAtom(IntPtr d, string name, bool onlyIfExists);
    [DllImport("libX11.so.6")] static extern int XGetWindowProperty(IntPtr d, IntPtr w, IntPtr property, IntPtr offset, IntPtr length, bool delete,
        IntPtr reqType, out IntPtr actualType, out int actualFormat, out IntPtr nitems, out IntPtr bytesAfter, out IntPtr prop);
    [DllImport("libX11.so.6")] static extern int XFree(IntPtr data);
    [DllImport("libX11.so.6")] static extern int XGetGeometry(IntPtr d, IntPtr drawable, out IntPtr root, out int x, out int y,
        out uint width, out uint height, out uint border, out uint depth);
    [DllImport("libX11.so.6")] static extern bool XTranslateCoordinates(IntPtr d, IntPtr src, IntPtr dest, int srcX, int srcY,
        out int destX, out int destY, out IntPtr child);
}
