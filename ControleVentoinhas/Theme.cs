namespace ControleVentoinhas;

public static class Theme
{
    public static bool Dark { get; set; }

    public static Color Back => Dark ? Color.FromArgb(17, 19, 24) : Color.FromArgb(244, 246, 250);
    public static Color Sidebar => Dark ? Color.FromArgb(12, 14, 18) : Color.White;
    public static Color Surface => Dark ? Color.FromArgb(26, 29, 36) : Color.White;
    /// <summary>Fundo de campos e botões dentro dos cartões.</summary>
    public static Color Surface2 => Dark ? Color.FromArgb(34, 38, 48) : Color.FromArgb(240, 242, 247);
    public static Color Hover => Dark ? Color.FromArgb(44, 49, 61) : Color.FromArgb(229, 233, 241);
    public static Color Bar => Sidebar;
    public static Color Border => Dark ? Color.FromArgb(44, 49, 60) : Color.FromArgb(227, 231, 239);
    public static Color Text => Dark ? Color.FromArgb(232, 234, 240) : Color.FromArgb(23, 26, 33);
    public static Color SubText => Dark ? Color.FromArgb(139, 147, 165) : Color.FromArgb(102, 112, 133);
    public static Color Grid => Dark ? Color.FromArgb(38, 42, 52) : Color.FromArgb(234, 237, 243);
    public static Color Accent => Dark ? Color.FromArgb(79, 140, 255) : Color.FromArgb(47, 107, 255);
    /// <summary>Segunda cor do degradê de destaque.</summary>
    public static Color Accent2 => Dark ? Color.FromArgb(124, 92, 255) : Color.FromArgb(111, 76, 255);
    public static Color Warn => Color.FromArgb(245, 165, 36);
    public static Color Danger => Dark ? Color.FromArgb(240, 79, 94) : Color.FromArgb(220, 50, 70);
    public static Color Good => Dark ? Color.FromArgb(62, 207, 142) : Color.FromArgb(22, 163, 100);

    // Windows 11 tem a "Segoe UI Variable", mais moderna; no Windows 10 fica a Segoe UI de sempre.
    static bool HasFont(string name)
    {
        try { using var f = new FontFamily(name); return true; } catch { return false; }
    }
    public static readonly string FontName = HasFont("Segoe UI Variable Text") ? "Segoe UI Variable Text" : "Segoe UI";
    public static readonly string FontSemibold = HasFont("Segoe UI Variable Text Semibold") ? "Segoe UI Variable Text Semibold" : "Segoe UI Semibold";

    /// <summary>Cores das séries dos gráficos.</summary>
    public static readonly Color[] Series =
    {
        Color.FromArgb(79, 140, 255), Color.FromArgb(255, 128, 64), Color.FromArgb(62, 207, 142),
        Color.FromArgb(176, 108, 255), Color.FromArgb(245, 190, 40), Color.FromArgb(40, 200, 215),
        Color.FromArgb(240, 80, 140), Color.FromArgb(150, 150, 165), Color.FromArgb(130, 210, 60),
    };

    public static Color Heat(float? t) => t switch
    {
        null => SubText,
        < 60 => Good,
        < 75 => Warn,
        _ => Danger
    };

    /// <summary>Mistura duas cores (0 = a, 1 = b).</summary>
    public static Color Mix(Color a, Color b, float t) => Color.FromArgb(
        (int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));

    public static Color Alpha(Color c, int alpha) => Color.FromArgb(alpha, c);

    /// <summary>Botão padrão do programa (arredondado, com hover).</summary>
    public static NiceButton FlatButton(string text) => new(text);
}
