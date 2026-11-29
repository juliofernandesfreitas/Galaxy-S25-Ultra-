using ControleVentoinhasMobile.Services;
using ControleVentoinhasMobile.Views;

namespace ControleVentoinhasMobile.Pages;

/// <summary>Ventoinhas: troca o modo de cada uma (Auto/Manual/Curva) e a velocidade manual.</summary>
public sealed class FansPage : LivePage
{
    readonly VerticalStackLayout _fans = new();
    readonly Dictionary<string, FanCard> _cards = new();
    readonly Label _profile = Ui.Sub("", 13);

    public FansPage() : base("Ventoinhas")
    {
        Body.Add(_profile);
        Body.Add(new BoxView { HeightRequest = 8, Color = Colors.Transparent });
        Body.Add(_fans);
        Body.Add(Ui.Sub("Auto (BIOS): a placa-mãe decide. Manual: velocidade fixa. Curva: segue a curva de temperatura configurada no PC.", 12));
    }

    protected override void Render(StatusDto s)
    {
        _profile.Text = $"As mudanças valem para o perfil ativo: {s.ActiveProfile}" +
                        (s.Paused ? " (controle pausado no PC)" : "");
        SyncFans(_fans, _cards, s.Fans, withControls: true);
    }
}
