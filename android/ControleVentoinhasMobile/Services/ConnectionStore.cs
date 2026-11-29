using System.Text.Json;

namespace ControleVentoinhasMobile.Services;

/// <summary>Um PC pareado (o token fica no SecureStorage, por endereço).</summary>
public sealed class SavedPc
{
    public string Host { get; set; } = "";
    public int Port { get; set; }
    public string Name { get; set; } = "";
    public string? Mac { get; set; }
    public string? Broadcast { get; set; }
    public bool? Wired { get; set; }
    public string? Adapter { get; set; }
    public DateTime LastSeen { get; set; }
    public string Key => $"{Host}:{Port}";
}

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
        // Lista de PCs pareados (para trocar sem parear de novo)
        var list = SavedPcs();
        var pc = list.FirstOrDefault(p => p.Host == host && p.Port == port) ?? new SavedPc { Host = host, Port = port };
        pc.Name = name;
        pc.LastSeen = DateTime.Now;
        if (!list.Contains(pc)) list.Add(pc);
        SaveList(list);
        try { await SecureStorage.SetAsync("pc_token_" + pc.Key, token ?? ""); }
        catch { Preferences.Set("pc_token_" + pc.Key, token ?? ""); }
    }

    // ---------- Vários PCs ----------

    public static List<SavedPc> SavedPcs()
    {
        try
        {
            var list = JsonSerializer.Deserialize<List<SavedPc>>(Preferences.Get("pcs", "[]"), Json.Options) ?? new();
            // Instalações antigas: o PC atual ainda não está na lista
            if (HasPc && !list.Any(p => p.Host == Host && p.Port == Port))
                list.Insert(0, new SavedPc { Host = Host, Port = Port, Name = Name, LastSeen = DateTime.Now });
            return list;
        }
        catch { return new(); }
    }

    static void SaveList(List<SavedPc> list) => Preferences.Set("pcs", JsonSerializer.Serialize(list, Json.Options));

    public static SavedPc? Current => SavedPcs().FirstOrDefault(p => p.Host == Host && p.Port == Port);

    /// <summary>Guarda dados do PC atual (MAC para ligar pela rede).</summary>
    public static void UpdateCurrent(Action<SavedPc> change)
    {
        var list = SavedPcs();
        var pc = list.FirstOrDefault(p => p.Host == Host && p.Port == Port);
        if (pc == null) return;
        change(pc);
        SaveList(list);
    }

    /// <summary>Passa a usar outro PC já pareado. false se o token dele sumiu.</summary>
    public static async Task<bool> SwitchToAsync(SavedPc pc)
    {
        string? token = null;
        try { token = await SecureStorage.GetAsync("pc_token_" + pc.Key); } catch { }
        token ??= Preferences.Get("pc_token_" + pc.Key, (string?)null);
        if (string.IsNullOrEmpty(token) && !(pc.Host == Host && pc.Port == Port)) return false;
        if (string.IsNullOrEmpty(token)) token = await GetTokenAsync();
        await SaveAsync(pc.Host, pc.Port, pc.Name, token);
        return true;
    }

    /// <summary>Esquece um PC da lista (se for o atual, desconecta).</summary>
    public static void Remove(SavedPc pc)
    {
        var list = SavedPcs().Where(p => p.Key != pc.Key).ToList();
        SaveList(list);
        Preferences.Remove("pc_token_" + pc.Key);
        try { SecureStorage.Remove("pc_token_" + pc.Key); } catch { }
        if (pc.Host == Host && pc.Port == Port) Forget();
    }

    public static async Task<string?> GetTokenAsync()
    {
        try { var t = await SecureStorage.GetAsync(KToken); if (t != null) return t; }
        catch { }
        return Preferences.Get(KToken, (string?)null);
    }

    public static void Forget()
    {
        if (HasPc)
        {
            var key = $"{Host}:{Port}";
            SaveList(SavedPcs().Where(p => p.Key != key).ToList());
            Preferences.Remove("pc_token_" + key);
            try { SecureStorage.Remove("pc_token_" + key); } catch { }
        }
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

    // ---------- Alertas no celular ----------
    public static bool AlertsBackground { get => Preferences.Get("al_bg", false); set => Preferences.Set("al_bg", value); }
    public static float AlertTemp { get => Preferences.Get("al_temp", 85f); set => Preferences.Set("al_temp", value); }
    public static bool AlertFanStop { get => Preferences.Get("al_fan", true); set => Preferences.Set("al_fan", value); }
    public static bool AlertDisk { get => Preferences.Get("al_disk", true); set => Preferences.Set("al_disk", value); }
    public static bool AlertOffline { get => Preferences.Get("al_off", false); set => Preferences.Set("al_off", value); }
    public static bool AlertSessionEnd { get => Preferences.Get("al_ses", true); set => Preferences.Set("al_ses", value); }
    /// <summary>Notificação fixa com as temperaturas (mantém o app ligado ao PC com a tela desligada).</summary>
    public static bool PersistentTemps { get => Preferences.Get("al_fixa", false); set => Preferences.Set("al_fixa", value); }
    /// <summary>O app deve continuar ligado ao PC em segundo plano.</summary>
    public static bool BackgroundWanted => HasPc && (AlertsBackground || PersistentTemps);
}
