using System.Text.Json;
using System.Text.Json.Serialization;

namespace ControleVentoinhasMobile.Services;

// Formato definido em docs/API-celular.md (servidor do app do PC).

public class PcInfo
{
    public string App { get; set; } = "";
    public string Version { get; set; } = "";
    public string Name { get; set; } = "";
    public bool PairingRequired { get; set; } = true;
    /// <summary>Identidade fixa do sistema do PC (programa 3.10+). Windows e Linux do mesmo PC têm identidades diferentes.</summary>
    public string? Id { get; set; }
    /// <summary>"Windows" ou "Linux" (programa 3.10+).</summary>
    public string? Os { get; set; }
    /// <summary>Identidade do PC físico: igual no Windows e no Debian do mesmo computador (programa 3.27+).</summary>
    public string? PcId { get; set; }
}

public class PairResult
{
    public string Token { get; set; } = "";
    public string Name { get; set; } = "";
    public string? Id { get; set; }
    public string? Os { get; set; }
    public string? PcId { get; set; }
}

public class TempDto
{
    public string Id { get; set; } = "";
    public string Label { get; set; } = "";
    public float? Value { get; set; }
}

public class FanDto
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public bool IsGpu { get; set; }
    public float? Rpm { get; set; }
    public float? Applied { get; set; }
    public string Mode { get; set; } = "Auto";
    public float ManualPercent { get; set; } = 50;
    public string Status { get; set; } = "";
    public bool Alert { get; set; }
    /// <summary>intake | exhaust | cpu | gpu | other (servidor v3.5; senão o app deduz pelo nome).</summary>
    public string? Role { get; set; }
}

/// <summary>Desempenho (servidor v3.5+). Tudo pode vir null.</summary>
public class PerfDto
{
    public float? CpuLoad { get; set; }
    public float? GpuLoad { get; set; }
    public float? RamLoad { get; set; }
    public float? CpuClockMhz { get; set; }
    public float? GpuClockMhz { get; set; }
    public float? CpuPowerW { get; set; }
    public float? GpuPowerW { get; set; }
    public float? PcPowerW { get; set; }
    public float? Fps { get; set; }
    public float? FrameTimeMs { get; set; }
    public string? FpsApp { get; set; }
    /// <summary>Memória da placa de vídeo (servidor 3.29+): clock em MHz e VRAM em MB.</summary>
    public float? GpuMemClockMhz { get; set; }
    public float? GpuMemUsedMb { get; set; }
    public float? GpuMemTotalMb { get; set; }
}

public class DiskDto
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public float? LifePercent { get; set; }
    public float? WrittenTb { get; set; }
    public float? Temp { get; set; }
    public string Health { get; set; } = "";
    public bool Alert { get; set; }
    public string? Reason { get; set; }
}

public class StatusDto
{
    public string App { get; set; } = "";
    public string Version { get; set; } = "";
    public string Name { get; set; } = "";
    public bool SafetyActive { get; set; }
    public bool Paused { get; set; }
    public string ActiveProfile { get; set; } = "";
    /// <summary>Identidade do PC físico (servidor 3.27+).</summary>
    public string? PcId { get; set; }
    /// <summary>Sistema em execução: "windows" ou "linux" (servidor 3.26+).</summary>
    public string? Os { get; set; }
    public List<string> Profiles { get; set; } = new();
    public List<TempDto> Temps { get; set; } = new();
    public List<FanDto> Fans { get; set; } = new();
    public PerfDto? Perf { get; set; }
    public List<DiskDto> Disks { get; set; } = new();
    public int? IntervalMs { get; set; }
    public HardwareDto? Hardware { get; set; }
    public RecordingDto? Recording { get; set; }
    /// <summary>Há quanto tempo o Windows está ligado (servidor 3.5.1+).</summary>
    public long? UptimeSec { get; set; }
    /// <summary>Ventoinhas do gabinete para o desenho do fluxo de ar (servidor 3.6.0+). null = padrão.</summary>
    public ControleVentoinhas.CaseSetup? Case { get; set; }
    /// <summary>Clima lá fora e reforço das curvas (servidor 3.14.0+). null = PC antigo.</summary>
    public ClimaDto? Clima { get; set; }
    /// <summary>O que as luzes RGB do PC mostram agora (servidor 3.12+). null = as luzes do desenho ficam com as cores de sempre.</summary>
    public RgbLookDto? Rgb { get; set; }
    /// <summary>Próximo desligamento (servidor 3.21+). null = nada agendado.</summary>
    public ShutdownDto? Shutdown { get; set; }
    /// <summary>Avisos do PC dos últimos 30 min: download, render, jogo atualizado (servidor 3.21+).</summary>
    public List<NoticeDto>? Notices { get; set; }
    /// <summary>CPU como aparece na tela do PC, com a escolha e o ajuste (servidor 3.31+). `virtual:cpu` é sempre o Tctl puro (alertas).</summary>
    public TempDto? CpuShown { get; set; }

    public TempDto? Temp(string id) => Temps.FirstOrDefault(t => t.Id == id);

    /// <summary>
    /// Temperatura da CPU para MOSTRAR: a mesma da tela do PC (escolha + ajuste, servidor 3.31+); PC antigo cai no Tctl.
    /// Alertas e comparações com limite continuam em `Temp("virtual:cpu")`, que é sempre o Tctl puro.
    /// </summary>
    public float? CpuDisplay => CpuShown?.Value ?? Temp("virtual:cpu")?.Value;
}

/// <summary>Próximo desligamento. Kind: pending (aviso de 30 s), timer, schedule (todo dia) ou download (sem hora certa).</summary>
public class ShutdownDto
{
    public string Kind { get; set; } = "";
    /// <summary>Segundos que faltavam quando o PC mandou (conte a partir da chegada, não pelo relógio do PC).</summary>
    public int? SecondsLeft { get; set; }
    public string? At { get; set; }
    public string Text { get; set; } = "";
    /// <summary>shutdown ou restart (só no aviso de 30 s).</summary>
    public string Action { get; set; } = "shutdown";
}

/// <summary>Aviso do PC. Id sempre cresce; AgeSec = há quantos segundos aconteceu.</summary>
public class NoticeDto
{
    public long Id { get; set; }
    public string Kind { get; set; } = "";
    public string Title { get; set; } = "";
    public string Text { get; set; } = "";
    public int AgeSec { get; set; }
}

/// <summary>Clima lá fora (Open-Meteo, buscado pelo PC) e quanto as curvas subiram por causa dele.</summary>
public class ClimaDto
{
    public bool Enabled { get; set; }
    public bool AdjustCurves { get; set; }
    public float Threshold { get; set; } = 28;
    public float MaxBoost { get; set; } = 15;
    public string City { get; set; } = "";
    public float? Temp { get; set; }
    public float? Apparent { get; set; }
    public float? Humidity { get; set; }
    public int? Code { get; set; }
    public string? Description { get; set; }
    public bool? IsDay { get; set; }
    public float? TodayMax { get; set; }
    public float? TodayMin { get; set; }
    public DateTime? When { get; set; }
    /// <summary>Pontos de % somados às curvas agora (0 = normal).</summary>
    public float Boost { get; set; }
    /// <summary>Dia quente: a máxima de hoje passa do limite.</summary>
    public bool Hot { get; set; }
    public string? Error { get; set; }

    /// <summary>Nome curto da cidade ("Santa Luzia").</summary>
    public string CityShort => City.Split('/')[0];
}

/// <summary>Efeito, cor e brilho das luzes RGB do PC, para o desenho do gabinete acender igual (ver RgbLook no PC).</summary>
public class RgbLookDto
{
    /// <summary>Free, Off, Static, Breathing, Temperature ou Wave.</summary>
    public string Effect { get; set; } = "";
    /// <summary>"#RRGGBB"</summary>
    public string Color { get; set; } = "#00B4FF";
    /// <summary>0 a 1.</summary>
    public float Brightness { get; set; } = 1;
    /// <summary>0 a 1.</summary>
    public float Speed { get; set; } = 0.5f;
    /// <summary>Temperatura que o efeito Temperatura está seguindo (°C).</summary>
    public float? Temp { get; set; }
    /// <summary>Piscando em vermelho (aviso de temperatura).</summary>
    public bool Alert { get; set; }
    /// <summary>Apagadas pelo horário da noite.</summary>
    public bool Dark { get; set; }
    /// <summary>Relógio das luzes no PC (s): acerta o passo da respiração e da onda com as de verdade.</summary>
    public double? Clock { get; set; }
}

public class DiscoveredPc
{
    public string Name { get; set; } = "";
    public string Version { get; set; } = "";
    public int Port { get; set; } = 5577;
    public string? Id { get; set; }
    public string? Os { get; set; }
    public string? PcId { get; set; }
    [JsonIgnore] public string Host { get; set; } = "";
}

public static class Json
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
    };
}

public static class FanModes
{
    public const string Auto = "Auto", Manual = "Manual", Curva = "Curva";
    public static readonly string[] All = { Auto, Manual, Curva };
}
