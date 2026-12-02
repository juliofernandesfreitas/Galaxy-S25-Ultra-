using System.Text.Json;

namespace ControleVentoinhasMobile.Services;

/// <summary>
/// Um PC pareado. Desde o programa 3.10 cada sistema tem uma identidade (Id): o Windows e o Linux do mesmo PC
/// ficam como dois pareamentos, mesmo com o mesmo endereço, e o PC é achado pela identidade se o IP mudar.
/// O token fica no SecureStorage ("pc_token_" + Key).
/// </summary>
public sealed class SavedPc
{
    public string Host { get; set; } = "";
    public int Port { get; set; }
    public string Name { get; set; } = "";
    /// <summary>Identidade do sistema do PC (null nos pareamentos antigos, que valem por endereço).</summary>
    public string? Id { get; set; }
    /// <summary>"Windows" ou "Linux".</summary>
    public string? Os { get; set; }
    /// <summary>Identidade do PC físico (programa 3.27+): igual nos pareamentos do Windows e do Debian do mesmo computador.</summary>
    public string? PcId { get; set; }
    /// <summary>Acesso de visita (QR de visita): vale até aqui; null = pareamento normal.</summary>
    public DateTime? GuestUntil { get; set; }
    /// <summary>Outros endereços em que este PC já respondeu (cabo e Wi‑Fi, IP antigo), o mais novo primeiro.</summary>
    public List<string>? Hosts { get; set; }
    /// <summary>
    /// Endereços do PC no Tailscale (fora de casa), aprendidos com o celular conectado (GET /api/remote).
    /// Ficam à parte: o endereço de casa (Host) continua o principal.
    /// </summary>
    public List<string>? Away { get; set; }
    /// <summary>O PC aceita o celular fora de casa (opção do programa). null = ainda não sabe ou programa antigo.</summary>
    public bool? AwayAllowed { get; set; }
    public string? Mac { get; set; }
    public string? Broadcast { get; set; }
    public bool? Wired { get; set; }
    public string? Adapter { get; set; }
    public DateTime LastSeen { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public string Key => KeyOf(Id, Host, Port);
    /// <summary>"MEU-PC · Linux" (o sistema só aparece quando o PC informa).</summary>
    [System.Text.Json.Serialization.JsonIgnore] public string Title => (Os is { Length: > 0 } os ? $"{Name} · {os}" : Name) + (GuestUntil != null ? " (visita)" : "");

    public static string KeyOf(string? id, string host, int port) => id is { Length: > 0 } ? "id:" + id : $"{host}:{port}";

    public PairedPc ToPaired() => new(Key, Id, Host, Port, Hosts ?? new List<string>(), LastSeen, Away ?? new List<string>());
}

/// <summary>Guarda os PCs pareados (endereços em Preferences, tokens em SecureStorage) e qual está em uso.</summary>
public static class ConnectionStore
{
    const string KHost = "pc_host", KPort = "pc_port", KName = "pc_name", KToken = "pc_token", KId = "pc_id", KOs = "pc_os";
    static readonly SemaphoreSlim Gate = new(1, 1);

    public static bool HasPc => Preferences.ContainsKey(KHost);
    public static string Host => Preferences.Get(KHost, "");
    public static int Port => Preferences.Get(KPort, Discovery.DefaultPort);
    public static string Name => Preferences.Get(KName, "PC");
    /// <summary>Identidade do sistema em uso (null em pareamento antigo).</summary>
    public static string? CurrentId => Preferences.Get(KId, (string?)null) is { Length: > 0 } id ? id : null;
    public static string? CurrentOs => Preferences.Get(KOs, (string?)null) is { Length: > 0 } os ? os : null;
    public static string CurrentKey => SavedPc.KeyOf(CurrentId, Host, Port);
    /// <summary>"MEU-PC · Linux".</summary>
    public static string Title => CurrentOs is { } os ? $"{Name} · {os}" : Name;

    /// <summary>Passa a usar este PC (ou sistema) e guarda o pareamento dele.</summary>
    public static async Task SaveAsync(string host, int port, string name, string? token, string? id = null, string? os = null,
        string? pcId = null, DateTime? guestUntil = null)
    {
        await Gate.WaitAsync();
        try
        {
            var list = SavedPcs();
            SavedPc? pc = id != null
                ? list.FirstOrDefault(p => p.Id == id)
                : list.FirstOrDefault(p => p.Id == null && p.Host == host && p.Port == port);
            if (pc == null)
            {
                pc = new SavedPc { Id = id, Host = host, Port = port };
                list.Add(pc);
            }
            if (AwayRoute.IsTailnet(host) && pc.Host.Length > 0 && !AwayRoute.IsTailnet(pc.Host))
            {
                // Conectou fora de casa: o endereço de casa continua o principal (volta para ele no Wi‑Fi)
                RememberAway(pc, host);
                host = pc.Host;
            }
            else
            {
                RememberHost(pc, host);
                pc.Host = host;
                if (AwayRoute.IsTailnet(host)) RememberAway(pc, host);
            }
            pc.Port = port;
            if (name.Length > 0) pc.Name = name;
            if (os != null) pc.Os = os;
            if (pcId != null) pc.PcId = pcId;
            if (guestUntil != null) pc.GuestUntil = guestUntil;
            pc.LastSeen = DateTime.Now;
            SaveList(list);
            await SetSecretAsync("pc_token_" + pc.Key, token ?? "");

            Preferences.Set(KHost, host);
            Preferences.Set(KPort, port);
            Preferences.Set(KName, pc.Name);
            if (pc.Id != null) Preferences.Set(KId, pc.Id); else Preferences.Remove(KId);
            if (pc.Os != null) Preferences.Set(KOs, pc.Os); else Preferences.Remove(KOs);
            await SetSecretAsync(KToken, token ?? "");
        }
        finally { Gate.Release(); }
    }

    /// <summary>
    /// Pareamento antigo (por endereço) que o PC acabou de aceitar e que agora mandou a identidade dele:
    /// passa a valer pela identidade (assim o outro sistema do mesmo PC não toma o lugar dele).
    /// </summary>
    public static async Task AttachIdAsync(string host, int port, string id, string? os, string? token)
    {
        if (string.IsNullOrEmpty(token)) return;
        await Gate.WaitAsync();
        try
        {
            var list = SavedPcs();
            var legacy = list.FirstOrDefault(p => p.Id == null && p.Host == host && p.Port == port);
            var pc = list.FirstOrDefault(p => p.Id == id);
            if (pc == null && legacy == null) return;
            if (pc == null) { pc = legacy!; pc.Id = id; }
            else if (legacy != null) list.Remove(legacy);
            if (legacy != null) RemoveSecret("pc_token_" + SavedPc.KeyOf(null, host, port));
            if (os != null) pc.Os = os;
            pc.Host = host; pc.Port = port;
            pc.LastSeen = DateTime.Now;
            SaveList(list);
            await SetSecretAsync("pc_token_" + pc.Key, token);
            if (Host == host && Port == port)
            {
                Preferences.Set(KId, id);
                if (pc.Os != null) Preferences.Set(KOs, pc.Os);
            }
        }
        finally { Gate.Release(); }
    }

    static void RememberAway(SavedPc pc, string host)
    {
        var list = pc.Away ?? new List<string>();
        list.Remove(host);
        list.Insert(0, host);
        if (list.Count > 3) list.RemoveRange(3, list.Count - 3);
        pc.Away = list;
    }

    /// <summary>O celular está num Wi‑Fi (ou cabo). Não quer dizer que é o de casa.</summary>
    public static bool PhoneOnWifi()
    {
        try
        {
            var p = Connectivity.Current.ConnectionProfiles;
            return p.Contains(ConnectionProfile.WiFi) || p.Contains(ConnectionProfile.Ethernet)
                   // Sem saber (alguns aparelhos não informam): deixa tentar
                   || Connectivity.Current.NetworkAccess == NetworkAccess.Unknown;
        }
        catch { return true; }
    }

    /// <summary>
    /// Por onde começar a conectar: o endereço de casa ou, com o celular fora do Wi‑Fi e o Tailscale ligado,
    /// o endereço do PC no Tailscale.
    /// </summary>
    public static string StartHost()
    {
        var pc = Current;
        if (pc?.Away is { Count: > 0 } away && !PhoneOnWifi() && AwayRoute.PhoneHasTailscale()) return away[0];
        return Host;
    }

    /// <summary>Guarda o que o PC disse sobre o acesso fora de casa (endereços no Tailscale e se aceita).</summary>
    public static void SetAway(string key, IReadOnlyList<string> hosts, bool? allowed)
    {
        var list = SavedPcs();
        var pc = list.FirstOrDefault(p => p.Key == key);
        if (pc == null) return;
        // Com o Tailscale do PC desligado agora o endereço não vem: guarda o último (ele não muda)
        if (hosts.Count > 0) pc.Away = hosts.ToList();
        pc.AwayAllowed = allowed;
        SaveList(list);
    }

    static void RememberHost(SavedPc pc, string newHost)
    {
        if (pc.Host.Length == 0 || pc.Host == newHost) return;
        // O endereço antigo era o do Tailscale (pareou fora de casa): vai para a lista dele, não para a de casa
        if (AwayRoute.IsTailnet(pc.Host)) { RememberAway(pc, pc.Host); return; }
        var hosts = pc.Hosts ?? new List<string>();
        hosts.Remove(newHost);
        hosts.Remove(pc.Host);
        hosts.Insert(0, pc.Host);
        if (hosts.Count > 4) hosts.RemoveRange(4, hosts.Count - 4);
        pc.Hosts = hosts;
    }

    // ---------- Vários PCs ----------

    public static List<SavedPc> SavedPcs()
    {
        try
        {
            var list = JsonSerializer.Deserialize<List<SavedPc>>(Preferences.Get("pcs", "[]"), Json.Options) ?? new();
            // Instalações antigas: o PC atual ainda não está na lista
            if (HasPc && !list.Any(p => p.Key == CurrentKey))
                list.Insert(0, new SavedPc { Host = Host, Port = Port, Name = Name, Id = CurrentId, Os = CurrentOs, LastSeen = DateTime.Now });
            return list;
        }
        catch { return new(); }
    }

    static void SaveList(List<SavedPc> list) => Preferences.Set("pcs", JsonSerializer.Serialize(list, Json.Options));

    public static SavedPc? Current => SavedPcs().FirstOrDefault(p => p.Key == CurrentKey);

    public static bool IsCurrent(SavedPc pc) => HasPc && pc.Key == CurrentKey;

    public static SavedPc? FindById(string id) => SavedPcs().FirstOrDefault(p => p.Id == id);

    public static SavedPc? FindByKey(string key) => SavedPcs().FirstOrDefault(p => p.Key == key);

    /// <summary>Todos os pareamentos, para o <see cref="PcFinder"/>.</summary>
    public static List<PairedPc> Paired() => SavedPcs().Select(p => p.ToPaired()).ToList();

    /// <summary>Todos os pareamentos do mesmo computador (mesmo PcId), o atual incluído. Sem PcId: só o próprio.</summary>
    public static List<SavedPc> SameComputer(SavedPc pc) =>
        pc.PcId is { Length: > 0 } id ? SavedPcs().Where(p => p.PcId == id || p.Key == pc.Key).ToList() : new List<SavedPc> { pc };

    /// <summary>Placa de rede para o Wake-on-LAN: a do pareamento atual ou, se este sistema ainda não a viu, a do outro sistema do mesmo PC.</summary>
    public static SavedPc? WakeTarget() =>
        Current is { } cur ? SameComputer(cur).OrderByDescending(p => p.Key == cur.Key).FirstOrDefault(p => WakeOnLan.TryParseMac(p.Mac, out _)) : null;

    /// <summary>Guarda dados do PC atual (MAC para ligar pela rede). O MAC vale para o computador todo: vai para os dois sistemas.</summary>
    public static void UpdateCurrent(Action<SavedPc> change)
    {
        var list = SavedPcs();
        var pc = list.FirstOrDefault(p => p.Key == CurrentKey);
        if (pc == null) return;
        change(pc);
        if (pc.PcId is { Length: > 0 } same && WakeOnLan.TryParseMac(pc.Mac, out _))
            foreach (var other in list.Where(p => p != pc && p.PcId == same))
            {
                other.Mac = pc.Mac; other.Broadcast = pc.Broadcast; other.Wired = pc.Wired; other.Adapter = pc.Adapter;
            }
        SaveList(list);
    }

    /// <summary>Token guardado para este PC (null se o pareamento se perdeu).</summary>
    public static async Task<string?> TokenForAsync(SavedPc pc)
    {
        string? token = await GetSecretAsync("pc_token_" + pc.Key);
        if (string.IsNullOrEmpty(token) && IsCurrent(pc)) token = await GetTokenAsync();
        return string.IsNullOrEmpty(token) ? null : token;
    }

    /// <summary>Passa a usar outro PC já pareado (em outro endereço, se ele mudou de IP). false se o token dele sumiu.</summary>
    public static async Task<bool> SwitchToAsync(SavedPc pc, string? host = null, int? port = null)
    {
        string? token = await TokenForAsync(pc);
        if (token == null) return false;
        await SaveAsync(host ?? pc.Host, port ?? pc.Port, pc.Name, token, pc.Id, pc.Os);
        return true;
    }

    /// <summary>Esquece um PC da lista (se for o atual, desconecta).</summary>
    public static void Remove(SavedPc pc)
    {
        bool current = IsCurrent(pc);
        SaveList(SavedPcs().Where(p => p.Key != pc.Key).ToList());
        RemoveSecret("pc_token_" + pc.Key);
        if (current) Forget();
    }

    public static async Task<string?> GetTokenAsync() => await GetSecretAsync(KToken);

    public static void Forget()
    {
        if (HasPc)
        {
            var key = CurrentKey;
            SaveList(SavedPcs().Where(p => p.Key != key).ToList());
            RemoveSecret("pc_token_" + key);
        }
        Preferences.Remove(KHost); Preferences.Remove(KPort); Preferences.Remove(KName); Preferences.Remove(KId); Preferences.Remove(KOs);
        RemoveSecret(KToken);
    }

    // ---------- Tokens (SecureStorage; Preferences se o cofre do Android falhar) ----------

    static async Task SetSecretAsync(string key, string value)
    {
        try { await SecureStorage.SetAsync(key, value); Preferences.Remove(key); }
        catch { Preferences.Set(key, value); }
    }

    static async Task<string?> GetSecretAsync(string key)
    {
        try { if (await SecureStorage.GetAsync(key) is { } t) return t; }
        catch { }
        return Preferences.Get(key, (string?)null);
    }

    static void RemoveSecret(string key)
    {
        Preferences.Remove(key);
        try { SecureStorage.Remove(key); } catch { }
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
    /// <summary>Resumo quando um jogo fecha (tempo, temperatura máxima, FPS médio e energia), mesmo sem gravar sessão.</summary>
    /// <summary>Avisa quando outro aparelho for pareado com o PC (PC 3.25+).</summary>
    public static bool AlertPaired { get => Preferences.Get("al_par", true); set => Preferences.Set("al_par", value); }
    public static bool AlertGameEnd { get => Preferences.Get("al_jogo", true); set => Preferences.Set("al_jogo", value); }
    /// <summary>Notificação fixa com as temperaturas (mantém o app ligado ao PC com a tela desligada).</summary>
    public static bool PersistentTemps { get => Preferences.Get("al_fixa", false); set => Preferences.Set("al_fixa", value); }
    /// <summary>O app deve continuar ligado ao PC em segundo plano.</summary>
    public static bool BackgroundWanted => HasPc && (AlertsBackground || PersistentTemps);
}
