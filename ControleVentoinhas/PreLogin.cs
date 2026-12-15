using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;

namespace ControleVentoinhas;

/// <summary>
/// Servidor antes do login (3.27, só Windows). Uma tarefa agendada de inicialização (conta SYSTEM) abre a Central sem janela
/// e sem ícone (`--antes-do-login`): o celular e o relógio já conseguem ver o PC, trocar o perfil, desligar e reiniciar no outro
/// sistema na tela de entrada do Windows, antes de qualquer usuário entrar.
///
/// Passagem de turno: quando o usuário entra, a Central dele (a do Agendador de Tarefas no logon) vê esta instância, pede
/// para ela sair pelo evento SairAntesDoLogin, espera o mutex da instância única soltar e segue normalmente. O celular
/// reconecta em poucos segundos (mesmo pareamento: é o mesmo config.json).
/// Reversível: desmarcar a opção em Configurações apaga a tarefa.
/// </summary>
static class PreLogin
{
    public const string InstanceMutex = @"Global\ControleVentoinhas_UnicaInstancia";
    public const string QuitEvent = @"Global\ControleVentoinhas_SairAntesDoLogin";

    static int Schtasks(string args)
    {
        var psi = new ProcessStartInfo("schtasks.exe", args)
            { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        using var p = Process.Start(psi)!;
        p.WaitForExit(15000);
        return p.ExitCode;
    }

    public static bool IsEnabled() => Schtasks($"/Query /TN \"{PreLoginTask.TaskName}\"") == 0;

    /// <summary>Cria (ou atualiza) a tarefa com o exe atual e a pasta do config.json deste usuário.</summary>
    public static bool Enable()
    {
        string xml = PreLoginTask.TaskXml(Application.ExecutablePath, AppConfig.Folder);
        string file = Path.Combine(Path.GetTempPath(), "ControleVentoinhas_antes_do_login.xml");
        File.WriteAllText(file, xml, Encoding.Unicode);
        try { return Schtasks($"/Create /TN \"{PreLoginTask.TaskName}\" /XML \"{file}\" /F") == 0; }
        finally { try { File.Delete(file); } catch { } }
    }

    public static bool Disable() => Schtasks($"/Delete /TN \"{PreLoginTask.TaskName}\" /F") == 0;

    // ---------- Instância sem janela (SYSTEM) ----------

    // A ACL padrão do SYSTEM impede o aplicativo elevado de abrir os objetos globais.
    static readonly SecurityIdentifier SystemSid = new(WellKnownSidType.LocalSystemSid, null);
    static readonly SecurityIdentifier Admins = new(WellKnownSidType.BuiltinAdministratorsSid, null);

    internal static Mutex OpenInstance(out bool first, string name = InstanceMutex)
    {
        var acl = new MutexSecurity();
        // Create também pede acesso total ao abrir um mutex já existente.
        acl.AddAccessRule(new MutexAccessRule(SystemSid, MutexRights.FullControl, AccessControlType.Allow));
        acl.AddAccessRule(new MutexAccessRule(Admins, MutexRights.FullControl, AccessControlType.Allow));
        return MutexAcl.Create(true, name, out first, acl);
    }

    internal static EventWaitHandle CreateQuitEvent(string name = QuitEvent)
    {
        var acl = new EventWaitHandleSecurity();
        acl.AddAccessRule(new EventWaitHandleAccessRule(SystemSid, EventWaitHandleRights.FullControl, AccessControlType.Allow));
        acl.AddAccessRule(new EventWaitHandleAccessRule(Admins, EventWaitHandleRights.Modify, AccessControlType.Allow));
        return EventWaitHandleAcl.Create(false, EventResetMode.ManualReset, name, out _, acl);
    }

    /// <summary>O evento já existe durante a inicialização e retém um pedido antecipado.</summary>
    public static void BecomeHost(EventWaitHandle quit, Action requestExit)
    {
        var t = new Thread(() =>
        {
            try { quit.WaitOne(); requestExit(); } catch { }
        }) { IsBackground = true, Name = "AntesDoLogin" };
        t.Start();
    }

    /// <summary>Pede para a instância sem janela sair (ela devolve as ventoinhas à BIOS e solta o mutex da instância única).</summary>
    public static bool AskHostToQuit(string name = QuitEvent)
    {
        if (!EventWaitHandleAcl.TryOpenExisting(name, EventWaitHandleRights.Modify, out var ev)) return false;
        using (ev) return ev.Set();
    }
}
