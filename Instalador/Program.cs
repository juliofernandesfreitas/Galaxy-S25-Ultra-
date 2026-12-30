using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;

namespace InstaladorCentral;

static class Program
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int MessageBoxW(IntPtr h, string text, string caption, uint type);

    static int Main()
    {
        const string Titulo = "Central do PC";
        try
        {
            string versao = typeof(Program).Assembly.GetName().Version is { } v ? $"{v.Major}.{v.Minor}.{v.Build}" : "0";
            using var zip = typeof(Program).Assembly.GetManifestResourceStream("pacote.zip");
            if (zip == null) { MessageBoxW(IntPtr.Zero, "Este instalador veio sem o pacote do programa. Baixe de novo no GitHub.", Titulo, 0x10); return 1; }

            string pasta = Path.Combine(Path.GetTempPath(), "CentralDoPC-instalar-" + versao);
            if (Directory.Exists(pasta)) { try { Directory.Delete(pasta, true); } catch { } }
            Directory.CreateDirectory(pasta);
            using (var arquivo = new ZipArchive(zip, ZipArchiveMode.Read)) arquivo.ExtractToDirectory(pasta, overwriteFiles: true);

            string exe = Path.Combine(pasta, "CentralDoPC.exe");
            if (!File.Exists(exe)) { MessageBoxW(IntPtr.Zero, "O pacote do programa veio sem o CentralDoPC.exe.", Titulo, 0x10); return 1; }
            // O programa extraído pergunta "Instalar?" e faz a instalação (atalhos, Aplicativos instalados, atualização automática)
            Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true, WorkingDirectory = pasta });
            return 0;
        }
        catch (Exception ex)
        {
            MessageBoxW(IntPtr.Zero, "Não consegui preparar a instalação:\n" + ex.Message, Titulo, 0x10);
            return 1;
        }
    }
}
