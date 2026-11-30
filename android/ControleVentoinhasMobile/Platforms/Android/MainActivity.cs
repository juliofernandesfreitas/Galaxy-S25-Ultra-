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
// Atalhos dos perfis (ícone do app, tela inicial, Modos e Rotinas): cventoinhas://perfil?nome=X
[IntentFilter(new[] { Intent.ActionView },
    Categories = new[] { Intent.CategoryDefault },
    DataScheme = "cventoinhas", DataHost = "perfil")]
public class MainActivity : MauiAppCompatActivity
{
    /// <summary>
    /// Ignora a "fonte grande" do sistema: o painel tem medidas fixas e, com a fonte ampliada,
    /// os títulos quebravam e os números eram cortados.
    /// </summary>
    protected override void AttachBaseContext(Context? @base)
    {
        if (@base?.Resources?.Configuration is { } cfg && cfg.FontScale > 1f)
        {
            var fixedCfg = new Android.Content.Res.Configuration(cfg) { FontScale = 1f };
            @base = @base.CreateConfigurationContext(fixedCfg);
        }
        base.AttachBaseContext(@base);
    }

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        // Tela de 120 Hz: pede o modo com mais Hz para o app (animações no ritmo da tela, ver FrameClock)
        HighFrameRate.Apply(this);
        HighFrameRate.Watch(this);
        // Cores vivas: a janela usa a faixa de cor ampla (P3) da tela
        ControleVentoinhasMobile.Views.VividColors.ApplyWindow(this);
        HandleIntent(Intent);
    }

    protected override void OnResume()
    {
        base.OnResume();
        HighFrameRate.Apply(this);
        LowLatencyWifi.Acquire(this);
    }

    protected override void OnPause()
    {
        LowLatencyWifi.Release();
        base.OnPause();
    }

    protected override void OnDestroy()
    {
        HighFrameRate.Unwatch(this);
        base.OnDestroy();
    }

    protected override void OnNewIntent(Intent? intent)
    {
        base.OnNewIntent(intent);
        HandleIntent(intent);
    }

    static void HandleIntent(Intent? intent)
    {
        if (intent?.Action != Intent.ActionView || intent.DataString is not { } uri) return;
        if (intent.Data?.Host == "perfil")
        {
            var name = intent.Data.GetQueryParameter("nome");
            if (!string.IsNullOrEmpty(name))
                Microsoft.Maui.ApplicationModel.MainThread.BeginInvokeOnMainThread(() => _ = Services.ProfileShortcuts.HandleAsync(name));
            return;
        }
        Microsoft.Maui.ApplicationModel.MainThread.BeginInvokeOnMainThread(() => App.HandlePairLink(uri));
    }
}
