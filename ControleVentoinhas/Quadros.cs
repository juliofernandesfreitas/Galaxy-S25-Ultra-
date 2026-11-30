using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

namespace ControleVentoinhas;

/// <summary>
/// Relógio único das animações, no ritmo do monitor. Cada passo sai logo depois do vblank (a hora em que o monitor
/// troca a imagem): em 60 Hz são 60 passos certinhos por segundo, em 144 Hz são 144. O relógio antigo (timer de 15 ms
/// do Windows) batia umas 64 vezes por segundo contra 60 do monitor, e algumas vezes por segundo um passo se perdia
/// (um tranquinho no ar, nas hélices e nos gráficos).
/// Cada animação é uma função que recebe o tempo do quadro (segundos) e devolve se ainda precisa de mais quadros.
/// O relógio para sozinho quando nada está animando, e pausa enquanto outro programa cobre a janela inteira
/// (jogo em tela cheia, vídeo, janela maximizada na frente): o processador e a placa de vídeo ficam para ele.
/// </summary>
public static class Anim
{
    static readonly List<Func<float, bool>> Items = new();
    static readonly Stopwatch Clock = Stopwatch.StartNew();
    static long _last;                 // hora (Stopwatch) do último passo
    static bool _running, _paused;
    static SynchronizationContext? _ui;
    // Reserva: sem vblank (Área de Trabalho Remota, driver básico) anda a cada 15 ms; com vblank só vigia
    // (se o vblank sumir por 100 ms, o relógio continua por ele) e confere a pausa.
    static System.Windows.Forms.Timer? _timer;
    static long _lastCover;
    static bool _covered;

    /// <summary>Segundos desde que o programa abriu (para animações contínuas).</summary>
    public static double Now => Clock.Elapsed.TotalSeconds;

    /// <summary>Tempo de um quadro do monitor onde a janela está (s): 1/60, 1/144...</summary>
    public static float FrameTime => VBlank.Period is float p && VBlank.Works ? p : 1 / 64f;

    /// <summary>Animações paradas porque outro programa cobre a janela.</summary>
    public static bool Paused => _paused;

    static PorSegundo _passos;
    /// <summary>Passos do relógio por segundo (o último segundo andando).</summary>
    public static float Passos => _passos.Valor;

    public static void Run(Func<float, bool> step)
    {
        if (Items.Contains(step)) return;
        Items.Add(step);
        if (_running) return;
        _running = true;
        _last = Stopwatch.GetTimestamp();
        _ui ??= SynchronizationContext.Current;
        if (_timer == null)
        {
            _timer = new System.Windows.Forms.Timer();
            _timer.Tick += (_, _) => OnTimer();
        }
        if (!_paused && _ui != null) VBlank.Start(_ui, OnVBlank);
        _timer.Interval = VBlank.Running ? 100 : 15;
        _timer.Start();
    }

    /// <summary>Vblank chegou (na linha da interface).</summary>
    static void OnVBlank(long stamp)
    {
        if (!_running || _paused) return;
        Step(stamp);
    }

    static void OnTimer()
    {
        if (!_running) { _timer?.Stop(); return; }
        long now = Stopwatch.GetTimestamp();
        if (_paused)
        {
            if (!Covered(now)) Resume(now);
            return;
        }
        // O vblank voltou a funcionar (monitor ligou de novo): volta para ele
        if (!VBlank.Running && VBlank.Works && _ui != null) VBlank.Start(_ui, OnVBlank);
        // Vblank em dia: o timer só vigia
        if (VBlank.Running && (now - VBlank.LastStamp) * 1000 / Stopwatch.Frequency < 100) { _timer!.Interval = 100; return; }
        _timer!.Interval = 15;
        Step(now);
    }

    static void Step(long stamp)
    {
        if (Covered(stamp)) { Pause(); return; }
        float dt = Math.Clamp((stamp - _last) / (float)Stopwatch.Frequency, 0.001f, 0.1f);
        _last = stamp;
        _passos.Marca(stamp);
        for (int i = Items.Count - 1; i >= 0; i--)
        {
            bool keep;
            try { keep = Items[i](dt); } catch { keep = false; }
            if (!keep && i < Items.Count) Items.RemoveAt(i);
        }
        if (Items.Count == 0) Stop();
    }

    static void Stop()
    {
        _running = false;
        VBlank.Stop();
        _timer?.Stop();
    }

    static void Pause()
    {
        _paused = true;
        VBlank.Stop();
        if (_timer != null) _timer.Interval = 250;
    }

    static void Resume(long now)
    {
        _paused = false;
        _last = now;
        if (_ui != null) VBlank.Start(_ui, OnVBlank);
        if (_timer != null) _timer.Interval = VBlank.Running ? 100 : 15;
    }

    /// <summary>Confere (no máximo 4 vezes por segundo) se outro programa cobre a janela principal.</summary>
    static bool Covered(long now)
    {
        if ((now - _lastCover) * 4 < Stopwatch.Frequency) return _covered;
        _lastCover = now;
        try
        {
            var main = Application.OpenForms.Count > 0 ? Application.OpenForms[0] : null;
            _covered = main != null && main.IsHandleCreated && Cobertura.Coberta(main.Handle);
            if (main != null && main.IsHandleCreated) VBlank.Device = Screen.FromHandle(main.Handle).DeviceName;
        }
        catch { _covered = false; }
        return _covered;
    }

    /// <summary>Controle visível na tela agora (janela aberta e não minimizada)?</summary>
    public static bool OnScreen(Control c) =>
        !c.IsDisposed && c.Visible && c.FindForm() is { Visible: true } f && f.WindowState != FormWindowState.Minimized;

    static readonly CultureInfo Br = CultureInfo.GetCultureInfo("pt-BR");

    /// <summary>
    /// Conta da folga para Configurações › Sobre: Hz do monitor, passos do relógio e quanto do quadro o desenho do
    /// gabinete usa (e quantos quadros por segundo ele daria).
    /// </summary>
    public static string Resumo()
    {
        var sb = new System.Text.StringBuilder();
        string passos = Passos > 0 ? string.Create(Br, $" ({Passos:0} passos por segundo)") : "";
        if (!VBlank.Works)
            sb.Append($"Tela: o Windows não deu o ritmo do monitor (Área de Trabalho Remota ou driver básico); as animações andam pelo relógio de reserva{passos}.");
        else if (VBlank.Period is float p && p > 0)
            sb.Append(string.Create(Br, $"Tela: {1 / p:0} Hz. As animações andam presas ao monitor{passos} e param quando um jogo em tela cheia cobre a Central."));
        else
            sb.Append("Tela: medindo o ritmo do monitor…");

        var g = ChassisView.Ritmo;
        string nome = ChassisView.Ritmo3D ? "Gabinete 3D" : "Gabinete";
        if (g == null || g.Fps <= 0)
        {
            sb.Append($"\n{nome}: abra a aba Gabinete para medir o desenho.");
            return sb.ToString();
        }
        float quadro = FrameTime * 1000, ms = g.PaintMs;
        // O que segura o quadro: o desenho (linha da tela) ou a imagem do ar (outras linhas), o maior
        float usado = ChassisView.Ritmo3D ? Math.Max(ms, ChassisView.ArMs) : ms;
        sb.Append(string.Create(Br, $"\n{nome} (última vez na tela): {g.Fps:0} quadros por segundo; cada desenho leva {ms:0.0} ms"));
        if (ChassisView.Ritmo3D && ChassisView.ArMs > 0)
            sb.Append(string.Create(Br, $" e a imagem do ar {ChassisView.ArMs:0.0} ms (em {ChassisView.AirCores} núcleos)"));
        sb.Append(string.Create(Br, $" de um quadro de {quadro:0.0} ms: "));
        if (g.Each > 1) sb.Append(string.Create(Br, $"não cabe em um quadro, redesenha a cada {g.Each} quadros do monitor."));
        else sb.Append(usado < quadro ? string.Create(Br, $"sobram {quadro - usado:0.0} ms de folga.") : "no limite do quadro.");
        return sb.ToString();
    }
}

/// <summary>Conta eventos por segundo. Parou mais de 1/4 s: recomeça a contar (sem misturar o tempo parado).</summary>
struct PorSegundo
{
    long _ini, _ult;
    int _n;
    public float Valor;

    public void Marca(long agora)
    {
        if (_ini == 0 || (agora - _ult) * 4 > Stopwatch.Frequency) { _ini = agora; _n = 0; }
        else if (++_n > 0 && agora - _ini >= Stopwatch.Frequency)
        {
            Valor = _n * (float)Stopwatch.Frequency / (agora - _ini);
            _ini = agora; _n = 0;
        }
        _ult = agora;
    }
}

/// <summary>
/// Decide em quais quadros do monitor um desenho pesado (gabinete 3D, gráfico rolando) é refeito: em todos, se o
/// desenho couber folgado no tempo de um quadro; senão um sim, um não (ou um a cada 3...). Sempre em passos
/// iguais, para o movimento não tropeçar.
/// </summary>
public sealed class FramePacer
{
    readonly Stopwatch _paint = new();
    float _acc, _paintMs;
    int _each = 1;
    PorSegundo _fps;

    /// <summary>Tempo médio do desenho (ms).</summary>
    public float PaintMs => _paintMs;
    /// <summary>Desenhos por segundo (o último segundo na tela).</summary>
    public float Fps => _fps.Valor;

    public void BeginPaint() => _paint.Restart();

    public void EndPaint()
    {
        float ms = (float)_paint.Elapsed.TotalMilliseconds;
        _paintMs = _paintMs == 0 ? ms : _paintMs + (ms - _paintMs) * 0.1f;
        _fps.Marca(Stopwatch.GetTimestamp());
    }

    /// <summary>De quantos em quantos quadros do monitor redesenha (1 = todos).</summary>
    public int Each => _each;

    /// <summary>Soma o tempo do quadro; true quando é hora de redesenhar.</summary>
    public bool Due(float dt)
    {
        _acc += dt;
        float frame = Anim.FrameTime, ms = _paintMs / 1000f;
        // Até 80% do quadro para o desenho (o resto é a cópia para a tela e o resto da janela). Só volta a desenhar
        // em todo quadro quando sobrar bem (60%), para não ficar trocando de ritmo
        if (_each < 4 && ms > frame * _each * 0.8f) _each++;
        else if (_each > 1 && ms < frame * (_each - 1) * 0.6f) _each--;
        if (_acc < frame * (_each - 0.5f)) return false;
        _acc = 0;
        return true;
    }
}

/// <summary>
/// Espera o vblank do monitor da janela numa linha própria (D3DKMTWaitForVerticalBlankEvent, o mesmo que o Chrome
/// usava) e avisa a linha da interface, um aviso por vez: se a interface estiver ocupada, os avisos se juntam.
/// Sem esse caminho (Área de Trabalho Remota, driver básico) usa o DwmFlush; se nada funcionar, Works = false
/// e o <see cref="Anim"/> volta para o timer de 15 ms.
/// </summary>
static class VBlank
{
    static Thread? _thread;
    static readonly AutoResetEvent Wake = new(false);
    static volatile bool _active;
    static SynchronizationContext? _ui;
    static Action<long>? _on;
    static int _posted;
    static long _stamp;
    static readonly SendOrPostCallback Deliver = _ =>
    {
        Interlocked.Exchange(ref _posted, 0);
        _on?.Invoke(Interlocked.Read(ref _stamp));
    };

    /// <summary>Monitor da janela ("\\.\DISPLAY1"). Trocou: a linha reabre no monitor novo.</summary>
    public static volatile string? Device;
    /// <summary>Tempo medido entre dois vblanks (s), null até medir.</summary>
    public static float? Period { get; private set; }
    /// <summary>false: o vblank não funcionou aqui (o relógio usa o timer).</summary>
    public static bool Works { get; private set; } = true;
    public static bool Running => _active && Works;
    public static long LastStamp => Interlocked.Read(ref _stamp);

    public static void Start(SynchronizationContext ui, Action<long> on)
    {
        if (!Works) return;
        _ui = ui; _on = on;
        _active = true;
        if (_thread == null)
        {
            _thread = new Thread(Loop) { IsBackground = true, Name = "Relógio da tela (vblank)", Priority = ThreadPriority.AboveNormal };
            _thread.Start();
        }
        Wake.Set();
    }

    public static void Stop() => _active = false;

    static void Loop()
    {
        uint adapter = 0, source = 0;
        string? opened = null;
        bool useDwm = false;
        int fails = 0, outliers = 0;
        long prev = 0;
        while (true)
        {
            if (!_active)
            {
                prev = 0;
                Wake.WaitOne();
                continue;
            }
            string? dev = Device;
            if (adapter == 0 && !useDwm || dev != opened)
            {
                Close(ref adapter);
                opened = dev;
                adapter = Open(dev, out source);
                useDwm = adapter == 0;
                Period = null; outliers = 0; prev = 0;
            }

            bool ok;
            try
            {
                if (!useDwm)
                {
                    var w = new D3DKMT_WAITFORVERTICALBLANKEVENT { hAdapter = adapter, hDevice = 0, VidPnSourceId = source };
                    ok = D3DKMTWaitForVerticalBlankEvent(ref w) == 0;
                }
                else ok = DwmFlush() == 0;
            }
            catch { ok = false; }

            long now = Stopwatch.GetTimestamp();
            double ms = prev == 0 ? 0 : (now - prev) * 1000.0 / Stopwatch.Frequency;
            // Falhou ou voltou na hora (monitor desligado, modo de vídeo trocando...): não deixa girar em falso
            if (!ok || prev != 0 && ms < 2)
            {
                if (++fails >= 30)
                {
                    if (!useDwm) { Close(ref adapter); useDwm = true; opened = dev; fails = 0; }
                    else { Works = false; _active = false; Close(ref adapter); opened = null; useDwm = false; fails = 0; RetryLater(); }
                }
                Thread.Sleep(8);
                prev = Stopwatch.GetTimestamp();
                continue;
            }
            fails = 0;
            if (prev != 0 && ms < 50)
            {
                float p = (float)(ms / 1000);
                if (Period is not float cur) Period = p;
                // Quadro perdido (2× o período) não conta; muitos seguidos = o monitor mudou de Hz
                else if (p < cur * 1.5f && p > cur * 0.6f) { Period = cur + (p - cur) * 0.05f; outliers = 0; }
                else if (++outliers > 30) { Period = p; outliers = 0; }
            }
            prev = now;
            Interlocked.Exchange(ref _stamp, now);
            if (Interlocked.Exchange(ref _posted, 1) == 0)
            {
                try { _ui?.Post(Deliver, null); }
                catch { Interlocked.Exchange(ref _posted, 0); }
            }
        }
    }

    /// <summary>Sem vblank agora (monitor desligado?): tenta de novo daqui a 10 s.</summary>
    static void RetryLater() => _ = Task.Delay(10_000).ContinueWith(_ => Works = true);

    static uint Open(string? device, out uint source)
    {
        source = 0;
        if (string.IsNullOrEmpty(device)) device = Screen.PrimaryScreen?.DeviceName;
        if (string.IsNullOrEmpty(device)) return 0;
        IntPtr dc = IntPtr.Zero;
        try
        {
            dc = CreateDCW(null, device, null, IntPtr.Zero);
            if (dc == IntPtr.Zero) return 0;
            var o = new D3DKMT_OPENADAPTERFROMHDC { hDc = dc };
            if (D3DKMTOpenAdapterFromHdc(ref o) != 0) return 0;
            source = o.VidPnSourceId;
            return o.hAdapter;
        }
        catch { return 0; }
        finally { if (dc != IntPtr.Zero) DeleteDC(dc); }
    }

    static void Close(ref uint adapter)
    {
        if (adapter == 0) return;
        try { var c = new D3DKMT_CLOSEADAPTER { hAdapter = adapter }; D3DKMTCloseAdapter(ref c); } catch { }
        adapter = 0;
    }

    [StructLayout(LayoutKind.Sequential)] struct LUID { public uint LowPart; public int HighPart; }
    [StructLayout(LayoutKind.Sequential)] struct D3DKMT_OPENADAPTERFROMHDC { public IntPtr hDc; public uint hAdapter; public LUID AdapterLuid; public uint VidPnSourceId; }
    [StructLayout(LayoutKind.Sequential)] struct D3DKMT_CLOSEADAPTER { public uint hAdapter; }
    [StructLayout(LayoutKind.Sequential)] struct D3DKMT_WAITFORVERTICALBLANKEVENT { public uint hAdapter; public uint hDevice; public uint VidPnSourceId; }

    [DllImport("gdi32.dll")] static extern int D3DKMTOpenAdapterFromHdc(ref D3DKMT_OPENADAPTERFROMHDC p);
    [DllImport("gdi32.dll")] static extern int D3DKMTCloseAdapter(ref D3DKMT_CLOSEADAPTER p);
    [DllImport("gdi32.dll")] static extern int D3DKMTWaitForVerticalBlankEvent(ref D3DKMT_WAITFORVERTICALBLANKEVENT p);
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)] static extern IntPtr CreateDCW(string? driver, string device, string? output, IntPtr init);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
    [DllImport("dwmapi.dll")] static extern int DwmFlush();
}

/// <summary>Outro programa cobre a janela inteira (jogo em tela cheia, vídeo, janela maximizada na frente)?</summary>
static class Cobertura
{
    public static bool Coberta(IntPtr janela)
    {
        // Em outra área de trabalho virtual do Windows: escondida
        if (DwmGetWindowAttribute(janela, 14 /* DWMWA_CLOAKED */, out int cloaked, 4) == 0 && cloaked != 0) return true;
        IntPtr fg = GetForegroundWindow();
        if (fg == IntPtr.Zero || fg == janela) return false;
        GetWindowThreadProcessId(fg, out uint pid);
        if (pid == (uint)Environment.ProcessId) return false;          // janelas da própria Central
        // A área de trabalho ocupa a tela toda, mas fica atrás de tudo
        if (Classe(fg) is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") return false;
        // Janela transparente por cima (sobreposição de jogo, gravador de tela...) não esconde nada
        long ex = GetWindowLongPtrW(fg, -20 /* GWL_EXSTYLE */).ToInt64();
        if ((ex & (0x20 /* WS_EX_TRANSPARENT */ | 0x80000 /* WS_EX_LAYERED */)) != 0) return false;
        if (!Rect(fg, out var f) || !Rect(janela, out var c)) return false;
        return f.Left <= c.Left && f.Top <= c.Top && f.Right >= c.Right && f.Bottom >= c.Bottom;
    }

    /// <summary>Retângulo visível da janela (sem a borda invisível de redimensionar do Windows 10/11).</summary>
    static bool Rect(IntPtr h, out RECT r)
    {
        if (DwmGetWindowAttribute(h, 9 /* DWMWA_EXTENDED_FRAME_BOUNDS */, out r, Marshal.SizeOf<RECT>()) == 0 && r.Right > r.Left) return true;
        return GetWindowRect(h, out r);
    }

    static string Classe(IntPtr h)
    {
        Span<char> buf = stackalloc char[64];
        int n = GetClassNameW(h, ref MemoryMarshal.GetReference(buf), buf.Length);
        return n > 0 ? new string(buf[..n]) : "";
    }

    [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassNameW(IntPtr h, ref char name, int max);

    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] static extern IntPtr GetWindowLongPtrW(IntPtr h, int index);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int attr, out int value, int size);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int attr, out RECT value, int size);
}
