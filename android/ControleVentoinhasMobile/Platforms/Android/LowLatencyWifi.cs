using Android.Content;
using Android.Net.Wifi;

namespace ControleVentoinhasMobile;

/// <summary>
/// Wi‑Fi de baixa latência (Android 10+), o mesmo modo que os jogos usam: com o app na tela, o rádio não
/// cochila entre um pacote e outro, então as leituras do PC chegam sem atraso nem picos. O Android só aplica
/// com o app em primeiro plano e a tela ligada; ao sair, o modo é solto.
/// </summary>
static class LowLatencyWifi
{
    static WifiManager.WifiLock? _lock;

    public static void Acquire(Context ctx)
    {
        try
        {
            if (_lock == null)
            {
                if (ctx.ApplicationContext?.GetSystemService(Context.WifiService) is not WifiManager wm) return;
                var mode = OperatingSystem.IsAndroidVersionAtLeast(29) ? Android.Net.WifiMode.FullLowLatency : Android.Net.WifiMode.FullHighPerf;
                _lock = wm.CreateWifiLock(mode, "CentralDoPC:baixa-latencia");
                _lock!.SetReferenceCounted(false);
            }
            if (!_lock.IsHeld) _lock.Acquire();
        }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine("LowLatencyWifi: " + ex); }
    }

    public static void Release()
    {
        try { if (_lock?.IsHeld == true) _lock.Release(); }
        catch { }
    }
}
