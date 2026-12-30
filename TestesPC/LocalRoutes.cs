using ControleVentoinhas;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;

namespace CentralTests;

// Rotas /api/local da janela nova: só a chave local entra.
static class LocalRoutes
{
    public static void Run()
    {
        var cfg = AppConfig.ParseStartup("{}");
        cfg.EnsureDefaults();
        cfg.Rgb.Enabled = cfg.Clima.Enabled = cfg.Datalog.AutoRecord = cfg.RemoteEnabled = false;
        var free = new TcpListener(IPAddress.Loopback, 0);
        free.Start();
        cfg.RemotePort = ((IPEndPoint)free.LocalEndpoint).Port;
        free.Stop();
        using var hw = HardwareService.Offline(cfg);
        using var form = new MainForm(cfg, hw, false, "Ventoinhas") { Opacity = 0, ShowInTaskbar = false };
        var server = (RemoteServer)typeof(MainForm).GetField("_remote", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(form)!;
        const string token = "chave-de-teste";
        typeof(RemoteServer).GetProperty("LocalTokenHash", BindingFlags.NonPublic | BindingFlags.Static)!
            .SetValue(null, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token))));
        string? failure = null;
        form.Shown += async (_, _) =>
        {
            try
            {
                server.LoopbackOnly = true;
                await server.StartAsync();
                Expect(server.IsRunning, "servidor não ligou: " + server.LastError);
                using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{server.Port}"), Timeout = TimeSpan.FromSeconds(20) };
                async Task<(int, string)> Call(HttpMethod m, string path, string? key)
                {
                    using var req = new HttpRequestMessage(m, path);
                    if (key != null) req.Headers.Add("X-Token", key);
                    using var res = await http.SendAsync(req);
                    return ((int)res.StatusCode, await res.Content.ReadAsStringAsync());
                }
                var (semChave, _) = await Call(HttpMethod.Get, "/api/local/fans", null);
                Expect(semChave is 401 or 403, "sem chave entrou: " + semChave);
                var (outra, _) = await Call(HttpMethod.Get, "/api/local/fans", "outra");
                Expect(outra is 401 or 403, "chave errada entrou: " + outra);
                var (fans, body) = await Call(HttpMethod.Get, "/api/local/fans", token);
                Expect(fans == 200 && body.Contains("\"fans\""), $"fans: {fans} {body}");
                var (info, infoBody) = await Call(HttpMethod.Get, "/api/local/info", token);
                Expect(info == 200 && infoBody.Contains("\"version\""), $"info: {info} {infoBody}");
                var (status, _) = await Call(HttpMethod.Get, "/api/status", token);
                Expect(status == 200, "status: " + status);
                var (update, _) = await Call(HttpMethod.Post, "/api/local/update/install", token);
                Expect(update == 409, "update: " + update);
            }
            catch (Exception ex) { failure = ex.Message; }
            form.QuitForHandoff();
        };
        Application.Run(form);
        Expect(failure == null, "rotas locais: " + failure);
    }

    static void Expect(bool ok, string message) { if (!ok) throw new InvalidOperationException(message); }
}
