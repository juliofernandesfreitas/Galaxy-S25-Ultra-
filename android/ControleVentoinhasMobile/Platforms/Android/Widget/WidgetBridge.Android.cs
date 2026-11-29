namespace ControleVentoinhasMobile.Services;

public static partial class WidgetBridge
{
    static partial void RefreshWidgets() =>
        ControleVentoinhasMobile.Widgets.PcWidgetProvider.Render(global::Android.App.Application.Context, null);
}
