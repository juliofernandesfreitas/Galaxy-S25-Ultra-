using System.Runtime.CompilerServices;

namespace ControleVentoinhasMobile.Views;

/// <summary>Curvas de animação (t de 0 a 1).</summary>
public static class Ease
{
    public static float OutCubic(float t) { t = 1 - t; return 1 - t * t * t; }
    public static float InCubic(float t) => t * t * t;
    public static float InOutCubic(float t) => t < 0.5f ? 4 * t * t * t : 1 - MathF.Pow(-2 * t + 2, 3) / 2;
}

/// <summary>Animações curtas no ritmo da tela (<see cref="FrameClock"/>), no lugar das do MAUI.</summary>
public static class Motion
{
    /// <summary>
    /// Anima por <paramref name="seconds"/>: chama <paramref name="apply"/> a cada quadro com o progresso já
    /// passado pela curva. Para no meio se <paramref name="alive"/> passar a dar falso (outra animação começou).
    /// </summary>
    public static Task Run(float seconds, Func<float, float> ease, Action<float> apply, Func<bool>? alive = null)
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        float t = 0;
        IDisposable? sub = null;
        sub = FrameClock.Subscribe(dt =>
        {
            if (alive != null && !alive())
            {
                sub?.Dispose();
                tcs.TrySetResult();
                return;
            }
            t += dt;
            float k = seconds <= 0 ? 1 : Math.Min(1, t / seconds);
            apply(ease(k));
            if (k >= 1)
            {
                sub?.Dispose();
                tcs.TrySetResult();
            }
        });
        return tcs.Task;
    }
}

/// <summary>
/// Número que segue o alvo com suavidade (mola sem balanço, como o SmoothDamp dos jogos), no ritmo da tela.
/// Mudou o alvo no meio do caminho? Continua de onde está, sem tranco. Para de pedir quadros quando chega.
/// </summary>
public sealed class SmoothValue
{
    readonly Action<float> _apply;
    readonly float _smooth, _eps;
    readonly VisualElement? _owner;
    float _value = float.NaN, _target, _vel;
    IDisposable? _sub;

    /// <param name="apply">Recebe o valor de cada quadro (redesenhar, mudar a barra...).</param>
    /// <param name="smoothTime">Quanto tempo leva para chegar perto (s). 0,16 s ≈ chega em meio segundo.</param>
    /// <param name="epsilon">Diferença que já conta como "chegou".</param>
    /// <param name="owner">View que se mexe: enquanto anda, ela pede taxa alta à tela (Android 15+), senão o
    /// sistema pode achar que uma barra pequena se mexendo não precisa de 120 Hz.</param>
    public SmoothValue(Action<float> apply, float smoothTime = 0.16f, float epsilon = 0.0005f, VisualElement? owner = null)
    {
        _apply = apply;
        _smooth = Math.Max(0.01f, smoothTime);
        _eps = epsilon;
        _owner = owner;
    }

    public float Value => float.IsNaN(_value) ? _target : _value;
    public float Target => _target;

    /// <summary>Novo alvo. Na primeira vez vai direto (a tela não abre com tudo subindo do zero).</summary>
    public void Set(float target)
    {
        if (float.IsNaN(target)) return;
        if (float.IsNaN(_value)) { Jump(target); return; }
        if (target == _target && _sub == null) return;
        _target = target;
        if (_sub == null)
        {
            _sub = FrameClock.Subscribe(Tick);
            Vote(true);
        }
    }

    /// <summary>Vai direto para o valor, sem animar.</summary>
    public void Jump(float target)
    {
        Stop();
        _value = _target = target;
        _vel = 0;
        _apply(target);
    }

    void Tick(float dt)
    {
        float omega = 2f / _smooth, x = omega * dt;
        float exp = 1f / (1f + x + 0.48f * x * x + 0.235f * x * x * x);
        float change = _value - _target;
        float temp = (_vel + omega * change) * dt;
        _vel = (_vel - omega * temp) * exp;
        _value = _target + (change + temp) * exp;
        if (Math.Abs(_value - _target) < _eps && Math.Abs(_vel) < _eps * 8)
        {
            _value = _target;
            _vel = 0;
            Stop();
        }
        _apply(_value);
    }

    void Stop()
    {
        if (_sub == null) return;
        _sub.Dispose();
        _sub = null;
        Vote(false);
    }

    void Vote(bool on)
    {
        if (_owner != null) HighFrameRate.SetAnimating(_owner, on);
    }
}

/// <summary>Barras de progresso que deslizam até o valor novo em vez de pular.</summary>
public static class SmoothBars
{
    static readonly ConditionalWeakTable<ProgressBar, SmoothValue> Values = new();

    /// <summary>Leva a barra até <paramref name="progress"/> (0 a 1) com suavidade.</summary>
    public static void SetSmooth(this ProgressBar bar, double progress)
    {
        var v = Values.GetValue(bar, b => new SmoothValue(p => b.Progress = p, 0.14f, 0.0008f, b));
        v.Set((float)Math.Clamp(progress, 0, 1));
    }
}
