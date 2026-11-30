namespace ControleVentoinhasMobile.Services;

public static partial class AlertMonitor
{
    static partial void Post(AlertItem a, string kind)
        => Background.Notifications.Alert(Android.App.Application.Context, a.Title, a.Detail, a.Level, kind);
}
