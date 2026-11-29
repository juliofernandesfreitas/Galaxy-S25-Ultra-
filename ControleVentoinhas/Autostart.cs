using System.Diagnostics;
using System.Security;
using System.Text;

namespace ControleVentoinhas;

/// <summary>
/// Inicia com o Windows usando o Agendador de Tarefas (roda como administrador
/// sem pedir confirmação do UAC a cada login).
/// </summary>
public static class Autostart
{
    const string TaskName = "ControleVentoinhas";

    static int Schtasks(string args)
    {
        var psi = new ProcessStartInfo("schtasks.exe", args)
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        using var p = Process.Start(psi)!;
        p.WaitForExit(15000);
        return p.ExitCode;
    }

    public static bool IsEnabled() => Schtasks($"/Query /TN \"{TaskName}\"") == 0;

    public static bool Enable()
    {
        string exe = SecurityElement.Escape(Application.ExecutablePath)!;
        string user = SecurityElement.Escape($"{Environment.UserDomainName}\\{Environment.UserName}")!;
        string xml = $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <RegistrationInfo><Description>Controle de Ventoinhas</Description></RegistrationInfo>
              <Triggers>
                <LogonTrigger><Enabled>true</Enabled><UserId>{user}</UserId><Delay>PT15S</Delay></LogonTrigger>
              </Triggers>
              <Principals>
                <Principal id="Author"><UserId>{user}</UserId><LogonType>InteractiveToken</LogonType><RunLevel>HighestAvailable</RunLevel></Principal>
              </Principals>
              <Settings>
                <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
                <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
                <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
                <Priority>5</Priority>
              </Settings>
              <Actions Context="Author">
                <Exec><Command>{exe}</Command><Arguments>--minimizado</Arguments></Exec>
              </Actions>
            </Task>
            """;
        string file = Path.Combine(Path.GetTempPath(), "ControleVentoinhas_task.xml");
        File.WriteAllText(file, xml, Encoding.Unicode);
        try { return Schtasks($"/Create /TN \"{TaskName}\" /XML \"{file}\" /F") == 0; }
        finally { try { File.Delete(file); } catch { } }
    }

    public static bool Disable() => Schtasks($"/Delete /TN \"{TaskName}\" /F") == 0;
}
