namespace ControleVentoinhasMobile.Services;

public static partial class BackgroundMonitor
{
    static partial void Apply(bool on)
    {
        var ctx = Android.App.Application.Context;
        try
        {
            if (on) Background.AlertService.Start(ctx);
            else Background.AlertService.Stop(ctx);
        }
        catch { } // o Android pode recusar iniciar em segundo plano; tenta de novo quando o app abrir
    }
}
