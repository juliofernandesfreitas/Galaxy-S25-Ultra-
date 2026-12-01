namespace ControleVentoinhasMobile.Services;

public static partial class WidgetBridge
{
    static partial void RefreshWidgets()
    {
        var ctx = global::Android.App.Application.Context;
        ControleVentoinhasMobile.Widgets.PcWidgetProvider.Render(ctx, null);
        // Botão da cortina: no máximo a cada 15 s (o Android só redesenha com a cortina aberta)
        if ((DateTime.UtcNow - _lastTile).TotalSeconds >= 15)
        {
            _lastTile = DateTime.UtcNow;
            ControleVentoinhasMobile.Background.ProfileTileService.Refresh(ctx);
        }
        // A contagem do desligamento só redesenha quando o plano muda (o relógio anda sozinho)
        string key = ShutdownKey();
        if (key != _lastShutdown)
        {
            _lastShutdown = key;
            ControleVentoinhasMobile.Widgets.ShutdownWidgetProvider.Render(ctx);
        }
    }

    static string? _lastShutdown;
    static DateTime _lastTile;

    /// <summary>Muda quando o tipo, a hora ou o texto mudam, ou quando a contagem do PC se afasta da do celular.</summary>
    static string ShutdownKey()
    {
        var (s, when) = Load();
        if (s?.Shutdown is not { } sd) return s == null ? "-" : "none";
        long end = sd.SecondsLeft is int left ? (long)((when.AddSeconds(left) - DateTime.UnixEpoch).TotalSeconds / 5) : 0;
        return $"{sd.Kind}|{sd.At}|{sd.Text}|{end}";
    }
}
