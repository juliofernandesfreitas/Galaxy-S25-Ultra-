using System.Diagnostics;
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
    public const string HostMutex = @"Global\ControleVentoinhas_AntesDoLogin";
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

    static Mutex? _hostMutex;
    static EventWaitHandle? _quit;

    /// <summary>A instância sem janela se anuncia (mutex) e abre o evento que a do usuário usa para pedir a vez.</summary>
    public static void BecomeHost(Action requestExit)
    {
        _hostMutex = new Mutex(true, HostMutex);
        _quit = new EventWaitHandle(false, EventResetMode.ManualReset, QuitEvent);
        var quit = _quit;
        var t = new Thread(() =>
        {
            try { quit.WaitOne(); requestExit(); } catch { }
        }) { IsBackground = true, Name = "AntesDoLogin" };
        t.Start();
    }

    /// <summary>Tem uma instância sem janela rodando? (aberta pelo usuário, que é administrador)</summary>
    public static bool HostRunning()
    {
        try { return Mutex.TryOpenExisting(HostMutex, out var m) && Dispose(m); }
        catch (UnauthorizedAccessException) { return true; }   // existe, mas não deixa abrir: conta como rodando
        catch { return false; }
    }

    static bool Dispose(IDisposable d) { d.Dispose(); return true; }

    /// <summary>Pede para a instância sem janela sair (ela devolve as ventoinhas à BIOS e solta o mutex da instância única).</summary>
    public static void AskHostToQuit()
    {
        try { if (EventWaitHandle.TryOpenExisting(QuitEvent, out var ev)) { ev.Set(); ev.Dispose(); } } catch { }
    }
}
