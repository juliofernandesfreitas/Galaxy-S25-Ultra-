using ControleVentoinhasMobile.Services;
using ControleVentoinhasMobile.Views;

namespace ControleVentoinhasMobile.Pages;

public sealed class SettingsPage : LivePage
{
    readonly Label _pcName = Ui.Bold(size: 16);
    readonly Label _pcInfo = Ui.Sub();

    public SettingsPage() : base("Ajustes")
    {
        Body.Add(Ui.Section("PC conectado"));
        Body.Add(Ui.Card(new VerticalStackLayout { Spacing = 2, Children = { _pcName, _pcInfo } }));

        var change = Ui.Outline("Trocar de PC");
        change.Margin = new Thickness(0, 10, 0, 0);
        change.Clicked += (_, _) => App.ShowConnect();
        Body.Add(change);

        var forget = Ui.Outline("Esquecer este PC");
        forget.TextColor = Ui.Danger;
        forget.Margin = new Thickness(0, 8, 0, 0);
        forget.Clicked += async (_, _) =>
        {
            if (await DisplayAlertAsync("Esquecer este PC?",
                    "O celular apaga o pareamento. Para conectar de novo será preciso um novo código do PC.", "Esquecer", "Cancelar"))
            {
                ConnectionStore.Forget();
                App.ShowConnect();
            }
        };
        Body.Add(forget);

        Body.Add(Ui.Section("Este celular"));
        Body.Add(Ui.Card(new VerticalStackLayout
        {
            Spacing = 4,
            Children =
            {
                Toggle("Manter a tela ligada", "Útil para deixar o celular como monitor do PC.",
                    ConnectionStore.KeepScreenOn, v => { ConnectionStore.KeepScreenOn = v; DeviceDisplay.Current.KeepScreenOn = v; }),
                new BoxView { HeightRequest = 1, Color = Ui.Border, Margin = new Thickness(0, 6) },
                Toggle("Vibrar em alerta", "Vibra quando o PC entra no modo de segurança ou uma ventoinha para.",
                    ConnectionStore.VibrateOnAlert, v => ConnectionStore.VibrateOnAlert = v),
            }
        }));

        Body.Add(Ui.Section("Widget"));
        Body.Add(Ui.Card(Ui.Sub("Para ver as temperaturas sem abrir o app: segure o dedo num espaço vazio da tela inicial, toque em Widgets e escolha \"Central do PC\". " +
                                "O widget atualiza a cada minuto (a cada 3 s com o app aberto) e tem botões para trocar de perfil.")));

        Body.Add(Ui.Section("Sobre"));
        Body.Add(Ui.Card(Ui.Sub($"Central do PC para Android, versão {AppInfo.Current.VersionString}.\n" +
                                "Conexão pela rede local (HTTP). As leituras não saem da sua casa.")));
    }

    static View Toggle(string title, string hint, bool value, Action<bool> set)
    {
        var sw = new Switch { IsToggled = value, VerticalOptions = LayoutOptions.Center };
        sw.Toggled += (_, e) => set(e.Value);
        var g = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto) }, ColumnSpacing = 10 };
        g.Add(new VerticalStackLayout { Children = { Ui.Bold(title, 15), Ui.Sub(hint, 12) } }, 0, 0);
        g.Add(sw, 1, 0);
        return g;
    }

    protected override void Render(StatusDto s)
    {
        _pcName.Text = s.Name;
        _pcInfo.Text = $"{ConnectionStore.Host}:{ConnectionStore.Port} · programa versão {s.Version}\n" +
                       $"Atualizado às {LiveService.Instance.LastUpdate:HH:mm:ss}";
    }

    protected override void OnAppearing()
    {
        _pcName.Text = ConnectionStore.Name;
        _pcInfo.Text = $"{ConnectionStore.Host}:{ConnectionStore.Port}";
        base.OnAppearing();
    }
}
