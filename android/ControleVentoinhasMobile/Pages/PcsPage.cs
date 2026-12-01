using ControleVentoinhasMobile.Services;
using ControleVentoinhasMobile.Views;

namespace ControleVentoinhasMobile.Pages;

/// <summary>PCs pareados: troca entre PCs sem parear de novo, esquece um PC ou pareia outro.</summary>
public sealed class PcsPage : LivePage
{
    readonly VerticalStackLayout _list = new() { Spacing = 10 };

    public PcsPage() : base("PCs pareados", "Menu")
    {
        Body.Add(Ui.Sub("O celular guarda o pareamento de cada PC, e do Windows e do Linux separados quando os dois estão no mesmo PC. " +
                        "O app troca sozinho para o que estiver ligado, mesmo se o IP mudar. Toque em Usar para trocar na mão.", 14));
        Body.Add(new ContentView { HeightRequest = 10 });
        Body.Add(_list);
        var add = new Button
        {
            Text = "+  PAREAR OUTRO PC", FontFamily = Ui.FontHudBold, FontSize = 14, CharacterSpacing = 1.6, CornerRadius = 4,
            BackgroundColor = Colors.Transparent, TextColor = Ui.Accent, BorderColor = Ui.HudBorder, BorderWidth = 1.5, HeightRequest = 54, Margin = new Thickness(0, 10, 0, 0),
        };
        add.Clicked += (_, _) => App.ShowConnect();
        Body.Add(add);
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        RenderList();
    }

    void RenderList()
    {
        _list.Clear();
        var pcs = ConnectionStore.SavedPcs();
        if (pcs.Count == 0) { _list.Add(Ui.Card(Ui.Sub("Nenhum PC pareado."))); return; }
        foreach (var pc in pcs.OrderByDescending(ConnectionStore.IsCurrent).ThenByDescending(p => p.LastSeen))
            _list.Add(Card(pc));
    }

    View Card(SavedPc pc)
    {
        bool current = ConnectionStore.IsCurrent(pc);
        var head = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto) }, ColumnSpacing = 10 };
        head.Add(new Label { Text = pc.Title, FontFamily = Ui.FontHudBold, FontSize = 19, TextColor = Ui.Text, MaxLines = 1, LineBreakMode = LineBreakMode.TailTruncation, VerticalOptions = LayoutOptions.Center }, 0, 0);
        if (current) head.Add(Badge("Em uso", Ui.Accent), 1, 0);

        string seen = pc.LastSeen == default ? "" : " · visto " + (pc.LastSeen.Date == DateTime.Today ? $"hoje {pc.LastSeen:HH:mm}" : pc.LastSeen.ToString("dd/MM HH:mm"));
        var info = Ui.Sub($"{pc.Host}:{pc.Port}{seen}" + (WakeOnLan.TryParseMac(pc.Mac, out _) ? $"\nPlaca {pc.Mac} (dá para ligar pela rede)" : ""), 14);

        var use = current ? null : Solid("Usar", Ui.Accent);
        if (use != null)
            use.Clicked += async (_, _) =>
            {
                use.IsEnabled = false;
                if (await ConnectionStore.SwitchToAsync(pc))
                {
                    LiveService.Instance.Stop();
                    App.ShowMain();
                }
                else
                {
                    await Ui.Toast("O pareamento deste PC se perdeu. Pareie de novo com o código ou o QR do PC.");
                    App.ShowConnect();
                }
            };
        var forget = new Button
        {
            Text = "ESQUECER", FontFamily = Ui.FontHudBold, FontSize = 14, CharacterSpacing = 1.6, CornerRadius = 4, HeightRequest = 50,
            BackgroundColor = Colors.Transparent, TextColor = Ui.Danger, BorderColor = Ui.Danger, BorderWidth = 1.2,
        };
        forget.Clicked += async (_, _) =>
        {
            if (!await DisplayAlertAsync($"Esquecer {pc.Title}?", current ? "É o PC em uso: o app volta para a tela de conectar." : "Para usar de novo, vai precisar parear com o código.", "Esquecer", "Cancelar"))
                return;
            ConnectionStore.Remove(pc);
            if (current) App.ShowConnect();
            else RenderList();
        };
        var buttons = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Star) }, ColumnSpacing = 10, Margin = new Thickness(0, 10, 0, 0) };
        if (use != null) { buttons.Add(use, 0, 0); buttons.Add(forget, 1, 0); }
        else { buttons.Add(forget, 0, 0); Grid.SetColumnSpan(forget, 2); }
        return Ui.Card(new VerticalStackLayout { Children = { head, info, buttons } }, 14, current ? Ui.Accent : null);
    }
}
