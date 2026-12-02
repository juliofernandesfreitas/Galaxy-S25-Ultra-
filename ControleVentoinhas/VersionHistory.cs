using System.Text.Json;

namespace ControleVentoinhas;

// =====================================================================================
//  Histórico de versões (programa do PC, aplicativo e relógio), comum ao Windows, ao Linux e ao celular.
//  Os dados vêm de Versoes.json: uma cópia vai dentro do programa (recurso "Versoes.json") e, quando há
//  internet, a da main do GitHub substitui a de dentro se for mais nova (mostra versões que saíram depois).
//  Leitura com JsonDocument (sem reflexão: funciona no AOT do celular).
// =====================================================================================

public sealed record VersionEntry(string Version, DateTime Date, string Title, IReadOnlyList<string> Added, IReadOnlyList<string> Changed, IReadOnlyList<string> Fixed);

public sealed record VersionProduct(string Id, string Name, string Sub, IReadOnlyList<VersionEntry> Versions);

public sealed class VersionHistory
{
    public const string ResourceName = "Versoes.json";
    public const string OnlineUrl = "https://raw.githubusercontent.com/juliofernandesfreitas/Galaxy-S25-Ultra-/main/ControleVentoinhas/Versoes.json";

    public IReadOnlyList<VersionProduct> Products { get; }
    /// <summary>Veio da internet (mais nova que a cópia de dentro do programa).</summary>
    public bool Online { get; init; }

    VersionHistory(IReadOnlyList<VersionProduct> products) { Products = products; }

    public VersionProduct? Find(string id) => Products.FirstOrDefault(p => p.Id == id);

    /// <summary>Quantas versões ao todo (serve para escolher a lista mais completa).</summary>
    public int Count => Products.Sum(p => p.Versions.Count);

    public static VersionHistory Parse(string json)
    {
        using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        var list = new List<VersionProduct>();
        foreach (var p in doc.RootElement.GetProperty("produtos").EnumerateArray())
        {
            var vs = new List<VersionEntry>();
            foreach (var v in p.GetProperty("versoes").EnumerateArray())
            {
                DateTime.TryParse(Str(v, "data"), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var d);
                vs.Add(new VersionEntry(Str(v, "v"), d, Str(v, "titulo"), Arr(v, "novo"), Arr(v, "mudou"), Arr(v, "corrigido")));
            }
            // Mais nova em cima, mesmo que alguém ponha fora de ordem no arquivo
            vs.Sort((a, b) => Compare(b.Version, a.Version));
            list.Add(new VersionProduct(Str(p, "id"), Str(p, "nome"), Str(p, "sub"), vs));
        }
        return new VersionHistory(list);
    }

    static string Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    static IReadOnlyList<string> Arr(JsonElement e, string name)
    {
        if (!e.TryGetProperty(name, out var v) || v.ValueKind != JsonValueKind.Array) return Array.Empty<string>();
        var l = new List<string>();
        foreach (var x in v.EnumerateArray()) if (x.ValueKind == JsonValueKind.String && x.GetString() is { Length: > 0 } s) l.Add(s);
        return l;
    }

    /// <summary>Compara "3.5.10" com "3.5.9" número a número ("2.9" = "2.9.0").</summary>
    public static int Compare(string a, string b)
    {
        var pa = a.Split('.'); var pb = b.Split('.');
        for (int i = 0; i < Math.Max(pa.Length, pb.Length); i++)
        {
            int x = i < pa.Length && int.TryParse(pa[i], out var n1) ? n1 : 0;
            int y = i < pb.Length && int.TryParse(pb[i], out var n2) ? n2 : 0;
            if (x != y) return x.CompareTo(y);
        }
        return 0;
    }

    public static bool Same(string a, string b) => Compare(a, b) == 0;

    /// <summary>A cópia que vai dentro do programa (recurso embutido no assembly que tem esta classe).</summary>
    public static VersionHistory LoadBuiltIn()
    {
        var asm = typeof(VersionHistory).Assembly;
        using var s = asm.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException("Versoes.json não foi embutido no programa");
        using var r = new StreamReader(s);
        return Parse(r.ReadToEnd());
    }

    /// <summary>
    /// Melhor lista disponível: a da internet (ou a guardada da última vez em <paramref name="cacheFile"/>) se tiver
    /// mais versões que a de dentro; senão a de dentro. Nunca lança: sem internet fica a de dentro.
    /// </summary>
    public static async Task<VersionHistory> LoadBestAsync(VersionHistory builtIn, string? cacheFile, HttpClient? http = null, CancellationToken ct = default)
    {
        var best = builtIn;
        try
        {
            if (cacheFile != null && File.Exists(cacheFile))
            {
                var c = Parse(await File.ReadAllTextAsync(cacheFile, ct));
                if (c.Count > best.Count) best = new VersionHistory(c.Products) { Online = true };
            }
        }
        catch { }
        try
        {
            var own = http == null;
            http ??= new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
            try
            {
                var json = await http.GetStringAsync(OnlineUrl, ct);
                var net = Parse(json);
                if (net.Count >= builtIn.Count && net.Count >= best.Count)
                {
                    best = new VersionHistory(net.Products) { Online = net.Count > builtIn.Count };
                    if (cacheFile != null)
                    {
                        try { Directory.CreateDirectory(Path.GetDirectoryName(cacheFile)!); await File.WriteAllTextAsync(cacheFile, json, ct); } catch { }
                    }
                }
            }
            finally { if (own) http.Dispose(); }
        }
        catch { }
        return best;
    }

    static readonly string[] Months = { "jan", "fev", "mar", "abr", "mai", "jun", "jul", "ago", "set", "out", "nov", "dez" };

    /// <summary>"1 dez 2026".</summary>
    public static string DateText(DateTime d) => d == default ? "" : $"{d.Day} {Months[d.Month - 1]} {d.Year}";
}
