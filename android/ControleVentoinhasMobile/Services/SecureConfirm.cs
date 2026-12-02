namespace ControleVentoinhasMobile.Services;

/// <summary>
/// Digital (ou rosto, ou o PIN do celular) antes de comandos perigosos: desligar, reiniciar e overclock.
/// Celular sem bloqueio de tela ou opção desligada em Configurações: passa direto.
/// </summary>
public static partial class SecureConfirm
{
    /// <summary>Motivo da última recusa do Android (vazio = o usuário cancelou ou deu certo).</summary>
    public static string? LastError { get; internal set; }

    public static bool Enabled { get => Preferences.Get("seg_dig", true); set => Preferences.Set("seg_dig", value); }

    /// <summary>true = pode seguir (confirmou ou a proteção está desligada).</summary>
    public static async Task<bool> AskAsync(string title, string subtitle)
    {
        LastError = null;
        if (!Enabled) return true;
        try { return await PlatformAskAsync(title, subtitle); }
        catch { return true; } // aparelho sem suporte: não trava o comando
    }

    static partial void PlatformAsk(string title, string subtitle, TaskCompletionSource<bool> done, ref bool handled);

    static Task<bool> PlatformAskAsync(string title, string subtitle)
    {
        var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        MainThread.BeginInvokeOnMainThread(() =>
        {
            try
            {
                bool handled = false;
                PlatformAsk(title, subtitle, done, ref handled);
                if (!handled) done.TrySetResult(true); // sem implementação (não Android): segue
            }
            catch { done.TrySetResult(true); }
        });
        return done.Task;
    }
}
