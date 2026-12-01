using Android.Content;
using AndroidX.Core.Content.PM;
using AndroidX.Core.Graphics.Drawable;

namespace ControleVentoinhasMobile.Services;

public static partial class ProfileShortcuts
{
    static partial void Publish(List<string> profiles)
    {
        var ctx = Android.App.Application.Context;
        // Dois lugares ficam para os atalhos fixos "Comando de voz" e "Modo jogo"
        int max = Math.Min(2, ShortcutManagerCompat.GetMaxShortcutCountPerActivity(ctx) - 2);
        var list = new List<ShortcutInfoCompat>();
        foreach (var name in profiles.Take(max))
        {
            var intent = new Intent(Intent.ActionView, Android.Net.Uri.Parse("cventoinhas://perfil?nome=" + Uri.EscapeDataString(name)));
            intent.SetPackage(ctx.PackageName);
            list.Add(new ShortcutInfoCompat.Builder(ctx, "perfil:" + name)
                .SetShortLabel(name.Length > 20 ? name[..20] : name)
                .SetLongLabel("Perfil " + name + " no PC")
                .SetIcon(IconCompat.CreateWithResource(ctx, Resource.Mipmap.appicon))
                .SetIntent(intent)
                .Build());
        }
        ShortcutManagerCompat.SetDynamicShortcuts(ctx, list);
    }
}
