using AndroidX.Core.View;

namespace ControleVentoinhasMobile;

/// <summary>Esconde/mostra as barras do Android (tela cheia de verdade na horizontal). Arrastar da borda mostra de novo.</summary>
static class SystemBars
{
    public static void Show(bool show)
    {
        try
        {
            if (Platform.CurrentActivity?.Window is not { } w) return;
            var c = WindowCompat.GetInsetsController(w, w.DecorView);
            if (show) c.Show(WindowInsetsCompat.Type.SystemBars());
            else
            {
                c.SystemBarsBehavior = WindowInsetsControllerCompat.BehaviorShowTransientBarsBySwipe;
                c.Hide(WindowInsetsCompat.Type.SystemBars());
            }
        }
        catch { }
    }
}
