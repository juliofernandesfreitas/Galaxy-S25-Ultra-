using ControleVentoinhas;
using System.Collections;
using System.Reflection;

namespace CentralTests;

// A aba Configurações tem de rolar até o fim: o "Sobre" (instalação e atualizar sozinho) é o último cartão.
static class Rolagem
{
    const BindingFlags Priv = BindingFlags.NonPublic | BindingFlags.Instance;

    public static void Run(AppConfig cfg)
    {
        cfg.RemoteEnabled = cfg.Rgb.Enabled = cfg.Clima.Enabled = cfg.Datalog.AutoRecord = false;
        using var hw = HardwareService.Offline(cfg);
        using var form = new MainForm(cfg, hw, false, "Ventoinhas") { Opacity = 0, ShowInTaskbar = false };
        var bad = new List<string>();
        Exception? failure = null;
        using var timer = new System.Windows.Forms.Timer { Interval = 300 };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            try { Measure(form, bad); }
            catch (Exception ex) { failure = ex; }
            finally { form.QuitForHandoff(); }
        };
        timer.Start();
        Application.Run(form);
        if (failure != null) throw new Exception("medição da rolagem", failure);
        if (bad.Count > 0) throw new Exception("Configurações não rola até o fim: " + string.Join("; ", bad));
    }

    static void Wait(int ms)
    {
        var until = Environment.TickCount64 + ms;
        while (Environment.TickCount64 < until) { Application.DoEvents(); Thread.Sleep(15); }
    }

    static void Measure(MainForm form, List<string> bad)
    {
        var pages = (IDictionary)typeof(MainForm).GetField("_pages", Priv)!.GetValue(form)!;
        object entry = pages["Configurações"]!;
        var page = (Panel)entry.GetType().GetField("Item2")!.GetValue(entry)!;
        var stack = (FlowLayoutPanel)page.Controls[0];
        var show = typeof(MainForm).GetMethod("ShowPage", Priv)!;
        form.MaximumSize = new Size(4000, 3000);

        foreach (var size in new[] { new Size(1360, 860), new Size(1600, 1000), new Size(2560, 1080), new Size(1920, 1040), new Size(1180, 760) })
        {
            // Como a pessoa usa: a janela muda de tamanho em outra aba e só depois entra nas Configurações
            show.Invoke(form, ["Ventoinhas"]);
            form.Size = size;
            Wait(200);
            show.Invoke(form, ["Configurações"]);
            Wait(1500);
            page.AutoScrollPosition = new Point(0, 100000);
            Wait(300);
            var about = stack.Controls.Cast<Control>().Last();
            var table = about.Controls[0];
            var last = table.Controls.Cast<Control>().OrderBy(c => c.Bottom).Last();
            int bottom = page.PointToClient(last.PointToScreen(new Point(0, last.Height))).Y;
            Console.WriteLine($"ROLAGEM pedido={size.Width}x{size.Height} janela={form.Width}x{form.Height} pagina={page.ClientSize.Width}x{page.ClientSize.Height} " +
                $"display={page.DisplayRectangle} pilha={stack.Bounds} preferida={stack.GetPreferredSize(new Size(stack.Width, 0))} " +
                $"barra={page.VerticalScroll.Visible} max={page.VerticalScroll.Maximum} fim={bottom}");
            foreach (Control c in stack.Controls)
                Console.WriteLine($"ROLAGEM   cartao {c.Bounds} pref={c.PreferredSize} filho={c.Controls[0].Bounds}");
            if (bottom > page.ClientSize.Height) bad.Add($"{size.Width}x{size.Height}: fim em {bottom}, visível até {page.ClientSize.Height}");
            foreach (Control c in stack.Controls)
                if (c.Right > stack.Width || c.Controls[0].Right > c.Width)
                    bad.Add($"{size.Width}x{size.Height}: cartão passa da largura ({c.Right}/{stack.Width}, {c.Controls[0].Right}/{c.Width})");
            if (table.Bottom > about.Height) bad.Add($"{size.Width}x{size.Height}: cartão Sobre corta o conteúdo ({table.Bottom} > {about.Height})");
            page.AutoScrollPosition = Point.Empty;
        }
    }
}
