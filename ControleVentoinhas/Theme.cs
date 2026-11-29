namespace ControleVentoinhas;

public static class Theme
{
    public static bool Dark { get; set; }

    public static Color Back => Dark ? Color.FromArgb(5, 8, 15) : Color.FromArgb(244, 246, 250);
    public static Color Sidebar => Dark ? Color.FromArgb(8, 12, 21) : Color.White;
    public static Color Surface => Dark ? Color.FromArgb(10, 15, 26) : Color.White;
    /// <summary>Fundo de campos e botões dentro dos cartões.</summary>
    public static Color Surface2 => Dark ? Color.FromArgb(7, 11, 20) : Color.FromArgb(240, 242, 247);
    public static Color Hover => Dark ? Color.FromArgb(19, 30, 46) : Color.FromArgb(229, 233, 241);
    public static Color Bar => Sidebar;
    public static Color Border => Dark ? Color.FromArgb(27, 41, 58) : Color.FromArgb(227, 231, 239);
    public static Color Text => Dark ? Color.FromArgb(241, 245, 249) : Color.FromArgb(23, 26, 33);
    public static Color SubText => Dark ? Color.FromArgb(148, 163, 184) : Color.FromArgb(102, 112, 133);
    public static Color Grid => Dark ? Color.FromArgb(22, 32, 46) : Color.FromArgb(234, 237, 243);
    public static Color Accent => Dark ? Color.FromArgb(56, 189, 248) : Color.FromArgb(2, 132, 199);
    /// <summary>Superfície um pouco mais clara (item selecionado, botões de destaque).</summary>
    public static Color Elevated => Dark ? Color.FromArgb(14, 22, 36) : Color.FromArgb(232, 238, 247);
    /// <summary>Segunda cor do degradê de destaque.</summary>
    public static Color Accent2 => Dark ? Color.FromArgb(59, 130, 246) : Color.FromArgb(37, 99, 235);
    public static Color Warn => Color.FromArgb(245, 158, 11);
    public static Color Danger => Dark ? Color.FromArgb(240, 79, 94) : Color.FromArgb(220, 50, 70);
    public static Color Good => Dark ? Color.FromArgb(16, 185, 129) : Color.FromArgb(22, 163, 100);

    // Windows 11 tem a "Segoe UI Variable", mais moderna; no Windows 10 fica a Segoe UI de sempre.
    static bool HasFont(string name)
    {
        try { using var f = new FontFamily(name); return true; } catch { return false; }
    }
    public static readonly string FontName = HasFont("Segoe UI Variable Text") ? "Segoe UI Variable Text" : "Segoe UI";
    /// <summary>Fonte de números (largura fixa, como num painel).</summary>
    public static readonly string FontMono = HasFont("Cascadia Mono") ? "Cascadia Mono" : "Consolas";
    public static readonly string FontSemibold = HasFont("Segoe UI Variable Text Semibold") ? "Segoe UI Variable Text Semibold" : "Segoe UI Semibold";
    /// <summary>Fonte dos títulos e números grandes no estilo painel (CyberHUD). A Bahnschrift vem no Windows 10/11.</summary>
    public static readonly string FontHud = HasFont("Bahnschrift") ? "Bahnschrift" : FontSemibold;

    /// <summary>Linhas do quadriculado do fundo e cor da borda "HUD" dos cartões.</summary>
    public static Color HudGrid => Dark ? Color.FromArgb(12, 20, 32) : Color.FromArgb(232, 237, 245);
    public static Color HudBorder => Dark ? Color.FromArgb(25, 52, 72) : Color.FromArgb(200, 214, 230);
    /// <summary>Cantoneiras claras nos cantos dos cartões.</summary>
    public static Color HudCorner => Dark ? Color.FromArgb(200, 225, 240) : Color.FromArgb(90, 120, 150);

    /// <summary>Cores das séries dos gráficos.</summary>
    public static readonly Color[] Series =
    {
        Color.FromArgb(56, 189, 248), Color.FromArgb(248, 90, 100), Color.FromArgb(16, 185, 129),
        Color.FromArgb(245, 158, 11), Color.FromArgb(251, 146, 60), Color.FromArgb(45, 212, 191),
        Color.FromArgb(96, 165, 250), Color.FromArgb(148, 163, 184), Color.FromArgb(132, 204, 22),
    };

    // ===== Paleta colorida (v3.0) =====
    static Color C(int r, int g, int b) => Color.FromArgb(r, g, b);
    public static Color Blue => Dark ? C(96, 165, 250) : C(37, 99, 235);
    public static Color Teal => Dark ? C(45, 212, 191) : C(13, 148, 136);
    public static Color Orange => Dark ? C(251, 146, 60) : C(234, 88, 12);
    public static Color Sky => Dark ? C(56, 189, 248) : C(2, 132, 199);
    public static Color Lime => Dark ? C(16, 185, 129) : C(5, 150, 105);
    public static Color Yellow => Dark ? C(245, 158, 11) : C(202, 138, 4);
    public static Color Red => Dark ? C(248, 90, 100) : C(220, 50, 70);
    public static Color Slate => Dark ? C(148, 163, 184) : C(100, 116, 139);

    /// <summary>Cor de cada tipo de componente.</summary>
    public static Color Cpu => Sky;
    public static Color Gpu => Lime;
    public static Color Board => Yellow;
    public static Color Drive => Blue;

    /// <summary>Cor de cada modo da ventoinha.</summary>
    public static Color ModeAuto => Teal;
    public static Color ModeManual => Orange;
    public static Color ModeCurve => Blue;

    /// <summary>Cor própria de cada ventoinha (pela posição).</summary>
    public static Color FanColor(int i) => (i % 6) switch { 0 => Lime, 1 => Sky, 2 => Orange, 3 => Yellow, 4 => Blue, _ => Teal };

    /// <summary>Degradê verde → amarelo → laranja → vermelho (0 a 1).</summary>
    public static Color Ramp(float t)
    {
        t = Math.Clamp(t, 0, 1);
        Color g = Good, y = Yellow, o = Orange, r = Red;
        return t < .4f ? Mix(g, y, t / .4f) : t < .7f ? Mix(y, o, (t - .4f) / .3f) : Mix(o, r, (t - .7f) / .3f);
    }
    /// <summary>Cor contínua pela temperatura (35 °C verde, 85 °C vermelho).</summary>
    public static Color HeatSmooth(float? t) => t is float v ? Ramp((v - 35) / 50f) : SubText;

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
