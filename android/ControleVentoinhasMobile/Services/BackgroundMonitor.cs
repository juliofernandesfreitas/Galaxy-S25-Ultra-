namespace ControleVentoinhasMobile.Services;

/// <summary>Liga ou desliga o serviço que mantém o app ligado ao PC com a tela desligada (alertas e notificação fixa).</summary>
public static partial class BackgroundMonitor
{
    public static void Sync() => Apply(ConnectionStore.BackgroundWanted);

    /// <summary>Pede a permissão de notificação (Android 13+). false se a pessoa negou.</summary>
    public static async Task<bool> EnsureNotificationPermissionAsync()
    {
        try
        {
            var st = await Permissions.CheckStatusAsync<Permissions.PostNotifications>();
            if (st != PermissionStatus.Granted) st = await Permissions.RequestAsync<Permissions.PostNotifications>();
            return st == PermissionStatus.Granted;
        }
        catch { return true; }
    }

    static partial void Apply(bool on);
}
