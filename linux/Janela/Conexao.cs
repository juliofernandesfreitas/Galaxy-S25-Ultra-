using System.Diagnostics;
using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Avalonia.Threading;
using ControleVentoinhasMobile.Services;

namespace CentralDoPC.Janela;

/// <summary>
/// Conversa com o serviço (centraldopc-servico), que roda como root. A chave fica em /run/centraldopc/janela.json,
/// que só os administradores do PC (grupo sudo/wheel) leem; para os outros, a janela pede a senha uma vez (pkexec).
/// As leituras chegam pelo WebSocket, como no celular.
/// </summary>
public sealed class Conexao
{
    public enum Estado { Procurando, SemServico, SemPermissao, Conectado }

    public static Conexao Atual { get; } = new();

    public Estado State { get; private set; } = Estado.Procurando;
    public string? Erro { get; private set; }
    public ApiClient? Api { get; private set; }
    public StatusDto? Status { get; private set; }
    public JsonElement? Info { get; private set; }
    public long LastEvent { get; set; } = -1;

    /// <summary>Na thread da janela.</summary>
    public event Action? StatusChanged, StateChanged;
    public event Action<JsonElement>? Event;

    CancellationTokenSource? _cts;

    public static string RunDir => Environment.GetEnvironmentVariable("CENTRALDOPC_RUN") is { Length: > 0 } r ? r : "/run/centraldopc";
    public static string ServicoBin => Environment.GetEnvironmentVariable("CENTRALDOPC_SERVICO") is { Length: > 0 } s ? s
        : File.Exists("/opt/centraldopc/servico/centraldopc-servico") ? "/opt/centraldopc/servico/centraldopc-servico"
        : Path.Combine(AppContext.BaseDirectory, "..", "servico", "centraldopc-servico");
    /// <summary>O serviço que veio junto com esta janela (no AppImage, dentro dele; no .deb, o mesmo de /opt).</summary>
    public static string ServicoEmbutido => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "servico", "centraldopc-servico"));
    static string CacheFile => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.Create), "centraldopc", "janela.json");

    public void Start()
    {
        if (_cts != null) return;
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        _ = Task.Run(() => LoopAsync(ct));
    }

    public void Restart() { Stop(); Start(); }

    public void Stop() { _cts?.Cancel(); _cts = null; }

    void SetState(Estado s, string? erro = null)
    {
        bool changed = s != State || erro != Erro;
        State = s; Erro = erro;
        if (changed) Dispatcher.UIThread.Post(() => StateChanged?.Invoke());
    }

    /// <summary>Porta e chave: o arquivo do serviço (administradores) ou a cópia guardada depois do pkexec.</summary>
    static (int Port, string Token, string? Error)? ReadKey(out bool denied)
    {
        denied = false;
        // Windows: a Central que abriu a janela entrega "porta:chave" (nada fica em disco)
        if (Environment.GetEnvironmentVariable("CENTRALDOPC_JANELA")?.Split(':') is [var p, var t] && int.TryParse(p, out var n))
            return (n, t, null);
        string path = Path.Combine(RunDir, "janela.json");
        try
        {
            var j = JsonDocument.Parse(File.ReadAllText(path)).RootElement;
            return (j.GetProperty("port").GetInt32(), j.GetProperty("token").GetString()!, j.TryGetProperty("error", out var e) ? e.GetString() : null);
        }
        catch (UnauthorizedAccessException) { denied = true; }
        catch { }
        try
        {
            var j = JsonDocument.Parse(File.ReadAllText(CacheFile)).RootElement;
            return (j.GetProperty("port").GetInt32(), j.GetProperty("token").GetString()!, null);
        }
        catch { }
        return null;
    }

    async Task LoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var key = ReadKey(out bool denied);
            if (key == null)
            {
                bool exists = File.Exists(Path.Combine(RunDir, "janela.json")) || denied;
                SetState(exists ? Estado.SemPermissao : Estado.SemServico, exists ? null : await ServiceProblemAsync());
                try { await Task.Delay(2000, ct); } catch { return; }
                continue;
            }
            var (port, token, err) = key.Value;
            var api = new ApiClient("127.0.0.1", port, token);
            try
            {
                var info = await api.GetAsync<JsonElement>("/api/local/info", ct);
                Api = api;
                Info = info;
                if (LastEvent < 0 && info.TryGetProperty("lastEvent", out var le)) LastEvent = le.GetInt64();
                SetState(Estado.Conectado);
            }
            catch (ApiException e) when (e.Status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            {
                try { File.Delete(CacheFile); } catch { }
                SetState(Estado.SemPermissao);
                try { await Task.Delay(2000, ct); } catch { return; }
                continue;
            }
            catch (OperationCanceledException) { return; }
            catch (Exception)
            {
                SetState(Estado.SemServico, err ?? await ServiceProblemAsync());
                try { await Task.Delay(2000, ct); } catch { return; }
                continue;
            }

            _ = Task.Run(() => EventsLoopAsync(api, ct));
            await WebSocketAsync(api, ct);
            if (ct.IsCancellationRequested) return;
            try { await Task.Delay(800, ct); } catch { return; }
        }
    }

    async Task WebSocketAsync(ApiClient api, CancellationToken ct)
    {
        using var ws = new ClientWebSocket();
        ws.Options.KeepAliveInterval = TimeSpan.FromSeconds(15);
        try
        {
            using (var c = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                c.CancelAfter(TimeSpan.FromSeconds(5));
                await ws.ConnectAsync(api.WebSocketUri, c.Token);
            }
            var buffer = new byte[128 * 1024];
            using var ms = new MemoryStream();
            while (ws.State == WebSocketState.Open && !ct.IsCancellationRequested)
            {
                using var rc = CancellationTokenSource.CreateLinkedTokenSource(ct);
                rc.CancelAfter(TimeSpan.FromSeconds(10));
                var r = await ws.ReceiveAsync(buffer, rc.Token);
                if (r.MessageType == WebSocketMessageType.Close) break;
                ms.Write(buffer, 0, r.Count);
                if (!r.EndOfMessage) continue;
                string text = Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length);
                ms.SetLength(0);
                try
                {
                    using var doc = JsonDocument.Parse(text);
                    if (doc.RootElement.TryGetProperty("type", out var t) && t.GetString() == "status")
                    {
                        var s = doc.RootElement.GetProperty("data").Deserialize<StatusDto>(Json.Options);
                        if (s != null) Publish(s);
                    }
                }
                catch { }
            }
        }
        catch { }
        finally
        {
            if (ws.State == WebSocketState.Open)
                try { await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "", CancellationToken.None); } catch { }
        }
    }

    /// <summary>Avisos do serviço (desligamento agendado, temperatura alta...): a janela mostra no topo.</summary>
    async Task EventsLoopAsync(ApiClient api, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && State == Estado.Conectado && Api == api)
        {
            try
            {
                var j = await api.GetAsync<JsonElement>("/api/local/events?since=" + Math.Max(0, LastEvent), ct);
                long last = j.GetProperty("last").GetInt64();
                foreach (var e in j.GetProperty("events").EnumerateArray())
                {
                    var copy = e.Clone();
                    Dispatcher.UIThread.Post(() => Event?.Invoke(copy));
                }
                LastEvent = last;
            }
            catch (OperationCanceledException) { return; }
            catch { }
            try { await Task.Delay(2000, ct); } catch { return; }
        }
    }

    public void Publish(StatusDto s)
    {
        // Luzes do gabinete no desenho: as mesmas cores (e o mesmo passo) das luzes RGB de verdade
        var rgb = s.Rgb;
        ControleVentoinhas.CaseLights.Look = rgb == null ? null
            : ControleVentoinhas.RgbLook.From(rgb.Effect, rgb.Color, rgb.Brightness, rgb.Speed, rgb.Temp, rgb.Alert, rgb.Dark);
        if (rgb?.Clock is double clock) ControleVentoinhas.CaseLights.SyncClock(clock);
        Dispatcher.UIThread.Post(() =>
        {
            Status = s;
            StatusChanged?.Invoke();
        });
    }

    public async Task RefreshInfoAsync()
    {
        if (Api == null) return;
        try { Info = await Api.GetAsync<JsonElement>("/api/local/info"); } catch { }
    }

    // ================= Serviço parado ou sem permissão =================

    static async Task<string?> ServiceProblemAsync()
    {
        if (OperatingSystem.IsWindows()) return "A Central do PC fechou. Feche esta janela e abra de novo.";
        var (code, output) = await RunAsync("systemctl", "is-active centraldopc.service");
        if (output.Trim() is "active" or "activating") return null;
        var (c2, o2) = await RunAsync("systemctl", "list-unit-files centraldopc.service --no-legend");
        if (c2 != 0 || string.IsNullOrWhiteSpace(o2)) return "nao-instalado";
        return "parado";
    }

    /// <summary>Pede a senha (pkexec) e guarda a chave só para este usuário.</summary>
    public async Task<string?> UnlockAsync()
    {
        var (code, output) = await RunAsync("pkexec", $"\"{ServicoBin}\" --token");
        if (code == 126 || code == 127) return "Senha cancelada.";
        if (code != 0) return string.IsNullOrWhiteSpace(output) ? "Não consegui pegar a chave do serviço." : output.Trim();
        try
        {
            var j = JsonDocument.Parse(output).RootElement;
            Directory.CreateDirectory(Path.GetDirectoryName(CacheFile)!);
            File.WriteAllText(CacheFile, JsonSerializer.Serialize(new { port = j.GetProperty("port").GetInt32(), token = j.GetProperty("token").GetString() }));
            File.SetUnixFileMode(CacheFile, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            Restart();
            return null;
        }
        catch (Exception e) { return e.Message; }
    }

    public async Task<string?> StartServiceAsync()
    {
        var (code, output) = await RunAsync("pkexec", "systemctl enable --now centraldopc.service");
        if (code == 126 || code == 127) return "Senha cancelada.";
        return code == 0 ? null : "O systemd não ligou o serviço: " + output.Trim();
    }

    /// <summary>AppImage: copia o serviço para /opt/centraldopc e liga no systemd (pede a senha).</summary>
    public async Task<string?> InstallServiceAsync()
    {
        string src = Path.GetDirectoryName(File.Exists(ServicoEmbutido) ? ServicoEmbutido : ServicoBin)!;
        string tmp = "";
        try
        {
            // O root não enxerga a pasta montada do AppImage: copia antes para uma pasta comum
            // (nome aleatório e só do usuário: ninguém troca os arquivos antes do pkexec)
            tmp = Directory.CreateTempSubdirectory("centraldopc-instalar-").FullName;
            CopyDir(src, tmp);
            var bin = Path.Combine(tmp, "centraldopc-servico");
            File.SetUnixFileMode(bin, (UnixFileMode)0b111_101_101);
            var (code, output) = await RunAsync("pkexec", $"\"{bin}\" --instalar");
            if (code == 126 || code == 127) return "Senha cancelada.";
            return code == 0 ? null : output.Trim();
        }
        catch (Exception e) { return e.Message; }
        finally { try { if (tmp.Length > 0) Directory.Delete(tmp, true); } catch { } }
    }

    static void CopyDir(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var f in Directory.GetFiles(from))
        {
            var dest = Path.Combine(to, Path.GetFileName(f));
            File.Copy(f, dest, true);
            try { File.SetUnixFileMode(dest, File.GetUnixFileMode(f)); } catch { }
        }
        foreach (var d in Directory.GetDirectories(from)) CopyDir(d, Path.Combine(to, Path.GetFileName(d)));
    }

    public static async Task<(int Code, string Output)> RunAsync(string file, string args)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo(file, args) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true });
            if (p == null) return (-1, "");
            var o = p.StandardOutput.ReadToEndAsync();
            var e = p.StandardError.ReadToEndAsync();
            await p.WaitForExitAsync();
            string outp = await o, err = await e;
            return (p.ExitCode, p.ExitCode == 0 ? outp : (err.Length > 0 ? err : outp));
        }
        catch (Exception ex) { return (-1, ex.Message); }
    }
}
