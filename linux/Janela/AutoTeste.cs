using System.Diagnostics;
using System.Globalization;
using System.Text;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Rendering.Composition;
using Avalonia.Threading;

namespace CentralDoPC.Janela;

// Teste automático (CENTRALDOPC_MEDIR=pasta): troca de abas sozinho, anota quanto cada uma demora para
// aparecer, fotografa a própria janela e fecha.
public sealed partial class JanelaPrincipal
{
    async Task AutoTesteAsync(string dir)
    {
        var linhas = new StringBuilder();
        try
        {
            Directory.CreateDirectory(dir);
            var relogio = Stopwatch.StartNew();
            while (Conexao.Atual.State != Conexao.Estado.Conectado && relogio.Elapsed.TotalSeconds < 30) await Task.Delay(100);
            linhas.AppendLine($"conexao={Conexao.Atual.State} em {relogio.ElapsedMilliseconds} ms janela={(int)Bounds.Width}x{(int)Bounds.Height}");
            await Task.Delay(3000);
            for (int volta = 1; volta <= 3; volta++)
                foreach (var nome in _dock.Keys.ToList())
                {
                    var t = Stopwatch.StartNew();
                    Mostrar(nome);
                    await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
                    if (ElementComposition.GetElementVisual(this)?.Compositor is { } c)
                        await Task.WhenAny(c.RequestCompositionBatchCommitAsync().Rendered, Task.Delay(2000));
                    linhas.AppendLine(string.Create(CultureInfo.InvariantCulture, $"janela-nova volta={volta} aba={nome} ms={t.Elapsed.TotalMilliseconds:F0}"));
                    await Task.Delay(700);
                    if (volta == 3)
                    {
                        using var foto = new RenderTargetBitmap(new PixelSize((int)Bounds.Width, (int)Bounds.Height));
                        foto.Render(this);
                        foto.Save(Path.Combine(dir, nome.Replace(' ', '-') + ".png"));
                    }
                }
        }
        catch (Exception e) { linhas.AppendLine("ERRO " + e); }
        File.WriteAllText(Path.Combine(dir, "medidas.txt"), linhas.ToString());
        Close();
    }
}
