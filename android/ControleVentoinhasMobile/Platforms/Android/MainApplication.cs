using Android.App;
using Android.Runtime;

namespace ControleVentoinhasMobile;

[Application]
public class MainApplication : MauiApplication
{
	public MainApplication(IntPtr handle, JniHandleOwnership ownership)
		: base(handle, ownership)
	{
	}

	protected override MauiApp CreateMauiApp() => MauiProgram.CreateMauiApp();

	public override void OnCreate()
	{
		base.OnCreate();
		// Antes de qualquer conexão (app, alertas em segundo plano, widget): Wi‑Fi sem internet não derruba o PC
		LanNetwork.Start(this);
	}
}
