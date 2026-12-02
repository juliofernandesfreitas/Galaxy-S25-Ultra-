using System.Diagnostics;

namespace ControleVentoinhas;

// Linux: lê as entradas com o efibootmgr e arma o BootNext (só a próxima inicialização; o BootOrder não muda).
// O serviço roda como root, então não precisa de sudo. Para usar na mão por um usuário comum, a regra
// de sudoers está em docs/API-celular.md. CENTRALDOPC_EFIBOOTMGR aponta para um efibootmgr falso (teste).
public static partial class BootSwitch
{
    static string Tool => Environment.GetEnvironmentVariable("CENTRALDOPC_EFIBOOTMGR") is { Length: > 0 } t ? t : "efibootmgr";
    static bool Fake => Environment.GetEnvironmentVariable("CENTRALDOPC_EFIBOOTMGR") is { Length: > 0 };

    /// <summary>Entradas do firmware (efibootmgr). Roda programa: chame fora da thread do serviço.</summary>
    public static BootState Read(string? chosen)
    {
        if (!Fake && !Directory.Exists("/sys/firmware/efi"))
            return Build("linux", new(), chosen, null, "Este Linux não iniciou em modo UEFI, então não dá para escolher o próximo sistema.");
        var (code, output) = Run(Tool, "", 8000);
        if (code == -2)
            return Build("linux", new(), chosen, null, "O efibootmgr não está instalado. Instale com: sudo apt install efibootmgr");
        if (code != 0)
            return Build("linux", new(), chosen, null, "O efibootmgr não respondeu: " + (output.Split('\n').FirstOrDefault(l => l.Trim().Length > 0)?.Trim() ?? "erro desconhecido"));
        return Build("linux", ParseEfi(output), chosen, null, null);
    }

    /// <summary>efibootmgr --bootnext XXXX, e confere se o firmware guardou. Devolve o erro (null = armado).</summary>
    public static string? Prepare(BootEntry entry)
    {
        if (!IsHex(entry.Id)) return "A entrada escolhida não é válida.";
        var (c, o) = Run(Tool, "--bootnext " + entry.Id, 8000);
        if (c != 0) return "Não consegui armar o boot do outro sistema: " + (o.Split('\n').FirstOrDefault(l => l.Trim().Length > 0)?.Trim() ?? "erro desconhecido");
        var (c2, o2) = Run(Tool, "", 8000);
        if (c2 != 0 || !string.Equals(ParseBootNext(o2), entry.Id, StringComparison.OrdinalIgnoreCase))
            return "O firmware não guardou o BootNext. Nada foi reiniciado.";
        return null;
    }

    /// <summary>Reinicia. Com CENTRALDOPC_FAKEREBOOT (teste) só anota no arquivo, sem reiniciar de verdade.</summary>
    public static void Reboot()
    {
        if (Environment.GetEnvironmentVariable("CENTRALDOPC_FAKEREBOOT") is { Length: > 0 } f)
        {
            try { File.AppendAllText(f, "reboot\n"); } catch { }
            return;
        }
        Run("systemctl", "reboot", 5000);
    }

    static (int Code, string Output) Run(string file, string args, int timeoutMs)
    {
        try
        {
            var psi = new ProcessStartInfo(file, args) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            using var p = Process.Start(psi);
            if (p == null) return (-2, "");
            var err = p.StandardError.ReadToEndAsync();
            string o = p.StandardOutput.ReadToEnd();
            if (!p.WaitForExit(timeoutMs)) { try { p.Kill(true); } catch { } return (-1, "demorou demais"); }
            return (p.ExitCode, p.ExitCode == 0 ? o : o + "\n" + err.GetAwaiter().GetResult());
        }
        catch (System.ComponentModel.Win32Exception) { return (-2, ""); }
        catch (Exception ex) { return (-1, ex.Message); }
    }
}
