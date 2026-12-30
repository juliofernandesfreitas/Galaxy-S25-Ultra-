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
            var readTask = MonitorHub.ReadAllAsync(scan);
            if (await Task.WhenAny(readTask, Task.Delay(Math.Max(500, MonitorListBudgetMs - (int)clock.ElapsedMilliseconds))) != readTask)
            {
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
            // mode: valor do modo de imagem (0xDC); extras: {"E2": 3} (recurso do fabricante → valor)
            if (Has(b, "mode", out var mv) && mv.ValueKind == JsonValueKind.Number && NumOf(mv) is double md && md >= 0 && md <= 255 && md == Math.Floor(md)) c.Extras[Vcp.DisplayMode] = (int)md;
            else if (Has(b, "mode", out mv) && mv.ValueKind != JsonValueKind.Null) throw Bad("\"mode\" precisa ser o número do modo de imagem (veja mode.options).");
            if (Has(b, "extras", out var ev) && ev.ValueKind == JsonValueKind.Object)
                foreach (var prop in ev.EnumerateObject())
                {
                    int? code = MonitorModel.ParseCode(prop.Name);
                    if (code is not int cd || cd != Vcp.DisplayMode && (cd < Vcp.VendorFirst || cd > Vcp.VendorLast)) throw Bad($"\"extras\": o recurso \"{prop.Name}\" não é um código do fabricante (E0 a FF) nem DC.");
                    if (prop.Value.ValueKind != JsonValueKind.Number || NumOf(prop.Value) is not double xd || xd < 0 || xd > 65535 || xd != Math.Floor(xd)) throw Bad($"\"extras\": o valor de \"{prop.Name}\" precisa ser um número inteiro.");
                    c.Extras[cd] = (int)xd;
                }
            var e = await FindMonitor(id);
            // Nomes dados pela pessoa: {"labels": {"E2": "Tempo de resposta", "DC:03": "Cinema"}}; texto vazio apaga.
            if (Has(b, "labels", out var lv) && lv.ValueKind == JsonValueKind.Object)
            {
                var upd = new List<(string, string?)>();
                foreach (var prop in lv.EnumerateObject())
                {
                    var parts = prop.Name.Split(':', 2);
                    int? code = MonitorModel.ParseCode(parts[0]);
                    int? val = parts.Length == 2 ? MonitorModel.ParseCode(parts[1]) : null;
                    if (code is not int cd || cd != Vcp.DisplayMode && (cd < Vcp.VendorFirst || cd > Vcp.VendorLast) || parts.Length == 2 && val == null)
                        throw Bad($"\"labels\": a chave \"{prop.Name}\" não vale. Use o código (E2) ou código:valor (DC:03).");
                    string key = cd.ToString("X2") + (val is int vv ? ":" + vv.ToString("X2") : "");
                    string? text = prop.Value.ValueKind == JsonValueKind.String ? prop.Value.GetString()?.Trim() : null;
                    if (text is { Length: > 40 }) throw Bad("\"labels\": nome com mais de 40 letras.");
                    upd.Add((e.Id + ":" + key, text));
                }
                await OnUi(() => { foreach (var (k, t) in upd) { if (string.IsNullOrEmpty(t)) _cfg.MonitorLabels.Remove(k); else _cfg.MonitorLabels[k] = t; } _save(); return 0; });
            }
            MonitorView v;
            if (c.HasChange) v = await Task.Run(() => MonitorHub.Apply(e, c));
            else if (Has(b, "labels", out _)) v = await Task.Run(() => MonitorHub.Read(e));
            else v = await Task.Run(() => MonitorHub.Apply(e, c));
            if (c.Extras.Count > 0) Audit(ctx, $"Monitor {e.Name}: " + string.Join(", ", c.Extras.Select(x => x.Key == Vcp.DisplayMode ? "modo de imagem → " + MonitorModel.ModeName(x.Value) : $"ajuste 0x{x.Key:X2} → {x.Value}")), null, 1);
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

    object MonitorsJson(MonitorScan scan, List<MonitorView> views) => new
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

    string? MonLabel(string monId, string key) => _cfg.MonitorLabels.TryGetValue(monId + ":" + key, out var l) && !string.IsNullOrWhiteSpace(l) ? l : null;

    object MonitorJson(MonitorView v)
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
            // Modo de imagem (0xDC) e ajustes do fabricante (0xE0..0xFF): a Central não sabe o que os códigos do fabricante fazem.
            // "label" é o nome que a pessoa deu (POST labels); sem ele o app mostra o código.
            mode = v.Extras.Any(x => x.Code == Vcp.DisplayMode) && v.Extras.First(x => x.Code == Vcp.DisplayMode) is { Reading: var mr, Options: var mo }
                ? new
                {
                    value = mr.Current,
                    name = MonLabel(m.Id, "DC:" + mr.Current.ToString("X2")) ?? MonitorModel.ModeName(mr.Current),
                    optionsKnown = mo.Count > 0,
                    options = mo.Select(o => new { value = o, name = MonLabel(m.Id, "DC:" + o.ToString("X2")) ?? MonitorModel.ModeName(o) }).ToList(),
                }
                : null,
            extras = v.Extras.Where(x => x.Code != Vcp.DisplayMode).Select(x => new
            {
                code = x.Code.ToString("X2"),
                label = MonLabel(m.Id, x.Code.ToString("X2")),
                value = x.Reading.Current,
                max = x.Reading.Max,
                options = x.Options,
            }).ToList(),
            power = v.Values.TryGetValue(Vcp.Power, out var p) ? new { state = MonitorModel.PowerName(p.Current), raw = p.Current } : null,
        };
    }
}
