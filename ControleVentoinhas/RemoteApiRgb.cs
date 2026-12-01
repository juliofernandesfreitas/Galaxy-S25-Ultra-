using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace ControleVentoinhas;

// =====================================================================================
//  Rotas das luzes RGB (3.12): ler e mudar o efeito, a cor, o brilho, quais aparelhos a
//  Central controla e quantos LEDs tem cada conector ARGB. Contrato em docs/API-celular.md.
// =====================================================================================

public sealed partial class RemoteServer
{
    static readonly (string Id, string Label)[] RgbTempSources =
    {
        (TempIds.Max, "A maior (processador ou placa de vídeo)"), (TempIds.Cpu, "Processador"), (TempIds.Gpu, "Placa de vídeo"),
    };

    void MapRgbApi(WebApplication app)
    {
        app.MapGet("/api/rgb", () => Api(async () => Ok(await OnUi(RgbJson))));
        app.MapPost("/api/rgb", (HttpRequest req) => Api(async () =>
        {
            var b = await Body(req);
            return Ok(await OnUi(() => { RgbSettings(b); return RgbJson(); }));
        }));
        app.MapPost("/api/rgb/device", (HttpRequest req) => Api(async () =>
        {
            var b = await Body(req);
            string key = StrOf(b, "device") ?? throw Bad("Falta \"device\" (a chave do aparelho).");
            bool on = Bool(b, "included") ?? throw Bad("Falta \"included\" (true ou false).");
            return Ok(await OnUi(() =>
            {
                var ex = _cfg.Rgb.Excluded;
                ex.RemoveAll(k => k == key);
                if (!on) ex.Add(key);
                _host.RgbChanged();
                return RgbJson();
            }));
        }));
        app.MapPost("/api/rgb/zone", (HttpRequest req) => Api(async () =>
        {
            var b = await Body(req);
            string key = StrOf(b, "device") ?? throw Bad("Falta \"device\" (a chave do aparelho).");
            int zone = (int)(Num(b, "zone", 0, 4096) ?? throw Bad("Falta \"zone\"."));
            int leds = (int)(Num(b, "leds", 0, 4096) ?? throw Bad("Falta \"leds\"."));
            var rgb = _host.Rgb ?? throw Conflict("Este PC não tem o controle de RGB.");
            string? err = await rgb.ResizeZone(key, zone, leds).WaitAsync(TimeSpan.FromSeconds(8));
            if (err != null) throw Conflict(err);
            return Ok(await OnUi(RgbJson));
        }));
        app.MapPost("/api/rgb/reconnect", () => Api(async () =>
        {
            if (_host.Rgb is { } rgb) await rgb.Reconnect().WaitAsync(TimeSpan.FromSeconds(5));
            return Ok(await OnUi(RgbJson));
        }));
        app.MapPost("/api/rgb/armoury/stop", () => Api(async () =>
        {
            string? err = await Task.Run(ArmouryCrate.StopLighting);
            if (err != null) throw Conflict(err);
            if (_host.Rgb is { } rgb) await rgb.Reconnect().WaitAsync(TimeSpan.FromSeconds(5));
            return Ok(await OnUi(RgbJson));
        }));
    }

    /// <summary>Muda as preferências de RGB (só os campos que vieram). Chamar na thread da interface.</summary>
    void RgbSettings(JsonElement b)
    {
        var p = _cfg.Rgb;
        var n = p.Clone();
        if (Bool(b, "enabled") is bool en) n.Enabled = en;
        if (Has(b, "effect", out var ev) && ev.ValueKind != JsonValueKind.Null)
            n.Effect = RgbNames.Parse(Str(ev)) ?? throw Bad("\"effect\" precisa ser Free, Off, Static, Breathing, Temperature ou Wave.");
        if (StrOf(b, "color") is string col)
            n.Color = (RgbColor.Parse(col) ?? throw Bad("\"color\" precisa ser uma cor no formato #RRGGBB.")).Hex;
        if (Num(b, "brightness", 0, 100) is float br) n.Brightness = (int)MathF.Round(br);
        if (Num(b, "speed", 0, 100) is float sp) n.Speed = (int)MathF.Round(sp);
        if (StrOf(b, "tempSource") is string ts)
        {
            if (!RgbTempSources.Any(x => x.Id == ts) && _hw.FindTemp(ts) == null) throw Bad("Essa temperatura não existe neste PC.");
            n.TempSource = ts;
        }
        if (Bool(b, "alertFlash") is bool af) n.AlertFlash = af;
        if (Bool(b, "nightOff") is bool no) n.NightOff = no;
        if (StrOf(b, "nightFrom") is string nf)
            n.NightFrom = PowerPrefs.TryTime(nf, out var a) ? $"{a:hh\\:mm}" : throw Bad("\"nightFrom\" precisa ser um horário HH:mm.");
        if (StrOf(b, "nightTo") is string nt)
            n.NightTo = PowerPrefs.TryTime(nt, out var c) ? $"{c:hh\\:mm}" : throw Bad("\"nightTo\" precisa ser um horário HH:mm.");
        if (n.NightOff && n.NightFrom == n.NightTo) throw Bad("O começo e o fim da noite precisam ser horários diferentes.");
        if (Bool(b, "caseMirror") is bool cm) n.CaseMirror = cm;
        if (Bool(b, "startOpenRgb") is bool so) n.StartOpenRgb = so;
        if (StrOf(b, "host") is string host)
        {
            host = host.Trim();
            if (host.Length == 0 || host.Length > 100 || host.Any(ch => char.IsWhiteSpace(ch) || char.IsControl(ch))) throw Bad("Endereço do OpenRGB inválido.");
            n.Host = host;
        }
        if (Num(b, "port", 1, 65535) is float port) n.Port = (int)port;
        if (Has(b, "openRgbPath", out var pv))
        {
            string? path = pv.ValueKind == JsonValueKind.Null ? null : Str(pv)?.Trim();
            if (!string.IsNullOrEmpty(path) && !File.Exists(path)) throw Bad("Não achei esse arquivo do OpenRGB.");
            n.OpenRgbPath = string.IsNullOrEmpty(path) ? null : path;
        }
        n.EnsureDefaults();
        _cfg.Rgb = n;
        _host.RgbChanged();
    }

    object RgbJson()
    {
        var p = _cfg.Rgb;
        var st = _host.Rgb?.Status ?? RgbStatus.Off;
        return new
        {
            enabled = p.Enabled,
            effect = p.Effect.ToString(),
            color = p.Color,
            brightness = p.Brightness,
            speed = p.Speed,
            tempSource = p.TempSource,
            alertFlash = p.AlertFlash,
            nightOff = p.NightOff,
            nightFrom = p.NightFrom,
            nightTo = p.NightTo,
            caseMirror = p.CaseMirror,
            startOpenRgb = p.StartOpenRgb,
            host = p.Host,
            port = p.Port,
            openRgbPath = st.OpenRgbPath ?? p.OpenRgbPath,
            state = st.State,
            message = st.Message,
            controlling = st.Controlling,
            protocol = st.Protocol,
            temp = st.Temp,
            alertNow = st.AlertNow,
            nightNow = st.NightNow,
            live = st.Live,
            armouryRunning = st.ArmouryRunning,
            windows = OperatingSystem.IsWindows(),
            devices = st.Devices.Select(d => new
            {
                key = d.Key, name = d.Name, type = d.Type, included = d.Included, leds = d.Leds, mode = d.Mode,
                zones = d.Zones.Select(z => new { index = z.Index, name = z.Name, leds = z.Leds, min = z.Min, max = z.Max }),
            }),
            effects = RgbNames.Effects.Select(e => new { id = e.Effect.ToString(), name = e.Name, hint = e.Hint }),
            presets = RgbNames.Presets.Select(x => new { name = x.Name, color = x.Hex }),
            tempSources = RgbTempSources.Select(x => new { id = x.Id, label = x.Label }),
        };
    }
}
