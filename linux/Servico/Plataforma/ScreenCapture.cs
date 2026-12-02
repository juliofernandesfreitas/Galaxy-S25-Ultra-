using System.Diagnostics;

namespace ControleVentoinhas;

/// <summary>
/// Foto da tela do PC para o celular (Linux). O serviço roda como root, sem tela: acha a sessão gráfica ativa
/// (loginctl) e roda, como o usuário dela, a ferramenta de captura que existir: grim (Sway, Hyprland), spectacle
/// (KDE), gnome-screenshot, import/scrot/maim/ffmpeg (X11). Depois reduz e converte para JPEG com ffmpeg ou
/// ImageMagick, se tiver; senão manda como saiu. Uma foto por vez (o servidor já segura).
/// </summary>
public static class ScreenCapture
{
    public static bool Supported => true;
    public static string? Problem { get; private set; }
    static (int W, int H) _last;

    public static List<ScreenInfo> Screens() => new() { new ScreenInfo(0, "Tela inteira", _last.W, _last.H, true) };

    sealed record Session(string User, int Uid, string Type, string? Display);

    public static ScreenShot? Capture(int screen, int maxWidth, int quality)
    {
        var s = ActiveSession();
        if (s == null) { Problem = "Ninguém está com a tela do PC aberta agora (nenhuma sessão gráfica ativa)."; return null; }

        string dir = Path.Combine(Path.GetTempPath(), "centraldopc-tela-" + Guid.NewGuid().ToString("N")[..10]);
        Directory.CreateDirectory(dir);
        try
        {
            Chown(dir, s.Uid);
            string? raw = Shoot(s, dir, out var tried);
            if (raw == null)
            {
                Problem = tried.Count == 0
                    ? (s.Type == "wayland"
                        ? "Nenhuma ferramenta de foto da tela encontrada. Instale o grim (Sway, Hyprland), o Spectacle (KDE) ou o gnome-screenshot (GNOME)."
                        : "Nenhuma ferramenta de foto da tela encontrada. Instale o ImageMagick, o scrot ou o maim.")
                    : $"O sistema não deixou tirar a foto da tela (tentei {string.Join(", ", tried)})."
                      + (s.Type == "wayland" ? " No GNOME com Wayland, outros programas não podem copiar a tela: use a sessão \"GNOME no Xorg\" ou o KDE." : "");
                return null;
            }
            var bytes = File.ReadAllBytes(raw);
            var size = ImageSize(bytes);
            if (size.W > 0) _last = size;
            int w = Math.Min(maxWidth, size.W > 0 ? size.W : maxWidth);
            string jpg = Path.Combine(dir, "saida.jpg");
            int q = Math.Clamp((int)Math.Round(31 - (quality - 20) / 75.0 * 29), 2, 31);   // 95 → 2 (melhor), 20 → 31
            if ((Has("ffmpeg") && Run("ffmpeg", null, 15000, "-y", "-loglevel", "error", "-i", raw, "-vf", $"scale='min({w},iw)':-2", "-q:v", q.ToString(), "-frames:v", "1", jpg))
                || (Has("magick") && Run("magick", null, 15000, raw, "-resize", $"{w}x>", "-quality", quality.ToString(), jpg))
                || (Has("convert") && Run("convert", null, 15000, raw, "-resize", $"{w}x>", "-quality", quality.ToString(), jpg)))
            {
                if (File.Exists(jpg) && new FileInfo(jpg).Length > 0) bytes = File.ReadAllBytes(jpg);
            }
            Problem = null;
            bool isJpeg = bytes.Length > 2 && bytes[0] == 0xFF && bytes[1] == 0xD8;
            return new ScreenShot(bytes, isJpeg ? "image/jpeg" : "image/png", size.W, size.H);
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    static string? Shoot(Session s, string dir, out List<string> tried)
    {
        tried = new List<string>();
        var env = Env(s);
        string png = Path.Combine(dir, "tela.png");
        var tools = new List<(string Tool, string[] Args)>();
        if (s.Type == "wayland")
        {
            tools.Add(("grim", new[] { png }));
            tools.Add(("spectacle", new[] { "-b", "-n", "-f", "-o", png }));
            tools.Add(("gnome-screenshot", new[] { "-f", png }));
        }
        else
        {
            tools.Add(("import", new[] { "-window", "root", png }));
            tools.Add(("scrot", new[] { "-o", png }));
            tools.Add(("maim", new[] { png }));
            tools.Add(("spectacle", new[] { "-b", "-n", "-f", "-o", png }));
            tools.Add(("gnome-screenshot", new[] { "-f", png }));
            tools.Add(("ffmpeg", new[] { "-y", "-loglevel", "error", "-f", "x11grab", "-i", env.GetValueOrDefault("DISPLAY", ":0"), "-frames:v", "1", png }));
        }
        foreach (var (tool, args) in tools)
        {
            if (!Has(tool)) continue;
            tried.Add(tool);
            try { File.Delete(png); } catch { }
            var all = new List<string> { "-u", s.User, "--", "env" };
            all.AddRange(env.Select(kv => $"{kv.Key}={kv.Value}"));
            all.Add(tool);
            all.AddRange(args);
            Run("runuser", null, 12000, all.ToArray());
            if (File.Exists(png) && new FileInfo(png).Length > 100) return png;
        }
        return null;
    }

    static Dictionary<string, string> Env(Session s)
    {
        string run = $"/run/user/{s.Uid}";
        var env = new Dictionary<string, string>
        {
            ["XDG_RUNTIME_DIR"] = run,
            ["DBUS_SESSION_BUS_ADDRESS"] = $"unix:path={run}/bus",
            ["DISPLAY"] = string.IsNullOrEmpty(s.Display) ? ":0" : s.Display!,
        };
        try
        {
            var way = Directory.GetFiles(run, "wayland-*").Select(Path.GetFileName).FirstOrDefault(n => n != null && !n.EndsWith(".lock"));
            if (way != null) env["WAYLAND_DISPLAY"] = way;
            var auth = Directory.GetFiles(run, ".mutter-Xwaylandauth.*").Concat(Directory.GetFiles(run, "xauth_*")).FirstOrDefault()
                       ?? new[] { Path.Combine(run, "gdm", "Xauthority"), Path.Combine("/home", s.User, ".Xauthority") }.FirstOrDefault(File.Exists);
            if (auth != null) env["XAUTHORITY"] = auth;
        }
        catch { }
        return env;
    }

    /// <summary>A sessão gráfica ativa (a que está na tela agora).</summary>
    static Session? ActiveSession()
    {
        var ids = new List<string>();
        foreach (var line in Output("loginctl", "list-sessions", "--no-legend").Split('\n'))
        {
            var p = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (p.Length > 0) ids.Add(p[0]);
        }
        Session? best = null;
        foreach (var id in ids)
        {
            var kv = new Dictionary<string, string>();
            foreach (var line in Output("loginctl", "show-session", id, "-p", "Type", "-p", "Name", "-p", "User", "-p", "Active", "-p", "Display", "-p", "Remote").Split('\n'))
            {
                int i = line.IndexOf('=');
                if (i > 0) kv[line[..i]] = line[(i + 1)..].Trim();
            }
            if (kv.GetValueOrDefault("Type") is not ("wayland" or "x11") || kv.GetValueOrDefault("Remote") == "yes") continue;
            if (!int.TryParse(kv.GetValueOrDefault("User"), out int uid) || uid < 1000) continue;
            var s = new Session(kv.GetValueOrDefault("Name") ?? "", uid, kv["Type"], kv.GetValueOrDefault("Display"));
            if (kv.GetValueOrDefault("Active") == "yes") return s;
            best ??= s;
        }
        return best;
    }

    /// <summary>Largura e altura de um PNG ou JPEG (0 se não reconhecer).</summary>
    static (int W, int H) ImageSize(byte[] b)
    {
        if (b.Length > 24 && b[0] == 0x89 && b[1] == 'P')
            return ((b[16] << 24) | (b[17] << 16) | (b[18] << 8) | b[19], (b[20] << 24) | (b[21] << 16) | (b[22] << 8) | b[23]);
        if (b.Length > 4 && b[0] == 0xFF && b[1] == 0xD8)
        {
            int i = 2;
            while (i + 9 < b.Length)
            {
                if (b[i] != 0xFF) { i++; continue; }
                byte m = b[i + 1];
                int len = (b[i + 2] << 8) | b[i + 3];
                if (m is >= 0xC0 and <= 0xC3) return ((b[i + 7] << 8) | b[i + 8], (b[i + 5] << 8) | b[i + 6]);
                i += 2 + len;
            }
        }
        return (0, 0);
    }

    static readonly Dictionary<string, bool> Found = new();

    static bool Has(string tool)
    {
        lock (Found)
        {
            if (Found.TryGetValue(tool, out var f)) return f;
            var path = (Environment.GetEnvironmentVariable("PATH") ?? "/usr/bin:/bin") + ":/usr/local/bin:/usr/bin:/bin";
            f = path.Split(':').Any(d => d.Length > 0 && File.Exists(Path.Combine(d, tool)));
            Found[tool] = f;
            return f;
        }
    }

    static bool Run(string file, string? stdout, int timeoutMs, params string[] args)
    {
        try
        {
            var psi = new ProcessStartInfo(file) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var a in args) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi);
            if (p == null) return false;
            _ = p.StandardOutput.ReadToEndAsync();
            _ = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(timeoutMs)) { try { p.Kill(true); } catch { } return false; }
            return p.ExitCode == 0;
        }
        catch { return false; }
    }

    static string Output(string file, params string[] args)
    {
        try
        {
            var psi = new ProcessStartInfo(file) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var a in args) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi);
            if (p == null) return "";
            var t = p.StandardOutput.ReadToEndAsync();
            if (!p.WaitForExit(5000)) { try { p.Kill(); } catch { } return ""; }
            return t.Result;
        }
        catch { return ""; }
    }

    [System.Runtime.InteropServices.DllImport("libc", SetLastError = true)] static extern int chown(string path, int owner, int group);

    static void Chown(string path, int uid)
    {
        try
        {
            if (Environment.UserName == "root") chown(path, uid, -1);
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        catch { }
    }
}
