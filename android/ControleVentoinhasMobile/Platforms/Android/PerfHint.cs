using Android.Content;
using Android.OS;

namespace ControleVentoinhasMobile;

/// <summary>
/// "Dica de desempenho" do Android 12+ (PerformanceHintManager): a cada quadro animado o app conta ao sistema
/// quanto tempo levou e qual é a meta (8,3 ms a 120 Hz). Com isso o agendador do Snapdragon põe a linha da
/// tela nos núcleos rápidos e sobe o relógio ANTES de faltar tempo, em vez de reagir depois do tranco.
/// Parado (sem animação), não informa nada e o sistema volta a economizar.
/// </summary>
static class PerfHint
{
    static PerformanceHintManager.Session? _session;
    static long _target;
    static bool _failed;

    /// <summary>Chamar na linha da tela (cria a sessão para ela).</summary>
    public static void Report(long workNanos, long targetNanos)
    {
        if (_failed || !OperatingSystem.IsAndroidVersionAtLeast(31) || workNanos <= 0) return;
        try
        {
            if (_session == null)
            {
                var ctx = Android.App.Application.Context;
                if (ctx.GetSystemService(Context.PerformanceHintService) is not PerformanceHintManager pm) { _failed = true; return; }
                _session = pm.CreateHintSession(new[] { Android.OS.Process.MyTid() }, targetNanos);
                if (_session == null) { _failed = true; return; }
                _target = targetNanos;
            }
            else if (Math.Abs(targetNanos - _target) > 200_000)
            {
                _session.UpdateTargetWorkDuration(targetNanos);
                _target = targetNanos;
            }
            _session.ReportActualWorkDuration(workNanos);
        }
        catch (Exception ex)
        {
            _failed = true;
            System.Diagnostics.Debug.WriteLine("PerfHint: " + ex);
        }
    }
}
