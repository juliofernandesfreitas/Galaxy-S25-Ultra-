using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ControleVentoinhas;

// =====================================================================================
//  Energia: estima quanto o PC gasta na tomada. Os watts do processador e da placa de
//  vídeo vêm dos sensores deles; o resto do PC (placa-mãe, memória, SSD, ventoinhas) e
//  as perdas da fonte são estimados com valores que o usuário pode ajustar.
//  Guarda o total de cada dia (energia.json) para o mês, a previsão e o gasto por jogo.
// =====================================================================================

public class EnergyPrefs
{
    /// <summary>Preço do kWh com impostos e bandeira (R$). Na conta de luz: valor total ÷ kWh consumidos.</summary>
    public float TariffKwh { get; set; } = 0.95f;
    /// <summary>Placa-mãe, memória, SSD/HD, ventoinhas, USB e luzes (W, estimativa).</summary>
    public float RestWatts { get; set; } = 40;
    /// <summary>Eficiência da fonte (%). Uma fonte 80 Plus Bronze fica perto de 85%.</summary>
    public float PsuEfficiency { get; set; } = 85;
    /// <summary>Monitor(es) e caixas de som ligados junto com o PC (W). 0 = não entram na conta.</summary>
    public float MonitorWatts { get; set; }
    /// <summary>Dia da leitura da conta de luz (o "mês" começa nesse dia).</summary>
    public int BillingDay { get; set; } = 1;
    /// <summary>Meta de gasto do PC no mês (R$). 0 = sem meta.</summary>
    public float MonthlyGoal { get; set; }
    /// <summary>Potência máxima do processador e da placa de vídeo. Só é usada se o sensor não informar os watts.</summary>
    public float CpuMaxWatts { get; set; } = 76;
    public float GpuMaxWatts { get; set; } = 75;

    /// <summary>Estado (sigla) para calcular a tarifa com a distribuidora e os impostos de lá. null = o usuário digita a tarifa.</summary>
    public string? State { get; set; }
    /// <summary>true = usa a bandeira consultada na ANEEL; false = a bandeira escolhida à mão (Flag).</summary>
    public bool FlagAuto { get; set; } = true;
    /// <summary>Bandeira escolhida à mão (e a usada enquanto a ANEEL ainda não respondeu): verde, amarela, vermelha1 ou vermelha2.</summary>
    public string Flag { get; set; } = "verde";
    /// <summary>Bandeira do mês segundo a última consulta à ANEEL.</summary>
    public string? FlagOnline { get; set; }
    /// <summary>Quanto a bandeira consultada soma no kWh, antes dos impostos (R$).</summary>
    public float FlagOnlineKwh { get; set; }
    /// <summary>Quando a bandeira foi consultada na ANEEL pela última vez (com sucesso).</summary>
    public DateTime? FlagChecked { get; set; }
    /// <summary>Mês (yyyy-MM) da bandeira consultada.</summary>
    public string? FlagMonth { get; set; }
    /// <summary>Bandeira já anunciada para o mês seguinte (se a ANEEL já divulgou).</summary>
    public string? FlagNext { get; set; }

    /// <summary>A bandeira que entra na conta agora.</summary>
    [JsonIgnore] public string EffectiveFlag => FlagAuto && FlagOnline != null ? FlagOnline : Flag;
    [JsonIgnore] public float EffectiveFlagKwh => FlagAuto && FlagOnline != null ? FlagOnlineKwh : TariffTable.FlagValue(Flag);

    static float Fix(float v, float def, float min, float max) => float.IsNaN(v) || float.IsInfinity(v) ? def : Math.Clamp(v, min, max);

    public void EnsureDefaults()
    {
        TariffKwh = Fix(TariffKwh, 0.95f, 0.05f, 5f);
        RestWatts = Fix(RestWatts, 40, 0, 300);
        PsuEfficiency = Fix(PsuEfficiency, 85, 50, 98);
        MonitorWatts = Fix(MonitorWatts, 0, 0, 500);
        BillingDay = Math.Clamp(BillingDay, 1, 28);
        MonthlyGoal = Fix(MonthlyGoal, 0, 0, 10000);
        CpuMaxWatts = Fix(CpuMaxWatts, 76, 10, 400);
        GpuMaxWatts = Fix(GpuMaxWatts, 75, 10, 700);
        if (TariffTable.Find(State) == null) State = null;
        if (TariffTable.FlagName(Flag) == null) Flag = "verde";
        if (TariffTable.FlagName(FlagOnline) == null) FlagOnline = null;
        FlagOnlineKwh = Fix(FlagOnlineKwh, TariffTable.FlagValue(FlagOnline), 0, 0.5f);
        if (State != null) TariffKwh = TariffTable.Final(State, EffectiveFlagKwh);
    }
}

/// <summary>
/// Tarifa residencial (B1) de cada estado: a maior distribuidora de lá, a tarifa sem impostos (TE + TUSD)
/// e o ICMS. Valores de novembro de 2026; os reajustes anuais mudam um pouco, por isso a tarifa
/// continua aparecendo para o usuário conferir com a conta.
/// </summary>
public static class TariffTable
{
    public sealed record StateTariff(string Uf, string Name, string Company, float Base, float Icms);

    /// <summary>PIS e COFINS juntos (variam um pouco todo mês; ficam perto disso).</summary>
    public const float PisCofins = 5.5f;

    public static readonly StateTariff[] States =
    {
        new("AC", "Acre", "Energisa Acre", 0.830f, 19),
        new("AL", "Alagoas", "Equatorial Alagoas", 0.851f, 20.5f),
        new("AP", "Amapá", "CEA Equatorial", 0.825f, 18),
        new("AM", "Amazonas", "Amazonas Energia", 0.876f, 20),
        new("BA", "Bahia", "Neoenergia Coelba", 0.878f, 20.5f),
        new("CE", "Ceará", "Enel Ceará", 0.702f, 20),
        new("DF", "Distrito Federal", "Neoenergia Brasília", 0.834f, 20),
        new("ES", "Espírito Santo", "EDP Espírito Santo", 0.844f, 17),
        new("GO", "Goiás", "Equatorial Goiás", 0.954f, 19),
        new("MA", "Maranhão", "Equatorial Maranhão", 0.889f, 20),
        new("MT", "Mato Grosso", "Energisa Mato Grosso", 0.899f, 17),
        new("MS", "Mato Grosso do Sul", "Energisa Mato Grosso do Sul", 0.987f, 17),
        new("MG", "Minas Gerais", "Cemig", 0.903f, 18),
        new("PA", "Pará", "Equatorial Pará", 1.043f, 19),
        new("PB", "Paraíba", "Energisa Paraíba", 0.710f, 20),
        new("PR", "Paraná", "Copel", 0.768f, 19),
        new("PE", "Pernambuco", "Neoenergia Pernambuco", 0.844f, 20.5f),
        new("PI", "Piauí", "Equatorial Piauí", 0.947f, 22.5f),
        new("RJ", "Rio de Janeiro", "Light / Enel Rio", 1.061f, 18),
        new("RN", "Rio Grande do Norte", "Neoenergia Cosern", 0.776f, 20),
        new("RS", "Rio Grande do Sul", "CPFL RGE", 0.945f, 17),
        new("RO", "Rondônia", "Energisa Rondônia", 0.762f, 19.5f),
        new("RR", "Roraima", "Roraima Energia", 0.673f, 20),
        new("SC", "Santa Catarina", "Celesc", 0.760f, 17),
        new("SP", "São Paulo", "CPFL Paulista / Enel SP", 0.739f, 12),
        new("SE", "Sergipe", "Energisa Sergipe", 0.755f, 20),
        new("TO", "Tocantins", "Energisa Tocantins", 0.993f, 20),
    };

    public static StateTariff? Find(string? uf) =>
        string.IsNullOrEmpty(uf) ? null : States.FirstOrDefault(s => s.Uf.Equals(uf, StringComparison.OrdinalIgnoreCase));

    /// <summary>Impostos que entram "por dentro" da tarifa (%).</summary>
    public static float Taxes(StateTariff s) => s.Icms + PisCofins;

    /// <summary>Tarifa final: (tarifa sem impostos + bandeira) ÷ (1 − impostos).</summary>
    public static float Final(string uf, float flagKwh)
    {
        var s = Find(uf);
        if (s == null) return 0.95f;
        float v = (s.Base + Math.Max(0, flagKwh)) / (1 - Taxes(s) / 100f);
        return (float)Math.Round(v, 3);
    }

    /// <summary>As bandeiras e quanto cada uma soma no kWh antes dos impostos (valores da ANEEL de 2025/2026).</summary>
    public static readonly (string Id, string Name, float Kwh)[] Flags =
    {
        ("verde", "Verde", 0f),
        ("amarela", "Amarela", 0.01885f),
        ("vermelha1", "Vermelha patamar 1", 0.04463f),
        ("vermelha2", "Vermelha patamar 2", 0.07877f),
    };

    public static string? FlagName(string? id) => Flags.FirstOrDefault(f => f.Id == id).Name;
    public static float FlagValue(string? id) => Flags.FirstOrDefault(f => f.Id == id).Kwh;

    public static Color FlagColor(string? id) => id switch
    {
        "amarela" => Theme.Yellow,
        "vermelha1" => Theme.Orange,
        "vermelha2" => Theme.Red,
        _ => Theme.Lime,
    };

    /// <summary>Reconhece o nome da bandeira escrito de vários jeitos ("Vermelha Patamar 2", "Vermelha P2"...).</summary>
    public static string? ParseFlag(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var t = text.Trim().ToLowerInvariant();
        if (t.Contains("verde")) return "verde";
        if (t.Contains("amarela")) return "amarela";
        if (t.Contains("vermelha"))
            return t.Contains('2') || t.Contains(" ii") ? "vermelha2" : "vermelha1";
        if (t.Contains("escassez")) return "vermelha2";   // bandeira extra de 2021: no mínimo tão cara quanto a vermelha 2
        return null;
    }
}

/// <summary>Consulta a bandeira tarifária do mês nos dados abertos da ANEEL (vale para o país todo).</summary>
public static class TariffFlags
{
    public sealed record Result(string Flag, float Kwh, string Month, string? Next);

    const string Resource = "0591b8f6-fe54-437b-b72b-1aa2efd46e42";
    const string Base = "https://dadosabertos.aneel.gov.br/api/3/action/datastore_search?resource_id=" + Resource;

    static readonly HttpClient Http = CreateClient();

    static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("CentralDoPC/" + (typeof(TariffFlags).Assembly.GetName().Version?.ToString(3) ?? "1"));
        c.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        return c;
    }

    public static async Task<Result> FetchAsync(CancellationToken ct)
    {
        List<(DateTime Month, string Flag, float? Value)> rows;
        try { rows = await Rows(Base + "&sort=DatCompetencia%20desc&limit=36", ct).ConfigureAwait(false); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { rows = new(); }
        if (rows.Count == 0) rows = await Rows(Base + "&limit=1000", ct).ConfigureAwait(false);
        if (rows.Count == 0) throw new InvalidOperationException("A ANEEL respondeu sem a bandeira do mês.");

        var now = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
        var cur = rows.Where(r => r.Month <= now).OrderByDescending(r => r.Month).FirstOrDefault();
        if (cur.Flag == null) throw new InvalidOperationException("A ANEEL ainda não tem a bandeira deste mês.");
        var next = rows.Where(r => r.Month == now.AddMonths(1)).Select(r => r.Flag).FirstOrDefault();
        return new Result(cur.Flag, Value(cur.Flag, cur.Value), cur.Month.ToString("yyyy-MM", CultureInfo.InvariantCulture), next);
    }

    /// <summary>
    /// O valor publicado pode estar em R$/kWh, R$ por 100 kWh ou R$/MWh: usa a escala que chega mais perto
    /// do valor conhecido da bandeira. Se nada bater, fica com o valor conhecido.
    /// </summary>
    static float Value(string flag, float? online)
    {
        float known = TariffTable.FlagValue(flag);
        if (flag == "verde") return 0;
        if (online is not float v || v <= 0) return known;
        float best = known, err = float.MaxValue;
        foreach (float scale in new[] { 1f, 0.01f, 0.001f })
        {
            float x = v * scale, e = Math.Abs(x - known);
            if (e < err) { err = e; best = x; }
        }
        return err <= known * 0.4f ? (float)Math.Round(best, 5) : known;
    }

    static async Task<List<(DateTime, string, float?)>> Rows(string url, CancellationToken ct)
    {
        using var resp = await Http.GetAsync(url, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
        return Parse(doc.RootElement);
    }

    /// <summary>Lê os registros sem depender do nome exato das colunas (a ANEEL já mudou nomes antes).</summary>
    public static List<(DateTime, string, float?)> Parse(JsonElement root)
    {
        var list = new List<(DateTime, string, float?)>();
        if (!root.TryGetProperty("result", out var result) || !result.TryGetProperty("records", out var records) || records.ValueKind != JsonValueKind.Array)
            return list;
        foreach (var rec in records.EnumerateArray())
        {
            if (rec.ValueKind != JsonValueKind.Object) continue;
            DateTime? month = null, otherDate = null; string? flag = null; float? value = null;
            foreach (var prop in rec.EnumerateObject())
            {
                string name = prop.Name.ToLowerInvariant();
                var v = prop.Value;
                DateTime d = default;
                bool isDate = v.ValueKind == JsonValueKind.String && TryDate(v.GetString(), out d);
                if (isDate) d = new DateTime(d.Year, d.Month, 1);
                // O mês da bandeira é a "competência"; outras datas (como a de geração do arquivo) só se não houver essa.
                if (isDate && name.Contains("competencia")) month = d;
                else if (isDate && otherDate == null && name.StartsWith("dat") && !name.Contains("geracao")) otherDate = d;
                else if (flag == null && name.Contains("bandeira") && !name.Contains("vlr") && v.ValueKind == JsonValueKind.String)
                    flag = TariffTable.ParseFlag(v.GetString());
                else if (value == null && (name.Contains("vlr") || name.Contains("valor") || name.Contains("adicional")) && TryNumber(v, out var n))
                    value = n;
            }
            month ??= otherDate;
            if (month != null && flag != null) list.Add((month.Value, flag, value));
        }
        return list;
    }

    static bool TryDate(string? s, out DateTime d)
    {
        d = default;
        if (string.IsNullOrWhiteSpace(s)) return false;
        s = s.Trim();
        var inv = CultureInfo.InvariantCulture;
        bool ok =
            (s.Length >= 10 && s[4] == '-' && DateTime.TryParseExact(s[..10], "yyyy-MM-dd", inv, DateTimeStyles.None, out d)) ||
            (s.Length == 7 && s[4] == '-' && DateTime.TryParseExact(s, "yyyy-MM", inv, DateTimeStyles.None, out d)) ||
            (s.Length >= 10 && s[2] == '/' && DateTime.TryParseExact(s[..10], "dd/MM/yyyy", inv, DateTimeStyles.None, out d)) ||
            (s.Length == 7 && s[2] == '/' && DateTime.TryParseExact(s, "MM/yyyy", inv, DateTimeStyles.None, out d));
        return ok && d.Year >= 2015 && d.Year <= 2100;
    }

    static bool TryNumber(JsonElement v, out float n)
    {
        n = 0;
        if (v.ValueKind == JsonValueKind.Number) return v.TryGetSingle(out n);
        if (v.ValueKind != JsonValueKind.String) return false;
        var s = v.GetString()?.Trim();
        if (string.IsNullOrEmpty(s)) return false;
        // "18,85" ou "18.85"
        return float.TryParse(s.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out n);
    }
}

/// <summary>De onde veio o valor em watts de um componente.</summary>
public enum PowerSource { None, Sensor, Limit, Load }

/// <summary>Consumo num instante (W). Só CPU e GPU podem vir de sensores; o resto é estimativa.</summary>
public readonly record struct PowerReading(float Cpu, PowerSource CpuSrc, float Gpu, PowerSource GpuSrc, float Rest, float Loss, float Monitor)
{
    /// <summary>O PC na tomada (sem o monitor).</summary>
    public float Pc => Cpu + Gpu + Rest + Loss;
    /// <summary>Tudo o que entra na conta (PC + monitor, se configurado).</summary>
    public float Wall => Pc + Monitor;
}

public static class EnergyMath
{
    static readonly CultureInfo Br = CultureInfo.GetCultureInfo("pt-BR");

    static bool Read(float? v, float max, out float w)
    {
        w = v is float f && !float.IsNaN(f) ? f : 0;
        return w > 0.5f && w < max;   // 0 W ou valores absurdos = o sensor não está informando
    }

    public static PowerReading Estimate(HardwareSnapshot s, EnergyPrefs p, bool hasGpu)
    {
        var cs = PowerSource.Sensor;
        if (!Read(s.CpuW, 400, out float cpu))
        {
            // Sem sensor: Ryzen parado fica perto de 30% do máximo (o chip de E/S gasta sempre)
            float load = s.CpuLoad is float l && !float.IsNaN(l) ? Math.Clamp(l, 0, 100) : 25;
            cpu = p.CpuMaxWatts * (0.3f + 0.7f * load / 100f);
            cs = PowerSource.Load;
        }
        float gpu = 0;
        var gs = PowerSource.None;
        if (hasGpu)
        {
            gs = PowerSource.Sensor;
            if (!Read(s.GpuW, 700, out gpu))
            {
                if (s.GpuPowerPct is float pct && !float.IsNaN(pct) && pct > 0.5f && pct <= 150)
                {
                    gpu = p.GpuMaxWatts * pct / 100f;   // a placa informa a % do limite de energia
                    gs = PowerSource.Limit;
                }
                else
                {
                    float load = s.GpuLoad is float l && !float.IsNaN(l) ? Math.Clamp(l, 0, 100) : 0;
                    gpu = p.GpuMaxWatts * (0.1f + 0.9f * load / 100f);
                    gs = PowerSource.Load;
                }
            }
        }
        float dc = cpu + gpu + p.RestWatts;
        float eff = Math.Clamp(p.PsuEfficiency, 50, 98) / 100f;
        return new PowerReading(cpu, cs, gpu, gs, p.RestWatts, dc / eff - dc, p.MonitorWatts);
    }

    /// <summary>Uso leve ou parado (navegando, vídeo, ocioso): CPU e GPU abaixo de 20%.</summary>
    public static bool IsLight(HardwareSnapshot s, PowerReading p) =>
        (s.CpuLoad is float c && !float.IsNaN(c) ? c < 20 : p.Cpu < 35) &&
        (s.GpuLoad is float g && !float.IsNaN(g) ? g < 20 : p.Gpu < 20);

    public static string Money(double v) => "R$ " + v.ToString("0.00", Br);
    public static string Kwh(double wh) => (wh / 1000).ToString(wh >= 100000 ? "0" : wh >= 10000 ? "0.0" : "0.00", Br) + " kWh";
    public static string Num(double v, string fmt = "0.0") => v.ToString(fmt, Br);
    public static string Hours(double sec)
    {
        if (sec < 3600) return $"{Math.Max(0, (int)(sec / 60))} min";
        int h = (int)(sec / 3600), m = (int)(sec % 3600 / 60);
        return m == 0 ? $"{h} h" : $"{h} h {m:00} min";
    }
    public static string SourceText(PowerSource s) => s switch
    {
        PowerSource.Sensor => "sensor",
        PowerSource.Limit => "estimado (% do limite)",
        PowerSource.Load => "estimado pela carga",
        _ => "—",
    };
}

/// <summary>Total de um dia.</summary>
public sealed class EnergyDay
{
    public string Date { get; set; } = "";
    /// <summary>Energia na tomada (com o monitor, se configurado).</summary>
    public double Wh { get; set; }
    public double CpuWh { get; set; }
    public double GpuWh { get; set; }
    /// <summary>Tempo medido (PC ligado com a Central do PC aberta).</summary>
    public double OnSec { get; set; }
    /// <summary>Parte do tempo em uso leve ou parado.</summary>
    public double LightSec { get; set; }
    public double LightWh { get; set; }
    public double LightCpuWh { get; set; }
    public float PeakW { get; set; }

    [JsonIgnore]
    public DateTime Day => DateTime.TryParseExact(Date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : DateTime.MinValue;
}

/// <summary>Energia de uma sessão de jogo (vem do datalog quando o jogo fecha).</summary>
public sealed class GameEnergy
{
    public string Name { get; set; } = "";
    public DateTime Start { get; set; }
    public double Seconds { get; set; }
    public double Wh { get; set; }
}

public sealed class EnergyData
{
    /// <summary>Quando começou a medir (para não achar que os dias antes disso foram de consumo zero).</summary>
    public DateTime? Since { get; set; }
    public List<EnergyDay> Days { get; set; } = new();
    public List<GameEnergy> Games { get; set; } = new();
    /// <summary>Período (data de início) em que já avisou da meta, para avisar uma vez só.</summary>
    public string? WarnedNear { get; set; }
    public string? WarnedOver { get; set; }
    public string? WarnedForecast { get; set; }
    public string? AiTips { get; set; }
    public DateTime? AiTipsAt { get; set; }
    /// <summary>
    /// O gasto do outro sistema do mesmo PC (Windows e Linux em dual boot), trazido pelo celular.
    /// Cada sistema só mede o tempo em que ele mesmo está ligado, então somar nunca conta a mesma hora duas vezes.
    /// </summary>
    public List<EnergyOther> Others { get; set; } = new();
}

/// <summary>Cópia do histórico do outro sistema do mesmo PC (só os dias dele, nunca o que ele recebeu de outros).</summary>
public sealed class EnergyOther
{
    /// <summary>Identidade do outro sistema (a mesma do pareamento com o celular).</summary>
    public string Id { get; set; } = "";
    /// <summary>"Windows" ou "Linux".</summary>
    public string Os { get; set; } = "";
    /// <summary>Quando o outro sistema gerou esta cópia (a mais nova vale).</summary>
    public DateTime Updated { get; set; }
    public DateTime? Since { get; set; }
    public List<EnergyDay> Days { get; set; } = new();
    public List<GameEnergy> Games { get; set; } = new();
}

/// <summary>Números prontos para a tela (calculados a partir dos dias guardados).</summary>
public sealed class EnergySummary
{
    public double TodayWh, TodayOnSec, TodayLightSec;
    public float TodayPeak;
    public DateTime PeriodStart, PeriodEnd;
    public double PeriodWh, ForecastWh;
    /// <summary>Pouco tempo medido: a previsão ainda é grosseira.</summary>
    public bool ForecastRough;
    public double MeasuredSec;
    public double Last30Wh, Last30OnSec, Last30LightSec, Last30LightWh, Last30CpuWh, Last30GpuWh, Last30LightCpuWh;
    public float Peak30;
    /// <summary>Quantos dias dos últimos 30 foram acompanhados (para médias por dia), de 1 a 30.</summary>
    public double TrackedDays30;
    public double PerDay30Wh => Last30Wh / Math.Max(1, TrackedDays30);
    /// <summary>Quanto cada sistema gastou neste mês da conta (este primeiro). Só tem um item sem dual boot.</summary>
    public List<EnergySystemShare> Systems = new();
}

public sealed class EnergySystemShare
{
    public string Os = "";
    public bool Self;
    public double PeriodWh, TodayWh, Last30Wh, OnSec30;
    /// <summary>Quando chegou a última cópia do outro sistema (null para este).</summary>
    public DateTime? Updated;
}

/// <summary>Soma a energia a cada leitura e guarda por dia. Vive na thread da interface.</summary>
public sealed class EnergyTracker
{
    static readonly JsonSerializerOptions Opts = new() { WriteIndented = false };
    readonly AppConfig _cfg;
    readonly HardwareService _hw;
    readonly EnergyData _data;
    readonly object _fileLock = new();
    DateTime? _last;
    DateTime _lastSave = DateTime.UtcNow, _lastGoal = DateTime.MinValue, _lastFlagTry = DateTime.UtcNow;
    bool _dirty, _flagBusy;
    int _flagFails;

    public static string FilePath => Path.Combine(AppConfig.Folder, "energia.json");
    public PowerReading Now { get; private set; }
    public bool HasReading { get; private set; }
    public EnergyData Data => _data;
    /// <summary>Aviso da meta do mês (título, texto).</summary>
    public event Action<string, string>? Warn;
    /// <summary>A consulta da bandeira começou ou terminou (a tela atualiza o texto).</summary>
    public event Action? FlagUpdated;
    /// <summary>Os ajustes de energia mudaram sozinhos (bandeira nova): grava a configuração.</summary>
    public event Action? PrefsChanged;
    public bool FlagBusy => _flagBusy;
    /// <summary>Por que a última consulta da bandeira falhou (null = deu certo ou ainda não tentou).</summary>
    public string? FlagError { get; private set; }

    public EnergyTracker(AppConfig cfg, HardwareService hw)
    {
        _cfg = cfg; _hw = hw;
        _data = Load() ?? new EnergyData();
        _data.Days ??= new();
        _data.Games ??= new();
        _data.Others ??= new();
        _data.Others.RemoveAll(o => o == null || string.IsNullOrEmpty(o.Id));
        foreach (var o in _data.Others) { o.Days ??= new(); o.Games ??= new(); o.Days.RemoveAll(d => d == null || d.Day == DateTime.MinValue); }
        _data.Days.RemoveAll(d => d == null || d.Day == DateTime.MinValue);
        _data.Days.Sort((a, b) => string.CompareOrdinal(a.Date, b.Date));
        if (_data.Since == null) { _data.Since = DateTime.Now; _dirty = true; }
    }

    public bool HasGpu => _hw.GpuTemp != null || _hw.GpuPower != null || _hw.GpuLoad != null;

    static EnergyData? Load()
    {
        try
        {
            if (!File.Exists(FilePath)) return null;
            return JsonSerializer.Deserialize<EnergyData>(File.ReadAllText(FilePath), Opts);
        }
        catch
        {
            // Arquivo estragado: guarda uma cópia para não perder e começa de novo.
            try { File.Copy(FilePath, FilePath + ".bad", true); } catch { }
            return null;
        }
    }

    /// <summary>Uma leitura nova do hardware. Devolve a estimativa de agora.</summary>
    public PowerReading Add(HardwareSnapshot s)
    {
        var p = EnergyMath.Estimate(s, _cfg.Energy, HasGpu);
        Now = p; HasReading = true;
        try
        {
            if (_last is DateTime l)
            {
                double dt = (s.Time - l).TotalSeconds;
                if (dt <= 0) return p;               // a mesma leitura de novo
                if (dt <= 15)                         // mais que isso: o PC dormiu ou travou, não conta
                {
                    var d = Day(s.Time);
                    double h = dt / 3600;
                    d.Wh += p.Wall * h; d.CpuWh += p.Cpu * h; d.GpuWh += p.Gpu * h; d.OnSec += dt;
                    if (EnergyMath.IsLight(s, p)) { d.LightSec += dt; d.LightWh += p.Wall * h; d.LightCpuWh += p.Cpu * h; }
                    if (p.Wall > d.PeakW) d.PeakW = p.Wall;
                    _dirty = true;
                }
            }
            _last = s.Time;
            var now = DateTime.UtcNow;
            if (_dirty && (now - _lastSave).TotalSeconds >= 60) { _lastSave = now; SaveAsync(); }
            if ((now - _lastGoal).TotalSeconds >= 30) { _lastGoal = now; CheckGoal(); AutoFlag(now); }
        }
        catch { /* a conta de energia nunca pode atrapalhar a leitura das ventoinhas */ }
        return p;
    }

    EnergyDay Day(DateTime t)
    {
        string key = t.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var days = _data.Days;
        if (days.Count > 0 && days[^1].Date == key) return days[^1];
        var d = days.FirstOrDefault(x => x.Date == key);
        if (d != null) return d;
        d = new EnergyDay { Date = key };
        days.Add(d);
        days.Sort((a, b) => string.CompareOrdinal(a.Date, b.Date));
        if (days.Count > 400) days.RemoveRange(0, days.Count - 400);
        return d;
    }

    /// <summary>Guarda o gasto de uma sessão de jogo que terminou.</summary>
    public void AddGame(SessionReport r)
    {
        if (r.EnergyWh is not float wh || wh <= 0) return;
        _data.Games.Add(new GameEnergy { Name = r.Name, Start = r.Start, Seconds = r.Seconds, Wh = wh });
        var old = DateTime.Now.AddDays(-400);
        _data.Games.RemoveAll(g => g.Start < old);
        _dirty = true;
        SaveAsync();
    }

    /// <summary>Gasto por jogo nos últimos dias (somando as sessões), do que mais gastou para o que menos gastou.</summary>
    public List<(string Name, int Sessions, double Seconds, double Wh)> GamesSince(int days)
    {
        var since = DateTime.Now.AddDays(-days);
        return _data.Games.Concat(_data.Others.SelectMany(o => o.Games)).Where(g => g.Start >= since)
            .GroupBy(g => g.Name, StringComparer.OrdinalIgnoreCase)
            .Select(g => (g.First().Name, g.Count(), g.Sum(x => x.Seconds), g.Sum(x => x.Wh)))
            .OrderByDescending(g => g.Item4).ToList();
    }

    /// <summary>Mês da conta de luz que contém a data (começa no dia da leitura).</summary>
    public (DateTime Start, DateTime End) Period(DateTime now)
    {
        int bd = Math.Clamp(_cfg.Energy.BillingDay, 1, 28);
        var start = new DateTime(now.Year, now.Month, bd);
        if (now.Date < start) start = start.AddMonths(-1);
        return (start, start.AddMonths(1));
    }

    /// <summary>Últimos n dias, do mais antigo até hoje (null nos dias sem medição).</summary>
    public List<(DateTime Day, EnergyDay? Data)> LastDays(int n)
    {
        var today = DateTime.Today;
        var map = new Dictionary<DateTime, EnergyDay>();
        foreach (var d in AllDays()) map[d.Day] = d;
        var list = new List<(DateTime, EnergyDay?)>(n);
        for (int i = n - 1; i >= 0; i--)
        {
            var day = today.AddDays(-i);
            list.Add((day, map.GetValueOrDefault(day)));
        }
        return list;
    }

    public EnergySummary Summary()
    {
        var now = DateTime.Now;
        var today = now.Date;
        var (ps, pe) = Period(now);
        var r = new EnergySummary { PeriodStart = ps, PeriodEnd = pe };
        var from30 = today.AddDays(-29);
        foreach (var d in AllDays())
        {
            var day = d.Day;
            if (day == today) { r.TodayWh = d.Wh; r.TodayOnSec = d.OnSec; r.TodayLightSec = d.LightSec; r.TodayPeak = d.PeakW; }
            if (day >= ps && day < pe) r.PeriodWh += d.Wh;
            if (day >= from30 && day <= today)
            {
                r.Last30Wh += d.Wh; r.Last30OnSec += d.OnSec; r.Last30LightSec += d.LightSec; r.Last30LightWh += d.LightWh;
                r.Last30CpuWh += d.CpuWh; r.Last30GpuWh += d.GpuWh; r.Last30LightCpuWh += d.LightCpuWh;
                r.Peak30 = Math.Max(r.Peak30, d.PeakW);
            }
        }
        var since = _data.Since ?? now;
        foreach (var o in _data.Others)
        {
            // O outro sistema pode ter começado a medir antes deste
            var os = o.Since ?? (o.Days.Count > 0 ? o.Days.Min(d => d.Day) : (DateTime?)null);
            if (os is DateTime x && x < since) since = x;
        }
        if (since > now) since = now;
        r.Systems = Shares(today, ps, pe, from30);
        r.MeasuredSec = (now - since).TotalSeconds;
        r.TrackedDays30 = Math.Clamp((now - (since > from30 ? since : from30)).TotalDays, 1, 30);

        // Previsão do mês: média por dia desde que começou a medir neste mês, para os dias que faltam
        // (e também para os dias do começo do mês, se a medição começou depois deles).
        var from = since > ps ? since : ps;
        double elapsed = (now - from).TotalDays;
        double perDay = r.PeriodWh / Math.Max(1, elapsed);
        r.ForecastRough = elapsed < 3;
        if (r.ForecastRough && r.MeasuredSec >= 3 * 86400)
        {
            perDay = r.PerDay30Wh;   // começo do mês: usa a média dos últimos 30 dias
            r.ForecastRough = false;
        }
        double untracked = Math.Max(0, (from - ps).TotalDays);
        double remaining = Math.Max(0, (pe - now).TotalDays);
        r.ForecastWh = r.PeriodWh + perDay * (remaining + untracked);
        return r;
    }

    // ---------------- Windows + Linux no mesmo PC ----------------

    /// <summary>"Windows" ou "Linux": o sistema que está rodando agora.</summary>
    public static string ThisOs => OperatingSystem.IsWindows() ? "Windows" : "Linux";

    /// <summary>Os dias deste sistema somados com os do outro sistema do mesmo PC, do mais antigo ao mais novo.</summary>
    public List<EnergyDay> AllDays()
    {
        if (_data.Others.Count == 0) return _data.Days;
        var map = new SortedDictionary<string, EnergyDay>(StringComparer.Ordinal);
        foreach (var d in _data.Days.Concat(_data.Others.SelectMany(o => o.Days)))
        {
            if (!map.TryGetValue(d.Date, out var t)) { map[d.Date] = t = new EnergyDay { Date = d.Date }; }
            t.Wh += d.Wh; t.CpuWh += d.CpuWh; t.GpuWh += d.GpuWh; t.OnSec += d.OnSec;
            t.LightSec += d.LightSec; t.LightWh += d.LightWh; t.LightCpuWh += d.LightCpuWh;
            if (d.PeakW > t.PeakW) t.PeakW = d.PeakW;
        }
        return map.Values.ToList();
    }

    List<EnergySystemShare> Shares(DateTime today, DateTime ps, DateTime pe, DateTime from30)
    {
        EnergySystemShare Of(IEnumerable<EnergyDay> days, string os, bool self, DateTime? updated)
        {
            var s = new EnergySystemShare { Os = os, Self = self, Updated = updated };
            foreach (var d in days)
            {
                var day = d.Day;
                if (day == today) s.TodayWh += d.Wh;
                if (day >= ps && day < pe) s.PeriodWh += d.Wh;
                if (day >= from30 && day <= today) { s.Last30Wh += d.Wh; s.OnSec30 += d.OnSec; }
            }
            return s;
        }
        var list = new List<EnergySystemShare> { Of(_data.Days, ThisOs, true, null) };
        foreach (var o in _data.Others) list.Add(Of(o.Days, o.Os, false, o.Updated));
        return list;
    }

    /// <summary>Endereços físicos das placas de rede: o Windows e o Linux do mesmo PC enxergam as mesmas.</summary>
    public static List<string> MachineKeys()
    {
        var list = new List<string>();
        try
        {
            foreach (var n in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces())
            {
                if (n.NetworkInterfaceType is not (System.Net.NetworkInformation.NetworkInterfaceType.Ethernet
                    or System.Net.NetworkInformation.NetworkInterfaceType.Wireless80211
                    or System.Net.NetworkInformation.NetworkInterfaceType.GigabitEthernet)) continue;
                string name = (n.Name + " " + n.Description).ToLowerInvariant();
                if (name.Contains("virtual") || name.Contains("vethernet") || name.Contains("hyper-v") || name.Contains("vmware")
                    || name.Contains("docker") || name.StartsWith("veth") || name.StartsWith("virbr") || name.StartsWith("br-")
                    || name.Contains("tap") || name.Contains("tun") || name.Contains("wsl") || name.Contains("bluetooth")) continue;
                var b = n.GetPhysicalAddress().GetAddressBytes();
                if (b.Length != 6 || b.All(x => x == 0) || (b[0] & 0x02) != 0) continue;   // vazio ou endereço inventado
                string mac = Convert.ToHexString(b).ToLowerInvariant();
                if (!list.Contains(mac)) list.Add(mac);
            }
        }
        catch { }
        list.Sort(StringComparer.Ordinal);
        return list;
    }

    /// <summary>O histórico deste sistema para o celular levar ao outro sistema do PC (só os dias deste, até 120).</summary>
    public object Export(string id) => new
    {
        id, os = ThisOs, updated = DateTime.Now, since = _data.Since, machine = MachineKeys(),
        days = _data.Days.Where(d => d.Day >= DateTime.Today.AddDays(-120)).ToList(),
        games = _data.Games.Where(g => g.Start >= DateTime.Today.AddDays(-120)).ToList(),
    };

    /// <summary>
    /// Recebe o histórico do outro sistema do mesmo PC. Substitui a cópia anterior dele (nunca soma em cima),
    /// então mandar a mesma coisa duas vezes não muda nada. Devolve o erro (ou null).
    /// </summary>
    public string? Import(string selfId, EnergyImport e)
    {
        if (string.IsNullOrEmpty(e.Id) || e.Id.Length is < 8 or > 40 || !e.Id.All(char.IsAsciiLetterOrDigit)) return "Identidade do outro sistema inválida.";
        if (e.Id == selfId) return "Esse histórico é deste mesmo sistema.";
        string os = e.Os is "Windows" or "Linux" ? e.Os : "";
        if (os.Length == 0) return "O sistema precisa ser Windows ou Linux.";
        if (os == ThisOs) return $"Os dois são {os}: só soma Windows com Linux do mesmo PC.";
        var mine = MachineKeys();
        if (e.Machine is { Count: > 0 } m && mine.Count > 0 && !m.Intersect(mine).Any())
            return "Esse histórico é de outro PC (as placas de rede não batem).";
        var days = (e.Days ?? new()).Where(d => d != null && d.Day != DateTime.MinValue && d.Day <= DateTime.Today.AddDays(1)).ToList();
        if (days.Count > 400) return "Dias demais.";
        foreach (var d in days)
        {
            // Um dia tem no máximo 24 h (25 no horário de verão) e o PC não passa de 3 kW na tomada
            d.OnSec = Math.Clamp(d.OnSec, 0, 90000); d.LightSec = Math.Clamp(d.LightSec, 0, d.OnSec);
            double max = d.OnSec / 3600 * 3000;
            d.Wh = Math.Clamp(d.Wh, 0, max); d.CpuWh = Math.Clamp(d.CpuWh, 0, d.Wh); d.GpuWh = Math.Clamp(d.GpuWh, 0, d.Wh);
            d.LightWh = Math.Clamp(d.LightWh, 0, d.Wh); d.LightCpuWh = Math.Clamp(d.LightCpuWh, 0, d.LightWh);
            d.PeakW = Math.Clamp(d.PeakW, 0, 3000);
        }
        days = days.GroupBy(d => d.Date).Select(g => g.Last()).OrderBy(d => d.Date, StringComparer.Ordinal).ToList();
        var games = (e.Games ?? new()).Where(g => g != null && g.Seconds >= 0 && g.Wh >= 0 && g.Wh < 1e6).Take(2000)
            .Select(g => new GameEnergy { Name = (g.Name ?? "").Length > 80 ? g.Name![..80] : g.Name ?? "", Start = g.Start, Seconds = g.Seconds, Wh = g.Wh }).ToList();

        var old = _data.Others.FirstOrDefault(o => o.Id == e.Id);
        if (old != null && e.Updated < old.Updated) return null;   // cópia mais velha que a que já tem: ignora
        // Outro sistema do mesmo tipo (reinstalou o Linux, por exemplo): o novo toma o lugar do antigo
        _data.Others.RemoveAll(o => o.Id == e.Id || o.Os == os);
        _data.Others.Add(new EnergyOther { Id = e.Id, Os = os, Updated = e.Updated, Since = e.Since, Days = days, Games = games });
        _dirty = true;
        SaveAsync();
        return null;
    }

    void CheckGoal()
    {
        float goal = _cfg.Energy.MonthlyGoal;
        if (goal <= 0) return;
        var s = Summary();
        float tariff = _cfg.Energy.TariffKwh;
        double spent = s.PeriodWh / 1000 * tariff, fc = s.ForecastWh / 1000 * tariff;
        string key = s.PeriodStart.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        string? title = null, text = null;
        if (spent >= goal)
        {
            if (_data.WarnedOver != key) { _data.WarnedOver = key; title = "Meta de energia ultrapassada"; text = $"O PC já gastou cerca de {EnergyMath.Money(spent)} neste mês (meta: {EnergyMath.Money(goal)})."; }
        }
        else if (spent >= goal * 0.9)
        {
            if (_data.WarnedNear != key) { _data.WarnedNear = key; title = "Perto da meta de energia"; text = $"O PC já gastou cerca de {EnergyMath.Money(spent)} dos {EnergyMath.Money(goal)} da meta deste mês."; }
        }
        else if (!s.ForecastRough && fc > goal && _data.WarnedForecast != key)
        {
            _data.WarnedForecast = key;
            title = "A meta de energia deve passar";
            text = $"No ritmo atual o mês fecha em cerca de {EnergyMath.Money(fc)} (meta: {EnergyMath.Money(goal)}). Veja as dicas na aba Energia.";
        }
        if (title == null) return;
        _dirty = true;
        try { Warn?.Invoke(title, text!); } catch { }
    }

    // ---------------- Bandeira tarifária ----------------

    /// <summary>Recalcula a tarifa do estado com a bandeira atual (não faz nada se a tarifa é digitada).</summary>
    public void ApplyTariff()
    {
        var p = _cfg.Energy;
        if (TariffTable.Find(p.State) == null) { p.State = null; return; }
        p.TariffKwh = TariffTable.Final(p.State!, p.EffectiveFlagKwh);
    }

    /// <summary>Consulta a bandeira quando o mês virou, nunca consultou ou faz uma semana. Tenta de novo com calma se falhar.</summary>
    void AutoFlag(DateTime utcNow)
    {
        var p = _cfg.Energy;
        if (p.State == null || !p.FlagAuto || _flagBusy) return;
        var today = DateTime.Now;
        bool due = p.FlagMonth != today.ToString("yyyy-MM", CultureInfo.InvariantCulture)
                   || p.FlagChecked is not DateTime at || at > today || (today - at).TotalDays >= 7;
        if (!due) return;
        double wait = _flagFails == 0 ? 20 : _flagFails < 3 ? 1800 : 6 * 3600;
        if ((utcNow - _lastFlagTry).TotalSeconds < wait) return;
        _ = CheckFlagAsync();
    }

    /// <summary>Consulta a bandeira na ANEEL. Chamar na thread da interface (o resultado volta para ela).</summary>
    public async Task CheckFlagAsync()
    {
        if (_flagBusy) return;
        _flagBusy = true; _lastFlagTry = DateTime.UtcNow; FlagError = null;
        try { FlagUpdated?.Invoke(); } catch { }
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(45));
            var r = await TariffFlags.FetchAsync(cts.Token);
            _flagFails = 0;
            var p = _cfg.Energy;
            p.FlagChecked = DateTime.Now; p.FlagMonth = r.Month; p.FlagNext = r.Next;
            p.FlagOnline = r.Flag; p.FlagOnlineKwh = r.Kwh;
            ApplyTariff();
            try { PrefsChanged?.Invoke(); } catch { }
        }
        catch (Exception ex)
        {
            _flagFails++;
            FlagError = ex switch
            {
                HttpRequestException h when h.StatusCode != null => $"o site da ANEEL respondeu com erro {(int)h.StatusCode.Value}",
                HttpRequestException => "sem conexão com o site da ANEEL",
                OperationCanceledException => "o site da ANEEL demorou demais para responder",
                JsonException => "o site da ANEEL respondeu num formato diferente",
                InvalidOperationException => ex.Message.TrimEnd('.'),
                _ => "não deu para consultar agora",
            };
        }
        finally
        {
            _flagBusy = false;
            try { FlagUpdated?.Invoke(); } catch { }
        }
    }

    /// <summary>A meta mudou: pode avisar de novo neste mês.</summary>
    public void ResetWarnings()
    {
        _data.WarnedNear = _data.WarnedOver = _data.WarnedForecast = null;
        _lastGoal = DateTime.MinValue;
        _dirty = true;
    }

    /// <summary>A IA está pensando nas dicas (pedido do PC ou do celular).</summary>
    public bool AiBusy { get; private set; }
    /// <summary>Erro da última vez que pediu à IA (null = deu certo ou nunca pediu).</summary>
    public string? AiError { get; private set; }
    /// <summary>Começou ou terminou um pedido à IA.</summary>
    public event Action? AiUpdated;

    /// <summary>Pede dicas à IA com o resumo de consumo. Chamar na thread da interface. Devolve o erro (ou null).</summary>
    public async Task<string?> AskAiAsync(HardwareService hw)
    {
        if (AiBusy) return null;
        var ai = AiSettings.From(_cfg);
        if (ai.Missing is string miss) return miss;
        AiBusy = true; AiError = null;
        try { AiUpdated?.Invoke(); } catch { }
        try
        {
            string ctx = EnergyAdvisor.AiContext(this, Summary(), _cfg, hw);
            using var cts = new CancellationTokenSource(ai.Provider == AiProvider.Local ? TimeSpan.FromMinutes(8) : TimeSpan.FromMinutes(2));
            var text = await Task.Run(() => AiClient.AskTextAsync(ai, EnergyAdvisor.AiSystem, ctx, cts.Token));
            SetAiTips(text.Trim());
        }
        catch (Exception ex)
        {
            AiClient.LogError(ex, ai);
            AiError = AiClient.FriendlyError(ex, ai);
        }
        finally
        {
            AiBusy = false;
            try { AiUpdated?.Invoke(); } catch { }
        }
        return AiError;
    }

    public void SetAiTips(string text)
    {
        _data.AiTips = text; _data.AiTipsAt = DateTime.Now; _dirty = true;
        SaveAsync();
    }

    void SaveAsync()
    {
        string json;
        try { json = JsonSerializer.Serialize(_data, Opts); } catch { return; }
        _dirty = false;
        Task.Run(() => { lock (_fileLock) AppConfig.WriteFile(FilePath, json); });
    }

    /// <summary>Grava agora (ao sair do programa ou do Windows).</summary>
    public void Save()
    {
        try
        {
            var json = JsonSerializer.Serialize(_data, Opts);
            lock (_fileLock) AppConfig.WriteFile(FilePath, json);
            _dirty = false;
        }
        catch { }
    }
}

/// <summary>Dicas para gastar menos: as calculadas aqui e o texto que vai para a IA.</summary>
public static class EnergyAdvisor
{
    public sealed record Tip(int Level, string Title, string Detail);

    public static List<Tip> LocalTips(EnergySummary s, EnergyPrefs p, PowerReading now, bool hasGpu, string? gpuName)
    {
        var tips = new List<Tip>();
        float tariff = p.TariffKwh;
        double scale = 30 / Math.Max(1, s.TrackedDays30);   // leva os números medidos para um mês
        if (p.MonthlyGoal > 0)
        {
            double spent = s.PeriodWh / 1000 * tariff, fc = s.ForecastWh / 1000 * tariff;
            double left = Math.Max(0, (s.PeriodEnd - DateTime.Now).TotalDays);
            if (spent >= p.MonthlyGoal)
                tips.Add(new(2, "A meta do mês já passou", $"O PC gastou cerca de {EnergyMath.Money(spent)} desde {s.PeriodStart:dd/MM} (meta {EnergyMath.Money(p.MonthlyGoal)})."));
            else if (!s.ForecastRough && fc > p.MonthlyGoal && left >= 1)
            {
                double perDay = (p.MonthlyGoal - spent) / tariff * 1000 / left;
                tips.Add(new(2, "No ritmo atual a meta vai passar",
                    $"A previsão é {EnergyMath.Money(fc)} para a meta de {EnergyMath.Money(p.MonthlyGoal)}. Para caber, o PC pode gastar em média {EnergyMath.Kwh(perDay)} por dia até {s.PeriodEnd:dd/MM} (hoje a média é {EnergyMath.Kwh(s.PerDay30Wh)})."));
            }
        }
        if (s.ForecastRough)
            tips.Add(new(0, "A previsão ainda é inicial",
                $"Ela usa {EnergyMath.Hours(s.MeasuredSec)} de medição. " + (OperatingSystem.IsWindows()
                    ? "Fica mais certa depois de alguns dias com a Central do PC aberta (ela já inicia com o Windows)."
                    : "Fica mais certa depois de alguns dias com o PC ligado (o serviço da Central do PC já inicia com o computador).")));

        double lightH = s.Last30LightSec / 3600 / Math.Max(1, s.TrackedDays30);
        double lightCost = s.Last30LightWh / 1000 * tariff * scale;
        if (lightH >= 1.5 && lightCost >= 1)
            tips.Add(new(1, $"PC ligado em uso leve ou parado: {EnergyMath.Num(lightH)} h por dia",
                $"Isso custa cerca de {EnergyMath.Money(lightCost)} por mês. Se parte desse tempo é o PC esperando, " + (OperatingSystem.IsWindows()
                    ? "coloque o Windows para suspender depois de 15 a 30 minutos sem uso (Configurações › Sistema › Energia)."
                    : "coloque o Linux para suspender depois de 15 a 30 minutos sem uso (Configurações › Energia).") + " Suspenso ele gasta quase nada e volta em segundos."));

        if (s.Last30LightSec > 1800 && now.CpuSrc == PowerSource.Sensor)
        {
            double cpuLight = s.Last30LightCpuWh / (s.Last30LightSec / 3600);
            if (cpuLight > 40)
                tips.Add(new(1, $"O processador gasta {cpuLight:0} W mesmo em uso leve",
                    OperatingSystem.IsWindows()
                        ? "Use o plano de energia Equilibrado do Windows (o Alto desempenho deixa o processador acelerado o tempo todo) e veja no Gerenciador de Tarefas se algum programa fica usando a CPU em segundo plano."
                        : "Use o modo de energia Equilibrado (Configurações › Energia; o Desempenho deixa o processador acelerado o tempo todo) e veja no Monitor do Sistema se algum programa fica usando a CPU em segundo plano."));
        }

        if (hasGpu && s.Last30GpuWh > s.Last30CpuWh * 1.2 && s.Last30GpuWh > 1000)
            tips.Add(new(1, "A placa de vídeo é quem mais gasta",
                $"Nos jogos, limite o FPS na taxa do monitor (V-Sync, ou \"Taxa máxima de quadros\" no Painel de Controle NVIDIA). A {(string.IsNullOrEmpty(gpuName) ? "placa de vídeo" : gpuName)} trabalha menos, esquenta menos e a imagem continua fluida."));

        if (p.MonitorWatts <= 0)
            tips.Add(new(0, "O monitor não está na conta",
                "Se quiser incluir, coloque os watts dele em Ajustes da estimativa (um monitor de 24 polegadas gasta uns 20 a 30 W; o valor está na etiqueta de trás)."));

        tips.Add(new(0, "Perfil de ventoinha quase não muda a conta",
            "Cada ventoinha gasta de 1 a 3 W. O que pesa é o processador e a placa de vídeo. Um perfil mais calmo fora dos jogos ajuda no barulho, não no bolso."));
        return tips;
    }

    public static string AiContext(EnergyTracker t, EnergySummary s, AppConfig cfg, HardwareService hw)
    {
        var p = cfg.Energy;
        var now = t.Now;
        float tariff = p.TariffKwh;
        string R(double wh) => $"{EnergyMath.Kwh(wh)} (≈ {EnergyMath.Money(wh / 1000 * tariff)})";
        var sb = new StringBuilder();
        sb.AppendLine($"PC: processador {hw.CpuTemp?.Hardware.Name ?? "?"}, placa de vídeo {hw.GpuTemp?.Hardware.Name ?? "?"}, placa-mãe {hw.BoardName}.");
        sb.AppendLine($"Origem dos números: processador {EnergyMath.SourceText(now.CpuSrc)}, placa de vídeo {EnergyMath.SourceText(now.GpuSrc)}. " +
                      $"Resto do PC estimado em {p.RestWatts:0} W, fonte com {p.PsuEfficiency:0}% de eficiência, monitor {(p.MonitorWatts > 0 ? $"{p.MonitorWatts:0} W" : "fora da conta")}.");
        var st = TariffTable.Find(p.State);
        string where = st != null ? $" ({st.Name}, {st.Company}, bandeira {TariffTable.FlagName(p.EffectiveFlag)?.ToLowerInvariant()}, com impostos)" : " (digitada pelo usuário)";
        sb.AppendLine($"Tarifa: {EnergyMath.Money(tariff)} por kWh{where}. Meta do mês: {(p.MonthlyGoal > 0 ? EnergyMath.Money(p.MonthlyGoal) : "sem meta")}.");
        sb.AppendLine($"Agora: {now.Wall:0} W na tomada (processador {now.Cpu:0} W, placa de vídeo {now.Gpu:0} W).");
        double days = Math.Max(1, s.TrackedDays30);
        sb.AppendLine($"Últimos {days:0} dias medidos: total {R(s.Last30Wh)}; por dia {R(s.Last30Wh / days)}; ligado {EnergyMath.Num(s.Last30OnSec / 3600 / days)} h por dia, " +
                      $"dos quais {EnergyMath.Num(s.Last30LightSec / 3600 / days)} h em uso leve ou parado ({R(s.Last30LightWh)} no total); processador {EnergyMath.Kwh(s.Last30CpuWh)}, placa de vídeo {EnergyMath.Kwh(s.Last30GpuWh)}; pico {s.Peak30:0} W.");
        sb.AppendLine($"Mês da conta (desde {s.PeriodStart:dd/MM}): {R(s.PeriodWh)}; previsão para {s.PeriodEnd:dd/MM}: {R(s.ForecastWh)}{(s.ForecastRough ? " (pouca medição ainda)" : "")}.");
        sb.AppendLine("Por dia (data: kWh, horas ligado, horas em uso leve):");
        foreach (var (day, d) in t.LastDays(14))
            if (d != null && d.OnSec > 60)
                sb.AppendLine($"- {day:dd/MM}: {EnergyMath.Num(d.Wh / 1000, "0.00")} kWh, {EnergyMath.Num(d.OnSec / 3600)} h, leve {EnergyMath.Num(d.LightSec / 3600)} h");
        var games = t.GamesSince(30);
        if (games.Count > 0)
        {
            sb.AppendLine("Jogos nos últimos 30 dias:");
            foreach (var g in games.Take(8))
                sb.AppendLine($"- {g.Name}: {g.Sessions} sessão(ões), {EnergyMath.Hours(g.Seconds)}, {R(g.Wh)}, média {(g.Seconds > 0 ? g.Wh * 3600 / g.Seconds : 0):0} W");
        }
        sb.AppendLine($"Perfil de ventoinhas ativo: {cfg.ActiveProfile}.");
        return sb.ToString();
    }

    public const string AiSystem =
        "Você é um especialista em consumo de energia de computadores e ajuda um usuário brasileiro leigo a gastar menos na conta de luz. " +
        "Recebe um resumo do consumo do PC dele (os watts do processador e da placa de vídeo vêm dos sensores; o resto do PC e as perdas da fonte são estimativas) " +
        "e responde em português do Brasil, em texto simples sem Markdown, com no máximo 8 frases curtas. " +
        "Dê de 3 a 5 dicas concretas em ordem de economia e diga quanto cada uma economiza por mês em reais quando der para estimar com os números do resumo. " +
        "Vale considerar: suspender o PC quando fica parado, o plano (ou modo) de energia do sistema, limitar o FPS nos jogos, limite de energia da placa de vídeo e desligar o monitor. " +
        "Seja honesto: ventoinhas gastam pouco (1 a 3 W cada) e mudar o perfil delas quase não muda a conta. Não invente dados que não estão no resumo.";
}

/// <summary>O que chega do outro sistema (o mesmo formato do Export).</summary>
public sealed class EnergyImport
{
    public string? Id { get; set; }
    public string? Os { get; set; }
    public DateTime Updated { get; set; }
    public DateTime? Since { get; set; }
    public List<string>? Machine { get; set; }
    public List<EnergyDay>? Days { get; set; }
    public List<GameEnergy>? Games { get; set; }
}
