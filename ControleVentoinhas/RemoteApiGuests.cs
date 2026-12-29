using System.Security.Cryptography;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace ControleVentoinhas;

// =====================================================================================
//  Acesso de visita (3.27.0): token temporário (1 h, 4 h ou 24 h), revogável, que só deixa VER o PC e TROCAR O PERFIL.
//  Quem tem o QR da visita não desliga, não troca de sistema, não mexe em curvas, configurações nem aparelhos.
//  O token fica no celular da visita; o PC guarda só o hash (como nos aparelhos pareados). Contrato em docs/API-celular.md.
// =====================================================================================

public sealed partial class RemoteServer
{
    public const int MaxGuests = 20;
    static readonly int[] GuestHours = { 1, 4, 24 };
    readonly System.Threading.Timer _guestSweep;

    /// <summary>Duração real. CENTRALDOPC_GUEST_SECONDS (1 a 3600) encurta para o teste automático.</summary>
    static int GuestSeconds(int hours) =>
        int.TryParse(Environment.GetEnvironmentVariable("CENTRALDOPC_GUEST_SECONDS"), out int t) && t is >= 1 and <= 3600 ? t : hours * 3600;

    /// <summary>O que a visita pode fazer: ver (status, sensores, gráficos, perfis, ventoinha, WebSocket) e trocar o perfil. O resto: 403.</summary>
    static bool GuestAllowed(string method, PathString path)
    {
        string p = (path.Value ?? "").TrimEnd('/');
        if (HttpMethods.IsGet(method))
            return p.Equals("/api/status", StringComparison.OrdinalIgnoreCase)
                || p.Equals("/api/info", StringComparison.OrdinalIgnoreCase)
                || p.Equals("/api/sensors", StringComparison.OrdinalIgnoreCase)
                || p.Equals("/api/history", StringComparison.OrdinalIgnoreCase)
                || p.Equals("/api/profiles", StringComparison.OrdinalIgnoreCase)
                || p.Equals("/api/guests/me", StringComparison.OrdinalIgnoreCase)
                || p.Equals("/ws", StringComparison.OrdinalIgnoreCase)
                || (p.StartsWith("/api/fans/", StringComparison.OrdinalIgnoreCase) && !p.EndsWith("/settings", StringComparison.OrdinalIgnoreCase));
        if (HttpMethods.IsPost(method))
            return p.Equals("/api/profile", StringComparison.OrdinalIgnoreCase) || p.Equals("/api/profile/next", StringComparison.OrdinalIgnoreCase);
        return false;
    }

    void MapGuestsApi(WebApplication app)
    {
        // Quem sou eu: o app da visita usa para mostrar o tempo que falta e esconder o que não pode
        app.MapGet("/api/guests/me", (HttpRequest req) => Api(async () =>
        {
            var me = Caller(req.HttpContext);
            if (me is not { Guest: true }) return Ok(new { guest = false });
            return Ok(new
            {
                guest = true, id = me.Id, name = me.Name, expiresAt = Iso(me.ExpiresAt),
                secondsLeft = me.ExpiresAt is DateTime e ? Math.Max(0, (int)(e - DateTime.Now).TotalSeconds) : 0,
                allowed = new[] { "view", "profile" },
            });
        }));

        app.MapGet("/api/guests", () => Api(async () => Ok(await OnUi(GuestsJson))));

        app.MapPost("/api/guests", (HttpRequest req) => Api(async () =>
        {
            var ctx = req.HttpContext;
            var b = await Body(req);
            int hours = Has(b, "hours", out var hv) && NumOf(hv) is double hd && hd == Math.Floor(hd) && hd is >= 0 and <= 1000 ? (int)hd : 0;
            if (!GuestHours.Contains(hours)) throw Bad("\"hours\" precisa ser 1, 4 ou 24.");
            string name = new string((StrOf(b, "name") ?? "").Where(c => !char.IsControl(c)).ToArray()).Trim();
            if (name.Length == 0) name = "Visita";
            if (name.Length > 40) name = name[..40];

            string token = Base64Url(RandomNumberGenerator.GetBytes(32));
            var dev = await OnUi(() =>
            {
                if (_cfg.RemoteDevices.Count(d => d.Guest) >= MaxGuests) throw Conflict($"Já tem {MaxGuests} visitas ativas. Revogue alguma antes.");
                var d = new RemoteDevice
                {
                    Name = name, TokenHash = Hash(token), PairedAt = DateTime.Now, LastSeen = null, Guest = true,
                    ExpiresAt = DateTime.Now.AddSeconds(GuestSeconds(hours)),
                    Id = Convert.ToHexString(RandomNumberGenerator.GetBytes(6)).ToLowerInvariant(),
                };
                _cfg.RemoteDevices.Add(d);
                _saveNow();
                ReloadTokens();
                RaiseChanged();
                return d;
            });
            Audit(ctx, $"Acesso de visita criado: {name}", $"Vale por {hours} h e só deixa ver o PC e trocar o perfil de ventoinhas.", 2);
            var hosts = GuestHosts();
            return Results.Json(new
            {
                id = dev.Id, name = dev.Name, token, hours, expiresAt = Iso(dev.ExpiresAt),
                hosts, port = Port, link = GuestLink(dev, token, hosts),
            }, Json, statusCode: 201);
        }));

        app.MapDelete("/api/guests/{id}", (string id, HttpRequest req) => Api(async () =>
        {
            var ctx = req.HttpContext;
            string gid = Uri.UnescapeDataString(id).Trim();
            return Ok(await OnUi(() =>
            {
                var d = _cfg.RemoteDevices.FirstOrDefault(x => x.Guest && x.Id == gid) ?? throw NotFound("Essa visita já não existe.");
                string name = d.Name;
                ForgetDevice(gid);
                Audit(ctx, $"Acesso de visita revogado: {name}", null, 1);
                return GuestsJson();
            }));
        }));

        app.MapDelete("/api/guests", (HttpRequest req) => Api(async () =>
        {
            var ctx = req.HttpContext;
            return Ok(await OnUi(() =>
            {
                var ids = _cfg.RemoteDevices.Where(d => d.Guest).Select(d => d.Id).ToList();
                foreach (var gid in ids) ForgetDevice(gid);
                if (ids.Count > 0) Audit(ctx, ids.Count == 1 ? "Acesso de visita revogado" : $"{ids.Count} acessos de visita revogados", null, 1);
                return GuestsJson();
            }));
        }));
    }

    object GuestsJson() => new
    {
        guests = _cfg.RemoteDevices.Where(d => d.Guest && d.ExpiresAt is DateTime ex && ex > DateTime.Now)
            .OrderBy(d => d.ExpiresAt)
            .Select(d => new
            {
                id = d.Id, name = d.Name, createdAt = Iso(d.PairedAt), expiresAt = Iso(d.ExpiresAt),
                secondsLeft = d.ExpiresAt is DateTime e ? Math.Max(0, (int)(e - DateTime.Now).TotalSeconds) : 0,
                lastSeen = Iso(d.LastSeen), lastIp = d.LastIp, online = DeviceOnline(d.Id),
            }).ToList(),
    };

    /// <summary>Endereços para o QR: a rede local e, se o Tailscale está ligado, o 100.x (a visita fora de casa).</summary>
    static List<string> GuestHosts()
    {
        var hosts = LocalAddresses();
        try { if (Tailnet.State().Ip is { Length: > 0 } ts && !hosts.Contains(ts)) hosts.Add(ts); } catch { }
        return hosts;
    }

    /// <summary>cventoinhas://guest?hosts=...&port=5577&token=...&name=PC&id=...&os=Windows&pc=...&exp=1767300000&visit=Visita</summary>
    string GuestLink(RemoteDevice d, string token, List<string> hosts)
    {
        string E(string s) => Uri.EscapeDataString(s);
        long exp = d.ExpiresAt is DateTime e ? new DateTimeOffset(e).ToUnixTimeSeconds() : 0;
        return "cventoinhas://guest?hosts=" + E(string.Join(",", hosts)) + "&port=" + Port + "&token=" + E(token) +
               "&name=" + E(PcName) + "&id=" + E(ServerId) + "&os=" + OsFamily +
               (PcIdentity.Id is { } pc ? "&pc=" + pc : "") + "&exp=" + exp + "&visit=" + E(d.Name);
    }

    /// <summary>A cada 30 s: tira as visitas vencidas e derruba o WebSocket delas.</summary>
    void SweepGuests()
    {
        _ui.Post(_ =>
        {
            try
            {
                var now = DateTime.Now;
                // Visita vencida fica 10 min na lista só para o token dela ainda ouvir "o acesso de visita acabou" (e não "celular não pareado")
                var dead = _cfg.RemoteDevices.Where(d => d.Guest && (d.ExpiresAt is not DateTime e || e <= now.AddMinutes(-10))).Select(d => d.Id).ToList();
                foreach (var id in dead) ForgetDevice(id);
                // Venceu mas ainda está na lista (para a mensagem certa): a conexão aberta cai já, como antes
                var expired = _cfg.RemoteDevices.Where(d => d.Guest && (d.ExpiresAt is not DateTime e2 || e2 <= now)).Select(d => d.Id).ToHashSet();
                foreach (var c in _clients.Keys) if (c.Guest && c.DeviceId != null && expired.Contains(c.DeviceId)) c.Abort();
            }
            catch { }
        }, null);
    }
}
