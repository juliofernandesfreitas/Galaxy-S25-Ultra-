using Android.App;
using Android.Hardware.Display;
using Android.OS;
using Android.Views;
using ControleVentoinhasMobile.Views;
using AView = Android.Views.View;

namespace ControleVentoinhasMobile;

/// <summary>
/// Pede ao Android a taxa de atualização mais alta da tela (120 Hz no Galaxy S25 Ultra) para o app, na
/// resolução que já está em uso. Sem esse pedido a One UI pode segurar animações que não vêm do dedo em
/// 60 Hz. Com a tela parada o próprio Android continua baixando a taxa para economizar bateria.
/// </summary>
static class HighFrameRate
{
    static Listener? _listener;

    /// <summary>Escolhe o modo de tela com mais Hz (mesma resolução) e pede para a janela do app.</summary>
    public static void Apply(Activity activity)
    {
        try
        {
            var window = activity.Window;
            var display = OperatingSystem.IsAndroidVersionAtLeast(30) ? activity.Display : window?.WindowManager?.DefaultDisplay;
            if (window == null || display == null) return;
            var current = display.GetMode();
            if (current == null) return;
            Display.Mode? best = null;
            foreach (var m in display.GetSupportedModes() ?? Array.Empty<Display.Mode>())
            {
                if (m.PhysicalWidth != current.PhysicalWidth || m.PhysicalHeight != current.PhysicalHeight) continue;
                if (best == null || m.RefreshRate > best.RefreshRate + 0.5f) best = m;
            }
            if (best == null) return;
            FrameClock.HintRefreshRate(best.RefreshRate);
            var lp = window.Attributes;
            if (lp == null || (lp.PreferredDisplayModeId == best.ModeId && Math.Abs(lp.PreferredRefreshRate - best.RefreshRate) < 0.5f)) return;
            lp.PreferredDisplayModeId = best.ModeId;
            lp.PreferredRefreshRate = best.RefreshRate;
            window.Attributes = lp;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine("HighFrameRate: " + ex);
        }
    }

    /// <summary>Se a tela mudar (ex.: troca de resolução nas configurações), pede de novo.</summary>
    public static void Watch(Activity activity)
    {
        try
        {
            if (_listener != null || activity.GetSystemService(Android.Content.Context.DisplayService) is not DisplayManager dm) return;
            _listener = new Listener(activity);
            dm.RegisterDisplayListener(_listener, new Handler(Looper.MainLooper!));
        }
        catch { }
    }

    public static void Unwatch(Activity activity)
    {
        try
        {
            if (_listener == null) return;
            if (activity.GetSystemService(Android.Content.Context.DisplayService) is DisplayManager dm) dm.UnregisterDisplayListener(_listener);
            _listener = null;
        }
        catch { }
    }

    /// <summary>
    /// Android 15 ou mais novo: a view que está animando "vota" por taxa alta. Sem o voto, o sistema pode
    /// achar que a animação é pequena e baixar para 60 Hz.
    /// </summary>
    public static void SetAnimating(VisualElement v, bool on)
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(35) || v.Handler?.PlatformView is not AView pv) return;
        try { pv.RequestedFrameRate = on ? AView.RequestedFrameRateCategoryHigh : float.NaN; }
        catch { }
    }

    sealed class Listener(Activity activity) : Java.Lang.Object, DisplayManager.IDisplayListener
    {
        public void OnDisplayAdded(int displayId) { }
        public void OnDisplayRemoved(int displayId) { }
        public void OnDisplayChanged(int displayId) => Apply(activity);
    }
}
