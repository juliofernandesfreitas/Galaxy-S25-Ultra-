using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace ControleVentoinhas;

// =====================================================================================
//  Rotas para o celular ter tudo o que o PC tem: energia, gráficos, sessões, sensores,
//  curvas das ventoinhas, overclock, configurações e o assistente de IA.
//  Tudo o que lê ou muda a configuração roda na thread da interface (OnUi), como os
//  comandos antigos. Contrato em docs/API-celular.md.
// =====================================================================================

public sealed partial class RemoteServer
{
    /// <summary>Erro de validação: vira {"error":"..."} com o código.</summary>
    sealed class ApiException(int code, string message) : Exception(message)
    {
        public int Code { get; } = code;
    }

    static ApiException Bad(string msg) => new(400, msg);
    static ApiException NotFound(string msg) => new(404, msg);
    static ApiException Conflict(string msg) => new(409, msg);

    static IResult Ok(object o) => Results.Json(o, Json);
    static IResult Accepted(object o) => Results.Json(o, Json, statusCode: 202);

    static async Task<IResult> Api(Func<Task<IResult>> f)
    {
        try { return await f(); }
        catch (ApiException e) { return Error(e.Code, e.Message); }
        catch (MonitorException e) { return Error(e.Code, e.Message); }
        catch (Exception e) { return Error(500, "Erro no PC: " + e.Message); }
    }

    void MapApi(WebApplication app)
    {
        // ---------- Energia ----------
        app.MapGet("/api/energy", () => Api(async () => Ok(await OnUi(EnergyJson))));
        app.MapPost("/api/energy/settings", (HttpRequest req) => Api(async () =>
        {
            var b = await Body(req);
            return Ok(await OnUi(() => { EnergySettings(b); return EnergyJson(); }));
        }));
        app.MapPost("/api/energy/flag/check", () => Api(async () => Accepted(await OnUi(() =>
        {
            if (_cfg.Energy.State == null) throw Conflict("Escolha o estado primeiro: a bandeira só entra na conta com o estado.");
            _ = _host.Energy.CheckFlagAsync();
            return EnergyJson();
        }))));
        app.MapPost("/api/energy/ai", () => Api(async () => Accepted(await OnUi(() =>
        {
            NeedAi();
            if (!_host.Energy.AiBusy) _ = _host.Energy.AskAiAsync(_hw);
            return EnergyJson();
        }))));
        // Windows + Linux no mesmo PC: o celular leva o histórico de um sistema para o outro e os dois somam
        app.MapGet("/api/energy/export", () => Api(async () => Ok(await OnUi(() => _host.Energy.Export(ServerId)))));
        app.MapPost("/api/energy/import", (HttpRequest req) => Api(async () =>
        {
            var b = await Body(req);
            EnergyImport e;
            try { e = b.Deserialize<EnergyImport>(Json) ?? throw Bad("Mande o histórico do outro sistema."); }
            catch (JsonException) { throw Bad("Histórico do outro sistema em formato errado."); }
            return Ok(await OnUi(() =>
            {
                if (_host.Energy.Import(ServerId, e) is string err) throw Conflict(err);
                return EnergyJson();
            }));
        }));
        app.MapGet("/api/energy/states", () => Ok(new
        {
            states = TariffTable.States.Select(s => new { uf = s.Uf, name = s.Name, company = s.Company, baseKwh = s.Base, taxesPercent = TariffTable.Taxes(s) }),
            flags = TariffTable.Flags.Select(f => new { id = f.Id, name = f.Name, kwh = f.Kwh }),
        }));

        // ---------- Clima lá fora ----------
        app.MapGet("/api/clima", () => Api(async () => Ok(await OnUi(() => _host.Clima.ToDto()))));
        app.MapPost("/api/clima", (HttpRequest req) => Api(async () =>
        {
            var b = await Body(req);
            return Ok(await OnUi(() => { ClimaSettings(b); return _host.Clima.ToDto(); }));
        }));
        app.MapPost("/api/clima/refresh", () => Api(async () => Accepted(await OnUi(() =>
        {
            if (!_cfg.Clima.Enabled) throw Conflict("Ligue o clima primeiro.");
            _host.Clima.RefreshNow();
            return _host.Clima.ToDto();
        }))));

        // ---------- Gráficos ----------
        app.MapGet("/api/history", (HttpRequest req) => Api(async () =>
        {
            int? minutes = QueryInt(req, "minutes"), points = QueryInt(req, "points");
            return Ok(await OnUi(() => HistoryJson(minutes, points)));
        }));

        // ---------- Sessões ----------
        app.MapGet("/api/sessions", () => Api(async () => Ok(await SessionsJson())));
        app.MapPost("/api/sessions/record", (HttpRequest req) => Api(async () =>
        {
            var b = await Body(req);
            bool on = Bool(b, "on") ?? throw Bad("Mande {\"on\":true} para gravar ou {\"on\":false} para parar.");
            await OnUi(() =>
            {
                var s = _host.Sessions;
                if (on && s.Current == null) s.StartManual();
                else if (!on && s.Current != null) s.Stop();
                return 0;
            });
            return Ok(await SessionsJson());
        }));
        app.MapGet("/api/sessions/{id}/pdf", (string id) => Api(async () =>
        {
            var r = await Task.Run(() => SessionStore.Find(id)) ?? throw NotFound("Sessão não encontrada.");
            string path = SessionPdf.PathFor(r);
            if (!SessionPdf.IsFresh(r))
            {
                var info = await OnUi(() => PdfInfo.From(_cfg, _hw));
                try { path = await SessionPdf.GenerateAsync(r, info); }
                catch (IOException) when (File.Exists(path)) { /* o PDF está aberto no PC: manda a versão anterior */ }
            }
            var bytes = await File.ReadAllBytesAsync(path);
            return Results.Bytes(bytes, "application/pdf", FileName(r, "pdf"));
        }));
        app.MapGet("/api/sessions/{id}/csv", (string id) => Api(async () =>
        {
            var r = await Task.Run(() => SessionStore.Find(id)) ?? throw NotFound("Sessão não encontrada.");
            if (!File.Exists(r.CsvPath)) throw NotFound("O datalog desta sessão não existe mais.");
            byte[] bytes;
            using (var fs = new FileStream(r.CsvPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var ms = new MemoryStream())
            {
                await fs.CopyToAsync(ms);
                bytes = ms.ToArray();
            }
            return Results.Bytes(bytes, "text/csv; charset=utf-8", FileName(r, "csv"));
        }));
        app.MapPost("/api/sessions/{id}/ai", (string id) => Api(async () =>
        {
            var r = await Task.Run(() => SessionStore.Find(id)) ?? throw NotFound("Sessão não encontrada.");
            return Accepted(await OnUi(() =>
            {
                NeedAi();
                var s = _host.Sessions;
                if (!s.AiBusy(r)) _ = s.AskAiAsync(r);
                return SessionJson(r, _cfg.Energy.TariffKwh, s.AiBusy(r), s.AiError(r));
            }));
        }));
        app.MapDelete("/api/sessions/{id}", (string id) => Api(async () =>
        {
            var r = await Task.Run(() => SessionStore.Find(id)) ?? throw NotFound("Sessão não encontrada.");
            await OnUi(() =>
            {
                if (_host.Sessions.AiBusy(r)) throw Conflict("A IA está analisando esta sessão. Espere terminar para apagar.");
                _host.Sessions.Delete(r);
                return 0;
            });
            return Results.NoContent();
        }));

        // ---------- Sensores ----------
        app.MapGet("/api/sensors", () => Api(async () => Ok(await OnUi(SensorsJson))));
        app.MapPost("/api/sensors/{id}", (string id, HttpRequest req) => Api(async () =>
        {
            var b = await Body(req);
            string sid = Uri.UnescapeDataString(id);
            return Ok(await OnUi(() => { SensorSettings(sid, b); return SensorsJson(); }));
        }));

        // ---------- Ventoinhas: curvas e ajustes ----------
        app.MapGet("/api/fans/{id}", (string id) => Api(async () =>
        {
            string fid = Uri.UnescapeDataString(id);
            return Ok(await OnUi(() => FanJson(FindFan(fid))));
        }));
        app.MapPut("/api/fans/{id}/settings", (string id, HttpRequest req) => Api(async () =>
        {
            var b = await Body(req);
            string fid = Uri.UnescapeDataString(id);
            return Ok(await OnUi(() =>
            {
                var fan = FindFan(fid);
                var profile = _cfg.Active;
                var s = ParseFanSettings(b, AppConfig.SettingsIn(profile, fan.Id).Clone());
                profile.Fans[fan.Id] = s;
                _host.FanChanged(fan);
                return FanJson(fan);
            }));
        }));
        app.MapPost("/api/fans/{id}/info", (string id, HttpRequest req) => Api(async () =>
        {
            var b = await Body(req);
            string fid = Uri.UnescapeDataString(id);
            return Ok(await OnUi(() =>
            {
                var fan = FindFan(fid);
                string? name = null;
                if (Has(b, "name", out var nv))
                {
                    name = Str(nv)?.Trim();
                    if (string.IsNullOrEmpty(name) || name.Length > 40) throw Bad("O nome precisa ter de 1 a 40 letras.");
                }
                bool? visible = Bool(b, "visible");
                if (name != null) fan.Info.Name = name;
                if (visible is bool v) fan.Info.Visible = v;
                _host.FanChanged(fan);
                return FanJson(fan);
            }));
        }));
        app.MapGet("/api/presets", () => Ok(new
        {
            presets = CurvePresets.All.Select(p => new { name = p.Name, curve = p.Pts.Select(x => new { temp = x.T, percent = x.P }) }),
        }));

        // ---------- Overclock da placa de vídeo ----------
        app.MapGet("/api/gpuoc", () => Api(async () => Ok(await OnUi(GpuOcJson))));
        app.MapPost("/api/gpuoc/apply", (HttpRequest req) => Api(async () =>
        {
            var b = await Body(req);
            string key = StrOf(b, "key") ?? throw Bad("Mande a chave do perfil: {\"key\":\"geral\"}.");
            return Ok(await OnUi(() =>
            {
                var page = _host.GpuOc ?? throw Conflict("Overclock indisponível neste PC.");
                if (page.RemoteApply(key) is string err) throw Conflict(err);
                Audit(req.HttpContext, "Overclock da GPU aplicado", $"Perfil \"{key}\".");
                return GpuOcJson();
            }));
        }));
        app.MapPost("/api/gpuoc/reset", (HttpRequest req) => Api(async () => Ok(await OnUi(() =>
        {
            _host.GpuOc?.RemoteReset();
            Audit(req.HttpContext, "Overclock da GPU voltou ao padrão", null, 0);
            return GpuOcJson();
        }))));
        app.MapPost("/api/gpuoc/stop", (HttpRequest req) => Api(async () => Ok(await OnUi(() =>
        {
            _host.GpuOc?.RemoteStop();
            Audit(req.HttpContext, "Teste de overclock parado", null, 0);
            return GpuOcJson();
        }))));

        // ---------- Configurações ----------
        app.MapGet("/api/settings", () => Api(async () => Ok(await SettingsJson())));
        app.MapPost("/api/settings", (HttpRequest req) => Api(async () =>
        {
            var b = await Body(req);
            var change = ParseSettings(b);
            string? err = await OnUi(() => _host.ApplySettings(change));
            if (err != null) throw Conflict(err);
            return Ok(await SettingsJson());
        }));

        // ---------- Assistente de IA ----------
        app.MapGet("/api/ai", () => Api(async () => Ok(await OnUi(AiJson))));
        app.MapPost("/api/ai/profile", (HttpRequest req) => Api(async () =>
        {
            var b = await Body(req);
            return Accepted(await OnUi(() => { StartAiProfile(b); return AiJson(); }));
        }));
        app.MapPost("/api/ai/profile/apply", (HttpRequest req) => Api(async () =>
        {
            var b = await Body(req, optional: true);
            return Ok(await OnUi(() => { ApplyAiProfile(b); return BuildStatus(); }));
        }));
        app.MapPost("/api/ai/ask", (HttpRequest req) => Api(async () =>
        {
            var b = await Body(req);
            return Accepted(await OnUi(() => { StartAiAsk(b); return AiJson(); }));
        }));

        // ---------- App do celular (atualização pela rede) ----------
        app.MapGet("/api/app", () => Api(async () => Ok(await Task.Run(AppInfoJson))));
        app.MapGet("/api/app/apk", () =>
        {
            string path = ApkPath;
            if (!File.Exists(path)) return Error(404, "O PC não tem o app do celular para enviar.");
            return Results.File(path, "application/vnd.android.package-archive", "CentralDoPC.apk", enableRangeProcessing: true);
        });

        // ---------- Menu do celular: perfis e ligar/desligar (3.5.1) ----------
        MapMenuApi(app);

        // ---------- Processos: o que pesa no PC e fechar de longe (3.15.0) ----------
        MapProcessApi(app);
        // ---------- Luzes RGB pelo OpenRGB (3.12) ----------
        MapRgbApi(app);
        MapTimelineApi(app);
        MapDiagnosticoApi(app);
        MapSaudeApi(app);
        // ---------- Backup, tela do PC e avisos (3.21) ----------
        MapBackupApi(app);
        // ---------- Aparelhos pareados (3.25) ----------
        MapDevicesApi(app);
        // ---------- Reiniciar no outro sistema (3.26) ----------
        MapBootApi(app);
        MapTailscaleApi(app);
        MapGuestsApi(app);
        MapMonitorsApi(app);
    }

    // ================= JSON: leitura do corpo =================

    static async Task<JsonElement> Body(HttpRequest req, bool optional = false)
    {
        try
        {
            using var doc = await JsonDocument.ParseAsync(req.Body);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) throw Bad("O corpo precisa ser um objeto JSON.");
            return doc.RootElement.Clone();
        }
        catch (JsonException)
        {
            if (optional) return JsonDocument.Parse("{}").RootElement.Clone();
            throw Bad("JSON inválido.");
        }
    }

    static bool Has(JsonElement o, string name, out JsonElement v)
    {
        if (o.ValueKind == JsonValueKind.Object)
            foreach (var p in o.EnumerateObject())
                if (p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) { v = p.Value; return true; }
        v = default;
        return false;
    }

    static string? Str(JsonElement v) => v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    static string? StrOf(JsonElement o, string name) => Has(o, name, out var v) ? Str(v) : null;

    static bool? Bool(JsonElement o, string name)
    {
        if (!Has(o, name, out var v) || v.ValueKind == JsonValueKind.Null) return null;
        return v.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => throw Bad($"\"{name}\" precisa ser true ou false."),
        };
    }

    static double? NumOf(JsonElement v) => v.ValueKind switch
    {
        JsonValueKind.Number => v.GetDouble(),
        JsonValueKind.String when double.TryParse(v.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) => d,
        _ => null,
    };

    /// <summary>Número opcional dentro da faixa (null = não veio). Fora da faixa: 400 com a faixa.</summary>
    static float? Num(JsonElement o, string name, double min, double max)
    {
        if (!Has(o, name, out var v) || v.ValueKind == JsonValueKind.Null) return null;
        if (NumOf(v) is not double d || !double.IsFinite(d)) throw Bad($"\"{name}\" precisa ser um número.");
        if (d < min || d > max) throw Bad($"\"{name}\" precisa ficar entre {min.ToString(CultureInfo.InvariantCulture)} e {max.ToString(CultureInfo.InvariantCulture)}.");
        return (float)d;
    }

    static int? QueryInt(HttpRequest req, string name) =>
        int.TryParse(req.Query[name].FirstOrDefault(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : null;

    static string? Iso(DateTime? d) => d?.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture);
    static double R(double v, int digits = 1) => double.IsFinite(v) ? Math.Round(v, digits) : 0;
    static float? Clean(float? v, int digits = 1) =>
        v is float f && float.IsFinite(f) ? MathF.Round(f, digits) : null;

    static string FileName(SessionReport r, string ext)
    {
        var name = string.Concat(r.Name.Select(c => char.IsLetterOrDigit(c) || c is ' ' or '-' or '_' ? c : '_')).Trim();
        if (name.Length == 0) name = "sessao";
        if (name.Length > 40) name = name[..40];
        return $"{r.Start:yyyy-MM-dd HH-mm} {name}.{ext}";
    }

    void NeedAi()
    {
        if (AiSettings.From(_cfg).Missing is string miss) throw Conflict(miss);
    }

    // ================= Energia =================

    object EnergyJson()
    {
        var t = _host.Energy;
        var p = _cfg.Energy;
        var s = t.Summary();
        var now = t.Now;
        float tariff = p.TariffKwh;
        var st = TariffTable.Find(p.State);
        double K(double wh) => R(wh / 1000, 3);
        double C(double wh) => R(wh / 1000 * tariff, 2);
        double d30 = Math.Max(1, s.TrackedDays30);
        string flag = p.EffectiveFlag;
        return new
        {
            now = t.HasReading ? new
            {
                wallW = R(now.Wall, 0), cpuW = R(now.Cpu), gpuW = t.HasGpu ? R(now.Gpu) : (double?)null, restW = R(now.Rest), lossW = R(now.Loss), monitorW = R(now.Monitor),
                cpuSource = EnergyMath.SourceText(now.CpuSrc), gpuSource = t.HasGpu ? EnergyMath.SourceText(now.GpuSrc) : null, hasGpu = t.HasGpu,
            } : null,
            tariff = new
            {
                kwh = R(p.TariffKwh, 3), state = p.State, stateName = st?.Name, company = st?.Company, baseKwh = st?.Base, taxesPercent = st != null ? TariffTable.Taxes(st) : (float?)null,
                flag, flagName = TariffTable.FlagName(flag), flagKwh = R(p.EffectiveFlagKwh, 5), flagAuto = p.FlagAuto, flagMonth = p.FlagMonth,
                flagNext = p.FlagNext, flagChecked = Iso(p.FlagChecked), flagBusy = t.FlagBusy, flagError = t.FlagError,
            },
            today = new
            {
                kwh = K(s.TodayWh), cost = C(s.TodayWh), onHours = R(s.TodayOnSec / 3600, 2), lightHours = R(s.TodayLightSec / 3600, 2),
                avgW = s.TodayOnSec > 60 ? R(s.TodayWh * 3600 / s.TodayOnSec, 0) : (double?)null, peakW = R(s.TodayPeak, 0),
            },
            month = new
            {
                start = s.PeriodStart.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), end = s.PeriodEnd.AddDays(-1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                kwh = K(s.PeriodWh), cost = C(s.PeriodWh), forecastKwh = K(s.ForecastWh), forecastCost = C(s.ForecastWh), forecastRough = s.ForecastRough, goal = p.MonthlyGoal,
            },
            last30 = new
            {
                kwh = K(s.Last30Wh), cost = C(s.Last30Wh), trackedDays = R(s.TrackedDays30), perDayKwh = K(s.PerDay30Wh), perDayCost = C(s.PerDay30Wh),
                onHoursPerDay = R(s.Last30OnSec / 3600 / d30, 2), lightHoursPerDay = R(s.Last30LightSec / 3600 / d30, 2),
                lightShare = s.Last30Wh > 0 ? R(s.Last30LightWh / s.Last30Wh, 3) : 0, peakW = R(s.Peak30, 0),
            },
            days = t.LastDays(30).Select(d => new
            {
                date = d.Day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), kwh = K(d.Data?.Wh ?? 0), cost = C(d.Data?.Wh ?? 0),
                lightKwh = K(d.Data?.LightWh ?? 0), onHours = R((d.Data?.OnSec ?? 0) / 3600, 2), peakW = R(d.Data?.PeakW ?? 0, 0),
            }),
            games = t.GamesSince(30).Select(g => new
            {
                name = g.Name, sessions = g.Sessions, hours = R(g.Seconds / 3600, 2), kwh = K(g.Wh), cost = C(g.Wh),
                avgW = g.Seconds > 0 ? R(g.Wh * 3600 / g.Seconds, 0) : 0,
            }),
            systems = s.Systems.Select(x => new
            {
                os = x.Os, self = x.Self, monthKwh = K(x.PeriodWh), monthCost = C(x.PeriodWh), todayKwh = K(x.TodayWh),
                last30Kwh = K(x.Last30Wh), last30Cost = C(x.Last30Wh), todayCost = C(x.TodayWh), onHours30 = R(x.OnSec30 / 3600, 1), updated = Iso(x.Updated),
            }),
            tips = EnergyAdvisor.LocalTips(s, p, now, t.HasGpu, _hw.GpuTemp?.Hardware.Name),
            aiTips = t.Data.AiTips, aiTipsAt = Iso(t.Data.AiTipsAt), aiBusy = t.AiBusy, aiError = t.AiError,
            prefs = new
            {
                state = p.State, tariffKwh = R(p.TariffKwh, 3), flagAuto = p.FlagAuto, flag = p.Flag, billingDay = p.BillingDay, monthlyGoal = p.MonthlyGoal,
                restWatts = p.RestWatts, psuEfficiency = p.PsuEfficiency, monitorWatts = p.MonitorWatts, cpuMaxWatts = p.CpuMaxWatts, gpuMaxWatts = p.GpuMaxWatts,
            },
        };
    }

    void ClimaSettings(JsonElement b)
    {
        // Valida tudo antes de mudar qualquer coisa
        bool? enabled = Bool(b, "enabled");
        bool? adjust = Bool(b, "adjustCurves");
        float? threshold = Num(b, "threshold", ClimaService.MinThreshold, ClimaService.MaxThreshold);
        float? maxBoost = Num(b, "maxBoost", 0, ClimaService.MaxBoostLimit);
        var p = _cfg.Clima;
        if (enabled is bool e) p.Enabled = e;
        if (adjust is bool a) p.AdjustCurves = a;
        if (threshold is float t) p.Threshold = MathF.Round(t);
        if (maxBoost is float m) p.MaxBoost = MathF.Round(m);
        _host.ClimaChanged();
    }

    void EnergySettings(JsonElement b)
    {
        var p = _cfg.Energy;
        // Valida tudo antes de mudar qualquer coisa
        bool setState = Has(b, "state", out var sv);
        string? state = null;
        if (setState)
        {
            string? uf = sv.ValueKind == JsonValueKind.Null ? null : Str(sv) ?? throw Bad("\"state\" precisa ser a sigla do estado (ex.: \"MG\") ou null.");
            if (!string.IsNullOrWhiteSpace(uf))
                state = (TariffTable.Find(uf.Trim().ToUpperInvariant()) ?? throw Bad($"Estado \"{uf}\" desconhecido. Use a sigla, como MG ou SP.")).Uf;
        }
        bool? flagAuto = Bool(b, "flagAuto");
        string? flag = null;
        if (Has(b, "flag", out var fv) && fv.ValueKind != JsonValueKind.Null)
        {
            flag = Str(fv)?.Trim().ToLowerInvariant();
            if (TariffTable.FlagName(flag) == null) throw Bad("\"flag\" precisa ser verde, amarela, vermelha1 ou vermelha2.");
        }
        float? tariffKwh = Num(b, "tariffKwh", 0.05, 5);
        float? billingDay = Num(b, "billingDay", 1, 28);
        float? goal = Num(b, "monthlyGoal", 0, 10000);
        float? rest = Num(b, "restWatts", 0, 300);
        float? eff = Num(b, "psuEfficiency", 50, 98);
        float? mon = Num(b, "monitorWatts", 0, 500);
        float? cpuMax = Num(b, "cpuMaxWatts", 10, 400);
        float? gpuMax = Num(b, "gpuMaxWatts", 10, 700);

        string? oldState = p.State;
        bool oldAuto = p.FlagAuto;
        if (setState) p.State = state;
        if (flagAuto is bool fa) p.FlagAuto = fa;
        if (flag != null) p.Flag = flag;
        // Com estado a tarifa é calculada; o valor digitado só vale para "Outro"
        if (tariffKwh is float tk && p.State == null) p.TariffKwh = tk;
        if (billingDay is float bd) p.BillingDay = (int)Math.Round(bd);
        if (goal is float g) p.MonthlyGoal = g;
        if (rest is float r) p.RestWatts = r;
        if (eff is float e) p.PsuEfficiency = e;
        if (mon is float m) p.MonitorWatts = m;
        if (cpuMax is float c) p.CpuMaxWatts = c;
        if (gpuMax is float gm) p.GpuMaxWatts = gm;
        if (billingDay != null || goal != null) _host.Energy.ResetWarnings();
        _host.Energy.ApplyTariff();
        _host.EnergyChanged();
        // Escolheu o estado (ou voltou para automática): consulta a bandeira do mês se ainda não tem
        bool wantsFlag = p.State != null && p.FlagAuto && (p.State != oldState || !oldAuto)
                         && p.FlagMonth != DateTime.Now.ToString("yyyy-MM", CultureInfo.InvariantCulture);
        if (wantsFlag) _ = _host.Energy.CheckFlagAsync();
    }

    // ================= Gráficos =================

    object HistoryJson(int? minutesQ, int? pointsQ)
    {
        var h = _host.History;
        int interval = Math.Max(100, _cfg.IntervalMs);
        int minutes = Math.Clamp(minutesQ ?? _cfg.ChartMinutes, 1, 60);
        int points = Math.Clamp(pointsQ ?? 300, 30, 600);
        int count = Math.Min(Math.Min(minutes * 60000 / interval, h.Count), History.Capacity);
        int bucket = Math.Max(1, (count + points - 1) / points);
        int n = count / bucket * bucket;   // os grupos terminam na leitura mais nova
        var buf = new float[n];
        var series = new List<object>();
        foreach (var (key, label, unit, group) in _host.ChartSeries())
        {
            h.CopyLast(key, buf);
            int digits = group == "rpm" || group == "power" ? 0 : 1;
            var values = new float?[n / bucket];
            for (int i = 0; i < values.Length; i++)
            {
                double sum = 0; int k = 0;
                for (int j = i * bucket; j < (i + 1) * bucket; j++)
                    if (!float.IsNaN(buf[j])) { sum += buf[j]; k++; }
                values[i] = k == 0 ? null : MathF.Round((float)(sum / k), digits);
            }
            series.Add(new { key, label, unit, group, values });
        }
        return new { intervalMs = interval, stepMs = interval * bucket, end = Iso(DateTime.Now), series, events = HistoryMarks(n, bucket) };
    }

    // ================= Sessões =================

    async Task<object> SessionsJson()
    {
        var list = await Task.Run(() => SessionStore.List(30));
        return await OnUi(() =>
        {
            var c = _host.Sessions;
            var rec = c.Current;
            float tariff = _cfg.Energy.TariffKwh;
            return (object)new
            {
                recording = rec == null ? null : new RecordingDto(rec.Name, (int)rec.Seconds),
                autoRecord = _cfg.Datalog.AutoRecord,
                sessions = list.Select(r => SessionJson(r, tariff, c.AiBusy(r), c.AiError(r))).ToList(),
            };
        });
    }

    static object SessionJson(SessionReport r, float tariff, bool aiBusy, string? aiError) => new
    {
        id = SessionStore.IdOf(r), name = r.Name, exe = r.Exe, start = Iso(r.Start), seconds = (int)r.Seconds, duration = r.Duration, profile = r.Profile,
        level = r.Findings.Count == 0 ? 0 : r.Findings.Max(f => f.Level), problems = r.Problems,
        energyWh = r.EnergyWh is float e ? R(e, 1) : (double?)null, avgW = r.AvgW is float a ? R(a, 0) : (double?)null, peakW = r.PeakW is float pk ? R(pk, 0) : (double?)null,
        cost = r.EnergyWh is float ewh && ewh > 0 ? R(ewh / 1000 * tariff, 2) : (double?)null,
        stats = r.Stats.Select(s => new { label = s.Label, avg = R(s.Avg), max = R(s.Max), unit = s.Unit }),
        findings = r.Findings.Select(f => new { level = f.Level, title = f.Title, detail = f.Detail }),
        aiText = r.AiText, aiBusy, aiError, hasPdf = File.Exists(SessionPdf.PathFor(r)),
    };

    // ================= Sensores =================

    object SensorsJson()
    {
        var snap = _hw.Latest;
        var list = _hw.Temps.Where(t => t.Sensor != null && !t.IsLimit).Select(t =>
        {
            _cfg.Sensors.TryGetValue(t.Id, out var p);
            return new
            {
                id = t.Id, label = t.Label.TrimStart('★', ' '), defaultLabel = t.DefaultLabel, group = SensorsPage.GroupName(t.Sensor!.Hardware),
                value = Clean(snap.Temps.GetValueOrDefault(t.Id)),
                inChart = p?.InChart ?? _hw.DefaultChartTemps.Contains(t), alertTemp = p?.AlertTemp, alertFull = p?.AlertFullSpeed ?? false,
                hidden = p?.Hidden ?? false, alertActive = snap.AlertsActive.Contains(t.Id),
            };
        }).ToList();
        return new { sensors = list };
    }

    void SensorSettings(string id, JsonElement b)
    {
        var src = _hw.FindTemp(id);
        if (src?.Sensor == null || src.IsLimit) throw NotFound("Sensor não encontrado.");
        bool setName = Has(b, "name", out var nv);
        string? name = null;
        if (setName && nv.ValueKind != JsonValueKind.Null)
        {
            name = (Str(nv) ?? throw Bad("\"name\" precisa ser um texto ou null.")).Trim();
            if (name.Length > 40) throw Bad("O nome pode ter até 40 letras.");
            if (name.Length == 0) name = null;
        }
        bool? inChart = Bool(b, "inChart");
        bool setAlert = Has(b, "alertTemp", out _);
        float? alert = Num(b, "alertTemp", 40, 120);
        bool? full = Bool(b, "alertFull");
        bool? hidden = Bool(b, "hidden");

        if (!_cfg.Sensors.TryGetValue(id, out var p)) _cfg.Sensors[id] = p = new SensorPrefs();
        bool def = _hw.DefaultChartTemps.Contains(src);
        if (setName) p.Name = name;
        if (inChart is bool ic) p.InChart = ic == def ? null : ic;
        if (setAlert) p.AlertTemp = alert is float a ? MathF.Round(a) : null;
        if (full is bool f) p.AlertFullSpeed = f;
        if (hidden is bool hd)
        {
            p.Hidden = hd;
            // Como no PC: escondido sai do gráfico
            if (hd && (p.InChart ?? def)) p.InChart = def ? false : null;
        }
        // Tira entradas vazias para o config.json não crescer à toa (igual à aba Sensores)
        if (p.Name == null && p.InChart == null && p.AlertTemp == null && !p.AlertFullSpeed && !p.Hidden) _cfg.Sensors.Remove(id);
        _host.SensorsChanged();
    }

    // ================= Ventoinhas =================

    FanChannel FindFan(string id) => _hw.Fans.FirstOrDefault(f => f.Id == id) ?? throw NotFound("Ventoinha não encontrada.");

    object FanJson(FanChannel fan)
    {
        var r = _hw.Latest.Fans.FirstOrDefault(x => x.Id == fan.Id);
        var s = _cfg.Settings(fan.Id);
        var cal = fan.Info.Calibration;
        return new
        {
            id = fan.Id, name = fan.Info.Name, visible = fan.Info.Visible, isGpu = fan.IsGpu, profile = _cfg.ActiveProfile,
            rpm = Clean(r?.Rpm, 0), applied = Clean(r?.Applied), controlPercent = Clean(r?.ControlPercent, 0), status = r?.Status, calibrated = cal != null, maxRpm = cal?.MaxRpm,
            stopPercent = cal?.StopPercent, hwMinPercent = MathF.Ceiling(fan.HwMin),
            settings = s,
            sources = _hw.Temps.Where(t => (!t.IsLimit && !_cfg.SensorHidden(t.Id)) || s.AllCurves().Any(c => c.TempSource == t.Id))
                .Select(t => new { id = t.Id, label = t.Label.TrimStart('★', ' ') }),
        };
    }

    /// <summary>Junta o que veio do celular com os ajustes atuais e confere tudo (as mesmas faixas da tela do PC).</summary>
    FanSettings ParseFanSettings(JsonElement b, FanSettings s)
    {
        if (Has(b, "mode", out var mv))
        {
            if (!TryMode(Str(mv), out var mode)) throw Bad("Modo inválido. Use Auto, Manual ou Curva.");
            s.Mode = mode;
        }
        if (Num(b, "manualPercent", 0, 100) is float mp) s.ManualPercent = Math.Max(mp, AppConfig.MinManualPercent);
        if (Has(b, "tempSource", out var tv)) s.TempSource = Source(Str(tv));
        if (Has(b, "curve", out var cv)) s.Curve = Curve(cv, "curve");
        if (Num(b, "minPercent", 0, 100) is float mn) s.MinPercent = mn;
        if (Num(b, "maxPercent", 0, 100) is float mx) s.MaxPercent = mx;
        if (Num(b, "rampUp", 0.5, 100) is float ru) s.RampUp = ru;
        if (Num(b, "rampDown", 0.5, 100) is float rd) s.RampDown = rd;
        if (Num(b, "hysteresis", 0, 15) is float hy) s.Hysteresis = hy;
        if (Num(b, "smoothingSec", 0, 30) is float sm) s.SmoothingSec = sm;
        if (Has(b, "zeroRpmBelow", out var zv))
        {
            if (zv.ValueKind == JsonValueKind.Null) s.ZeroRpmBelow = null;
            else s.ZeroRpmBelow = Num(b, "zeroRpmBelow", 25, 70);
        }
        if (Has(b, "extraCurves", out var ev))
        {
            if (ev.ValueKind != JsonValueKind.Array) throw Bad("\"extraCurves\" precisa ser uma lista.");
            var extra = new List<SourceCurve>();
            foreach (var e in ev.EnumerateArray())
            {
                if (e.ValueKind != JsonValueKind.Object) throw Bad("Cada curva extra precisa de tempSource e curve.");
                if (!Has(e, "curve", out var ec)) throw Bad("Cada curva extra precisa de \"curve\".");
                extra.Add(new SourceCurve { TempSource = Source(StrOf(e, "tempSource")), Curve = Curve(ec, "extraCurves.curve") });
            }
            if (extra.Count > 3) throw Bad("No máximo 3 curvas extras por ventoinha.");
            s.ExtraCurves = extra;
        }
        if (s.MinPercent > s.MaxPercent) throw Bad("A velocidade mínima não pode passar da máxima.");
        return s;
    }

    string Source(string? id)
    {
        if (string.IsNullOrEmpty(id)) throw Bad("Falta a temperatura que a curva segue (tempSource).");
        var t = _hw.FindTemp(id);
        if (t == null || t.IsLimit) throw Bad($"Temperatura \"{id}\" não existe neste PC.");
        return t.Id;
    }

    static List<CurvePoint> Curve(JsonElement v, string name)
    {
        if (v.ValueKind != JsonValueKind.Array) throw Bad($"\"{name}\" precisa ser uma lista de pontos.");
        var pts = new List<CurvePoint>();
        foreach (var e in v.EnumerateArray())
        {
            float? t = Has(e, "temp", out var tv) ? (float?)NumOf(tv) : null;
            float? p = Has(e, "percent", out var pv) ? (float?)NumOf(pv) : null;
            if (t is not float temp || p is not float pct || !float.IsFinite(temp) || !float.IsFinite(pct)) throw Bad("Cada ponto precisa de temp e percent.");
            if (temp < 0 || temp > 110) throw Bad("A temperatura dos pontos precisa ficar entre 0 e 110 °C.");
            if (pct < 0 || pct > 100) throw Bad("A velocidade dos pontos precisa ficar entre 0 e 100%.");
            pts.Add(new CurvePoint(MathF.Round(temp, 1), MathF.Round(pct, 1)));
        }
        if (pts.Count < 2 || pts.Count > 12) throw Bad("Cada curva precisa ter de 2 a 12 pontos.");
        pts.Sort((a, b) => a.Temp.CompareTo(b.Temp));
        for (int i = 1; i < pts.Count; i++)
            if (pts[i].Temp - pts[i - 1].Temp < 1) throw Bad("Dois pontos da curva estão na mesma temperatura.");
        return pts;
    }

    // ================= Overclock =================

    object GpuOcJson()
    {
        var page = _host.GpuOc;
        var t = page?.Tuner;
        if (page == null || t == null)
            return new { available = false, why = page?.Why ?? "Overclock indisponível.", gpu = _hw.GpuTemp?.Hardware.Name };
        var cur = t.Current;
        var guard = GpuOcGuard.Read();
        string phase = guard?.Phase ?? "padrao";
        var test = page.RunningTest;
        bool running = test != null && test.State is GpuOcTest.Phase.Running or GpuOcTest.Phase.WaitingLoad;
        var live = t.Read();
        static object? Set(GpuOcSettings? s) => s == null ? null : new { coreMhz = s.CoreOffset, memMhz = s.MemOffset, powerPercent = s.PowerPercent };
        return new
        {
            available = true, why = string.IsNullOrEmpty(page.Why) ? null : page.Why, gpu = t.Name, driver = t.Driver, risksAccepted = page.Prefs.RisksAccepted,
            current = new { coreMhz = cur.CoreOffset, memMhz = cur.MemOffset, powerPercent = cur.PowerPercent, stock = cur.IsStock },
            phase, activeKey = phase == "padrao" ? null : guard?.Key, autoKey = page.AutoKey,
            testRunning = running,
            testText = running ? $"Passo {test!.StepIndex + 1} de {test.StepCount}: {test.Testing} · {test.Message}" : null,
            testStep = running ? test!.StepIndex + 1 : (int?)null, testSteps = running ? test!.StepCount : (int?)null,
            testProgress = running ? MathF.Round(test!.Progress, 1) : (float?)null,
            testWaitingLoad = running && test!.State == GpuOcTest.Phase.WaitingLoad,
            limits = new
            {
                coreMin = t.CanCore ? Math.Max(t.CoreRange.Min, GpuOc.MinCore) : (int?)null, coreMax = t.CanCore ? Math.Min(t.CoreRange.Max, GpuOc.MaxCore) : (int?)null,
                memMin = t.CanMem ? t.MemRange.Min : (int?)null, memMax = t.CanMem ? Math.Min(t.MemRange.Max, GpuOc.MaxMem) : (int?)null,
                powerMin = t.CanPower ? Math.Max(t.PowerRange.Min, GpuOc.MinPowerPercent) : (int?)null, powerMax = t.CanPower ? Math.Min(t.PowerRange.Max, GpuOc.MaxPowerPercent) : (int?)null,
            },
            live = new { tempC = Clean(live.TempC, 0), coreMhz = Clean(live.CoreMHz, 0), memMhz = Clean(live.MemMHz, 0), powerW = Clean(live.PowerW), utilPct = Clean(live.UtilPct, 0) },
            profiles = page.Prefs.Profiles.Where(p => p.Gpu == t.Name).OrderByDescending(p => p.Updated).Select(p => new
            {
                key = p.Key, name = p.Name, priority = p.Priority, status = p.Status, suspect = p.Suspect,
                stable = Set(p.Stable), target = Set(p.Target), updated = Iso(p.Updated),
                canApply = p.Stable is { IsStock: false } && !p.Suspect,
            }),
        };
    }

    // ================= Configurações =================

    async Task<object> SettingsJson()
    {
        bool? auto = await Task.Run(() => { try { return (bool?)Autostart.IsEnabled(); } catch { return null; } });
        return await OnUi(() =>
        {
            var ai = AiSettings.From(_cfg);
            return (object)new
            {
                intervalMs = _cfg.IntervalMs, safetyTemp = _cfg.SafetyTemp, safetyHysteresis = _cfg.SafetyHysteresis, chartMinutes = _cfg.ChartMinutes,
                showHidden = _cfg.ShowHidden, notifyHighTemp = _cfg.NotifyHighTemp, notifyFanStop = _cfg.NotifyFanStop, theme = _cfg.Theme,
                autostart = auto, aiProvider = ai.Provider.ToString(), aiName = ai.Display, aiConfigured = ai.Missing == null,
                restartNeeded = _cfg.Theme != _host.ThemeAtStart,
                cpuShown = CpuChoice.Normalize(_cfg.CpuShown), cpuOffset = _cfg.CpuOffset, cpuShownNames = CpuChoice.Names,
                cpuOptions = CpuOptions(),
            };
        });
    }

    static readonly int[] IntervalChoices = { 250, 500, 1000, 2000, 3000 };
    static readonly int[] ChartChoices = { 1, 5, 10, 30, 60 };

    static SettingsChange ParseSettings(JsonElement b)
    {
        int? interval = Num(b, "intervalMs", 250, 3000) is float iv ? (int)iv : null;
        if (interval is int i && !IntervalChoices.Contains(i)) throw Bad("\"intervalMs\" precisa ser 250, 500, 1000, 2000 ou 3000.");
        int? chart = Num(b, "chartMinutes", 1, 60) is float cm ? (int)cm : null;
        if (chart is int c && !ChartChoices.Contains(c)) throw Bad("\"chartMinutes\" precisa ser 1, 5, 10, 30 ou 60.");
        ThemeMode? theme = null;
        if (Has(b, "theme", out var tv) && tv.ValueKind != JsonValueKind.Null)
        {
            if (!Enum.TryParse(Str(tv), true, out ThemeMode tm) || !Enum.IsDefined(tm)) throw Bad("\"theme\" precisa ser Sistema, Claro ou Escuro.");
            theme = tm;
        }
        string? cpuShown = null;
        if (Has(b, "cpuShown", out var cv) && cv.ValueKind != JsonValueKind.Null)
        {
            cpuShown = Str(cv)?.ToLowerInvariant();
            if (cpuShown == null || Array.IndexOf(CpuChoice.All, cpuShown) < 0) throw Bad("\"cpuShown\" precisa ser tctl, ccd ou socket.");
        }
        return new SettingsChange(interval, Num(b, "safetyTemp", 60, 100) is float st ? MathF.Round(st) : null,
            Num(b, "safetyHysteresis", 2, 20) is float sh ? MathF.Round(sh) : null, chart, Bool(b, "showHidden"),
            Bool(b, "notifyHighTemp"), Bool(b, "notifyFanStop"), theme, Bool(b, "autostart"), cpuShown, Num(b, "cpuOffset", -30, 30) is float co ? MathF.Round(co, 1) : null);
    }

    /// <summary>Temperatura de agora em cada opção da CPU (para a pessoa comparar com o Armoury Crate).</summary>
    object CpuOptions()
    {
        static double? R(float? v) => v is float f && !float.IsNaN(f) ? Math.Round(f, 1) : null;
        // Os sensores de verdade (sem o "cai no Tctl" da tela): opção que a placa não tem vem com value null.
        return new[]
        {
            new { id = CpuChoice.Tctl, name = "Tctl", value = R(_hw.CpuTemp?.Value) },
            new { id = CpuChoice.Ccd, name = "CCD1", value = R(_hw.CpuCcd?.Value) },
            new { id = CpuChoice.Socket, name = "Soquete", value = R(_hw.CpuSocket?.Value) },
        };
    }

    // ================= Assistente de IA =================

    sealed class AiJob
    {
        public string Kind = "";          // profile | ask
        public bool Busy;
        public string? Request;          // a atividade ou a pergunta
        public string? Text, Error;
        public DateTime? At;
        public string? Name;
        public AiProfileBuilder.Proposal? Proposal;
        public bool Applied;
    }

    AiJob? _ai;

    static readonly Dictionary<string, (string Text, string Name)> AiUses = new(StringComparer.OrdinalIgnoreCase)
    {
        ["jogar"] = ("Vou jogar jogos pesados por algumas horas.", "Jogos"),
        ["trabalhar"] = ("Vou trabalhar com navegador e planilhas.", "Trabalho"),
        ["renderizar"] = ("Vou renderizar vídeo, a CPU vai ficar em 100% por muito tempo.", "Renderização"),
        ["noite"] = ("Vou deixar o PC ligado à noite baixando arquivos.", "Noite"),
    };

    object AiJson()
    {
        var j = _ai;
        var ai = AiSettings.From(_cfg);
        return new
        {
            configured = ai.Missing == null, aiName = ai.Display, missing = ai.Missing,
            kind = j?.Kind, busy = j?.Busy ?? false, request = j?.Request, text = j?.Text, at = Iso(j?.At), error = j?.Error,
            suggestion = j?.Proposal == null ? null : new
            {
                name = j.Name, explanation = j.Proposal.Explanation, applied = j.Applied,
                fans = j.Proposal.Fans.Select(f => new { id = f.FanId, name = f.Name, summary = FanSummary(f.Settings), reason = f.Reason, settings = f.Settings }),
            },
        };
    }

    string FanSummary(FanSettings s) => s.Mode switch
    {
        FanMode.Manual => $"Manual · {s.ManualPercent:0}%",
        FanMode.Curva => "Curva seguindo " + string.Join(" + ", s.AllCurves().Select(c => _hw.TempLabel(c.TempSource).TrimStart('★', ' ')))
                         + (s.ZeroRpmBelow is float z ? $" · para abaixo de {z:0} °C" : ""),
        _ => "Automático (BIOS)",
    };

    void StartAiProfile(JsonElement b)
    {
        var ai = AiSettings.From(_cfg);
        if (ai.Missing is string miss) throw Conflict(miss);
        if (_ai is { Busy: true }) throw Conflict("A IA ainda está pensando no pedido anterior.");
        string? use = StrOf(b, "use"), activity = StrOf(b, "activity")?.Trim();
        string defName = "Celular";
        if (!string.IsNullOrEmpty(use))
        {
            if (!AiUses.TryGetValue(use.Trim(), out var u)) throw Bad("\"use\" precisa ser jogar, trabalhar, renderizar ou noite.");
            if (string.IsNullOrEmpty(activity)) activity = u.Text;
            defName = u.Name;
        }
        if (string.IsNullOrEmpty(activity)) throw Bad("Diga o que vai fazer no PC: \"use\" (jogar, trabalhar, renderizar, noite) ou \"activity\" com um texto.");
        if (activity.Length > 500) throw Bad("O texto pode ter até 500 letras.");
        string priority = (StrOf(b, "priority") ?? "equilibrado").Trim().ToLowerInvariant() switch
        {
            "silencioso" or "silencio" or "silêncio" => "silêncio acima de tudo",
            "frio" => "temperaturas baixas acima de tudo (barulho é aceitável)",
            "equilibrado" => "equilíbrio entre silêncio e temperatura",
            _ => throw Bad("\"priority\" precisa ser silencioso, equilibrado ou frio."),
        };
        string name = ProfileName(StrOf(b, "name"), "IA · " + defName);

        var job = new AiJob { Kind = "profile", Busy = true, Request = activity, Name = name };
        _ai = job;
        string ctx = AiProfileBuilder.BuildContext(_cfg, _hw, _host.History, activity, priority);
        _ = RunAi(job, ai, async ct =>
        {
            job.Proposal = await AiProfileBuilder.AskAsync(ai, ctx, _hw.Fans, _hw, ct);
            job.Text = job.Proposal.Explanation;
        });
    }

    void ApplyAiProfile(JsonElement b)
    {
        var job = _ai;
        if (job?.Proposal == null) throw Conflict(job is { Busy: true } ? "A IA ainda está montando o perfil." : "Peça um perfil à IA primeiro.");
        string name = ProfileName(StrOf(b, "name"), job.Name ?? "IA");
        var prof = new Profile { Name = name };
        foreach (var f in job.Proposal.Fans) prof.Fans[f.FanId] = f.Settings.Clone();
        _host.ActivateProfile(prof);
        job.Name = name;
        job.Applied = true;
    }

    static string ProfileName(string? asked, string fallback)
    {
        string name = string.IsNullOrWhiteSpace(asked) ? fallback : asked.Trim();
        if (name.Length > 40) throw Bad("O nome do perfil pode ter até 40 letras.");
        if (name.Equals(AppConfig.BiosProfile, StringComparison.OrdinalIgnoreCase)) throw Bad("Esse nome é do perfil da BIOS. Escolha outro.");
        return name;
    }

    static readonly string AskSystem =
        $"Você é o assistente da Central do PC, um programa do {(OperatingSystem.IsWindows() ? "Windows" : "Linux")} que controla as ventoinhas e mostra temperaturas, consumo de energia e a saúde do PC. " +
        "O usuário pergunta pelo celular ou pela janela do PC. Responda em português do Brasil, de um jeito simples e direto, em até 6 frases curtas, sem markdown. " +
        "Use os dados do PC abaixo quando ajudarem. Se faltar informação, diga o que conferir. Nunca sugira mexer em tensão ou em ajustes perigosos da BIOS.";

    void StartAiAsk(JsonElement b)
    {
        var ai = AiSettings.From(_cfg);
        if (ai.Missing is string miss) throw Conflict(miss);
        if (_ai is { Busy: true }) throw Conflict("A IA ainda está pensando no pedido anterior.");
        string q = StrOf(b, "question")?.Trim() ?? "";
        if (q.Length == 0) throw Bad("Escreva a pergunta: {\"question\":\"...\"}.");
        if (q.Length > 500) throw Bad("A pergunta pode ter até 500 letras.");
        // Uma sugestão de perfil ainda não aplicada continua disponível para "aplicar"
        var keep = _ai is { Proposal: not null, Applied: false } prev ? prev : null;
        var job = new AiJob { Kind = "ask", Busy = true, Request = q, Proposal = keep?.Proposal, Name = keep?.Name };
        _ai = job;
        string user = AskContext() + "\nPergunta: " + q;
        _ = RunAi(job, ai, async ct => job.Text = (await AiClient.AskTextAsync(ai, AskSystem, user, ct)).Trim());
    }

    /// <summary>Resumo do PC para a pergunta livre (só hardware, leituras e ajustes; nada pessoal).</summary>
    string AskContext()
    {
        var snap = _hw.Latest;
        var sb = new StringBuilder();
        sb.AppendLine($"PC: processador {_hw.CpuTemp?.Hardware.Name ?? "?"}, placa de vídeo {_hw.GpuTemp?.Hardware.Name ?? "?"}, placa-mãe {_hw.BoardName}.");
        sb.AppendLine($"Perfil de ventoinhas ativo: {_cfg.ActiveProfile}. Segurança: tudo em 100% acima de {_cfg.SafetyTemp:0} °C." + (snap.SafetyActive ? " A segurança está ativa agora." : ""));
        string T(float? v) => v is float f && float.IsFinite(f) ? $"{f:0} °C" : "?";
        sb.AppendLine($"Agora: CPU {T(snap.Cpu)}, GPU {T(snap.Gpu)}, uso CPU {snap.CpuLoad:0}%, uso GPU {snap.GpuLoad:0}%.");
        foreach (var t in _hw.Temps.Where(t => t.Sensor != null && !t.IsLimit && !_cfg.SensorHidden(t.Id) && snap.Temps.ContainsKey(t.Id)).Take(12))
            sb.AppendLine($"- {t.Label.TrimStart('★', ' ')}: {T(snap.Temps.GetValueOrDefault(t.Id))}");
        foreach (var f in snap.Fans.Where(f => f.Visible))
            sb.AppendLine($"- Ventoinha {f.Name}: {(f.Rpm is float rpm ? $"{rpm:0} RPM" : "sem sensor de rotação")}, {f.Status}");
        if (_host.Energy.HasReading)
        {
            var s = _host.Energy.Summary();
            sb.AppendLine($"Energia (estimativa): {_host.Energy.Now.Wall:0} W agora; {EnergyMath.Kwh(s.PeriodWh)} no mês da conta, previsão {EnergyMath.Kwh(s.ForecastWh)}, tarifa R$ {_cfg.Energy.TariffKwh:0.00}/kWh.");
        }
        foreach (var d in _hw.Disks)
            sb.AppendLine($"- Disco {d.Name}: saúde {d.HealthText}" + (d.LifePercent is float l ? $", vida útil {l:0}%" : "") + (d.WrittenTb is float w ? $", {w:0.0} TB gravados" : ""));
        return sb.ToString();
    }

    /// <summary>Roda o pedido à IA fora da interface e guarda o resultado (ou o erro) no pedido.</summary>
    static async Task RunAi(AiJob job, AiSettings ai, Func<CancellationToken, Task> work)
    {
        try
        {
            using var cts = new CancellationTokenSource(ai.Provider == AiProvider.Local ? TimeSpan.FromMinutes(8) : TimeSpan.FromMinutes(3));
            await Task.Run(() => work(cts.Token));
            job.At = DateTime.Now;
        }
        catch (Exception ex)
        {
            AiClient.LogError(ex, ai);
            job.Error = AiClient.FriendlyError(ex, ai);
        }
        finally { job.Busy = false; }
    }

    // ================= App do celular =================

    static string ApkPath => Path.Combine(AppContext.BaseDirectory, "CentralDoPC.apk");
    sealed record ApkCache(string Key, object Info);
    volatile ApkCache? _apkInfo;

    /// <summary>Versão do APK que está ao lado do programa (CentralDoPC.apk.json, gerado no build do app), com tamanho e SHA-256.</summary>
    object AppInfoJson()
    {
        var fi = new FileInfo(ApkPath);
        if (!fi.Exists) throw NotFound("O PC não tem o app do celular para enviar.");
        string key = $"{fi.Length}:{fi.LastWriteTimeUtc.Ticks}";
        if (_apkInfo is { } cached && cached.Key == key) return cached.Info;
        int? code = null; string? name = null;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(ApkPath + ".json"));
            var root = doc.RootElement;
            if (Has(root, "versionCode", out var vc) && NumOf(vc) is double d) code = (int)d;
            name = StrOf(root, "versionName");
        }
        catch { /* sem o .json: o celular compara só o sha256 */ }
        string sha;
        using (var fs = File.OpenRead(ApkPath)) sha = Convert.ToHexString(SHA256.HashData(fs)).ToLowerInvariant();
        object info = new { versionCode = code, versionName = name, size = fi.Length, sha256 = sha };
        _apkInfo = new ApkCache(key, info);
        return info;
    }
}
