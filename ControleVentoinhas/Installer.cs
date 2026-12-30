using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace ControleVentoinhas;

/// <summary>Preferências da instalação e da atualização automática.</summary>
public class UpdatePrefs
{
    /// <summary>Procura versão nova sozinho e deixa pronta para instalar.</summary>
    public bool Auto { get; set; } = true;
    public DateTime? LastCheck { get; set; }
    /// <summary>Já perguntou se quer instalar no PC (para não perguntar toda vez que abrir o zip).</summary>
    public bool InstallAsked { get; set; }
}

/// <summary>
/// Instalação de verdade: copia o programa para "Arquivos de Programas\Central do PC" (só administrador
/// consegue mexer lá, então nenhum outro programa troca o exe que abre com o Windows), cria os atalhos e
/// aparece em "Aplicativos instalados" do Windows, com desinstalação.
/// </summary>
public static partial class Installer
{
    public const string AppName = "Central do PC";
    public const string ExeName = "CentralDoPC.exe";
    const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\CentralDoPC";
    const string VersionFile = "versao.txt";
    /// <summary>Arquivos que vão junto com o exe (os que existirem): a fonte do PDF e o app do celular.</summary>
    static readonly string[] Companions = { "QuestPDF.Fonts.Lato.br", "CentralDoPC.apk", "CentralDoPC.apk.json" };

    public static string InstallDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), AppName);
    public static string InstalledExe => Path.Combine(InstallDir, ExeName);
    static string CurrentExe => Environment.ProcessPath ?? Application.ExecutablePath;

    /// <summary>Este programa está rodando da pasta instalada.</summary>
    public static bool IsInstalled => SameDir(Path.GetDirectoryName(CurrentExe), InstallDir);

    static bool SameDir(string? a, string b)
    {
        try { return a != null && string.Equals(Path.GetFullPath(a).TrimEnd('\\'), Path.GetFullPath(b).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase); }
        catch { return false; }
    }

    public static Version Current => Norm(Version.TryParse(AppInfo.Version, out var v) ? v : new Version(0, 0));

    /// <summary>
    /// "3.6" e "3.6.0" são a mesma versão. Sem isto o .NET acha 3.6 menor que 3.6.0 (campo vazio = -1)
    /// e o programa baixava a mesma versão sem parar.
    /// </summary>
    static Version Norm(Version v) => new(v.Major, v.Minor, Math.Max(0, v.Build));

    /// <summary>Versão que está instalada (null = não instalada).</summary>
    public static Version? InstalledVersion()
    {
        try
        {
            if (!File.Exists(InstalledExe)) return null;
            string f = Path.Combine(InstallDir, VersionFile);
            return File.Exists(f) && Version.TryParse(File.ReadAllText(f).Trim(), out var v) ? Norm(v) : new Version(0, 0, 0);
        }
        catch { return null; }
    }

    /// <summary>Copia este programa (e os arquivos que vão junto) para a pasta de instalação, cria os atalhos e o desinstalador.</summary>
    public static void Install()
    {
        if (IsInstalled) throw new InvalidOperationException("Para reparar, use uma cópia íntegra extraída do ZIP.");
        Deploy(Path.GetDirectoryName(CurrentExe)!, InstallDir, Current);
        if (File.Exists(StageReady)) File.Delete(StageReady);
        Register(AppInfo.Version);
    }

    /// <summary>Atalhos no Menu Iniciar e na Área de Trabalho, e a entrada em "Aplicativos instalados".</summary>
    static void Register(string version)
    {
        try { Shortcut(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), AppName + ".lnk")); } catch { }
        try { Shortcut(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), AppName + ".lnk")); } catch { }
        try
        {
            using var k = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64).CreateSubKey(UninstallKey);
            k.SetValue("DisplayName", AppName);
            k.SetValue("DisplayVersion", version);
            k.SetValue("Publisher", AppName);
            k.SetValue("DisplayIcon", InstalledExe + ",0");
            k.SetValue("InstallLocation", InstallDir);
            k.SetValue("UninstallString", $"\"{InstalledExe}\" --desinstalar");
            k.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd"));
            k.SetValue("NoModify", 1, RegistryValueKind.DWord);
            k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
            long kb = 0;
            foreach (var f in Directory.GetFiles(InstallDir)) kb += new FileInfo(f).Length / 1024;
            k.SetValue("EstimatedSize", (int)Math.Min(kb, int.MaxValue), RegistryValueKind.DWord);
        }
        catch (Exception ex) { StartupLog.Error("registro.instalacao", ex); throw; }
    }

    static void Shortcut(string lnk)
    {
        var type = Type.GetTypeFromProgID("WScript.Shell");
        if (type == null) return;
        dynamic shell = Activator.CreateInstance(type)!;
        try
        {
            dynamic sc = shell.CreateShortcut(lnk);
            sc.TargetPath = InstalledExe;
            sc.WorkingDirectory = InstallDir;
            sc.Description = "Ventoinhas, temperaturas, energia e o celular";
            sc.IconLocation = InstalledExe + ",0";
            sc.Save();
            Marshal.FinalReleaseComObject(sc);
        }
        finally { Marshal.FinalReleaseComObject(shell); }
    }

    [StructLayout(LayoutKind.Sequential)] struct LastInput { public uint Size; public uint Time; }
    [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref LastInput li);

    /// <summary>Há quanto tempo ninguém mexe no mouse nem no teclado.</summary>
    public static TimeSpan UserIdle()
    {
        var li = new LastInput { Size = (uint)Marshal.SizeOf<LastInput>() };
        return GetLastInputInfo(ref li) ? TimeSpan.FromMilliseconds(unchecked((uint)Environment.TickCount - li.Time)) : TimeSpan.Zero;
    }

    /// <summary>Abre o exe instalado (o atual espera fechar) com os mesmos argumentos.</summary>
    public static void StartInstalled(IEnumerable<string> args)
    {
        var list = args.Where(a => a != "--reiniciar").Prepend("--reiniciar").Select(a => a.Contains(' ') ? $"\"{a}\"" : a);
        Process.Start(new ProcessStartInfo(InstalledExe, string.Join(' ', list)) { UseShellExecute = false, WorkingDirectory = InstallDir });
    }

    /// <summary>
    /// 3.31.3: a troca não pode ser feita pelo exe que está sendo trocado. Depois de renomeado, ele não consegue mais
    /// carregar nenhum pedaço de si mesmo que ainda não usou (os logs do Júlio: FileNotFoundException em Register,
    /// Process.Start e Recovery.RestartSafe), então a troca e a reversão falhavam e voltava a versão antiga.
    /// Aqui o exe baixado (que roda de "atualizacao\arquivos") faz a troca por cima do instalado, que já saiu.
    /// false = não deu para delegar (o caminho antigo, dentro do próprio exe, continua valendo).
    /// </summary>
    public static bool TryDelegateUpdate(IEnumerable<string> args)
    {
        if (!IsInstalled || Pending() == null) return false;
        try
        {
            var list = args.Where(a => a != "--reiniciar" && a != "--aplicar-atualizacao").Prepend("--aplicar-atualizacao").Prepend("--reiniciar")
                .Select(a => a.Contains(' ') ? $"\"{a}\"" : a);
            Process.Start(new ProcessStartInfo(Path.Combine(StageFiles, ExeName), string.Join(' ', list)) { UseShellExecute = false, WorkingDirectory = StageFiles });
            return true;
        }
        catch (Exception ex) { StartupLog.Error("atualizacao.delegar", ex); return false; }
    }

    /// <summary>Roda no exe baixado (3.31.3+): põe a si mesmo e os arquivos da pasta no lugar do instalado e abre o instalado.</summary>
    /// <returns>0 = trocou e abriu; 1 = não trocou (abre a versão que já estava instalada, se der); 2 = trocou mas não conseguiu abrir.</returns>
    public static int ApplyFromStage(IEnumerable<string> args)
    {
        string source = Path.GetDirectoryName(CurrentExe)!;
        try
        {
            Deploy(source, InstallDir, Current);
            try { if (File.Exists(StageReady)) File.Delete(StageReady); } catch { }
            try { Register(Current.ToString()); } catch { }
        }
        catch (Exception ex)
        {
            StartupLog.Error("atualizacao.aplicar", ex);
            try { Directory.Delete(StageDir, true); } catch { }
            // Não trocou: abre a versão que já estava instalada para o PC não ficar sem a Central.
            return 1;
        }
        return TryStartUpdated(args.Where(a => a != "--aplicar-atualizacao").Append("--atualizado")) ? 0 : 2;
    }

    /// <summary>Apaga a pasta "atualizacao" que sobrou (o exe baixado não consegue apagar a própria pasta enquanto roda).</summary>
    public static void CleanStaleStage()
    {
        try { if (IsInstalled && Pending() == null && Directory.Exists(StageDir)) Directory.Delete(StageDir, true); } catch { }
    }

    /// <summary>
    /// Abre a versão recém-instalada. Tenta o caminho normal e depois o shell; cada erro entra no log com a mensagem.
    /// Só desfaz a troca (Rollback) se o exe novo não existe mais. true = abriu.
    /// </summary>
    public static bool TryStartUpdated(IEnumerable<string> args)
    {
        try { StartInstalled(args); return true; }
        catch (Exception ex) { StartupLog.Error("atualizacao.abrir", ex); }
        try
        {
            var list = args.Where(a => a != "--reiniciar").Prepend("--reiniciar").Select(a => a.Contains(' ') ? $"\"{a}\"" : a);
            Process.Start(new ProcessStartInfo(InstalledExe, string.Join(' ', list)) { UseShellExecute = true, WorkingDirectory = InstallDir });
            return true;
        }
        catch (Exception ex) { StartupLog.Error("atualizacao.abrir.shell", ex); }
        bool intact = false;
        try { intact = File.Exists(InstalledExe) && new FileInfo(InstalledExe).Length > 0; } catch { }
        if (!intact)
        {
            try { Rollback(); StartInstalled(args); return true; }
            catch (Exception ex) { StartupLog.Error("atualizacao.reverter", ex); }
        }
        return false;
    }

    /// <summary>"Aplicativos instalados → Desinstalar": tira os atalhos, a inicialização com o Windows, o firewall e a pasta.</summary>
    public static void Uninstall()
    {
        if (MessageBox.Show("Desinstalar a Central do PC?\n\nOs perfis e ajustes ficam guardados (se instalar de novo, eles voltam).",
                AppName, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        try { if (Autostart.IsEnabled()) Autostart.Disable(); } catch { }
        try { if (PreLogin.IsEnabled()) PreLogin.Disable(); } catch { }
        RemoteServer.CloseFirewall();
        foreach (var lnk in new[]
                 {
                     Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), AppName + ".lnk"),
                     Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), AppName + ".lnk"),
                 })
            try { File.Delete(lnk); } catch { }
        try { RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64).DeleteSubKeyTree(UninstallKey, false); } catch { }
        // Remover apenas os arquivos do produto. O Windows pode manter o executável em uso.
        string dir = InstallDir;
        bool reboot = false;
        if (Directory.Exists(dir))
        {
            foreach (string sub in new[] { StageDir, PreviousDir, Path.Combine(InstallDir, "janela-nova"), Path.Combine(InstallDir, "janela-nova-baixando"), Path.Combine(InstallDir, "janela-nova-velho") })
                if (Directory.Exists(sub)) Directory.Delete(sub, true);
            foreach (string name in Managed)
            {
                string path = Path.Combine(dir, name);
                if (!File.Exists(path)) continue;
                try { File.Delete(path); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    string pending = path + ".remover-" + Guid.NewGuid().ToString("N");
                    File.Move(path, pending);
                    if (!MoveFileEx(pending, null, 4)) throw new IOException("Falha ao agendar remoção.");
                    reboot = true;
                }
            }
            if (!Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir);
        }
        MessageBox.Show(reboot ? "Desinstalada. O Windows removerá o arquivo em uso na próxima reinicialização." :
            "A Central do PC foi desinstalada.", AppName, MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool MoveFileEx(string from, string? to, int flags);

    // ===================================================================================
    //  Atualização automática: as versões novas vêm dos Releases do GitHub (um .zip por versão).
    //  A versão baixada fica pronta em "Central do PC\atualizacao" e entra quando o programa
    //  reinicia (na hora, se o usuário clicar, ou na próxima vez que o PC ligar).
    // ===================================================================================

    public const string Repo = "juliofernandesfreitas/Galaxy-S25-Ultra-";
    public sealed record Release(Version Version, string Tag, string ZipUrl, long Size, string? Sha256, string Notes);

    static string StageDir => Path.Combine(InstallDir, "atualizacao");
    static string StageFiles => Path.Combine(StageDir, "arquivos");
    static string StageReady => Path.Combine(StageDir, "pronta.txt");

    static readonly HttpClient Http = CreateHttp();

    static HttpClient CreateHttp()
    {
        var h = new HttpClient { Timeout = TimeSpan.FromMinutes(15) };
        h.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("CentralDoPC", AppInfo.Version));
        return h;
    }

    [GeneratedRegex(@"^CentralDoPC-v?\d+(\.\d+){1,3}(-teste)?\.zip$", RegexOptions.IgnoreCase)]
    private static partial Regex ZipName();

    /// <summary>A API do GitHub recusou (limite de 60 consultas por hora por internet, sem login).</summary>
    sealed class ApiLimitException() : Exception("limite da API do GitHub");

    /// <summary>
    /// Versão mais nova publicada (null = já está na mais nova). Lança erro com o motivo em português.
    /// Primeiro pela API do GitHub; se ela recusar (limite por hora, erro 403/429), pela página de Releases,
    /// que não tem esse limite.
    /// </summary>
    public static async Task<Release?> CheckAsync(CancellationToken ct)
    {
        try { return await CheckApiAsync(ct); }
        catch (ApiLimitException) { return await CheckWebAsync(ct); }
    }

    static async Task<Release?> CheckApiAsync(CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{Repo}/releases/latest");
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        using var resp = await Http.SendAsync(req, ct);
        if (resp.StatusCode == HttpStatusCode.NotFound)
            throw new InvalidOperationException("não achei as versões no GitHub (o repositório está privado ou ainda não tem versão publicada)");
        if (resp.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests) throw new ApiLimitException();
        if (!resp.IsSuccessStatusCode)
            throw new InvalidOperationException($"o GitHub respondeu com erro {(int)resp.StatusCode}");
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
        var root = doc.RootElement;
        string tag = root.GetProperty("tag_name").GetString() ?? "";
        if (!Version.TryParse(tag.TrimStart('v', 'V'), out var ver)) throw new InvalidOperationException($"versão \"{tag}\" com nome estranho no GitHub");
        ver = Norm(ver);
        if (ver <= Current) return null;
        foreach (var a in root.GetProperty("assets").EnumerateArray())
        {
            string name = a.GetProperty("name").GetString() ?? "";
            if (!ZipName().IsMatch(name)) continue;
            string url = a.GetProperty("browser_download_url").GetString() ?? "";
            if (!url.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase)) continue;
            long size = a.TryGetProperty("size", out var s) && s.TryGetInt64(out var n) ? n : 0;
            string? sha = a.TryGetProperty("digest", out var d) && d.GetString() is string dg && dg.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)
                ? dg[7..].ToLowerInvariant() : null;
            string notes = root.TryGetProperty("body", out var b) ? b.GetString() ?? "" : "";
            return new Release(ver, tag, url, size, sha, notes);
        }
        throw new InvalidOperationException($"a versão {tag} no GitHub não tem o arquivo .zip do programa");
    }

    static readonly HttpClient NoRedirect = CreateNoRedirect();

    static HttpClient CreateNoRedirect()
    {
        var h = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromMinutes(2) };
        h.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("CentralDoPC", AppInfo.Version));
        return h;
    }

    [GeneratedRegex(@"/releases/tag/(v?\d+(?:\.\d+){1,3})$", RegexOptions.IgnoreCase)]
    private static partial Regex TagInUrl();

    /// <summary>
    /// Sem API: github.com/.../releases/latest redireciona para .../releases/tag/vX.Y.Z. O .zip tem nome fixo
    /// e o SHA-256 vem do arquivo .zip.sha256 publicado junto (sem ele não instala).
    /// </summary>
    static async Task<Release?> CheckWebAsync(CancellationToken ct)
    {
        using var resp = await NoRedirect.GetAsync($"https://github.com/{Repo}/releases/latest", ct);
        string loc = resp.Headers.Location?.ToString() ?? "";
        var m = TagInUrl().Match(loc);
        if (!m.Success)
            throw new InvalidOperationException(resp.StatusCode == HttpStatusCode.NotFound
                ? "não achei as versões no GitHub"
                : $"o GitHub está limitando as consultas agora (erro {(int)resp.StatusCode}); tento de novo mais tarde");
        string tag = m.Groups[1].Value;
        if (!Version.TryParse(tag.TrimStart('v', 'V'), out var ver)) throw new InvalidOperationException($"versão \"{tag}\" com nome estranho no GitHub");
        ver = Norm(ver);
        if (ver <= Current) return null;
        string url = $"https://github.com/{Repo}/releases/download/{tag}/CentralDoPC-{tag}.zip";
        using var shaResp = await Http.GetAsync(url + ".sha256", ct);
        if (!shaResp.IsSuccessStatusCode)
            throw new InvalidOperationException($"a versão {tag} ainda não tem o arquivo de conferência; tento de novo mais tarde");
        string sha = (await shaResp.Content.ReadAsStringAsync(ct)).Trim().Split(' ', '\t', '\n', '\r')[0].ToLowerInvariant();
        if (sha.Length != 64 || !sha.All(Uri.IsHexDigit)) throw new InvalidOperationException("o arquivo de conferência da versão nova veio estranho");
        return new Release(ver, tag, url, 0, sha, "");
    }

    /// <summary>Versão já baixada esperando o programa reiniciar (null = nenhuma).</summary>
    public static Version? Pending()
    {
        try
        {
            if (!File.Exists(StageReady) || !File.Exists(Path.Combine(StageFiles, ExeName))) return null;
            return Version.TryParse(File.ReadAllText(StageReady).Trim(), out var v) && Norm(v) > Current ? Norm(v) : null;
        }
        catch { return null; }
    }

    /// <summary>Baixa o .zip, confere o tamanho e o SHA-256 que o GitHub informa e deixa pronto para instalar.</summary>
    public static async Task DownloadAsync(Release r, CancellationToken ct)
    {
        if (!IsInstalled) throw new InvalidOperationException("instale o programa no PC primeiro (Configurações → Sobre)");
        if (Directory.Exists(StageDir)) Directory.Delete(StageDir, true);
        Directory.CreateDirectory(StageDir);
        string zip = Path.Combine(StageDir, "versao.zip");
        using (var resp = await Http.GetAsync(r.ZipUrl, HttpCompletionOption.ResponseHeadersRead, ct))
        {
            resp.EnsureSuccessStatusCode();
            await using var src = await resp.Content.ReadAsStreamAsync(ct);
            await using var dst = File.Create(zip);
            await src.CopyToAsync(dst, ct);
        }
        var fi = new FileInfo(zip);
        if (r.Size > 0 && fi.Length != r.Size) throw new InvalidOperationException("o download veio incompleto");
        if (r.Sha256 == null) throw new InvalidDataException("Falta o SHA-256 do pacote.");
        {
            string got;
            await using (var fs = File.OpenRead(zip)) got = Convert.ToHexString(await SHA256.HashDataAsync(fs, ct)).ToLowerInvariant();
            if (got != r.Sha256) throw new InvalidOperationException("o arquivo baixado não confere com o do GitHub");
        }
        // ExtractToDirectory não deixa nenhum arquivo sair da pasta (nomes com ..\ dão erro)
        ZipFile.ExtractToDirectory(zip, StageFiles);
        File.Delete(zip);
        // O zip pode ter uma pasta dentro: usa a que tem o exe
        if (!File.Exists(Path.Combine(StageFiles, ExeName)))
        {
            var inner = Directory.GetFiles(StageFiles, ExeName, SearchOption.AllDirectories).FirstOrDefault()
                        ?? throw new InvalidOperationException("o .zip da versão nova não tem o CentralDoPC.exe");
            string tmp = StageFiles + "-tmp";
            Directory.Move(Path.GetDirectoryName(inner)!, tmp);
            Directory.Delete(StageFiles, true);
            Directory.Move(tmp, StageFiles);
        }
        Verify(StageFiles, r.Version);
        File.WriteAllText(StageReady, r.Version.ToString());
    }

    /// <summary>Põe a versão baixada no lugar (ao abrir o programa, antes de mexer no hardware). true = pode abrir o exe novo.</summary>
    public static bool ApplyPending()
    {
        var v = Pending();
        if (v == null || !IsInstalled) return false;
        try
        {
            Deploy(StageFiles, InstallDir, v);
            try { Directory.Delete(StageDir, true); } catch { }
            // A troca já foi verificada. Uma falha de registro não deve manter o binário antigo rodando.
            try { Register(v.ToString()); } catch { }
            return true;
        }
        catch (Exception ex)
        {
            StartupLog.Error("atualizacao.aplicar", ex);
            // Não deu (antivírus segurando um arquivo, por exemplo): fica na versão atual e tenta baixar de novo depois
            try { Directory.Delete(StageDir, true); } catch { }
            return false;
        }
    }
}
