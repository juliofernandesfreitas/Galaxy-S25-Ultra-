namespace ControleVentoinhasMobile.Services;

/// <summary>Guarda o PC pareado (endereço em Preferences, token em SecureStorage).</summary>
public static class ConnectionStore
{
    const string KHost = "pc_host", KPort = "pc_port", KName = "pc_name", KToken = "pc_token";

    public static bool HasPc => Preferences.ContainsKey(KHost);
    public static string Host => Preferences.Get(KHost, "");
    public static int Port => Preferences.Get(KPort, Discovery.DefaultPort);
    public static string Name => Preferences.Get(KName, "PC");

    public static async Task SaveAsync(string host, int port, string name, string? token)
    {
        Preferences.Set(KHost, host);
        Preferences.Set(KPort, port);
        Preferences.Set(KName, name);
        try { await SecureStorage.SetAsync(KToken, token ?? ""); }
        catch { Preferences.Set(KToken, token ?? ""); }
    }

    public static async Task<string?> GetTokenAsync()
    {
        try { var t = await SecureStorage.GetAsync(KToken); if (t != null) return t; }
        catch { }
        return Preferences.Get(KToken, (string?)null);
    }

    public static void Forget()
    {
        Preferences.Remove(KHost); Preferences.Remove(KPort); Preferences.Remove(KName); Preferences.Remove(KToken);
        try { SecureStorage.Remove(KToken); } catch { }
    }

    /// <summary>Nome do celular mostrado na lista de aparelhos pareados do PC.</summary>
    public static string DeviceName =>
        string.IsNullOrWhiteSpace(DeviceInfo.Current.Name) ? DeviceInfo.Current.Model : DeviceInfo.Current.Name;

    // ---------- Preferências do app ----------
    public static bool KeepScreenOn
    {
        get => Preferences.Get("keep_screen_on", false);
        set => Preferences.Set("keep_screen_on", value);
    }

    public static bool VibrateOnAlert
    {
        get => Preferences.Get("vibrate_alert", true);
        set => Preferences.Set("vibrate_alert", value);
    }
}
