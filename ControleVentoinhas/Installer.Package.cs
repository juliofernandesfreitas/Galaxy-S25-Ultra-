using System.Diagnostics;
using System.Security.Cryptography;

namespace ControleVentoinhas;

public static partial class Installer
{
    internal const string Manifest = "integridade.sha256";
    static readonly string[] Payload = [ExeName, .. Companions];
    static readonly string[] Managed = [.. Payload, Manifest, VersionFile];
    static string PreviousDir => Path.Combine(InstallDir, "anterior");
    public static bool CanRollback => File.Exists(Path.Combine(PreviousDir, Manifest));

    static string Hash(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    internal static void WriteManifest(string folder)
    {
        var lines = Payload.Where(name => File.Exists(Path.Combine(folder, name)))
            .Select(name => $"{Hash(Path.Combine(folder, name))}  {name}");
        File.WriteAllLines(Path.Combine(folder, Manifest), lines);
    }

    internal static Version Verify(string folder, Version? expected = null)
    {
        VerifyFiles(folder);
        var info = FileVersionInfo.GetVersionInfo(Path.Combine(folder, ExeName));
        var version = new Version(info.FileMajorPart, info.FileMinorPart, info.FileBuildPart);
        if (info.ProductName != AppName || version.Major < 1 || (expected != null && version != Norm(expected)))
            throw new InvalidDataException("Produto ou versão incorreta.");
        return version;
    }

    /// <summary>Só o manifesto e o SHA-256 de cada arquivo (não pergunta a versão ao Windows).</summary>
    static void VerifyFiles(string folder)
    {
        string manifest = Path.Combine(folder, Manifest);
        if (!File.Exists(manifest) || new FileInfo(manifest).Length > 2048) throw new InvalidDataException("Manifesto ausente ou inválido.");
        var hashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in File.ReadAllLines(manifest))
        {
            if (line.Length < 67 || line[64..66] != "  " || !Payload.Contains(line[66..]) || !hashes.TryAdd(line[66..], line[..64]))
                throw new InvalidDataException("Manifesto inválido.");
        }
        if (!hashes.ContainsKey(ExeName) || !hashes.ContainsKey(Companions[0]) ||
            hashes.ContainsKey(Companions[1]) != hashes.ContainsKey(Companions[2]))
            throw new InvalidDataException("Pacote incompleto.");
        foreach (string name in Payload)
        {
            string path = Path.Combine(folder, name);
            if (!hashes.TryGetValue(name, out string? hash) && !File.Exists(path)) continue;
            if (!File.Exists(path) || new FileInfo(path).Length == 0 || !Hash(path).Equals(hash, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Falha de integridade em {name}.");
        }
    }

    // Trabalha na mesma unidade da instalação. O backup verificado fica disponível
    // mesmo que a nova versão falhe antes de abrir sua primeira janela.
    internal static Version Deploy(string source, string destination, Version? expected, bool savePrevious = true)
    {
        Directory.CreateDirectory(destination);
        string work = Path.Combine(destination, ".troca-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        string incoming = Directory.CreateDirectory(Path.Combine(work, "nova")).FullName;
        string saved = Directory.CreateDirectory(Path.Combine(work, "originais")).FullName;
        var changed = new List<string>();
        bool keepWork = false;
        try
        {
            foreach (var name in Payload.Append(Manifest))
            {
                string path = Path.Combine(source, name);
                if (File.Exists(path)) File.Copy(path, Path.Combine(incoming, name));
            }
            Version version = Verify(incoming, expected);
            File.WriteAllText(Path.Combine(incoming, VersionFile), version.ToString());

            if (savePrevious && File.Exists(Path.Combine(destination, ExeName)))
            {
                string backup = Directory.CreateDirectory(Path.Combine(work, "backup")).FullName;
                foreach (var name in Managed)
                {
                    string original = Path.Combine(destination, name);
                    if (File.Exists(original)) File.Copy(original, Path.Combine(backup, name));
                }
                // 3.28.0 e anteriores foram distribuídas sem manifesto.
                if (!File.Exists(Path.Combine(backup, Manifest))) WriteManifest(backup);
                bool valid = true;
                try { Verify(backup); }
                catch (InvalidDataException ex) { valid = false; StartupLog.Error("backup.invalido", ex); }
                if (valid)
                {
                    string previous = Path.Combine(destination, "anterior");
                    if (Directory.Exists(previous)) Directory.Move(previous, Path.Combine(work, "antigo"));
                    Directory.Move(backup, previous);
                }
            }
            foreach (string name in Managed.OrderBy(n => n == ExeName))
            {
                string to = Path.Combine(destination, name);
                string next = Path.Combine(incoming, name);
                if (File.Exists(to)) File.Move(to, Path.Combine(saved, name));
                changed.Add(name);
                if (File.Exists(next)) File.Move(next, to);
            }
            // Só os hashes: o exe antigo ainda está rodando deste mesmo caminho e o Windows responderia a versão dele.
            // A versão nova já foi conferida acima, em "incoming".
            VerifyFiles(destination);
            return version;
        }
        catch
        {
            foreach (var name in changed.AsEnumerable().Reverse())
            {
                try
                {
                    string to = Path.Combine(destination, name);
                    string old = Path.Combine(saved, name);
                    if (File.Exists(old)) File.Move(old, to, true);
                    else File.Delete(to);
                }
                catch (Exception ex) { keepWork = true; StartupLog.Error("reversao.automatica", ex); }
            }
            throw;
        }
        finally
        {
            if (!keepWork) try { Directory.Delete(work, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    public static void Rollback()
    {
        Version v = Deploy(PreviousDir, InstallDir, null, savePrevious: false);
        if (File.Exists(StageReady)) File.Delete(StageReady);
        Register(v.ToString());
    }
}
