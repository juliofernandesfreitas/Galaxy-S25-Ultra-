namespace ControleVentoinhasMobile.Views;

/// <summary>
/// "Cores vivas": desenhos nativos (gráficos, medidores, gabinete) no espaço de cor Display P3, que a tela
/// do S25 Ultra mostra inteiro. A mesma cor fica mais saturada que em sRGB. Liga junto o modo de cor ampla da janela.
/// </summary>
public static class VividColors
{
    const string Key = "vividColors";
    static bool? _on;

    /// <summary>Ligado e possível (Android 10+).</summary>
    public static bool Active => On && OperatingSystem.IsAndroidVersionAtLeast(29);

    public static bool On
    {
        get => _on ??= Preferences.Get(Key, true);
        set
        {
            _on = value;
            Preferences.Set(Key, value);
            Version++;
#if ANDROID
            if (Platform.CurrentActivity is { } a) ApplyWindow(a);
#endif
        }
    }

    /// <summary>Muda a cada troca (os pincéis refazem as cores guardadas).</summary>
    public static int Version { get; private set; }

#if ANDROID
    public static void ApplyWindow(Android.App.Activity a)
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(26) || a.Window == null) return;
        try { a.Window.ColorMode = Active ? Android.Content.PM.ActivityColorMode.WideColorGamut : Android.Content.PM.ActivityColorMode.Default; }
        catch { }
    }
#endif
}
