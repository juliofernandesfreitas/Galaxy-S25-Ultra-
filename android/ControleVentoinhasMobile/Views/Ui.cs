using Microsoft.Maui.Controls.Shapes;

namespace ControleVentoinhasMobile.Views;

/// <summary>Cores e peças visuais (mesma paleta escura do app do PC).</summary>
public static class Ui
{
    public static readonly Color Back = Color.FromArgb("#1C1C1E");
    public static readonly Color Surface = Color.FromArgb("#242528");
    public static readonly Color Surface2 = Color.FromArgb("#2D2E32");
    public static readonly Color Border = Color.FromArgb("#3E4046");
    public static readonly Color Text = Color.FromArgb("#EBEBEE");
    public static readonly Color SubText = Color.FromArgb("#A0A3AA");
    public static readonly Color Accent = Color.FromArgb("#50A0FF");
    public static readonly Color OnAccent = Color.FromArgb("#08121F");
    public static readonly Color Warn = Color.FromArgb("#EB8C14");
    public static readonly Color Danger = Color.FromArgb("#FF5A5A");
    public static readonly Color Good = Color.FromArgb("#50C878");

    public static Color Heat(float? t) => t switch
    {
        null => SubText,
        < 60 => Good,
        < 75 => Warn,
        _ => Danger
    };

    public static string Temp(float? t) => t is { } v ? $"{v:0}" : "--";

    public static Border Card(View content, double padding = 14) => new()
    {
        BackgroundColor = Surface,
        Stroke = Border,
        StrokeThickness = 1,
        StrokeShape = new RoundRectangle { CornerRadius = 16 },
        Padding = padding,
        Content = content
    };

    public static Label Section(string text) => new()
    {
        Text = text.ToUpperInvariant(),
        TextColor = SubText,
        FontFamily = "OpenSansSemibold",
        FontSize = 13,
        CharacterSpacing = 0.6,
        Margin = new Thickness(0, 14, 0, 6)
    };

    public static Label Sub(string text = "", double size = 13) => new() { Text = text, TextColor = SubText, FontSize = size };

    public static Label Bold(string text = "", double size = 15) => new() { Text = text, FontFamily = "OpenSansSemibold", FontSize = size };

    public static Button Chip(string text, bool on) => new()
    {
        Text = text,
        FontSize = 14,
        CornerRadius = 18,
        Padding = new Thickness(14, 6),
        MinimumHeightRequest = 38,
        Margin = new Thickness(0, 0, 8, 8),
        BackgroundColor = on ? Accent : Surface,
        TextColor = on ? OnAccent : Text,
        BorderColor = on ? Accent : Border,
        BorderWidth = 1,
        FontFamily = on ? "OpenSansSemibold" : "OpenSansRegular",
    };

    public static Button Outline(string text) => new()
    {
        Text = text,
        BackgroundColor = Surface,
        TextColor = Text,
        BorderColor = Border,
        BorderWidth = 1,
        CornerRadius = 14,
        MinimumHeightRequest = 48,
    };

    public static void StyleChip(Button b, bool on)
    {
        b.BackgroundColor = on ? Accent : Surface;
        b.TextColor = on ? OnAccent : Text;
        b.BorderColor = on ? Accent : Border;
        b.FontFamily = on ? "OpenSansSemibold" : "OpenSansRegular";
    }

    public static Border Banner(string text) => new()
    {
        BackgroundColor = Danger,
        StrokeThickness = 0,
        StrokeShape = new RoundRectangle { CornerRadius = 12 },
        Padding = new Thickness(14, 10),
        Margin = new Thickness(0, 4, 0, 8),
        Content = new Label { Text = text, TextColor = Colors.White, FontFamily = "OpenSansSemibold", FontSize = 13 }
    };

    public static Page? CurrentPage =>
        Application.Current?.Windows.FirstOrDefault()?.Page is { } p
            ? (p as Shell)?.CurrentPage ?? (p as NavigationPage)?.CurrentPage ?? p
            : null;

    public static Task Toast(string message) =>
        CurrentPage?.DisplayAlertAsync("Controle de Ventoinhas", message, "OK") ?? Task.CompletedTask;
}
