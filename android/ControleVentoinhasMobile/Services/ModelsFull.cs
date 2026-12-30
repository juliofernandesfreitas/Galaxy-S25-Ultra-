using System.Text.Json.Serialization;

namespace ControleVentoinhasMobile.Services;

// Formatos das rotas "tudo do PC" (servidor v3.5, docs/API-celular.md). Campos que o servidor
// não mandar ficam com o padrão; o app esconde o que não vier.

public class HardwareDto
{
    public string? Cpu { get; set; }
    public string? Gpu { get; set; }
    public string? Board { get; set; }
    public string? Ram { get; set; }
}

public class RecordingDto
{
    public string Name { get; set; } = "";
    public int Seconds { get; set; }
}

// ---------- Sensores ----------
public class SensorDto
{
    public string Id { get; set; } = "";
    public string Label { get; set; } = "";
    public string? DefaultLabel { get; set; }
    public string Group { get; set; } = "";
    public float? Value { get; set; }
    public bool InChart { get; set; }
    public float? AlertTemp { get; set; }
    public bool AlertFull { get; set; }
    public bool Hidden { get; set; }
    public bool AlertActive { get; set; }
}

public class SensorsDto { public List<SensorDto> Sensors { get; set; } = new(); }

// ---------- Histórico ----------
public class SeriesDto
{
    public string Key { get; set; } = "";
    public string Label { get; set; } = "";
    public string Unit { get; set; } = "";
    public string Group { get; set; } = "";
    public List<float?> Values { get; set; } = new();
}

public class HistoryDto
{
    public int IntervalMs { get; set; }
    public int StepMs { get; set; } = 1000;
    public DateTime? End { get; set; }
    public List<SeriesDto> Series { get; set; } = new();
    /// <summary>Eventos da linha do tempo no período (PC 3.13+): posição i..j nos valores.</summary>
    public List<HistoryMarkDto>? Events { get; set; }
}

public class HistoryMarkDto
{
    public long Id { get; set; }
    public string Kind { get; set; } = "";
    public int Level { get; set; }
    public string Title { get; set; } = "";
    public int I { get; set; }
    public int J { get; set; }
}

// ---------- Ventoinhas ----------
public class CurvePointDto
{
    public float Temp { get; set; }
    public float Percent { get; set; }
}

public class ExtraCurveDto
{
    public string TempSource { get; set; } = "";
    public List<CurvePointDto> Curve { get; set; } = new();
}

public class FanSettingsDto
{
    public string Mode { get; set; } = "Auto";
    public float ManualPercent { get; set; } = 50;
    public string TempSource { get; set; } = "virtual:cpu";
    public List<CurvePointDto> Curve { get; set; } = new();
    public float MinPercent { get; set; }
    public float MaxPercent { get; set; } = 100;
    public float RampUp { get; set; } = 8;
    public float RampDown { get; set; } = 2;
    public float Hysteresis { get; set; } = 2;
    public float SmoothingSec { get; set; }
    public List<ExtraCurveDto> ExtraCurves { get; set; } = new();
    /// <summary>null desliga; precisa ir no JSON (o PUT do PC é parcial).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public float? ZeroRpmBelow { get; set; }
}

public class SourceDto
{
    public string Id { get; set; } = "";
    public string Label { get; set; } = "";
}

public class FanDetailDto
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public bool Visible { get; set; } = true;
    public bool IsGpu { get; set; }
    public string Profile { get; set; } = "";
    public float? Rpm { get; set; }
    public float? Applied { get; set; }
    public bool Calibrated { get; set; }
    public float? MaxRpm { get; set; }
    public float? HwMinPercent { get; set; }
    public float? StopPercent { get; set; }
    public string? Status { get; set; }
    public FanSettingsDto Settings { get; set; } = new();
    public List<SourceDto> Sources { get; set; } = new();
}

public class PresetDto
{
    public string Name { get; set; } = "";
    public List<CurvePointDto> Curve { get; set; } = new();
}

public class PresetsDto { public List<PresetDto> Presets { get; set; } = new(); }

// ---------- Energia ----------
public class EnergyNowDto
{
    public float? WallW { get; set; }
    public float? CpuW { get; set; }
    public float? GpuW { get; set; }
    public float? RestW { get; set; }
    public float? LossW { get; set; }
    public float? MonitorW { get; set; }
    public string? CpuSource { get; set; }
    public string? GpuSource { get; set; }
    public bool HasGpu { get; set; }
}

public class TariffDto
{
    public float Kwh { get; set; }
    public string? State { get; set; }
    public string? Company { get; set; }
    public float? BaseKwh { get; set; }
    public float? TaxesPercent { get; set; }
    public string? Flag { get; set; }
    public string? FlagName { get; set; }
    public float? FlagKwh { get; set; }
    public bool FlagAuto { get; set; }
    public string? FlagMonth { get; set; }
    public string? FlagNext { get; set; }
    public DateTime? FlagChecked { get; set; }
    public bool FlagBusy { get; set; }
    public string? FlagError { get; set; }
}

public class EnergyPeriodDto
{
    public float Kwh { get; set; }
    public float Cost { get; set; }
    public float? OnHours { get; set; }
    public float? LightHours { get; set; }
    public float? AvgW { get; set; }
    public float? PeakW { get; set; }
}

public class EnergyMonthDto
{
    public string? Start { get; set; }
    public string? End { get; set; }
    public float Kwh { get; set; }
    public float Cost { get; set; }
    public float? ForecastKwh { get; set; }
    public float? ForecastCost { get; set; }
    public bool ForecastRough { get; set; }
    public float Goal { get; set; }
}

public class EnergyLast30Dto
{
    public float Kwh { get; set; }
    public float Cost { get; set; }
    public float TrackedDays { get; set; }
    public float? PerDayKwh { get; set; }
    public float? PerDayCost { get; set; }
    public float? OnHoursPerDay { get; set; }
    public float? LightHoursPerDay { get; set; }
    public float? LightShare { get; set; }
    public float? PeakW { get; set; }
}

public class EnergyDayDto
{
    public string Date { get; set; } = "";
    public float Kwh { get; set; }
    public float Cost { get; set; }
    public float? LightKwh { get; set; }
    public float OnHours { get; set; }
    public float? PeakW { get; set; }
}

public class EnergyGameDto
{
    public string Name { get; set; } = "";
    public int Sessions { get; set; }
    public float Hours { get; set; }
    public float Kwh { get; set; }
    public float Cost { get; set; }
    public float? AvgW { get; set; }
}

public class TipDto
{
    public int Level { get; set; }
    public string Title { get; set; } = "";
    public string Detail { get; set; } = "";
}

public class EnergyPrefsDto
{
    public string? State { get; set; }
    public float? TariffKwh { get; set; }
    public bool FlagAuto { get; set; } = true;
    public string? Flag { get; set; }
    public int BillingDay { get; set; } = 1;
    public float MonthlyGoal { get; set; }
    public float RestWatts { get; set; }
    public float PsuEfficiency { get; set; } = 85;
    public float MonitorWatts { get; set; }
    public float? CpuMaxWatts { get; set; }
    public float? GpuMaxWatts { get; set; }
}

public class EnergyDto
{
    public EnergyNowDto Now { get; set; } = new();
    public TariffDto Tariff { get; set; } = new();
    public EnergyPeriodDto Today { get; set; } = new();
    public EnergyMonthDto Month { get; set; } = new();
    public EnergyLast30Dto Last30 { get; set; } = new();
    public List<EnergyDayDto> Days { get; set; } = new();
    public List<EnergyGameDto> Games { get; set; } = new();
    public List<TipDto> Tips { get; set; } = new();
    public string? AiTips { get; set; }
    public DateTime? AiTipsAt { get; set; }
    public bool AiBusy { get; set; }
    public string? AiError { get; set; }
    public EnergyPrefsDto Prefs { get; set; } = new();
    /// <summary>Quanto cada sistema do PC gastou (Windows e Linux em dual boot). O total já soma os dois.</summary>
    public List<EnergySystemDto> Systems { get; set; } = new();

    /// <summary>"Windows 12,3 kWh + Linux 4,1 kWh" quando os dois sistemas já foram somados; null se só tem um.</summary>
    public string? SplitText(System.Globalization.CultureInfo c) => Systems.Count > 1
        ? string.Join(" + ", Systems.OrderBy(x => x.Os).Select(x => $"{x.Os} {x.MonthKwh.ToString("0.0", c)} kWh"))
        : null;
}

public class EnergySystemDto
{
    public string Os { get; set; } = "";
    public bool Self { get; set; }
    public float MonthKwh { get; set; }
    public float MonthCost { get; set; }
    public float TodayKwh { get; set; }
    public float TodayCost { get; set; }
    public float Last30Kwh { get; set; }
    public float Last30Cost { get; set; }
    public float OnHours30 { get; set; }
    /// <summary>Quando chegou a última cópia do outro sistema (null para o sistema conectado).</summary>
    public DateTime? Updated { get; set; }
}

public class StateDto
{
    public string Uf { get; set; } = "";
    public string Name { get; set; } = "";
    public string? Company { get; set; }
}

public class FlagDto
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public float Kwh { get; set; }
}

public class EnergyStatesDto
{
    public List<StateDto> States { get; set; } = new();
    public List<FlagDto> Flags { get; set; } = new();
}

// ---------- Sessões ----------
public class StatDto
{
    public string Label { get; set; } = "";
    public float? Avg { get; set; }
    public float? Max { get; set; }
    public string Unit { get; set; } = "";
}

public class SessionDto
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string? Exe { get; set; }
    public DateTime Start { get; set; }
    public int Seconds { get; set; }
    public string Duration { get; set; } = "";
    public string? Profile { get; set; }
    public int Level { get; set; }
    public int Problems { get; set; }
    public float? EnergyWh { get; set; }
    public float? AvgW { get; set; }
    public float? PeakW { get; set; }
    public float? Cost { get; set; }
    public List<StatDto> Stats { get; set; } = new();
    public List<TipDto> Findings { get; set; } = new();
    public string? AiText { get; set; }
    public bool AiBusy { get; set; }
    public string? AiError { get; set; }
    public bool HasPdf { get; set; }
}

public class SessionsDto
{
    public RecordingDto? Recording { get; set; }
    public bool AutoRecord { get; set; }
    public List<SessionDto> Sessions { get; set; } = new();
}

// ---------- Overclock ----------
public class OcValuesDto
{
    public float CoreMhz { get; set; }
    public float MemMhz { get; set; }
    public float PowerPercent { get; set; } = 100;
    public bool Stock { get; set; }
}

public class OcProfileDto
{
    public string Key { get; set; } = "";
    public string Name { get; set; } = "";
    public string Status { get; set; } = "";
    public bool Suspect { get; set; }
    public OcValuesDto? Stable { get; set; }
    public DateTime? Updated { get; set; }
}

public class OcLimitsDto
{
    public float? CoreMin { get; set; }
    public float? CoreMax { get; set; }
    public float? MemMin { get; set; }
    public float? MemMax { get; set; }
    public float? PowerMin { get; set; }
    public float? PowerMax { get; set; }
}

public class OcLiveDto
{
    public float? TempC { get; set; }
    public float? CoreMhz { get; set; }
    public float? MemMhz { get; set; }
    public float? PowerW { get; set; }
    public float? UtilPct { get; set; }
}

public class GpuOcDto
{
    public bool Available { get; set; }
    public string? Why { get; set; }
    public string? Gpu { get; set; }
    public OcValuesDto Current { get; set; } = new();
    public string? Phase { get; set; }
    public string? ActiveKey { get; set; }
    public bool TestRunning { get; set; }
    public string? TestText { get; set; }
    public int? TestStep { get; set; }
    public int? TestSteps { get; set; }
    public OcLimitsDto? Limits { get; set; }
    public OcLiveDto? Live { get; set; }
    public List<OcProfileDto> Profiles { get; set; } = new();
}

// ---------- Configurações ----------
public class PcSettingsDto
{
    public int IntervalMs { get; set; } = 1000;
    public float SafetyTemp { get; set; } = 85;
    public float SafetyHysteresis { get; set; } = 5;
    public int ChartMinutes { get; set; } = 5;
    public bool ShowHidden { get; set; }
    public bool? NotifyHighTemp { get; set; }
    public bool? NotifyFanStop { get; set; }
    public string? Theme { get; set; }
    public bool? Autostart { get; set; }
    public string? AiProvider { get; set; }
    public string? AiName { get; set; }
    public bool? AiConfigured { get; set; }
    public bool? RestartNeeded { get; set; }
    /// <summary>Temperatura da CPU na tela: tctl, ccd ou socket (PC 3.31).</summary>
    public string? CpuShown { get; set; }
    public float? CpuOffset { get; set; }
    /// <summary>Nomes por extenso das opções, na mesma ordem de <see cref="CpuOptions"/> (PC 3.31).</summary>
    public List<string>? CpuShownNames { get; set; }
    /// <summary>Leitura de agora de cada opção; Value é null se o sensor não existe.</summary>
    public List<CpuOptionDto>? CpuOptions { get; set; }
}

public class CpuOptionDto
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public float? Value { get; set; }
}

// ---------- Assistente de IA ----------
public class AiFanSuggestionDto
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Summary { get; set; } = "";
    public string? Reason { get; set; }
}

public class AiSuggestionDto
{
    public string Name { get; set; } = "";
    public string? Explanation { get; set; }
    public bool Applied { get; set; }
    public List<AiFanSuggestionDto> Fans { get; set; } = new();
}

public class AiStateDto
{
    public bool? Configured { get; set; }
    public string? AiName { get; set; }
    public string? Missing { get; set; }
    public string? Kind { get; set; }
    public string? Request { get; set; }
    public bool Busy { get; set; }
    public string? Text { get; set; }
    public DateTime? At { get; set; }
    public AiSuggestionDto? Suggestion { get; set; }
    public string? Error { get; set; }
}

// ---------- Atualização do app pelo PC ----------
public class AppUpdateDto
{
    public int? VersionCode { get; set; }
    public string? VersionName { get; set; }
    public long Size { get; set; }
    public string? Sha256 { get; set; }

    // Preenchidos pelo app quando a versão vem dos Releases do GitHub
    [JsonIgnore] public bool FromCloud { get; set; }
    [JsonIgnore] public string? Url { get; set; }
    [JsonIgnore] public string? Notes { get; set; }
}

// ---------- Servidor 3.5.1: perfis e ligar/desligar (menu do celular) ----------

public class ProfileItemDto
{
    public string Name { get; set; } = "";
    public string? Summary { get; set; }
    public bool Builtin { get; set; }
    public bool CanRename { get; set; }
    public bool CanDelete { get; set; }
}

public class ProfileNightDto
{
    public string Profile { get; set; } = "";
    public string From { get; set; } = "23:00";
    public string To { get; set; } = "07:00";
}

public class ProfilesAutoDto
{
    public bool Enabled { get; set; }
    public string? Game { get; set; }
    public ProfileNightDto? Night { get; set; }
    public string? Applied { get; set; }
    /// <summary>"game" ou "night" quando a troca automática está valendo agora.</summary>
    public string? Reason { get; set; }
}

public class ProfilesDto
{
    public string Active { get; set; } = "";
    public List<ProfileItemDto> Profiles { get; set; } = new();
    public ProfilesAutoDto? Auto { get; set; }
}

public class PowerPendingDto
{
    public string Action { get; set; } = "";
    public DateTime? At { get; set; }
    public int? SecondsLeft { get; set; }
    public string? Reason { get; set; }
    /// <summary>Reinício para o outro sistema: "linux" ou "windows" (servidor 3.26+); null num reinício normal.</summary>
    public string? Target { get; set; }
    public string? TargetLabel { get; set; }
}

/// <summary>Reiniciar no outro sistema (servidor 3.26+): GET /api/bootswitch.</summary>
public class BootSwitchDto
{
    public string? Os { get; set; }
    public string? Target { get; set; }
    public string? TargetLabel { get; set; }
    public bool Available { get; set; }
    public string? Reason { get; set; }
    public string? Bitlocker { get; set; }
    /// <summary>Entrada do firmware usada como o outro sistema (null = não achou). Auto = achada sozinha.</summary>
    public BootEntryDto? Entry { get; set; }
    /// <summary>Todas as entradas do firmware, para escolher na mão quando há mais de uma candidata.</summary>
    public List<BootEntryDto> Entries { get; set; } = new();
}

public class BootEntryDto
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public bool Auto { get; set; }
}

public class PowerScheduleDto
{
    public string? ShutdownAt { get; set; }
    public bool SkipIfGame { get; set; }
    public bool AfterIdleNetwork { get; set; }
    /// <summary>Sem o aviso de 30 s nos comandos Desligar, Reiniciar e Reiniciar no outro sistema (servidor 3.27+).</summary>
    public bool SkipTimer { get; set; }
    /// <summary>Timer "desligar daqui a N min" (servidor 3.21+).</summary>
    public int? TimerMinutes { get; set; }
    public int? TimerSecondsLeft { get; set; }
}

public class PowerNetworkDto
{
    public float? DownKBps { get; set; }
    public int? IdleSec { get; set; }
}

public class PowerDto
{
    public long? UptimeSec { get; set; }
    public string? Os { get; set; }
    public string? Name { get; set; }
    public string? Mac { get; set; }
    public string? Broadcast { get; set; }
    public bool? Wired { get; set; }
    public string? Adapter { get; set; }
    public bool GameRunning { get; set; }
    public PowerPendingDto? Pending { get; set; }
    public PowerScheduleDto? Schedule { get; set; }
    public PowerNetworkDto? Network { get; set; }
    /// <summary>O próximo desligamento, igual ao do status (servidor 3.21+).</summary>
    public ShutdownDto? Next { get; set; }
}

// ---------- Processos (PC 3.15.0) ----------

public class ProcessesDto
{
    public string? Os { get; set; }
    public int Cores { get; set; }
    public int? RamTotalMb { get; set; }
    public float? RamPercent { get; set; }
    public float Cpu { get; set; }
    public long RamUsedMb { get; set; }
    public int Count { get; set; }
    public List<ProcessGroupDto> Groups { get; set; } = new();
}

public class ProcessGroupDto
{
    public string Key { get; set; } = "";
    public string Name { get; set; } = "";
    public string Exe { get; set; } = "";
    public string? Title { get; set; }
    /// <summary>app (programa aberto), background (segundo plano) ou system (não dá para fechar).</summary>
    public string Kind { get; set; } = "background";
    public int Count { get; set; }
    public float Cpu { get; set; }
    public float RamMb { get; set; }
    public float DiskKBps { get; set; }
    public string? Path { get; set; }
    public bool CanClose { get; set; }
    public string? Protect { get; set; }
}

public class ProcessCloseDto
{
    public string Key { get; set; } = "";
    public string Name { get; set; } = "";
    public bool Force { get; set; }
    public int Asked { get; set; }
    public int Remaining { get; set; }
    public bool Closed { get; set; }
    public string Message { get; set; } = "";
}

// ---------- Luzes RGB da placa-mãe (servidor 3.12+, /api/rgb) ----------

public class RgbZoneDto
{
    public int Index { get; set; }
    public string Name { get; set; } = "";
    public int Leds { get; set; }
    public int Min { get; set; }
    public int Max { get; set; }
    public bool Resizable => Max > Min;
}

public class RgbDeviceDto
{
    /// <summary>Chave do aparelho no OpenRGB (nome|local).</summary>
    public string Key { get; set; } = "";
    public string Name { get; set; } = "";
    public string Type { get; set; } = "";
    public bool Included { get; set; }
    public int Leds { get; set; }
    /// <summary>Modo em que o aparelho está agora (Direct, Static…).</summary>
    public string Mode { get; set; } = "";
    public List<RgbZoneDto> Zones { get; set; } = new();
}

public class RgbEffectDto
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Hint { get; set; } = "";
}

public class RgbPresetDto
{
    public string Name { get; set; } = "";
    public string Color { get; set; } = "";
}

public class RgbTempSourceDto
{
    public string Id { get; set; } = "";
    public string Label { get; set; } = "";
}

public class RgbStateDto
{
    public bool Enabled { get; set; }
    public string Effect { get; set; } = "Static";
    public string Color { get; set; } = "#00B4FF";
    /// <summary>0 a 100 %.</summary>
    public int Brightness { get; set; } = 100;
    /// <summary>0 a 100 %.</summary>
    public int Speed { get; set; } = 50;
    public string TempSource { get; set; } = "";
    public bool AlertFlash { get; set; }
    public bool NightOff { get; set; }
    public string NightFrom { get; set; } = "23:00";
    public string NightTo { get; set; } = "07:00";
    public bool CaseMirror { get; set; } = true;
    public bool StartOpenRgb { get; set; } = true;
    public string Host { get; set; } = "127.0.0.1";
    public int Port { get; set; } = 6742;
    public string? OpenRgbPath { get; set; }
    /// <summary>off, starting, missing, noServer, searching, connected ou error.</summary>
    public string State { get; set; } = "off";
    public string Message { get; set; } = "";
    public bool Controlling { get; set; }
    public int Protocol { get; set; }
    public float? Temp { get; set; }
    public bool AlertNow { get; set; }
    public bool NightNow { get; set; }
    /// <summary>Cor do primeiro LED agora ("#RRGGBB").</summary>
    public string? Live { get; set; }
    public bool ArmouryRunning { get; set; }
    /// <summary>O PC é Windows (a Armoury Crate só existe lá).</summary>
    public bool Windows { get; set; }
    public List<RgbDeviceDto> Devices { get; set; } = new();
    public List<RgbEffectDto> Effects { get; set; } = new();
    public List<RgbPresetDto> Presets { get; set; } = new();
    public List<RgbTempSourceDto> TempSources { get; set; } = new();
    public bool Connected => State == "connected";
}

// ---------- Fora de casa pelo Tailscale (programa 3.17+, GET/POST /api/remote) ----------

public class RemoteAccessDto
{
    /// <summary>O PC aceita o celular fora de casa ("Também fora de casa" ligado).</summary>
    public bool Away { get; set; }
    /// <summary>Por onde este pedido chegou: "lan", "tailscale" ou "local".</summary>
    public string? Via { get; set; }
    public int Port { get; set; }
    public TailscaleDto? Tailscale { get; set; }
}

public class TailscaleDto
{
    public bool Installed { get; set; }
    /// <summary>Ligado e com conta no PC (a placa do Tailscale tem endereço).</summary>
    public bool Running { get; set; }
    public string? Ip { get; set; }
    public string? Ipv6 { get; set; }
}


/// <summary>Avisos do PC: quais estão ligados e os últimos (servidor 3.21+).</summary>
public class NoticesDto
{
    public bool Download { get; set; }
    public bool Render { get; set; }
    public bool GameUpdate { get; set; }
    public List<string> ExtraRenderApps { get; set; } = new();
    public List<string> DownloadDirs { get; set; } = new();
    public int SteamLibraries { get; set; }
    public List<NoticeDto> Recent { get; set; } = new();
}

public class ScreenInfoDto
{
    public int Index { get; set; }
    public string Name { get; set; } = "";
    public int Width { get; set; }
    public int Height { get; set; }
    public bool Primary { get; set; }
}

public class ScreensDto
{
    public bool Supported { get; set; }
    public string? Problem { get; set; }
    public List<ScreenInfoDto> Screens { get; set; } = new();
}

public class RestoreResultDto
{
    public bool Restarting { get; set; }
    public int Profiles { get; set; }
    public string? Message { get; set; }
}

/// <summary>GET /api/tailscale (servidor 3.27+): diagnóstico do Tailscale no PC, no Windows e no Debian.</summary>
public class TailscaleDiagDto
{
    public bool Installed { get; set; }
    public bool DaemonRunning { get; set; }
    public bool Authenticated { get; set; }
    public string? State { get; set; }
    public string? Ip { get; set; }
    public string? HostName { get; set; }
    public bool Ok { get; set; }
    /// <summary>0 tudo certo, 1 atenção, 2 problema.</summary>
    public int Level { get; set; }
    public string? Summary { get; set; }
    public string? AuthUrl { get; set; }
    public bool Reachable { get; set; }
    public string? Os { get; set; }
}

/// <summary>Acesso de visita (servidor 3.27+): POST /api/guests devolve o token e o link do QR; GET lista sem o token.</summary>
public class GuestDto
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public DateTime? CreatedAt { get; set; }
    public DateTime? ExpiresAt { get; set; }
    public int? SecondsLeft { get; set; }
    public DateTime? LastSeen { get; set; }
    public string? LastIp { get; set; }
    public bool Online { get; set; }
    // Só na criação (POST /api/guests)
    public string? Token { get; set; }
    public int? Hours { get; set; }
    public string? Link { get; set; }
}

public class GuestListDto
{
    public List<GuestDto> Guests { get; set; } = new();
}

// ---------- Monitor por DDC/CI (PC 3.30) ----------
public class MonitorValueDto
{
    public int Value { get; set; }
    public int Raw { get; set; }
    public int Max { get; set; }
}

public class MonitorOptionDto
{
    public int Value { get; set; }
    public string Name { get; set; } = "";
}

public class MonitorInputDto
{
    public int Value { get; set; }
    public string Name { get; set; } = "";
    public bool OptionsKnown { get; set; }
    public List<MonitorOptionDto> Options { get; set; } = new();
}

public class MonitorPowerDto
{
    public string State { get; set; } = "";
    public int Raw { get; set; }
}

public class MonitorDto
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string? Manufacturer { get; set; }
    public string? Model { get; set; }
    public string? Connector { get; set; }
    public bool Primary { get; set; }
    public bool Ok { get; set; } = true;
    public string? Error { get; set; }
    public bool Settling { get; set; }
    public MonitorValueDto? Brightness { get; set; }
    public MonitorValueDto? Contrast { get; set; }
    public MonitorValueDto? Volume { get; set; }
    public MonitorInputDto? Input { get; set; }
    public MonitorPowerDto? Power { get; set; }
    /// <summary>Modo de imagem (VCP 0xDC, PC 3.32+). null = o monitor não responde a esse recurso.</summary>
    public MonitorModeDto? Mode { get; set; }
    /// <summary>Ajustes do fabricante (códigos E0 a FF, PC 3.32+): a Central não sabe o que cada código faz.</summary>
    public List<MonitorExtraDto>? Extras { get; set; }
}

public class MonitorModeDto
{
    public int Value { get; set; }
    public string Name { get; set; } = "";
    public bool OptionsKnown { get; set; }
    public List<MonitorOptionDto> Options { get; set; } = new();
}

public class MonitorExtraDto
{
    /// <summary>Código em hex, ex.: "E2".</summary>
    public string Code { get; set; } = "";
    /// <summary>Nome que a pessoa deu (null = mostra o código).</summary>
    public string? Label { get; set; }
    public int Value { get; set; }
    public int Max { get; set; }
    public List<int> Options { get; set; } = new();
}

public class MonitorsDto
{
    public bool Scanning { get; set; }
    public bool Supported { get; set; }
    public string? Backend { get; set; }
    public string? Reason { get; set; }
    public bool ScreenOffSupported { get; set; }
    public List<string> Invalid { get; set; } = new();
    public List<MonitorDto> Monitors { get; set; } = new();
}
