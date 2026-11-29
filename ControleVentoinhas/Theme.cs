namespace ControleVentoinhas;

public static class Theme
{
    public static bool Dark { get; set; }

    public static Color Back => Dark ? Color.FromArgb(28, 28, 30) : Color.FromArgb(243, 244, 247);
    public static Color Surface => Dark ? Color.FromArgb(36, 37, 40) : Color.White;
    public static Color Bar => Dark ? Color.FromArgb(22, 22, 24) : Color.FromArgb(232, 235, 240);
    public static Color Border => Dark ? Color.FromArgb(62, 64, 70) : Color.FromArgb(218, 222, 228);
    public static Color Text => Dark ? Color.FromArgb(235, 235, 238) : Color.FromArgb(30, 32, 36);
    public static Color SubText => Dark ? Color.FromArgb(160, 163, 170) : Color.FromArgb(105, 110, 120);
    public static Color Grid => Dark ? Color.FromArgb(52, 54, 60) : Color.FromArgb(232, 234, 238);
    public static Color Accent => Dark ? Color.FromArgb(80, 160, 255) : Color.FromArgb(0, 110, 210);
    public static Color Warn => Color.FromArgb(235, 140, 20);
    public static Color Danger => Dark ? Color.FromArgb(255, 90, 90) : Color.FromArgb(200, 40, 40);
    public static Color Good => Dark ? Color.FromArgb(80, 200, 120) : Color.FromArgb(30, 140, 70);

    /// <summary>Cores das séries dos gráficos.</summary>
    public static readonly Color[] Series =
    {
        Color.FromArgb(66, 145, 255), Color.FromArgb(255, 120, 60), Color.FromArgb(60, 190, 110),
        Color.FromArgb(200, 90, 230), Color.FromArgb(240, 190, 40), Color.FromArgb(40, 200, 210),
        Color.FromArgb(240, 80, 140), Color.FromArgb(150, 150, 160), Color.FromArgb(120, 200, 60),
    };

    public static Color Heat(float? t) => t switch
    {
        null => SubText,
        < 60 => Good,
        < 75 => Warn,
        _ => Danger
    };

    public static Button FlatButton(string text)
    {
        var b = new Button
        {
            Text = text, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, FlatStyle = FlatStyle.Flat,
            BackColor = Surface, ForeColor = Text, Cursor = Cursors.Hand,
            Padding = new Padding(6, 1, 6, 1), Margin = new Padding(3)
        };
        b.FlatAppearance.BorderColor = Border;
        return b;
    }
}
