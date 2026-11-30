using ControleVentoinhasMobile.Views;

namespace ControleVentoinhasMobile.Services;

/// <summary>
/// Atalhos dos perfis do PC no ícone do app (segurar o ícone) e na tela inicial. Cada atalho abre
/// cventoinhas://perfil?nome=X, que troca o perfil no PC; o Modos e Rotinas da Samsung e outros
/// automatizadores podem usar esses mesmos atalhos.
/// </summary>
public static partial class ProfileShortcuts
{
    static string _last = "";

    public static void OnStatus(StatusDto s)
    {
        string key = string.Join("|", s.Profiles);
        if (key == _last || s.Profiles.Count == 0) return;
        _last = key;
        try { Publish(s.Profiles); } catch { }
    }

    static partial void Publish(List<string> profiles);

    /// <summary>Link de um atalho: troca o perfil no PC (espera a conexão por até 6 s).</summary>
    public static async Task HandleAsync(string name)
    {
        var live = LiveService.Instance;
        if (!live.Running && ConnectionStore.HasPc) await live.StartAsync();
        for (int i = 0; i < 24 && live.Api == null; i++) await Task.Delay(250);
        try
        {
            await live.SetProfileAsync(name);
            await Ui.Toast($"Perfil {name} ligado no PC.");
        }
        catch (Exception ex)
        {
            await Ui.Toast($"Não deu para trocar para {name}: {ex.Message}");
        }
    }
}
