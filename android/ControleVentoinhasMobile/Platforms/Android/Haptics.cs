using System.Runtime.CompilerServices;
using Microsoft.Maui.Handlers;
using AView = Android.Views.View;
using FC = Android.Views.FeedbackConstants;

namespace ControleVentoinhasMobile;

/// <summary>
/// Toques curtos e secos do motor de vibração do S25 Ultra nos botões e chaves, iguais aos da One UI
/// (usa as vibrações do próprio sistema, então respeita "Vibração ao tocar" das configurações).
/// </summary>
static class Haptics
{
    static readonly ConditionalWeakTable<object, object> _wired = new();

    public static void Install()
    {
        ButtonHandler.Mapper.AppendToMapping("Haptics", (h, v) =>
        {
            if (v is not Button b || _wired.TryGetValue(b, out _)) return;
            _wired.Add(b, b);
            b.Pressed += (_, _) => Tap(b, FC.VirtualKey);
        });
        SwitchHandler.Mapper.AppendToMapping("Haptics", (h, v) =>
        {
            if (v is not Switch s || _wired.TryGetValue(s, out _)) return;
            _wired.Add(s, s);
            // Android 14+: vibração própria de ligar/desligar; antes, um "tique" de relógio
            s.Toggled += (_, e) => Tap(s, OperatingSystem.IsAndroidVersionAtLeast(34) ? (FC)(e.Value ? 21 : 22) : FC.ClockTick);
        });
    }

    static void Tap(VisualElement v, FC kind)
    {
        try
        {
            if (v.Handler?.PlatformView is AView pv && pv.IsAttachedToWindow) pv.PerformHapticFeedback(kind);
        }
        catch { }
    }
}
