using LibreHardwareMonitor.Hardware;

namespace ControleVentoinhas;

/// <summary>
/// Nomes em português para os sensores. Quando a LibreHardwareMonitor não conhece o modelo da placa-mãe
/// (ex.: ROG STRIX B550-F GAMING WIFI II), ela chama os sensores do chip Nuvoton de "Temperature #1..#6".
/// Nos chips NCT679x a ordem é fixa (CPUTIN, SYSTIN, AUXTIN0..3), então dá para dar nomes melhores.
/// O usuário ainda pode renomear qualquer sensor na aba Sensores.
/// </summary>
public static class SensorNames
{
    public static bool IsBoard(IHardware hw) =>
        hw.HardwareType is HardwareType.SuperIO or HardwareType.Motherboard or HardwareType.EmbeddedController;

    /// <summary>SSD NVMe: "Warning/Critical Temperature" são os limites do fabricante, não leituras.</summary>
    public static bool IsLimit(IHardware hw, ISensor s) =>
        hw.HardwareType == HardwareType.Storage && (s.Name.StartsWith("Warning Temp", StringComparison.OrdinalIgnoreCase) || s.Name.StartsWith("Critical Temp", StringComparison.OrdinalIgnoreCase));

    public static string Friendly(IHardware hw, ISensor s)
    {
        string prefix = hw.HardwareType switch
        {
            HardwareType.Cpu => "CPU",
            HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel => "GPU",
            HardwareType.SuperIO or HardwareType.Motherboard or HardwareType.EmbeddedController => "Placa-mãe",
            HardwareType.Storage => DriveName(hw),
            _ => hw.Name
        };
        return $"{prefix}: {Translate(hw, s.Name)}";
    }

    /// <summary>"SSD Samsung 980" etc. Usa o nome do modelo que o Windows informa.</summary>
    public static string DriveName(IHardware hw)
    {
        var n = hw.Name.Trim();
        return n.Contains("SSD", StringComparison.OrdinalIgnoreCase) || n.Contains("NVMe", StringComparison.OrdinalIgnoreCase) ? n : "Disco " + n;
    }

    static string Translate(IHardware hw, string name)
    {
        if (hw.HardwareType == HardwareType.Storage)
        {
            // NVMe: "Composite Temperature" é a oficial do SSD; "Temperature #1/#2" são sensores internos.
            if (name.StartsWith("Composite")) return "Temperatura";
            if (name == "Temperature") return "Temperatura";
            if (name.StartsWith("Temperature #")) return "Sensor interno " + name["Temperature #".Length..];
            if (name.StartsWith("Warning Temp", StringComparison.OrdinalIgnoreCase)) return "Limite de aviso (fixo)";
            if (name.StartsWith("Critical Temp", StringComparison.OrdinalIgnoreCase)) return "Limite crítico (fixo)";
            return name;
        }

        // Nomes que a biblioteca já dá em inglês (placas conhecidas e controlador ASUS).
        switch (name)
        {
            case "CPU Core": return "Núcleo da CPU";
            case "CPU": return hw.HardwareType == HardwareType.Cpu ? name : "Soquete da CPU";
            case "Motherboard": case "System": return "Placa-mãe";
            case "Chipset": case "PCH Chip": return "Chipset";
            case "VRM": return "VRM (energia da CPU)";
            case "T Sensor": return "T_Sensor (sonda externa)";
        }

        bool nuvoton = hw.HardwareType == HardwareType.SuperIO && hw.Name.Contains("NCT67", StringComparison.OrdinalIgnoreCase);
        if (nuvoton && name.StartsWith("Temperature #") && int.TryParse(name["Temperature #".Length..], out int n))
        {
            return n switch
            {
                1 => "Soquete da CPU (CPUTIN)",
                2 => "Placa-mãe (SYSTIN)",
                3 => "Auxiliar 0 (AUXTIN0)",
                4 => "Auxiliar 1 (AUXTIN1)",
                5 => "Auxiliar 2 (AUXTIN2)",
                6 => "Auxiliar 3 (AUXTIN3)",
                _ => name
            };
        }
        if (name.StartsWith("Temperature #")) return "Sensor " + name["Temperature ".Length..];
        return name;
    }
}
