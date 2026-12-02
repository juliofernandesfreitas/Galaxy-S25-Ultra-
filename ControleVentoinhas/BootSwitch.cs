using System.Text.RegularExpressions;

namespace ControleVentoinhas;

// =====================================================================================
//  Reiniciar no outro sistema (3.26.0): Windows <-> Linux pelo BootNext do UEFI, só para a próxima
//  inicialização (a ordem permanente de boot não muda). Esta parte é comum aos dois sistemas: modelo,
//  leitura dos textos do bcdedit e do efibootmgr e escolha da entrada. A leitura real e o "armar"
//  ficam em BootSwitch.Windows.cs e linux/Servico/Plataforma/BootSwitchLinux.cs.
// =====================================================================================

/// <summary>Uma entrada do firmware UEFI. Id: "{GUID}" no Windows (bcdedit) ou "0003" no Linux (efibootmgr).</summary>
public sealed record BootEntry(string Id, string Name);

/// <param name="Os">"windows" ou "linux": o sistema que está rodando agora.</param>
/// <param name="Target">O sistema para onde o botão reinicia ("linux" ou "windows").</param>
/// <param name="Entry">A entrada que vai ser usada (null = não dá para reiniciar; veja Reason).</param>
/// <param name="Auto">A entrada foi achada sozinha (false = escolhida pelo usuário).</param>
/// <param name="BitLocker">Só no Windows: "on", "off" ou "unknown".</param>
public sealed record BootState(string Os, string Target, string TargetLabel, bool Available, string? Reason,
    BootEntry? Entry, bool Auto, List<BootEntry> Entries, string? BitLocker);

/// <summary>Preferência guardada no config.json: a entrada escolhida na mão (null = achar sozinho).</summary>
public class BootSwitchPrefs
{
    public string? Entry { get; set; }
}

public static partial class BootSwitch
{
    static readonly Regex GuidId = new(@"^\{[0-9a-fA-F]{8}(-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12}\}$", RegexOptions.Compiled);
    static readonly Regex HexId = new(@"^[0-9A-Fa-f]{4}$", RegexOptions.Compiled);

    public static bool IsGuid(string? s) => s != null && GuidId.IsMatch(s);
    public static bool IsHex(string? s) => s != null && HexId.IsMatch(s);
    /// <summary>Id aceito em qualquer dos dois sistemas (vai para a linha de comando: nada além disso).</summary>
    public static bool ValidId(string? s) => IsGuid(s) || IsHex(s);

    public static string OsKey => OperatingSystem.IsWindows() ? "windows" : "linux";

    // ---------- bcdedit /enum firmware ----------

    /// <summary>
    /// Entradas de firmware do `bcdedit /enum firmware`, em qualquer idioma do Windows ("identifier"/"identificador",
    /// "description"/"descrição"): blocos separados por linha em branco; só as que têm identificador em GUID.
    /// </summary>
    public static List<BootEntry> ParseBcd(string text)
    {
        var list = new List<BootEntry>();
        foreach (var block in Regex.Split(text.Replace("\r", ""), @"\n\s*\n"))
        {
            string? id = null, name = null;
            foreach (var line in block.Split('\n'))
            {
                if (line.Length == 0 || char.IsWhiteSpace(line[0])) continue;   // continuação da linha de cima
                var m = Regex.Match(line, @"^(\S+)\s+(.+?)\s*$");
                if (!m.Success) continue;
                string key = m.Groups[1].Value.ToLowerInvariant(), val = m.Groups[2].Value;
                if (key.StartsWith("identif", StringComparison.Ordinal) && id == null) id = val;
                else if (key.StartsWith("descri", StringComparison.Ordinal) && name == null) name = val;
            }
            if (id != null && IsGuid(id)) list.Add(new BootEntry(id.ToLowerInvariant(), name ?? "(sem nome)"));
        }
        return list;
    }

    // ---------- efibootmgr ----------

    /// <summary>Entradas "Boot0003* Debian	HD(...)" do `efibootmgr`: o nome é o texto antes do primeiro TAB.</summary>
    public static List<BootEntry> ParseEfi(string text)
    {
        var list = new List<BootEntry>();
        foreach (var line in text.Replace("\r", "").Split('\n'))
        {
            var m = Regex.Match(line, @"^Boot([0-9A-Fa-f]{4})\*?\s+(.*)$");
            if (!m.Success) continue;
            string name = m.Groups[2].Value.Split('\t')[0].Trim();
            list.Add(new BootEntry(m.Groups[1].Value.ToUpperInvariant(), name.Length > 0 ? name : "(sem nome)"));
        }
        return list;
    }

    /// <summary>Número do `BootNext: 0003` do efibootmgr (null = não tem BootNext).</summary>
    public static string? ParseBootNext(string text)
    {
        var m = Regex.Match(text, @"^BootNext:\s*([0-9A-Fa-f]{4})\s*$", RegexOptions.Multiline);
        return m.Success ? m.Groups[1].Value.ToUpperInvariant() : null;
    }

    // ---------- Escolha da entrada ----------

    static bool Is(BootEntry e, string word) => e.Name.Contains(word, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Monta o estado. Windows: o alvo é o Linux (a entrada "Debian", senão "GRUB", senão "Linux"; só se UMA casar).
    /// Linux: o alvo é o "Windows Boot Manager". Se mais de uma casar, não adivinha: Reason pede a escolha na mão.
    /// `chosen` (a escolha do usuário) vence quando existe na lista.
    /// </summary>
    public static BootState Build(string os, List<BootEntry> entries, string? chosen, string? bitlocker, string? error)
    {
        bool win = os == "windows";
        string target = win ? "linux" : "windows";
        string label = win ? "Linux" : "Windows";
        // O que dá para escolher: no Windows tudo, menos o próprio Windows; no Linux, todas as entradas
        var pick = win ? entries.Where(e => !Is(e, "windows")).ToList() : entries.ToList();

        if (error != null) return new BootState(os, target, label, false, error, null, true, pick, bitlocker);
        if (pick.Count == 0)
            return new BootState(os, target, label, false,
                win ? "O firmware não tem nenhuma outra entrada de boot. Instale o Debian em modo UEFI." : "Não achei nenhuma entrada de boot no firmware (efibootmgr).",
                null, true, pick, bitlocker);

        if (chosen != null && pick.FirstOrDefault(e => e.Id.Equals(chosen, StringComparison.OrdinalIgnoreCase)) is { } mine)
            return new BootState(os, target, TargetName(win, mine), true, null, mine, false, pick, bitlocker);

        BootEntry? found = null;
        bool ambiguous = false;
        string names = "";
        foreach (var word in win ? new[] { "debian", "grub", "linux" } : new[] { "windows boot manager", "windows" })
        {
            var hits = pick.Where(e => Is(e, word)).ToList();
            if (hits.Count == 1) { found = hits[0]; break; }
            if (hits.Count > 1)
            {
                // Desempate: só uma com o nome exatamente igual à palavra ("debian" x "Debian GNU/Linux")
                var exact = hits.Where(e => e.Name.Trim().Equals(word, StringComparison.OrdinalIgnoreCase)).ToList();
                if (exact.Count == 1) { found = exact[0]; break; }
                // Cópias: todas com o mesmo nome (ex.: Debian reinstalado deixa duas "debian"). Vale a primeira, que o firmware tenta antes
                if (hits.Select(e => e.Name.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Count() == 1) { found = hits[0]; break; }
                ambiguous = true; names = string.Join(", ", hits.Select(e => $"\"{e.Name}\""));
                break;
            }
        }
        if (found != null)
            return new BootState(os, target, TargetName(win, found), true, null, found, true, pick, bitlocker);
        return new BootState(os, target, label, false, ambiguous
            ? $"Achei mais de uma entrada que pode ser o {label} ({names}). Escolha a certa em Configurações do PC."
            : $"Não achei a entrada do {label} no firmware. Escolha uma em Configurações.", null, true, pick, bitlocker);
    }

    /// <summary>Nome para a tela ("Debian", "Windows"): no Windows usa o nome da entrada achada.</summary>
    static string TargetName(bool win, BootEntry e) => win ? (e.Name.Length is > 0 and <= 40 ? Capitalize(e.Name) : "Linux") : "Windows";

    static string Capitalize(string s) => char.ToUpperInvariant(s[0]) + s[1..];
}
