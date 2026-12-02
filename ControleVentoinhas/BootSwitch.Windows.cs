using System.Diagnostics;
using System.Text;

namespace ControleVentoinhas;

// Windows: acha as entradas do firmware pelo bcdedit, vê o BitLocker e arma o BootNext para a próxima inicialização.
// A Central já roda como administrador (o bcdedit e o BitLocker exigem).
public static partial class BootSwitch
{
    static string SystemDrive => Path.GetPathRoot(Environment.SystemDirectory)?.TrimEnd('\\') is { Length: > 0 } d ? d : "C:";

    /// <summary>Entradas do firmware e BitLocker de C:. Roda programas: chame fora da thread da interface.</summary>
    public static BootState Read(string? chosen)
    {
        var (code, output) = Run("bcdedit.exe", "/enum firmware", 8000);
        if (code != 0)
        {
            string why = FirstLine(output) ?? "sem resposta";
            return Build("windows", new(), chosen, null,
                $"Não consegui ler as entradas do firmware ({why}). O Windows precisa estar em modo UEFI e a Central em modo administrador.");
        }
        return Build("windows", ParseBcd(output), chosen, BitLockerState(), null);
    }

    /// <summary>"on", "off" ou "unknown" (não deu para ler: PowerShell sem o módulo, edição sem BitLocker...).</summary>
    public static string BitLockerState()
    {
        var (code, output) = PowerShell($"(Get-BitLockerVolume -MountPoint '{SystemDrive}').ProtectionStatus.value__", 15000);
        if (code != 0) return "unknown";
        return output.Trim() switch { "1" => "on", "0" => "off", _ => "unknown" };
    }

    /// <summary>
    /// Arma o BootNext só para a próxima inicialização: suspende o BitLocker por 1 reinício (se estiver ligado, para o
    /// Windows não pedir a chave de recuperação quando voltar) e grava o bootsequence. Devolve o erro (null = armado).
    /// </summary>
    public static string? Prepare(BootEntry entry)
    {
        if (!IsGuid(entry.Id)) return "A entrada escolhida não é válida.";
        string bl = BitLockerState();
        bool suspended = false;
        if (bl == "on")
        {
            var (c1, o1) = PowerShell($"Suspend-BitLocker -MountPoint '{SystemDrive}' -RebootCount 1", 30000);
            if (c1 != 0) return "Não consegui suspender o BitLocker: " + (FirstLine(o1) ?? "erro desconhecido") + ". Nada foi alterado.";
            suspended = true;
        }
        var (c2, o2) = Run("bcdedit.exe", $"/set {{fwbootmgr}} bootsequence {entry.Id}", 8000);
        if (c2 != 0)
        {
            if (suspended) PowerShell($"Resume-BitLocker -MountPoint '{SystemDrive}'", 30000);
            return "Não consegui armar o boot do outro sistema: " + (FirstLine(o2) ?? "erro desconhecido") + (suspended ? ". O BitLocker foi retomado." : "");
        }
        return null;
    }

    static (int Code, string Output) PowerShell(string command, int timeoutMs) =>
        Run("powershell.exe", "-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command \"" + command + "\"", timeoutMs);

    static (int Code, string Output) Run(string file, string args, int timeoutMs)
    {
        try
        {
            string path = Path.Combine(Environment.SystemDirectory, file == "powershell.exe" ? @"WindowsPowerShell\v1.0\powershell.exe" : file);
            var psi = new ProcessStartInfo(path, args)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = OemEncoding(),
            };
            using var p = Process.Start(psi);
            if (p == null) return (-1, "não abriu");
            var err = p.StandardError.ReadToEndAsync();
            string o = p.StandardOutput.ReadToEnd();
            if (!p.WaitForExit(timeoutMs)) { try { p.Kill(true); } catch { } return (-1, "demorou demais"); }
            return (p.ExitCode, p.ExitCode == 0 ? o : o + "\n" + err.GetAwaiter().GetResult());
        }
        catch (Exception ex) { return (-1, ex.Message); }
    }

    /// <summary>
    /// A página OEM do console (850 no Brasil, que o bcdedit usa). O provedor de páginas de código vem no .NET (e é registrado
    /// no Program.cs; aqui de novo, porque é seguro repetir). Se mesmo assim não existir, cai para UTF-8: o texto lido é só
    /// identificadores e nomes, e a leitura não pode falhar por causa de acento.
    /// </summary>
    static Encoding OemEncoding()
    {
        try
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            return Encoding.GetEncoding(System.Globalization.CultureInfo.CurrentCulture.TextInfo.OEMCodePage);
        }
        catch { return Encoding.UTF8; }
    }

    static string? FirstLine(string s) => s.Replace("\r", "").Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0);
}
