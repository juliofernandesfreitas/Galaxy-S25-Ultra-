using System.Security.Cryptography;
using ControleVentoinhasMobile.Views;

namespace ControleVentoinhasMobile.Services;

/// <summary>
/// Atualizar o app pelo PC: o programa do PC leva o APK novo junto e serve pela rede local
/// (GET /api/app e /api/app/apk). O app compara com a própria versão, baixa e abre o instalador do Android.
/// </summary>
public static class AppUpdater
{
    static AppUpdateDto? _last;
    static DateTime _checkedAt;
    static bool _busy;

    public static int CurrentCode => int.TryParse(AppInfo.Current.BuildString, out var c) ? c : 0;

    /// <summary>Versão mais nova disponível no PC, ou null (sem novidade, servidor antigo ou sem APK no PC).</summary>
    public static async Task<AppUpdateDto?> CheckAsync(bool force = false)
    {
        if (!force && (DateTime.UtcNow - _checkedAt).TotalMinutes < 5) return Newer(_last);
        var api = LiveService.Instance.Api;
        if (api == null) return null;
        try { _last = await api.GetAsync<AppUpdateDto>("/api/app"); }
        catch { _last = null; }
        _checkedAt = DateTime.UtcNow;
        return Newer(_last);
    }

    static AppUpdateDto? Newer(AppUpdateDto? u)
    {
        if (u == null) return null;
        if (u.VersionCode is { } code) return code > CurrentCode ? u : null;
        // Sem versão no PC: oferece se o arquivo for diferente do instalado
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
            {
                using var fs = File.OpenRead(apk);
                _installedSha = Convert.ToHexString(SHA256.HashData(fs));
            }
        }
        catch { }
#endif
        return _installedSha;
    }

    public static View Card(AppUpdateDto u, Page page)
    {
        var status = Ui.Sub($"Versão {u.VersionName ?? "nova"} pronta no PC ({u.Size / 1024f / 1024f:0.0} MB). Você está na {AppInfo.Current.VersionString}.", 14);
        var bar = Ui.Meter(Ui.Teal);
        bar.IsVisible = false;
        var go = new Button
        {
            Text = "⬇  ATUALIZAR", FontFamily = Ui.FontHudBold, CharacterSpacing = 2, CornerRadius = 4, HeightRequest = 50,
            BackgroundColor = Ui.Teal, TextColor = Ui.OnAccent, Margin = new Thickness(0, 10, 0, 0),
        };
        go.Clicked += async (_, _) =>
        {
            go.IsEnabled = false;
            bar.IsVisible = true;
            try
            {
                await DownloadAndInstallAsync(u, p => MainThread.BeginInvokeOnMainThread(() =>
                {
                    bar.Progress = p;
                    go.Text = $"BAIXANDO… {p * 100:0}%";
                }));
                go.Text = "⬇  INSTALAR DE NOVO";
                status.Text = "Confirme a instalação na tela do Android. Seus dados e o pareamento continuam.";
            }
            catch (Exception ex)
            {
                go.Text = "⬇  TENTAR DE NOVO";
                status.Text = ex.Message;
            }
            finally { go.IsEnabled = true; }
        };
        return new ContentView
        {
            Margin = new Thickness(0, 0, 0, 6),
            Content = Ui.Card(new VerticalStackLayout { Children = { Ui.Caption("Atualização do app", Ui.Teal), Ui.Bold("Nova versão no PC", 19), status, bar, go } }, 14, Ui.Teal)
        };
    }

    public static async Task DownloadAndInstallAsync(AppUpdateDto u, Action<double> progress)
    {
        if (_busy) return;
        _busy = true;
        try
        {
            var api = LiveService.Instance.Api ?? throw new InvalidOperationException("Sem PC conectado.");
#if ANDROID
            if (OperatingSystem.IsAndroidVersionAtLeast(26) &&
                Platform.CurrentActivity?.PackageManager?.CanRequestPackageInstalls() == false)
            {
                // Primeira vez: o Android pede para liberar "instalar apps desconhecidos" para este app
                var intent = new Android.Content.Intent(Android.Provider.Settings.ActionManageUnknownAppSources,
                    Android.Net.Uri.Parse("package:" + AppInfo.Current.PackageName));
                Platform.CurrentActivity!.StartActivity(intent);
                throw new InvalidOperationException("Libere \"Permitir desta fonte\" para a Central do PC, volte aqui e toque em Atualizar de novo.");
            }
#endif
            string dir = Path.Combine(FileSystem.CacheDirectory, "atualizacao");
            Directory.CreateDirectory(dir);
            foreach (var old in Directory.GetFiles(dir)) try { File.Delete(old); } catch { }
            string path = Path.Combine(dir, $"CentralDoPC-{u.VersionName ?? "nova"}.apk");

            await api.DownloadToFileAsync("/api/app/apk", path, u.Size, progress);

            if (!string.IsNullOrEmpty(u.Sha256))
            {
                await using var fs = File.OpenRead(path);
                var hash = Convert.ToHexString(await SHA256.HashDataAsync(fs));
                if (!hash.Equals(u.Sha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("O arquivo chegou corrompido. Tente de novo.");
            }

            await Launcher.Default.OpenAsync(new OpenFileRequest("Instalar a Central do PC",
                new ReadOnlyFile(path, "application/vnd.android.package-archive")));
        }
        finally { _busy = false; }
    }
}
