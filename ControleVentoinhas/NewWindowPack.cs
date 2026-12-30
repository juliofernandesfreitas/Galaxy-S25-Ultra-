using System.IO.Compression;
using System.Net.Http.Headers;
using System.Security.Cryptography;

namespace ControleVentoinhas;

/// <summary>
/// Pacote da janela nova (placa de vídeo): fica fora do instalador e da atualização automática do programa.
/// O programa baixa o pacote da mesma versão do Release (CentralDoPC-janela-nova-vX.zip, conferido pelo SHA-256),
/// guarda em %AppData%\ControleVentoinhas\janela-nova e baixa de novo quando a versão do programa muda.
/// </summary>
static class NewWindowPack
{
    // Pasta só de administrador (Programa Files, como o instalador): a janela roda com os privilégios da Central,
    // então nunca vem de uma pasta que um programa comum do usuário consiga trocar (como o AppData).
    static string Dir => Path.Combine(Installer.InstallDir, "janela-nova");
    static string VersionFile => Path.Combine(Dir, "versao.txt");
    public static string ExePath => Path.Combine(Dir, "janela", "centraldopc.exe");

    static readonly HttpClient Http = Create();
    static HttpClient Create()
    {
        var h = new HttpClient { Timeout = TimeSpan.FromMinutes(15) };
        h.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("CentralDoPC", AppInfo.Version));
        return h;
    }

    /// <summary>A janela ao lado do programa (zip de teste) ou o pacote já baixado desta versão; null se não tem nenhum.</summary>
    public static string? Existing()
    {
        string beside = Path.Combine(AppContext.BaseDirectory, "janela", "centraldopc.exe");
        if (File.Exists(beside)) return beside;
        if (!Installer.IsInstalled) return null;
        try { if (File.Exists(ExePath) && File.ReadAllText(VersionFile).Trim() == AppInfo.Version) return ExePath; } catch { }
        return null;
    }

    /// <summary>Todos os caminhos em que a janela nova pode estar rodando (para fechar junto com o programa).</summary>
    public static IEnumerable<string> Paths() => new[] { Path.Combine(AppContext.BaseDirectory, "janela", "centraldopc.exe"), ExePath };

    /// <summary>Devolve a janela pronta, baixando o pacote se faltar. Lança com o motivo se não der.</summary>
    public static async Task<string> EnsureAsync(Action<string> status, CancellationToken ct = default)
    {
        if (Existing() is { } ok) return ok;
        if (!Installer.IsInstalled) throw new InvalidOperationException("instale a Central no PC primeiro (Configurações › Instalação); a janela nova fica na pasta protegida da instalação.");
        // Prazo para tudo (um download parado não pode travar o botão para sempre)
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromMinutes(12));
        return await Task.Run(() => DownloadAsync(status, deadline.Token), deadline.Token);
    }

    static async Task<string> DownloadAsync(Action<string> status, CancellationToken ct)
    {
        string tag = "v" + AppInfo.Version;
        string url = $"https://github.com/{Installer.Repo}/releases/download/{tag}/CentralDoPC-janela-nova-{tag}.zip";
        status("Procurando a janela nova desta versão…");
        using var shaResp = await Http.GetAsync(url + ".sha256", ct);
        if (!shaResp.IsSuccessStatusCode)
            throw new InvalidOperationException($"a versão {AppInfo.Version} não tem o pacote da janela nova no GitHub (erro {(int)shaResp.StatusCode}).");
        string sha = (await shaResp.Content.ReadAsStringAsync(ct)).Trim().Split(' ', '\t', '\n', '\r')[0].ToLowerInvariant();
        if (sha.Length != 64 || !sha.All(Uri.IsHexDigit)) throw new InvalidOperationException("o arquivo de conferência da janela nova veio estranho.");

        string tmp = Path.Combine(Installer.InstallDir, "janela-nova-baixando");
        if (Directory.Exists(tmp)) Directory.Delete(tmp, true);
        Directory.CreateDirectory(tmp);
        try
        {
            string zip = Path.Combine(tmp, "pacote.zip");
            status("Baixando a janela nova (uns 175 MB)…");
            using (var resp = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct))
            {
                resp.EnsureSuccessStatusCode();
                await using var src = await resp.Content.ReadAsStreamAsync(ct);
                await using var dst = File.Create(zip);
                await src.CopyToAsync(dst, ct);
            }
            string got;
            await using (var fs = File.OpenRead(zip)) got = Convert.ToHexString(await SHA256.HashDataAsync(fs, ct)).ToLowerInvariant();
            if (got != sha) throw new InvalidOperationException("o pacote baixado não confere com o do GitHub.");
            status("Preparando a janela nova…");
            string files = Path.Combine(tmp, "arquivos");
            ZipFile.ExtractToDirectory(zip, files);
            if (!File.Exists(Path.Combine(files, "janela", "centraldopc.exe"))) throw new InvalidOperationException("o pacote da janela nova veio sem o programa.");
            File.WriteAllText(Path.Combine(files, "versao.txt"), AppInfo.Version);
            // Troca o pacote velho pelo novo (o velho só some depois do novo estar inteiro)
            string old = Dir + "-velho";
            if (Directory.Exists(old)) Directory.Delete(old, true);
            if (Directory.Exists(Dir)) Directory.Move(Dir, old);
            Directory.Move(files, Dir);
            try { if (Directory.Exists(old)) Directory.Delete(old, true); } catch { }
        }
        finally { try { Directory.Delete(tmp, true); } catch { } }
        return ExePath;
    }
}
