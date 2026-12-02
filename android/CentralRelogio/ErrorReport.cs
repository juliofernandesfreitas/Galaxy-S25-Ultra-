using System.Text;
using System.Text.Json;
using Android.Content;
using Android.Gms.Extensions;
using Android.Gms.Wearable;

namespace CentralRelogio;

/// <summary>
/// Relatórios de erro do relógio para o celular: o app guarda cada relatório numa fila em arquivo (erros.jsonl, até 30) e manda ao
/// celular pelo Bluetooth (Wear Data Layer, caminho /cv/erro). O relatório só sai da fila quando o envio é aceito; sem celular por
/// perto ele fica esperando. O mesmo erro entra no máximo uma vez a cada 30 min.
/// </summary>
static class ErrorReport
{
    public const string Path = "/cv/erro";
    const int MaxQueue = 30, MaxBytes = 8000;
    const long RepeatMs = 30 * 60_000, FlushEveryMs = 20_000;

    static readonly object L = new();
    static readonly Dictionary<string, long> Seen = new();
    static Context? _ctx;
    static long _flushedAt;
    static int _flushing;

    static long Now => Java.Lang.JavaSystem.CurrentTimeMillis();
    static string QueueFile => System.IO.Path.Combine(_ctx!.FilesDir!.AbsolutePath, "erros.jsonl");

    /// <summary>Guarda o contexto e liga os ganchos de queda. Pode ser chamado de vários pontos (tela, serviço); só vale a 1ª vez.</summary>
    public static void Install(Context ctx)
    {
        if (_ctx != null) return;
        _ctx = ctx.ApplicationContext ?? ctx;
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Add("queda", "O app do relógio fechou", e.ExceptionObject?.ToString() ?? "sem detalhe");
        TaskScheduler.UnobservedTaskException += (_, e) => Add("falha", "Falha em segundo plano", e.Exception?.ToString() ?? "sem detalhe");
        Android.Runtime.AndroidEnvironment.UnhandledExceptionRaiser += (_, e) => Add("queda", "O app do relógio fechou", e.Exception?.ToString() ?? "sem detalhe");
        _ = FlushAsync(force: true); // o que ficou da última vez (por exemplo uma queda, que gravou mas não deu tempo de enviar)
    }

    /// <summary>Entra na fila e tenta enviar. O mesmo tipo e título só repete depois de 30 min.</summary>
    public static void Add(string kind, string title, string detail)
    {
        if (_ctx == null) return;
        try
        {
            string sig = kind + "|" + title;
            lock (L)
            {
                if (Seen.TryGetValue(sig, out long at) && Now - at < RepeatMs) return;
                Seen[sig] = Now;
                string text = Cut(detail + "\n\n" + Snapshot(), MaxBytes);
                var line = JsonSerializer.Serialize(new { id = Guid.NewGuid().ToString("N")[..12], at = Now, v = Diag.Version(_ctx), kind, title, text });
                var lines = ReadLines();
                lines.Add(line);
                if (lines.Count > MaxQueue) lines.RemoveRange(0, lines.Count - MaxQueue);
                File.WriteAllLines(QueueFile, lines);
            }
            _ = FlushAsync(force: true);
        }
        catch { }
    }

    static List<string> ReadLines()
    {
        try { return File.Exists(QueueFile) ? File.ReadAllLines(QueueFile).Where(x => x.Length > 0).ToList() : new(); }
        catch { return new(); }
    }

    /// <summary>Corta em no máximo <paramref name="max"/> bytes de UTF‑8 sem partir uma letra no meio.</summary>
    public static string Cut(string s, int max)
    {
        if (Encoding.UTF8.GetByteCount(s) <= max) return s;
        var b = Encoding.UTF8.GetBytes(s);
        int n = max;
        while (n > 0 && (b[n] & 0xC0) == 0x80) n--;
        return Encoding.UTF8.GetString(b, 0, n) + "…";
    }

    /// <summary>Manda a fila ao celular (um envio por vez; sem pressa se não for forçado). Quem não foi aceito fica para a próxima.</summary>
    public static async Task FlushAsync(bool force = false)
    {
        if (_ctx == null || (!force && Now - _flushedAt < FlushEveryMs)) return;
        if (Interlocked.Exchange(ref _flushing, 1) == 1) return;
        try
        {
            _flushedAt = Now;
            List<string> pending;
            lock (L) pending = ReadLines();
            if (pending.Count == 0) return;
            string? node = await NearestNodeAsync();
            if (node == null) return;
            var sent = new HashSet<string>();
            foreach (var line in pending)
            {
                try
                {
                    await WearableClass.GetMessageClient(_ctx).SendMessage(node, Path, Encoding.UTF8.GetBytes(line)).AsAsync<Java.Lang.Object>();
                    sent.Add(line);
                }
                catch { break; } // celular saiu do alcance: o resto espera
            }
            if (sent.Count > 0) lock (L) File.WriteAllLines(QueueFile, ReadLines().Where(x => !sent.Contains(x)));
        }
        catch { }
        finally { Interlocked.Exchange(ref _flushing, 0); }
    }

    static async Task<string?> NearestNodeAsync()
    {
        var nodes = await WearableClass.GetNodeClient(_ctx!).GetConnectedNodes().AsAsync<Android.Runtime.JavaList>();
        string? id = null;
        foreach (var o in nodes)
        {
            if (o is not Java.Lang.Object jo || Android.Runtime.Extensions.JavaCast<INode>(jo) is not { } n) continue;
            id = n.Id;
            if (n.IsNearby) break;
        }
        return id;
    }

    /// <summary>O estado da conexão no momento do erro (sem token nem código de pareamento).</summary>
    public static string Snapshot()
    {
        var ctx = _ctx!;
        var sb = new StringBuilder();
        try
        {
            sb.AppendLine($"Relógio: {Diag.Version(ctx)} · {Android.OS.Build.Model} · Android {Android.OS.Build.VERSION.Release}");
            sb.AppendLine($"Modo: {PcStore.Mode(ctx)} · celular: {PcStore.PhoneKind()} · último canal: {(PcStore.Channel == "" ? "nenhum" : PcStore.Channel)}");
            sb.AppendLine("Túnel: " + Diag.VpnState(ctx).Text);
            sb.AppendLine("Direto: " + (Diag.DirectReason(ctx) ?? "pareado"));
            foreach (var k in new[] { "bt", "cloud", "wifi", "tailscale" })
            {
                var r = Diag.Get(k);
                if (r != null) sb.AppendLine($"{k}: {(r.Ok ? "ok" : "falhou: " + r.Error)} ({Math.Max(0, (Now - r.At) / 1000)} s atrás)");
            }
        }
        catch (Exception ex) { sb.AppendLine("(sem estado: " + ex.GetType().Name + ")"); }
        return sb.ToString().TrimEnd();
    }
}
