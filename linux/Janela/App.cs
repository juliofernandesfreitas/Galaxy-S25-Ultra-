using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;

namespace CentralDoPC.Janela;

/// <summary>Aplicativo: tema Fluent escuro com as cores do CyberHUD (sem rosa nem roxo).</summary>
public sealed class App : Application
{
    /// <summary>Modo das fotos de prévia: a janela é criada por <see cref="Program"/>.</summary>
    public static bool Prints { get; set; }

    public override void Initialize()
    {
        Name = "Central do PC";
        RequestedThemeVariant = Hud.Dark ? ThemeVariant.Dark : ThemeVariant.Light;
        var fluent = new FluentTheme();
        var pal = new ColorPaletteResources
        {
            Accent = Hud.Accent, RegionColor = Hud.Back, ErrorText = Hud.Danger,
            AltHigh = Hud.Back, AltLow = Hud.Surface, AltMedium = Hud.Surface, AltMediumHigh = Hud.Surface2, AltMediumLow = Hud.Surface,
            BaseHigh = Hud.Text, BaseLow = Hud.Border, BaseMedium = Hud.SubText, BaseMediumHigh = Hud.Mix(Hud.SubText, Hud.Text, .5), BaseMediumLow = Hud.Mix(Hud.Border, Hud.SubText, .5),
            ChromeAltLow = Hud.Mix(Hud.SubText, Hud.Text, .5), ChromeBlackHigh = Colors.Black, ChromeBlackLow = Hud.Mix(Hud.Border, Hud.SubText, .4),
            ChromeBlackMedium = Hud.Back, ChromeBlackMediumLow = Hud.Surface2, ChromeDisabledHigh = Hud.Border, ChromeDisabledLow = Hud.SubText,
            ChromeGray = Hud.SubText, ChromeHigh = Hud.SubText, ChromeLow = Hud.Surface2, ChromeMedium = Hud.Surface, ChromeMediumLow = Hud.Surface2,
            ChromeWhite = Hud.Text, ListLow = Hud.Hover, ListMedium = Hud.Elevated,
        };
        fluent.Palettes[Hud.Dark ? ThemeVariant.Dark : ThemeVariant.Light] = pal;
        Styles.Add(fluent);
        Recursos();
        Styles.Add(Estilos());
    }

    /// <summary>Cores dos controles prontos (caixas de texto, listas, botões, dicas).</summary>
    void Recursos()
    {
        var r = Resources;
        void S(string key, Color c) => r[key] = Hud.B(c);
        // Botões
        S("ButtonBackground", Hud.Surface2); S("ButtonBackgroundPointerOver", Hud.Hover); S("ButtonBackgroundPressed", Hud.Elevated); S("ButtonBackgroundDisabled", Hud.Surface2);
        S("ButtonBorderBrush", Hud.HudBorder); S("ButtonBorderBrushPointerOver", Hud.Accent); S("ButtonBorderBrushPressed", Hud.Accent); S("ButtonBorderBrushDisabled", Hud.Border);
        S("ButtonForeground", Hud.Text); S("ButtonForegroundPointerOver", Hud.Text); S("ButtonForegroundPressed", Hud.Text); S("ButtonForegroundDisabled", Hud.SubText);
        // Texto
        S("TextControlBackground", Hud.Surface2); S("TextControlBackgroundPointerOver", Hud.Hover); S("TextControlBackgroundFocused", Hud.Surface2); S("TextControlBackgroundDisabled", Hud.Surface);
        S("TextControlBorderBrush", Hud.HudBorder); S("TextControlBorderBrushPointerOver", Hud.Mix(Hud.HudBorder, Hud.Accent, .5)); S("TextControlBorderBrushFocused", Hud.Accent);
        S("TextControlForeground", Hud.Text); S("TextControlForegroundPointerOver", Hud.Text); S("TextControlForegroundFocused", Hud.Text);
        S("TextControlPlaceholderForeground", Hud.SubText); S("TextControlPlaceholderForegroundPointerOver", Hud.SubText); S("TextControlPlaceholderForegroundFocused", Hud.SubText);
        S("TextControlSelectionHighlightColor", Hud.Alpha(Hud.Accent, .45));
        // Listas
        S("ComboBoxBackground", Hud.Surface2); S("ComboBoxBackgroundPointerOver", Hud.Hover); S("ComboBoxBackgroundPressed", Hud.Elevated);
        S("ComboBoxBorderBrush", Hud.HudBorder); S("ComboBoxBorderBrushPointerOver", Hud.Accent); S("ComboBoxBorderBrushPressed", Hud.Accent);
        S("ComboBoxForeground", Hud.Text); S("ComboBoxDropDownBackground", Hud.Surface); S("ComboBoxDropDownBorderBrush", Hud.HudBorder);
        S("ComboBoxItemBackgroundPointerOver", Hud.Hover); S("ComboBoxItemBackgroundSelected", Hud.Alpha(Hud.Accent, .22)); S("ComboBoxItemBackgroundSelectedPointerOver", Hud.Alpha(Hud.Accent, .3));
        S("ComboBoxItemForegroundSelected", Hud.Text);
        // Menus e dicas
        S("MenuFlyoutPresenterBackground", Hud.Surface); S("MenuFlyoutPresenterBorderBrush", Hud.HudBorder);
        S("MenuFlyoutItemBackgroundPointerOver", Hud.Hover); S("MenuFlyoutItemForeground", Hud.Text); S("MenuFlyoutItemForegroundPointerOver", Hud.Text);
        S("ToolTipBackground", Hud.Elevated); S("ToolTipBorderBrush", Hud.HudBorder); S("ToolTipForeground", Hud.Text);
        // Caixas de marcar e controles deslizantes
        S("CheckBoxCheckBackgroundFillChecked", Hud.Accent); S("CheckBoxCheckBackgroundFillCheckedPointerOver", Hud.Mix(Hud.Accent, Colors.White, .15));
        S("CheckBoxCheckBackgroundStrokeChecked", Hud.Accent); S("CheckBoxCheckBackgroundStrokeUnchecked", Hud.SubText); S("CheckBoxCheckGlyphForegroundChecked", Hud.Back);
        S("CheckBoxForegroundUnchecked", Hud.Text); S("CheckBoxForegroundChecked", Hud.Text);
        S("SliderTrackValueFill", Hud.Accent); S("SliderTrackValueFillPointerOver", Hud.Accent); S("SliderTrackFill", Hud.Border); S("SliderThumbBackground", Hud.Accent);
        S("SliderThumbBackgroundPointerOver", Hud.Mix(Hud.Accent, Colors.White, .2));
        S("ScrollBarThumbFill", Hud.Alpha(Hud.SubText, .5));
        r["ControlCornerRadius"] = new CornerRadius(7);
        r["OverlayCornerRadius"] = new CornerRadius(9);
    }

    static Styles Estilos()
    {
        var st = new Styles();
        Style Hover(string cls, Color bg, Color border) => new(x => x.OfType<Button>().Class(cls).Class(":pointerover").Template().OfType<ContentPresenter>().Name("PART_ContentPresenter"))
        {
            Setters = { new Setter(ContentPresenter.BackgroundProperty, Hud.B(bg)), new Setter(ContentPresenter.BorderBrushProperty, Hud.B(border)) },
        };
        st.Add(Hover("hud", Hud.Hover, Hud.Accent));
        st.Add(Hover("primario", Hud.Mix(Hud.Accent, Colors.White, .15), Hud.Mix(Hud.Accent, Colors.White, .35)));
        st.Add(Hover("fantasma", Hud.Alpha(Hud.Accent, .12), Hud.Alpha(Hud.Accent, .5)));
        st.Add(Hover("perigo", Hud.Mix(Hud.Danger, Colors.White, .12), Hud.Mix(Hud.Danger, Colors.White, .3)));
        st.Add(new Style(x => x.OfType<Button>().Class(":pressed"))
        {
            Setters = { new Setter(Visual.RenderTransformProperty, new ScaleTransform(0.97, 0.97)) },
        });
        st.Add(new Style(x => x.OfType<ToolTip>())
        {
            Setters = { new Setter(TemplatedControl.FontFamilyProperty, Hud.Body), new Setter(TemplatedControl.FontSizeProperty, 12.0), new Setter(Layoutable.MaxWidthProperty, 380.0) },
        });
        st.Add(new Style(x => x.OfType<TextBox>())
        {
            Setters = { new Setter(TemplatedControl.FontFamilyProperty, Hud.Body), new Setter(TemplatedControl.FontSizeProperty, 13.0), new Setter(Layoutable.MinHeightProperty, 32.0) },
        });
        st.Add(new Style(x => x.OfType<ComboBox>())
        {
            Setters = { new Setter(TemplatedControl.FontFamilyProperty, Hud.Body), new Setter(TemplatedControl.FontSizeProperty, 13.0), new Setter(Layoutable.MinHeightProperty, 32.0) },
        });
        st.Add(new Style(x => x.OfType<NumericUpDown>())
        {
            Setters = { new Setter(TemplatedControl.FontFamilyProperty, Hud.Mono), new Setter(TemplatedControl.FontSizeProperty, 12.5), new Setter(Layoutable.MinHeightProperty, 30.0) },
        });
        st.Add(new Style(x => x.OfType<CheckBox>())
        {
            Setters = { new Setter(TemplatedControl.FontFamilyProperty, Hud.Body), new Setter(TemplatedControl.FontSizeProperty, 13.0) },
        });
        return st;
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (!Prints && ApplicationLifetime is IClassicDesktopStyleApplicationLifetime d)
        {
            var w = new JanelaPrincipal();
            d.MainWindow = w;
            d.ShutdownMode = ShutdownMode.OnMainWindowClose;
            Program.InstanciaUnica?.Ouvir(() => { w.Show(); if (w.WindowState == WindowState.Minimized) w.WindowState = WindowState.Normal; w.Activate(); });
        }
        base.OnFrameworkInitializationCompleted();
    }
}
