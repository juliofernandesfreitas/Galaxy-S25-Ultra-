
using ZXing.Net.Maui.Controls;

namespace ControleVentoinhasMobile;

public static class MauiProgram
{
	public static MauiApp CreateMauiApp()
	{
		var builder = MauiApp.CreateBuilder();
		builder
			.UseMauiApp<App>()
			.UseBarcodeReader()
			.ConfigureFonts(fonts =>
			{
				fonts.AddFont("Rajdhani_500Medium.ttf", "Body");
				fonts.AddFont("Rajdhani_700Bold.ttf", "HudBold");
				fonts.AddFont("JetBrainsMono_600SemiBold.ttf", "Mono");
				fonts.AddFont("JetBrainsMono_700Bold.ttf", "MonoBold");
				fonts.AddFont("Rajdhani_600SemiBold.ttf", "Hud");
			});

#if ANDROID
		Haptics.Install();
#endif
		return builder.Build();
	}
}
