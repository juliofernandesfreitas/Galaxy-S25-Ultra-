namespace ControleVentoinhasMobile.Services;

/// <summary>
/// Reiniciar no outro sistema (Windows ou Debian pelo BootNext do PC): lembra para onde o PC foi,
/// para mostrar "Reiniciando FREITAS04 no Debian 13…" e avisar quando o outro sistema subir.
/// A reconexão é do LiveService (cada sistema tem pareamento e identidade próprios).
/// </summary>
public static class BootSwitch
{
    const string KTarget = "bs_target", KAt = "bs_at";
    static readonly TimeSpan Expires = TimeSpan.FromMinutes(10);

    public static string TargetName(string? target) => target == "windows" ? "Windows" : "Debian 13";
    public static string ButtonText(string? currentOs) => currentOs == "linux" ? "Reiniciar no Windows" : "Reiniciar no Linux";

    public static void Begin(string target)
    {
        Preferences.Set(KTarget, target);
        Preferences.Set(KAt, DateTime.UtcNow.Ticks);
    }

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

    public static string? Message => Waiting is { } t ? $"Reiniciando {ConnectionStore.Name} no {TargetName(t)}…" : null;

    static void Clear() { Preferences.Remove(KTarget); Preferences.Remove(KAt); }

    /// <summary>true = o PC acabou de subir no sistema de destino.</summary>
    public static bool OnStatus(StatusDto s)
    {
        if (Waiting is not { } t || s.Os != t) return false;
        Clear();
        return true;
    }
}
