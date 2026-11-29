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
    DateTime _lastSave = DateTime.UtcNow, _lastGoal = DateTime.MinValue;
    bool _dirty;

    public static string FilePath => Path.Combine(AppConfig.Folder, "energia.json");
    public PowerReading Now { get; private set; }
    public bool HasReading { get; private set; }
    public EnergyData Data => _data;
    /// <summary>Aviso da meta do mês (título, texto).</summary>
    public event Action<string, string>? Warn;

    public EnergyTracker(AppConfig cfg, HardwareService hw)
    {
        _cfg = cfg; _hw = hw;
        _data = Load() ?? new EnergyData();
        _data.Days ??= new();
        _data.Games ??= new();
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
            if ((now - _lastGoal).TotalSeconds >= 30) { _lastGoal = now; CheckGoal(); }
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
        return _data.Games.Where(g => g.Start >= since)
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
        foreach (var d in _data.Days) map[d.Day] = d;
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
        foreach (var d in _data.Days)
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
        if (since > now) since = now;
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

    /// <summary>A meta mudou: pode avisar de novo neste mês.</summary>
    public void ResetWarnings()
    {
        _data.WarnedNear = _data.WarnedOver = _data.WarnedForecast = null;
        _lastGoal = DateTime.MinValue;
        _dirty = true;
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
                $"Ela usa {EnergyMath.Hours(s.MeasuredSec)} de medição. Fica mais certa depois de alguns dias com a Central do PC aberta (ela já inicia com o Windows)."));

        double lightH = s.Last30LightSec / 3600 / Math.Max(1, s.TrackedDays30);
        double lightCost = s.Last30LightWh / 1000 * tariff * scale;
        if (lightH >= 1.5 && lightCost >= 1)
            tips.Add(new(1, $"PC ligado em uso leve ou parado: {EnergyMath.Num(lightH)} h por dia",
                $"Isso custa cerca de {EnergyMath.Money(lightCost)} por mês. Se parte desse tempo é o PC esperando, coloque o Windows para suspender depois de 15 a 30 minutos sem uso (Configurações › Sistema › Energia). Suspenso ele gasta quase nada e volta em segundos."));

        if (s.Last30LightSec > 1800 && now.CpuSrc == PowerSource.Sensor)
        {
            double cpuLight = s.Last30LightCpuWh / (s.Last30LightSec / 3600);
            if (cpuLight > 40)
                tips.Add(new(1, $"O processador gasta {cpuLight:0} W mesmo em uso leve",
                    "Use o plano de energia Equilibrado do Windows (o Alto desempenho deixa o processador acelerado o tempo todo) e veja no Gerenciador de Tarefas se algum programa fica usando a CPU em segundo plano."));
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
        sb.AppendLine($"Tarifa: {EnergyMath.Money(tariff)} por kWh. Meta do mês: {(p.MonthlyGoal > 0 ? EnergyMath.Money(p.MonthlyGoal) : "sem meta")}.");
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
        "Vale considerar: suspender o PC quando fica parado, plano de energia do Windows, limitar o FPS nos jogos, limite de energia da placa de vídeo e desligar o monitor. " +
        "Seja honesto: ventoinhas gastam pouco (1 a 3 W cada) e mudar o perfil delas quase não muda a conta. Não invente dados que não estão no resumo.";
}
