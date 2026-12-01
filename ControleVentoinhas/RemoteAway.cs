using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace ControleVentoinhas;

// =====================================================================================
//  Celular fora de casa (dados móveis ou o Wi‑Fi de outro lugar) pelo Tailscale.
//  O PC e o celular entram na mesma rede particular do Tailscale (WireGuard, criptografada de ponta a ponta)
//  e o celular chega no endereço 100.x deste PC sem abrir porta no roteador (funciona com o CGNAT da operadora).
//  O PC não fica aberto na internet: o servidor só aceita esse caminho quando a conexão chega pela placa do
//  Tailscale (vinda de outro aparelho do Tailscale para o endereço do Tailscale deste PC), e o pareamento
//  (token) continua exigido igual. Rotas: GET /api/remote e POST /api/remote {"away":true|false}.
// =====================================================================================

/// <summary>Tailscale neste PC. O programa não fala com o Tailscale: só olha as placas de rede e onde ele instala.</summary>
/// <param name="Installed">Instalado (ou rodando).</param>
/// <param name="Running">Ligado e com conta: a placa do Tailscale tem um endereço 100.x.</param>
public sealed record TailscaleState(bool Installed, bool Running, string? Ip, string? Ipv6);

public static class Tailnet
{
    public const string DownloadWindows = "https://tailscale.com/download/windows";
    public const string DownloadLinux = "https://tailscale.com/download/linux";
    public static string Download => OperatingSystem.IsWindows() ? DownloadWindows : DownloadLinux;

    /// <summary>Endereços do Tailscale: 100.64.0.0/10 (IPv4) e fd7a:115c:a1e0::/48 (IPv6).</summary>
    public static bool InRange(IPAddress? address)
    {
        if (address == null) return false;
        var ip = address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
        var b = ip.GetAddressBytes();
        return ip.AddressFamily switch
        {
            AddressFamily.InterNetwork => b[0] == 100 && (b[1] & 0xC0) == 64,
            AddressFamily.InterNetworkV6 => b[0] == 0xfd && b[1] == 0x7a && b[2] == 0x11 && b[3] == 0x5c && b[4] == 0xa1 && b[5] == 0xe0,
            _ => false,
        };
    }

    static readonly object Gate = new();
    static TailscaleState? _state;
    static HashSet<IPAddress> _local = new();
    static long _at = long.MinValue / 2;

    /// <summary>Estado atual (olha as placas de novo a cada 5 s no máximo, ou na hora com <paramref name="fresh"/>).</summary>
    public static TailscaleState State(bool fresh = false)
    {
        lock (Gate)
        {
            long now = Environment.TickCount64;
            if (fresh || _state == null || now - _at > 5000)
            {
                (_state, _local) = Detect();
                _at = now;
            }
            return _state;
        }
    }

    /// <summary>
    /// A conexão chegou pelo Tailscale: de um aparelho do Tailscale (100.x) para o endereço do Tailscale deste PC.
    /// Um endereço 100.x numa placa que não é a do Tailscale (CGNAT da operadora direto no PC) não vale.
    /// </summary>
    public static bool IsTailnetConnection(IPAddress? remote, IPAddress? local)
    {
        if (!InRange(remote) || !InRange(local)) return false;
        var l = local!.IsIPv4MappedToIPv6 ? local.MapToIPv4() : local;
        State();
        lock (Gate)
        {
            if (_local.Contains(l)) return true;
            // O Tailscale pode ter acabado de ligar (ou trocado de endereço): olha de novo, no máximo 1 vez por segundo
            if (Environment.TickCount64 - _at < 1000) return false;
        }
        State(fresh: true);
        lock (Gate) return _local.Contains(l);
    }

    static (TailscaleState, HashSet<IPAddress>) Detect()
    {
        var local = new HashSet<IPAddress>();
        string? v4 = null, v6 = null;
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (!IsTailscale(ni)) continue;
                foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                {
                    var ip = ua.Address;
                    if (!InRange(ip)) continue;
                    local.Add(ip);
                    if (ip.AddressFamily == AddressFamily.InterNetwork) v4 ??= ip.ToString();
                    else v6 ??= ip.ToString();
                }
            }
        }
        catch { }
        bool running = local.Count > 0;
        return (new TailscaleState(running || Installed(), running, v4, v6), local);
    }

    /// <summary>Windows: placa "Tailscale" ("Tailscale Tunnel"). Linux: "tailscale0".</summary>
    static bool IsTailscale(NetworkInterface ni)
    {
        try
        {
            return ni.Name.Contains("tailscale", StringComparison.OrdinalIgnoreCase)
                   || ni.Description.Contains("tailscale", StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    static bool Installed()
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                foreach (var pf in new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 })
                {
                    string dir = Path.Combine(Environment.GetFolderPath(pf), "Tailscale");
                    if (File.Exists(Path.Combine(dir, "tailscale-ipn.exe")) || File.Exists(Path.Combine(dir, "tailscale.exe"))) return true;
                }
                return false;
            }
            return new[] { "/usr/bin/tailscale", "/usr/sbin/tailscaled", "/usr/bin/tailscaled", "/usr/local/bin/tailscale", "/snap/bin/tailscale" }
                .Any(File.Exists);
        }
        catch { return false; }
    }

    /// <summary>Texto curto para a tela do PC (Windows e Linux).</summary>
    public static (string Text, int Level) Describe(bool allowed, bool serverOn, TailscaleState ts)
    {
        // Level: 0 neutro, 1 bom, 2 atenção
        if (!allowed) return ("Desligado: o celular só conecta no Wi‑Fi de casa.", 0);
        if (!serverOn) return ("Ligue \"Permitir controlar pelo celular\" para usar também fora de casa.", 0);
        if (ts.Running)
            return ($"Pronto: pelo Tailscale o celular acha este PC em {ts.Ip ?? ts.Ipv6} (dados móveis ou outro Wi‑Fi). " +
                    "No celular, deixe o Tailscale ligado com a mesma conta.", 1);
        if (ts.Installed)
            return ("O Tailscale está instalado, mas desligado ou sem conta neste PC. Abra o Tailscale e entre na sua conta " +
                    "(a mesma do celular).", 2);
        return ("Para usar pelos dados móveis: instale o Tailscale (grátis) neste PC e no celular e entre com a mesma conta " +
                "nos dois (pode ser a do Google). Não precisa abrir porta no roteador.", 0);
    }
}

public sealed partial class RemoteServer
{
    const string FirewallAwayRule = "Central do PC (celular fora de casa)";

    /// <summary>Cópia de <see cref="AppConfig.RemoteAway"/> para os pedidos (que não rodam na thread da interface).</summary>
    volatile bool _away;

    /// <summary>O celular pode conectar fora de casa, pelo Tailscale.</summary>
    public bool AwayAllowed => _cfg.RemoteAway;

    /// <summary>Quem pode falar com o servidor: a rede de casa e, com "fora de casa" ligado, o Tailscale.</summary>
    bool IsAllowedPeer(ConnectionInfo c) =>
        IsLocalNetwork(c.RemoteIpAddress) || (_away && Tailnet.IsTailnetConnection(c.RemoteIpAddress, c.LocalIpAddress));

    /// <summary>Por onde o pedido chegou: "local" (o próprio PC), "tailscale" ou "lan".</summary>
    static string Via(ConnectionInfo c)
    {
        var ip = Normalize(c.RemoteIpAddress);
        if (IPAddress.IsLoopback(ip)) return "local";
        return Tailnet.InRange(ip) ? "tailscale" : "lan";
    }

    /// <summary>Liga ou desliga o acesso fora de casa (thread da interface): salva e acerta o firewall do Windows.</summary>
    public void SetAway(bool on)
    {
        _away = on;
        if (_cfg.RemoteAway == on) return;
        _cfg.RemoteAway = on;
        _save();
        // Desligou: quem está conectado pelo Tailscale cai agora (não só nas próximas conexões)
        if (!on) foreach (var c in _clients.Keys) if (c.ViaTailscale) c.Abort();
        if (IsRunning && !LoopbackOnly)
        {
            int port = Port;
            _ = Task.Run(() => OpenFirewall(port, on));
        }
        RaiseChanged();
    }

    void MapAway(WebApplication app)
    {
        // (HttpRequest, não HttpContext: com HttpContext o lambda vira RequestDelegate e a resposta sai vazia)
        app.MapGet("/api/remote", (HttpRequest req) => Api(async () => Ok(await OnUi(() => AwayJson(req.HttpContext.Connection)))));
        app.MapPost("/api/remote", (HttpRequest req) => Api(async () =>
        {
            var b = await Body(req);
            bool away = Bool(b, "away") ?? throw Bad("Mande {\"away\": true ou false}.");
            var c = req.HttpContext.Connection;
            return Ok(await OnUi(() => { SetAway(away); return AwayJson(c); }));
        }));
    }

    object AwayJson(ConnectionInfo c)
    {
        var ts = Tailnet.State(fresh: true);
        return new
        {
            away = _cfg.RemoteAway,
            via = Via(c),
            port = Port,
            tailscale = new { installed = ts.Installed, running = ts.Running, ip = ts.Ip, ipv6 = ts.Ipv6 },
        };
    }
}
