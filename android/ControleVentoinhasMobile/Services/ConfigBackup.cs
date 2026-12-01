using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ControleVentoinhasMobile.Services;

/// <summary>Um backup guardado no celular.</summary>
public sealed record BackupItem(string Path, string PcId, string PcName, string? Os, string? Version, DateTime CreatedAt, int Profiles, long Bytes);

/// <summary>
/// Backup das configurações do PC (perfis, curvas, nomes, sensores, energia, RGB...) guardado no celular, sem
/// servidor pago: uma cópia por dia vai para a pasta do app (o backup do Android leva para a conta Google, cifrado
/// com o bloqueio de tela) e dá para exportar um arquivo cifrado com senha para o Google Drive ou onde quiser.
/// O pareamento dos celulares e a identidade do PC não entram (são de cada instalação).
/// </summary>
public static class ConfigBackup
{
    const string KAuto = "backup_auto", KLastPrefix = "backup_last_";
    const int KeepPerPc = 10;
    public const string FileKind = "backup-cifrado", Extension = ".centraldopc";
    static int _busy;

    public static bool AutoEnabled
    {
        get => Preferences.Get(KAuto, true);
        set => Preferences.Set(KAuto, value);
    }

    public static string Folder => Path.Combine(FileSystem.AppDataDirectory, "backups");

    /// <summary>A cada status: uma vez por dia por PC, guarda um backup sozinho (só se mudou algo).</summary>
    public static void OnStatus(StatusDto s)
    {
        if (!AutoEnabled || LiveService.Instance.Api is not { } api) return;
        string pc = PcKey();
        if (DateTime.Now - new DateTime(Preferences.Get(KLastPrefix + pc, 0L)) < TimeSpan.FromHours(20)) return;
        if (Interlocked.Exchange(ref _busy, 1) == 1) return;
        Preferences.Set(KLastPrefix + pc, DateTime.Now.Ticks);   // não tenta de novo a cada status, mesmo se falhar
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(20_000);   // deixa o app abrir em paz
                await SaveFromPcAsync(api, onlyIfChanged: true);
            }
            catch { }
            finally { Interlocked.Exchange(ref _busy, 0); }
        });
    }

    static string PcKey() => ConnectionStore.CurrentId ?? $"{ConnectionStore.Host}_{ConnectionStore.Port}";

    static string Safe(string s) => new(s.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_').ToArray());

    /// <summary>Busca a configuração do PC e guarda no celular. Devolve null se não mudou nada desde o último (onlyIfChanged).</summary>
    public static async Task<BackupItem?> SaveFromPcAsync(ApiClient api, bool onlyIfChanged = false)
    {
        var node = await api.GetAsync<JsonObject>("/api/backup");
        if (node["config"] is not JsonObject) throw new InvalidOperationException("O PC mandou um backup vazio.");
        string pcId = node["id"]?.GetValue<string>() is { Length: > 0 } id ? id : PcKey();
        string dir = Path.Combine(Folder, Safe(pcId));
        Directory.CreateDirectory(dir);
        string config = node["config"]!.ToJsonString();
        if (onlyIfChanged)
        {
            var last = List().FirstOrDefault(b => b.PcId == pcId);
            if (last != null && Read(last.Path)?["config"]?.ToJsonString() == config) return null;
        }
        string file = Path.Combine(dir, DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss") + ".json");
        await File.WriteAllTextAsync(file, node.ToJsonString());
        foreach (var old in Directory.GetFiles(dir, "*.json").OrderByDescending(f => f).Skip(KeepPerPc)) try { File.Delete(old); } catch { }
        return Describe(file);
    }

    public static JsonObject? Read(string path)
    {
        try { return JsonNode.Parse(File.ReadAllText(path)) as JsonObject; }
        catch { return null; }
    }

    static BackupItem? Describe(string path)
    {
        var n = Read(path);
        if (n?["config"] is not JsonObject) return null;
        DateTime.TryParse(n["createdAt"]?.GetValue<string>(), out var at);
        if (at == default) at = File.GetLastWriteTime(path);
        return new BackupItem(path, n["id"]?.GetValue<string>() ?? Path.GetFileName(Path.GetDirectoryName(path)) ?? "",
            n["name"]?.GetValue<string>() ?? "PC", n["os"]?.GetValue<string>(), n["version"]?.GetValue<string>(), at,
            n["profiles"]?.GetValue<int>() ?? 0, new FileInfo(path).Length);
    }

    /// <summary>Todos os backups do celular, o mais novo primeiro.</summary>
    public static List<BackupItem> List()
    {
        try
        {
            if (!Directory.Exists(Folder)) return new();
            return Directory.GetFiles(Folder, "*.json", SearchOption.AllDirectories).Select(Describe).OfType<BackupItem>()
                .OrderByDescending(b => b.CreatedAt).ToList();
        }
        catch { return new(); }
    }

    public static void Delete(BackupItem b) { try { File.Delete(b.Path); } catch { } }

    /// <summary>Manda o backup para o PC conectado. O PC grava e reabre sozinho.</summary>
    public static async Task<RestoreResultDto> RestoreAsync(ApiClient api, BackupItem b)
    {
        var n = Read(b.Path) ?? throw new InvalidOperationException("Não deu para ler esse backup.");
        var body = new JsonObject
        {
            ["config"] = n["config"]!.DeepClone(),
            ["from"] = $"{b.PcName} ({b.CreatedAt:dd/MM HH:mm})",
        };
        return await api.PostAsync<RestoreResultDto>("/api/backup/restore", body);
    }

    // ================= Arquivo cifrado (Google Drive, e-mail, pen drive...) =================

    /// <summary>Cria o arquivo cifrado com a senha (AES-256-GCM, chave por PBKDF2-SHA256) na pasta de cache e devolve o caminho.</summary>
    public static string Export(BackupItem b, string password)
    {
        byte[] plain = File.ReadAllBytes(b.Path);
        byte[] salt = RandomNumberGenerator.GetBytes(16), nonce = RandomNumberGenerator.GetBytes(12), tag = new byte[16];
        byte[] key = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, Iterations, HashAlgorithmName.SHA256, 32);
        byte[] cipher = new byte[plain.Length];
        using (var gcm = new AesGcm(key, 16)) gcm.Encrypt(nonce, plain, cipher, tag);
        var file = new JsonObject
        {
            ["app"] = "CentralDoPC",
            ["kind"] = FileKind,
            ["v"] = 1,
            ["name"] = b.PcName,
            ["os"] = b.Os,
            ["createdAt"] = b.CreatedAt.ToString("yyyy-MM-dd'T'HH:mm:ss"),
            ["kdf"] = "pbkdf2-sha256",
            ["iterations"] = Iterations,
            ["salt"] = Convert.ToBase64String(salt),
            ["nonce"] = Convert.ToBase64String(nonce),
            ["tag"] = Convert.ToBase64String(tag),
            ["data"] = Convert.ToBase64String(cipher),
        };
        string name = $"CentralDoPC-{Safe(b.PcName)}{(b.Os != null ? "-" + Safe(b.Os) : "")}-{b.CreatedAt:yyyy-MM-dd}{Extension}";
        string path = Path.Combine(FileSystem.CacheDirectory, name);
        File.WriteAllText(path, file.ToJsonString());
        return path;
    }

    const int Iterations = 210_000;

    /// <summary>true se o arquivo é um backup cifrado (precisa de senha).</summary>
    public static bool IsEncrypted(string text) =>
        JsonNode.Parse(text) is JsonObject o && o["kind"]?.GetValue<string>() == FileKind;

    /// <summary>Lê um arquivo de backup (cifrado com a senha, ou o .json simples) e guarda na lista do celular.</summary>
    public static BackupItem Import(string text, string? password)
    {
        var o = JsonNode.Parse(text) as JsonObject ?? throw new InvalidOperationException("Esse arquivo não é um backup da Central do PC.");
        byte[] plain;
        if (o["kind"]?.GetValue<string>() == FileKind)
        {
            byte[] salt = Convert.FromBase64String(o["salt"]!.GetValue<string>()), nonce = Convert.FromBase64String(o["nonce"]!.GetValue<string>()),
                tag = Convert.FromBase64String(o["tag"]!.GetValue<string>()), cipher = Convert.FromBase64String(o["data"]!.GetValue<string>());
            int it = o["iterations"]?.GetValue<int>() ?? Iterations;
            byte[] key = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password ?? ""), salt, it, HashAlgorithmName.SHA256, 32);
            plain = new byte[cipher.Length];
            try { using var gcm = new AesGcm(key, 16); gcm.Decrypt(nonce, cipher, tag, plain); }
            catch (CryptographicException) { throw new InvalidOperationException("Senha errada (ou o arquivo foi alterado)."); }
        }
        else if (o["config"] is JsonObject) plain = Encoding.UTF8.GetBytes(text);   // backup simples (.json)
        else if (o["Profiles"] is JsonArray)
        {
            // config.json exportado no próprio PC (Configurações → Backup → Exportar)
            plain = Encoding.UTF8.GetBytes(new JsonObject
            {
                ["app"] = "ControleVentoinhas", ["kind"] = "backup", ["name"] = "Arquivo do PC", ["id"] = "arquivo",
                ["createdAt"] = DateTime.Now.ToString("yyyy-MM-dd'T'HH:mm:ss"), ["profiles"] = ((JsonArray)o["Profiles"]!).Count, ["config"] = o.DeepClone(),
            }.ToJsonString());
        }
        else throw new InvalidOperationException("Esse arquivo não é um backup da Central do PC.");

        var inner = JsonNode.Parse(plain) as JsonObject;
        if (inner?["config"] is not JsonObject) throw new InvalidOperationException("Esse arquivo não é um backup da Central do PC.");
        string id = inner["id"]?.GetValue<string>() is { Length: > 0 } i ? i : "importado";
        string dir = Path.Combine(Folder, Safe(id));
        Directory.CreateDirectory(dir);
        DateTime.TryParse(inner["createdAt"]?.GetValue<string>(), out var at);
        string file = Path.Combine(dir, (at == default ? DateTime.Now : at).ToString("yyyy-MM-dd_HH-mm-ss") + ".json");
        File.WriteAllBytes(file, plain);
        return Describe(file) ?? throw new InvalidOperationException("Esse arquivo não é um backup da Central do PC.");
    }
}
