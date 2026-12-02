using System.Text.Json;

namespace ControleVentoinhasMobile.Services;

public sealed class QueuedCommand
{
    public string Kind { get; set; } = "profile";
    public string Arg { get; set; } = "";
    public DateTime At { get; set; }
    public DateTime Expires { get; set; }
}

/// <summary>
/// Fila de comandos sem sinal: com o PC fora do alcance, só comandos NÃO destrutivos (hoje: trocar o perfil de ventoinhas)
/// ficam guardados no celular e disparam sozinhos quando o PC volta, se ainda não venceram. Desligar, reiniciar,
/// trocar de sistema e overclock nunca entram na fila. Vale o último perfil pedido.
/// </summary>
public static class CommandQueue
{
    const string KItems = "fila_cmds", KMinutes = "fila_min";
    static readonly object Gate = new();
    static bool _flushing;

    public static readonly int[] Options = { 0, 5, 15, 30, 60, 240 };

    /// <summary>Minutos até um comando da fila vencer (0 = fila desligada).</summary>
    public static int ExpireMinutes
    {
        get => Preferences.Get(KMinutes, 30);
        set => Preferences.Set(KMinutes, Math.Clamp(value, 0, 24 * 60));
    }

    public static string Describe(int minutes) => minutes switch { 0 => "Desligada", < 60 => $"{minutes} min", _ => $"{minutes / 60} h" };

    public static event Action? Changed;

    public static List<QueuedCommand> Items()
    {
        lock (Gate)
        {
            try { return JsonSerializer.Deserialize<List<QueuedCommand>>(Preferences.Get(KItems, "[]"), Json.Options) ?? new(); }
            catch { return new(); }
        }
    }

    static void Save(List<QueuedCommand> list)
    {
        lock (Gate) Preferences.Set(KItems, JsonSerializer.Serialize(list, Json.Options));
        MainThread.BeginInvokeOnMainThread(() => Changed?.Invoke());
    }

    /// <summary>Guarda o comando (só tipos permitidos). false = fila desligada ou comando que não pode esperar.</summary>
    public static bool TryEnqueue(string kind, string arg, DateTime? now = null)
    {
        if (ExpireMinutes <= 0 || kind != "profile" || string.IsNullOrWhiteSpace(arg)) return false;
        var t = now ?? DateTime.Now;
        var list = Items().Where(c => c.Kind != kind).ToList();   // o último perfil pedido vale
        list.Add(new QueuedCommand { Kind = kind, Arg = arg, At = t, Expires = t.AddMinutes(ExpireMinutes) });
        Save(list);
        return true;
    }

    public static void Clear() => Save(new());

    /// <summary>Tira os vencidos; devolve o que sobrou.</summary>
    public static List<QueuedCommand> Prune(DateTime? now = null)
    {
        var t = now ?? DateTime.Now;
        var all = Items();
        var live = all.Where(c => c.Expires > t).ToList();
        if (live.Count != all.Count) Save(live);
        return live;
    }

    public static int Count => Prune().Count;

    /// <summary>Dispara os comandos guardados (o PC acabou de voltar). Devolve o último status recebido.</summary>
    public static async Task<StatusDto?> FlushAsync(ApiClient api)
    {
        if (_flushing) return null;
        _flushing = true;
        StatusDto? last = null;
        try
        {
            var all = Items();
            var live = Prune();
            if (all.Count > live.Count)
                AlertMonitor.Notify(0, "Comando da fila venceu", "O PC demorou a voltar e o perfil pedido não foi trocado.", "pc");
            if (live.Count == 0) return null;
            Save(new());
            foreach (var c in live)
            {
                try
                {
                    last = await api.SetProfileAsync(c.Arg);
                    AlertMonitor.Notify(0, $"Perfil {c.Arg} ligado", $"O PC voltou e o pedido feito sem conexão ({c.At:HH:mm}) foi cumprido.", "pc");
                }
                catch (Exception ex)
                {
                    AlertMonitor.Notify(1, $"Não deu para trocar para {c.Arg}", ex.Message, "pc");
                }
            }
        }
        finally { _flushing = false; }
        return last;
    }
}
