using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace ControleVentoinhas.Linux;

/// <summary>Um aviso do serviço (a janela mostra os novos e a área de trabalho recebe uma notificação).</summary>
public sealed record LocalEvent(long Id, DateTime Time, string Title, string Text, bool Urgent, string? Page);

/// <summary>
/// Avisos na área de trabalho de quem está logado. O serviço roda como root, sem tela: manda a notificação
/// para a sessão de cada usuário (notify-send, ou gdbus quando ele não estiver instalado).
/// </summary>
static class Desktop
{
    static readonly ConcurrentQueue<LocalEvent> Recent = new();
    static long _next;

    public static void Notify(string title, string text, bool urgent = false, string? page = null)
    {
        var e = new LocalEvent(Interlocked.Increment(ref _next), DateTime.Now, title, text, urgent, page);
        Recent.Enqueue(e);
        while (Recent.Count > 40 && Recent.TryDequeue(out _)) { }
        Console.WriteLine($"[aviso] {title}: {text}");
        if (Linux.Sysfs.Simulated) return;
        _ = Task.Run(() => Send(title, text, urgent));
    }

    public static List<LocalEvent> Since(long id) => Recent.Where(e => e.Id > id).ToList();
    public static long LastId => Interlocked.Read(ref _next);

    static void Send(string title, string text, bool urgent)
    {
        foreach (var (user, uid) in Users())
        {
            string bus = $"DBUS_SESSION_BUS_ADDRESS=unix:path=/run/user/{uid}/bus";
            if (Run("runuser", new[] { "-u", user, "--", "env", bus, "notify-send", "-a", "Central do PC", "-i", "centraldopc",
                    "-u", urgent ? "critical" : "normal", title, text })) continue;
            Run("runuser", new[] { "-u", user, "--", "env", bus, "gdbus", "call", "--session", "--dest", "org.freedesktop.Notifications",
                "--object-path", "/org/freedesktop/Notifications", "--method", "org.freedesktop.Notifications.Notify",
                "Central do PC", "0", "centraldopc", title, text, "[]", "{}", "8000" });
        }
    }

    /// <summary>Usuários com sessão aberta (têm /run/user/UID/bus).</summary>
    static IEnumerable<(string User, int Uid)> Users()
    {
        var list = new List<(string, int)>();
        try
        {
            var names = new Dictionary<int, string>();
            foreach (var line in File.ReadLines("/etc/passwd"))
            {
                var p = line.Split(':');
                if (p.Length > 2 && int.TryParse(p[2], out int u)) names[u] = p[0];
            }
            foreach (var d in Directory.GetDirectories("/run/user"))
                if (int.TryParse(Path.GetFileName(d), out int uid) && uid >= 1000 && File.Exists(Path.Combine(d, "bus")) && names.TryGetValue(uid, out var n))
                    list.Add((n, uid));
        }
        catch { }
        return list;
    }

    static bool Run(string file, string[] args)
    {
        try
        {
            var psi = new ProcessStartInfo(file) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var a in args) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi);
            if (p == null) return false;
            if (!p.WaitForExit(8000)) { try { p.Kill(); } catch { } return false; }
            return p.ExitCode == 0;
        }
        catch { return false; }
    }
}

/// <summary>Arquivos com dono e permissão (o token da janela só pode ser lido por quem administra o PC).</summary>
static class Unix
{
    [DllImport("libc", SetLastError = true)] static extern int chown(string path, int owner, int group);

    /// <summary>Grupo dos administradores: sudo (Ubuntu, Mint, Debian), wheel (Fedora, Arch, openSUSE) ou admin.</summary>
    public static (string Name, int Gid)? AdminGroup()
    {
        try
        {
            var groups = new Dictionary<string, int>();
            foreach (var line in File.ReadLines("/etc/group"))
            {
                var p = line.Split(':');
                if (p.Length > 2 && int.TryParse(p[2], out int g)) groups[p[0]] = g;
            }
            foreach (var n in new[] { "sudo", "wheel", "admin" })
                if (groups.TryGetValue(n, out var gid)) return (n, gid);
        }
        catch { }
        return null;
    }

    /// <summary>Grava o arquivo legível só pelo root e pelo grupo dos administradores (0640).</summary>
    public static void WriteForAdmins(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string tmp = path + ".tmp";
        File.WriteAllText(tmp, text);
        File.SetUnixFileMode(tmp, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead);
        if (Environment.UserName == "root" && AdminGroup() is var (_, gid)) chown(tmp, 0, gid);
        File.Move(tmp, path, true);
    }

    /// <summary>Grava o arquivo legível só pelo dono (0600).</summary>
    public static void WritePrivate(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string tmp = path + ".tmp";
        File.WriteAllText(tmp, text);
        File.SetUnixFileMode(tmp, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        File.Move(tmp, path, true);
    }
}
