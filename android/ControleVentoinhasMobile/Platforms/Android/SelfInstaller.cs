using Android.App;
using Android.Content;
using Android.Content.PM;
using AndroidX.Core.App;
using ControleVentoinhasMobile.Services;

namespace ControleVentoinhasMobile.Droid;

/// <summary>
/// Instala a versão nova pelo PackageInstaller do Android. No Android 12 ou mais novo, um app que se atualiza
/// sozinho não precisa de confirmação (UPDATE_PACKAGES_WITHOUT_USER_ACTION); nos outros o Android mostra a tela
/// de "Atualizar" e o UpdateReceiver abre essa tela.
/// </summary>
static class SelfInstaller
{
    public const string ActionStatus = "com.juliofreitas.controleventoinhas.UPDATE_STATUS";
    public const string ExtraBackground = "background";

    public static async Task InstallAsync(string apk, bool background)
    {
        var ctx = Android.App.Application.Context;
        var installer = ctx.PackageManager!.PackageInstaller;
        var p = new PackageInstaller.SessionParams(PackageInstallMode.FullInstall);
        p.SetAppPackageName(ctx.PackageName);
        if (OperatingSystem.IsAndroidVersionAtLeast(31))
            p.SetRequireUserAction((int)PackageInstallUserAction.NotRequired);
        if (OperatingSystem.IsAndroidVersionAtLeast(33))
            p.SetPackageSource((int)PackageSource.DownloadedFile);

        int id = installer.CreateSession(p);
        var session = installer.OpenSession(id);
        try
        {
            long length = new FileInfo(apk).Length;
            using (var input = File.OpenRead(apk))
            using (var output = session.OpenWrite("CentralDoPC.apk", 0, length))
            {
                await input.CopyToAsync(output);
                session.Fsync(output);
            }
            var intent = new Intent(ctx, typeof(UpdateReceiver)).SetAction(ActionStatus).PutExtra(ExtraBackground, background);
            var flags = PendingIntentFlags.UpdateCurrent;
            if (OperatingSystem.IsAndroidVersionAtLeast(31)) flags |= PendingIntentFlags.Mutable; // o Android preenche o resultado
            var pending = PendingIntent.GetBroadcast(ctx, id, intent, flags)!;
            session.Commit(pending.IntentSender);
        }
        catch
        {
            try { session.Abandon(); } catch { }
            throw;
        }
        finally
        {
            try { session.Close(); } catch { }
        }
    }
}

/// <summary>Resultado da instalação: abre a confirmação do Android quando ele pedir, ou mostra o erro no app.</summary>
[BroadcastReceiver(Name = "com.juliofreitas.controleventoinhas.UpdateReceiver", Exported = false)]
public class UpdateReceiver : BroadcastReceiver
{
    public override void OnReceive(Context? context, Intent? intent)
    {
        if (context == null || intent == null) return;
        var status = (PackageInstallStatus)intent.GetIntExtra(PackageInstaller.ExtraStatus, (int)PackageInstallStatus.Failure);
        switch (status)
        {
            case PackageInstallStatus.PendingUserAction:
                var confirm = ConfirmIntent(intent);
                if (confirm != null && AppUpdater.InForeground)
                {
                    confirm.AddFlags(ActivityFlags.NewTask);
                    context.StartActivity(confirm);
                }
                else
                {
                    // Fora da tela não dá para perguntar: cancela e deixa o botão Atualizar no app
                    int id = intent.GetIntExtra(PackageInstaller.ExtraSessionId, -1);
                    if (id >= 0) try { context.PackageManager?.PackageInstaller.AbandonSession(id); } catch { }
                    MainThreadResult(null);
                }
                break;
            case PackageInstallStatus.Success:
                break;
            case PackageInstallStatus.FailureAborted:
                MainThreadResult("Instalação cancelada. Toque em Atualizar agora quando quiser.");
                break;
            default:
                var msg = intent.GetStringExtra(PackageInstaller.ExtraStatusMessage);
                MainThreadResult("O Android não instalou a versão nova" + (string.IsNullOrWhiteSpace(msg) ? "." : $": {msg}"));
                break;
        }
    }

    static void MainThreadResult(string? error) =>
        Microsoft.Maui.ApplicationModel.MainThread.BeginInvokeOnMainThread(() => AppUpdater.InstallResult(error));

    static Intent? ConfirmIntent(Intent intent)
    {
        if (OperatingSystem.IsAndroidVersionAtLeast(33))
            return intent.GetParcelableExtra(Intent.ExtraIntent, Java.Lang.Class.FromType(typeof(Intent))) as Intent;
#pragma warning disable CA1422
        return intent.GetParcelableExtra(Intent.ExtraIntent) as Intent;
#pragma warning restore CA1422
    }
}

/// <summary>Depois que o app se atualizou (o Android fecha o app no meio): avisa que terminou.</summary>
[BroadcastReceiver(Name = "com.juliofreitas.controleventoinhas.UpdatedReceiver", Exported = true)]
[IntentFilter(new[] { Intent.ActionMyPackageReplaced })]
public class UpdatedReceiver : BroadcastReceiver
{
    const string Channel = "atualizacao";

    public override void OnReceive(Context? context, Intent? intent)
    {
        if (context == null || intent?.Action != Intent.ActionMyPackageReplaced) return;
        try
        {
            var nm = NotificationManagerCompat.From(context);
            if (!nm.AreNotificationsEnabled()) return;
            if (OperatingSystem.IsAndroidVersionAtLeast(26))
                nm.CreateNotificationChannel(new NotificationChannelCompat.Builder(Channel, NotificationManagerCompat.ImportanceDefault)
                    .SetName("Atualizações do app").Build());

            string version = "";
            try { version = context.PackageManager?.GetPackageInfo(context.PackageName!, 0)?.VersionName ?? ""; } catch { }

            var open = context.PackageManager?.GetLaunchIntentForPackage(context.PackageName!);
            var builder = new NotificationCompat.Builder(context, Channel)
                .SetSmallIcon(Resource.Drawable.ic_stat_fan)
                .SetContentTitle("Central do PC atualizada")
                .SetContentText(string.IsNullOrEmpty(version) ? "Toque para abrir." : $"Versão {version} instalada. Toque para abrir.")
                .SetAutoCancel(true);
            if (open != null)
                builder.SetContentIntent(PendingIntent.GetActivity(context, 0, open, PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent));
            nm.Notify(2001, builder.Build());
        }
        catch { }
    }
}
