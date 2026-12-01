using System.Diagnostics;
using System.Globalization;
using System.Numerics;

namespace ControleVentoinhas;

/// <summary>
/// Assistente de montagem: testa onde cada ventoinha do gabinete fica melhor (lugar e sentido do ar).
/// 1) Gera todas as montagens possíveis com as ventoinhas que a pessoa tem nos lugares do gabinete Hayom.
/// 2) Passa todas pelo modelo rápido (equilíbrio de pressão, <see cref="AirflowModel"/>) e descarta as ruins.
/// 3) As melhores vão para a simulação dos fluidos (<see cref="CaseFluid"/>, a mesma do Gabinete 3D), que mede
///    a temperatura do ar que chega no cooler do processador e embaixo da placa de vídeo.
/// A temperatura da peça acompanha a do ar que chega nela (mesmo calor e mesma ventoinha), então a diferença do
/// ar é a diferença estimada na peça.
/// Código comum: roda no programa do Windows e no serviço do Linux. O celular só pede pela API.
/// </summary>
public static class MountAdvisor
{
    static readonly CultureInfo Br = CultureInfo.GetCultureInfo("pt-BR");

    /// <summary>Lugares de 120 mm do gabinete Hayom (frente com 3, topo com 2 embaixo do filtro magnético, 1 atrás).
    /// A fonte fica no fundo com a ventoinha para baixo, então o fundo não tem lugar.</summary>
    public static readonly CaseSlot[] HayomSlots =
    {
        new("frente-cima", "frente, em cima", "na frente, em cima", "da frente, de cima", CaseSide.Frente, 0.24f, false, true, false),
        new("frente-meio", "frente, no meio", "na frente, no meio", "da frente, do meio", CaseSide.Frente, 0.54f, false, true, false),
        new("frente-baixo", "frente, embaixo", "na frente, embaixo", "da frente, de baixo", CaseSide.Frente, 0.80f, false, true, false),
        new("topo-tras", "topo, atrás", "no topo, atrás", "do topo, de trás", CaseSide.Topo, 0.37f, true, true, true),
        new("topo-frente", "topo, na frente", "no topo, na frente", "do topo, da frente", CaseSide.Topo, 0.72f, true, true, true),
        new("tras", "traseira", "na traseira", "da traseira", CaseSide.Tras, 0.2f, false, false, true),
    };

    public sealed record Input(CaseSetup Case, IReadOnlyList<(string Name, float? Rpm, bool CpuOrGpu)> Fans,
        float CpuW, float GpuW, float? CpuFanRpm, float? GpuFanRpm, bool HasGpu);

    /// <summary>
    /// Dados de agora para a simulação (linha da interface). A carga é a de um jogo: o maior consumo da última hora,
    /// e pelo menos 60 W no processador e na placa de vídeo, para a comparação valer quando o PC esquenta.
    /// </summary>
    public static Input FromLive(AppConfig cfg, HardwareService hw, History history)
    {
        var snap = hw.Latest;
        var read = new List<(string Name, float? Rpm, bool CpuOrGpu)>();
        float? cpuRpm = null, gpuRpm = null;
        foreach (var f in hw.Fans)
        {
            if (f.Index >= snap.Fans.Length) continue;
            var r = snap.Fans[f.Index];
            bool isCpu = !f.IsGpu && (f.Info.Name.Contains("CPU", StringComparison.OrdinalIgnoreCase) || f.ControlSensor.Name.Contains("CPU", StringComparison.OrdinalIgnoreCase));
            if (f.IsGpu) gpuRpm ??= r.Rpm; else if (isCpu) cpuRpm ??= r.Rpm;
            read.Add((f.Info.Name, r.Rpm, f.IsGpu || isCpu));
        }
        bool hasGpu = hw.GpuTemp != null || hw.Fans.Any(f => f.IsGpu);
        int perHour = Math.Max(10, 3_600_000 / Math.Max(250, cfg.IntervalMs));
        float Max(string key)
        {
            var v = history.Last(key, Math.Min(history.Count, perHour)).Where(x => float.IsFinite(x)).ToArray();
            return v.Length == 0 ? 0 : v.Max();
        }
        float cpuW = Math.Clamp(Math.Max(Math.Max(snap.CpuW ?? 0, Max("pw:cpu")), 60), 0, 200);
        float gpuW = hasGpu ? Math.Clamp(Math.Max(Math.Max(snap.GpuW ?? 0, Max("pw:gpu")), 60), 0, 350) : 0;
        return new Input(cfg.Case ?? CaseSetup.Default(), read, MathF.Round(cpuW), MathF.Round(gpuW), cpuRpm, gpuRpm, hasGpu);
    }

    /// <summary>Lugar onde uma ventoinha do gabinete está hoje (o mais perto do mesmo lado).</summary>
    public static CaseSlot SlotOf(CaseFan f) =>
        HayomSlots.Where(s => s.Side == f.Side).OrderBy(s => Math.Abs(s.Pos - f.Pos)).FirstOrDefault()
        ?? new CaseSlot("x-" + f.Side, f.Side.ToString().ToLowerInvariant(), "no " + f.Side.ToString().ToLowerInvariant(), "do " + f.Side.ToString().ToLowerInvariant(), f.Side, f.Pos, f.Filter, true, true);

    sealed class Candidate
    {
        public required int[] Slot;          // lugar de cada ventoinha (índice em HayomSlots)
        public required bool[] Intake;
        public CaseSetup Setup = null!;
        public AirflowResult Air = null!;
        public float Quick;
        public float CpuAir, GpuAir;
        public int Moves;
    }

    public static MountReport Run(Input inp, Action<float>? progress, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var fans = inp.Case.Fans;
        int n = fans.Count;
        var slots = HayomSlots;
        // Como está hoje
        var curSlot = fans.Select(f => Array.IndexOf(slots, SlotOf(f))).ToArray();
        var cur = Make(inp, curSlot, fans.Select(f => f.Intake).ToArray(), curSlot, fans);

        // 1) Todas as montagens: cada ventoinha num lugar diferente, em cada sentido permitido
        var byKey = new Dictionary<string, Candidate>();
        var pick = new int[n];
        var dir = new bool[n];
        void Place(int i, int used)
        {
            if (i == n)
            {
                if (!dir.Contains(true) || !dir.Contains(false)) return;
                // Ventoinhas iguais trocadas de lugar dão a mesma montagem
                string key = string.Join("|", Enumerable.Range(0, n).Select(k => $"{Spec(fans[k])}@{pick[k]}{(dir[k] ? "i" : "o")}").Order());
                var cand = Make(inp, (int[])pick.Clone(), (bool[])dir.Clone(), curSlot, fans, quick: true);
                // Das repetidas, fica a que dá menos trabalho (as iguais não trocam de lugar à toa)
                if (!byKey.TryGetValue(key, out var old) || cand.Moves < old.Moves) byKey[key] = cand;
                return;
            }
            for (int s = 0; s < slots.Length; s++)
            {
                if ((used & (1 << s)) != 0) continue;
                pick[i] = s;
                if (slots[s].CanIntake) { dir[i] = true; Place(i + 1, used | 1 << s); }
                if (slots[s].CanExhaust) { dir[i] = false; Place(i + 1, used | 1 << s); }
            }
        }
        Place(0, 0);
        var all = byKey.Values.ToList();
        foreach (var c in all) c.Air = AirflowModel.Compute(c.Setup, inp.Fans, inp.CpuW, inp.GpuW);
        ct.ThrowIfCancellationRequested();

        // 2) Modelo rápido: ar que entra no gabinete (temperatura média de dentro) + poeira + trabalho para mudar
        foreach (var c in all) c.Quick = QuickScore(c);
        // As melhores no modelo rápido + as que puxam menos poeira (o modelo rápido não vê bem o ar perto das peças)
        var finalists = all.OrderBy(c => c.Quick).Take(12)
            .Concat(all.OrderBy(c => Dust(c.Air)).ThenBy(c => c.Quick).Take(4)).Distinct().ToList();
        if (!finalists.Any(c => SameAs(c, cur))) finalists.Add(cur);
        else cur = finalists.First(c => SameAs(c, cur));

        // 3) Simulação dos fluidos (cada montagem numa linha; metade dos núcleos)
        int done = 0;
        progress?.Invoke(0.02f);
        Parallel.ForEach(finalists, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2), CancellationToken = ct }, c =>
        {
            Simulate(inp, c, ct);
            progress?.Invoke(0.05f + 0.95f * Interlocked.Increment(ref done) / finalists.Count);
        });

        float amb = inp.Case.AmbientC;
        float Final(Candidate c) => (c.CpuAir - amb) + 0.8f * (c.GpuAir - amb) + Dust(c.Air) + 0.15f * c.Moves;
        var ranked = finalists.Where(c => !ReferenceEquals(c, cur)).OrderBy(Final).ToList();
        // Três escolhas com "jeitos" diferentes (virar a do topo de trás ou a da frente dá quase o mesmo):
        // a melhor no geral, a mais fria e a que puxa menos poeira (ou a próxima melhor)
        float Heat(Candidate c) => (c.CpuAir - amb) + 0.8f * (c.GpuAir - amb);
        var better = ranked.Where(c => Final(c) < Final(cur) - 0.05f).ToList();
        var best = new List<(Candidate c, string title)>();
        var shapes = new HashSet<string>();
        void Pick(Candidate? c, string title) { if (c != null && best.Count < 3 && shapes.Add(Shape(c))) best.Add((c, title)); }
        Pick(better.FirstOrDefault(), "Melhor no geral");
        Pick(better.Where(c => Heat(c) < Heat(cur) - 0.25f && !shapes.Contains(Shape(c))).OrderBy(Heat).FirstOrDefault(), "A mais fria");
        Pick(better.Where(c => Dust(c.Air) < Dust(cur.Air) - 0.2f && !shapes.Contains(Shape(c))).OrderBy(c => Dust(c.Air)).ThenBy(Heat).FirstOrDefault(), "Menos poeira");
        foreach (var c in better) Pick(c, "Outra opção");

        var report = new MountReport
        {
            At = DateTime.Now, CpuW = inp.CpuW, GpuW = inp.GpuW, AmbientC = amb,
            Tested = all.Count, Simulated = finalists.Count,
            Slots = slots.Select(s => s.Name).ToList(),
        };
        var curPlan = ToPlan(cur, cur, curSlot, fans, Final(cur));
        curPlan.Current = true; curPlan.Title = "Como está hoje"; curPlan.Badge = "HOJE";
        curPlan.Why = Describe(cur.Air);
        report.Plans.Add(curPlan);
        foreach (var (c, title) in best)
        {
            var p = ToPlan(c, cur, curSlot, fans, Final(c));
            p.Title = title;
            float gain = Math.Min(p.CpuDeltaC, p.GpuDeltaC);
            p.Badge = gain <= -0.25f ? $"{F(gain, "+0.0;−0.0")} °C" : p.UnfilteredPct < curPlan.UnfilteredPct - 5 ? "−POEIRA" : "MELHOR";
            p.Why = Why(p, curPlan);
            report.Plans.Add(p);
        }
        report.Summary = best.Count == 0
            ? "A montagem de hoje já é a melhor que dá com essas ventoinhas nesses lugares."
            : Summary(report.Plans[1], curPlan);
        report.Seconds = (float)sw.Elapsed.TotalSeconds;
        progress?.Invoke(1);
        return report;
    }

    /// <summary>Quantas entram e saem em cada lado e onde fica cada tipo de ventoinha.</summary>
    static string Shape(Candidate c) => string.Join(";", c.Setup.Fans.Select(f => $"{Spec(f)}:{f.Side}{(f.Intake ? "i" : "o")}").Order());

    static string Spec(CaseFan f) => $"{f.Cfm:0.#}/{f.MaxRpm:0}/{f.PressureMm:0.##}/{f.Match}";

    static bool SameAs(Candidate a, Candidate b) => a.Slot.SequenceEqual(b.Slot) && a.Intake.SequenceEqual(b.Intake);

    static Candidate Make(Input inp, int[] slot, bool[] intake, int[] curSlot, List<CaseFan> fans, bool quick = false)
    {
        var setup = inp.Case.Clone();
        int moves = 0;
        for (int i = 0; i < setup.Fans.Count; i++)
        {
            var s = HayomSlots[slot[i]];
            var f = setup.Fans[i];
            if (slot[i] != curSlot[i]) moves += 2; else if (intake[i] != fans[i].Intake) moves += 1;
            f.Side = s.Side; f.Pos = s.Pos; f.Intake = intake[i]; f.Filter = s.Filter;
        }
        var air = quick ? null! : AirflowModel.Compute(setup, inp.Fans, inp.CpuW, inp.GpuW);
        return new Candidate { Slot = slot, Intake = intake, Setup = setup, Air = air, Moves = moves };
    }

    /// <summary>Poeira em "graus equivalentes": ar sem filtro e pressão negativa (puxa pelas frestas).</summary>
    static float Dust(AirflowResult a) => a.UnfilteredShare * 2.5f + (a.PressurePa < -0.4f ? 0.8f : 0);

    static float QuickScore(Candidate c)
    {
        var a = c.Air;
        // Ar que passa perto das peças: entrada na frente sopra direto no cooler e na placa de vídeo;
        // saída atrás/no topo tira o ar quente de onde ele sobe.
        float front = 0, rear = 0, topOut = 0, topIn = 0;
        foreach (var ff in a.Fans)
        {
            var f = ff.Fan;
            if (f.Side == CaseSide.Frente && f.Intake) front += ff.Cfm * (f.Pos > 0.7f ? 0.8f : 1f);
            else if (f.Side == CaseSide.Tras && !f.Intake) rear += ff.Cfm;
            else if (f.Side == CaseSide.Topo) { if (f.Intake) topIn += ff.Cfm; else topOut += ff.Cfm * (f.Pos < 0.5f ? 1f : 0.75f); }
        }
        float useful = front + 0.9f * rear + 0.6f * topOut + 0.35f * topIn;
        return (a.InteriorC - a.AmbientC) * 1.4f + Dust(a) + 0.15f * c.Moves - useful * 0.01f;
    }

    // Caixas onde o ar é medido (mm; x: 0 = traseira → 420 = frente, y: 0 = chão → 440 = topo, z: 0 = placa-mãe → 200 = vidro)
    static readonly (Vector3 lo, Vector3 hi) CpuBox = (new(188, 272, 20), new(214, 390, 120));
    static readonly (Vector3 lo, Vector3 hi) GpuBox = (new(24, 150, 22), new(232, 190, 108));

    static void Simulate(Input inp, Candidate c, CancellationToken ct)
    {
        var fl = new CaseFluid(25);
        float? cpuFan = inp.CpuFanRpm is float r && r > 50 ? r : 1300;
        float? gpuFan = inp.GpuFanRpm is float g && g > 50 ? g : 1600;
        fl.Configure(c.Air, inp.CpuW, inp.GpuW, c.Setup.OtherWatts, cpuFan, gpuFan, inp.HasGpu);
        // Até o ar "esquentar" (regime), depois a média de um trecho (a turbulência mexe a cada passo)
        const float dt = 0.006f;
        for (int i = 0; i < 900; i++) { fl.Step(dt); if ((i & 63) == 0) ct.ThrowIfCancellationRequested(); }
        double cpu = 0, gpu = 0; int m = 0;
        for (int i = 0; i < 300; i++)
        {
            fl.Step(dt);
            if (i % 10 != 0) continue;
            cpu += Avg(fl, CpuBox); gpu += Avg(fl, GpuBox); m++;
        }
        c.CpuAir = (float)(cpu / m);
        c.GpuAir = (float)(gpu / m);
    }

    static float Avg(CaseFluid fl, (Vector3 lo, Vector3 hi) box)
    {
        double s = 0; int n = 0;
        for (int a = 0; a < 4; a++) for (int b = 0; b < 4; b++) for (int d = 0; d < 3; d++)
        {
            var p = new Vector3(Lerp(box.lo.X, box.hi.X, a / 3f), Lerp(box.lo.Y, box.hi.Y, b / 3f), Lerp(box.lo.Z, box.hi.Z, d / 2f));
            if (fl.IsSolidAt(p)) continue;
            s += fl.Temperature(p); n++;
        }
        return n > 0 ? (float)(s / n) : fl.InteriorC;
        static float Lerp(float x, float y, float t) => x + (y - x) * t;
    }

    static MountPlan ToPlan(Candidate c, Candidate cur, int[] curSlot, List<CaseFan> fans, float score)
    {
        var a = c.Air;
        var p = new MountPlan
        {
            CpuAirC = Round1(c.CpuAir), GpuAirC = Round1(c.GpuAir), InteriorC = Round1(a.InteriorC), ExhaustC = Round1(a.ExhaustC),
            PressurePa = Round1(a.PressurePa), UnfilteredPct = MathF.Round(a.UnfilteredShare * 100), ThroughCfm = MathF.Round(a.ThroughCfm),
            NoiseDb = Round1(a.NoiseDb), CpuDeltaC = Round1(c.CpuAir - cur.CpuAir), GpuDeltaC = Round1(c.GpuAir - cur.GpuAir), Score = Round1(score),
        };
        for (int i = 0; i < fans.Count; i++)
        {
            var s = HayomSlots[c.Slot[i]];
            bool moved = c.Slot[i] != curSlot[i] || c.Intake[i] != fans[i].Intake;
            p.Fans.Add(new MountFan
            {
                Name = fans[i].Name, Slot = s.Id, SlotName = s.Name, Side = s.Side, Pos = s.Pos, Intake = c.Intake[i], Filter = s.Filter,
                Cfm = MathF.Round(a.Fans[i].Cfm, 1), Moved = moved,
            });
        }
        p.Steps = Steps(c, curSlot, fans);
        return p;
    }

    static float Round1(float v) => MathF.Round(v, 1);
    static string F(float v, string f) => v.ToString(f, Br);

    /// <summary>O que mudar, uma frase por ventoinha (primeiro as que só viram, depois as que mudam de lugar).</summary>
    static List<string> Steps(Candidate c, int[] curSlot, List<CaseFan> fans)
    {
        var flips = new List<string>();
        var moves = new List<string>();
        for (int i = 0; i < fans.Count; i++)
        {
            var from = HayomSlots[curSlot[i]];
            var to = HayomSlots[c.Slot[i]];
            string sentido = c.Intake[i] ? "jogando ar para dentro" : "tirando ar de dentro";
            if (c.Slot[i] != curSlot[i])
                moves.Add($"Tire a {fans[i].Name} {from.Of} e prenda {to.At}, {sentido}.");
            else if (c.Intake[i] != fans[i].Intake)
                flips.Add($"Vire a {fans[i].Name} ({to.At}) ao contrário, {sentido}.");
        }
        var all = flips.Concat(moves).ToList();
        if (all.Count > 0)
            all.Add("Dica: a ventoinha sopra para o lado das hastes que seguram o motor (o lado da etiqueta). Muitas têm uma seta na lateral.");
        return all;
    }

    static string Describe(AirflowResult a) =>
        $"Pressão {a.Kind.ToLowerInvariant()} ({F(a.PressurePa, "+0.0;−0.0;0.0")} Pa), {F(a.UnfilteredShare * 100, "0")}% do ar entra sem filtro, {F(a.ThroughCfm, "0")} CFM atravessando o gabinete.";

    static string Why(MountPlan p, MountPlan cur)
    {
        var parts = new List<string>();
        if (p.CpuDeltaC <= -0.25f) parts.Add($"o ar chega {F(-p.CpuDeltaC, "0.0")} °C mais frio no processador");
        else if (p.CpuDeltaC >= 0.25f) parts.Add($"o processador fica {F(p.CpuDeltaC, "0.0")} °C mais quente");
        if (p.GpuDeltaC <= -0.25f) parts.Add($"{F(-p.GpuDeltaC, "0.0")} °C mais frio na placa de vídeo");
        else if (p.GpuDeltaC >= 0.25f) parts.Add($"a placa de vídeo fica {F(p.GpuDeltaC, "0.0")} °C mais quente");
        if (p.UnfilteredPct < cur.UnfilteredPct - 5) parts.Add($"entra menos poeira ({F(p.UnfilteredPct, "0")}% sem filtro, hoje {F(cur.UnfilteredPct, "0")}%)");
        else if (p.UnfilteredPct > cur.UnfilteredPct + 5) parts.Add($"entra mais ar sem filtro ({F(p.UnfilteredPct, "0")}%)");
        if (p.PressurePa > 0.4f && cur.PressurePa <= 0.4f) parts.Add("a pressão fica positiva (a poeira não entra pelas frestas)");
        string s = parts.Count == 0 ? "Fica parecida com a de hoje." : char.ToUpper(parts[0][0]) + string.Join(", ", parts)[1..] + ".";
        int moved = p.Fans.Count(f => f.Moved);
        return s + (moved == 0 ? "" : moved == 1 ? " Mexe em 1 ventoinha." : $" Mexe em {moved} ventoinhas.");
    }

    static string Summary(MountPlan best, MountPlan cur)
    {
        var steps = best.Steps.Where(x => !x.StartsWith("Dica")).ToList();
        string what = steps.Count == 1 ? steps[0].TrimEnd('.') : $"Mexendo em {steps.Count} ventoinhas (veja os passos)";
        string gain = best.CpuDeltaC <= -0.25f ? $" o processador recebe ar {F(-best.CpuDeltaC, "0.0")} °C mais frio" +
                                                 (best.GpuDeltaC <= -0.25f ? $" e a placa de vídeo {F(-best.GpuDeltaC, "0.0")} °C." : ".")
            : best.GpuDeltaC <= -0.25f ? $" a placa de vídeo recebe ar {F(-best.GpuDeltaC, "0.0")} °C mais frio."
            : best.UnfilteredPct < cur.UnfilteredPct - 5 ? " entra menos poeira, com as temperaturas quase iguais." : " fica um pouco melhor.";
        return what + ":" + gain;
    }
}
