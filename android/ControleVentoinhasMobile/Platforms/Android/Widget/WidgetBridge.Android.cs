namespace ControleVentoinhasMobile.Services;

public static partial class WidgetBridge
{
    static partial void RefreshWidgets()
    {
        var ctx = global::Android.App.Application.Context;
        ControleVentoinhasMobile.Widgets.PcWidgetProvider.Render(ctx, null);
        // A contagem do desligamento só redesenha quando o plano muda (o relógio anda sozinho)
        string key = ShutdownKey();
        if (key != _lastShutdown)
        {
            _lastShutdown = key;
            ControleVentoinhasMobile.Widgets.ShutdownWidgetProvider.Render(ctx);
        }
    }

    static string? _lastShutdown;

    /// <summary>Muda quando o tipo, a hora ou o texto mudam, ou quando a contagem do PC se afasta da do celular.</summary>
    static string ShutdownKey()
    {
        var (s, when) = Load();
        if (s?.Shutdown is not { } sd) return s == null ? "-" : "none";
        long end = sd.SecondsLeft is int left ? (long)((when.AddSeconds(left) - DateTime.UnixEpoch).TotalSeconds / 5) : 0;
        return $"{sd.Kind}|{sd.At}|{sd.Text}|{end}";
    }
}
