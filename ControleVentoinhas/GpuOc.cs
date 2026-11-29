using System.Diagnostics.Eventing.Reader;
using System.Text;
using System.Text.Json;
using Anthropic;
using Anthropic.Models.Beta;
using Anthropic.Models.Beta.Messages;

namespace ControleVentoinhas;

// ================================ Configuração ================================

/// <summary>Overclock da placa de vídeo (guardado no config.json).</summary>
public class GpuOcPrefs
{
    /// <summary>O usuário leu e aceitou o aviso de risco.</summary>
    public bool RisksAccepted { get; set; }
    /// <summary>Aplica o overclock estável de um jogo quando ele abre e volta ao padrão quando fecha.</summary>
    public bool AutoApplyGames { get; set; } = true;
    public List<GpuOcProfile> Profiles { get; set; } = new();
    /// <summary>Resultados de todos os testes nesta placa (a "memória" que a IA usa para não repetir erro).</summary>
    public List<GpuOcAttempt> Attempts { get; set; } = new();

    public void EnsureDefaults()
    {
        Profiles ??= new();
        Attempts ??= new();
        if (Attempts.Count > 120) Attempts.RemoveRange(0, Attempts.Count - 120);
    }
}

/// <summary>Overclock de um cenário (um jogo ou "uso geral").</summary>
public class GpuOcProfile
{
    /// <summary>Nome do .exe do jogo, ou "geral".</summary>
    public string Key { get; set; } = GpuOc.GeneralKey;
    public string Name { get; set; } = "Uso geral";
    public string Priority { get; set; } = "";
    public string Gpu { get; set; } = "";
    /// <summary>O que a IA sugeriu (alvo do teste).</summary>
    public GpuOcSettings Target { get; set; } = GpuOcSettings.Stock;
    /// <summary>O último valor que passou no teste (null = nunca testado).</summary>
    public GpuOcSettings? Stable { get; set; }
    public float MaxTemp { get; set; } = 83;
    public int MinutesPerStep { get; set; } = 3;
    public string Explanation { get; set; } = "";
    public string Status { get; set; } = "Não testado";
    /// <summary>O PC travou com este overclock aplicado: não aplicar sozinho até testar de novo.</summary>
    public bool Suspect { get; set; }
    public DateTime Updated { get; set; }
}

public class GpuOcAttempt
{
    public DateTime When { get; set; }
    public string Gpu { get; set; } = "";
    public string Key { get; set; } = "";
    public GpuOcSettings Settings { get; set; } = GpuOcSettings.Stock;
    public bool Ok { get; set; }
    public string Reason { get; set; } = "";
    public float MaxTempSeen { get; set; }
}

// ================================ Limites ================================

/// <summary>
/// Limites fixos que nem a IA nem o usuário passam. O driver ainda aplica os limites dele (vBIOS),
/// e o programa não mexe em tensão.
/// </summary>
public static class GpuOc
{
    public const string GeneralKey = "geral";
    public const int MaxCore = 200;          // MHz acima do padrão
    public const int MaxMem = 1000;          // MHz acima do padrão (escala da NVML)
    public const int MinCore = -200;
    public const int MaxPowerPercent = 115;
    public const int MinPowerPercent = 60;
    public const int CoreStep = 30;
    public const int MemStep = 150;
    public const float MaxTestTemp = 85;
    /// <summary>Margem tirada do último valor bom quando um passo falha.</summary>
    public const int CoreMargin = 15, MemMargin = 100;

    public static GpuOcSettings Clamp(GpuOcSettings s, IGpuTuner t) => new(
        t.CanCore ? Math.Clamp(s.CoreOffset, Math.Max(MinCore, t.CoreRange.Min), Math.Min(MaxCore, t.CoreRange.Max)) : 0,
        t.CanMem ? Math.Clamp(s.MemOffset, Math.Max(0, t.MemRange.Min), Math.Min(MaxMem, t.MemRange.Max)) : 0,
        t.CanPower ? Math.Clamp(s.PowerPercent, Math.Max(MinPowerPercent, t.PowerRange.Min), Math.Min(MaxPowerPercent, Math.Max(100, t.PowerRange.Max))) : 100);

    /// <summary>Tira a margem de segurança (nunca abaixo do padrão).</summary>
    public static GpuOcSettings WithMargin(GpuOcSettings s) => new(
        s.CoreOffset > 0 ? Math.Max(0, s.CoreOffset - CoreMargin) : s.CoreOffset,
        Math.Max(0, s.MemOffset - MemMargin), s.PowerPercent);

    /// <summary>Divide o caminho do ponto de partida até o alvo em passos pequenos.</summary>
    public static List<GpuOcSettings> Steps(GpuOcSettings from, GpuOcSettings to)
    {
        int dc = to.CoreOffset - from.CoreOffset, dm = to.MemOffset - from.MemOffset;
        int n = Math.Clamp(Math.Max((int)Math.Ceiling(Math.Abs(dc) / (double)CoreStep), (int)Math.Ceiling(Math.Abs(dm) / (double)MemStep)), 1, 8);
        var list = new List<GpuOcSettings>();
        for (int i = 1; i <= n; i++)
            list.Add(new GpuOcSettings(from.CoreOffset + dc * i / n, from.MemOffset + dm * i / n, to.PowerPercent));
        return list;
    }

    /// <summary>
    /// Já falhou um valor igual ou menor que este? (mesma placa). Usado para não testar de novo algo que já travou.
    /// </summary>
    public static GpuOcAttempt? KnownFailure(GpuOcPrefs p, string gpu, GpuOcSettings s) =>
        p.Attempts.LastOrDefault(a => !a.Ok && a.Gpu == gpu && a.Reason != "parado pelo usuário" && !a.Reason.StartsWith("temperatura") &&
                                      a.Settings.CoreOffset <= s.CoreOffset && a.Settings.MemOffset <= s.MemOffset &&
                                      (a.Settings.CoreOffset > 0 || a.Settings.MemOffset > 0));
}

// ================================ Proteção contra travamento ================================

/// <summary>
/// Arquivo gravado no disco ANTES de cada mudança. Se o PC travar (tela azul, congelou, desligou) com o
/// overclock aplicado, na próxima vez que o programa abrir ele sabe o que estava sendo testado.
/// </summary>
public static class GpuOcGuard
{
    public sealed class State
    {
        public string Phase { get; set; } = "padrao";   // padrao | testando | aplicado
        public string Key { get; set; } = "";
        public GpuOcSettings Settings { get; set; } = GpuOcSettings.Stock;
        public GpuOcSettings? LastGood { get; set; }
        public DateTime When { get; set; }
    }

    static string FilePath => Path.Combine(AppConfig.Folder, "overclock-estado.json");

    public static void Mark(string phase, string key, GpuOcSettings s, GpuOcSettings? lastGood = null)
    {
        try
        {
            Directory.CreateDirectory(AppConfig.Folder);
            var json = JsonSerializer.SerializeToUtf8Bytes(new State { Phase = phase, Key = key, Settings = s, LastGood = lastGood, When = DateTime.Now });
            using var fs = new FileStream(FilePath, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough);
            fs.Write(json);
            fs.Flush(true);
        }
        catch { }
    }

    public static State? Read()
    {
        try { return File.Exists(FilePath) ? JsonSerializer.Deserialize<State>(File.ReadAllBytes(FilePath)) : null; }
        catch { return null; }
    }

    /// <summary>O Windows registrou que o driver de vídeo travou e foi reiniciado (TDR) desde este instante?</summary>
    public static bool DriverResetSince(DateTime since)
    {
        try
        {
            string t = since.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffZ");
            var q = new EventLogQuery("System", PathType.LogName,
                $"*[System[(EventID=4101 or Provider[@Name='nvlddmkm']) and (Level=1 or Level=2 or Level=3) and TimeCreated[@SystemTime>='{t}']]]");
            using var r = new EventLogReader(q);
            using var e = r.ReadEvent();
            return e != null;
        }
        catch { return false; }
    }
}

// ================================ IA ================================

public sealed record GpuOcProposal(string Explanation, string Warnings, GpuOcSettings Target, float MaxTemp, int MinutesPerStep, List<CurvePoint>? FanCurve);

public static class GpuOcAdvisor
{
    const string Model = "claude-opus-5-5";

    public static readonly string[] Priorities = { "Mais desempenho", "Equilibrado", "Mais frio e silencioso" };

    const string SystemPrompt = """
        Você é um especialista em overclock de placas de vídeo e ajuda um usuário brasileiro leigo.
        Um programa no PC dele aplica e testa o overclock sozinho, em passos pequenos, e volta ao padrão se travar, se o driver reiniciar ou se esquentar demais.
        Você só escolhe o ALVO. Use o que você sabe sobre este modelo de placa (margem típica de clock e memória, consumo, temperaturas comuns),
        o cenário (o jogo e a prioridade), os datalogs das sessões desse jogo e o histórico de testes nesta placa.

        O que dá para ajustar:
        - core_offset_mhz: offset do clock do núcleo (0 = padrão). Pode ser negativo para economizar energia.
        - mem_offset_mhz: offset do clock da memória, na mesma escala do "clock da memória agora" informado (o programa usa a NVML).
          Atenção: nessa escala, o valor costuma ser metade do que o MSI Afterburner mostra.
        - power_percent: limite de energia em % do padrão (100 = padrão).
        - Tensão não é ajustável (o programa não mexe em tensão).

        Regras:
        - Respeite as faixas informadas (do driver e do programa). O programa corta qualquer valor fora delas.
        - Seja conservador: prefira um alvo que quase toda placa desse modelo aguenta, e não o recorde.
        - Nunca proponha um valor igual ou maior que um que já FALHOU por instabilidade nesta placa (núcleo e memória). Fique pelo menos 15 MHz abaixo no núcleo e 100 MHz abaixo na memória.
        - Se já existe um valor estável e a prioridade é desempenho, pode subir um pouco a partir dele.
        - "Mais frio e silencioso": reduza o limite de energia (por exemplo 80 a 90%) e use um offset pequeno no núcleo para manter o desempenho; memória pode ficar no padrão.
        - "Equilibrado": limite de energia perto de 100%, offset moderado.
        - "Mais desempenho": pode subir o limite de energia até o máximo permitido, mas só se as temperaturas dos datalogs deixarem folga.
        - Se a GPU já passa de 80 °C nos datalogs, não aumente o limite de energia; sugira uma curva da ventoinha da GPU mais forte.
        - max_temp_c: temperatura do núcleo em que o teste deve parar (entre 70 e 85).
        - minutes_per_step: minutos de teste com o jogo rodando em cada passo (2 a 6).
        - gpu_fan_curve: curva sugerida para a ventoinha da placa (2 a 6 pontos, temperatura °C crescente → velocidade %, terminando em 100% até 85 °C). Lista vazia se a atual já serve.
        - explanation: 3 a 5 frases simples em português do Brasil: o que vai ser feito, por quê, e o ganho esperado (em % aproximado, sem prometer).
        - warnings: 1 ou 2 frases sobre riscos ou cuidados específicos deste caso (ou vazio).
        """;

    static Dictionary<string, JsonElement> Schema()
    {
        object point = new { type = "object", additionalProperties = false, required = new[] { "temp", "percent" },
            properties = new { temp = new { type = "number" }, percent = new { type = "number" } } };
        var root = new
        {
            type = "object", additionalProperties = false,
            required = new[] { "explanation", "warnings", "core_offset_mhz", "mem_offset_mhz", "power_percent", "max_temp_c", "minutes_per_step", "gpu_fan_curve" },
            properties = new
            {
                explanation = new { type = "string" },
                warnings = new { type = "string" },
                core_offset_mhz = new { type = "integer" },
                mem_offset_mhz = new { type = "integer" },
                power_percent = new { type = "integer" },
                max_temp_c = new { type = "number" },
                minutes_per_step = new { type = "integer" },
                gpu_fan_curve = new { type = "array", items = point },
            }
        };
        var el = JsonSerializer.SerializeToElement(root);
        return el.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.Clone());
    }

    /// <summary>Resumo para a IA: só hardware, números das sessões e resultados de testes (nada pessoal).</summary>
    public static string BuildContext(AppConfig cfg, HardwareService hw, IGpuTuner t, string key, string scenario, string priority)
    {
        var st = t.Read();
        var sb = new StringBuilder();
        sb.AppendLine($"Placa de vídeo: {t.Name} (driver {t.Driver}). CPU: {hw.CpuTemp?.Hardware.Name}. Placa-mãe: {hw.BoardName}.");
        sb.AppendLine($"Cenário: {scenario}");
        sb.AppendLine($"Prioridade: {priority}");
        sb.AppendLine();
        sb.AppendLine("Faixas permitidas (já somando os limites do driver e os do programa):");
        var lo = GpuOc.Clamp(new GpuOcSettings(-9999, -9999, 0), t);
        var hi = GpuOc.Clamp(new GpuOcSettings(9999, 9999, 999), t);
        sb.AppendLine(t.CanCore ? $"- core_offset_mhz: {lo.CoreOffset} a {hi.CoreOffset}" : "- core_offset_mhz: não ajustável nesta placa (use 0)");
        sb.AppendLine(t.CanMem ? $"- mem_offset_mhz: {lo.MemOffset} a {hi.MemOffset}" : "- mem_offset_mhz: não ajustável nesta placa (use 0)");
        sb.AppendLine(t.CanPower ? $"- power_percent: {lo.PowerPercent} a {hi.PowerPercent} (100% = {t.DefaultPowerW:0} W)" : "- power_percent: não ajustável nesta placa (use 100)");
        sb.AppendLine($"Agora: {Fmt(st.TempC, "°C")}, núcleo {Fmt(st.CoreMHz, "MHz")}, memória {Fmt(st.MemMHz, "MHz")}, consumo {Fmt(st.PowerW, "W")}, uso {Fmt(st.UtilPct, "%")}. Ajuste aplicado agora: {t.Current}.");
        sb.AppendLine($"Segurança do programa: todas as ventoinhas vão para 100% se CPU ou GPU passar de {cfg.SafetyTemp:0} °C.");
        sb.AppendLine();

        var sessions = SessionStore.List(60).Where(r => key == GpuOc.GeneralKey || r.Exe.Equals(key, StringComparison.OrdinalIgnoreCase)).Take(6).ToList();
        sb.AppendLine(sessions.Count == 0 ? "Datalogs: nenhuma sessão gravada para este cenário." : "Datalogs das últimas sessões (média / máximo):");
        foreach (var r in sessions)
        {
            sb.AppendLine($"- {r.Name}, {r.Start:dd/MM}, {r.Duration}: " + string.Join("; ", r.Stats.Take(10).Select(s => $"{s.Label} {s.Avg:0}/{s.Max:0} {s.Unit}")));
            foreach (var f in r.Findings.Where(f => f.Level > 0).Take(3)) sb.AppendLine($"    atenção: {f.Title}");
        }
        sb.AppendLine();

        foreach (var f in hw.Fans.Where(f => f.IsGpu))
        {
            var s = cfg.Settings(f.Id);
            sb.AppendLine($"Ventoinha da GPU hoje: modo {s.Mode}" + (s.Mode == FanMode.Curva ? ", curva " + string.Join(" ", s.Curve.Select(p => $"{p.Temp:0}°→{p.Percent:0}%")) : ""));
        }

        var tries = cfg.GpuOc.Attempts.Where(a => a.Gpu == t.Name).TakeLast(25).ToList();
        sb.AppendLine(tries.Count == 0 ? "Histórico de testes nesta placa: nenhum ainda." : "Histórico de testes nesta placa (mais antigo primeiro):");
        foreach (var a in tries)
            sb.AppendLine($"- {a.When:dd/MM HH:mm} [{a.Key}] {a.Settings}: {(a.Ok ? "PASSOU" : "FALHOU (" + a.Reason + ")")}, máx. {a.MaxTempSeen:0} °C");
        var prof = cfg.GpuOc.Profiles.FirstOrDefault(p => p.Key == key && p.Gpu == t.Name);
        if (prof?.Stable != null) sb.AppendLine($"Valor estável atual deste cenário: {prof.Stable}.");
        return sb.ToString();
    }

    static string Fmt(float? v, string unit) => v is float f ? $"{f:0} {unit}" : "?";

    public static async Task<GpuOcProposal> AskAsync(string apiKey, string context, IGpuTuner t, CancellationToken ct)
    {
        AnthropicClient client = new() { ApiKey = apiKey };
        var resp = await client.Beta.Messages.Create(new MessageCreateParams
        {
            Model = Model,
            MaxTokens = 16000,
            Betas = ["server-side-fallback-2026-07-01"],
            Fallbacks = new Default(),
            System = SystemPrompt,
            OutputConfig = new BetaOutputConfig
            {
                Effort = Effort.High,
                Format = new BetaJsonOutputFormat { Schema = Schema() },
            },
            Messages = [new BetaUserMessageParam { Content = context }],
        }, ct);
        if (resp.StopReason == "refusal") throw new InvalidOperationException("A IA recusou o pedido.");
        string json = string.Concat(resp.Content.Select(b => b.Value).OfType<BetaTextBlock>().Select(x => x.Text));
        if (string.IsNullOrWhiteSpace(json)) throw new InvalidOperationException("A IA não devolveu uma sugestão.");
        return Parse(json, t);
    }

    /// <summary>Lê a resposta e corta tudo que estiver fora dos limites (não confia cegamente na IA).</summary>
    public static GpuOcProposal Parse(string json, IGpuTuner t)
    {
        using var doc = JsonDocument.Parse(json);
        var e = doc.RootElement;
        int I(string n, int def) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Number ? (int)Math.Round(v.GetDouble()) : def;
        float Fl(string n, float def) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetSingle() : def;
        string S(string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

        var target = GpuOc.Clamp(new GpuOcSettings(I("core_offset_mhz", 0), I("mem_offset_mhz", 0), I("power_percent", 100)), t);
        float maxT = Math.Clamp(Fl("max_temp_c", 83), 70, GpuOc.MaxTestTemp);
        int mins = Math.Clamp(I("minutes_per_step", 3), 2, 6);

        List<CurvePoint>? curve = null;
        if (e.TryGetProperty("gpu_fan_curve", out var c) && c.ValueKind == JsonValueKind.Array)
        {
            var pts = c.EnumerateArray()
                .Where(p => p.TryGetProperty("temp", out _) && p.TryGetProperty("percent", out _))
                .Select(p => new CurvePoint(Math.Clamp(p.GetProperty("temp").GetSingle(), 25, 90), Math.Clamp(p.GetProperty("percent").GetSingle(), 0, 100)))
                .OrderBy(p => p.Temp).ToList();
            pts = pts.Where((p, i) => i == 0 || p.Temp - pts[i - 1].Temp >= 1).Take(6).ToList();
            // A curva nunca pode descer, e precisa chegar a 100% até 85 °C.
            for (int i = 1; i < pts.Count; i++) pts[i].Percent = Math.Max(pts[i].Percent, pts[i - 1].Percent);
            if (pts.Count >= 2)
            {
                if (pts[^1].Temp > 85) pts[^1].Temp = 85;
                if (pts[^1].Percent < 100) { if (pts[^1].Temp < 85) pts.Add(new CurvePoint(85, 100)); else pts[^1].Percent = 100; }
                foreach (var p in pts) if (p.Temp >= 60) p.Percent = Math.Max(p.Percent, 30);
                curve = pts;
            }
        }
        return new GpuOcProposal(S("explanation"), S("warnings"), target, maxT, mins, curve);
    }
}

// ================================ Teste de estabilidade ================================

/// <summary>
/// Sobe do ponto de partida até o alvo em passos pequenos. Em cada passo, espera o jogo rodando (GPU acima de 70%)
/// pelo tempo combinado. Falha (e volta ao último passo bom, com margem) se o driver reiniciar, a placa parar
/// de responder, a temperatura passar do limite ou o usuário disser que o jogo travou.
/// Roda na thread da interface (um Tick por segundo).
/// </summary>
public sealed class GpuOcTest
{
    public enum Phase { Running, WaitingLoad, Passed, Failed, Stopped }

    readonly IGpuTuner _t;
    readonly GpuOcPrefs _prefs;
    readonly GpuOcProfile _prof;
    readonly List<GpuOcSettings> _steps;
    readonly int _stepSecs;
    int _step, _loadSecs, _idleSecs, _tick;
    DateTime _stepStart;
    float _maxSeen;
    volatile bool _tdr;
    Task? _tdrCheck;

    public Phase State { get; private set; } = Phase.Running;
    public GpuOcSettings LastGood { get; private set; }
    public GpuOcSettings Testing => _steps[Math.Min(_step, _steps.Count - 1)];
    public int StepIndex => _step;
    public int StepCount => _steps.Count;
    public int StepSeconds => _step == _steps.Count - 1 ? _stepSecs * 2 : _stepSecs;
    public int LoadSeconds => _loadSecs;
    public string Message { get; private set; } = "";
    public readonly List<string> Log = new();
    public event Action? Changed;
    public event Action<GpuOcTest>? Finished;

    public float Progress
    {
        get
        {
            float total = _stepSecs * (_steps.Count + 1);
            float done = _stepSecs * Math.Min(_step, _steps.Count) + Math.Min(_loadSecs, StepSeconds);
            return State == Phase.Passed ? 100 : Math.Clamp(done * 100 / total, 0, 100);
        }
    }

    public GpuOcTest(IGpuTuner t, GpuOcPrefs prefs, GpuOcProfile prof)
    {
        _t = t; _prefs = prefs; _prof = prof;
        var start = prof.Stable is { } s && s.CoreOffset <= prof.Target.CoreOffset && s.MemOffset <= prof.Target.MemOffset ? s : GpuOcSettings.Stock;
        LastGood = start;
        _steps = GpuOc.Steps(start, prof.Target);
        _stepSecs = Math.Clamp(prof.MinutesPerStep, 2, 6) * 60;
    }

    public void Start()
    {
        Add($"Começando em {LastGood}. Alvo: {_prof.Target}. {_steps.Count} passo(s).");
        ApplyStep();
    }

    void ApplyStep()
    {
        var s = Testing;
        GpuOcGuard.Mark("testando", _prof.Key, s, LastGood);
        var err = _t.Apply(s);
        _stepStart = DateTime.Now;
        _loadSecs = _idleSecs = 0;
        if (err != null) { Fail("o driver recusou: " + err); return; }
        Add($"Passo {_step + 1}/{_steps.Count}: {s}");
        State = Phase.Running;
        Message = "Testando. Deixe o jogo rodando.";
        Changed?.Invoke();
    }

    public void Tick(GpuState st)
    {
        if (State is Phase.Passed or Phase.Failed or Phase.Stopped) return;
        _tick++;
        if (st.TempC is float tc) _maxSeen = Math.Max(_maxSeen, tc);

        if (st.Lost) { Fail("a placa de vídeo parou de responder"); return; }
        if (_tdr) { Fail("o driver de vídeo travou e reiniciou"); return; }
        if (st.TempC is float temp && temp >= _prof.MaxTemp) { Fail($"temperatura chegou a {temp:0} °C (limite {_prof.MaxTemp:0} °C)"); return; }

        // Procura no registro do Windows por reinício do driver (a cada 5 s, fora da thread da interface).
        if (_tick % 5 == 0 && (_tdrCheck == null || _tdrCheck.IsCompleted))
        {
            var since = _stepStart.AddSeconds(-2);
            _tdrCheck = Task.Run(() => { if (GpuOcGuard.DriverResetSince(since)) _tdr = true; });
        }

        bool load = st.UtilPct is >= 70;
        if (load) { _loadSecs++; _idleSecs = 0; if (State == Phase.WaitingLoad) { State = Phase.Running; Message = "Testando. Deixe o jogo rodando."; } }
        else if (++_idleSecs >= 20 && State == Phase.Running)
        {
            State = Phase.WaitingLoad;
            Message = "A placa de vídeo está parada. Abra o jogo (ou um benchmark) para o teste continuar. Se o jogo travou ou fechou sozinho, clique em \"O jogo travou\".";
            Add("Esperando o jogo (placa de vídeo sem carga).");
        }

        if (_loadSecs >= StepSeconds)
        {
            LastGood = Testing;
            Record(Testing, true, "passou");
            Add($"Passo {_step + 1} passou (máx. {_maxSeen:0} °C).");
            _step++;
            if (_step >= _steps.Count) { Finish(Phase.Passed, LastGood, "Passou em todos os passos."); return; }
            ApplyStep();
            return;
        }
        Changed?.Invoke();
    }

    /// <summary>O usuário disse que o jogo travou, deu erro ou apareceram artefatos (quadradinhos, piscadas) na tela.</summary>
    public void UserReportsCrash() => Fail("o jogo travou, deu erro ou apareceram defeitos na imagem");

    public void Stop()
    {
        if (State is Phase.Passed or Phase.Failed or Phase.Stopped) return;
        Record(Testing, false, "parado pelo usuário");
        Finish(Phase.Stopped, LastGood, "Teste parado. Ficou o último passo que já tinha passado.");
    }

    void Fail(string reason)
    {
        var failed = Testing;
        Record(failed, false, reason);
        // Falha de temperatura não é instabilidade: volta ao último passo bom sem margem extra.
        var back = reason.StartsWith("temperatura") || LastGood.IsStock ? LastGood : GpuOc.WithMargin(LastGood);
        Finish(Phase.Failed, back, $"Falhou no passo {_step + 1} ({failed}): {reason}.");
    }

    void Finish(Phase phase, GpuOcSettings final, string msg)
    {
        State = phase;
        var err = _t.Apply(final);
        if (err != null)
        {
            _t.Apply(GpuOcSettings.Stock);
            final = GpuOcSettings.Stock;
            msg += " Não consegui aplicar o valor bom, então voltei tudo ao padrão.";
        }
        GpuOcGuard.Mark(final.IsStock ? "padrao" : "aplicado", _prof.Key, final);
        _prof.Stable = final.IsStock && phase != Phase.Passed ? null : final;
        _prof.Suspect = false;
        _prof.Updated = DateTime.Now;
        _prof.Status = phase switch
        {
            Phase.Passed => "Estável",
            Phase.Failed when !final.IsStock => "Estável (abaixo do alvo)",
            Phase.Stopped when !final.IsStock => "Testado em parte",
            _ => "Não estável: padrão"
        };
        Message = msg + (final.IsStock ? " A placa está no padrão de fábrica." : $" Aplicado: {final}.");
        Add(Message);
        Changed?.Invoke();
        Finished?.Invoke(this);
    }

    void Record(GpuOcSettings s, bool ok, string reason)
    {
        _prefs.Attempts.Add(new GpuOcAttempt { When = DateTime.Now, Gpu = _t.Name, Key = _prof.Key, Settings = s, Ok = ok, Reason = reason, MaxTempSeen = _maxSeen });
        _prefs.EnsureDefaults();
    }

    void Add(string line) => Log.Add($"{DateTime.Now:HH:mm:ss}  {line}");
}
