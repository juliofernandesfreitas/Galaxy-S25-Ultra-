using System.Diagnostics;
using System.Runtime.InteropServices;

namespace ControleVentoinhas;

// TEMPORÁRIO (versão de teste): anota no registro de início quanto cada troca de aba demora
// e quanto o programa gasta de processador. Remover antes de publicar.
public sealed partial class MainForm
{
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();

    System.Windows.Forms.Timer? _medida;

    void MedirTroca(string aba, Stopwatch t)
    {
        double trocar = t.Elapsed.TotalMilliseconds;
        void Parou(object? s, EventArgs e)
        {
            Application.Idle -= Parou;
            StartupLog.Write($"MEDIDA troca aba={aba} montar={trocar:F0}ms ate_parar={t.Elapsed.TotalMilliseconds:F0}ms janela={ClientSize.Width}x{ClientSize.Height}");
        }
        Application.Idle += Parou;
        if (_medida != null) return;
        var processo = Process.GetCurrentProcess();
        int tela = (int)GetCurrentThreadId();
        TimeSpan antesTela = default, antesTudo = default;
        var relogio = Stopwatch.StartNew();
        _medida = new System.Windows.Forms.Timer { Interval = 5000 };
        _medida.Tick += (_, _) =>
        {
            processo.Refresh();
            var tudo = processo.TotalProcessorTime;
            var linha = processo.Threads.Cast<ProcessThread>().FirstOrDefault(x => x.Id == tela)?.TotalProcessorTime ?? default;
            double ms = relogio.Elapsed.TotalMilliseconds;
            relogio.Restart();
            if (antesTudo != default)
                StartupLog.Write($"MEDIDA uso aba={_currentPage} tela={(linha - antesTela).TotalMilliseconds / ms:P0} total={(tudo - antesTudo).TotalMilliseconds / ms:P0} " +
                    $"passos={Anim.Passos:F0} gabinete={ChassisView.Ritmo?.PaintMs ?? 0:F1}ms visivel={Visible && WindowState != FormWindowState.Minimized}");
            antesTela = linha;
            antesTudo = tudo;
        };
        _medida.Start();
    }
}
