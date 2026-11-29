namespace ControleVentoinhasMobile.Services;

// Dados do QR code mostrado no PC (Configurações → Celular).
// Formato: cventoinhas://pair?hosts=192.168.0.15,10.0.0.5&port=5577&code=123456&name=MEU-PC
public sealed record QrPayload(IReadOnlyList<string> Hosts, int Port, string Code, string Name);

public static class QrPairing
{
    public const string Scheme = "cventoinhas";

    public static bool TryParse(string? text, out QrPayload payload)
    {
        payload = new QrPayload(Array.Empty<string>(), Discovery.DefaultPort, "", "PC");
        if (string.IsNullOrWhiteSpace(text) || !Uri.TryCreate(text.Trim(), UriKind.Absolute, out var uri)) return false;
        if (!uri.Scheme.Equals(Scheme, StringComparison.OrdinalIgnoreCase) || !uri.Host.Equals("pair", StringComparison.OrdinalIgnoreCase))
            return false;

        var q = ParseQuery(uri.Query);
        var hosts = (q.GetValueOrDefault("hosts") ?? "")
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(h => Uri.CheckHostName(h) != UriHostNameType.Unknown)
            .Distinct().ToList();
        int port = int.TryParse(q.GetValueOrDefault("port"), out var p) && p is > 0 and <= 65535 ? p : Discovery.DefaultPort;
        string code = q.GetValueOrDefault("code") ?? "";
        string name = q.GetValueOrDefault("name") is { Length: > 0 } n ? n : "PC";
        if (hosts.Count == 0 || code.Length != 6 || !code.All(char.IsDigit)) return false;
        payload = new QrPayload(hosts, port, code, name);
        return true;
    }

    static Dictionary<string, string> ParseQuery(string query)
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = part.IndexOf('=');
            string k = Uri.UnescapeDataString((eq < 0 ? part : part[..eq]).Replace('+', ' '));
            string v = eq < 0 ? "" : Uri.UnescapeDataString(part[(eq + 1)..].Replace('+', ' '));
            d[k] = v;
        }
        return d;
    }

    /// <summary>Acha qual dos endereços do PC responde (o PC pode ter vários) e pareia com o código do QR.</summary>
    /// <returns>Endereço que funcionou e o resultado do pareamento.</returns>
    public static async Task<(string Host, PairResult Result)> PairAsync(QrPayload qr, string device, CancellationToken ct = default)
    {
        string? host = await FindReachableHostAsync(qr, ct);
        if (host == null)
            throw new ApiException(null, $"Não consegui falar com {qr.Name} em {string.Join(", ", qr.Hosts)}. " +
                                         "Confira se o celular está no mesmo Wi‑Fi que o PC e se a rede do Windows está como Privada.");
        var result = await new ApiClient(host, qr.Port).PairAsync(qr.Code, device, ct);
        return (host, result);
    }

    static async Task<string?> FindReachableHostAsync(QrPayload qr, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var tasks = qr.Hosts.Select(async h =>
        {
            try
            {
                var info = await new ApiClient(h, qr.Port).GetInfoAsync(cts.Token);
                return info.App == "ControleVentoinhas" ? h : null;
            }
            catch { return null; }
        }).ToList();
        while (tasks.Count > 0)
        {
            var done = await Task.WhenAny(tasks);
            tasks.Remove(done);
            if (await done is { } ok) { cts.Cancel(); return ok; }
        }
        return null;
    }
}
