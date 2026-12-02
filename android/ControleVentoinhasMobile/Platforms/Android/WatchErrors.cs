using System.Text;
using System.Text.Json;
using Android.App;
using Android.Content;
using AndroidX.Core.App;
using ControleVentoinhasMobile.Background;

namespace ControleVentoinhasMobile;

/// <summary>
/// Relatórios de erro que o relógio manda (Central do PC Relógio 1.14+, caminho /cv/erro): {id, at, v, kind, title, text}.
/// Guarda em relatorios-relogio.log (os últimos 64 KB) e avisa com uma notificação; tocar nela abre o "compartilhar" com o texto.
/// </summary>
static class WatchErrors
{
    public const string Path = "/cv/erro";
    const int KeepBytes = 64 * 1024;
    static readonly object L = new();
    static readonly Queue<string> Recent = new();
    static int _next = 3000;

    static string LogFile(Context ctx) => System.IO.Path.Combine(ctx.FilesDir!.AbsolutePath, "relatorios-relogio.log");

    public static void Receive(Context ctx, byte[] data)
    {
        try
        {
            using var doc = JsonDocument.Parse(data);
            var r = doc.RootElement;
            string id = Str(r, "id"), title = Str(r, "title"), text = Str(r, "text"), ver = Str(r, "v");
            if (title.Length == 0 && text.Length == 0) return;
            lock (L)
            {
                if (id.Length > 0)
                {
                    if (Recent.Contains(id)) return; // o relógio reenviou: já está guardado
                    Recent.Enqueue(id);
                    while (Recent.Count > 50) Recent.Dequeue();
                }
                long at = r.TryGetProperty("at", out var av) && av.TryGetInt64(out long ms) ? ms : DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                string when = DateTimeOffset.FromUnixTimeMilliseconds(at).ToLocalTime().ToString("dd/MM/yyyy HH:mm:ss");
                string entry = $"=== {when} · {Str(r, "kind")} · {ver} ===\n{title}\n{text}\n\n";
                Append(LogFile(ctx), entry);
            }
            Notify(ctx, "Relatório do relógio: " + title, text, $"Relatório de erro do relógio ({ver})\n{title}\n\n{text}");
        }
        catch { } // mensagem que não é um relatório válido: ignora
    }

    static string Str(JsonElement r, string name) => r.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    static void Append(string file, string entry)
    {
        try
        {
            string all = (File.Exists(file) ? File.ReadAllText(file) : "") + entry;
            var b = Encoding.UTF8.GetBytes(all);
            if (b.Length > KeepBytes)
            {
                int start = b.Length - KeepBytes;
                while (start < b.Length && (b[start] & 0xC0) == 0x80) start++;
                all = Encoding.UTF8.GetString(b, start, b.Length - start);
            }
            File.WriteAllText(file, all);
        }
        catch { }
    }

    static void Notify(Context ctx, string title, string text, string share)
    {
        Notifications.EnsureChannels(ctx);
        int k = Array.FindIndex(Notifications.Kinds, x => x.Kind == "rel");
        var send = new Intent(Intent.ActionSend);
        send.SetType("text/plain");
        send.PutExtra(Intent.ExtraText, share);
        var chooser = Intent.CreateChooser(send, "Enviar relatório do relógio")!;
        chooser.AddFlags(ActivityFlags.NewTask);
        int id = _next++;
        var pi = PendingIntent.GetActivity(ctx, id, chooser, PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent);
        string shown = text.Length > 600 ? text[..600] + "…" : text;
        var b = new NotificationCompat.Builder(ctx, Notifications.ChannelAlerts + "_rel");
        if (k >= 0) b.SetVibrate(Notifications.Kinds[k].Pattern);
        var n = b
            .SetSmallIcon(Resource.Drawable.ic_stat_fan)
            .SetContentTitle(title)
            .SetContentText("Toque para compartilhar o relatório")
            .SetStyle(new NotificationCompat.BigTextStyle().BigText(shown + "\n\nToque para compartilhar."))
            .SetColor(unchecked((int)0xFFF59E0B))
            .SetAutoCancel(true)
            .SetContentIntent(pi)
            .Build();
        try { NotificationManagerCompat.From(ctx).Notify(id, n); } catch { } // sem permissão: o relatório continua no arquivo
    }
}
