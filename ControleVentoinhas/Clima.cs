using System.Text.Json;

namespace ControleVentoinhas;

// =====================================================================================
//  Clima lá fora (Open-Meteo, grátis e sem chave). O ar que entra no gabinete é o ar do
//  quarto, e num dia de 33 °C em Santa Luzia ele já chega quente: as curvas sobem um
//  pouco para compensar ("reforço"), só no modo Curva e sempre respeitando o máximo.
//  Roda igual no Windows e no serviço do Linux (arquivo ligado no csproj do serviço).
// =====================================================================================

/// <summary>Preferências do clima (config.json → "Clima").</summary>
public class ClimaPrefs
{
    /// <summary>Busca e mostra a temperatura de fora.</summary>
    public bool Enabled { get; set; } = true;
    /// <summary>Nos dias quentes, sobe as curvas das ventoinhas.</summary>
    public bool AdjustCurves { get; set; } = true;
    /// <summary>A partir desta temperatura lá fora (°C) as curvas começam a subir.</summary>
    public float Threshold { get; set; } = 28;
    /// <summary>Quanto as curvas sobem no máximo (pontos de %), alcançado 8 °C acima do limite.</summary>
    public float MaxBoost { get; set; } = 15;
    public string City { get; set; } = "Santa Luzia/MG";
    public double Latitude { get; set; } = -19.7697;
    public double Longitude { get; set; } = -43.8514;

    public void EnsureDefaults()
    {
        Threshold = Math.Clamp(float.IsFinite(Threshold) ? Threshold : 28, ClimaService.MinThreshold, ClimaService.MaxThreshold);
        MaxBoost = Math.Clamp(float.IsFinite(MaxBoost) ? MaxBoost : 15, 0, ClimaService.MaxBoostLimit);
        if (string.IsNullOrWhiteSpace(City)) City = "Santa Luzia/MG";
        if (!double.IsFinite(Latitude) || Math.Abs(Latitude) > 90 || !double.IsFinite(Longitude) || Math.Abs(Longitude) > 180)
        { Latitude = -19.7697; Longitude = -43.8514; }
    }
}

/// <summary>Leitura do tempo lá fora.</summary>
public sealed record ClimaReading(float Temp, float? Apparent, float? Humidity, int Code, bool IsDay,
    float? TodayMax, float? TodayMin, DateTime When)
{
    public string Description => ClimaService.Describe(Code);
}

/// <summary>Clima para o celular e a janela do Linux (dentro do status e em /api/clima).</summary>
public sealed record ClimaDto(bool Enabled, bool AdjustCurves, float Threshold, float MaxBoost, string City,
    float? Temp, float? Apparent, float? Humidity, int? Code, string? Description, bool? IsDay,
    float? TodayMax, float? TodayMin, DateTime? When, float Boost, bool Hot, string? Error);

public sealed class ClimaService : IDisposable
{
    public const float MinThreshold = 18, MaxThreshold = 40, MaxBoostLimit = 30;
    /// <summary>Graus acima do limite em que o reforço chega ao máximo.</summary>
    public const float Span = 8;

    static readonly TimeSpan Every = TimeSpan.FromMinutes(15), Retry = TimeSpan.FromMinutes(5), Stale = TimeSpan.FromHours(3);

    readonly AppConfig _cfg;
    readonly HardwareService? _hw;
    readonly CancellationTokenSource _stop = new();
    readonly SemaphoreSlim _wake = new(0);
    Task? _loop;

    /// <summary>Última leitura boa (null = ainda nenhuma).</summary>
    public ClimaReading? Last { get; private set; }
    /// <summary>Erro da última tentativa (null = deu certo).</summary>
    public string? Error { get; private set; }
    /// <summary>Reforço aplicado agora nas curvas (pontos de %).</summary>
    public float Boost { get; private set; }
    /// <summary>Leitura nova, erro ou reforço mudou. Vem de outra thread.</summary>
    public event Action? Changed;

    /// <summary>Para testes: troca a busca na internet.</summary>
    public Func<ClimaPrefs, CancellationToken, Task<ClimaReading>> Fetch { get; set; } = FetchAsync;

    public ClimaService(AppConfig cfg, HardwareService? hw)
    {
        _cfg = cfg; _hw = hw;
    }

    public void Start() => _loop ??= Task.Run(LoopAsync);

    /// <summary>Busca de novo agora (mudou a cidade, ligou a chave).</summary>
    public void RefreshNow() { if (_wake.CurrentCount == 0) _wake.Release(); }

    /// <summary>As preferências mudaram: recalcula o reforço na hora e busca se acabou de ligar.</summary>
    public void PrefsChanged()
    {
        if (_cfg.Clima.Enabled && Last == null) RefreshNow();
        Recompute();
    }

    async Task LoopAsync()
    {
        var ct = _stop.Token;
        try { await Task.Delay(TimeSpan.FromSeconds(3), ct).ConfigureAwait(false); } catch { return; }
        while (!ct.IsCancellationRequested)
        {
            TimeSpan wait = Every;
            var prefs = _cfg.Clima;
            if (prefs.Enabled)
            {
                try
                {
                    Last = await Fetch(prefs, ct).ConfigureAwait(false);
                    Error = null;
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
                catch (Exception e)
                {
                    Error = e is HttpRequestException or TaskCanceledException
                        ? "Sem internet para ver o clima. Tento de novo em 5 min."
                        : "Não consegui ler o clima: " + e.Message;
                    wait = Retry;
                }
                Recompute(force: true);
            }
            else Recompute();
            try { await _wake.WaitAsync(wait, ct).ConfigureAwait(false); } catch { return; }
        }
    }

    /// <summary>Recalcula o reforço e entrega para a thread de hardware.</summary>
    public void Recompute(bool force = false)
    {
        var p = _cfg.Clima;
        float boost = 0;
        if (p.Enabled && p.AdjustCurves && Last is { } r && DateTime.Now - r.When < Stale)
            boost = BoostFor(r.Temp, p.Threshold, p.MaxBoost);
        bool changed = boost != Boost;
        Boost = boost;
        if (_hw != null && _hw.ClimateBoost != boost) { _hw.ClimateBoost = boost; _hw.RequestUpdate(); }
        if (changed || force) Changed?.Invoke();
    }

    /// <summary>0 até o limite, sobe em linha reta até o máximo 8 °C acima dele (arredondado para não ficar mexendo).</summary>
    public static float BoostFor(float outside, float threshold, float max)
    {
        if (!float.IsFinite(outside) || max <= 0 || outside <= threshold) return 0;
        float k = Math.Clamp((outside - threshold) / Span, 0, 1);
        return MathF.Round(k * max);
    }

    /// <summary>Dia quente: a máxima de hoje (ou agora) passa do limite.</summary>
    public bool Hot => Last is { } r && Math.Max(r.Temp, r.TodayMax ?? r.Temp) >= _cfg.Clima.Threshold;

    public ClimaDto ToDto()
    {
        var p = _cfg.Clima;
        var r = p.Enabled ? Last : null;
        static float? R(float? v) => v is float x && float.IsFinite(x) ? MathF.Round(x, 1) : null;
        return new ClimaDto(p.Enabled, p.AdjustCurves, p.Threshold, p.MaxBoost, p.City,
            R(r?.Temp), R(r?.Apparent), R(r?.Humidity), r?.Code, r?.Description, r?.IsDay,
            R(r?.TodayMax), R(r?.TodayMin), r?.When, Boost, p.Enabled && Hot, p.Enabled ? Error : null);
    }

    /// <summary>Linha curta para a janela: "Santa Luzia 31 °C · Céu limpo · curvas +5%".</summary>
    public string Summary()
    {
        var p = _cfg.Clima;
        if (!p.Enabled) return "Clima desligado";
        if (Last is not { } r) return Error ?? "Buscando o clima…";
        string s = $"{p.City.Split('/')[0]} {r.Temp:0} °C · {r.Description}";
        if (Boost > 0) s += $" · curvas +{Boost:0}%";
        return s;
    }

    // ---------------- Open-Meteo ----------------

    static readonly HttpClient Http = CreateClient();

    static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("CentralDoPC/" + (typeof(ClimaService).Assembly.GetName().Version?.ToString(3) ?? "1"));
        c.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        return c;
    }

    public static string Url(ClimaPrefs p) =>
        FormattableString.Invariant($"https://api.open-meteo.com/v1/forecast?latitude={p.Latitude:0.####}&longitude={p.Longitude:0.####}") +
        "&current=temperature_2m,relative_humidity_2m,apparent_temperature,weather_code,is_day" +
        "&daily=temperature_2m_max,temperature_2m_min&timezone=auto&forecast_days=1";

    public static async Task<ClimaReading> FetchAsync(ClimaPrefs p, CancellationToken ct)
    {
        // Testes sem internet: lê a resposta de um arquivo
        if (Environment.GetEnvironmentVariable("CENTRALDOPC_CLIMA_ARQUIVO") is { Length: > 0 } file)
            return Parse(await File.ReadAllTextAsync(file, ct).ConfigureAwait(false), DateTime.Now);
        using var res = await Http.GetAsync(Url(p), ct).ConfigureAwait(false);
        res.EnsureSuccessStatusCode();
        var json = await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        return Parse(json, DateTime.Now);
    }

    /// <summary>Lê a resposta do Open-Meteo (separado para testar sem internet).</summary>
    public static ClimaReading Parse(string json, DateTime now)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (!root.TryGetProperty("current", out var cur) || !cur.TryGetProperty("temperature_2m", out var t) || t.ValueKind != JsonValueKind.Number)
            throw new InvalidOperationException("o Open-Meteo respondeu sem a temperatura.");
        static float? Num(JsonElement e, string name) =>
            e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetSingle() : null;
        static float? First(JsonElement root, string name) =>
            root.TryGetProperty("daily", out var d) && d.TryGetProperty(name, out var a) && a.ValueKind == JsonValueKind.Array
                && a.GetArrayLength() > 0 && a[0].ValueKind == JsonValueKind.Number ? a[0].GetSingle() : null;
        return new ClimaReading(t.GetSingle(), Num(cur, "apparent_temperature"), Num(cur, "relative_humidity_2m"),
            (int)(Num(cur, "weather_code") ?? 0), (Num(cur, "is_day") ?? 1) >= 1,
            First(root, "temperature_2m_max"), First(root, "temperature_2m_min"), now);
    }

    /// <summary>Código WMO do tempo em português.</summary>
    public static string Describe(int code) => code switch
    {
        0 => "Céu limpo",
        1 => "Quase limpo",
        2 => "Parcialmente nublado",
        3 => "Nublado",
        45 or 48 => "Neblina",
        >= 51 and <= 57 => "Garoa",
        >= 61 and <= 67 => "Chuva",
        >= 71 and <= 77 => "Neve",
        >= 80 and <= 82 => "Pancadas de chuva",
        85 or 86 => "Neve",
        >= 95 => "Trovoada",
        _ => "—",
    };

    public void Dispose()
    {
        _stop.Cancel();
        try { _loop?.Wait(TimeSpan.FromSeconds(2)); } catch { }
    }
}
