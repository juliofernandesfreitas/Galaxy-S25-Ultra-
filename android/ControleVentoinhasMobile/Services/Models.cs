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
}

public class PairResult
{
    public string Token { get; set; } = "";
    public string Name { get; set; } = "";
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
}

public class StatusDto
{
    public string App { get; set; } = "";
    public string Version { get; set; } = "";
    public string Name { get; set; } = "";
    public bool SafetyActive { get; set; }
    public bool Paused { get; set; }
    public string ActiveProfile { get; set; } = "";
    public List<string> Profiles { get; set; } = new();
    public List<TempDto> Temps { get; set; } = new();
    public List<FanDto> Fans { get; set; } = new();

    public TempDto? Temp(string id) => Temps.FirstOrDefault(t => t.Id == id);
}

public class DiscoveredPc
{
    public string Name { get; set; } = "";
    public string Version { get; set; } = "";
    public int Port { get; set; } = 5577;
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
