using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;

namespace ControleVentoinhasMobile.Services;

/// <summary>
/// Atualização do app.
/// Fonte principal: os Releases do GitHub (tag celular-vX.Y.Z), que funcionam com qualquer internet,
/// com o PC ligado ou não. Alternativa: o programa do PC, que leva o APK junto e serve pela rede local (/api/app).
/// Com "Atualizar sozinho" ligado, a versão nova é baixada pelo Wi-Fi e instalada quando o app sai da tela
/// (no Android 12 ou mais novo, sem perguntar nada; nos outros o Android pede para confirmar).
/// </summary>
public static class AppUpdater
{
    const string KAuto = "upd_auto", KSeen = "upd_seen_code";

    /// <summary>Algo mudou (versão encontrada, progresso do download, erro). Pode vir de outra thread.</summary>
    public static event Action? Changed;

    static AppUpdateDto? _cloud, _pc;
    static DateTime _cloudAt, _pcAt;
    static readonly SemaphoreSlim CheckLock = new(1, 1), DownloadLock = new(1, 1);
    static readonly Dictionary<string, bool> Verified = new();
    static HttpClient? _web;
    static int? _backgroundTried;

    public static int CurrentCode => int.TryParse(AppInfo.Current.BuildString, out var c) ? c : 0;

    /// <summary>Baixar pelo Wi-Fi e instalar sozinho ao sair do app.</summary>
    public static bool Auto
    {
        get => Preferences.Get(KAuto, true);
        set { Preferences.Set(KAuto, value); Notify(); }
    }

    public static bool InForeground { get; private set; } = true;
    /// <summary>Progresso do download (0 a 1), ou null quando não está baixando.</summary>
    public static double? Progress { get; private set; }
    public static bool Installing { get; private set; }
    public static string? Error { get; private set; }
    /// <summary>A última procura na nuvem funcionou (para dizer "você já está na mais nova").</summary>
    public static bool CloudOk { get; private set; }
    /// <summary>Versão que acabou de ser instalada (mostra um aviso uma vez).</summary>
    public static string? JustUpdatedTo { get; private set; }

    /// <summary>A versão mais nova encontrada (nuvem ou PC), ou null.</summary>
    public static AppUpdateDto? Available => Best();

    static void Notify() => Changed?.Invoke();

    static HttpClient Web => _web ??= CreateWeb();

    static HttpClient CreateWeb()
    {
        var h = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        h.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("CentralDoPC-Android", AppInfo.Current.VersionString));
        return h;
    }

    // ---------------- Ciclo de vida do app ----------------

    public static void OnStart()
    {
        int seen = Preferences.Get(KSeen, 0);
        if (seen != 0 && seen < CurrentCode) JustUpdatedTo = AppInfo.Current.VersionString;
        Preferences.Set(KSeen, CurrentCode);
        CleanOldFiles();
        _ = AutoAsync();
    }

    public static void OnResume()
    {
        InForeground = true;
        _ = AutoAsync();
    }

    /// <summary>Saiu da tela: se a versão nova já está baixada, instala agora (o app fecha sem atrapalhar).</summary>
    public static void OnSleep()
    {
        InForeground = false;
        if (!Auto || Installing || !OperatingSystem.IsAndroidVersionAtLeast(31)) return;
        var u = Best();
        if (u?.VersionCode is not { } code || _backgroundTried == code || !IsReady(u) || !CanInstall()) return;
        _backgroundTried = code; // uma tentativa por versão; se o Android pedir confirmação, fica o botão no app
        _ = InstallAsync(FileFor(u), background: true);
    }

    public static void DismissJustUpdated()
    {
        JustUpdatedTo = null;
        Notify();
    }

    // ---------------- Procurar ----------------

    /// <summary>Procura e, com "Atualizar sozinho", já baixa pelo Wi-Fi. Nunca dá erro.</summary>
    public static async Task AutoAsync()
    {
        try
        {
            var u = await CheckAsync();
            if (u == null || !Auto || Progress != null || IsReady(u)) return;
            if (OnWifi() || (!u.FromCloud && !LiveService.Instance.Away)) await DownloadAsync(u);   // nunca baixa o APK pelos dados móveis
        }
        catch { }
    }

    /// <summary>Versão mais nova disponível (nuvem primeiro, PC como alternativa), ou null.</summary>
    public static async Task<AppUpdateDto?> CheckAsync(bool force = false)
    {
        await CheckLock.WaitAsync();
        try
        {
            var now = DateTime.UtcNow;
            if (force || now - _cloudAt > TimeSpan.FromMinutes(30))
            {
                try
                {
                    _cloud = await CloudAsync();
                    CloudOk = true;
                    _cloudAt = now;
                }
                catch
                {
                    CloudOk = false;
                    _cloudAt = now - TimeSpan.FromMinutes(25); // sem internet: tenta de novo em 5 min
                }
            }
            if (force || now - _pcAt > TimeSpan.FromMinutes(5))
            {
                var api = LiveService.Instance.Api;
                if (api != null)
                {
                    try { _pc = await api.GetAsync<AppUpdateDto>("/api/app"); }
                    catch { _pc = null; } // PC antigo, desligado ou sem o APK
                    _pcAt = now;
                }
            }
        }
        finally { CheckLock.Release(); }
        Notify();
        return Best();
    }

    /// <summary>
    /// Só olha os releases do celular (celular-v*), direto no GitHub: não depende do programa do PC
    /// nem do release "latest" (que é o do PC). Usa primeiro o caminho sem a API do GitHub
    /// (o .json da main e os arquivos do release daquela versão), que não tem limite e não gasta
    /// as 60 consultas por hora que o PC usa na mesma casa. A API fica só como reserva.
    /// </summary>
    static async Task<AppUpdateDto?> CloudAsync()
    {
        try { return await CloudDirectAsync(); }
        catch (Exception) { return await CloudApiAsync(); }
    }

    static async Task<AppUpdateDto?> CloudDirectAsync()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var main = JsonSerializer.Deserialize<AppUpdateDto>(await Web.GetStringAsync(CloudRelease.RawInfoUrl, cts.Token), Json.Options);
        if (main?.VersionCode == null || string.IsNullOrEmpty(main.VersionName)) return null;
        // O .json do release traz o tamanho e o sha256; se o release ainda não saiu, não oferece
        using var res = await Web.GetAsync(CloudRelease.FileUrl(main.VersionName, CloudRelease.InfoAsset), cts.Token);
        if (res.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
        res.EnsureSuccessStatusCode();
        var info = JsonSerializer.Deserialize<AppUpdateDto>(await res.Content.ReadAsStringAsync(cts.Token), Json.Options);
        if (info?.VersionCode == null || string.IsNullOrEmpty(info.VersionName)) return null;
        info.FromCloud = true;
        info.Url = CloudRelease.FileUrl(info.VersionName, CloudRelease.ApkAsset);
        try { info.Notes = CloudRelease.ShortNotes(await Web.GetStringAsync(CloudRelease.RawNotesUrl, cts.Token)); } catch { }
        return info;
    }

    static async Task<AppUpdateDto?> CloudApiAsync()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        using var req = new HttpRequestMessage(HttpMethod.Get, CloudRelease.ListUrl);
        req.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var res = await Web.SendAsync(req, cts.Token);
        res.EnsureSuccessStatusCode(); // limite do GitHub (403/429): cai no caminho sem API
        var found = CloudRelease.Pick(await res.Content.ReadAsStringAsync(cts.Token));
        if (found == null) return null;
        var info = JsonSerializer.Deserialize<AppUpdateDto>(await Web.GetStringAsync(found.InfoUrl, cts.Token), Json.Options);
        if (info?.VersionCode == null) return null;
        info.FromCloud = true;
        info.Url = found.ApkUrl;
        info.Notes = CloudRelease.ShortNotes(found.Notes);
        if (info.Size <= 0) info.Size = found.Size;
        return info;
    }

    static AppUpdateDto? Best()
    {
        var c = Newer(_cloud);
        var p = Newer(_pc);
        if (c == null) return p;
        if (p == null) return c;
        return (p.VersionCode ?? 0) > (c.VersionCode ?? 0) ? p : c; // empate: nuvem
    }

    static AppUpdateDto? Newer(AppUpdateDto? u)
    {
        if (u == null) return null;
        if (u.VersionCode is { } code) return code > CurrentCode ? u : null;
        // PC sem número de versão: oferece se o arquivo for diferente do instalado
        var mine = InstalledSha();
        return mine != null && u.Sha256 != null && !mine.Equals(u.Sha256, StringComparison.OrdinalIgnoreCase) ? u : null;
    }

    static string? _installedSha;
    static string? InstalledSha()
    {
#if ANDROID
        try
        {
            if (_installedSha == null && Android.App.Application.Context.ApplicationInfo?.SourceDir is { } apk)
                _installedSha = Sha(apk);
        }
        catch { }
#endif
        return _installedSha;
    }

    // ---------------- Baixar ----------------

    static string Dir => Path.Combine(FileSystem.CacheDirectory, "atualizacao");

    static string FileFor(AppUpdateDto u) =>
        Path.Combine(Dir, $"CentralDoPC-{u.VersionCode?.ToString() ?? u.Sha256?[..Math.Min(12, u.Sha256.Length)] ?? "nova"}.apk");

    /// <summary>A versão já está baixada e conferida.</summary>
    public static bool IsReady(AppUpdateDto u)
    {
        var file = FileFor(u);
        if (!File.Exists(file)) return false;
        if (string.IsNullOrEmpty(u.Sha256)) return u.Size <= 0 || new FileInfo(file).Length == u.Size;
        var key = file + "|" + u.Sha256;
        lock (Verified)
            if (Verified.TryGetValue(key, out var known)) return known;
        bool ok;
        try { ok = Sha(file).Equals(u.Sha256, StringComparison.OrdinalIgnoreCase); }
        catch { ok = false; }
        if (!ok) try { File.Delete(file); } catch { }
        lock (Verified) Verified[key] = ok;
        return ok;
    }

    /// <summary>Baixa a versão (da nuvem ou do PC, com a outra fonte como reserva) e confere o arquivo.</summary>
    public static async Task<string> DownloadAsync(AppUpdateDto u)
    {
        await DownloadLock.WaitAsync();
        try
        {
            var file = FileFor(u);
            if (IsReady(u)) return file;
            Directory.CreateDirectory(Dir);
            var part = file + ".part";

            var sources = new List<AppUpdateDto> { u };
            var other = u.FromCloud ? Newer(_pc) : Newer(_cloud);
            if (other != null && other.VersionCode == u.VersionCode) sources.Add(other);

            Error = null;
            Progress = 0;
            Notify();
            Exception? last = null;
            try
            {
                foreach (var src in sources)
                {
                    try
                    {
                        await FetchAsync(src, part);
                        File.Move(part, file, overwrite: true);
                        lock (Verified) Verified[file + "|" + u.Sha256] = true;
                        return file;
                    }
                    catch (Exception ex) { last = ex; }
                }
                try { File.Delete(part); } catch { }
                Error = last?.Message ?? "Não foi possível baixar.";
                throw new InvalidOperationException(Error, last);
            }
            finally
            {
                Progress = null;
                Notify();
            }
        }
        finally { DownloadLock.Release(); }
    }

    static async Task FetchAsync(AppUpdateDto u, string part)
    {
        void Report(double p) { Progress = p; Notify(); }
        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(15));
        if (u.FromCloud)
        {
            HttpResponseMessage res;
            try { res = await Web.GetAsync(u.Url!, HttpCompletionOption.ResponseHeadersRead, cts.Token); }
            catch (Exception) { throw new InvalidOperationException("Sem internet para baixar a versão nova. Tente de novo."); }
            using (res)
            {
                if (!res.IsSuccessStatusCode)
                    throw new InvalidOperationException($"O GitHub respondeu {(int)res.StatusCode} ao baixar. Tente mais tarde.");
                try { await ApiClient.SaveAsync(res, part, u.Size, Report, cts.Token); }
                catch (Exception) { throw new InvalidOperationException("O download foi interrompido. Tente de novo."); }
            }
        }
        else
        {
            var api = LiveService.Instance.Api ?? throw new InvalidOperationException("O PC não está conectado.");
            await api.DownloadToFileAsync("/api/app/apk", part, u.Size, Report, cts.Token);
        }
        if (!string.IsNullOrEmpty(u.Sha256) && !Sha(part).Equals(u.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("O arquivo chegou corrompido. Tente de novo.");
    }

    static void CleanOldFiles()
    {
        try
        {
            if (!Directory.Exists(Dir)) return;
            foreach (var f in Directory.GetFiles(Dir))
            {
                var name = Path.GetFileNameWithoutExtension(f);
                bool old = f.EndsWith(".part") ||
                           (int.TryParse(name.Replace("CentralDoPC-", ""), out var code) && code <= CurrentCode);
                if (old) try { File.Delete(f); } catch { }
            }
        }
        catch { }
    }

    // ---------------- Instalar ----------------

    /// <summary>Botão Atualizar: baixa (se ainda não baixou) e instala.</summary>
    public static async Task UpdateNowAsync()
    {
        var u = Best() ?? throw new InvalidOperationException("Nenhuma versão nova encontrada.");
        if (!CanInstall())
        {
#if ANDROID
            var intent = new Android.Content.Intent(Android.Provider.Settings.ActionManageUnknownAppSources,
                Android.Net.Uri.Parse("package:" + AppInfo.Current.PackageName));
            intent.AddFlags(Android.Content.ActivityFlags.NewTask);
            Android.App.Application.Context.StartActivity(intent);
#endif
            Error = "Libere \"Permitir desta fonte\" para a Central do PC, volte aqui e toque em Atualizar de novo. É só na primeira vez.";
            Notify();
            return;
        }
        var file = await DownloadAsync(u);
        await InstallAsync(file, background: false);
    }

    /// <summary>O Android deixa este app instalar APKs ("instalar apps desconhecidos").</summary>
    public static bool CanInstall()
    {
#if ANDROID
        if (OperatingSystem.IsAndroidVersionAtLeast(26))
            return Android.App.Application.Context.PackageManager?.CanRequestPackageInstalls() != false;
#endif
        return true;
    }

    static async Task InstallAsync(string file, bool background)
    {
        Error = null;
        Installing = true;
        Notify();
        try
        {
#if ANDROID
            try
            {
                await Droid.SelfInstaller.InstallAsync(file, background);
                // O resultado chega no UpdateReceiver. Se nada acontecer (tela de confirmação fechada), libera o botão.
                _ = Task.Delay(TimeSpan.FromSeconds(90)).ContinueWith(_ => InstallResult(null));
                return;
            }
            catch (Exception) when (!background) { }
            // Plano B: o instalador de pacotes do Android, como antes
            await Launcher.Default.OpenAsync(new OpenFileRequest("Instalar a Central do PC",
                new ReadOnlyFile(file, "application/vnd.android.package-archive")));
#endif
            Installing = false;
            Notify();
        }
        catch (Exception ex)
        {
            Installing = false;
            Error = background ? null : "Não foi possível abrir o instalador: " + ex.Message;
            Notify();
        }
    }

    /// <summary>Resposta do Android sobre a instalação (sucesso fecha o app, então só chegam as outras).</summary>
    public static void InstallResult(string? error)
    {
        if (!Installing && error == null) return;
        Installing = false;
        if (error != null) Error = error;
        Notify();
    }

    static bool OnWifi()
    {
        try
        {
            var p = Connectivity.Current.ConnectionProfiles;
            return p.Contains(ConnectionProfile.WiFi) || p.Contains(ConnectionProfile.Ethernet);
        }
        catch { return false; }
    }

    static string Sha(string path)
    {
        using var fs = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(fs));
    }
}
