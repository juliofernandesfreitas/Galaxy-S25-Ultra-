using Android.Content;
using Android.Content.PM;

namespace ControleVentoinhasMobile.Pages;

public static partial class VoiceShortcuts
{
    static partial void Start(string? text)
    {
        var ctx = Android.App.Application.Context;
        var i = new Intent(ctx, typeof(VoiceActivity)).AddFlags(ActivityFlags.NewTask);
        if (text != null) i.PutExtra(VoiceActivity.ExtraText, text);
        ctx.StartActivity(i);
    }

    static partial void SetGameIcon(bool on)
    {
        var ctx = Android.App.Application.Context;
        try
        {
            ctx.PackageManager!.SetComponentEnabledSetting(new ComponentName(ctx.PackageName!, "com.juliofreitas.controleventoinhas.ModoJogo"),
                on ? ComponentEnabledState.Enabled : ComponentEnabledState.Disabled, ComponentEnableOption.DontKillApp);
        }
        catch { }
    }
}
