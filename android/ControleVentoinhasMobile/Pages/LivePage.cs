using Microsoft.Maui.Controls.Shapes;
using ControleVentoinhasMobile.Services;
using ControleVentoinhasMobile.Views;

namespace ControleVentoinhasMobile.Pages;

/// <summary>Base das abas: recebe o status ao vivo e mostra a linha "Conectado a …".</summary>
public abstract class LivePage : ContentPage
{
    protected readonly VerticalStackLayout Body = new() { Padding = new Thickness(16, 4, 16, 24), Spacing = 0 };
    readonly Label _link = new() { FontSize = 14, FontFamily = Ui.FontHud, CharacterSpacing = 0.6, TextColor = Ui.SubText, VerticalOptions = LayoutOptions.Center };
    readonly Ellipse _dot = new() { WidthRequest = 8, HeightRequest = 8, Fill = Ui.Good, VerticalOptions = LayoutOptions.Center };
    readonly ContentView _banner = new();
    readonly RefreshView _refresh;

    protected LivePage(string title)
    {
        Title = title;
        _refresh = new RefreshView
        {
            Content = new ScrollView { Content = Body, BackgroundColor = Colors.Transparent },
            BackgroundColor = Colors.Transparent,
        };
        _refresh.Command = new Command(async () =>
        {
            await LiveService.Instance.RefreshAsync();
            _refresh.IsRefreshing = false;
        });
        Body.Add(new HorizontalStackLayout { Spacing = 6, Margin = new Thickness(0, 4, 0, 8), Children = { _dot, _link } });
        Body.Add(_banner);
        Content = Ui.WithGrid(_refresh);
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        LiveService.Instance.Changed += OnChanged;
        OnChanged();
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        LiveService.Instance.Changed -= OnChanged;
    }

    void OnChanged()
    {
        var live = LiveService.Instance;
        var s = live.Status;
        string pc = s?.Name is { Length: > 0 } n ? n : ConnectionStore.Name;
        switch (live.State)
        {
            case LinkState.Online:
                _dot.Fill = s?.Paused == true ? Ui.Warn : Ui.Good;
                _link.Text = $"ONLINE · {pc} · {ConnectionStore.Host}" + (s?.Paused == true ? " · pausado (BIOS)" : "");
                break;
            case LinkState.Connecting:
                _dot.Fill = Ui.SubText;
                _link.Text = $"Conectando a {pc}…";
                break;
            default:
                _dot.Fill = Ui.Danger;
                _link.Text = $"Sem conexão com {pc}. Tentando de novo…";
                break;
        }

        if (s?.SafetyActive == true)
            _banner.Content = Ui.Banner("⚠ Modo de segurança: temperatura alta, ventoinhas no máximo.");
        else if (s?.Fans.FirstOrDefault(f => f.Alert) is { } stopped)
            _banner.Content = Ui.Banner($"⚠ Alerta em {stopped.Name}: {stopped.Status}");
        else if (live.State == LinkState.Offline && live.LastError is { } err)
            _banner.Content = Ui.Card(Ui.Sub(err), padding: 12);
        else
            _banner.Content = null;

        if (s != null) Render(s);
    }

    protected abstract void Render(StatusDto s);

    /// <summary>Mantém os cartões das ventoinhas sem recriar a cada segundo.</summary>
    protected static void SyncFans(Layout container, Dictionary<string, FanCard> cards, List<FanDto> fans, bool withControls)
    {
        var ids = fans.Select(f => f.Id).ToList();
        bool sameOrder = cards.Count == ids.Count && ids.All(cards.ContainsKey);
        if (!sameOrder)
        {
            container.Clear();
            cards.Clear();
            foreach (var f in fans)
            {
                var c = new FanCard(f, withControls);
                cards[f.Id] = c;
                container.Add(c);
            }
            if (fans.Count == 0)
                container.Add(Ui.Card(Ui.Sub("Nenhuma ventoinha controlável visível no PC.")));
        }
        else
        {
            foreach (var f in fans) cards[f.Id].Update(f);
        }
    }
}
