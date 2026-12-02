using System.Diagnostics;
using System.Text.Json;

namespace ControleVentoinhas;

/// <summary>
/// Diagnóstico do Tailscale (3.27), igual no Windows e no Linux: o programa dele está instalado? o serviço (tailscaled) está
/// rodando? tem login? qual o endereço 100.x? Vem do `tailscale status --json`. O texto (Summary) já vai em português
/// e diz o que fazer; Level: 0 = tudo certo, 1 = atenção, 2 = problema.
/// </summary>
public sealed record TailscaleReport(
    bool Installed, bool DaemonRunning, bool Authenticated, string State, string? Ip, string? Ipv6,
    string? HostName, string? DnsName, string? Version, List<string> Health, int PeersOnline, int PeersTotal,
    int Level, string Summary, string? AuthUrl)
{
    public bool Ok => Level == 0;
}

public static class TailscaleDiag
{
    static readonly object Gate = new();
    static TailscaleReport? _last;
    static long _at = long.MinValue / 2;

    /// <summary>Cache de 15 s (o `tailscale status` leva de 0,1 a 1 s). `fresh` ignora o cache. Roda programa: não chame na thread da interface.</summary>
    public static TailscaleReport Check(bool fresh = false)
    {
        lock (Gate)
        {
            long now = Environment.TickCount64;
            if (!fresh && _last != null && now - _at < 15_000) return _last;
            _last = Run();
            _at = Environment.TickCount64;
            return _last;
        }
    }

    static string? Tool()
    {
        if (Environment.GetEnvironmentVariable("CENTRALDOPC_TAILSCALE") is { Length: > 0 } t) return t;   // teste
        if (OperatingSystem.IsWindows())
        {
            foreach (var root in new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86) })
                if (root.Length > 0 && File.Exists(Path.Combine(root, "Tailscale", "tailscale.exe"))) return Path.Combine(root, "Tailscale", "tailscale.exe");
        }
        return "tailscale";
    }

    static TailscaleReport Run()
    {
        string? tool = Tool();
        try
        {
            var psi = new ProcessStartInfo(tool!, "status --json")
                { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            using var p = Process.Start(psi);
            if (p == null) return Parse(-2, "", "");
            var err = p.StandardError.ReadToEndAsync();
            var outp = p.StandardOutput.ReadToEndAsync();
            if (!p.WaitForExit(6000)) { try { p.Kill(true); } catch { } return Parse(-3, "", "demorou mais de 6 s"); }
            return Parse(p.ExitCode, outp.Result, err.Result);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or FileNotFoundException or DirectoryNotFoundException)
        {
            return Parse(-2, "", "");   // programa não existe
        }
        catch (Exception ex)
        {
            return Parse(-3, "", ex.Message);
        }
    }

    /// <summary>
    /// Resultado do `tailscale status --json`. exitCode: -2 = programa não existe, -3 = não deu para rodar (demorou ou erro).
    /// Função pura (testada com textos de exemplo).
    /// </summary>
    public static TailscaleReport Parse(int exitCode, string stdout, string stderr)
    {
        bool win = OperatingSystem.IsWindows();
        string download = win ? "https://tailscale.com/download/windows" : "https://tailscale.com/download/linux";
        var none = new List<string>();
        if (exitCode == -2)
            return new(false, false, false, "NotInstalled", null, null, null, null, null, none, 0, 0, 2,
                $"O Tailscale não está instalado neste PC. Instale em {download} e entre na mesma conta do celular.", null);
        if (exitCode == -3)
            return new(true, false, false, "Unknown", null, null, null, null, null, none, 0, 0, 1,
                "Não consegui perguntar ao Tailscale (" + (string.IsNullOrWhiteSpace(stderr) ? "sem resposta" : stderr.Trim().Split('\n')[0]) + ").", null);

        JsonElement root = default;
        bool json = false;
        try
        {
            int i = stdout.IndexOf('{');
            if (i >= 0) { root = JsonDocument.Parse(stdout[i..]).RootElement.Clone(); json = root.ValueKind == JsonValueKind.Object; }
        }
        catch { }

        if (!json)
        {
            string e = (stderr + " " + stdout).ToLowerInvariant();
            if (e.Contains("tailscaled") || e.Contains("failed to connect") || e.Contains("is not running") || e.Contains("connection refused") || e.Contains("no such file"))
                return new(true, false, false, "DaemonStopped", null, null, null, null, null, none, 0, 0, 2,
                    win ? "O serviço do Tailscale não está rodando. Abra o Tailscale pelo menu Iniciar (ou inicie o serviço \"Tailscale\" em Serviços)."
                        : "O serviço do Tailscale (tailscaled) não está rodando. Ligue com: sudo systemctl enable --now tailscaled", null);
            string why = (stderr + stdout).Trim().Split('\n')[0];
            return new(true, false, false, "Unknown", null, null, null, null, null, none, 0, 0, 1,
                "Não entendi a resposta do Tailscale" + (why.Length > 0 ? ": " + why : "."), null);
        }

        string S(JsonElement el, string name) => el.ValueKind == JsonValueKind.Object && el.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
        string state = S(root, "BackendState");
        if (state.Length == 0) state = "Unknown";
        string? version = S(root, "Version") is { Length: > 0 } ver ? ver.Split('-')[0] : null;
        string? authUrl = S(root, "AuthURL") is { Length: > 0 } au ? au : null;
        var health = new List<string>();
        if (root.TryGetProperty("Health", out var h) && h.ValueKind == JsonValueKind.Array)
            foreach (var it in h.EnumerateArray()) if (it.ValueKind == JsonValueKind.String && it.GetString() is { Length: > 0 } hs) health.Add(hs);

        string? ip4 = null, ip6 = null;
        IEnumerable<JsonElement> ips = Enumerable.Empty<JsonElement>();
        if (root.TryGetProperty("TailscaleIPs", out var ti) && ti.ValueKind == JsonValueKind.Array) ips = ti.EnumerateArray();
        else if (root.TryGetProperty("Self", out var s0) && s0.TryGetProperty("TailscaleIPs", out var ti2) && ti2.ValueKind == JsonValueKind.Array) ips = ti2.EnumerateArray();
        foreach (var ip in ips)
        {
            string? v = ip.ValueKind == JsonValueKind.String ? ip.GetString() : null;
            if (v == null) continue;
            if (v.Contains(':')) ip6 ??= v; else ip4 ??= v;
        }

        string? host = null, dns = null;
        if (root.TryGetProperty("Self", out var self) && self.ValueKind == JsonValueKind.Object)
        {
            host = S(self, "HostName") is { Length: > 0 } hn ? hn : null;
            dns = S(self, "DNSName") is { Length: > 0 } dn ? dn.TrimEnd('.') : null;
        }

        int online = 0, total = 0;
        if (root.TryGetProperty("Peer", out var peers) && peers.ValueKind == JsonValueKind.Object)
            foreach (var pr in peers.EnumerateObject())
            {
                total++;
                if (pr.Value.ValueKind == JsonValueKind.Object && pr.Value.TryGetProperty("Online", out var on) && on.ValueKind == JsonValueKind.True) online++;
            }

        // Autenticado = o Tailscale tem a chave deste PC (mesmo desligado, "Stopped", a chave continua guardada)
        bool haveKey = root.TryGetProperty("HaveNodeKey", out var hk) && hk.ValueKind == JsonValueKind.True;
        bool authed = state is "Running" or "Starting" || (state == "Stopped" && haveKey);

        switch (state)
        {
            case "Running" when ip4 != null:
                string who = host != null ? $" ({host})" : "";
                string n = total > 0 ? $" {online} de {total} aparelhos da sua rede estão online." : "";
                if (health.Count > 0)
                    return new(true, true, true, state, ip4, ip6, host, dns, version, health, online, total, 1,
                        $"Tailscale conectado em {ip4}{who}, mas avisa: {health[0]}", authUrl);
                return new(true, true, true, state, ip4, ip6, host, dns, version, health, online, total, 0,
                    $"Tailscale conectado em {ip4}{who}.{n}", authUrl);
            case "Running":
                return new(true, true, true, state, null, ip6, host, dns, version, health, online, total, 1,
                    "O Tailscale está ligado, mas ainda não deu um endereço 100.x a este PC. Espere alguns segundos e confira de novo.", authUrl);
            case "Starting":
                return new(true, true, true, state, ip4, ip6, host, dns, version, health, online, total, 1, "O Tailscale está conectando…", authUrl);
            case "NeedsLogin":
                return new(true, true, false, state, null, null, host, dns, version, health, online, total, 2,
                    win ? "O Tailscale está sem login. Abra o Tailscale (ícone perto do relógio) e entre na mesma conta do celular."
                        : "O Tailscale está sem login. Entre com: sudo tailscale up (e abra o endereço que aparecer), na mesma conta do celular.", authUrl);
            case "NeedsMachineAuth":
                return new(true, true, false, state, null, null, host, dns, version, health, online, total, 2,
                    "Este PC entrou no Tailscale, mas falta aprovar no painel (login.tailscale.com/admin/machines).", authUrl);
            case "Stopped":
                return new(true, true, authed, state, null, null, host, dns, version, health, online, total, 2,
                    win ? "O Tailscale está desligado. Ligue pelo ícone perto do relógio (Conectar)." : "O Tailscale está desligado. Ligue com: sudo tailscale up", authUrl);
            default:
                return new(true, true, authed, state, ip4, ip6, host, dns, version, health, online, total, 1,
                    $"O Tailscale está em um estado que não conheço ({state}).", authUrl);
        }
    }
}
