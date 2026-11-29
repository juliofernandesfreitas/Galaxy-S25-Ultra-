using System.Text.Json.Nodes;

namespace ControleVentoinhasMobile.Services;

/// <summary>
/// Versões do app publicadas nos Releases do GitHub: tag celular-vX.Y.Z com os arquivos
/// CentralDoPC.apk e CentralDoPC.apk.json. Os releases do PC (vX.Y.Z) ficam de fora.
/// </summary>
public static class CloudRelease
{
    public const string Repo = "juliofernandesfreitas/Galaxy-S25-Ultra-";
    public const string TagPrefix = "celular-v";
    public const string ApkAsset = "CentralDoPC.apk", InfoAsset = "CentralDoPC.apk.json";

    public static string ListUrl => $"https://api.github.com/repos/{Repo}/releases?per_page=30";

    /// <summary>Plano B sem a API do GitHub (que tem limite de 60 consultas por hora por casa, dividido com o PC):
    /// o .json da versão que está na main e os arquivos do release dessa versão.</summary>
    public static string RawInfoUrl => $"https://raw.githubusercontent.com/{Repo}/main/ControleVentoinhas/app-celular/{InfoAsset}";
    public static string RawNotesUrl => $"https://raw.githubusercontent.com/{Repo}/main/ControleVentoinhas/app-celular/NOVIDADES.md";
    public static string FileUrl(string versionName, string file) => $"https://github.com/{Repo}/releases/download/{TagPrefix}{versionName}/{file}";

    public sealed record Found(string Tag, string ApkUrl, string InfoUrl, long Size, string? Notes);

    /// <summary>O release do celular mais novo da lista (a API devolve do mais novo para o mais antigo).
    /// Ignora rascunhos, pré-versões, os releases do PC e releases sem os dois arquivos.</summary>
    public static Found? Pick(string releasesJson)
    {
        if (JsonNode.Parse(releasesJson) is not JsonArray list) return null;
        foreach (var node in list)
        {
            if (node is not JsonObject r || Bool(r["draft"]) || Bool(r["prerelease"])) continue;
            var tag = Str(r["tag_name"]);
            if (tag == null || !tag.StartsWith(TagPrefix, StringComparison.OrdinalIgnoreCase)) continue;
            string? apk = null, info = null;
            long size = 0;
            if (r["assets"] is JsonArray assets)
                foreach (var a in assets.OfType<JsonObject>())
                {
                    var name = Str(a["name"]);
                    if (string.Equals(name, ApkAsset, StringComparison.OrdinalIgnoreCase))
                    {
                        apk = Str(a["browser_download_url"]);
                        size = Long(a["size"]);
                    }
                    else if (string.Equals(name, InfoAsset, StringComparison.OrdinalIgnoreCase))
                        info = Str(a["browser_download_url"]);
                }
            if (apk != null && info != null) return new Found(tag, apk, info, size, Str(r["body"]));
        }
        return null;
    }

    /// <summary>As primeiras linhas das notas do release, sem marcação, para mostrar no cartão.</summary>
    public static string? ShortNotes(string? body, int maxLines = 4)
    {
        if (string.IsNullOrWhiteSpace(body)) return null;
        var lines = body.Replace("\r", "").Split('\n')
            .Select(l => l.Trim().TrimStart('#', '-', '*', ' ').Replace("**", ""))
            .Where(l => l.Length > 0)
            .Take(maxLines);
        var text = string.Join("\n", lines);
        return text.Length == 0 ? null : text;
    }

    static bool Bool(JsonNode? n) => n is JsonValue v && v.TryGetValue<bool>(out var b) && b;
    static string? Str(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
    static long Long(JsonNode? n) => n is JsonValue v && v.TryGetValue<long>(out var l) ? l : 0;
}
