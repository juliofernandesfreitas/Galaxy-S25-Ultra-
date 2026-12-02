namespace ControleVentoinhasMobile.Services;

/// <summary>
/// Esperando o PC mudar de estado: reiniciar no outro sistema (Windows ou Debian pelo BootNext do PC) ou ligar pela rede
/// (Wake-on-LAN). Lembra o que foi pedido para mostrar "Reiniciando FREITAS04 no Debian 13…" / "Ligando FREITAS04…", acelerar
/// a busca do PC (LiveService) e avisar qual sistema subiu. A reconexão é do LiveService (cada sistema tem pareamento e id próprios).
/// </summary>
public static class BootSwitch
{
    const string KTarget = "bs_target", KAt = "bs_at", KWake = "bs_wake";
    static readonly TimeSpan Expires = TimeSpan.FromMinutes(10);

    public static string TargetName(string? target) => target == "windows" ? "Windows" : "Debian 13";
    public static string ButtonText(string? currentOs) => currentOs == "linux" ? "Reiniciar no Windows" : "Reiniciar no Linux";

    public static void Begin(string target)
    {
        Preferences.Set(KTarget, target);
        Preferences.Set(KAt, DateTime.UtcNow.Ticks);
    }

    /// <summary>Wake-on-LAN enviado: espera o PC responder (qualquer sistema) por até 10 min.</summary>
    public static void BeginWake() => Preferences.Set(KWake, DateTime.UtcNow.Ticks);

    /// <summary>Destino ("linux"/"windows") enquanto o PC ainda não chegou lá; null se nada pendente ou expirou.</summary>
    public static string? Waiting
    {
        get
        {
            var t = Preferences.Get(KTarget, "");
            if (t.Length == 0) return null;
            if (DateTime.UtcNow - new DateTime(Preferences.Get(KAt, 0L), DateTimeKind.Utc) > Expires) { Clear(); return null; }
            return t;
        }
    }

    public static bool WakeWaiting
    {
        get
        {
            long t = Preferences.Get(KWake, 0L);
            if (t == 0) return false;
            if (DateTime.UtcNow - new DateTime(t, DateTimeKind.Utc) > Expires) { Preferences.Remove(KWake); return false; }
            return true;
        }
    }

    /// <summary>Tem reinício ou ligação esperando o PC: o app procura o PC mais depressa.</summary>
    public static bool Active => Waiting != null || WakeWaiting;

    public static string? Message => Waiting is { } t ? $"Reiniciando {ConnectionStore.Name} no {TargetName(t)}…"
        : WakeWaiting ? $"Ligando {ConnectionStore.Name}… o app conecta sozinho quando ele responder." : null;

    static void Clear() { Preferences.Remove(KTarget); Preferences.Remove(KAt); }

    /// <summary>Texto do aviso quando o PC respondeu como esperado (null = nada esperado ou ainda não chegou).</summary>
    public static string? OnStatus(StatusDto s)
    {
        string who = ConnectionStore.Name;
        if (Waiting is { } t && s.Os == t)
        {
            Clear();
            return $"{who} voltou no {TargetName(s.Os)}";
        }
        if (WakeWaiting)
        {
            Preferences.Remove(KWake);
            return s.Os is null ? $"{who} ligou" : $"{who} ligou no {TargetName(s.Os)}";
        }
        return null;
    }
}
