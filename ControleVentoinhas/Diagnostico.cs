using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ControleVentoinhas;

/// <summary>
/// Diagnóstico com um toque: junta temperaturas (agora e na última hora), ventoinhas, discos, RAM, drivers,
/// sistema, gabinete e energia; aplica as regras do programa (funcionam sem internet) e, se houver IA
/// configurada, pede para ela revisar e completar a lista do que melhorar.
/// Um só por processo (<see cref="Shared"/>): a janela do PC e o celular veem o mesmo resultado.
/// Código comum: roda no programa do Windows e no serviço do Linux.
/// </summary>
public sealed class PcDiagnostics
{
    public static readonly PcDiagnostics Shared = new();

    readonly object _lock = new();
    DiagReport? _report, _previous;
    bool _busy, _loaded;
    string? _step, _error;

    /// <summary>Avisa quando muda (passo, fim ou erro). Pode vir de outra linha.</summary>
    public event Action? Changed;

    static string FilePath => Path.Combine(AppConfig.Folder, "diagnostico.json");
    static readonly JsonSerializerOptions Json = new() { WriteIndented = false, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public DiagState State(AppConfig cfg)
    {
        LoadOnce();
        var ai = AiSettings.From(cfg);
        lock (_lock)
            return new DiagState
            {
                Busy = _busy, Step = _step, Error = _error, AiConfigured = ai.Missing == null, AiName = ai.Display,
                Report = _report, PreviousScore = _previous?.Score, PreviousAt = _previous?.At,
            };
    }

    public bool Busy { get { lock (_lock) return _busy; } }

    void LoadOnce()
    {
        lock (_lock)
        {
            if (_loaded) return;
            _loaded = true;
            try { if (File.Exists(FilePath)) _report = JsonSerializer.Deserialize<DiagReport>(File.ReadAllText(FilePath), Json); }
            catch { /* arquivo velho ou estragado: começa sem */ }
        }
    }

    /// <summary>Leituras tiradas na linha da interface (rápidas). O resto (drivers, sistema, IA) roda em <see cref="Start"/>.</summary>
    public sealed class Input
    {
        public required AiSettings Ai { get; init; }
        public required List<DiagFact> Facts { get; init; }
        public required List<DiagItem> Items { get; init; }
        /// <summary>Texto para a IA (leituras e regras).</summary>
        public required string Context { get; init; }
    }

    /// <summary>Começa um diagnóstico (false = já tem um rodando).</summary>
    public bool Start(Input inp)
    {
        LoadOnce();
        lock (_lock)
        {
            if (_busy) return false;
            _busy = true; _error = null; _step = "Lendo o PC…";
        }
        Changed?.Invoke();
        _ = Task.Run(async () =>
        {
            var sw = Stopwatch.StartNew();
            try
            {
                var facts = new List<DiagFact>(inp.Facts);
                var items = new List<DiagItem>(inp.Items);
                SetStep("Lendo drivers e sistema…");
                var sys = OperatingSystem.IsWindows() ? await SystemCheck.WindowsAsync() : SystemCheck.Linux();
                facts.AddRange(sys.Facts);
                items.AddRange(sys.Items);
                var report = new DiagReport { At = DateTime.Now, Os = OperatingSystem.IsWindows() ? "Windows" : "Linux", Facts = facts };
                var rules = Normalize(items);
                if (inp.Ai.Missing is string miss)
                {
                    report.Items = rules; report.AiNote = miss;
                }
                else
                {
                    SetStep(inp.Ai.Provider == AiProvider.Local ? "A IA local está olhando tudo (pode levar alguns minutos)…" : "A IA está olhando tudo…");
                    try
                    {
                        using var cts = new CancellationTokenSource(inp.Ai.Provider == AiProvider.Local ? TimeSpan.FromMinutes(8) : TimeSpan.FromMinutes(3));
                        string user = inp.Context + sys.Context + "\nO que as regras do programa já acharam:\n" +
                                      string.Join("\n", rules.Select(i => $"- [{i.Level}] {i.Area}: {i.Title}. {i.Detail}" + (i.Action != null ? $" Ação: {i.Action}" : "")));
                        string json = await AiClient.AskJsonAsync(inp.Ai, AiSystem, user, Schema(), cts.Token);
                        ParseAi(json, rules, report);
                        report.ByAi = true; report.AiName = inp.Ai.Display;
                    }
                    catch (Exception ex)
                    {
                        AiClient.LogError(ex, inp.Ai);
                        report.Items = rules;
                        report.AiNote = "A IA não respondeu (" + AiClient.FriendlyError(ex, inp.Ai) + "). A lista abaixo é das regras do programa.";
                    }
                }
                if (report.Items.Count == 0)
                    report.Items.Add(new DiagItem { Level = DiagLevels.Ok, Area = "Sistema", Title = "Nada a melhorar", Detail = "Temperaturas, discos, memória e drivers estão bem." });
                report.Score = Score(report.Items, report.ByAi ? report.Score : null);
                if (string.IsNullOrWhiteSpace(report.Summary)) report.Summary = RuleSummary(report.Items);
                report.Seconds = (float)Math.Round(sw.Elapsed.TotalSeconds, 1);
                lock (_lock) { _previous = _report; _report = report; }
                try
                {
                    Directory.CreateDirectory(AppConfig.Folder);
                    File.WriteAllText(FilePath, JsonSerializer.Serialize(report, Json));
                }
                catch { /* sem disco: fica só na memória */ }
            }
            catch (Exception ex)
            {
                lock (_lock) _error = "Não deu para terminar o diagnóstico: " + ex.Message;
            }
            finally
            {
                lock (_lock) { _busy = false; _step = null; }
                Changed?.Invoke();
            }
        });
        return true;
    }

    void SetStep(string s)
    {
        lock (_lock) _step = s;
        Changed?.Invoke();
    }

    // ================= Leituras rápidas (linha da interface) =================

    /// <summary>Monta as leituras e as regras de temperaturas, ventoinhas, discos, RAM, gabinete, energia e linha do tempo.</summary>
    public static Input Collect(AppConfig cfg, HardwareService hw, History history, EnergyTracker? energy, EventTimeline? timeline,
        float? ramLoad, int? ramGb)
    {
        var facts = new List<DiagFact>();
        var items = new List<DiagItem>();
        var ctx = new StringBuilder();
        var snap = hw.Latest;
        void Fact(string area, string label, string value) { facts.Add(new DiagFact { Area = area, Label = label, Value = value }); ctx.AppendLine($"- {area} · {label}: {value}"); }
        void Item(string level, string area, string title, string detail, string? action = null) =>
            items.Add(new DiagItem { Level = level, Area = area, Title = title, Detail = detail, Action = action });
        string C(float v) => $"{v:0} °C";

        ctx.AppendLine($"PC: processador {hw.CpuTemp?.Hardware.Name ?? "?"}, placa de vídeo {hw.GpuTemp?.Hardware.Name ?? "?"}, placa-mãe {hw.BoardName}.");
        ctx.AppendLine($"Sistema: {(OperatingSystem.IsWindows() ? "Windows" : "Linux")}. Perfil de ventoinhas: {cfg.ActiveProfile}. Segurança: tudo em 100% acima de {cfg.SafetyTemp:0} °C.");

        // ---- Temperaturas (agora e na última hora) ----
        int perHour = Math.Max(10, 3_600_000 / Math.Max(250, cfg.IntervalMs));
        (float? avg, float? max, int n) Hist(string key)
        {
            var v = history.Last(key, Math.Min(history.Count, perHour)).Where(x => !float.IsNaN(x)).ToArray();
            return v.Length == 0 ? (null, null, 0) : (v.Average(), v.Max(), v.Length);
        }
        string cpuName = hw.CpuTemp?.Hardware.Name ?? "Processador", gpuName = hw.GpuTemp?.Hardware.Name ?? "Placa de vídeo";
        var (cpuAvg, cpuMax, cpuN) = Hist("cpu");
        var (gpuAvg, gpuMax, _) = Hist("gpu");
        string minutes = cpuN > 0 ? $"{Math.Max(1, cpuN * Math.Max(250, cfg.IntervalMs) / 60000)} min" : "";
        if (snap.Cpu is float cpu)
            Fact("Temperaturas", "Processador", $"{C(cpu)} agora" + (cpuMax is float cm ? $", média {C(cpuAvg!.Value)} e máxima {C(cm)} nos últimos {minutes}" : ""));
        if (snap.Gpu is float gpu)
            Fact("Temperaturas", "Placa de vídeo", $"{C(gpu)} agora" + (gpuMax is float gm ? $", média {C(gpuAvg!.Value)} e máxima {C(gm)}" : ""));
        if (snap.CpuLoad is float cl) Fact("Temperaturas", "Uso agora", $"processador {cl:0}%" + (snap.GpuLoad is float gl ? $", placa de vídeo {gl:0}%" : ""));

        float cpuPeak = Math.Max(snap.Cpu ?? 0, cpuMax ?? 0), gpuPeak = Math.Max(snap.Gpu ?? 0, gpuMax ?? 0);
        bool ryzen = (hw.CpuTemp?.Hardware.Name ?? "").Contains("Ryzen", StringComparison.OrdinalIgnoreCase);
        float cpuHot = ryzen ? 88 : 92, cpuWarm = ryzen ? 80 : 85;
        if (snap.SafetyActive)
            Item(DiagLevels.Critico, "Temperaturas", "A segurança está ligada agora", $"O processador ou a placa de vídeo passou de {cfg.SafetyTemp:0} °C e todas as ventoinhas estão em 100%.",
                "Feche o que está pesando e confira se o cooler está bem preso e girando.");
        if (cpuPeak >= cpuHot)
            Item(DiagLevels.Critico, "Temperaturas", $"Processador chegou a {C(cpuPeak)}", "Está no limite em que ele corta a velocidade para não queimar.",
                "Confira o cooler (preso e girando), limpe a poeira e, se tiver mais de 2 anos, troque a pasta térmica.");
        else if (cpuPeak >= cpuWarm)
            Item(DiagLevels.Atencao, "Temperaturas", $"Processador chegou a {C(cpuPeak)}", "Funciona, mas está mais quente do que o ideal.",
                "Suba a curva do cooler ou use o perfil Frio; uma limpeza também ajuda.");
        if (gpuPeak >= 87)
            Item(DiagLevels.Critico, "Temperaturas", $"Placa de vídeo chegou a {C(gpuPeak)}", "Perto do limite: ela baixa o clock e o jogo perde FPS.",
                "Limpe o dissipador da placa e deixe a ventoinha dela seguir uma curva mais forte.");
        else if (gpuPeak >= 80)
            Item(DiagLevels.Atencao, "Temperaturas", $"Placa de vídeo chegou a {C(gpuPeak)}", "Um pouco quente.",
                "Uma curva mais forte na ventoinha da placa ou mais ar entrando no gabinete resolve.");
        if (snap.Cpu is float cIdle && snap.CpuLoad is float load && load < 12 && cIdle >= 55)
            Item(DiagLevels.Atencao, "Temperaturas", $"Processador quente parado ({C(cIdle)} com {load:0}% de uso)", "Parado, o normal é ficar entre 35 e 50 °C.",
                "Pode ser poeira no cooler, cooler mal encostado ou pasta térmica seca.");

        // ---- Ventoinhas ----
        int shown = 0;
        foreach (var f in snap.Fans.Where(f => f.Visible))
        {
            shown++;
            Fact("Ventoinhas", f.Name, f.Rpm is float rpm ? $"{rpm:0} RPM ({f.Status})" : $"sem sensor de rotação ({f.Status})");
            bool shouldSpin = !f.ZeroRpm && !f.Calibrating && (f.Applied ?? f.ControlPercent ?? 50) >= 25;
            if (f.Rpm is float r && r < 100 && shouldSpin)
                Item(DiagLevels.Critico, "Ventoinhas", $"{f.Name} parada", $"Ela deveria estar girando ({f.Applied ?? f.ControlPercent:0}%), mas está em {r:0} RPM.",
                    "Veja se o cabo está bem encaixado e se não tem nada travando as pás.");
            else if (f.Alert)
                Item(DiagLevels.Atencao, "Ventoinhas", $"{f.Name} com aviso", f.Status, "Abra a aba Ventoinhas para ver o detalhe.");
        }
        if (shown == 0) Fact("Ventoinhas", "Ventoinhas", "nenhuma lida");

        // ---- Discos ----
        foreach (var d in hw.Disks)
        {
            Fact("Discos", d.Name, $"saúde {d.HealthText.ToLowerInvariant()}" + (d.LifePercent is float l ? $", vida útil {l:0}%" : "") +
                                   (d.WrittenTb is float w ? $", {w:0.0} TB gravados" : "") + (d.Temp is float t ? $", {C(t)}" : ""));
            if (d.Level >= 2)
                Item(DiagLevels.Critico, "Discos", $"{d.Name}: saúde crítica", d.Reason, "Faça cópia dos seus arquivos hoje e planeje trocar o disco.");
            else if (d.Level == 1)
                Item(DiagLevels.Atencao, "Discos", $"{d.Name}: atenção", d.Reason, "Faça cópia do que é importante.");
            else if (d.LifePercent is float life && life < 25)
                Item(DiagLevels.Atencao, "Discos", $"{d.Name}: {life:0}% de vida útil", "O SSD já gastou boa parte das gravações que aguenta.", "Mantenha cópia dos arquivos importantes.");
            if (d.Temp is float dt && dt >= (d.WarnTemp ?? 70))
                Item(DiagLevels.Atencao, "Discos", $"{d.Name} quente ({C(dt)})", "SSD quente perde velocidade.", "Um dissipador no M.2 ou mais ar embaixo da placa de vídeo ajuda.");
        }
        foreach (var (name, total, free) in Drives())
        {
            double pct = total > 0 ? 100.0 * free / total : 100;
            Fact("Discos", $"Espaço em {name}", $"{Gb(free)} livres de {Gb(total)} ({pct:0}%)");
            if (pct < 5)
                Item(DiagLevels.Critico, "Discos", $"{name} quase cheio ({pct:0}% livre)", "Com o disco cheio o sistema fica lento e as atualizações falham.",
                    OperatingSystem.IsWindows() ? "Rode a Limpeza de Disco e apague downloads e jogos que não usa." : "Apague downloads e caches antigos (ex.: sudo apt clean, flatpak uninstall --unused).");
            else if (pct < 12)
                Item(DiagLevels.Atencao, "Discos", $"{name} com pouco espaço ({pct:0}% livre)", "SSD com menos de 10–15% livre fica mais lento e gasta mais.",
                    "Libere espaço para deixar pelo menos 15% livre.");
        }

        // ---- Memória RAM ----
        if (ramGb is int gb) Fact("Memória RAM", "Total", $"{gb} GB");
        if (ramLoad is float rl)
        {
            Fact("Memória RAM", "Em uso agora", $"{rl:0}%");
            if (rl >= 90)
                Item(DiagLevels.Atencao, "Memória RAM", $"RAM quase toda usada ({rl:0}%)", "Quando acaba a RAM o sistema usa o disco e tudo fica lento.",
                    "Feche programas que não está usando (veja Menu › Processos no celular).");
        }
        if (ramGb is int g2 && g2 < 16)
            Item(DiagLevels.Dica, "Memória RAM", $"Só {g2} GB de RAM", "Jogos novos usam 12 a 16 GB.", "Com 16 GB (2 × 8 GB) o PC fica mais folgado.");

        // ---- Gabinete (modelo de ar) ----
        try
        {
            var setup = cfg.Case ?? CaseSetup.Default();
            var read = snap.Fans.Select(f => (f.Name, f.Rpm, f.IsGpu || f.Name.Contains("cpu", StringComparison.OrdinalIgnoreCase))).ToList();
            var air = AirflowModel.Compute(setup, read, snap.CpuW, snap.GpuW);
            Fact("Gabinete", "Pressão", $"{air.Kind.ToLowerInvariant()} ({air.PressurePa:+0.0;-0.0;0.0} Pa), {air.UnfilteredShare * 100:0}% do ar entra sem filtro");
            if (air.PressurePa < -0.4f && air.UnfilteredShare > 0.4f)
                Item(DiagLevels.Dica, "Gabinete", "Gabinete puxando poeira", $"Sai mais ar do que entra, então {air.UnfilteredShare * 100:0}% do ar entra pelas frestas e pela frente, sem filtro.",
                    "Abra Gabinete › Assistente de montagem: ele mostra onde pôr cada ventoinha.");
        }
        catch { /* sem gabinete: pula */ }

        // ---- Energia ----
        if (energy is { HasReading: true })
        {
            Fact("Energia", "Consumo agora (estimado)", $"{energy.Now.Wall:0} W na tomada");
            var eff = cfg.Energy.PsuEfficiency;
            Fact("Energia", "Eficiência da fonte", $"{eff:0}%");
            if (eff <= 75)
                Item(DiagLevels.Dica, "Energia", $"Fonte com eficiência baixa ({eff:0}%)", "Uma fonte sem selo perde parte da energia em calor e costuma ter proteções mais fracas.",
                    "Quando for trocar, uma fonte 80 Plus Bronze ou melhor de boa marca gasta menos e protege mais o PC.");
        }

        // ---- Linha do tempo: problemas da última semana ----
        if (timeline != null)
        {
            var since = DateTime.Now.AddDays(-7);
            var bad = timeline.Events.Where(e => e.At >= since && e.Level >= 1).ToList();
            Fact("Sistema", "Problemas na linha do tempo (7 dias)", bad.Count == 0 ? "nenhum" : $"{bad.Count} ({bad.Count(e => e.Level >= 2)} graves)");
            foreach (var grp in bad.GroupBy(e => e.Kind).OrderByDescending(g => g.Max(e => e.Level)).ThenByDescending(g => g.Count()).Take(3))
            {
                var e = grp.OrderByDescending(x => x.At).First();
                int count = grp.Sum(x => Math.Max(1, x.Count));
                ctx.AppendLine($"- Linha do tempo: {count}× \"{e.Title}\" ({e.Detail})");
                if (e.Level >= 2 && count >= 2)
                    Item(DiagLevels.Atencao, "Sistema", $"{e.Title} ({count}× na semana)", e.Detail ?? "", "Abra a Linha do tempo para ver quando aconteceu e o que estava aberto.");
            }
        }

        if (!items.Any(i => i.Area == "Temperaturas") && snap.Cpu != null)
            Item(DiagLevels.Ok, "Temperaturas", "Temperaturas boas", $"Processador até {C(cpuPeak)}" + (gpuPeak > 0 ? $" e placa de vídeo até {C(gpuPeak)}." : "."));
        if (!items.Any(i => i.Area == "Discos") && hw.Disks.Count > 0)
            Item(DiagLevels.Ok, "Discos", "Discos saudáveis", "SMART sem avisos e espaço sobrando.");

        return new Input { Ai = AiSettings.From(cfg), Facts = facts, Items = items, Context = "Leituras do PC:\n" + ctx };
    }

    static string Gb(long bytes) => bytes >= 1L << 40 ? $"{bytes / (double)(1L << 40):0.0} TB" : $"{bytes / (double)(1L << 30):0} GB";

    /// <summary>Discos fixos com sistema de arquivos de verdade (no Linux, sem /boot, snap, tmpfs...).</summary>
    static IEnumerable<(string Name, long Total, long Free)> Drives()
    {
        DriveInfo[] all;
        try { all = DriveInfo.GetDrives(); } catch { yield break; }
        var seen = new HashSet<long>();
        foreach (var d in all)
        {
            (string, long, long)? r = null;
            try
            {
                if (d.DriveType != DriveType.Fixed || !d.IsReady || d.TotalSize < 8L << 30) continue;
                if (!OperatingSystem.IsWindows())
                {
                    string m = d.Name;
                    if (m.StartsWith("/boot") || m.StartsWith("/snap") || m.StartsWith("/var/lib/") || m.StartsWith("/run") || m.StartsWith("/sys") || m.StartsWith("/proc")) continue;
                    if (d.DriveFormat is "tmpfs" or "devtmpfs" or "overlay" or "squashfs" or "fuse.portal" or "efivarfs") continue;
                    if (!seen.Add(d.TotalSize ^ d.TotalFreeSpace)) continue;   // a mesma partição montada em 2 lugares
                }
                r = (OperatingSystem.IsWindows() ? d.Name.TrimEnd('\\') : d.Name, d.TotalSize, d.AvailableFreeSpace);
            }
            catch { }
            if (r is { } v) yield return v;
        }
    }

    // ================= IA =================

    const string AiSystem = """
        Você é o técnico da Central do PC (programa que controla as ventoinhas e mostra a saúde do PC). Faça o diagnóstico do PC com as leituras abaixo.
        Monte a lista do que melhorar, do mais importante para o menos importante, em português do Brasil, simples, para quem não é técnico.
        Regras:
        - Mantenha todos os itens "critico" e "atencao" que as regras do programa acharam (pode reescrever o texto). Pode juntar repetidos.
        - Acrescente o que você notar nas leituras (drivers antigos, BIOS antiga, memória fora da velocidade certa, plano de energia, sistema muito tempo ligado...), sem inventar dados que não estão aqui.
        - Se a memória RAM está numa velocidade abaixo da que ela aguenta, diga para ativar o DOCP/EXPO/XMP na BIOS.
        - Nunca sugira mexer em tensão, desligar proteções, baixar programas suspeitos ou "otimizadores".
        - level: critico (resolver já), atencao, dica ou ok (coisas boas que vale dizer; no máximo 3).
        - area: uma destas: Temperaturas, Ventoinhas, Discos, Memória RAM, Drivers, Sistema, Gabinete, Energia.
        - title: até 60 letras. detail: 1 ou 2 frases. action: o que fazer, passo curto (ou vazio para "ok").
        - No máximo 12 itens. summary: 1 ou 2 frases com o estado geral. score: nota de 0 a 100 (100 = nada a melhorar).
        """;

    static Dictionary<string, JsonElement> Schema()
    {
        object item = new
        {
            type = "object", additionalProperties = false, required = new[] { "level", "area", "title", "detail", "action" },
            properties = new
            {
                level = new { type = "string", @enum = DiagLevels.All },
                area = new { type = "string", @enum = DiagLevels.Areas },
                title = new { type = "string" }, detail = new { type = "string" }, action = new { type = "string" },
            }
        };
        var root = new
        {
            type = "object", additionalProperties = false, required = new[] { "summary", "score", "items" },
            properties = new { summary = new { type = "string" }, score = new { type = "number" }, items = new { type = "array", items = item } }
        };
        var el = JsonSerializer.SerializeToElement(root);
        return el.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.Clone());
    }

    /// <summary>Lê a resposta da IA sem confiar cegamente: áreas e níveis válidos, textos curtos, e nenhum problema grave das regras some.</summary>
    static void ParseAi(string json, List<DiagItem> rules, DiagReport report)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        string S(JsonElement e, string name, int max) =>
            e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? Cut((v.GetString() ?? "").Trim(), max) : "";
        report.Summary = S(root, "summary", 300);
        report.Score = root.TryGetProperty("score", out var sc) && sc.ValueKind == JsonValueKind.Number ? (int)Math.Clamp(Math.Round(sc.GetDouble()), 0, 100) : -1;
        var list = new List<DiagItem>();
        if (root.TryGetProperty("items", out var arr) && arr.ValueKind == JsonValueKind.Array)
            foreach (var e in arr.EnumerateArray().Take(14))
            {
                string level = S(e, "level", 10), area = S(e, "area", 20), title = S(e, "title", 80);
                if (!DiagLevels.All.Contains(level) || title.Length == 0) continue;
                if (!DiagLevels.Areas.Contains(area)) area = "Sistema";
                string act = S(e, "action", 240);
                list.Add(new DiagItem { Level = level, Area = area, Title = title, Detail = S(e, "detail", 320), Action = act.Length == 0 || level == DiagLevels.Ok ? null : act });
            }
        // Um problema grave das regras que a IA deixou de fora volta para a lista
        foreach (var r in rules.Where(r => r.Level is DiagLevels.Critico or DiagLevels.Atencao))
            if (!list.Any(i => i.Area == r.Area && DiagLevels.Rank(i.Level) <= DiagLevels.Rank(r.Level) && Similar(i.Title, r.Title)))
                list.Add(r);
        report.Items = Normalize(list);
    }

    static bool Similar(string a, string b)
    {
        static HashSet<string> Words(string s) => Regex.Matches(s.ToLowerInvariant(), @"[\p{L}\d]{4,}").Select(m => m.Value).ToHashSet();
        var wa = Words(a); var wb = Words(b);
        return wa.Overlaps(wb);
    }

    static string Cut(string s, int max) => s.Length <= max ? s : s[..(max - 1)].TrimEnd() + "…";

    static List<DiagItem> Normalize(List<DiagItem> items) => items
        .GroupBy(i => (i.Area, i.Title)).Select(g => g.OrderBy(i => DiagLevels.Rank(i.Level)).First())
        .OrderBy(i => DiagLevels.Rank(i.Level)).ThenBy(i => Array.IndexOf(DiagLevels.Areas, i.Area)).ToList();

    /// <summary>Nota pelas regras: começa em 100 e cada problema tira pontos. Se a IA deu nota, fica perto dela (nunca acima das regras + 10).</summary>
    static int Score(List<DiagItem> items, int? ai)
    {
        int s = 100 - 25 * items.Count(i => i.Level == DiagLevels.Critico) - 10 * items.Count(i => i.Level == DiagLevels.Atencao) - 3 * items.Count(i => i.Level == DiagLevels.Dica);
        s = Math.Clamp(s, 0, 100);
        if (ai is int a && a >= 0) s = Math.Clamp(a, Math.Max(0, s - 15), Math.Min(100, s + 10));
        return s;
    }

    static string RuleSummary(List<DiagItem> items)
    {
        int c = items.Count(i => i.Level == DiagLevels.Critico), a = items.Count(i => i.Level == DiagLevels.Atencao), d = items.Count(i => i.Level == DiagLevels.Dica);
        if (c + a + d == 0) return "Tudo certo: nada para melhorar agora.";
        var parts = new List<string>();
        if (c > 0) parts.Add(c == 1 ? "1 problema para resolver já" : $"{c} problemas para resolver já");
        if (a > 0) parts.Add(a == 1 ? "1 ponto de atenção" : $"{a} pontos de atenção");
        if (d > 0) parts.Add(d == 1 ? "1 dica" : $"{d} dicas");
        return string.Join(", ", parts) + ".";
    }
}

/// <summary>Drivers e sistema (a parte lenta do diagnóstico, fora da linha da interface).</summary>
static class SystemCheck
{
    public sealed record Result(List<DiagFact> Facts, List<DiagItem> Items, string Context);

    static DiagFact F(string area, string label, string value) => new() { Area = area, Label = label, Value = value };
    static DiagItem I(string level, string area, string title, string detail, string? action) => new() { Level = level, Area = area, Title = title, Detail = detail, Action = action };

    static string? Run(string file, string args, int timeoutMs = 20000)
    {
        try
        {
            var psi = new ProcessStartInfo(file, args) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true, StandardOutputEncoding = Encoding.UTF8 };
            using var p = Process.Start(psi);
            if (p == null) return null;
            var outTask = p.StandardOutput.ReadToEndAsync();
            if (!p.WaitForExit(timeoutMs)) { try { p.Kill(true); } catch { } return null; }
            return outTask.Result;
        }
        catch { return null; }
    }

    // ---------------- Windows ----------------

    const string Ps = """
        $ErrorActionPreference='SilentlyContinue'
        $g=@(Get-CimInstance Win32_VideoController | ForEach-Object { [pscustomobject]@{name=$_.Name;ver=$_.DriverVersion;date=if($_.DriverDate){$_.DriverDate.ToString('yyyy-MM-dd')}else{''}} })
        $m=@(Get-CimInstance Win32_PhysicalMemory | ForEach-Object { [pscustomobject]@{gb=[math]::Round($_.Capacity/1GB);speed=$_.Speed;conf=$_.ConfiguredClockSpeed;slot=$_.DeviceLocator;part=("$($_.PartNumber)").Trim()} })
        $bad=@(Get-CimInstance Win32_PnPEntity -Filter 'ConfigManagerErrorCode<>0' | ForEach-Object { [pscustomobject]@{name=$_.Name;code=$_.ConfigManagerErrorCode} })
        $o=Get-CimInstance Win32_OperatingSystem
        $b=Get-CimInstance Win32_BIOS
        $chip=@(Get-CimInstance Win32_PnPSignedDriver -Filter "DeviceName like '%AMD SMBus%' or DeviceName like '%AMD GPIO%' or DeviceName like '%AMD PSP%'" | ForEach-Object { [pscustomobject]@{name=$_.DeviceName;ver=$_.DriverVersion;date=if($_.DriverDate){([datetime]$_.DriverDate).ToString('yyyy-MM-dd')}else{''}} })
        $plan=(powercfg /getactivescheme) -join ' '
        [pscustomobject]@{gpu=$g;ram=$m;bad=$bad;os="$($o.Caption) $($o.Version)";build=$o.BuildNumber;boot=$o.LastBootUpTime.ToString('yyyy-MM-ddTHH:mm:ss');bios=$b.SMBIOSBIOSVersion;biosDate=if($b.ReleaseDate){$b.ReleaseDate.ToString('yyyy-MM-dd')}else{''};chip=$chip;plan=$plan} | ConvertTo-Json -Depth 4 -Compress
        """;

    public static async Task<Result> WindowsAsync()
    {
        var facts = new List<DiagFact>();
        var items = new List<DiagItem>();
        var ctx = new StringBuilder();
        string? json = await Task.Run(() => RunPs(Ps));
        if (json == null) { facts.Add(F("Sistema", "Drivers e sistema", "não deu para ler (PowerShell não respondeu)")); return new(facts, items, ""); }
        try
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            string S(JsonElement e, string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : e.TryGetProperty(n, out var v2) && v2.ValueKind == JsonValueKind.Number ? v2.GetRawText() : "";
            IEnumerable<JsonElement> A(string n) => r.TryGetProperty(n, out var v) ? v.ValueKind == JsonValueKind.Array ? v.EnumerateArray() : v.ValueKind == JsonValueKind.Object ? new[] { v } : Array.Empty<JsonElement>() : Array.Empty<JsonElement>();

            string os = S(r, "os").Trim();
            if (os.Length > 0) { facts.Add(F("Sistema", "Sistema", os)); ctx.AppendLine($"- Sistema: {os}"); }
            if (DateTime.TryParse(S(r, "boot"), CultureInfo.InvariantCulture, DateTimeStyles.None, out var boot))
            {
                var up = DateTime.Now - boot;
                facts.Add(F("Sistema", "Ligado há", Up(up)));
                ctx.AppendLine($"- Ligado há {Up(up)} (Inicialização rápida do Windows conta como ligado)");
                if (up.TotalDays >= 7)
                    items.Add(I(DiagLevels.Dica, "Sistema", $"PC sem reiniciar há {up.TotalDays:0} dias", "Desligar com a Inicialização rápida não zera o Windows; só Reiniciar zera.",
                        "Reinicie (não só desligue) uma vez por semana."));
            }
            string plan = S(r, "plan");
            var pm = Regex.Match(plan, @"\(([^)]+)\)\s*$");
            if (pm.Success)
            {
                string pn = pm.Groups[1].Value.Trim();
                facts.Add(F("Sistema", "Plano de energia", pn));
                ctx.AppendLine($"- Plano de energia: {pn}");
                if (Regex.IsMatch(pn, "econom|saver", RegexOptions.IgnoreCase))
                    items.Add(I(DiagLevels.Atencao, "Sistema", "Plano de energia em Economia", "O processador fica preso em clock baixo e os jogos perdem desempenho.",
                        "Painel de Controle › Opções de Energia › Equilibrado (ou Alto desempenho)."));
            }
            string bios = S(r, "bios"), biosDate = S(r, "biosDate");
            if (bios.Length > 0)
            {
                facts.Add(F("Drivers", "BIOS", bios + (biosDate.Length > 0 ? $" ({biosDate})" : "")));
                ctx.AppendLine($"- BIOS da placa-mãe: versão {bios}, de {biosDate}");
                if (DateTime.TryParse(biosDate, CultureInfo.InvariantCulture, DateTimeStyles.None, out var bd) && (DateTime.Now - bd).TotalDays > 730)
                    items.Add(I(DiagLevels.Dica, "Drivers", $"BIOS de {bd:MM/yyyy}", "BIOS com mais de 2 anos: as novas trazem correções de estabilidade e de memória.",
                        "Veja no site da fabricante da placa-mãe se há BIOS mais nova (atualize com o PC na tomada estável, sem pressa)."));
            }
            foreach (var g in A("gpu"))
            {
                string name = S(g, "name"), ver = S(g, "ver"), date = S(g, "date");
                if (name.Length == 0 || name.Contains("Basic Display", StringComparison.OrdinalIgnoreCase) && ver.Length == 0) continue;
                string nv = NvidiaVersion(name, ver);
                facts.Add(F("Drivers", name, (nv.Length > 0 ? nv : ver) + (date.Length > 0 ? $" ({date})" : "")));
                ctx.AppendLine($"- Driver de vídeo {name}: {(nv.Length > 0 ? nv + " / " : "")}{ver}, de {date}");
                if (name.Contains("Basic Display", StringComparison.OrdinalIgnoreCase) || name.Contains("Vídeo Básico", StringComparison.OrdinalIgnoreCase))
                    items.Add(I(DiagLevels.Critico, "Drivers", "Placa de vídeo sem driver", "O Windows está usando o driver básico: sem aceleração nos jogos.",
                        "Instale o driver da placa de vídeo pelo site da fabricante (NVIDIA, AMD ou Intel)."));
                else if (DateTime.TryParse(date, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dd) && (DateTime.Now - dd).TotalDays > 365)
                    items.Add(I(DiagLevels.Dica, "Drivers", $"Driver de vídeo de {dd:MM/yyyy}", "Driver com mais de 1 ano: os novos trazem correções e desempenho nos jogos.",
                        name.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase) ? "Atualize pelo NVIDIA App ou no site da NVIDIA (escolha o driver Game Ready)." : "Atualize pelo site da fabricante da placa de vídeo."));
            }
            foreach (var c in A("chip").Take(1))
            {
                string date = S(c, "date");
                facts.Add(F("Drivers", "Chipset AMD", S(c, "ver") + (date.Length > 0 ? $" ({date})" : "")));
                ctx.AppendLine($"- Driver do chipset AMD ({S(c, "name")}): {S(c, "ver")}, de {date}");
            }
            if (!A("chip").Any() && Regex.IsMatch(ctx.ToString() + string.Join(" ", A("gpu").Select(g => S(g, "name"))), "Ryzen|AMD", RegexOptions.IgnoreCase))
                ctx.AppendLine("- Driver do chipset AMD: não encontrado");
            var ram = A("ram").ToList();
            if (ram.Count > 0)
            {
                string mods = string.Join(" + ", ram.Select(m => $"{S(m, "gb")} GB"));
                int.TryParse(S(ram[0], "speed"), out int speed);
                int.TryParse(S(ram[0], "conf"), out int conf);
                facts.Add(F("Memória RAM", "Pentes", $"{ram.Count} ({mods})"));
                facts.Add(F("Memória RAM", "Velocidade", conf > 0 ? $"{conf} MT/s (o pente aguenta {speed})" : $"{speed} MT/s"));
                ctx.AppendLine($"- RAM: {ram.Count} pente(s) ({mods}), slots {string.Join(", ", ram.Select(m => S(m, "slot")))}, modelo {S(ram[0], "part")}, velocidade configurada {conf} MT/s, velocidade do pente {speed} MT/s");
                if (conf > 0 && speed > 0 && conf < speed - 100)
                    items.Add(I(DiagLevels.Atencao, "Memória RAM", $"Memória a {conf} em vez de {speed} MT/s", "A memória está mais lenta do que aguenta, e o Ryzen depende muito dela nos jogos.",
                        "Na BIOS, ative o DOCP (ASUS) / EXPO / XMP e salve."));
                if (ram.Count == 1)
                    items.Add(I(DiagLevels.Dica, "Memória RAM", "Só um pente de memória", "Com um pente a memória funciona em canal simples, com metade da banda.",
                        "Dois pentes iguais (dual channel) dão mais FPS em jogos."));
            }
            var bad = A("bad").Where(b => S(b, "name").Length > 0).ToList();
            facts.Add(F("Drivers", "Dispositivos com problema", bad.Count == 0 ? "nenhum" : string.Join(", ", bad.Take(4).Select(b => S(b, "name")))));
            foreach (var b in bad.Take(4))
            {
                ctx.AppendLine($"- Dispositivo com problema: {S(b, "name")} (código {S(b, "code")})");
                string code = S(b, "code");
                if (code == "22") continue;     // desativado pela pessoa
                items.Add(I(DiagLevels.Atencao, "Drivers", $"{Cut(S(b, "name"), 50)} com problema", $"O Gerenciador de Dispositivos marca erro (código {code}).",
                    code == "28" ? "Falta o driver: instale pelo site da fabricante da placa-mãe." : "Abra o Gerenciador de Dispositivos e reinstale o driver desse item."));
            }
        }
        catch (Exception ex) { facts.Add(F("Sistema", "Drivers e sistema", "erro ao ler: " + ex.Message)); }
        return new(facts, items, ctx.Length > 0 ? "Drivers e sistema:\n" + ctx : "");
    }

    static string? RunPs(string script)
    {
        try
        {
            var psi = new ProcessStartInfo("powershell.exe", "-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command -")
            {
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
            };
            using var p = Process.Start(psi);
            if (p == null) return null;
            p.StandardInput.WriteLine("[Console]::OutputEncoding=[Text.Encoding]::UTF8");
            p.StandardInput.WriteLine(script);
            p.StandardInput.Close();
            var outTask = p.StandardOutput.ReadToEndAsync();
            if (!p.WaitForExit(45000)) { try { p.Kill(true); } catch { } return null; }
            string s = outTask.Result.Trim();
            int i = s.IndexOf('{');
            return i >= 0 ? s[i..] : null;
        }
        catch { return null; }
    }

    /// <summary>Versão "de marketing" da NVIDIA a partir da do Windows (32.0.15.6094 → 560.94).</summary>
    static string NvidiaVersion(string name, string ver)
    {
        if (!name.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase)) return "";
        string digits = ver.Replace(".", "");
        if (digits.Length < 5) return "";
        string last = digits[^5..];
        return $"{last[..3]}.{last[3..]}";
    }

    static string Up(TimeSpan t) => t.TotalDays >= 1 ? $"{(int)t.TotalDays} d {t.Hours} h" : $"{t.Hours} h {t.Minutes} min";
    static string Cut(string s, int n) => s.Length <= n ? s : s[..(n - 1)] + "…";

    // ---------------- Linux ----------------

    static string? ReadText(string path) { try { return File.Exists(path) ? File.ReadAllText(path).Trim() : null; } catch { return null; } }

    public static Result Linux()
    {
        var facts = new List<DiagFact>();
        var items = new List<DiagItem>();
        var ctx = new StringBuilder();
        void Add(string area, string label, string value) { facts.Add(F(area, label, value)); ctx.AppendLine($"- {label}: {value}"); }

        string? distro = null;
        try
        {
            foreach (var line in File.ReadLines("/etc/os-release"))
                if (line.StartsWith("PRETTY_NAME=")) distro = line[12..].Trim('"');
        }
        catch { }
        string? kernel = ReadText("/proc/sys/kernel/osrelease");
        Add("Sistema", "Sistema", $"{distro ?? "Linux"} (kernel {kernel ?? "?"})");
        if (ReadText("/proc/uptime") is string up && double.TryParse(up.Split(' ')[0], CultureInfo.InvariantCulture, out var sec))
        {
            var t = TimeSpan.FromSeconds(sec);
            Add("Sistema", "Ligado há", Up(t));
            if (t.TotalDays >= 14)
                items.Add(I(DiagLevels.Dica, "Sistema", $"PC ligado há {t.TotalDays:0} dias", "Atualizações do kernel e dos drivers só valem depois de reiniciar.", "Reinicie quando puder."));
        }
        // Driver de vídeo
        string? nv = ReadText("/proc/driver/nvidia/version");
        bool nouveau = Directory.Exists("/sys/module/nouveau");
        if (nv != null)
        {
            var m = Regex.Match(nv, @"Kernel Module(?: for x86_64)?\s+([\d.]+)");
            string ver = m.Success ? m.Groups[1].Value : nv.Split('\n')[0];
            Add("Drivers", "Driver de vídeo", $"NVIDIA {ver}");
        }
        else if (nouveau)
        {
            Add("Drivers", "Driver de vídeo", "nouveau (aberto)");
            items.Add(I(DiagLevels.Atencao, "Drivers", "Placa NVIDIA no driver nouveau", "Com o nouveau, placas como a GTX 1050 Ti ficam presas em clock baixo e os jogos ficam lentos.",
                "Instale o driver da NVIDIA da série 580 pelo gerenciador de drivers da sua distribuição."));
        }
        else if (Directory.Exists("/sys/module/amdgpu")) Add("Drivers", "Driver de vídeo", "amdgpu");
        // Governador do processador
        string? gov = ReadText("/sys/devices/system/cpu/cpu0/cpufreq/scaling_governor");
        string? drv = ReadText("/sys/devices/system/cpu/cpu0/cpufreq/scaling_driver");
        string? pstate = ReadText("/sys/devices/system/cpu/amd_pstate/status");
        if (gov != null)
        {
            Add("Sistema", "Processador (cpufreq)", $"{drv ?? "?"}, governador {gov}" + (pstate != null ? $", amd_pstate {pstate}" : ""));
            if (gov == "powersave" && drv == "acpi-cpufreq")
                items.Add(I(DiagLevels.Atencao, "Sistema", "Processador preso em economia", "O governador powersave com acpi-cpufreq deixa o processador no clock mais baixo.",
                    "Troque para schedutil (ou ative o amd_pstate no kernel)."));
        }
        // BIOS
        string? bios = ReadText("/sys/class/dmi/id/bios_version"), bdate = ReadText("/sys/class/dmi/id/bios_date");
        if (bios != null)
        {
            Add("Drivers", "BIOS", bios + (bdate != null ? $" ({bdate})" : ""));
            if (bdate != null && DateTime.TryParseExact(bdate, "MM/dd/yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var bd) && (DateTime.Now - bd).TotalDays > 730)
                items.Add(I(DiagLevels.Dica, "Drivers", $"BIOS de {bd:MM/yyyy}", "BIOS com mais de 2 anos: as novas trazem correções de estabilidade e de memória.",
                    "Veja no site da fabricante da placa-mãe se há BIOS mais nova (dá para atualizar pelo EZ Flash da própria BIOS)."));
        }
        // Memória: velocidade (dmidecode precisa de root; o serviço roda como root)
        string? dmi = Run("dmidecode", "-t 17", 8000);
        if (dmi != null)
        {
            var devices = dmi.Split("Memory Device").Skip(1).Where(d => Regex.IsMatch(d, @"Size:\s*\d")).ToList();
            if (devices.Count > 0)
            {
                int Speed(string d, string key) { var m = Regex.Match(d, key + @":\s*(\d+)"); return m.Success ? int.Parse(m.Groups[1].Value) : 0; }
                int speed = Speed(devices[0], @"\n\s*Speed"), conf = Speed(devices[0], "Configured (?:Memory|Clock) Speed");
                Add("Memória RAM", "Pentes", devices.Count.ToString());
                Add("Memória RAM", "Velocidade", conf > 0 ? $"{conf} MT/s (o pente aguenta {speed})" : $"{speed} MT/s");
                if (conf > 0 && speed > 0 && conf < speed - 100)
                    items.Add(I(DiagLevels.Atencao, "Memória RAM", $"Memória a {conf} em vez de {speed} MT/s", "A memória está mais lenta do que aguenta, e o Ryzen depende muito dela nos jogos.",
                        "Na BIOS, ative o DOCP (ASUS) / EXPO / XMP e salve."));
                if (devices.Count == 1)
                    items.Add(I(DiagLevels.Dica, "Memória RAM", "Só um pente de memória", "Com um pente a memória funciona em canal simples, com metade da banda.", "Dois pentes iguais (dual channel) dão mais FPS em jogos."));
            }
        }
        // Swap em uso
        try
        {
            long swapTotal = 0, swapFree = 0;
            foreach (var line in File.ReadLines("/proc/meminfo"))
            {
                if (line.StartsWith("SwapTotal:")) swapTotal = long.Parse(line.Split(' ', StringSplitOptions.RemoveEmptyEntries)[1]);
                else if (line.StartsWith("SwapFree:")) swapFree = long.Parse(line.Split(' ', StringSplitOptions.RemoveEmptyEntries)[1]);
            }
            if (swapTotal > 0) Add("Memória RAM", "Swap em uso", $"{(swapTotal - swapFree) / 1024} MB de {swapTotal / 1024} MB");
        }
        catch { }
        // Serviços que falharam
        string? failed = Run("systemctl", "--failed --no-legend --plain", 6000);
        if (failed != null)
        {
            var units = failed.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Trim().Split(' ')[0]).Where(u => u.Length > 0).ToList();
            Add("Sistema", "Serviços com falha", units.Count == 0 ? "nenhum" : string.Join(", ", units.Take(5)));
            if (units.Count > 0)
                items.Add(I(DiagLevels.Atencao, "Sistema", units.Count == 1 ? $"Serviço com falha: {units[0]}" : $"{units.Count} serviços com falha",
                    string.Join(", ", units.Take(5)) + ".", "Veja o motivo com: systemctl status " + units[0]));
        }
        return new(facts, items, "Drivers e sistema:\n" + ctx);
    }
}
