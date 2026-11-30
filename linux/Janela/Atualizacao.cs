using System.Diagnostics;
using System.Security.Cryptography;

namespace CentralDoPC.Janela;

/// <summary>
/// Versão nova da Central do PC. Quem procura nos Releases do GitHub é o serviço (/api/local/update).
/// Pelo .deb o serviço também instala; pelo AppImage a janela baixa o AppImage novo por cima do atual
/// e, aberta de novo, atualiza o serviço (pede a senha).
/// </summary>
public static class Atualizacao
{
    public const string Repo = "juliofernandesfreitas/Galaxy-S25-Ultra-";

    /// <summary>O arquivo .AppImage desta janela (null quando não veio de um AppImage).</summary>
    public static string? AppImage => Environment.GetEnvironmentVariable("APPIMAGE") is { Length: > 0 } p && File.Exists(p) ? p : null;

    static string Norm(string v)
    {
        var p = v.Trim().Split('.').ToList();
        while (p.Count < 3) p.Add("0");
        return string.Join('.', p.Take(3));
    }

    public static bool Menor(string? a, string? b) =>
        a != null && b != null && Version.TryParse(Norm(a), out var x) && Version.TryParse(Norm(b), out var y) && x < y;

    /// <summary>O AppImage é mais novo que o serviço instalado por ele: falta atualizar o serviço.</summary>
    public static bool ServicoAtrasado(string? versaoServico) => AppImage != null && Menor(versaoServico, AppInfo.Version);

    /// <summary>Baixa o AppImage da versão nova, confere o sha256 publicado junto e troca o arquivo atual por ele.</summary>
    public static async Task<string?> BaixarAppImageAsync(string versao, Action<double>? progresso = null)
    {
        string? atual = AppImage;
        if (atual == null) return "Esta janela não veio de um AppImage.";
        string url = $"https://github.com/{Repo}/releases/download/v{versao}/CentralDoPC-{versao}-x86_64.AppImage";
        string novo = atual + ".novo";
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(20) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("CentralDoPC-Linux/" + AppInfo.Version);
            string esperado = (await http.GetStringAsync(url + ".sha256")).Trim().Split(' ')[0].ToLowerInvariant();
            using (var res = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead))
            {
                res.EnsureSuccessStatusCode();
                long total = res.Content.Headers.ContentLength ?? 0, lido = 0;
                await using var src = await res.Content.ReadAsStreamAsync();
                await using var dst = File.Create(novo);
                var buf = new byte[1 << 16];
                int n;
                while ((n = await src.ReadAsync(buf)) > 0)
                {
                    await dst.WriteAsync(buf.AsMemory(0, n));
                    lido += n;
                    if (total > 0) progresso?.Invoke((double)lido / total);
                }
            }
            string obtido;
            await using (var f = File.OpenRead(novo)) obtido = Convert.ToHexStringLower(await SHA256.HashDataAsync(f));
            if (obtido != esperado)
            {
                File.Delete(novo);
                return "O arquivo baixado não confere com o publicado (sha256). Nada foi trocado.";
            }
            File.SetUnixFileMode(novo, (UnixFileMode)0b111_101_101);
            File.Move(novo, atual, true);   // mesmo nome: atalhos e o "abrir ao entrar" continuam valendo
            return null;
        }
        catch (Exception e)
        {
            try { File.Delete(novo); } catch { }
            return "Não consegui baixar: " + e.Message;
        }
    }

    /// <summary>Fecha e abre esta janela de novo (no AppImage, pelo arquivo .AppImage: a pasta montada some ao fechar).</summary>
    public static void Reabrir()
    {
        try
        {
            var exe = AppImage ?? Environment.ProcessPath;
            if (exe != null)
            {
                Program.InstanciaUnica?.Dispose();
                var psi = new ProcessStartInfo(exe) { UseShellExecute = false };
                if (exe.EndsWith("dotnet")) psi.ArgumentList.Add(typeof(Program).Assembly.Location);
                Process.Start(psi);
            }
        }
        catch { }
        Environment.Exit(0);
    }
}
