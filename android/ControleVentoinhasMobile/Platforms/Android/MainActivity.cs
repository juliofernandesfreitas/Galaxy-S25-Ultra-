using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;

namespace ControleVentoinhasMobile;

[Activity(Theme = "@style/Maui.SplashTheme", MainLauncher = true, LaunchMode = LaunchMode.SingleTop, ConfigurationChanges = ConfigChanges.ScreenSize | ConfigChanges.Orientation | ConfigChanges.UiMode | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.Density)]
// QR code lido pela câmera do próprio Android abre o app direto no pareamento.
[IntentFilter(new[] { Intent.ActionView },
    Categories = new[] { Intent.CategoryDefault, Intent.CategoryBrowsable },
    DataScheme = "cventoinhas", DataHost = "pair")]
public class MainActivity : MauiAppCompatActivity
{
    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        HandleIntent(Intent);
    }

    protected override void OnNewIntent(Intent? intent)
    {
        base.OnNewIntent(intent);
        HandleIntent(intent);
    }

    static void HandleIntent(Intent? intent)
    {
        if (intent?.Action != Intent.ActionView || intent.DataString is not { } uri) return;
        Microsoft.Maui.ApplicationModel.MainThread.BeginInvokeOnMainThread(() => App.HandlePairLink(uri));
    }
}
