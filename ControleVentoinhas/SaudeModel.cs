using System.Globalization;

namespace ControleVentoinhas;

// =====================================================================================
//  Saúde do resfriamento (3.20): o que o PC manda para a aba Saúde (Windows, Linux e celular).
//  - Desgaste das ventoinhas: a rotação no mesmo % ao longo das semanas.
//  - Antes e depois: teste padronizado de 10 minutos para comparar limpeza / pasta térmica.
//  - Silêncio: o celular mede o barulho e o PC segura as curvas abaixo de um limite em dB.
//  - Horas ligadas por mês, com o custo de cada sistema (Windows e Linux).
//  Este arquivo é comum ao programa do PC, ao serviço do Linux, à janela do Linux e ao app.
// =====================================================================================

/// <summary>Tudo da aba Saúde (GET /api/saude).</summary>
public sealed class SaudeInfo
{
    public List<FanWearInfo> Fans { get; set; } = new();
    public CoolingTestRun? Running { get; set; }
    public List<CoolingTestResult> Tests { get; set; } = new();
    public CoolingCompare? Compare { get; set; }
    public NoiseInfo Noise { get; set; } = new();
    public List<MonthUsage> Months { get; set; } = new();
    /// <summary>Preço do kWh usado no custo dos meses (R$, a tarifa de agora).</summary>
    public float TariffKwh { get; set; }
    /// <summary>"Windows" ou "Linux": o sistema que respondeu.</summary>
    public string ThisOs { get; set; } = "";
}

/// <summary>Desgaste de uma ventoinha: a rotação num mesmo % comparada com a das primeiras semanas.</summary>
public sealed class FanWearInfo
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public bool IsGpu { get; set; }
    /// <summary>-1 = ainda aprendendo, 0 = boa, 1 = atenção (gastando), 2 = trocar logo.</summary>
    public int Level { get; set; } = -1;
    /// <summary>Frase pronta para a tela.</summary>
    public string Text { get; set; } = "";
    /// <summary>Dias com medida (no % comparado).</summary>
    public int Days { get; set; }
    /// <summary>Dias que faltam para dar o primeiro resultado (0 quando já tem).</summary>
    public int DaysLeft { get; set; }
    /// <summary>% em que a rotação é comparada (o que a ventoinha mais usou).</summary>
    public int? Percent { get; set; }
    public float? BaseRpm { get; set; }
    public float? NowRpm { get; set; }
    /// <summary>Quanto a rotação caiu desde o começo (%; negativo = subiu).</summary>
    public float? DropPct { get; set; }
    /// <summary>Tendência: quanto cai por mês (% da rotação do começo; negativo = está caindo).</summary>
    public float? PerMonthPct { get; set; }
    /// <summary>Semanas até perder 20% da rotação, no ritmo de agora (null = não está caindo).</summary>
    public int? WeeksLeft { get; set; }
    /// <summary>Média de cada dia (para o gráfico).</summary>
    public List<WearPoint> Points { get; set; } = new();
}

public sealed class WearPoint
{
    public string Date { get; set; } = "";
    public float Rpm { get; set; }
}

/// <summary>Resultado de um teste de resfriamento (o mesmo roteiro sempre: repouso, carga e esfriar).</summary>
public sealed class CoolingTestResult
{
    public long Id { get; set; }
    public DateTime At { get; set; }
    public string Label { get; set; } = "";
    /// <summary>"antes", "depois" ou "outro".</summary>
    public string Kind { get; set; } = "outro";
    public bool Complete { get; set; }
    /// <summary>Por que parou antes do fim, ou um aviso (PC em uso durante o repouso).</summary>
    public string? Note { get; set; }
    /// <summary>% fixo das ventoinhas durante o teste (o mesmo sempre, para comparar).</summary>
    public float FanPercent { get; set; }
    public float? IdleCpu { get; set; }
    public float? IdleGpu { get; set; }
    public float? LoadCpu { get; set; }
    public float? LoadCpuMax { get; set; }
    /// <summary>Placa de vídeo no fim da carga do processador (mostra o ar quente dentro do gabinete).</summary>
    public float? LoadGpu { get; set; }
    /// <summary>Quantos °C o processador caiu no primeiro minuto depois da carga.</summary>
    public float? CoolDrop { get; set; }
    /// <summary>Temperatura do ambiente na hora do teste (sala, digitada, ou o clima lá fora).</summary>
    public float? Ambient { get; set; }
    /// <summary>"sala" (digitada) ou "clima" (lá fora, aproximado).</summary>
    public string? AmbientSource { get; set; }
    public float? CpuWatts { get; set; }
    public float? CpuClock { get; set; }
    /// <summary>Uso do processador no repouso (%; alto = tinha algo rodando e o repouso não vale tanto).</summary>
    public float? IdleLoad { get; set; }
    /// <summary>Temperatura do processador a cada 5 s, do começo ao fim.</summary>
    public List<float> Trace { get; set; } = new();
}

/// <summary>Teste rodando agora.</summary>
public sealed class CoolingTestRun
{
    public string Label { get; set; } = "";
    public string Kind { get; set; } = "outro";
    /// <summary>"repouso", "carga" ou "esfriando".</summary>
    public string Phase { get; set; } = "repouso";
    public int Elapsed { get; set; }
    public int Total { get; set; }
    public float? Cpu { get; set; }
    public List<float> Trace { get; set; } = new();
}

/// <summary>Quanto melhorou de um teste para o outro (positivo = mais frio agora).</summary>
public sealed class CoolingCompare
{
    public long BeforeId { get; set; }
    public long AfterId { get; set; }
    public string BeforeLabel { get; set; } = "";
    public string AfterLabel { get; set; } = "";
    public float? LoadGain { get; set; }
    public float? IdleGain { get; set; }
    public float? GpuGain { get; set; }
    /// <summary>Esfriou quantos °C a mais no primeiro minuto.</summary>
    public float? CoolGain { get; set; }
    /// <summary>true = descontou a diferença da temperatura do ambiente entre os dois dias.</summary>
    public bool Normalized { get; set; }
    public string Text { get; set; } = "";
}

/// <summary>Silêncio: o limite de barulho e o que o PC está fazendo com ele.</summary>
public sealed class NoiseInfo
{
    public bool Enabled { get; set; }
    public float LimitDb { get; set; } = 38;
    /// <summary>Barulho medido pelo celular em cada % (todas as ventoinhas juntas).</summary>
    public List<NoisePoint> Points { get; set; } = new();
    public DateTime? MeasuredAt { get; set; }
    /// <summary>Teto das ventoinhas agora (%); null = sem teto.</summary>
    public float? CapPercent { get; set; }
    /// <summary>Ajuste fino ao vivo (pontos de %), vindo do celular medindo agora.</summary>
    public float Trim { get; set; }
    public float? LiveDb { get; set; }
    public DateTime? LiveAt { get; set; }
    /// <summary>Acima desta temperatura (processador ou placa de vídeo) o limite é ignorado.</summary>
    public float ReleaseTemp { get; set; } = 80;
    /// <summary>true = está quente e o limite foi liberado agora.</summary>
    public bool Released { get; set; }
    /// <summary>% em que as ventoinhas estão presas agora pela medição (null = nenhuma).</summary>
    public float? HoldPercent { get; set; }
    public string Text { get; set; } = "";
}

public sealed class NoisePoint
{
    public float Pct { get; set; }
    public float Db { get; set; }
}

/// <summary>Horas ligadas e custo de um mês, de um sistema.</summary>
public sealed class MonthUsage
{
    /// <summary>"yyyy-MM".</summary>
    public string Month { get; set; } = "";
    public string Os { get; set; } = "";
    public bool Self { get; set; }
    public double Hours { get; set; }
    public double Kwh { get; set; }
    public double Cost { get; set; }
}

/// <summary>Contas da aba Saúde que não dependem do hardware (dá para testar e usar no celular).</summary>
public static class SaudeMath
{
    /// <summary>Roteiro do teste de resfriamento (segundos).</summary>
    public const int IdleSec = 120, LoadSec = 360, CoolSec = 120, TotalSec = IdleSec + LoadSec + CoolSec;
    /// <summary>% das ventoinhas no teste: igual em todos, para dar para comparar.</summary>
    public const float TestFanPercent = 60;
    /// <summary>Para dar o primeiro resultado de desgaste.</summary>
    public const int WearMinDays = 10, WearMinSpan = 14;

    /// <summary>
    /// Analisa a rotação de cada dia (no mesmo %) e diz se a ventoinha está gastando.
    /// days: (data, média de RPM, quantas leituras), do mais antigo ao mais novo.
    /// </summary>
    public static void AnalyzeWear(FanWearInfo f, IReadOnlyList<(DateTime Day, float Rpm, int N)> days)
    {
        f.Days = days.Count;
        f.Points = days.Select(d => new WearPoint { Date = d.Day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), Rpm = MathF.Round(d.Rpm) }).ToList();
        int span = days.Count == 0 ? 0 : (int)(days[^1].Day - days[0].Day).TotalDays + 1;
        if (days.Count < WearMinDays || span < WearMinSpan)
        {
            f.Level = -1;
            f.DaysLeft = Math.Max(WearMinDays - days.Count, WearMinSpan - span);
            f.Text = days.Count == 0
                ? "Aprendendo: precisa de alguns minutos com a ventoinha num % parado."
                : $"Aprendendo: {days.Count} dia(s) medido(s). Primeiro resultado em uns {f.DaysLeft} dia(s).";
            if (days.Count > 0) f.NowRpm = days[^1].Rpm;
            return;
        }
        f.DaysLeft = 0;
        int k = Math.Clamp(days.Count / 3, 3, 7);
        float baseRpm = Weighted(days.Take(k)), nowRpm = Weighted(days.Skip(days.Count - k));
        f.BaseRpm = MathF.Round(baseRpm);
        f.NowRpm = MathF.Round(nowRpm);
        float drop = baseRpm > 0 ? (baseRpm - nowRpm) / baseRpm * 100 : 0;
        f.DropPct = MathF.Round(drop, 1);

        // Tendência (mínimos quadrados): RPM por dia → % da rotação do começo por mês
        double t0 = days[0].Day.ToOADate(), sx = 0, sy = 0, sxx = 0, sxy = 0;
        foreach (var d in days) { double x = d.Day.ToOADate() - t0; sx += x; sy += d.Rpm; sxx += x * x; sxy += x * d.Rpm; }
        int n = days.Count;
        double den = n * sxx - sx * sx;
        float slopePerDay = den > 1e-9 ? (float)((n * sxy - sx * sy) / den) : 0;
        float perMonth = baseRpm > 0 ? slopePerDay * 30 / baseRpm * 100 : 0;
        f.PerMonthPct = MathF.Round(perMonth, 1);
        if (perMonth < -0.5f && drop < 20)
            f.WeeksLeft = Math.Clamp((int)MathF.Ceiling((20 - drop) / (-perMonth / 30 * 7)), 1, 520);

        if (drop >= 15) f.Level = 2;
        else if (drop >= 7 || (drop >= 4 && perMonth <= -4)) f.Level = 1;
        else f.Level = 0;

        f.Text = f.Level switch
        {
            2 => $"Gastando: gira {drop:0}% mais devagar que no começo ({baseRpm:0} → {nowRpm:0} RPM em {f.Percent}%). Vale limpar o eixo ou trocar.",
            1 => $"Atenção: {drop:0}% mais devagar que no começo" + (f.WeeksLeft is int w ? $"; no ritmo de agora perde 20% em ~{Weeks(w)}." : "."),
            _ => drop >= 2 && f.WeeksLeft is int w2
                ? $"Boa. Caiu {drop:0.#}% desde o começo; no ritmo de agora perde 20% em ~{Weeks(w2)}."
                : $"Boa: gira igual ao começo ({nowRpm:0} RPM em {f.Percent}%).",
        };
    }

    static float Weighted(IEnumerable<(DateTime Day, float Rpm, int N)> d)
    {
        double s = 0, n = 0;
        foreach (var x in d) { double w = Math.Sqrt(Math.Max(1, x.N)); s += x.Rpm * w; n += w; }
        return n > 0 ? (float)(s / n) : 0;
    }

    public static string Weeks(int w) => w >= 104 ? $"{w / 52} anos" : w >= 9 ? $"{(w + 2) / 4} meses" : w == 1 ? "1 semana" : $"{w} semanas";

    /// <summary>
    /// Barulho estimado num % (interpolação da medição). null = sem medição.
    /// </summary>
    public static float? NoiseAt(IReadOnlyList<NoisePoint> pts, float pct)
    {
        if (pts.Count == 0) return null;
        var s = pts.OrderBy(p => p.Pct).ToList();
        if (pct <= s[0].Pct) return s[0].Db;
        if (pct >= s[^1].Pct) return s[^1].Db;
        for (int i = 1; i < s.Count; i++)
            if (pct <= s[i].Pct)
            {
                float t = (pct - s[i - 1].Pct) / Math.Max(0.01f, s[i].Pct - s[i - 1].Pct);
                return s[i - 1].Db + t * (s[i].Db - s[i - 1].Db);
            }
        return s[^1].Db;
    }

    /// <summary>
    /// Maior % em que o barulho medido fica no limite (de 1 em 1%). Se nem o menor % fica abaixo,
    /// devolve o menor % medido (as ventoinhas não podem parar por causa do barulho).
    /// </summary>
    public static float? CapFor(IReadOnlyList<NoisePoint> pts, float limitDb)
    {
        if (pts.Count < 2) return null;
        float lo = pts.Min(p => p.Pct), hi = pts.Max(p => p.Pct);
        float best = lo;
        // O barulho medido pode subir e descer um pouco (ruído da medição): o teto é o maior % antes de passar do limite
        for (float p = lo; p <= hi + 0.01f; p += 1)
        {
            if (NoiseAt(pts, p) is float db && db <= limitDb + 0.05f) best = p;
            else break;
        }
        return best >= hi - 0.01f ? 100 : best;
    }

    /// <summary>Compara dois testes (positivo = melhorou). Desconta a diferença do ambiente quando os dois têm.</summary>
    public static CoolingCompare Compare(CoolingTestResult before, CoolingTestResult after)
    {
        var c = new CoolingCompare { BeforeId = before.Id, AfterId = after.Id, BeforeLabel = before.Label, AfterLabel = after.Label };
        float amb = 0;
        if (before.Ambient is float a1 && after.Ambient is float a2) { amb = a2 - a1; c.Normalized = true; }
        static float? Gain(float? b, float? a, float amb) => b is float x && a is float y ? MathF.Round(x - (y - amb), 1) : null;
        c.LoadGain = Gain(before.LoadCpu, after.LoadCpu, amb);
        c.IdleGain = Gain(before.IdleCpu, after.IdleCpu, amb);
        c.GpuGain = Gain(before.LoadGpu, after.LoadGpu, amb);
        c.CoolGain = before.CoolDrop is float d1 && after.CoolDrop is float d2 ? MathF.Round(d2 - d1, 1) : null;
        string ambTxt = c.Normalized
            ? (Math.Abs(amb) >= 0.5f ? $" (já descontando {Math.Abs(amb):0.#} °C de ambiente {(amb > 0 ? "mais quente" : "mais frio")})" : "")
            : " (sem a temperatura do ambiente: vale se os dois dias estavam parecidos)";
        if (c.LoadGain is float g)
            c.Text = Math.Abs(g) < 1
                ? $"Ficou praticamente igual em carga ({Signed(g)} °C){ambTxt}."
                : g > 0 ? $"Melhorou {g:0.#} °C no processador em carga{ambTxt}."
                        : $"Piorou {-g:0.#} °C no processador em carga{ambTxt}. Confira se a pasta e o cooler ficaram bem assentados.";
        else c.Text = "Os testes não têm a medida em carga para comparar.";
        return c;
    }

    public static string Signed(float v) => v > 0 ? "+" + v.ToString("0.#", CultureInfo.GetCultureInfo("pt-BR")) : v.ToString("0.#", CultureInfo.GetCultureInfo("pt-BR"));

    /// <summary>Escolhe o par para comparar: o último "depois" com o "antes" mais recente antes dele; senão os dois últimos completos.</summary>
    public static (CoolingTestResult Before, CoolingTestResult After)? PickPair(IReadOnlyList<CoolingTestResult> tests)
    {
        var ok = tests.Where(t => t.Complete && t.LoadCpu != null).OrderBy(t => t.At).ToList();
        if (ok.Count < 2) return null;
        var after = ok.LastOrDefault(t => t.Kind == "depois");
        if (after != null && ok.LastOrDefault(t => t.Kind == "antes" && t.At < after.At) is { } before) return (before, after);
        return (ok[^2], ok[^1]);
    }

    public static string PhaseName(string phase) => phase switch { "repouso" => "Repouso", "carga" => "Carga no processador", "esfriando" => "Esfriando", _ => phase };

    public static string KindName(string kind) => kind switch { "antes" => "Antes", "depois" => "Depois", _ => "Teste" };

    static readonly string[] MonthNames = { "jan", "fev", "mar", "abr", "mai", "jun", "jul", "ago", "set", "out", "nov", "dez" };
    /// <summary>"2026-11" → "nov/26".</summary>
    public static string MonthShort(string ym) =>
        ym.Length >= 7 && int.TryParse(ym[5..7], out int m) && m is >= 1 and <= 12 ? $"{MonthNames[m - 1]}/{ym[2..4]}" : ym;

    public static string Money(double v) => "R$ " + v.ToString("0.00", CultureInfo.GetCultureInfo("pt-BR"));
    public static string Hours(double h) => h >= 10 ? $"{h:0} h" : h >= 1 ? $"{h:0.#} h".Replace('.', ',') : $"{h * 60:0} min";
}
