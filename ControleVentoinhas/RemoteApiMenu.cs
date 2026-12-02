using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace ControleVentoinhas;

// =====================================================================================
//  Menu do celular (3.5.1): perfis (listar, criar, renomear, apagar, troca automática)
//  e ligar/desligar o PC. Contrato em docs/API-celular.md.
// =====================================================================================

public sealed partial class RemoteServer
{
    static readonly string[] BuiltinProfiles = { AppConfig.BiosProfile, "Silencioso", "Equilibrado", "Desempenho" };
    const int MaxProfiles = 20;

    void MapMenuApi(WebApplication app)
    {
        // ---------- Perfis ----------
        app.MapGet("/api/profiles", () => Api(async () => Ok(await OnUi(ProfilesJson))));
        app.MapPost("/api/profiles", (HttpRequest req) => Api(async () =>
        {
            var b = await Body(req);
            return Ok(await OnUi(() => { CreateProfile(b); return ProfilesJson(); }));
        }));
        app.MapPost("/api/profiles/rename", (HttpRequest req) => Api(async () =>
        {
            var b = await Body(req);
            return Ok(await OnUi(() => { RenameProfile(b); return ProfilesJson(); }));
        }));
        app.MapDelete("/api/profiles/{name}", (string name) => Api(async () =>
        {
            string n = Uri.UnescapeDataString(name);
            return Ok(await OnUi(() =>
            {
                var p = FindProfile(n) ?? throw NotFound($"Não existe o perfil \"{n}\".");
                if (IsBuiltin(p.Name)) throw Conflict("Os perfis que vêm com o programa não podem ser apagados (eles voltam sozinhos).");
                if (p.Name == _cfg.ActiveProfile) throw Conflict("Esse é o perfil ativo. Ative outro antes de apagar.");
                _host.DeleteProfile(p);
                return ProfilesJson();
            }));
        }));
        app.MapPost("/api/profiles/auto", (HttpRequest req) => Api(async () =>
        {
            var b = await Body(req);
            return Ok(await OnUi(() => { AutoProfileSettings(b); return ProfilesJson(); }));
        }));

        // ---------- Ligar e desligar ----------
        app.MapGet("/api/power", (HttpRequest req) => Api(async () => Ok(await PowerJson(req.HttpContext))));
        app.MapPost("/api/power", (HttpRequest req) => Api(async () =>
        {
            var ctx = req.HttpContext;
            var b = await Body(req);
            string action = (StrOf(b, "action") ?? "").Trim().ToLowerInvariant();
            if (!PowerControl.Actions.Contains(action))
                throw Bad("\"action\" precisa ser sleep, lock, restart, shutdown ou cancel.");
            await OnUi(() => { _host.Power.Request(action); return 0; });
            Audit(ctx, PowerTitle(action), action == "cancel" ? null : action is "restart" or "shutdown" && _cfg.Power.SkipTimer ? "Sem aviso de 30 s (opção ligada): roda em 2 s." : "O PC mostra um aviso de 30 s antes.", action is "restart" or "shutdown" ? 2 : action == "cancel" ? 0 : 1);
            return Accepted(await PowerJson(ctx));
        }));
        app.MapPost("/api/power/schedule", (HttpRequest req) => Api(async () =>
        {
            var ctx = req.HttpContext;
            var b = await Body(req);
            await OnUi(() => { PowerSchedule(b); return 0; });
            return Ok(await PowerJson(ctx));
        }));
    }

    // ================= Perfis =================

    static bool IsBuiltin(string name) => BuiltinProfiles.Contains(name);

    Profile? FindProfile(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        name = name.Trim();
        return _cfg.Profiles.FirstOrDefault(p => p.Name == name)
            ?? _cfg.Profiles.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Nome novo de perfil: 1 a 40 letras, sem repetir (maiúscula/minúscula não conta).</summary>
    string NewProfileName(string? raw, Profile? renaming = null)
    {
        string name = (raw ?? "").Trim();
        if (name.Length == 0) throw Bad("Escolha um nome para o perfil.");
        if (name.Length > 40) throw Bad("O nome do perfil pode ter no máximo 40 letras.");
        if (name.Any(char.IsControl)) throw Bad("O nome do perfil tem caracteres inválidos.");
        if (_cfg.Profiles.Any(p => p != renaming && p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
            throw Conflict($"Já existe um perfil chamado \"{name}\".");
        return name;
    }

    void CreateProfile(JsonElement b)
    {
        if (_cfg.Profiles.Count >= MaxProfiles) throw Conflict($"Já são {MaxProfiles} perfis. Apague algum antes de criar outro.");
        string name = NewProfileName(StrOf(b, "name"));
        string? from = StrOf(b, "copyFrom");
        var src = from == null ? _cfg.Active : FindProfile(from) ?? throw NotFound($"Não existe o perfil \"{from}\" para copiar.");
        // Copia também o que o perfil de origem ainda não tinha guardado (ventoinhas com o padrão)
        foreach (var f in _hw.Fans) AppConfig.SettingsIn(src, f.Id);
        _host.AddProfile(src.Clone(name));
        if (Bool(b, "activate") == true) _host.SetProfile(name);
    }

    void RenameProfile(JsonElement b)
    {
        string? from = StrOf(b, "from");
        var p = FindProfile(from) ?? throw NotFound($"Não existe o perfil \"{from}\".");
        if (IsBuiltin(p.Name)) throw Conflict("Os perfis que vêm com o programa não podem ser renomeados. Duplique e renomeie a cópia.");
        string to = NewProfileName(StrOf(b, "to"), p);
        if (to != p.Name) _host.RenameProfile(p, to);
    }

    void AutoProfileSettings(JsonElement b)
    {
        // Valida tudo antes de mudar qualquer coisa
        bool? enabled = Bool(b, "enabled");
        bool hasGame = Has(b, "game", out var g), hasNight = Has(b, "night", out var n), hasGames = Has(b, "games", out var gl);
        List<GameProfile>? games = null;
        if (hasGames)
        {
            if (gl.ValueKind != JsonValueKind.Array) throw Bad("\"games\" precisa ser uma lista [{\"exe\",\"name\",\"profile\"}].");
            games = new();
            foreach (var it in gl.EnumerateArray())
            {
                string exe = (StrOf(it, "exe") ?? "").Trim();
                if (exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) exe = exe[..^4];
                if (exe.Length is 0 or > 80 || exe.Any(c => char.IsControl(c) || c is '/' or '\\')) throw Bad("Cada jogo precisa do \"exe\" (nome do programa, sem pasta).");
                var prof = FindProfile(StrOf(it, "profile")) ?? throw Bad($"O perfil do jogo \"{exe}\" não existe.");
                string name = (StrOf(it, "name") ?? "").Trim();
                if (name.Length == 0) name = _cfg.AutoProfile.Seen.FirstOrDefault(x => x.Exe.Equals(exe, StringComparison.OrdinalIgnoreCase))?.Name ?? exe;
                if (name.Length > 60) name = name[..60];
                games.RemoveAll(x => x.Exe.Equals(exe, StringComparison.OrdinalIgnoreCase));
                games.Add(new GameProfile { Exe = exe, Name = name, Profile = prof.Name });
            }
            if (games.Count > AutoProfilePrefs.MaxGames) throw Bad($"No máximo {AutoProfilePrefs.MaxGames} jogos com perfil próprio.");
        }
        string? game = null;
        NightProfile? night = null;
        if (hasGame && g.ValueKind != JsonValueKind.Null)
            game = (FindProfile(Str(g)) ?? throw Bad($"\"game\" precisa ser o nome de um perfil (ou null para não trocar).")).Name;
        if (hasNight && n.ValueKind != JsonValueKind.Null)
        {
            if (n.ValueKind != JsonValueKind.Object) throw Bad("\"night\" precisa ser {\"profile\",\"from\",\"to\"} ou null.");
            var p = FindProfile(StrOf(n, "profile")) ?? throw Bad("\"night.profile\" precisa ser o nome de um perfil.");
            string from = StrOf(n, "from") ?? _cfg.AutoProfile.Night?.From ?? "23:00";
            string to = StrOf(n, "to") ?? _cfg.AutoProfile.Night?.To ?? "07:00";
            if (!PowerPrefs.TryTime(from, out var f)) throw Bad("\"night.from\" precisa ser um horário HH:mm.");
            if (!PowerPrefs.TryTime(to, out var t)) throw Bad("\"night.to\" precisa ser um horário HH:mm.");
            if (f == t) throw Bad("O começo e o fim da noite não podem ser o mesmo horário.");
            night = new NightProfile { Profile = p.Name, From = Hm(f), To = Hm(t) };
        }

        var a = _cfg.AutoProfile;
        if (enabled is bool e) a.Enabled = e;
        if (hasGame) a.Game = game;
        if (hasNight) a.Night = night;
        if (games != null) a.Games = games;
        _host.AutoProfileChanged();
    }

    static string Hm(TimeSpan t) => $"{t.Hours:00}:{t.Minutes:00}";

    object ProfilesJson()
    {
        var a = _cfg.AutoProfile;
        var now = _host.AutoProfileNow;
        return new
        {
            active = _cfg.ActiveProfile,
            profiles = _cfg.Profiles.Select(p => new
            {
                name = p.Name,
                summary = ProfileSummary(p),
                builtin = IsBuiltin(p.Name),
                canRename = !IsBuiltin(p.Name),
                canDelete = !IsBuiltin(p.Name) && p.Name != _cfg.ActiveProfile,
            }),
            auto = new
            {
                enabled = a.Enabled,
                game = a.Game,
                night = a.Night == null ? null : new { profile = a.Night.Profile, from = a.Night.From, to = a.Night.To },
                applied = now.Profile,
                reason = now.Reason,
                // 3.25: perfil de cada jogo e os jogos que o PC já viu abrir (para escolher sem digitar)
                games = a.Games.Select(x => new { exe = x.Exe, name = x.Name, profile = x.Profile }),
                seen = a.Seen.Select(x => new { exe = x.Exe, name = x.Name, profile = a.For(x.Exe)?.Profile }),
            },
        };
    }

    /// <summary>"CPU em curva · 3 ventoinhas em 50% · GPU pela BIOS" (ventoinhas visíveis, agrupadas pelo modo).</summary>
    string ProfileSummary(Profile p)
    {
        var fans = _hw.Latest.Fans.Where(f => f.Visible).ToList();
        if (fans.Count == 0) return p.Name == AppConfig.BiosProfile ? "Tudo pela BIOS" : "";
        static string Desc(FanSettings s) => s.Mode switch
        {
            FanMode.Auto => "pela BIOS",
            FanMode.Manual => $"em {Math.Round(s.ManualPercent):0}%",
            _ => "em curva",
        };
        var items = fans.Select(f => (f.Name, Desc(p.Fans.TryGetValue(f.Id, out var s) ? s : AppConfig.DefaultFor(p.Name, f.IsGpu)))).ToList();
        var groups = items.GroupBy(i => i.Item2).ToList();
        if (groups.Count == 1) return "Tudo " + groups[0].Key;
        var parts = groups.Select(gr => gr.Count() == 1 ? $"{gr.First().Name} {gr.Key}" : $"{gr.Count()} ventoinhas {gr.Key}").ToList();
        return string.Join(" · ", parts.Take(4)) + (parts.Count > 4 ? " · …" : "");
    }

    // ================= Ligar e desligar =================

    void PowerSchedule(JsonElement b)
    {
        bool? skip = Bool(b, "skipIfGame"), idle = Bool(b, "afterIdleNetwork"), skipTimer = Bool(b, "skipTimer");
        bool hasAt = Has(b, "shutdownAt", out var at);
        string? time = null;
        if (hasAt && at.ValueKind != JsonValueKind.Null)
        {
            if (!PowerPrefs.TryTime(Str(at), out var t)) throw Bad("\"shutdownAt\" precisa ser um horário HH:mm (ou null para não desligar).");
            time = Hm(t);
        }
        int? timer = null;
        bool hasTimer = Has(b, "timerMinutes", out var tm);
        if (hasTimer && tm.ValueKind != JsonValueKind.Null)
        {
            if (tm.ValueKind != JsonValueKind.Number || !tm.TryGetInt32(out int m) || m < 1 || m > 24 * 60)
                throw Bad("\"timerMinutes\" precisa ser de 1 a 1440 minutos (ou null para desligar o timer).");
            timer = m;
        }
        if (hasTimer) _host.Power.SetTimer(timer);
        if (hasAt) _cfg.Power.ShutdownAt = time;
        if (skip is bool s) _cfg.Power.SkipIfGame = s;
        if (skipTimer is bool st) _cfg.Power.SkipTimer = st;
        if (idle is bool i) _host.Power.SetAfterIdleNetwork(i);
        _save();
    }

    async Task<object> PowerJson(HttpContext ctx)
    {
        var local = ctx.Connection.LocalIpAddress;
        var nic = await Task.Run(() => PowerControl.Nic(local));
        return await OnUi(() =>
        {
            var pw = _host.Power;
            return (object)new
            {
                uptimeSec = Environment.TickCount64 / 1000,
                os = PowerControl.OsName(),
                name = PcName,
                mac = nic?.Mac,
                broadcast = nic?.Broadcast,
                wired = nic?.Wired,
                adapter = nic?.Adapter,
                gameRunning = _host.Sessions.GameRunning,
                pending = pw.PendingAction == null ? null : new
                {
                    action = pw.PendingAction,
                    at = Iso(pw.PendingAt),
                    secondsLeft = pw.PendingAt is DateTime d ? Math.Max(0, (int)Math.Ceiling((d - DateTime.Now).TotalSeconds)) : 0,
                    reason = pw.PendingReason,
                    target = pw.PendingTarget,              // "linux"/"windows" = reiniciar no outro sistema (3.26)
                    targetLabel = pw.PendingTargetLabel,
                },
                schedule = new
                {
                    shutdownAt = _cfg.Power.ShutdownAt,
                    skipIfGame = _cfg.Power.SkipIfGame,
                    skipTimer = _cfg.Power.SkipTimer,         // 3.27: sem o aviso de 30 s nos comandos
                    afterIdleNetwork = pw.AfterIdleNetwork,
                    timerMinutes = pw.TimerMinutes,
                    timerAt = Iso(pw.TimerAt),
                    timerSecondsLeft = pw.TimerAt is DateTime ta ? Math.Max(0, (int)Math.Ceiling((ta - DateTime.Now).TotalSeconds)) : (int?)null,
                },
                next = ShutdownPlan.Next(pw, _cfg, _host.Sessions.GameRunning),
                network = pw.AfterIdleNetwork ? new { downKBps = pw.DownKBps, idleSec = pw.NetworkIdleSec } : null,
            };
        });
    }
}
