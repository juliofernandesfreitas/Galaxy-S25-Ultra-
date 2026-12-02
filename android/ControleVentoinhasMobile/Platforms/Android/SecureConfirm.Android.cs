using Android.App;
using Android.Content;
using Android.Hardware.Biometrics;
using Android.OS;

namespace ControleVentoinhasMobile.Services;

public static partial class SecureConfirm
{
    static partial void PlatformAsk(string title, string subtitle, TaskCompletionSource<bool> done, ref bool handled)
    {
        handled = true;
        if (!OperatingSystem.IsAndroidVersionAtLeast(29)) { done.TrySetResult(true); return; } // Android 9 ou mais antigo: sem PIN no BiometricPrompt
        Context ctx = Platform.CurrentActivity ?? (Context)Android.App.Application.Context;
        var km = (KeyguardManager?)ctx.GetSystemService(Context.KeyguardService);
        if (km?.IsDeviceSecure != true) { done.TrySetResult(true); return; } // sem bloqueio de tela: nada a pedir

        var b = new BiometricPrompt.Builder(ctx).SetTitle(title).SetSubtitle(subtitle);
        if (OperatingSystem.IsAndroidVersionAtLeast(30))
            b.SetAllowedAuthenticators((int)(BiometricManagerAuthenticators.BiometricStrong | BiometricManagerAuthenticators.DeviceCredential));
        else
#pragma warning disable CA1422
            b.SetDeviceCredentialAllowed(true);
#pragma warning restore CA1422
        b.SetConfirmationRequired(false);
        var prompt = b.Build();
        prompt.Authenticate(new CancellationSignal(), ctx.MainExecutor!, new Callback(done));
    }

    sealed class Callback(TaskCompletionSource<bool> done) : BiometricPrompt.AuthenticationCallback
    {
        public override void OnAuthenticationSucceeded(BiometricPrompt.AuthenticationResult? result) => done.TrySetResult(true);
        // Cancelou, errou demais ou fechou: não manda o comando
        public override void OnAuthenticationError(BiometricErrorCode errorCode, Java.Lang.ICharSequence? errString)
        {
            // Cancelar (botão, toque fora, voltar) não é erro; o resto (bloqueado, sem sensor…) vai para a tela
            if (errorCode is not (BiometricErrorCode.UserCanceled or BiometricErrorCode.Canceled))
                LastError = errString?.ToString() ?? errorCode.ToString();
            done.TrySetResult(false);
        }
    }
}
