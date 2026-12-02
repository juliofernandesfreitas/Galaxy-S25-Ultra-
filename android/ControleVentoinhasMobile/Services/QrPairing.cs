namespace ControleVentoinhasMobile.Services;

// Dados do QR code mostrado no PC (Configurações → Celular).
// Formato: cventoinhas://pair?hosts=192.168.0.15,10.0.0.5&port=5577&code=123456&name=MEU-PC&id=9f2c...&os=Windows
// (id e os desde o programa 3.10: identidade do sistema, para achar o PC se o IP mudar e separar Windows e Linux)
public sealed record QrPayload(IReadOnlyList<string> Hosts, int Port, string Code, string Name, string? Id = null, string? Os = null);

/// <summary>QR de visita: token temporário, sem código de pareamento.</summary>
public sealed record GuestPayload(IReadOnlyList<string> Hosts, int Port, string Token, string Name, string? Id, string? Os, string? PcId, DateTime? Expires, string Visit);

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
        string? id = q.GetValueOrDefault("id") is { Length: >= 8 and <= 40 } i && i.All(char.IsAsciiLetterOrDigit) ? i : null;
        string? os = q.GetValueOrDefault("os") is { Length: > 0 and <= 20 } o ? o : null;
        payload = new QrPayload(hosts, port, code, name, id, os);
        return true;
    }

    /// <summary>
    /// QR de visita (criado em Mais › Visitas): cventoinhas://guest?hosts=...&port=5577&token=...&name=MEU-PC&id=...&os=Windows&pc=...&exp=<unix>&visit=Visita
    /// O token já vale (não há código de 6 dígitos): a visita só vê o PC e troca o perfil.
    /// </summary>
    public static bool TryParseGuest(string? text, out GuestPayload payload)
    {
        payload = new GuestPayload(Array.Empty<string>(), Discovery.DefaultPort, "", "PC", null, null, null, null, "Visita");
        if (string.IsNullOrWhiteSpace(text) || !Uri.TryCreate(text.Trim(), UriKind.Absolute, out var uri)) return false;
        if (!uri.Scheme.Equals(Scheme, StringComparison.OrdinalIgnoreCase) || !uri.Host.Equals("guest", StringComparison.OrdinalIgnoreCase))
            return false;
        var q = ParseQuery(uri.Query);
        var hosts = (q.GetValueOrDefault("hosts") ?? "")
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(h => Uri.CheckHostName(h) != UriHostNameType.Unknown)
            .Distinct().ToList();
        int port = int.TryParse(q.GetValueOrDefault("port"), out var p) && p is > 0 and <= 65535 ? p : Discovery.DefaultPort;
        string token = q.GetValueOrDefault("token") ?? "";
        if (hosts.Count == 0 || token.Length < 8 || token.Length > 200) return false;
        string name = q.GetValueOrDefault("name") is { Length: > 0 } n ? n : "PC";
        string? id = q.GetValueOrDefault("id") is { Length: >= 8 and <= 40 } i && i.All(char.IsAsciiLetterOrDigit) ? i : null;
        string? os = q.GetValueOrDefault("os") is { Length: > 0 and <= 20 } o ? o : null;
        string? pc = q.GetValueOrDefault("pc") is { Length: >= 8 and <= 40 } c && c.All(char.IsAsciiLetterOrDigit) ? c : null;
        DateTime? exp = long.TryParse(q.GetValueOrDefault("exp"), out var unix) && unix > 0
            ? DateTimeOffset.FromUnixTimeSeconds(unix).LocalDateTime : null;
        string visit = q.GetValueOrDefault("visit") is { Length: > 0 and <= 60 } v ? v : "Visita";
        payload = new GuestPayload(hosts, port, token, name, id, os, pc, exp, visit);
        return true;
    }

    /// <summary>Acha o endereço que responde (como no pareamento) para uma visita.</summary>
    public static Task<string?> FindGuestHostAsync(GuestPayload g, CancellationToken ct = default) =>
        FindReachableHostAsync(new QrPayload(g.Hosts, g.Port, "", g.Name, g.Id, g.Os), ct);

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
                // Com a identidade no QR: só aceita o mesmo sistema (outro PC da casa pode ter um endereço da lista)
                return info.App == "ControleVentoinhas" && (qr.Id == null || info.Id == null || info.Id == qr.Id) ? h : null;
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
