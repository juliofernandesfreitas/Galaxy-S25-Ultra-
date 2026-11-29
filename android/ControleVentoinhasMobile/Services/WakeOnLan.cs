using System.Net;
using System.Net.Sockets;

namespace ControleVentoinhasMobile.Services;

/// <summary>Liga o PC pela rede (Wake-on-LAN): o "pacote mágico" vai em broadcast para a rede de casa.</summary>
public static class WakeOnLan
{
    /// <summary>Aceita "A8:A1:59:3C:0F:22", "A8-A1-59-3C-0F-22" ou "A8A1593C0F22".</summary>
    public static bool TryParseMac(string? mac, out byte[] bytes)
    {
        bytes = Array.Empty<byte>();
        if (string.IsNullOrWhiteSpace(mac)) return false;
        var hex = new string(mac.Where(Uri.IsHexDigit).ToArray());
        if (hex.Length != 12 || mac.Count(char.IsLetterOrDigit) != 12) return false;
        bytes = Convert.FromHexString(hex);
        return true;
    }

    /// <summary>6 bytes 0xFF e o endereço da placa repetido 16 vezes (102 bytes).</summary>
    public static byte[] MagicPacket(string mac)
    {
        if (!TryParseMac(mac, out var m)) throw new ArgumentException("Endereço da placa de rede inválido.", nameof(mac));
        var p = new byte[6 + 16 * 6];
        for (int i = 0; i < 6; i++) p[i] = 0xFF;
        for (int i = 0; i < 16; i++) Buffer.BlockCopy(m, 0, p, 6 + i * 6, 6);
        return p;
    }

    /// <summary>Manda o pacote 3 vezes para o broadcast da rede do PC e para 255.255.255.255, nas portas 9 e 7.</summary>
    public static async Task SendAsync(string mac, string? broadcast)
    {
        var packet = MagicPacket(mac);
        var targets = new List<IPAddress>();
        if (IPAddress.TryParse(broadcast, out var b) && b.AddressFamily == AddressFamily.InterNetwork) targets.Add(b);
        targets.Add(IPAddress.Broadcast);
        using var udp = new UdpClient(AddressFamily.InterNetwork) { EnableBroadcast = true };
        for (int round = 0; round < 3; round++)
        {
            foreach (var t in targets)
                foreach (var port in new[] { 9, 7 })
                    try { await udp.SendAsync(packet, packet.Length, new IPEndPoint(t, port)); } catch { }
            await Task.Delay(120);
        }
    }
}
