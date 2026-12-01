using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace ControleVentoinhas;

// =====================================================================================
//  Rotas da linha do tempo de eventos (3.13): lista, um evento completo (com o trecho do
//  gráfico e os programas), apagar tudo e as opções. Contrato em docs/API-celular.md.
// =====================================================================================

public sealed partial class RemoteServer
{
    /// <summary>A linha do tempo (o programa liga depois de criar o servidor).</summary>
    public EventTimeline? Timeline { get; set; }
    /// <summary>O medidor de FPS (a linha do tempo divide com o modo jogo do celular).</summary>
    public FpsMonitor Fps => _fps;

    EventTimeline Tl => Timeline ?? throw Conflict("A linha do tempo ainda está abrindo.");

    void MapTimelineApi(WebApplication app)
    {
        // ?days=7 &limit=300 &filter=problems|temp|fps|erro|sistema &since=<rev> (só o que mudou depois)
        app.MapGet("/api/timeline", (HttpRequest req) => Api(async () =>
        {
            int days = Math.Clamp(QueryInt(req, "days") ?? 7, 1, 365);
            int limit = Math.Clamp(QueryInt(req, "limit") ?? 400, 1, 2000);
            string? filter = req.Query["filter"].FirstOrDefault();
            long since = long.TryParse(req.Query["since"].FirstOrDefault(), out var s) ? s : 0;
            string? epoch = req.Query["epoch"].FirstOrDefault();
            return Ok(await OnUi(() => TimelineJson(days, limit, filter, since, epoch)));
        }));
        app.MapGet("/api/timeline/{id:long}", (long id) => Api(async () =>
            Ok(await OnUi(() => (object)(Tl.Find(id) ?? throw NotFound("Evento não encontrado."))))));
        app.MapDelete("/api/timeline", () => Api(async () => Ok(await OnUi(() => { Tl.Clear(); return TimelineJson(7, 400, null, 0, null); }))));
        app.MapPost("/api/timeline/settings", (HttpRequest req) => Api(async () =>
        {
            var b = await Body(req);
            bool? on = Bool(b, "enabled"), fps = Bool(b, "measureFps");
            float? keep = Num(b, "keepDays", 1, 365);
            bool hasCpu = Has(b, "hotCpu", out _), hasGpu = Has(b, "hotGpu", out _);
            float? cpu = Num(b, "hotCpu", 40, 110), gpu = Num(b, "hotGpu", 40, 110);
            return Ok(await OnUi(() =>
            {
                var p = _cfg.Timeline;
                if (on != null) p.Enabled = on.Value;
                if (fps != null) p.MeasureFps = fps.Value;
                if (keep != null) p.KeepDays = (int)keep.Value;
                if (hasCpu) p.HotCpu = cpu;
                if (hasGpu) p.HotGpu = gpu;
                _save();
                Tl.PrefsChanged();
                return TimelineJson(7, 400, null, 0, null);
            }));
        }));
    }

    object TimelineSettings() => new
    {
        _cfg.Timeline.Enabled, _cfg.Timeline.MeasureFps, _cfg.Timeline.KeepDays, _cfg.Timeline.HotCpu, _cfg.Timeline.HotGpu,
        autoHot = _cfg.SafetyTemp - 10,
    };

    object TimelineJson(int days, int limit, string? filter, long since, string? epoch)
    {
        var t = Tl;
        var from = DateTime.Now.AddDays(-days);
        bool delta = since > 0 && epoch == t.Epoch;
        var all = t.Events.Where(e => e.At >= from).ToList();
        var counts = new
        {
            all = all.Count, problems = all.Count(e => e.Level > 0),
            temp = all.Count(e => TimelineKinds.Matches(e, TimelineKinds.GroupTemp)),
            fps = all.Count(e => TimelineKinds.Matches(e, TimelineKinds.GroupFps)),
            erro = all.Count(e => TimelineKinds.Matches(e, TimelineKinds.GroupErr)),
            sistema = all.Count(e => TimelineKinds.Matches(e, TimelineKinds.GroupSys)),
        };
        var list = all.Where(e => TimelineKinds.Matches(e, filter) && (!delta || e.Rev > since))
            .OrderByDescending(e => e.At).Take(limit).Select(Lite).ToList();
        return new
        {
            epoch = t.Epoch, version = t.Version, delta,
            fps = new { available = t.FpsSupported && _cfg.Timeline.MeasureFps, reason = t.FpsProblem },
            settings = TimelineSettings(), counts, events = list,
        };
    }

    /// <summary>Evento sem o trecho do gráfico (a lista fica leve); os programas vão só os 3 primeiros.</summary>
    static TimelineEvent Lite(TimelineEvent e) => new()
    {
        Id = e.Id, At = e.At, Seconds = e.Seconds, Kind = e.Kind, Level = e.Level, Title = e.Title, Detail = e.Detail, Count = e.Count,
        Open = e.Open, Game = e.Game, App = e.App, State = e.State, Rev = e.Rev,
        Procs = e.Procs?.Take(3).ToList(),
    };

    /// <summary>Marcas para o gráfico: posição de cada evento nos valores devolvidos por /api/history.</summary>
    object[] HistoryMarks(int count, int bucket)
    {
        if (Timeline is not { } t || count <= 0) return Array.Empty<object>();
        var h = _host.History;
        int interval = Math.Max(100, _cfg.IntervalMs);
        var last = h.LastTime;
        if (last == default) return Array.Empty<object>();
        int n = count / bucket;
        var from = last.AddMilliseconds(-(double)count * interval);
        var res = new List<object>();
        foreach (var e in t.Marks(from))
        {
            double a = count - 1 - (last - e.At).TotalMilliseconds / interval;
            double b = e.Open ? count - 1 : count - 1 - (last - e.End).TotalMilliseconds / interval;
            int i = (int)Math.Clamp(Math.Floor(a / bucket), 0, n - 1), j = (int)Math.Clamp(Math.Floor(b / bucket), i, n - 1);
            res.Add(new { id = e.Id, kind = e.Kind, level = e.Level, title = e.Title, i, j });
        }
        return res.ToArray();
    }
}
