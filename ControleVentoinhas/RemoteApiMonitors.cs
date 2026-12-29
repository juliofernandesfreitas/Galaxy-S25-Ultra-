using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace ControleVentoinhas;

// =====================================================================================
//  Controle do monitor por DDC/CI (3.30): brilho, contraste, volume, entrada de vídeo e energia do monitor.
//  Contrato em docs/API-celular.md.
// =====================================================================================

public sealed partial class RemoteServer
{
    /// <summary>
    /// Quanto a rota espera a procura de monitores (no Linux o ddcutil leva segundos) antes de responder "procurando".
    /// O app do celular desiste de uma resposta em 6 s: a lista toda (procura + leituras) precisa sair antes disso.
    /// </summary>
    const int MonitorScanWaitMs = 3000, MonitorListBudgetMs = 5000;

    void MapMonitorsApi(WebApplication app)
    {
        app.MapGet("/api/monitors", (HttpRequest req) => Api(async () =>
        {
            bool fresh = req.Query["fresh"].FirstOrDefault() is "1" or "true";
            var clock = System.Diagnostics.Stopwatch.StartNew();
            IResult Searching(string why) => Ok(new { scanning = true, supported = false, backend = MonitorBackend.Name, reason = why, screenOffSupported = MonitorBackend.ScreenPowerSupported, monitors = Array.Empty<object>() });
            var scanTask = MonitorHub.ScanAsync(fresh);
            if (await Task.WhenAny(scanTask, Task.Delay(MonitorScanWaitMs)) != scanTask) return Searching("Procurando os monitores. Pergunte de novo em alguns segundos.");
            var scan = await scanTask;
            var readTask = Task.Run(() => scan.Monitors.Select(m => MonitorHub.Read(m)).ToList());
            if (await Task.WhenAny(readTask, Task.Delay(Math.Max(500, MonitorListBudgetMs - (int)clock.ElapsedMilliseconds))) != readTask)
            {
                _ = readTask.ContinueWith(t => { _ = t.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
                return Searching("Lendo os monitores. Pergunte de novo em alguns segundos.");
            }
            return Ok(MonitorsJson(scan, await readTask));
        }));

        app.MapGet("/api/monitors/{id}", (string id) => Api(async () =>
        {
            var e = await FindMonitor(id);
            return Ok(MonitorJson(await Task.Run(() => MonitorHub.Read(e))));
        }));

        // Muda o que vier (qualquer combinação): brilho, contraste e volume em 0..100; input (número ou nome); power "on"/"off".
        app.MapPost("/api/monitors/{id}", (string id, HttpRequest req) => Api(async () =>
        {
            var ctx = req.HttpContext;
            var b = await Body(req);
            var c = new MonitorChange
            {
                Brightness = Pct(b, "brightness"), Contrast = Pct(b, "contrast"), Volume = Pct(b, "volume"),
                Confirm = Bool(b, "confirm") == true, Force = Bool(b, "force") == true,
            };
            if (Has(b, "input", out var iv) && iv.ValueKind != JsonValueKind.Null)
            {
                int? code = iv.ValueKind == JsonValueKind.Number && NumOf(iv) is double d && d >= 0 && d <= 255 && d == Math.Floor(d) ? (int)d : MonitorModel.InputFromName(Str(iv));
                c.Input = code ?? throw Bad("\"input\" precisa ser o código da entrada (ex.: 17) ou o nome (ex.: \"HDMI-1\").");
            }
            if (Has(b, "power", out var pv) && pv.ValueKind != JsonValueKind.Null) c.Power = Str(pv) ?? throw Bad("\"power\" precisa ser \"on\" ou \"off\".");
            var e = await FindMonitor(id);
            var v = await Task.Run(() => MonitorHub.Apply(e, c));
            if (c.Input is int inp) Audit(ctx, $"Monitor {e.Name}: entrada trocada para {MonitorModel.InputName(inp)}", null, 1);
            if (c.Power != null) Audit(ctx, $"Monitor {e.Name}: " + (c.Power.Equals("off", StringComparison.OrdinalIgnoreCase) ? "tela desligada pelo DDC/CI" : "tela ligada pelo DDC/CI"), null, c.Power.Equals("off", StringComparison.OrdinalIgnoreCase) ? 2 : 1);
            return Ok(MonitorJson(v));
        }));

        // Apagar/acender as telas pelo Windows (volta com qualquer mexida no mouse; não depende do DDC/CI do monitor)
        app.MapPost("/api/monitors/screen", (HttpRequest req) => Api(async () =>
        {
            var ctx = req.HttpContext;
            var b = await Body(req);
            string? state = StrOf(b, "state")?.ToLowerInvariant();
            if (state is not ("on" or "off")) throw Bad("\"state\" precisa ser \"on\" ou \"off\".");
            if (!MonitorBackend.ScreenPowerSupported) throw Conflict("Apagar só a tela funciona no Windows. Use a energia do monitor: POST /api/monitors/{id} com {\"power\":\"off\",\"confirm\":true}.");
            string? err = await Task.Run(() => MonitorBackend.ScreenPower(state == "on"));
            if (err != null) throw Conflict("Não consegui mexer na tela: " + err);
            Audit(ctx, state == "off" ? "Telas apagadas" : "Telas acesas", "Pelo Windows (volta com o mouse ou o teclado).", state == "off" ? 1 : 0);
            return Ok(new { state, supported = true });
        }));
    }

    static int? Pct(JsonElement b, string name) => Num(b, name, 0, 100) is float f ? (int)Math.Round(f, MidpointRounding.AwayFromZero) : null;

    async Task<MonitorEntry> FindMonitor(string id)
    {
        var task = MonitorHub.ScanAsync(false);
        if (await Task.WhenAny(task, Task.Delay(MonitorScanWaitMs)) != task) throw Conflict("Ainda procurando os monitores. Tente de novo em alguns segundos.");
        var scan = await task;
        if (!scan.Supported) throw Conflict(scan.Reason ?? "Nenhum monitor com DDC/CI.");
        return scan.Monitors.FirstOrDefault(m => m.Id.Equals(id, StringComparison.OrdinalIgnoreCase))
            ?? throw NotFound("Esse monitor não está mais na lista. Peça a lista de novo (GET /api/monitors?fresh=1).");
    }

    static object MonitorsJson(MonitorScan scan, List<MonitorView> views) => new
    {
        scanning = false,
        supported = scan.Supported,
        backend = scan.Backend,
        reason = scan.Reason,
        screenOffSupported = MonitorBackend.ScreenPowerSupported,
        invalid = scan.Invalid,
        monitors = views.Select(MonitorJson),
        checkedAt = Iso(scan.At),
    };

    static object MonitorJson(MonitorView v)
    {
        var m = v.Entry;
        object? Cont(int code) => v.Values.TryGetValue(code, out var r) && r.Max > 0
            ? new { value = MonitorModel.ToPercent(r.Current, r.Max), raw = r.Current, max = r.Max } : null;
        return new
        {
            id = m.Id,
            name = m.Name,
            manufacturer = m.Raw.Mfg,
            model = m.Raw.Model,
            connector = m.Raw.Connector,
            primary = m.Raw.Primary,
            ok = v.Ok,
            error = v.Error,
            settling = v.Settling,
            brightness = Cont(Vcp.Brightness),
            contrast = Cont(Vcp.Contrast),
            volume = Cont(Vcp.Volume),
            input = v.Values.TryGetValue(Vcp.Input, out var i)
                ? new
                {
                    value = i.Current,
                    name = MonitorModel.InputName(i.Current),
                    optionsKnown = v.InputOptionsKnown,
                    options = v.InputOptions.Select(o => new { value = o.Value, name = o.Name }).ToList(),
                }
                : null,
            power = v.Values.TryGetValue(Vcp.Power, out var p) ? new { state = MonitorModel.PowerName(p.Current), raw = p.Current } : null,
        };
    }
}
