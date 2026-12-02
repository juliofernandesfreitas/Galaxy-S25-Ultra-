using System.Collections.Concurrent;

namespace ControleVentoinhasMobile.Services;

/// <summary>Um PC (ou um sistema do PC: Windows e Linux contam separado) que o celular já pareou.</summary>
/// <param name="Key">Chave do pareamento no celular.</param>
/// <param name="Id">Identidade do sistema (programa 3.10+); null nos pareamentos antigos, que valem por endereço.</param>
/// <param name="OtherHosts">Outros endereços em que ele já respondeu (cabo e Wi‑Fi, IP antigo).</param>
/// <param name="AwayHosts">Endereços do PC no Tailscale (fora de casa), se o celular já aprendeu.</param>
public sealed record PairedPc(string Key, string? Id, string Host, int Port, IReadOnlyList<string> OtherHosts, DateTime LastSeen = default,
    IReadOnlyList<string>? AwayHosts = null);

/// <summary>Um PC que respondeu na rede agora.</summary>
/// <param name="Paired">O pareamento que serve para ele, ou null se este celular ainda não pareou com ele.</param>
/// <param name="Guess">
/// Pareamento antigo (sem identidade) no mesmo endereço: pode ser deste sistema ou do outro do mesmo PC.
/// Só vale se o PC aceitar o token.
/// </param>
public sealed record FoundPc(string Host, int Port, PcInfo Info, PairedPc? Paired, bool Guess = false)
{
    /// <summary>Respondeu pelo Tailscale (fora de casa).</summary>
    public bool Away => AwayRoute.IsTailnet(Host);
}

/// <summary>
/// Acha os PCs pareados que estão ligados: pergunta /api/info nos endereços conhecidos de cada um e faz a busca UDP
/// da rede. Reconhece pela identidade, não pelo endereço: funciona se o IP do PC mudou e quando o mesmo PC
/// alterna entre Windows e Linux (mesmo endereço, sistemas diferentes). Com <c>away</c>, pergunta também nos
/// endereços do Tailscale (fora de casa); se o PC responder pelos dois caminhos, o de casa vem primeiro.
/// </summary>
public static class PcFinder
{
    /// <summary>Respondeu pelo Tailscale: espera um pouco a resposta pelo Wi‑Fi de casa, que tem preferência.</summary>
    static readonly TimeSpan AwayGrace = TimeSpan.FromMilliseconds(700);

    public static async Task<List<FoundPc>> FindAsync(IReadOnlyList<PairedPc> paired, TimeSpan timeout,
        string? preferKey = null, bool broadcast = true, CancellationToken ct = default, bool away = false)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        var found = new ConcurrentDictionary<string, FoundPc>(StringComparer.OrdinalIgnoreCase);
        // O preferido (o PC em uso) respondeu: não precisa esperar o resto (pelo Tailscale, só um pouco)
        var preferred = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var preferredAway = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        void Add(string host, int port, PcInfo info)
        {
            if (info.App != "ControleVentoinhas") return;
            var f = Match(paired, host, port, info);
            found[$"{host}:{port}"] = found.TryGetValue($"{host}:{port}", out var old) && old.Info.Id != null && info.Id == null ? old : f;
            if (preferKey != null && f.Paired?.Key == preferKey && !f.Guess)
                (f.Away ? preferredAway : preferred).TrySetResult();
        }

        var tasks = new List<Task>();
        // Endereços 100.x só com o Tailscale ligado (sem ele, nos dados móveis, podem ser de outro cliente da operadora)
        foreach (var (host, port) in paired
                     .SelectMany(p => p.OtherHosts.Prepend(p.Host).Concat(away ? p.AwayHosts ?? Array.Empty<string>() : Array.Empty<string>())
                         .Select(h => (h, p.Port)))
                     .Where(t => t.h.Length > 0 && (away || !AwayRoute.IsTailnet(t.h)))
                     .Distinct())
        {
            tasks.Add(Task.Run(async () =>
            {
                try { Add(host, port, await new ApiClient(host, port).GetInfoAsync(cts.Token)); }
                catch { }
            }));
        }
        if (broadcast)
        {
            tasks.Add(Task.Run(async () =>
            {
                try
                {
                    var listen = TimeSpan.FromMilliseconds(Math.Max(300, timeout.TotalMilliseconds - 150));
                    await Discovery.FindAsync(listen, d => Add(d.Host, d.Port, new PcInfo
                    {
                        App = "ControleVentoinhas", Name = d.Name, Version = d.Version, Id = d.Id, Os = d.Os, PcId = d.PcId,
                    }), cts.Token);
                }
                catch { }
            }));
        }

        var all = Task.WhenAll(tasks);
        var graceAfterAway = preferredAway.Task.ContinueWith(_ => Task.Delay(AwayGrace, cts.Token), TaskScheduler.Default).Unwrap();
        try { await Task.WhenAny(all, preferred.Task, graceAfterAway); } catch { }
        cts.Cancel();

        // Pareados primeiro (o preferido na frente, pela casa antes do Tailscale, depois o visto por último); os sem pareamento no fim
        return found.Values
            .OrderBy(f => f.Paired == null ? 2 : f.Guess ? 1 : 0)
            .ThenByDescending(f => f.Paired?.Key == preferKey)
            .ThenBy(f => f.Away)
            .ThenByDescending(f => f.Paired?.LastSeen ?? default)
            .ToList();
    }

    /// <summary>Qual pareamento do celular vale para quem respondeu em host:port.</summary>
    public static FoundPc Match(IReadOnlyList<PairedPc> paired, string host, int port, PcInfo info)
    {
        if (info.Id is { Length: > 0 } id)
        {
            // Programa novo: pela identidade, em qualquer endereço
            if (paired.FirstOrDefault(p => p.Id == id) is { } byId) return new FoundPc(host, port, info, byId);
            // Pareamento antigo feito neste endereço: pode ser dele (vira identidade depois que o token for aceito)
            if (paired.FirstOrDefault(p => p.Id == null && SameAddress(p, host, port)) is { } legacy)
                return new FoundPc(host, port, info, legacy, Guess: true);
            return new FoundPc(host, port, info, null);
        }
        // Programa antigo (sem identidade): só pelo endereço
        var old = paired.FirstOrDefault(p => p.Id == null && SameAddress(p, host, port));
        return new FoundPc(host, port, info, old, Guess: false);
    }

    static bool SameAddress(PairedPc p, string host, int port) =>
        p.Port == port && (string.Equals(p.Host, host, StringComparison.OrdinalIgnoreCase)
                           || p.OtherHosts.Contains(host, StringComparer.OrdinalIgnoreCase));
}
