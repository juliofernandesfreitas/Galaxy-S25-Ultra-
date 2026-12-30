using System.Text.Json;
using System.Text.Json.Serialization;

namespace ControleVentoinhas;

public enum FanMode { Auto, Manual, Curva }
public enum ThemeMode { Sistema, Claro, Escuro }
public enum TrayIconMode { Ventoinha, TemperaturaCpu, TemperaturaGpu, MaiorTemperatura }

public class CurvePoint
{
    public float Temp { get; set; }
    public float Percent { get; set; }
    public CurvePoint() { }
    public CurvePoint(float temp, float percent) { Temp = temp; Percent = percent; }
}

/// <summary>Fontes de temperatura "virtuais" (além dos sensores reais).</summary>
public static class TempIds
{
    public const string Cpu = "virtual:cpu";
    public const string Gpu = "virtual:gpu";
    public const string Max = "virtual:max";
    public const string Media = "virtual:media";
}

public static class CurvePresets
{
    public static readonly (string Name, (float T, float P)[] Pts)[] All =
    {
        ("Silenciosa",  new[] { (40f, 25f), (55f, 30f), (65f, 45f), (75f, 70f), (85f, 100f) }),
        ("Equilibrada", new[] { (35f, 30f), (50f, 40f), (65f, 60f), (75f, 80f), (85f, 100f) }),
        ("Desempenho",  new[] { (30f, 45f), (45f, 55f), (60f, 75f), (70f, 90f), (80f, 100f) }),
        ("Linear",      new[] { (30f, 30f), (85f, 100f) }),
        ("Sempre 100%", new[] { (30f, 100f), (85f, 100f) }),
    };

    public static List<CurvePoint> Get(string name) =>
        (All.FirstOrDefault(p => p.Name == name).Pts ?? All[1].Pts).Select(p => new CurvePoint(p.T, p.P)).ToList();
}

public class FanSettings
{
    public FanMode Mode { get; set; } = FanMode.Auto;
    public float ManualPercent { get; set; } = 50;
    public string TempSource { get; set; } = TempIds.Cpu;
    public List<CurvePoint> Curve { get; set; } = CurvePresets.Get("Equilibrada");
    /// <summary>Velocidade mínima/máxima permitida (%) nos modos Manual e Curva.</summary>
    public float MinPercent { get; set; } = 0;
    public float MaxPercent { get; set; } = 100;
    /// <summary>Quanto a velocidade pode subir/descer por segundo (%).</summary>
    public float RampUp { get; set; } = 8;
    public float RampDown { get; set; } = 2;
    /// <summary>A temperatura precisa cair isto (°C) antes de a ventoinha desacelerar.</summary>
    public float Hysteresis { get; set; } = 2;
    /// <summary>Média da temperatura nos últimos X segundos (0 = sem suavização). Tira os picos rápidos do Ryzen.</summary>
    public float SmoothingSec { get; set; }
    /// <summary>Outras temperaturas que esta ventoinha também segue, cada uma com sua curva. Vale a maior velocidade.</summary>
    public List<SourceCurve> ExtraCurves { get; set; } = new();
    /// <summary>Modo 0 RPM: para a ventoinha quando todas as temperaturas seguidas estão abaixo disto (°C). null = desligado.</summary>
    public float? ZeroRpmBelow { get; set; }

    public FanSettings Clone()
    {
        var c = (FanSettings)MemberwiseClone();
        c.Curve = CopyCurve(Curve);
        c.ExtraCurves = (ExtraCurves ?? new()).Select(e => new SourceCurve { TempSource = e.TempSource, Curve = CopyCurve(e.Curve) }).ToList();
        return c;
    }

    public static List<CurvePoint> CopyCurve(List<CurvePoint>? c) =>
        (c ?? new()).Select(p => new CurvePoint(p.Temp, p.Percent)).ToList();

    /// <summary>Todas as curvas: a principal primeiro, depois as extras.</summary>
    public IEnumerable<SourceCurve> AllCurves()
    {
        yield return new SourceCurve { TempSource = TempSource, Curve = Curve };
        foreach (var e in ExtraCurves ?? new()) yield return e;
    }
}

/// <summary>Uma temperatura extra que a ventoinha segue, com a curva dela.</summary>
public class SourceCurve
{
    public string TempSource { get; set; } = TempIds.Gpu;
    public List<CurvePoint> Curve { get; set; } = CurvePresets.Get("Equilibrada");
}

/// <summary>Resultado da calibração automática de uma ventoinha.</summary>
public class FanCalibration
{
    public DateTime When { get; set; }
    public float MaxRpm { get; set; }
    /// <summary>Abaixo deste % a ventoinha para de girar (descendo).</summary>
    public float StopPercent { get; set; }
    /// <summary>A partir deste % a ventoinha volta a girar sozinha (subindo, partindo de parada).</summary>
    public float StartPercent { get; set; }
    /// <summary>Rotação medida em cada % (para mostrar na tela e para o assistente de IA).</summary>
    public List<CalPoint> Points { get; set; } = new();
}

public class CalPoint
{
    public float Percent { get; set; }
    public float Rpm { get; set; }
}

/// <summary>Preferências de um sensor de temperatura: nome, gráfico e aviso.</summary>
public class SensorPrefs
{
    /// <summary>Nome escolhido pelo usuário (null = nome automático).</summary>
    public string? Name { get; set; }
    /// <summary>null = padrão (3 primeiros sensores da placa-mãe).</summary>
    public bool? InChart { get; set; }
    /// <summary>Avisar quando passar deste valor (°C). null = sem aviso.</summary>
    public float? AlertTemp { get; set; }
    /// <summary>Além de avisar, colocar todas as ventoinhas em 100%.</summary>
    public bool AlertFullSpeed { get; set; }
    /// <summary>Esconder das listas, do gráfico e das análises (entrada sem nada ligado, valor sem sentido).</summary>
    public bool Hidden { get; set; }
}

public class FanInfo
{
    public string Name { get; set; } = "";
    public bool Visible { get; set; } = true;
    public FanCalibration? Calibration { get; set; }
}

public class Profile
{
    public string Name { get; set; } = "";
    public Dictionary<string, FanSettings> Fans { get; set; } = new();

    public Profile Clone(string name) => new()
    {
        Name = name,
        Fans = Fans.ToDictionary(kv => kv.Key, kv => kv.Value.Clone())
    };
}

/// <summary>Troca automática de perfil (configurada pelo celular): quando um jogo abre e à noite.</summary>
public class AutoProfilePrefs
{
    public bool Enabled { get; set; }
    /// <summary>Perfil para quando um jogo abre (null = não troca). Volta ao anterior quando o jogo fecha.</summary>
    public string? Game { get; set; }
    /// <summary>Perfil da noite (null = não troca).</summary>
    public NightProfile? Night { get; set; }
    /// <summary>Perfil que a troca automática colocou agora (null = nenhum). Guardado para sobreviver ao reinício.</summary>
    public string? Applied { get; set; }
    /// <summary>Perfil para onde voltar quando a troca automática terminar.</summary>
    public string? ReturnTo { get; set; }
    /// <summary>Perfil de cada jogo (3.25). Vence o perfil geral de jogo ("Game").</summary>
    public List<GameProfile> Games { get; set; } = new();
    /// <summary>Últimos jogos que o PC viu abrir (para escolher na lista sem digitar). Profile fica vazio.</summary>
    public List<GameProfile> Seen { get; set; } = new();

    public const int MaxGames = 40, MaxSeen = 20;

    /// <summary>O perfil escolhido para este jogo (null = usa o perfil geral de jogo).</summary>
    public GameProfile? For(string? exe) =>
        string.IsNullOrEmpty(exe) ? null : Games.FirstOrDefault(g => g.Exe.Equals(exe, StringComparison.OrdinalIgnoreCase));

    /// <summary>Guarda o jogo na lista dos vistos (o mais recente em cima). Devolve true se mudou algo.</summary>
    public bool Remember(string exe, string name)
    {
        if (string.IsNullOrWhiteSpace(exe) || exe == "manual") return false;
        int i = Seen.FindIndex(g => g.Exe.Equals(exe, StringComparison.OrdinalIgnoreCase));
        if (i == 0 && Seen[0].Name == name) return false;
        if (i >= 0) Seen.RemoveAt(i);
        Seen.Insert(0, new GameProfile { Exe = exe, Name = name });
        if (Seen.Count > MaxSeen) Seen.RemoveRange(MaxSeen, Seen.Count - MaxSeen);
        return true;
    }

    /// <summary>Um perfil mudou de nome: os jogos que usavam ele seguem junto.</summary>
    public void ProfileRenamed(string old, string now)
    {
        if (Game == old) Game = now;
        if (Night != null && Night.Profile == old) Night.Profile = now;
        if (Applied == old) Applied = now;
        if (ReturnTo == old) ReturnTo = now;
        foreach (var g in Games) if (g.Profile == old) g.Profile = now;
    }

    /// <summary>Um perfil foi apagado: tira ele de todas as trocas automáticas.</summary>
    public void ProfileRemoved(string name)
    {
        if (Game == name) Game = null;
        if (Night != null && Night.Profile == name) Night = null;
        if (Applied == name) Applied = null;
        if (ReturnTo == name) ReturnTo = null;
        Games.RemoveAll(g => g.Profile == name);
    }
}

/// <summary>Um jogo e o perfil dele. Exe é o nome do processo sem ".exe" (igual à gravação das sessões).</summary>
public class GameProfile
{
    public string Exe { get; set; } = "";
    public string Name { get; set; } = "";
    public string Profile { get; set; } = "";
}

public class NightProfile
{
    public string Profile { get; set; } = "";
    /// <summary>"HH:mm"</summary>
    public string From { get; set; } = "23:00";
    public string To { get; set; } = "07:00";
}

/// <summary>Desligar sozinho num horário (configurado pelo celular).</summary>
public class PowerPrefs
{
    /// <summary>"HH:mm", todo dia (null = desligado).</summary>
    public string? ShutdownAt { get; set; }
    /// <summary>Não desliga sozinho (horário ou fim do download) com um jogo aberto.</summary>
    public bool SkipIfGame { get; set; } = true;
    /// <summary>
    /// "Executar ações de energia sem o aviso de 30 s" (3.27): Desligar, Reiniciar e Reiniciar no outro sistema pedidos por
    /// celular, relógio ou janela rodam logo após a confirmação do aparelho. Horário agendado, timer e fim do download
    /// continuam com o aviso. Desligado por padrão.
    /// </summary>
    public bool SkipTimer { get; set; }

    public static bool TryTime(string? s, out TimeSpan t) =>
        TimeSpan.TryParseExact(s?.Trim(), new[] { @"hh\:mm", @"h\:mm" }, System.Globalization.CultureInfo.InvariantCulture, out t) && t < TimeSpan.FromDays(1);
}

/// <summary>Formato da versão 1.0 (usado só para migrar).</summary>
public class LegacyFan
{
    public string ControlId { get; set; } = "";
    public string Name { get; set; } = "";
    public bool Visible { get; set; } = true;
    public FanMode Mode { get; set; }
    public float ManualPercent { get; set; } = 50;
    public List<CurvePoint>? Curve { get; set; }
}

/// <summary>Celular pareado com o servidor local (guardamos só o hash do token).</summary>
public class RemoteDevice
{
    public string Name { get; set; } = "";
    public string TokenHash { get; set; } = "";
    public DateTime PairedAt { get; set; }
    /// <summary>Identificador curto (vai na lista de aparelhos e em DELETE /api/devices/{id}). Nunca o token.</summary>
    public string Id { get; set; } = "";
    /// <summary>Último pedido deste aparelho (null = nunca usou depois da 3.25.0).</summary>
    public DateTime? LastSeen { get; set; }
    public string? LastIp { get; set; }
    /// <summary>Último acesso veio pelo Tailscale (fora de casa).</summary>
    public bool LastAway { get; set; }
    /// <summary>Acesso de visita (3.27): token temporário só para ver e trocar o perfil. Não é um celular pareado.</summary>
    public bool Guest { get; set; }
    /// <summary>Quando a visita acaba (só para Guest). Depois disso o token deixa de valer.</summary>
    public DateTime? ExpiresAt { get; set; }
}

public class AppConfig
{
    public const string BiosProfile = "BIOS (automático)";
    /// <summary>Mínimo do modo Manual: abaixo disso muitas ventoinhas param (para parar de propósito existe o 0 RPM da curva).</summary>
    public const float MinManualPercent = 20;

    public ThemeMode Theme { get; set; } = ThemeMode.Sistema;
    public int IntervalMs { get; set; } = 1000;
    public float SafetyTemp { get; set; } = 85;
    public float SafetyHysteresis { get; set; } = 5;
    /// <summary>Temperatura da CPU mostrada na tela (<see cref="CpuChoice"/>). A segurança e as curvas usam sempre o Tctl.</summary>
    public string CpuShown { get; set; } = CpuChoice.Tctl;
    /// <summary>Soma (ou tira) alguns graus da temperatura mostrada, para ficar igual a outro programa (ex.: o "CPU" do Armoury Crate). Só a tela; segurança e curvas não mudam.</summary>
    public float CpuOffset { get; set; }
    public TrayIconMode TrayIcon { get; set; } = TrayIconMode.TemperaturaCpu;
    public bool NotifyHighTemp { get; set; } = true;
    public bool NotifyFanStop { get; set; } = true;
    public string ActiveProfile { get; set; } = BiosProfile;
    public List<Profile> Profiles { get; set; } = new();
    public Dictionary<string, FanInfo> FanInfo { get; set; } = new();
    public bool ShowHidden { get; set; }
    /// <summary>Ventoinhas do gabinete (posição, entrada/saída, CFM) para o desenho do fluxo de ar. null = o gabinete do Júlio.</summary>
    public CaseSetup? Case { get; set; }
    /// <summary>Variação do desenho do gabinete: 0 fluxo de ar, 1 mapa térmico, 2 pressão, 3 CFM.</summary>
    public int ChassisView { get; set; }
    /// <summary>Camadas ligadas no gabinete 3D (1 fluxo, 2 térmico, 4 pressão, 8 CFM).</summary>
    public int CaseLayers { get; set; } = 1;
    /// <summary>Como o ar aparece no gabinete 3D: 0 fumaça, 1 feixes de luz, 2 fios de corrente, 3 quente e frio.</summary>
    public int CaseAirStyle { get; set; }
    /// <summary>Nomes das peças no gabinete 3D.</summary>
    public bool CaseShowNames { get; set; } = true;
    /// <summary>Velocidade (RPM) das ventoinhas no gabinete 3D.</summary>
    public bool CaseShowFanSpeeds { get; set; } = true;
    public int ChartMinutes { get; set; } = 5;
    /// <summary>Nome, gráfico e aviso de cada sensor de temperatura (id do sensor → preferências).</summary>
    public Dictionary<string, SensorPrefs> Sensors { get; set; } = new();
    /// <summary>Chave da API da Anthropic para o assistente de IA, protegida com a conta do Windows (DPAPI).</summary>
    public string? AiKeyProtected { get; set; }
    public bool SensorHidden(string id) => Sensors.TryGetValue(id, out var p) && p.Hidden;
    /// <summary>Qual IA o assistente usa.</summary>
    public AiProvider AiProvider { get; set; } = AiProvider.Gemini;
    public string? GeminiKeyProtected { get; set; }
    public string GeminiModel { get; set; } = AiClient.DefaultGeminiModel;
    public string OllamaUrl { get; set; } = AiClient.DefaultLocalUrl;
    public string OllamaModel { get; set; } = AiClient.DefaultLocalModel;
    /// <summary>Gravação automática de datalog quando um jogo/programa abre.</summary>
    public DatalogPrefs Datalog { get; set; } = new();
    /// <summary>Overclock da placa de vídeo guiado por IA.</summary>
    public GpuOcPrefs GpuOc { get; set; } = new();
    /// <summary>Linha do tempo de eventos (quedas de FPS, picos de temperatura, travamentos...).</summary>
    public TimelinePrefs Timeline { get; set; } = new();
    /// <summary>Medidor de consumo de energia (tarifa, estimativa do resto do PC, meta do mês).</summary>
    public EnergyPrefs Energy { get; set; } = new();
    /// <summary>Saúde dos discos: o último nível já avisado de cada um (1 = atenção, 2 = crítica), para avisar uma vez só.</summary>
    public Dictionary<string, int> DiskWarned { get; set; } = new();
    /// <summary>Nomes que a pessoa deu aos modos e ajustes do monitor (3.32): "idDoMonitor:E2" (recurso) e "idDoMonitor:DC:03" (valor). O monitor não diz o que os códigos do fabricante significam.</summary>
    public Dictionary<string, string> MonitorLabels { get; set; } = new();
    /// <summary>Instalação e atualização automática.</summary>
    public UpdatePrefs Update { get; set; } = new();
    /// <summary>Troca automática de perfil (jogo aberto, noite).</summary>
    public AutoProfilePrefs AutoProfile { get; set; } = new();
    /// <summary>Reiniciar no outro sistema (3.26): a entrada UEFI escolhida na mão.</summary>
    public BootSwitchPrefs BootSwitch { get; set; } = new();
    /// <summary>Desligar sozinho num horário.</summary>
    public PowerPrefs Power { get; set; } = new();
    /// <summary>Clima lá fora e reforço das curvas nos dias quentes.</summary>
    public ClimaPrefs Clima { get; set; } = new();
    /// <summary>Saúde do resfriamento: limite de barulho (Silêncio) medido pelo celular.</summary>
    public SaudePrefs Saude { get; set; } = new();
    /// <summary>Luzes RGB da placa-mãe pelo OpenRGB.</summary>
    public RgbPrefs Rgb { get; set; } = new();
    /// <summary>Avisos do PC no celular (download terminou, render pronto, jogo atualizado).</summary>
    public NoticePrefs Notices { get; set; } = new();

    // Controle pelo celular (servidor na rede local)
    public bool RemoteEnabled { get; set; }
    public int RemotePort { get; set; } = 5577;
    public List<RemoteDevice> RemoteDevices { get; set; } = new();
    /// <summary>Celulares e relógios pareados (sem as visitas).</summary>
    [System.Text.Json.Serialization.JsonIgnore] public IEnumerable<RemoteDevice> PairedDevices => RemoteDevices.Where(d => !d.Guest);
    /// <summary>
    /// Identidade fixa deste sistema para o celular (criada uma vez). Windows e Linux no mesmo PC têm o mesmo
    /// endereço e a mesma porta, mas identidades diferentes: o celular guarda um pareamento para cada um.
    /// </summary>
    public string RemoteId { get; set; } = "";
    /// <summary>
    /// O celular também conecta fora de casa (dados móveis, outro Wi‑Fi) pelo Tailscale, quando o Tailscale está
    /// ligado neste PC. Só aparelhos da conta do Tailscale chegam no PC; o pareamento continua exigido.
    /// </summary>
    public bool RemoteAway { get; set; } = true;

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<LegacyFan>? Fans { get; set; }

    [JsonIgnore] public Profile Active =>
        Profiles.FirstOrDefault(p => p.Name == ActiveProfile) ?? Profiles.First();

    public FanSettings Settings(string fanId) => SettingsIn(Active, fanId);

    /// <summary>Configuração padrão de uma ventoinha num perfil.</summary>
    public static FanSettings DefaultFor(string profileName, bool isGpu)
    {
        var s = new FanSettings { TempSource = isGpu ? TempIds.Gpu : TempIds.Cpu };
        string? preset = profileName switch
        {
            "Silencioso" => "Silenciosa",
            "Equilibrado" => "Equilibrada",
            "Desempenho" => "Desempenho",
            _ => null
        };
        if (preset != null) { s.Mode = FanMode.Curva; s.Curve = CurvePresets.Get(preset); s.SmoothingSec = 3; }
        if (profileName == "Desempenho") { s.RampUp = 15; s.RampDown = 4; }
        if (profileName == "Silencioso") { s.RampUp = 5; s.RampDown = 1.5f; s.Hysteresis = 4; }
        return s;
    }

    public static bool IsGpuId(string id) => id.StartsWith("/gpu");

    public static FanSettings SettingsIn(Profile p, string fanId)
    {
        if (!p.Fans.TryGetValue(fanId, out var s))
            p.Fans[fanId] = s = DefaultFor(p.Name, IsGpuId(fanId));
        return s;
    }

    public void EnsureDefaults()
    {
        Datalog ??= new();
        if (string.IsNullOrWhiteSpace(GeminiModel) || GeminiModel is "gemini-2.5-flash" or "gemini-flash-latest") GeminiModel = AiClient.DefaultGeminiModel;
        Datalog.Apps ??= new();
        Datalog.Keep = Math.Clamp(Datalog.Keep, 5, 500);
        GpuOc ??= new();
        Timeline ??= new();
        GpuOc.EnsureDefaults();
        Energy ??= new();
        Energy.EnsureDefaults();
        DiskWarned ??= new();
        MonitorLabels ??= new();
        Update ??= new();
        AutoProfile ??= new();
        BootSwitch ??= new();
        if (!ControleVentoinhas.BootSwitch.ValidId(BootSwitch.Entry)) BootSwitch.Entry = null;
        AutoProfile.Games ??= new();
        AutoProfile.Seen ??= new();
        AutoProfile.Games.RemoveAll(g => g == null || string.IsNullOrWhiteSpace(g.Exe) || !Profiles.Any(p => p.Name == g.Profile));
        AutoProfile.Seen.RemoveAll(g => g == null || string.IsNullOrWhiteSpace(g.Exe));
        Power ??= new();
        Clima ??= new();
        Saude ??= new();
        Saude.EnsureDefaults();
        Clima.EnsureDefaults();
        Rgb ??= new();
        Rgb.EnsureDefaults();
        if (!PowerPrefs.TryTime(Power.ShutdownAt, out _)) Power.ShutdownAt = null;
        if (AutoProfile.Night is { } night && (!PowerPrefs.TryTime(night.From, out var nf) || !PowerPrefs.TryTime(night.To, out var nt) || nf == nt))
            AutoProfile.Night = null;
        // Migração da versão 1.0
        if (Fans != null)
        {
            if (Fans.Any(f => f.Mode != FanMode.Auto))
            {
                var mine = new Profile { Name = "Meu perfil" };
                foreach (var f in Fans)
                {
                    var s = DefaultFor("", IsGpuId(f.ControlId));
                    s.Mode = f.Mode; s.ManualPercent = f.ManualPercent;
                    if (f.Curve is { Count: >= 2 }) s.Curve = f.Curve;
                    mine.Fans[f.ControlId] = s;
                }
                Profiles.Add(mine);
                ActiveProfile = mine.Name;
            }
            foreach (var f in Fans)
                FanInfo.TryAdd(f.ControlId, new FanInfo { Name = f.Name, Visible = f.Visible });
            Fans = null;
        }

        foreach (var name in new[] { BiosProfile, "Silencioso", "Equilibrado", "Desempenho" })
            if (!Profiles.Any(p => p.Name == name))
                Profiles.Add(new Profile { Name = name });

        if (!Profiles.Any(p => p.Name == ActiveProfile)) ActiveProfile = Profiles[0].Name;
        IntervalMs = Math.Clamp(IntervalMs, 250, 5000);
        RemotePort = Math.Clamp(RemotePort, 1024, 65534);
        RemoteDevices ??= new();
        RemoteDevices.RemoveAll(d => d == null || string.IsNullOrEmpty(d.TokenHash));
        // Visitas vencidas (ou sem validade) não sobrevivem ao reinício
        RemoteDevices.RemoveAll(d => d.Guest && (d.ExpiresAt is not DateTime ex || ex <= DateTime.Now));
        foreach (var d in RemoteDevices)
            if (string.IsNullOrEmpty(d.Id) || d.Id.Length > 40 || !d.Id.All(char.IsAsciiLetterOrDigit))
                d.Id = d.TokenHash.Length >= 12 ? d.TokenHash[..12].ToLowerInvariant() : Guid.NewGuid().ToString("N")[..12];
        Notices ??= new();
        Notices.ExtraRenderApps ??= new();
        RemoteId ??= "";
        // Só letras e números (vai em cabeçalho HTTP, no QR code e no nome das chaves do celular)
        if (RemoteId.Length is < 8 or > 40 || !RemoteId.All(char.IsAsciiLetterOrDigit)) RemoteId = "";
        Sensors ??= new();
        foreach (var p in Profiles)
            foreach (var s in p.Fans.Values)
            {
                s.ExtraCurves ??= new();
                if (s.Curve is not { Count: >= 2 }) s.Curve = CurvePresets.Get("Equilibrada");
                s.ExtraCurves.RemoveAll(e => e.Curve is not { Count: >= 2 } || string.IsNullOrEmpty(e.TempSource));
                s.SmoothingSec = Math.Clamp(s.SmoothingSec, 0, 30);
            }
    }

    // ---------- Persistência ----------

    static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    /// <summary>
    /// Pasta de outro usuário (3.27): a Central sem janela, que roda como SYSTEM antes do login, usa a pasta do usuário
    /// (o SYSTEM tem o próprio AppData, vazio). Vem de --config="..." e só vale com --antes-do-login.
    /// </summary>
    public static string? FolderOverride { get; set; }

    public static string Folder => FolderOverride ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ControleVentoinhas");

    public static string FilePath => Path.Combine(Folder, "config.json");

#if WINDOWS
    internal static AppConfig ParseStartup(string json) =>
        JsonSerializer.Deserialize<AppConfig>(json, JsonOpts) ?? throw new InvalidDataException();
#endif

    public static AppConfig Load() => LoadFrom(FilePath) ?? new AppConfig();

    public static AppConfig? LoadFrom(string path)
    {
        try
        {
            if (File.Exists(path))
                return JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(path), JsonOpts);
        }
        catch { }
        return null;
    }

    public void Save() => SaveTo(FilePath);

    public void SaveTo(string path) => WriteFile(path, ToJson());

    /// <summary>Avalia a curva em qualquer ordem (ordena uma cópia). Use fora do caminho quente.</summary>
    public static float EvalCurve(List<CurvePoint> curve, float temp) =>
        EvalSortedCurve(curve.OrderBy(p => p.Temp).ToList(), temp);

    /// <summary>Avalia uma curva já ordenada por temperatura, sem alocar nada.</summary>
    public static float EvalSortedCurve(List<CurvePoint> pts, float temp)
    {
        if (pts.Count == 0) return 100;
        if (temp <= pts[0].Temp) return pts[0].Percent;
        if (temp >= pts[^1].Temp) return pts[^1].Percent;
        for (int i = 1; i < pts.Count; i++)
        {
            if (temp <= pts[i].Temp)
            {
                var a = pts[i - 1]; var b = pts[i];
                float t = (temp - a.Temp) / Math.Max(0.001f, b.Temp - a.Temp);
                return a.Percent + t * (b.Percent - a.Percent);
            }
        }
        return pts[^1].Percent;
    }

    internal string ToJson() => JsonSerializer.Serialize(this, JsonOpts);

    /// <summary>Lê uma configuração em texto (backup vindo do celular). null = não é uma configuração.</summary>
    internal static AppConfig? FromJson(string json)
    {
        try { return JsonSerializer.Deserialize<AppConfig>(json, JsonOpts); }
        catch { return null; }
    }

    internal static void WriteFile(string path, string json)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            string tmp = path + ".tmp";
            File.WriteAllText(tmp, json);
            File.Move(tmp, path, true);
        }
        catch { }
    }
}

/// <summary>
/// Junta várias mudanças seguidas (arrastar a curva, digitar o nome, mexer no slider) numa gravação só
/// do config.json, alguns instantes depois da última mudança. A gravação no disco é feita fora da thread da interface.
/// </summary>
public sealed class ConfigSaver : IDisposable
{
    readonly AppConfig _cfg;
#if WINDOWS
    readonly System.Windows.Forms.Timer _timer;
#else
    readonly UiTimer _timer;   // Linux: mesmo comportamento, dispara na thread do serviço
#endif
    readonly object _fileLock = new();
    Task _pending = Task.CompletedTask;

    public ConfigSaver(AppConfig cfg, int delayMs = 1500)
    {
        _cfg = cfg;
#if WINDOWS
        _timer = new System.Windows.Forms.Timer { Interval = delayMs };
#else
        _timer = new UiTimer { Interval = delayMs };
#endif
        _timer.Tick += (_, _) => { _timer.Stop(); SaveInBackground(); };
    }

    public bool HasPending => _timer.Enabled;

    /// <summary>Agenda uma gravação; chamadas seguidas reiniciam a espera.</summary>
    public void Request()
    {
        _timer.Stop();
        _timer.Start();
    }

    /// <summary>Descarta a gravação agendada (ex.: depois de apagar ou importar o arquivo).</summary>
    public void Cancel() => _timer.Stop();

    /// <summary>Grava agora, esperando terminar. Usar antes de sair ou reiniciar.</summary>
    public void Flush()
    {
        _timer.Stop();
        string json = _cfg.ToJson();
        try { _pending.Wait(3000); } catch { }
        lock (_fileLock) AppConfig.WriteFile(AppConfig.FilePath, json);
    }

    void SaveInBackground()
    {
        // Serializa aqui (thread da interface, onde a config é alterada) e grava no disco em segundo plano.
        string json = _cfg.ToJson();
        var prev = _pending;
        _pending = Task.Run(() =>
        {
            try { prev.Wait(); } catch { }
            lock (_fileLock) AppConfig.WriteFile(AppConfig.FilePath, json);
        });
    }

    public void Dispose() => _timer.Dispose();
}

public class DatalogPrefs
{
    /// <summary>Grava sozinho quando um jogo abre.</summary>
    public bool AutoRecord { get; set; } = true;
    /// <summary>Reconhece jogos pelas pastas da Steam, Epic, GOG, Xbox, EA, Ubisoft e Riot.</summary>
    public bool DetectGames { get; set; } = true;
    /// <summary>Outros programas (nome do .exe, sem a extensão) que também disparam a gravação.</summary>
    public List<string> Apps { get; set; } = new();
    /// <summary>Quantas sessões guardar (as mais antigas são apagadas).</summary>
    public int Keep { get; set; } = 40;
}

/// <summary>Qual temperatura do processador aparece na tela.</summary>
public static class CpuChoice
{
    /// <summary>Tctl: o ponto mais quente do processador (o "CPU Package" do Armoury Crate). Padrão.</summary>
    public const string Tctl = "tctl";
    /// <summary>CCD1 (Tdie): o chip dos núcleos.</summary>
    public const string Ccd = "ccd";
    /// <summary>Sensor da placa-mãe embaixo do processador (CPUTIN). Lê bem mais baixo que o processador.</summary>
    public const string Socket = "socket";

    public static readonly string[] All = { Tctl, Ccd, Socket };
    public static readonly string[] Names = { "Tctl (ponto mais quente)", "CCD1 (chip dos núcleos)", "Soquete (sensor da placa)" };

    /// <summary>Aceita só os valores acima ("auto" das versões de teste vira Tctl).</summary>
    public static string Normalize(string? v) => v is not null && Array.IndexOf(All, v.ToLowerInvariant()) is int i and >= 0 ? All[i] : Tctl;
}
