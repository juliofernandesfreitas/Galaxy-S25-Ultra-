using Android.App;
using Android.Content;
using Android.Runtime;
using Android.Service.QuickSettings;

namespace ControleVentoinhasMobile.Background;

/// <summary>Botão na cortina do Android: abre o comando de voz da Central.</summary>
[Register("com.juliofreitas.controleventoinhas.VoiceTileService")]
public class VoiceTileService : TileService
{
    public override void OnStartListening()
    {
        base.OnStartListening();
        if (QsTile is { } t)
        {
            t.Label = "Comando de voz";
            if (OperatingSystem.IsAndroidVersionAtLeast(29)) t.Subtitle = "Central do PC";
            t.State = TileState.Inactive;
            t.UpdateTile();
        }
    }

    public override void OnClick()
    {
        base.OnClick();
        var i = new Intent(this, typeof(VoiceActivity)).AddFlags(ActivityFlags.NewTask);
        if (OperatingSystem.IsAndroidVersionAtLeast(34))
            StartActivityAndCollapse(PendingIntent.GetActivity(this, 0, i, PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent)!);
        else
#pragma warning disable CA1422
            StartActivityAndCollapse(i);
#pragma warning restore CA1422
    }
}
