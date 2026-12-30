using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace ControleVentoinhas;

// =====================================================================================
//  Controle do monitor por DDC/CI (3.30): modelo e leitores de texto, comuns aos dois sistemas.
//  Só funções puras aqui (testadas com textos de exemplo); quem fala com o monitor é o MonitorBackend
//  (Windows: dxva2.dll; Linux: programa ddcutil) e quem junta tudo é o MonitorHub.
// =====================================================================================

/// <summary>Códigos VCP do padrão MCCS que a Central usa.</summary>
public static class Vcp
{
    public const int Brightness = 0x10;
    public const int Contrast = 0x12;
    public const int Input = 0x60;
    public const int Volume = 0x62;
    public const int Power = 0xD6;
    /// <summary>Modo de imagem (Cinema, Foto, Jogos…): "Display Mode" do MCCS. Os valores além dos do padrão são do fabricante.</summary>
    public const int DisplayMode = 0xDC;
    /// <summary>Recursos do fabricante (Tempo de Resposta, Adaptive-Sync, Estabilizador de preto…) ficam de 0xE0 a 0xFF.</summary>
    public const int VendorFirst = 0xE0, VendorLast = 0xFF;
    public static readonly int[] All = [Brightness, Contrast, Volume, Input, Power];
}

/// <summary>Um monitor achado pelo sistema. `Key` é o que o MonitorBackend usa para falar com ele (barramento I2C ou tela do Windows).</summary>
public sealed record RawMonitor(string Key, string? Mfg, string? Model, int? ProductCode, string? Serial, string? Connector, bool Primary);

/// <summary>Valor lido de um recurso. Contínuos (brilho): Current e Max. Listas (entrada, energia): Current é o código e Max pode ser 0.</summary>
public readonly record struct VcpReading(int Current, int Max);

/// <summary>Dados que a EDID (a "identidade" do monitor) traz.</summary>
public sealed record EdidInfo(string Mfg, int ProductCode, string? Name, string? Serial);

public static class MonitorModel
{
    // ---------- nomes ----------

    /// <summary>Nome da entrada de vídeo pelo código MCCS (0x60). Os que o padrão não define viram "Entrada 0x1B".</summary>
    public static string InputName(int v) => v switch
    {
        0x01 => "VGA-1", 0x02 => "VGA-2", 0x03 => "DVI-1", 0x04 => "DVI-2",
        0x05 => "Composto-1", 0x06 => "Composto-2", 0x07 => "S-Video-1", 0x08 => "S-Video-2",
        0x09 => "Sintonizador-1", 0x0A => "Sintonizador-2", 0x0B => "Sintonizador-3",
        0x0C => "Componente-1", 0x0D => "Componente-2", 0x0E => "Componente-3",
        0x0F => "DisplayPort-1", 0x10 => "DisplayPort-2", 0x11 => "HDMI-1", 0x12 => "HDMI-2",
        _ => "Entrada 0x" + v.ToString("X2", CultureInfo.InvariantCulture),
    };

    /// <summary>Casa "HDMI-1", "hdmi1", "dp 1", "displayport-2" com o código. null se não conhece.</summary>
    public static int? InputFromName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        string n = new string(name.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
        for (int i = 1; i <= 0x12; i++)
            if (new string(InputName(i).Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant() == n) return i;
        if (n.StartsWith("dp") && n.Length > 2 && n[2..].All(char.IsDigit)) return InputFromName("displayport" + n[2..]);
        if (n.StartsWith("0x") && int.TryParse(n[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int h)) return h;
        return null;
    }

    /// <summary>Nome do modo de imagem pelo MCCS (0xDC). Os valores do fabricante não têm nome no padrão: viram "Modo 0x05" até a pessoa nomear.</summary>
    public static string ModeName(int v) => v switch
    {
        0x00 => "Padrão", 0x01 => "Produtividade", 0x02 => "Misto", 0x03 => "Filme", 0x04 => "Personalizado",
        0x05 => "Jogos", 0x06 => "Esportes", 0x07 => "Profissional", 0x08 => "Padrão (saturação média)",
        0x09 => "Padrão (saturação baixa)", 0x0A => "Padrão (saturação alta)",
        _ => "Modo 0x" + v.ToString("X2", CultureInfo.InvariantCulture),
    };

    /// <summary>Recursos do fabricante e o modo de imagem que o monitor disse ter (ou o 0xDC, que sempre se tenta).</summary>
    public static int[] ExtraCodes(Dictionary<int, List<int>>? caps)
    {
        var list = new SortedSet<int> { Vcp.DisplayMode };
        if (caps != null) foreach (int c in caps.Keys) if (c is >= Vcp.VendorFirst and <= Vcp.VendorLast) list.Add(c);
        return list.ToArray();
    }

    /// <summary>"E2", "0xe2" ou 226 → 226. null se não for um código de 0 a 255.</summary>
    public static int? ParseCode(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        s = s.Trim();
        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) s = s[2..];
        else if (s.Length <= 3 && s.All(char.IsDigit) && int.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out int dec) && s.Length == 3 && dec <= 255) return dec;
        return int.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int h) && h is >= 0 and <= 255 ? h : null;
    }

    /// <summary>Estado de energia (VCP D6): on, standby, suspend, off.</summary>
    public static string PowerName(int v) => v switch { 1 => "on", 2 => "standby", 3 => "suspend", 4 or 5 => "off", _ => "unknown" };

    // ---------- porcentagem ----------

    public static int ToPercent(int raw, int max) => max <= 0 ? 0 : Math.Clamp((int)Math.Round(raw * 100.0 / max, MidpointRounding.AwayFromZero), 0, 100);

    public static int FromPercent(double percent, int max) => max <= 0 ? 0 : Math.Clamp((int)Math.Round(percent * max / 100.0, MidpointRounding.AwayFromZero), 0, max);

    // ---------- identificação ----------

    /// <summary>
    /// Identificador do monitor que não muda entre reinícios: hash do fabricante, produto e série (oito letras/números).
    /// Dois iguais sem série ganham -2, -3… (em `used`, na ordem em que aparecem).
    /// </summary>
    public static string MakeId(RawMonitor m, ICollection<string> used)
    {
        string basis = string.Join("|", m.Mfg ?? "", m.ProductCode?.ToString(CultureInfo.InvariantCulture) ?? "", m.Serial ?? "", m.Model ?? "");
        string id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("cv-mon:" + basis)))[..8].ToLowerInvariant();
        string candidate = id;
        for (int n = 2; used.Contains(candidate); n++) candidate = id + "-" + n.ToString(CultureInfo.InvariantCulture);
        used.Add(candidate);
        return candidate;
    }

    /// <summary>Nome para mostrar: o modelo, ou o fabricante + código, ou "Monitor".</summary>
    public static string DisplayName(RawMonitor m)
    {
        if (!string.IsNullOrWhiteSpace(m.Model) && !m.Model.Equals("Generic PnP Monitor", StringComparison.OrdinalIgnoreCase)
            && !m.Model.Equals("Monitor PnP genérico", StringComparison.OrdinalIgnoreCase)) return m.Model.Trim();
        if (!string.IsNullOrWhiteSpace(m.Mfg)) return (m.Mfg.Trim() + (m.ProductCode is int p ? " " + p.ToString("X4", CultureInfo.InvariantCulture) : "")).Trim();
        return "Monitor";
    }

    // ---------- EDID ----------

    /// <summary>Lê a EDID (128 bytes ou mais). null se não for uma EDID.</summary>
    public static EdidInfo? ParseEdid(byte[]? e)
    {
        if (e == null || e.Length < 128) return null;
        byte[] header = [0x00, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0x00];
        for (int i = 0; i < 8; i++) if (e[i] != header[i]) return null;
        int w = (e[8] << 8) | e[9];
        string mfg = new([(char)(((w >> 10) & 31) + 64), (char)(((w >> 5) & 31) + 64), (char)((w & 31) + 64)]);
        if (mfg.Any(c => c is < 'A' or > 'Z')) mfg = "";
        int product = e[10] | (e[11] << 8);
        string? name = null, serial = null;
        for (int off = 54; off <= 108; off += 18)
        {
            if (e[off] != 0 || e[off + 1] != 0 || e[off + 2] != 0) continue;
            string? text = Ascii(e, off + 5, 13);
            if (e[off + 3] == 0xFC) name = text;
            else if (e[off + 3] == 0xFF) serial = text;
        }
        if (serial == null)
        {
            uint n = BitConverter.ToUInt32(e, 12);
            if (n != 0) serial = n.ToString(CultureInfo.InvariantCulture);
        }
        return new EdidInfo(mfg, product, name, serial);
    }

    static string? Ascii(byte[] b, int start, int len)
    {
        var sb = new StringBuilder();
        for (int i = start; i < start + len && i < b.Length; i++)
        {
            if (b[i] == 0x0A || b[i] == 0) break;
            sb.Append(b[i] is >= 0x20 and < 0x7F ? (char)b[i] : '?');
        }
        string s = sb.ToString().Trim();
        return s.Length == 0 ? null : s;
    }

    // ---------- ddcutil (Linux) ----------

    /// <summary>
    /// `ddcutil detect`: monitores com DDC que dá para usar (blocos "Display N" com barramento I2C) e os nomes dos "Invalid display"
    /// (o monitor existe, mas não respondeu ao DDC/CI).
    /// </summary>
    public static (List<RawMonitor> Good, List<string> Invalid) ParseDdcutilDetect(string text)
    {
        var good = new List<RawMonitor>();
        var invalid = new List<string>();
        string? bus = null, conn = null, mfg = null, model = null, serial = null;
        int? product = null;
        bool inBlock = false, valid = false;
        void Flush()
        {
            if (!inBlock) return;
            if (valid && bus != null) good.Add(new RawMonitor(bus, mfg, model, product, serial, conn, good.Count == 0));
            else if (!valid) invalid.Add(string.Join(" ", new[] { mfg, model }.Where(s => !string.IsNullOrWhiteSpace(s))) is { Length: > 0 } nm ? nm : (conn ?? "monitor sem nome"));
            bus = conn = mfg = model = serial = null; product = null; inBlock = false; valid = false;
        }
        foreach (string raw in text.Split('\n'))
        {
            string line = raw.TrimEnd('\r');
            if (Regex.IsMatch(line, @"^Display\s+\d+")) { Flush(); inBlock = true; valid = true; continue; }
            if (Regex.IsMatch(line, @"^Invalid display", RegexOptions.IgnoreCase)) { Flush(); inBlock = true; valid = false; continue; }
            if (line.Length > 0 && !char.IsWhiteSpace(line[0])) { Flush(); continue; }   // outro tipo de bloco (ex.: "Phantom display")
            if (!inBlock) continue;
            string t = line.Trim();
            Match m;
            if ((m = Regex.Match(t, @"^I2C bus:\s*/dev/i2c-(\d+)")).Success) bus = m.Groups[1].Value;
            else if ((m = Regex.Match(t, @"^DRM connector:\s*(\S+)")).Success) conn = Regex.Replace(m.Groups[1].Value, @"^card\d+-", "");
            else if ((m = Regex.Match(t, @"^Mfg id:\s*(\S+)")).Success) mfg = m.Groups[1].Value;
            else if ((m = Regex.Match(t, @"^Model:\s*(.+)$")).Success) model = m.Groups[1].Value.Trim();
            else if ((m = Regex.Match(t, @"^Product code:\s*(\d+)")).Success) product = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            else if ((m = Regex.Match(t, @"^Serial number:\s*(.*)$")).Success) serial = m.Groups[1].Value.Trim() is { Length: > 0 } s ? s : null;
            else if ((m = Regex.Match(t, @"^Monitor:\s*([^:]*):([^:]*):(.*)$")).Success)   // formato curto (--brief)
            {
                mfg ??= m.Groups[1].Value.Trim() is { Length: > 0 } a ? a : null;
                model ??= m.Groups[2].Value.Trim() is { Length: > 0 } b ? b : null;
                serial ??= m.Groups[3].Value.Trim() is { Length: > 0 } c ? c : null;
            }
        }
        Flush();
        return (good, invalid);
    }

    /// <summary>
    /// `ddcutil getvcp 10 12 ...`: um recurso por linha. Aceita a saída normal ("VCP code 0x10 (Brightness): current value = 50, max value = 100"
    /// e "... (sl=0x0f)") e a curta (`-t`: "VCP 10 C 50 100", "VCP 60 SNC x0f"). Recurso que o monitor não tem não aparece.
    /// </summary>
    public static Dictionary<int, VcpReading> ParseDdcutilGetvcp(string text)
    {
        var r = new Dictionary<int, VcpReading>();
        foreach (string raw in text.Split('\n'))
        {
            string line = raw.Trim();
            Match m = Regex.Match(line, @"^VCP code 0x([0-9a-fA-F]{2})\s*\(.*?\)\s*:\s*(.*)$");
            if (m.Success)
            {
                int code = int.Parse(m.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                string rest = m.Groups[2].Value;
                Match c = Regex.Match(rest, @"current value\s*=\s*(\d+)\s*,\s*max value\s*=\s*(\d+)");
                if (c.Success) { r[code] = new VcpReading(int.Parse(c.Groups[1].Value, CultureInfo.InvariantCulture), int.Parse(c.Groups[2].Value, CultureInfo.InvariantCulture)); continue; }
                Match s = Regex.Match(rest, @"sl=0x([0-9a-fA-F]+)");
                if (s.Success) r[code] = new VcpReading(int.Parse(s.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture), 0);
                continue;
            }
            m = Regex.Match(line, @"^VCP\s+([0-9a-fA-F]{2})\s+C\s+(\d+)\s+(\d+)");
            if (m.Success) { r[int.Parse(m.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture)] = new VcpReading(int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture), int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture)); continue; }
            m = Regex.Match(line, @"^VCP\s+([0-9a-fA-F]{2})\s+SNC\s+x([0-9a-fA-F]+)");
            if (m.Success) r[int.Parse(m.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture)] = new VcpReading(int.Parse(m.Groups[2].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture), 0);
        }
        return r;
    }

    /// <summary>`ddcutil capabilities`: recurso (hex) → valores que o monitor aceita (vazio nos contínuos, como o brilho).</summary>
    public static Dictionary<int, List<int>> ParseDdcutilCapabilities(string text)
    {
        var r = new Dictionary<int, List<int>>();
        List<int>? cur = null;
        foreach (string raw in text.Split('\n'))
        {
            string line = raw.TrimEnd('\r');
            Match f = Regex.Match(line, @"^\s*Feature:\s*([0-9A-Fa-f]{2})\b");
            if (f.Success) { cur = r[int.Parse(f.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture)] = []; continue; }
            if (cur == null) continue;
            Match v = Regex.Match(line, @"^\s+([0-9A-Fa-f]{2}):\s");
            if (v.Success) cur.Add(int.Parse(v.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture));
        }
        return r;
    }

    // ---------- texto MCCS (Windows) ----------

    /// <summary>
    /// Texto de capacidades do monitor como o Windows entrega: "(prot(monitor)type(lcd)vcp(10 12 60(0F 11) D6(01 04))mccs_ver(2.2))".
    /// Devolve recurso → valores. Nunca lança: texto estragado dá o que deu para ler.
    /// </summary>
    public static Dictionary<int, List<int>> ParseMccsCapabilities(string? text)
    {
        var r = new Dictionary<int, List<int>>();
        if (string.IsNullOrEmpty(text)) return r;
        int at = text.IndexOf("vcp(", StringComparison.OrdinalIgnoreCase);
        if (at < 0) return r;
        int i = at + 4;
        ParseVcpList(text, ref i, r, top: true);
        return r;
    }

    static void ParseVcpList(string s, ref int i, Dictionary<int, List<int>> into, bool top)
    {
        while (i < s.Length)
        {
            char c = s[i];
            if (c == ')') { i++; return; }
            if (c == '(') { SkipGroup(s, ref i); continue; }   // grupo sem código na frente
            if (!Uri.IsHexDigit(c)) { i++; continue; }
            int start = i;
            while (i < s.Length && Uri.IsHexDigit(s[i])) i++;
            int code = int.Parse(s[start..i], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            var values = new List<int>();
            if (i < s.Length && s[i] == '(')
            {
                i++;
                var inner = new Dictionary<int, List<int>>();   // subrecursos entre parênteses dentro dos valores: só os valores do primeiro nível
                while (i < s.Length && s[i] != ')')
                {
                    if (s[i] == '(') { SkipGroup(s, ref i); continue; }
                    if (!Uri.IsHexDigit(s[i])) { i++; continue; }
                    int vs = i;
                    while (i < s.Length && Uri.IsHexDigit(s[i])) i++;
                    values.Add(int.Parse(s[vs..i], NumberStyles.HexNumber, CultureInfo.InvariantCulture));
                    if (i < s.Length && s[i] == '(') SkipGroup(s, ref i);
                }
                if (i < s.Length) i++;   // ')'
            }
            if (top) into[code] = values;
        }
    }

    static void SkipGroup(string s, ref int i)
    {
        int depth = 0;
        while (i < s.Length)
        {
            if (s[i] == '(') depth++;
            else if (s[i] == ')') { depth--; if (depth == 0) { i++; return; } }
            i++;
        }
    }
}
