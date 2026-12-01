using System.Text.Json;

namespace ControleVentoinhasMobile.Services;

/// <summary>
/// Windows e Linux no mesmo PC (dual boot): cada sistema só mede o tempo em que ele está ligado. O celular guarda
/// uma cópia do histórico de energia de cada sistema e leva para o outro, que soma na aba Energia.
/// O PC substitui a cópia antiga (não soma em cima), então mandar de novo nunca conta a mesma hora duas vezes.
/// </summary>
public static class EnergySync
{
    const string KIndex = "energy_copies", KCopy = "energy_copy_";
    static readonly TimeSpan Every = TimeSpan.FromMinutes(5);
    static string? _lastId;
    static DateTime _lastAt;
    static int _busy;

    /// <summary>Chamado quando o app conecta num sistema. Não trava nada: erros ficam quietos.</summary>
    public static async Task RunAsync(ApiClient api, string id)
    {
        if (Interlocked.Exchange(ref _busy, 1) == 1) return;
        try
        {
            if (_lastId == id && DateTime.UtcNow - _lastAt < Every) return;
            JsonElement mine;
            try { mine = await api.GetAsync<JsonElement>("/api/energy/export"); }
            catch (ApiException ex) when (ex.Status == System.Net.HttpStatusCode.NotFound) { return; }  // programa antigo
            if (Str(mine, "id") != id) return;
            _lastId = id; _lastAt = DateTime.UtcNow;

            var ids = Index();
            Preferences.Set(KCopy + id, mine.GetRawText());
            if (!ids.Contains(id)) { ids.Add(id); SaveIndex(ids); }

            var myMachine = Machine(mine);
            string? myOs = Str(mine, "os");
            foreach (var other in ids.Where(x => x != id).ToList())
            {
                var raw = Preferences.Get(KCopy + other, (string?)null);
                if (string.IsNullOrEmpty(raw)) { ids.Remove(other); SaveIndex(ids); continue; }
                JsonElement copy;
                try { copy = JsonDocument.Parse(raw).RootElement.Clone(); } catch { Forget(other, ids); continue; }
                // Só leva para o outro sistema do MESMO PC (mesmas placas de rede) e de outro tipo (Windows ↔ Linux)
                if (Str(copy, "os") == myOs) continue;
                var m = Machine(copy);
                if (m.Count > 0 && myMachine.Count > 0 && !m.Overlaps(myMachine)) continue;
                try { await api.PostAsync<JsonElement>("/api/energy/import", copy); }
                catch (ApiException ex) when (ex.Status == System.Net.HttpStatusCode.Conflict) { }
            }
        }
        catch { }
        finally { Interlocked.Exchange(ref _busy, 0); }
    }

    static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    static HashSet<string> Machine(JsonElement e)
    {
        var set = new HashSet<string>();
        if (e.ValueKind == JsonValueKind.Object && e.TryGetProperty("machine", out var m) && m.ValueKind == JsonValueKind.Array)
            foreach (var x in m.EnumerateArray())
                if (x.ValueKind == JsonValueKind.String && x.GetString() is { Length: > 0 } s) set.Add(s);
        return set;
    }

    static List<string> Index()
    {
        try { return JsonSerializer.Deserialize<List<string>>(Preferences.Get(KIndex, "[]")) ?? new(); }
        catch { return new(); }
    }

    static void SaveIndex(List<string> ids) => Preferences.Set(KIndex, JsonSerializer.Serialize(ids));

    static void Forget(string id, List<string> ids)
    {
        Preferences.Remove(KCopy + id);
        ids.Remove(id);
        SaveIndex(ids);
    }
}
