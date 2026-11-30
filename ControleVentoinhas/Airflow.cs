namespace ControleVentoinhas;

// Arquivo compartilhado: o programa do PC e o aplicativo do celular compilam este mesmo arquivo
// (o celular o inclui pelo .csproj). Não usar nada de WinForms nem de MAUI aqui.

/// <summary>Lado do gabinete onde a ventoinha fica (vista pela janela: traseira à esquerda, frente à direita).</summary>
[System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<CaseSide>))]
public enum CaseSide { Frente, Topo, Tras, Fundo }

/// <summary>Uma ventoinha do gabinete (entrada ou saída de ar) com os dados de catálogo.</summary>
public sealed class CaseFan
{
    public string Name { get; set; } = "";
    public CaseSide Side { get; set; }
    /// <summary>Posição ao longo do lado, de 0 a 1 (frente/traseira: de cima para baixo; topo/fundo: de trás para a frente).</summary>
    public float Pos { get; set; } = 0.5f;
    /// <summary>true = joga ar para dentro (entrada); false = tira ar (exaustão).</summary>
    public bool Intake { get; set; }
    /// <summary>Fluxo de ar no ar livre, na rotação máxima (CFM).</summary>
    public float Cfm { get; set; } = 50;
    public float MaxRpm { get; set; } = 1200;
    /// <summary>Pressão estática máxima (mmH₂O).</summary>
    public float PressureMm { get; set; } = 1.2f;
    /// <summary>Está atrás do filtro de poeira.</summary>
    public bool Filter { get; set; }
    /// <summary>Parte do nome da ventoinha lida pelo programa (ex.: "industrial"). Vazio = ligada direto no 12 V, sempre no máximo.</summary>
    public string? Match { get; set; }
    public int SizeMm { get; set; } = 120;
    /// <summary>Ruído na rotação máxima (dBA).</summary>
    public float NoiseDb { get; set; } = 28;

    public CaseFan Clone() => (CaseFan)MemberwiseClone();

    [System.Text.Json.Serialization.JsonIgnore]
    public bool Fixed => string.IsNullOrWhiteSpace(Match);
}

/// <summary>Como é o gabinete: as ventoinhas de entrada/saída e o que vaza pelas frestas.</summary>
public sealed class CaseSetup
{
    public List<CaseFan> Fans { get; set; } = new();
    /// <summary>Temperatura do ar do quarto (°C). Não há sensor para ela.</summary>
    public float AmbientC { get; set; } = 26;
    /// <summary>Área somada das frestas sem filtro (slots PCI, grades, juntas das tampas, topo sem ventoinha), cm².</summary>
    public float LeakCm2 { get; set; } = 60;
    /// <summary>Volume interno do gabinete (litros), para as trocas de ar por minuto.</summary>
    public float VolumeL { get; set; } = 45;
    /// <summary>Quanto o filtro de poeira segura do fluxo das ventoinhas que ficam atrás dele (0,18 = 18%).</summary>
    public float FilterLoss { get; set; } = 0.18f;
    /// <summary>Calor do resto (placa-mãe, memória, SSD, ventoinhas) em watts. A fonte puxa ar de fora (virada para baixo).</summary>
    public float OtherWatts { get; set; } = 30;

    /// <summary>O gabinete do Júlio (informado em 29/11/2026): 1 RGB Rise Mode de entrada na frente, sem filtro;
    /// 2 RGB de saída no topo, embaixo do filtro magnético (50 CFM cada, no 12 V); e a Delta AFB1212HHE de saída atrás
    /// (120 CFM, 2900 RPM, 9 mmH₂O). A fonte puxa ar por baixo.</summary>
    public static CaseSetup Default() => new()
    {
        Fans =
        {
            new CaseFan { Name = "Frente RGB", Side = CaseSide.Frente, Pos = 0.45f, Intake = true, Cfm = 50, MaxRpm = 1650, PressureMm = 1.05f },
            new CaseFan { Name = "Topo RGB 1", Side = CaseSide.Topo, Pos = 0.36f, Cfm = 50, MaxRpm = 1650, PressureMm = 1.05f, Filter = true },
            new CaseFan { Name = "Topo RGB 2", Side = CaseSide.Topo, Pos = 0.67f, Cfm = 50, MaxRpm = 1650, PressureMm = 1.05f, Filter = true },
            new CaseFan { Name = "Delta", Side = CaseSide.Tras, Pos = 0.2f, Cfm = 120.07f, MaxRpm = 2900, PressureMm = 9.0f, Match = "industrial", SizeMm = 120, NoiseDb = 47 },
        }
    };

    /// <summary>Cópia independente (para simular sem mexer no gabinete de verdade).</summary>
    public CaseSetup Clone()
    {
        var c = (CaseSetup)MemberwiseClone();
        c.Fans = Fans.Select(f => (CaseFan)f.Clone()).ToList();
        return c;
    }
}

/// <summary>Fluxo calculado de uma ventoinha do gabinete.</summary>
public sealed class FanFlow
{
    public required CaseFan Fan { get; init; }
    /// <summary>Rotação lida (null = 12 V fixo ou sem leitura).</summary>
    public float? Rpm { get; init; }
    /// <summary>Rotação usada na conta (lida, ou a máxima quando é 12 V fixo).</summary>
    public float RpmUsed { get; init; }
    /// <summary>Fluxo de verdade com a pressão de dentro do gabinete (CFM).</summary>
    public float Cfm { get; set; }
    /// <summary>Fluxo no ar livre nessa rotação (CFM), sem filtro nem pressão.</summary>
    public float FreeCfm { get; init; }
    /// <summary>Não achou a leitura de rotação de uma ventoinha que deveria ter.</summary>
    public bool Guessed { get; init; }
}

/// <summary>Resultado do modelo de ar do gabinete (estimativa).</summary>
public sealed class AirflowResult
{
    public List<FanFlow> Fans { get; init; } = new();
    /// <summary>Pressão dentro do gabinete em relação ao quarto (Pa). Positiva = empurra o ar para fora pelas frestas.</summary>
    public float PressurePa { get; init; }
    public float PressureMm => PressurePa / 9.80665f;
    /// <summary>Somas das ventoinhas (CFM).</summary>
    public float InFansCfm { get; init; }
    public float OutFansCfm { get; init; }
    /// <summary>Ar pelas frestas sem filtro (CFM): positivo entra, negativo sai.</summary>
    public float LeakCfm { get; init; }
    /// <summary>Ar que atravessa o gabinete (CFM).</summary>
    public float ThroughCfm => Math.Max(InFansCfm + Math.Max(0, LeakCfm), OutFansCfm + Math.Max(0, -LeakCfm));
    /// <summary>Parte do ar que entra sem passar pelo filtro (0 a 1).</summary>
    public float UnfilteredShare { get; init; }
    public float AmbientC { get; init; }
    /// <summary>Calor jogado no ar do gabinete (W) e temperatura do ar que sai.</summary>
    public float Watts { get; init; }
    public float ExhaustC { get; init; }
    public float AirChangesPerMin { get; init; }
    /// <summary>"NEGATIVA", "POSITIVA" ou "EQUILIBRADA".</summary>
    public string Kind => Math.Abs(PressurePa) < 0.4f ? "EQUILIBRADA" : PressurePa < 0 ? "NEGATIVA" : "POSITIVA";
    /// <summary>Ruído estimado das ventoinhas do gabinete (dBA).</summary>
    public float NoiseDb { get; init; }
    /// <summary>Temperatura média do ar dentro do gabinete (°C).</summary>
    public float InteriorC => AmbientC + (ExhaustC - AmbientC) * 0.8f;
    /// <summary>Uma frase explicando o que fazer (ou null).</summary>
    public string? Tip { get; init; }
}

/// <summary>
/// Modelo físico simples do ar no gabinete. Cada ventoinha segue uma curva reta entre o fluxo livre
/// e a pressão estática máxima, escalada pela rotação (fluxo ∝ RPM, pressão ∝ RPM²). As frestas sem
/// filtro funcionam como um orifício. Acha a pressão de dentro em que o ar que entra é igual ao que sai.
/// </summary>
public static class AirflowModel
{
    const float CfmPerM3s = 2118.88f;
    const float PaPerMm = 9.80665f;
    const float AirDensity = 1.12f;   // kg/m³ (uns 30 °C a ~750 m de altitude)
    const float AirCp = 1005f;        // J/(kg·K)

    /// <param name="fans">Ventoinhas lidas pelo programa: nome, rotação e se é da CPU/GPU (essas não entram no gabinete).</param>
    public static AirflowResult Compute(CaseSetup setup, IEnumerable<(string Name, float? Rpm, bool CpuOrGpu)> fans, float? cpuW, float? gpuW,
        Func<int, float?>? rpmOverride = null)
    {
        var read = fans.ToList();
        var used = new HashSet<int>();
        var flows = new List<FanFlow>();
        // 1º as que têm nome combinado, depois a 1ª ventoinha livre que gira
        for (int fi = 0; fi < setup.Fans.Count; fi++)
        {
            var cf = setup.Fans[fi];
            float? rpm = null;
            bool guessed = false;
            if (!cf.Fixed)
            {
                int idx = -1;
                for (int i = 0; i < read.Count && idx < 0; i++)
                    if (!used.Contains(i) && read[i].Name.Contains(cf.Match!, StringComparison.OrdinalIgnoreCase)) idx = i;
                for (int i = 0; i < read.Count && idx < 0; i++)
                    if (!used.Contains(i) && !read[i].CpuOrGpu && read[i].Rpm is >= 1) idx = i;
                if (idx >= 0) { used.Add(idx); rpm = read[idx].Rpm; }
                if (rpm == null) guessed = true;
            }
            float rpmUsed = cf.Fixed ? cf.MaxRpm : rpm ?? cf.MaxRpm * 0.5f;
            if (rpmOverride?.Invoke(fi) is float ov) { rpmUsed = Math.Max(0, ov); rpm = rpmUsed; guessed = false; }
            float s = cf.MaxRpm > 0 ? Math.Clamp(rpmUsed / cf.MaxRpm, 0, 1f) : 0;
            flows.Add(new FanFlow { Fan = cf, Rpm = rpm, RpmUsed = rpmUsed, FreeCfm = cf.Cfm * s, Guessed = guessed });
        }

        // Curva de cada ventoinha na pressão p (Pa) de dentro do gabinete
        float FanCfm(FanFlow f, float p)
        {
            var cf = f.Fan;
            float s = cf.MaxRpm > 0 ? Math.Clamp(f.RpmUsed / cf.MaxRpm, 0, 1f) : 0;
            float q0 = cf.Cfm * s * (cf.Filter ? 1 - setup.FilterLoss : 1);
            float p0 = cf.PressureMm * PaPerMm * s * s;
            if (q0 <= 0 || p0 <= 0) return 0;
            float against = cf.Intake ? p : -p;       // pressão que a ventoinha precisa vencer
            return q0 * Math.Clamp(1 - against / p0, 0, 1f);   // nunca passa do catálogo (fluxo livre na rotação atual)
        }
        float k = 0.61f * setup.LeakCm2 / 10000f * MathF.Sqrt(2 / AirDensity) * CfmPerM3s; // CFM por √Pa
        float Leak(float p) => -Math.Sign(p) * k * MathF.Sqrt(Math.Abs(p));
        float Balance(float p)
        {
            float b = Leak(p);
            foreach (var f in flows) b += f.Fan.Intake ? FanCfm(f, p) : -FanCfm(f, p);
            return b;
        }

        // Balance cai quando a pressão sobe: bissecção
        float lo = -150, hi = 150;
        for (int i = 0; i < 60; i++)
        {
            float mid = (lo + hi) / 2;
            if (Balance(mid) > 0) lo = mid; else hi = mid;
        }
        float pIn = (lo + hi) / 2;
        float inF = 0, outF = 0, filtered = 0;
        foreach (var f in flows)
        {
            f.Cfm = FanCfm(f, pIn);
            if (f.Fan.Intake) { inF += f.Cfm; if (f.Fan.Filter) filtered += f.Cfm; }
            else outF += f.Cfm;
        }
        float leak = Leak(pIn);
        float enters = inF + Math.Max(0, leak);
        float through = Math.Max(enters, outF + Math.Max(0, -leak));

        double noise = 0;
        foreach (var f in flows)
        {
            float s = f.Fan.MaxRpm > 0 ? f.RpmUsed / f.Fan.MaxRpm : 0;
            if (s < 0.05f) continue;
            noise += Math.Pow(10, (f.Fan.NoiseDb + 50 * Math.Log10(s)) / 10);
        }

        float watts = (cpuW ?? 0) + (gpuW ?? 0) + setup.OtherWatts;
        float q = through / CfmPerM3s;
        float dT = q > 1e-4f ? Math.Min(40, watts / (AirDensity * AirCp * q)) : 40;

        return new AirflowResult
        {
            Fans = flows,
            PressurePa = pIn,
            InFansCfm = inF,
            OutFansCfm = outF,
            LeakCfm = leak,
            UnfilteredShare = enters > 0.1f ? Math.Clamp(1 - filtered / enters, 0, 1) : 0,
            AmbientC = setup.AmbientC,
            Watts = watts,
            ExhaustC = setup.AmbientC + dT,
            AirChangesPerMin = setup.VolumeL > 0 ? through * 28.3168f / setup.VolumeL : 0,
            NoiseDb = noise > 0 ? (float)(10 * Math.Log10(noise)) : 0,
            Tip = MakeTip(setup, flows, pIn),
        };
    }

    static string? MakeTip(CaseSetup setup, List<FanFlow> flows, float p)
    {
        bool intakeFiltered = flows.Any(f => f.Fan.Intake) && flows.Where(f => f.Fan.Intake).All(f => f.Fan.Filter);
        if (p > 0.4f)
            return intakeFiltered ? "Pressão positiva: o ar sobra e sai pelas frestas, então a poeira só entra pelo filtro."
                : "Pressão positiva: o ar sobra e sai pelas frestas. A entrada não tem filtro, então a poeira entra por ela.";
        if (p >= -0.4f) return null;
        float inMax = flows.Where(f => f.Fan.Intake).Sum(f => f.FreeCfm * (f.Fan.Filter ? 1 - setup.FilterLoss : 1));
        float outFixed = flows.Where(f => !f.Fan.Intake && f.Fan.Fixed).Sum(f => f.FreeCfm * (f.Fan.Filter ? 1 - setup.FilterLoss : 1));
        var ctrl = flows.Where(f => !f.Fan.Intake && !f.Fan.Fixed).OrderByDescending(f => f.Fan.Cfm).FirstOrDefault();
        if (outFixed >= inMax)
            return $"Sai mais ar do que entra: o que falta entra pelas frestas, sem filtro. Só as de saída fixas tiram {outFixed:0} CFM e a frente põe {inMax:0} CFM: veja o cenário com 2 entradas.";
        if (ctrl != null && ctrl.Fan.Cfm > 0)
        {
            float pct = Math.Clamp((inMax - outFixed) / ctrl.Fan.Cfm * 100, 0, 100);
            return $"Sai mais ar do que entra. Deixe a {ctrl.Fan.Name} abaixo de {pct:0}% da rotação para a pressão ficar positiva.";
        }
        return "Sai mais ar do que entra: o que falta entra pelas frestas, sem filtro.";
    }
}
