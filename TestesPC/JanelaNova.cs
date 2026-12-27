using ControleVentoinhas;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;

namespace CentralTests;

// Abre a janela nova ligada a um motor sem sensores (não precisa de administrador), mede a troca de abas
// da tela atual e da nova, neste PC, e confere se a nova desenha pela placa de vídeo.
static class JanelaNova
{
    public static void Run(string janela, string saida)
    {
        if (!File.Exists(janela)) throw new FileNotFoundException("janela nova não encontrada", janela);
        Directory.CreateDirectory(saida);
        var cfg = AppConfig.ParseStartup("{}");
        cfg.EnsureDefaults();
        cfg.Rgb.Enabled = cfg.Clima.Enabled = cfg.Datalog.AutoRecord = cfg.RemoteEnabled = false;
        var free = new TcpListener(IPAddress.Loopback, 0);
        free.Start();
        cfg.RemotePort = ((IPEndPoint)free.LocalEndpoint).Port;
        free.Stop();
        using var hw = HardwareService.Offline(cfg);
        using var form = new MainForm(cfg, hw, false, "Ventoinhas") { Size = new Size(1500, 930), ShowInTaskbar = false };
        const BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance;
        var show = typeof(MainForm).GetMethod("ShowPage", Private)!;
        var pages = (System.Collections.IDictionary)typeof(MainForm).GetField("_pages", Private)!.GetValue(form)!;
        var server = (RemoteServer)typeof(MainForm).GetField("_remote", Private)!.GetValue(form)!;
        var report = new StringBuilder();
        string? failure = null;
        form.Shown += async (_, _) =>
        {
            try
            {
                await Task.Delay(1500);
                for (int volta = 1; volta <= 3; volta++)
                    foreach (string name in pages.Keys)
                    {
                        var t = Stopwatch.StartNew();
                        show.Invoke(form, [name]);
                        Application.DoEvents();
                        report.AppendLine($"tela-atual volta={volta} aba={name} ms={t.Elapsed.TotalMilliseconds:F0}");
                        await Task.Delay(300);
                    }
                form.Hide();

                string token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
                typeof(RemoteServer).GetProperty("LocalTokenHash", BindingFlags.NonPublic | BindingFlags.Static)!
                    .SetValue(null, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token))));
                server.LoopbackOnly = true;
                await server.StartAsync();
                if (!server.IsRunning) throw new InvalidOperationException("servidor não ligou: " + server.LastError);
                var start = new ProcessStartInfo(janela) { UseShellExecute = false };
                start.Environment["CENTRALDOPC_JANELA"] = $"{server.Port}:{token}";
                start.Environment["CENTRALDOPC_MEDIR"] = saida;
                using var child = Process.Start(start)!;
                bool placa = false;
                var limit = Stopwatch.StartNew();
                while (!child.HasExited && limit.Elapsed.TotalSeconds < 120)
                {
                    await Task.Delay(1000);
                    try
                    {
                        child.Refresh();
                        placa |= child.Modules.Cast<ProcessModule>().Any(m => m.ModuleName.Contains("libglesv2", StringComparison.OrdinalIgnoreCase));
                    }
                    catch (Exception) when (child.HasExited) { }
                }
                if (!child.HasExited) { child.Kill(); throw new TimeoutException("a janela nova não terminou em 120 s"); }
                report.AppendLine($"janela-nova desenha-pela-placa={(placa ? "sim (ANGLE/Direct3D)" : "não detectado")} saida={child.ExitCode}");
                string file = Path.Combine(saida, "medidas.txt");
                if (!File.Exists(file)) throw new InvalidOperationException("a janela nova fechou sem medir (saída " + child.ExitCode + ")");
                string result = File.ReadAllText(file);
                report.Append(result);
                if (result.Contains("ERRO") || !result.Contains("conexao=Conectado")) throw new InvalidOperationException("a janela nova falhou");
            }
            catch (Exception ex) { failure = ex.Message; }
            form.QuitForHandoff();
        };
        Application.Run(form);
        File.WriteAllText(Path.Combine(saida, "comparacao.txt"), report.ToString());
        Console.WriteLine(report);
        if (failure != null) throw new InvalidOperationException(failure);
    }
}
