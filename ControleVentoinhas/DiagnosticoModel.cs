namespace ControleVentoinhas;

// =====================================================================================
//  Diagnóstico com um toque e assistente de montagem: só os DADOS (iguais no programa do
//  Windows, no serviço e na janela do Linux e no celular). Nada de WinForms nem de MAUI.
//  O PC monta e manda pela API (/api/diagnostico e /api/montagem); os outros só desenham.
// =====================================================================================

/// <summary>Gravidade de um item do diagnóstico.</summary>
public static class DiagLevels
{
    public const string Critico = "critico", Atencao = "atencao", Dica = "dica", Ok = "ok";
    public static readonly string[] All = { Critico, Atencao, Dica, Ok };

    public static int Rank(string? level) => level switch { Critico => 0, Atencao => 1, Dica => 2, _ => 3 };

    public static string Label(string? level) => level switch
    {
        Critico => "Resolver já", Atencao => "Atenção", Dica => "Dica", _ => "Tudo certo",
    };

    /// <summary>Áreas olhadas pelo diagnóstico (na ordem em que aparecem).</summary>
    public static readonly string[] Areas = { "Temperaturas", "Ventoinhas", "Discos", "Memória RAM", "Drivers", "Sistema", "Gabinete", "Energia" };
}

/// <summary>Uma coisa que o diagnóstico achou (problema, dica ou "está tudo certo").</summary>
public sealed class DiagItem
{
    /// <summary><see cref="DiagLevels"/>.</summary>
    public string Level { get; set; } = DiagLevels.Dica;
    /// <summary>Uma das <see cref="DiagLevels.Areas"/>.</summary>
    public string Area { get; set; } = "Sistema";
    public string Title { get; set; } = "";
    public string Detail { get; set; } = "";
    /// <summary>O que fazer (null = nada).</summary>
    public string? Action { get; set; }
}

/// <summary>Uma leitura usada no diagnóstico (mostrada embaixo da lista: "o que foi olhado").</summary>
public sealed class DiagFact
{
    public string Area { get; set; } = "";
    public string Label { get; set; } = "";
    public string Value { get; set; } = "";
}

/// <summary>Resultado de um diagnóstico.</summary>
public sealed class DiagReport
{
    public DateTime At { get; set; }
    /// <summary>Nota de 0 a 100 (100 = nada a melhorar).</summary>
    public int Score { get; set; }
    /// <summary>Uma ou duas frases.</summary>
    public string Summary { get; set; } = "";
    /// <summary>A IA revisou a lista (false = só as regras do programa).</summary>
    public bool ByAi { get; set; }
    public string? AiName { get; set; }
    /// <summary>Por que a IA não entrou (sem chave, sem internet...). A lista das regras continua valendo.</summary>
    public string? AiNote { get; set; }
    /// <summary>Quanto tempo levou (s).</summary>
    public float Seconds { get; set; }
    /// <summary>"Windows" ou "Linux".</summary>
    public string Os { get; set; } = "";
    public List<DiagItem> Items { get; set; } = new();
    public List<DiagFact> Facts { get; set; } = new();

    public int Count(string level) => Items.Count(i => i.Level == level);
}

/// <summary>Estado do diagnóstico no PC (GET /api/diagnostico).</summary>
public sealed class DiagState
{
    public bool Busy { get; set; }
    /// <summary>O que está fazendo agora ("Lendo os drivers…").</summary>
    public string? Step { get; set; }
    public string? Error { get; set; }
    public bool AiConfigured { get; set; }
    public string? AiName { get; set; }
    public DiagReport? Report { get; set; }
    /// <summary>A nota do diagnóstico anterior (para mostrar se melhorou).</summary>
    public int? PreviousScore { get; set; }
    public DateTime? PreviousAt { get; set; }
}

// ---------------------------------- Montagem ----------------------------------

/// <summary>Um lugar do gabinete onde cabe uma ventoinha de 120 mm. At/Of: "no topo, atrás" / "do topo, de trás" (para as frases).</summary>
public sealed record CaseSlot(string Id, string Name, string At, string Of, CaseSide Side, float Pos, bool Filter, bool CanIntake, bool CanExhaust);

/// <summary>Uma ventoinha numa montagem sugerida.</summary>
public sealed class MountFan
{
    /// <summary>Nome da ventoinha (igual ao do gabinete: "Frente RGB", "Delta"...).</summary>
    public string Name { get; set; } = "";
    public string Slot { get; set; } = "";
    public string SlotName { get; set; } = "";
    public CaseSide Side { get; set; }
    public float Pos { get; set; }
    public bool Intake { get; set; }
    public bool Filter { get; set; }
    public float Cfm { get; set; }
    /// <summary>Mudou de lugar ou de sentido em relação a como está hoje.</summary>
    public bool Moved { get; set; }
}

/// <summary>Uma montagem simulada (a de hoje ou uma sugestão).</summary>
public sealed class MountPlan
{
    public string Title { get; set; } = "";
    /// <summary>Selo curto ("HOJE", "−3 °C").</summary>
    public string Badge { get; set; } = "";
    public bool Current { get; set; }
    public List<MountFan> Fans { get; set; } = new();
    /// <summary>Ar que chega no cooler do processador e embaixo da placa de vídeo (°C), da simulação dos fluidos.</summary>
    public float CpuAirC { get; set; }
    public float GpuAirC { get; set; }
    public float InteriorC { get; set; }
    public float ExhaustC { get; set; }
    public float PressurePa { get; set; }
    /// <summary>Parte do ar que entra sem filtro (0 a 100%).</summary>
    public float UnfilteredPct { get; set; }
    public float ThroughCfm { get; set; }
    public float NoiseDb { get; set; }
    /// <summary>Estimativa de quanto o processador e a placa de vídeo mudam em relação a hoje (°C; negativo = mais frio).</summary>
    public float CpuDeltaC { get; set; }
    public float GpuDeltaC { get; set; }
    /// <summary>Nota (menor = melhor): temperaturas + poeira.</summary>
    public float Score { get; set; }
    /// <summary>O que mudar, passo a passo.</summary>
    public List<string> Steps { get; set; } = new();
    /// <summary>Por que é boa (ou o que perde).</summary>
    public string Why { get; set; } = "";

    /// <summary>Monta o gabinete (para o simulador 3D) com as ventoinhas desta montagem.</summary>
    public CaseSetup ToSetup(CaseSetup baseSetup)
    {
        var s = baseSetup.Clone();
        foreach (var mf in Fans)
        {
            var f = s.Fans.FirstOrDefault(x => x.Name == mf.Name);
            if (f == null) continue;
            f.Side = mf.Side; f.Pos = mf.Pos; f.Intake = mf.Intake; f.Filter = mf.Filter;
        }
        return s;
    }
}

/// <summary>Resultado do assistente de montagem.</summary>
public sealed class MountReport
{
    public DateTime At { get; set; }
    /// <summary>Watts usados na simulação (processador e placa de vídeo, jogando).</summary>
    public float CpuW { get; set; }
    public float GpuW { get; set; }
    public float AmbientC { get; set; }
    /// <summary>Quantas montagens foram testadas no modelo rápido e quantas na simulação dos fluidos.</summary>
    public int Tested { get; set; }
    public int Simulated { get; set; }
    public float Seconds { get; set; }
    public string Summary { get; set; } = "";
    /// <summary>A 1ª é a de hoje; as outras, as melhores (da melhor para a pior).</summary>
    public List<MountPlan> Plans { get; set; } = new();
    /// <summary>Lugares considerados no gabinete.</summary>
    public List<string> Slots { get; set; } = new();
}

/// <summary>Estado do assistente de montagem no PC (GET /api/montagem).</summary>
public sealed class MountState
{
    public bool Busy { get; set; }
    /// <summary>0 a 1.</summary>
    public float Progress { get; set; }
    public string? Error { get; set; }
    public MountReport? Report { get; set; }
}
