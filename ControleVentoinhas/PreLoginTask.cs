using System.Security;
using System.Text;

namespace ControleVentoinhas;

/// <summary>
/// Servidor antes do login (3.27, Windows): a parte que não depende do Windows (nome da tarefa, argumentos, XML), para testar.
/// A tarefa roda a Central como SYSTEM na inicialização do PC, sem janela, usando o config.json do usuário.
/// </summary>
public static class PreLoginTask
{
    public const string TaskName = "ControleVentoinhasAntesDoLogin";
    /// <summary>Roda sem janela e sem ícone, para servir o celular e o relógio na tela de entrada do Windows.</summary>
    public const string ModeArg = "--antes-do-login";
    public const string ConfigArgName = "--config";

    /// <summary>--config="C:\...\ControleVentoinhas" (a pasta do usuário: o SYSTEM tem outro AppData).</summary>
    public static string? ConfigArg(IEnumerable<string> args)
    {
        string prefix = ConfigArgName + "=";
        var a = args.FirstOrDefault(x => x.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
        return a == null ? null : a[prefix.Length..].Trim('"');
    }

    /// <summary>XML da tarefa agendada: BootTrigger, conta SYSTEM (S-1-5-18), nível mais alto, sem limite de tempo, volta sozinha se cair.</summary>
    public static string TaskXml(string exe, string configFolder)
    {
        string e = SecurityElement.Escape(exe)!;
        // O caminho não pode terminar em barra: ela escaparia a aspa de fechar na linha de comando
        string folder = SecurityElement.Escape(configFolder.TrimEnd('\\', '/'))!;
        return $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <RegistrationInfo><Description>Central do PC: servidor do celular antes do login (tela de entrada do Windows). Criada pela opção em Configurações.</Description></RegistrationInfo>
              <Triggers>
                <BootTrigger><Enabled>true</Enabled><Delay>PT20S</Delay></BootTrigger>
              </Triggers>
              <Principals>
                <Principal id="Author"><UserId>S-1-5-18</UserId><RunLevel>HighestAvailable</RunLevel></Principal>
              </Principals>
              <Settings>
                <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
                <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
                <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
                <RestartOnFailure><Interval>PT1M</Interval><Count>3</Count></RestartOnFailure>
                <Priority>5</Priority>
              </Settings>
              <Actions Context="Author">
                <Exec><Command>{e}</Command><Arguments>{ModeArg} {ConfigArgName}="{folder}"</Arguments></Exec>
              </Actions>
            </Task>
            """;
    }
}
