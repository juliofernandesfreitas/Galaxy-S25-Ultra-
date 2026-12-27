using ControleVentoinhas;
using System.Diagnostics;
using System.Reflection;

namespace CentralTests;

// Temporário: mede quanto cada aba demora para aparecer (sem hardware).
static class Medir
{
    public static void Rodar()
    {
        var cfg = AppConfig.ParseStartup("{}");
        cfg.EnsureDefaults();
        cfg.RemoteEnabled = cfg.Rgb.Enabled = cfg.Clima.Enabled = cfg.Datalog.AutoRecord = false;
        using var hw = HardwareService.Offline(cfg);
        using var form = new MainForm(cfg, hw, false, "Ventoinhas") { Size = new Size(1380, 900), ShowInTaskbar = false };
        var show = typeof(MainForm).GetMethod("ShowPage", BindingFlags.NonPublic | BindingFlags.Instance)!;
        var pages = (System.Collections.IDictionary)typeof(MainForm).GetField("_pages", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(form)!;
        form.Shown += (_, _) => form.BeginInvoke(() =>
        {
            Application.DoEvents();
            for (int volta = 1; volta <= 3; volta++)
                foreach (string name in pages.Keys)
                {
                    var t = Stopwatch.StartNew();
                    show.Invoke(form, [name]);
                    double trocar = t.Elapsed.TotalMilliseconds;
                    Application.DoEvents();
                    var tuple = pages[name]!;
                    var page = (Control)tuple.GetType().GetField("Item2")!.GetValue(tuple)!;
                    Console.WriteLine($"MEDIDA volta={volta} aba={name} trocar={trocar:F0} pintar={t.Elapsed.TotalMilliseconds - trocar:F0} ms controles={Contar(page)}");
                }
            form.QuitForHandoff();
        });
        Application.Run(form);
    }

    static int Contar(Control c) => c.Controls.Cast<Control>().Sum(f => 1 + Contar(f));
}
