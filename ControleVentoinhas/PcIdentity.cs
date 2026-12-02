using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Security.Cryptography;
using System.Text;

namespace ControleVentoinhas;

/// <summary>
/// Identidade do PC FÍSICO (3.27), igual no Windows e no Linux do mesmo computador. Cada sistema tem a sua identidade
/// (RemoteId) e o seu pareamento; o pcId é o que liga os dois: vem do UUID da placa-mãe (SMBIOS), que o Windows e o Linux
/// leem igual. Sem UUID útil, usa o menor MAC de uma placa de rede física. Nunca sai o UUID, só um hash dele.
/// </summary>
public static class PcIdentity
{
    static readonly Lazy<string?> _id = new(Compute);

    /// <summary>16 letras/números minúsculos (null se o firmware não deu UUID nem há placa de rede física).</summary>
    public static string? Id => _id.Value;

    /// <summary>Lê em segundo plano (no Windows leva ~1 s) para a primeira resposta não esperar.</summary>
    public static void Warm() => Task.Run(() => { try { _ = Id; } catch { } });

    static string? Compute()
    {
        // CENTRALDOPC_UUID: só para testes (o PC simulado não tem SMBIOS)
        string? forced = Environment.GetEnvironmentVariable("CENTRALDOPC_UUID");
        try { if (FromUuid(forced is { Length: > 0 } ? forced : OperatingSystem.IsWindows() ? WindowsUuid() : LinuxUuid()) is { } a) return a; } catch { }
        try { return FromMac(SmallestPhysicalMac()); } catch { return null; }
    }

    /// <summary>UUID da placa-mãe → identidade. Rejeita os UUIDs que fabricantes deixam em branco (só zeros ou só F).</summary>
    public static string? FromUuid(string? uuid) => Hash("cv-pc:", Normalize(uuid, minLen: 16));

    /// <summary>MAC → identidade (reserva quando o UUID não presta).</summary>
    public static string? FromMac(string? mac) => Hash("cv-mac:", Normalize(mac, minLen: 12));

    static string? Normalize(string? s, int minLen)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        string n = new string(s.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
        if (n.Length < minLen || n.Distinct().Count() <= 1) return null;   // "0000…" e "ffff…"
        return n;
    }

    static string? Hash(string prefix, string? normalized)
    {
        if (normalized == null) return null;
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(prefix + normalized)))[..16].ToLowerInvariant();
    }

    static string? LinuxUuid()
    {
        foreach (var f in new[] { "/sys/class/dmi/id/product_uuid", "/sys/devices/virtual/dmi/id/product_uuid" })
            try { if (File.Exists(f)) return File.ReadAllText(f).Trim(); } catch { }
        return null;
    }

    static string? WindowsUuid()
    {
        // PowerShell (o wmic saiu do Windows 11 24H2). Roda uma vez por abertura do programa.
        try
        {
            var psi = new ProcessStartInfo("powershell.exe", "-NoProfile -NonInteractive -Command \"(Get-CimInstance Win32_ComputerSystemProduct).UUID\"")
                { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            using var p = Process.Start(psi);
            if (p == null) return null;
            string output = p.StandardOutput.ReadToEnd();
            if (!p.WaitForExit(8000)) { try { p.Kill(); } catch { } return null; }
            return output.Trim();
        }
        catch { return null; }
    }

    /// <summary>Menor MAC entre as placas físicas (Ethernet e Wi‑Fi), sem as virtuais (bit de "administrado localmente").</summary>
    static string? SmallestPhysicalMac()
    {
        var macs = new List<string>();
        foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (ni.NetworkInterfaceType is not (NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet or NetworkInterfaceType.Wireless80211)) continue;
            var b = ni.GetPhysicalAddress().GetAddressBytes();
            if (b.Length != 6 || (b[0] & 0x02) != 0) continue;
            macs.Add(Convert.ToHexString(b));
        }
        macs.Sort(StringComparer.Ordinal);
        return macs.FirstOrDefault();
    }
}
