using System.Globalization;
using System.Text.Json.Serialization;

namespace ControleVentoinhas;

// =====================================================================================
//  Linha do tempo de eventos: os dados (iguais no PC, no serviço do Linux, na janela do
//  Linux e no celular). O PC grava e manda pela API; os outros só leem e desenham.
// =====================================================================================

/// <summary>Um acontecimento: queda de FPS, pico de temperatura, travamento, erro do sistema, jogo aberto...</summary>
public sealed class TimelineEvent
{
    public long Id { get; set; }
    /// <summary>Quando começou (hora local do PC).</summary>
    public DateTime At { get; set; }
    /// <summary>Quanto durou (null = instantâneo ou ainda sem fim).</summary>
    public float? Seconds { get; set; }
    /// <summary>Tipo (<see cref="TimelineKinds"/>).</summary>
    public string Kind { get; set; } = "";
    /// <summary>0 = informação, 1 = atenção, 2 = grave.</summary>
    public int Level { get; set; }
    public string Title { get; set; } = "";
    public string? Detail { get; set; }
    /// <summary>Quantas vezes aconteceu (eventos iguais e seguidos viram um só).</summary>
    public int Count { get; set; } = 1;
    /// <summary>Ainda acontecendo (temperatura alta, queda de FPS...).</summary>
    public bool Open { get; set; }
    /// <summary>Jogo aberto naquele momento.</summary>
    public string? Game { get; set; }
    /// <summary>Programa em primeiro plano (a janela ativa).</summary>
    public string? App { get; set; }
    /// <summary>Leituras naquele instante.</summary>
    public TimelineState? State { get; set; }
    /// <summary>Programas que mais usavam o processador (e a memória) naquele momento.</summary>
    public List<TimelineProc>? Procs { get; set; }
    /// <summary>Programas com janela aberta (só no Windows).</summary>
    public List<string>? Windows { get; set; }
    /// <summary>Trecho do gráfico de 45 s antes até 30 s depois.</summary>
    public TimelineTrace? Trace { get; set; }
    /// <summary>Número da versão da linha do tempo na última mudança deste evento (o celular pede só o que mudou).</summary>
    public long Rev { get; set; }

    [JsonIgnore] public DateTime End => At.AddSeconds(Seconds ?? 0);
}

/// <summary>Leituras do PC no instante do evento. Qualquer campo pode faltar.</summary>
public sealed class TimelineState
{
    public float? Cpu { get; set; }
    public float? Gpu { get; set; }
    public float? CpuLoad { get; set; }
    public float? GpuLoad { get; set; }
    public float? Ram { get; set; }
    public float? Fps { get; set; }
    public float? Watts { get; set; }
    public string? Profile { get; set; }
}

/// <summary>Um programa (processos com o mesmo nome somados). Cpu = % do processador inteiro.</summary>
public sealed class TimelineProc
{
    public string Name { get; set; } = "";
    public float Cpu { get; set; }
    public float Mem { get; set; }
    public int Count { get; set; } = 1;
}

/// <summary>Gráfico curto em volta do evento: um ponto a cada StepMs. At e End = posição do evento nos vetores.</summary>
public sealed class TimelineTrace
{
    public int StepMs { get; set; } = 1000;
    public int At { get; set; }
    public int? End { get; set; }
    public float?[] Cpu { get; set; } = Array.Empty<float?>();
    public float?[] Gpu { get; set; } = Array.Empty<float?>();
    public float?[]? Fps { get; set; }
}

/// <summary>Tipos de evento, grupos dos filtros e o jeito de mostrar cada um (cor e símbolo iguais em todo lugar).</summary>
public static class TimelineKinds
{
    public const string TempHigh = "temp_high", TempRise = "temp_rise", Safety = "safety", SensorAlert = "sensor_alert", FanStop = "fan_stop",
        FpsDrop = "fps_drop", Stutter = "stutter", GameFreeze = "game_freeze",
        PcFreeze = "pc_freeze", Crash = "crash", Hang = "hang", AppCrash = "app_crash", Driver = "driver", HwError = "hw_error", Memory = "memory",
        GameStart = "game_start", GameEnd = "game_end", Profile = "profile", Sleep = "sleep", Boot = "boot",
        Remote = "remote";

    public const string GroupTemp = "temp", GroupFps = "fps", GroupErr = "erro", GroupSys = "sistema";

    public enum Glyph { Thermo, Rise, Shield, Fan, FpsDown, Stutter, Freeze, Crash, Hang, AppX, Chip, Warning, Play, Flag, Sliders, Moon, Power }

    public sealed record Info(string Group, string Name, Glyph Glyph, Rgba Color);

    public static readonly Rgba Red = new(239, 68, 68), Orange = new(251, 146, 60), Amber = new(245, 158, 11), Gold = new(250, 204, 21),
        Sky = new(56, 189, 248), Blue = new(96, 165, 250), Teal = new(45, 212, 191), Green = new(16, 185, 129), Slate = new(148, 163, 184);

    static readonly Dictionary<string, Info> Map = new()
    {
        [TempHigh] = new(GroupTemp, "Temperatura alta", Glyph.Thermo, Orange),
        [TempRise] = new(GroupTemp, "Subida rápida", Glyph.Rise, Orange),
        [Safety] = new(GroupTemp, "Modo de segurança", Glyph.Shield, Red),
        [SensorAlert] = new(GroupTemp, "Aviso de temperatura", Glyph.Thermo, Red),
        [FanStop] = new(GroupTemp, "Ventoinha parada", Glyph.Fan, Red),
        [FpsDrop] = new(GroupFps, "Queda de FPS", Glyph.FpsDown, Gold),
        [Stutter] = new(GroupFps, "Engasgo", Glyph.Stutter, Gold),
        [GameFreeze] = new(GroupErr, "Jogo parou", Glyph.Freeze, Red),
        [PcFreeze] = new(GroupErr, "PC travou", Glyph.Freeze, Red),
        [Crash] = new(GroupErr, "Desligou sem avisar", Glyph.Crash, Red),
        [Hang] = new(GroupErr, "Não responde", Glyph.Hang, Orange),
        [AppCrash] = new(GroupErr, "Fechou com erro", Glyph.AppX, Orange),
        [Driver] = new(GroupErr, "Driver de vídeo", Glyph.Chip, Red),
        [HwError] = new(GroupErr, "Erro de hardware", Glyph.Warning, Red),
        [Memory] = new(GroupErr, "Memória cheia", Glyph.Warning, Red),
        [GameStart] = new(GroupSys, "Jogo aberto", Glyph.Play, Teal),
        [GameEnd] = new(GroupSys, "Jogo fechado", Glyph.Flag, Teal),
        [Profile] = new(GroupSys, "Perfil trocado", Glyph.Sliders, Sky),
        [Sleep] = new(GroupSys, "PC dormiu", Glyph.Moon, Slate),
        [Boot] = new(GroupSys, "PC ligado", Glyph.Power, Green),
        [Remote] = new(GroupSys, "Comando de outro aparelho", Glyph.Power, Amber),
    };

    public static Info Of(string? kind) => kind != null && Map.TryGetValue(kind, out var i) ? i : new(GroupSys, "Evento", Glyph.Warning, Slate);

    /// <summary>Filtros da lista: id e nome.</summary>
    public static readonly (string Id, string Name)[] Filters =
    {
        ("all", "Tudo"), ("problems", "Problemas"), (GroupTemp, "Temperatura"), (GroupFps, "FPS"), (GroupErr, "Travamentos"), (GroupSys, "Sistema"),
    };

    public static bool Matches(TimelineEvent e, string? filter) => filter switch
    {
        null or "" or "all" => true,
        "problems" => e.Level > 0,
        _ => Of(e.Kind).Group == filter,
    };

    /// <summary>Cor da gravidade (faixa do lado do evento).</summary>
    public static Rgba LevelColor(int level) => level >= 2 ? Red : level == 1 ? Amber : Slate;

    public static string LevelName(int level) => level >= 2 ? "Grave" : level == 1 ? "Atenção" : "Informação";
}

/// <summary>Textos em português: duração, dia e hora.</summary>
public static class TimelineText
{
    static readonly CultureInfo Br = CultureInfo.GetCultureInfo("pt-BR");

    /// <summary>"0,8 s", "12 s", "2 min 05 s", "1 h 12 min".</summary>
    public static string Dur(double sec)
    {
        if (sec < 0) sec = 0;
        if (sec < 10) return sec.ToString(sec < 1 ? "0.0" : "0.#", Br) + " s";
        if (sec < 60) return $"{sec:0} s";
        if (sec < 3600) { int m = (int)(sec / 60), s = (int)(sec % 60); return s == 0 ? $"{m} min" : $"{m} min {s:00} s"; }
        int h = (int)(sec / 3600), mm = (int)(sec % 3600 / 60);
        return mm == 0 ? $"{h} h" : $"{h} h {mm:00} min";
    }

    /// <summary>"Hoje", "Ontem", "Segunda, 30/11" (última semana) ou "28/10/2026".</summary>
    public static string Day(DateTime d, DateTime now)
    {
        var days = (now.Date - d.Date).Days;
        if (days == 0) return "Hoje";
        if (days == 1) return "Ontem";
        if (days > 1 && days < 7)
        {
            string w = Br.DateTimeFormat.GetDayName(d.DayOfWeek);
            w = w.Replace("-feira", "");
            return char.ToUpper(w[0]) + w[1..] + ", " + d.ToString("dd/MM", Br);
        }
        return d.ToString(d.Year == now.Year ? "dd/MM" : "dd/MM/yyyy", Br);
    }

    public static string Clock(DateTime d, bool seconds = false) => d.ToString(seconds ? "HH:mm:ss" : "HH:mm", Br);

    /// <summary>"Hoje, 21:34:12" ou "Ontem, 09:10:03".</summary>
    public static string When(DateTime d, DateTime now) => Day(d, now) + ", " + Clock(d, true);

    /// <summary>Linha curta embaixo do título: jogo/programa, duração e repetições.</summary>
    public static string Sub(TimelineEvent e)
    {
        var parts = new List<string>(4);
        if (e.Open) parts.Add("acontecendo agora");
        else if (e.Seconds is float s && s >= 0.05f && e.Kind is not (TimelineKinds.GameEnd or TimelineKinds.Sleep or TimelineKinds.Boot)) parts.Add("durou " + Dur(s));
        if (e.Count > 1 && e.Kind != TimelineKinds.Stutter) parts.Add($"{e.Count} vezes");
        if (!string.IsNullOrEmpty(e.Game)) parts.Add(e.Game!);
        else if (!string.IsNullOrEmpty(e.App)) parts.Add(e.App!);
        if (e.Procs is { Count: > 0 } p && p[0].Cpu >= 15 && !SameName(p[0].Name, e.Game) && !SameName(p[0].Name, e.App))
            parts.Add($"{p[0].Name} {p[0].Cpu:0}% CPU");
        return string.Join(" · ", parts);
    }

    static bool SameName(string a, string? b) => b != null && (a.Equals(b, StringComparison.OrdinalIgnoreCase)
        || a.Replace(" ", "").Contains(b.Replace(" ", ""), StringComparison.OrdinalIgnoreCase)
        || b.Replace(" ", "").Contains(a.Replace(" ", ""), StringComparison.OrdinalIgnoreCase));

    public static string Num(float? v, string unit, string fmt = "0") => v is float f && float.IsFinite(f) ? f.ToString(fmt, Br) + unit : "—";

    public static string Mem(float mb) => mb >= 1024 ? (mb / 1024).ToString("0.0", Br) + " GB" : $"{mb:0} MB";
}

/// <summary>Resposta de GET /api/timeline (a janela do Linux e o celular).</summary>
public sealed class TimelineList
{
    public string Epoch { get; set; } = "";
    public long Version { get; set; }
    /// <summary>true = só os eventos que mudaram depois de "since" (juntar com os que já tem).</summary>
    public bool Delta { get; set; }
    public TimelineFps? Fps { get; set; }
    public TimelineSettings? Settings { get; set; }
    public List<TimelineEvent> Events { get; set; } = new();
}

public sealed class TimelineFps
{
    public bool Available { get; set; }
    public string? Reason { get; set; }
}

public sealed class TimelineSettings
{
    public bool Enabled { get; set; } = true;
    public bool MeasureFps { get; set; } = true;
    public int KeepDays { get; set; } = 30;
    public float? HotCpu { get; set; }
    public float? HotGpu { get; set; }
    public float AutoHot { get; set; }
}

/// <summary>Guarda a lista do PC e junta as mudanças (pede só o que mudou desde a última versão).</summary>
public sealed class TimelineCache
{
    readonly Dictionary<long, TimelineEvent> _byId = new();
    public string Epoch { get; private set; } = "";
    public long Version { get; private set; }
    public TimelineList? Last { get; private set; }
    public List<TimelineEvent> Events { get; private set; } = new();

    /// <summary>Caminho para a próxima consulta.</summary>
    public string Query(int days = 30) => $"/api/timeline?days={days}&limit=2000" + (Version > 0 ? $"&since={Version}&epoch={Epoch}" : "");

    /// <summary>Junta a resposta. Devolve true se algo mudou.</summary>
    public bool Merge(TimelineList r)
    {
        Last = r;
        bool changed = false;
        if (!r.Delta || r.Epoch != Epoch) { _byId.Clear(); changed = true; }
        foreach (var e in r.Events) { _byId[e.Id] = e; changed = true; }
        if (r.Version < Version && r.Epoch == Epoch) { _byId.Clear(); foreach (var e in r.Events) _byId[e.Id] = e; changed = true; }
        Epoch = r.Epoch; Version = r.Version;
        if (changed) Events = _byId.Values.OrderBy(e => e.At).ToList();
        return changed;
    }

    public void Reset() { _byId.Clear(); Version = 0; Epoch = ""; Events = new(); }
}
