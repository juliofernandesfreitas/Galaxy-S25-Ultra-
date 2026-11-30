using System.Diagnostics;
using System.Security.Cryptography;

namespace ControleVentoinhas.Linux;

/// <summary>
/// Versões novas pelos Releases do GitHub (o mesmo lugar do programa do Windows).
/// Instalada pelo .deb: o serviço baixa o pacote novo, confere o sha256 publicado junto e instala com o apt numa
/// unidade separada do systemd (o pacote para este serviço no meio da instalação e liga de novo no fim).
/// Instalada pelo AppImage: só avisa; a janela baixa o AppImage novo e atualiza o serviço por ele.
/// </summary>
public static class Atualizacao
{
    public const string Repo = "juliofernandesfreitas/Galaxy-S25-Ultra-";
    static readonly HttpClient SemRedirecionar = Cliente(false), Http = Cliente(true);
    static readonly SemaphoreSlim Trava = new(1, 1);
    static string? _nova, _erro;
    static DateTime _quando = DateTime.MinValue;
    static volatile bool _instalando;

    static string Pasta => Path.Combine(Program.StateDir, "atualizacao");

    static HttpClient Cliente(bool redirecionar)
    {
        var c = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = redirecionar, PooledConnectionLifetime = TimeSpan.FromMinutes(5) }) { Timeout = TimeSpan.FromMinutes(redirecionar ? 10 : 1) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("CentralDoPC-Linux/" + RemoteServer.Version);
        return c;
    }

    /// <summary>"deb" (o serviço atualiza sozinho), "appimage" (a janela atualiza) ou "outro" (compilado à mão).</summary>
    public static string Tipo => Program.InstaladaPeloDeb() ? "deb" : AppContext.BaseDirectory.TrimEnd('/') == Program.InstallDir ? "appimage" : "outro";

    /// <summary>Procura de 6 em 6 horas (a primeira 2 minutos depois de ligar) e avisa na área de trabalho.</summary>
    public static void Iniciar()
    {
        if (Sysfs.Simulated) return;
        _ = Task.Run(async () =>
        {
            await Task.Delay(TimeSpan.FromMinutes(2));
            string? avisada = null;
            while (true)
            {
                await Procurar(forcar: true);
                if (_nova != null && _nova != avisada)
                {
                    avisada = _nova;
                    Desktop.Notify("Central do PC " + _nova, Tipo == "deb"
                        ? "Versão nova disponível. Abra a Central do PC e clique em Atualizar (Configurações › Sobre)."
                        : "Versão nova disponível na página de Releases do GitHub.", page: "Configurações");
                }
                await Task.Delay(TimeSpan.FromHours(6));
            }
        });
    }

    public static async Task<object> EstadoAsync(bool forcar)
    {
        await Procurar(forcar);
        return new
        {
            atual = RemoteServer.Version,
            nova = _nova,
            tipo = Tipo,
            instalando = _instalando,
            erro = _erro,
            procurada = _quando == DateTime.MinValue ? null : _quando.ToString("yyyy-MM-ddTHH:mm:ss"),
            pagina = $"https://github.com/{Repo}/releases/latest",
        };
    }

    static async Task Procurar(bool forcar)
    {
        if (!forcar && DateTime.Now - _quando < TimeSpan.FromMinutes(30)) return;
        if (!await Trava.WaitAsync(0)) return;   // já procurando
        try
        {
            _quando = DateTime.Now;
            // github.com/<repo>/releases/latest redireciona para .../releases/tag/vX.Y.Z (sem gastar o limite da API)
            using var req = new HttpRequestMessage(HttpMethod.Head, $"https://github.com/{Repo}/releases/latest");
            using var res = await SemRedirecionar.SendAsync(req);
            string? local = res.Headers.Location?.ToString();
            int i = local?.LastIndexOf("/tag/v", StringComparison.Ordinal) ?? -1;
            if (i < 0) { _erro = "O GitHub não respondeu com a versão mais nova."; return; }
            string v = Uri.UnescapeDataString(local![(i + 6)..]).Trim();
            if (!Version.TryParse(Norm(v), out var nova) || !Version.TryParse(Norm(RemoteServer.Version), out var atual)) { _erro = "Versão estranha no GitHub: " + v; return; }
            _erro = null;
            if (nova <= atual) { _nova = null; return; }
            // A versão do Windows sai primeiro; os pacotes do Linux chegam alguns minutos depois
            using var sha = await Http.GetAsync(Url(v, ".sha256"), HttpCompletionOption.ResponseHeadersRead);
            _nova = sha.IsSuccessStatusCode ? v : null;
        }
        catch (Exception e) { _erro = "Não consegui procurar versão nova: " + e.Message; }
        finally { Trava.Release(); }
    }

    static string Url(string v, string fim = "") => $"https://github.com/{Repo}/releases/download/v{v}/centraldopc_{v}_amd64.deb{fim}";

    /// <summary>"3.8" e "3.8.0" são a mesma versão (sem isto o .NET acha 3.8 menor que 3.8.0).</summary>
    static string Norm(string v)
    {
        var p = v.Split('.').ToList();
        while (p.Count < 3) p.Add("0");
        return string.Join('.', p.Take(3));
    }

    /// <summary>Baixa, confere e começa a instalar. Volta null quando o apt começou (o serviço vai parar e ligar de novo).</summary>
    public static async Task<string?> InstalarAsync()
    {
        if (Tipo != "deb") return "Esta cópia não foi instalada pelo pacote .deb: baixe a versão nova pela página de Releases.";
        if (_instalando) return null;
        await Procurar(forcar: true);
        string? v = _nova;
        if (v == null) return _erro ?? "Você já está na versão mais nova.";
        _instalando = true;
        try
        {
            if (Directory.Exists(Pasta)) Directory.Delete(Pasta, true);   // sobras de outra atualização
            Directory.CreateDirectory(Pasta, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            string deb = Path.Combine(Pasta, $"centraldopc_{v}_amd64.deb");
            string esperado = (await Http.GetStringAsync(Url(v, ".sha256"))).Trim().Split(' ')[0].ToLowerInvariant();
            using (var res = await Http.GetAsync(Url(v), HttpCompletionOption.ResponseHeadersRead))
            {
                res.EnsureSuccessStatusCode();
                await using var arq = File.Create(deb + ".parte");
                await (await res.Content.ReadAsStreamAsync()).CopyToAsync(arq);
            }
            string obtido;
            await using (var arq = File.OpenRead(deb + ".parte")) obtido = Convert.ToHexStringLower(await SHA256.HashDataAsync(arq));
            if (obtido != esperado)
            {
                File.Delete(deb + ".parte");
                return "O arquivo baixado não confere com o publicado (sha256). Nada foi instalado.";
            }
            File.Move(deb + ".parte", deb, true);

            // O apt roda numa unidade própria: quando o pacote parar este serviço, a instalação continua
            var psi = new ProcessStartInfo("systemd-run") { UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true };
            foreach (var a in new[] { "--unit=centraldopc-atualizacao-" + DateTime.Now.ToString("HHmmss"), "--collect", "--quiet",
                                      "--setenv=DEBIAN_FRONTEND=noninteractive", "/usr/bin/apt-get", "install", "-y", "--allow-downgrades",
                                      "-o", "DPkg::Lock::Timeout=300", deb })
                psi.ArgumentList.Add(a);
            using var p = Process.Start(psi) ?? throw new InvalidOperationException("systemd-run não abriu.");
            string err = await p.StandardError.ReadToEndAsync();
            await p.WaitForExitAsync();
            if (p.ExitCode != 0) { _instalando = false; return "O apt não começou: " + err.Trim(); }
            Console.WriteLine($"[atualização] instalando a versão {v} (journalctl -u 'centraldopc-atualizacao-*')");
            Desktop.Notify("Atualizando a Central do PC", $"Instalando a versão {v}. As ventoinhas ficam com a BIOS por alguns segundos.");
            return null;
        }
        catch (Exception e)
        {
            _instalando = false;
            return "Não consegui baixar a versão nova: " + e.Message;
        }
    }
}
