#if ANDROID
using Android.Views;
#endif

namespace ControleVentoinhasMobile.Views;

/// <summary>
/// Relógio no ritmo da tela (vsync, pelo Choreographer do Android): chama os inscritos uma vez por quadro,
/// com o tempo exato desde o quadro anterior. Na tela de 120 Hz são 120 chamadas por segundo.
/// Só roda enquanto houver inscritos. Usar só na thread da tela.
/// </summary>
/// <remarks>
/// Substitui os timers fixos de 33 ms (30 fps, e ainda fora de compasso com a tela) e o relógio das
/// animações do MAUI, que usa Environment.TickCount (milissegundos de baixa resolução) e por isso anda
/// aos trancos a 120 Hz. Aqui o tempo vem do próprio vsync, então cada quadro anda a mesma distância.
/// </remarks>
public static class FrameClock
{
    static Action<float>[] _subs = Array.Empty<Action<float>>();
    static long _lastNanos;
    static bool _posted;
    static float _minDt = float.MaxValue;
    static int _frames;
    static readonly List<TaskCompletionSource> _waiters = new();
    static long _drawTicks, _lastWork;

    /// <summary>Tempo gasto desenhando no quadro atual (Hud.Draw soma aqui); vai para a dica de desempenho.</summary>
    internal static void AddDrawTicks(long ticks) => _drawTicks += ticks;

    /// <summary>Duração de um quadro da tela, em segundos (medida nos próprios quadros: 1/120 a 120 Hz).</summary>
    public static float Period { get; private set; } = 1 / 60f;

    /// <summary>Quadros por segundo da tela agora (120 no S25 Ultra com "Suavidade de movimento" adaptável).</summary>
    public static float Hz => 1 / Period;

    /// <summary>Instante do vsync do quadro atual (nanossegundos, relógio monotônico do Android).</summary>
    public static long FrameTimeNanos { get; private set; }

    /// <summary>Chama <paramref name="onFrame"/> a cada quadro com o tempo desde o anterior (segundos). Dispose para parar.</summary>
    public static IDisposable Subscribe(Action<float> onFrame)
    {
        _subs = [.. _subs, onFrame];
        Post();
        return new Subscription(onFrame);
    }

    /// <summary>Espera N quadros (ex.: deixar o Android medir uma view recém-mostrada antes de animar).</summary>
    public static async Task NextFramesAsync(int count = 1)
    {
        for (int i = 0; i < count; i++)
        {
            var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _waiters.Add(tcs);
            Post();
            await tcs.Task;
        }
    }

    /// <summary>Taxa informada pela tela (usada só até os primeiros quadros chegarem).</summary>
    internal static void HintRefreshRate(float hz)
    {
        if (hz >= 20 && _frames == 0 && _lastNanos == 0) Period = 1 / hz;
    }

    static void Remove(Action<float> f)
    {
        int i = Array.IndexOf(_subs, f);
        if (i < 0) return;
        var copy = new Action<float>[_subs.Length - 1];
        Array.Copy(_subs, 0, copy, 0, i);
        Array.Copy(_subs, i + 1, copy, i, _subs.Length - i - 1);
        _subs = copy;
    }

    static void Post()
    {
        if (_posted) return;
        if (!MainThread.IsMainThread) { MainThread.BeginInvokeOnMainThread(Post); return; }
        _posted = true;
#if ANDROID
        Choreographer.Instance!.PostFrameCallback(Callback.Instance);
#else
        Application.Current?.Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(16), () => DoFrame(System.Diagnostics.Stopwatch.GetTimestamp() * (1_000_000_000L / System.Diagnostics.Stopwatch.Frequency)));
#endif
    }

    static void DoFrame(long nanos)
    {
        _posted = false;
        float dt = _lastNanos == 0 ? Period : (nanos - _lastNanos) / 1e9f;
        // Voltou de uma pausa (ou o relógio andou para trás): conta como um quadro só, sem pulo
        if (dt <= 0 || dt > 0.25f) dt = Period;
        _lastNanos = nanos;
        FrameTimeNanos = nanos;

        // O menor intervalo visto em 60 quadros é o período do vsync (quadros perdidos só aumentam o intervalo)
        if (dt < _minDt) _minDt = dt;
        if (++_frames % 60 == 0)
        {
            if (_minDt > 0.004f && _minDt < 0.05f) Period = _minDt;
            _minDt = float.MaxValue;
        }

        long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
#if ANDROID
        // Trabalho do quadro anterior (animação + desenho) para a dica de desempenho do Android
        if (_lastWork > 0 && _subs.Length > 0)
            PerfHint.Report((_lastWork + _drawTicks) * (1_000_000_000L / System.Diagnostics.Stopwatch.Frequency), (long)(Period * 1e9f));
        _drawTicks = 0;
#endif
        var subs = _subs;
        for (int i = 0; i < subs.Length; i++)
        {
            try { subs[i](dt); }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine("FrameClock: " + ex); }
        }

        _lastWork = System.Diagnostics.Stopwatch.GetTimestamp() - t0;

        if (_waiters.Count > 0)
        {
            var ws = _waiters.ToArray();
            _waiters.Clear();
            foreach (var w in ws) w.TrySetResult();
        }

        if (_subs.Length > 0 || _waiters.Count > 0) Post();
        else _lastNanos = 0; // parou: o próximo começo não conta o tempo parado
    }

    sealed class Subscription(Action<float> f) : IDisposable
    {
        Action<float>? _f = f;

        public void Dispose()
        {
            if (_f == null) return;
            if (!MainThread.IsMainThread) { var f = _f; _f = null; MainThread.BeginInvokeOnMainThread(() => Remove(f)); return; }
            Remove(_f);
            _f = null;
        }
    }

#if ANDROID
    sealed class Callback : Java.Lang.Object, Choreographer.IFrameCallback
    {
        public static readonly Callback Instance = new();
        public void DoFrame(long frameTimeNanos) => FrameClock.DoFrame(frameTimeNanos);
    }
#endif

    /// <summary>A view está na tela agora? (visível, com a janela aberta e não escondida atrás de outra aba)</summary>
    public static bool IsShown(VisualElement v)
    {
#if ANDROID
        if (v.Handler?.PlatformView is not Android.Views.View pv) return false;
        return pv.IsAttachedToWindow && pv.IsShown && pv.WindowVisibility == ViewStates.Visible;
#else
        return v.IsVisible;
#endif
    }
}

/// <summary>
/// Laço de animação de uma GraphicsView no ritmo da tela, enquanto ela aparece. Dorme quando a view some
/// (outra aba, outra tela por cima, app em segundo plano) e acorda sozinho no próximo desenho dela.
/// Se o aparelho não der conta de todo quadro, passa a desenhar um sim, um não (60 fps estáveis em vez
/// de 120 com tropeços) e tenta voltar para 120 de tempos em tempos.
/// </summary>
public sealed class ViewLoop
{
    readonly GraphicsView _view;
    readonly Action<float> _step;
    IDisposable? _sub;
    bool _want, _sleeping;
    float _acc;
    int _skip;

    // Ritmo: 1 = todo quadro; 2 = um sim, um não
    int _div = 1;
    int _seen, _late;
    float _minElapsed = float.MaxValue, _sinceChange, _retryAfter = 6;

    public ViewLoop(GraphicsView view, Action<float> step)
    {
        _view = view;
        _step = step;
        view.Loaded += (_, _) => Start();
        view.Unloaded += (_, _) => Stop();
    }

    public bool Running => _sub != null;

    /// <summary>Quadros desenhados por segundo agora (120 ou 60 a 120 Hz).</summary>
    public float Fps => FrameClock.Hz / _div;

    public void Start()
    {
        _want = true;
        _sleeping = false;
        Resume();
    }

    public void Stop()
    {
        _want = false;
        _sleeping = false;
        Pause();
    }

    /// <summary>Chamar no começo do Draw da view: acorda o laço que dormiu porque a view saiu da tela.</summary>
    public void OnDraw()
    {
        if (_sleeping && _want)
        {
            _sleeping = false;
            Resume();
        }
    }

    void Resume()
    {
        if (_sub != null) return;
        _acc = 0;
        _skip = 0;
        _sub = FrameClock.Subscribe(Tick);
        HighFrameRate.SetAnimating(_view, true);
    }

    void Pause()
    {
        _sub?.Dispose();
        _sub = null;
        HighFrameRate.SetAnimating(_view, false);
    }

    void Tick(float dt)
    {
        if (!FrameClock.IsShown(_view))
        {
            // Saiu da tela: para de pedir quadros. O Invalidate deixa a view "suja"; quando ela voltar
            // a aparecer o Android a redesenha, o Draw chama OnDraw e o laço acorda.
            Pause();
            _sleeping = _want;
            _view.Invalidate();
            return;
        }
        _acc += dt;
        if (++_skip < _div) return;
        _skip = 0;
        float elapsed = _acc;
        _acc = 0;
        Pace(elapsed);
        _step(Math.Min(elapsed, 0.1f));
        _view.Invalidate();
    }

    /// <summary>Conta quadros atrasados e escolhe entre todo quadro e um sim, um não.</summary>
    void Pace(float elapsed)
    {
        float period = FrameClock.Period;
        _sinceChange += elapsed;
        _seen++;
        if (elapsed > (_div + 0.5f) * period) _late++;
        if (elapsed < _minElapsed) _minElapsed = elapsed;
        if (_seen < 60) return;

        float lateShare = _late / (float)_seen;
        // Se nenhum quadro veio no tempo certo, foi a tela que baixou a taxa (ex.: 60 Hz), não atraso nosso
        bool fullRateSeen = _minElapsed < (_div + 0.3f) * period;
        _seen = _late = 0;
        _minElapsed = float.MaxValue;
        if (_div == 2 && FrameClock.Hz <= 90)
        {
            _div = 1;                       // tela a 60 Hz: desenhar todo quadro
            _sinceChange = 0;
        }
        else if (_div == 1 && fullRateSeen && lateShare > 0.12f && FrameClock.Hz > 90)
        {
            _div = 2;                       // não está dando conta de 120: 60 estáveis
            _sinceChange = 0;
        }
        else if (_div == 2 && lateShare < 0.02f && _sinceChange > _retryAfter)
        {
            _div = 1;                       // tenta 120 de novo
            _sinceChange = 0;
            _retryAfter = Math.Min(_retryAfter * 2, 60);
        }
        else if (_div == 1 && _sinceChange > 20)
        {
            _retryAfter = 6;                // segurou 120 por 20 s: volta a tentar rápido da próxima vez
        }
    }
}
