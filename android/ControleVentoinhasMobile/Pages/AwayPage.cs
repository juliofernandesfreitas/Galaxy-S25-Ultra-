using ControleVentoinhasMobile.Services;
using ControleVentoinhasMobile.Views;

namespace ControleVentoinhasMobile.Pages;

/// <summary>
/// Fora de casa: usar o app pelos dados móveis (ou o Wi‑Fi de outro lugar) com o Tailscale no PC e no celular.
/// Mostra por onde está conectado agora, o que falta (Tailscale no celular, no PC, a chave no PC) e liga/desliga.
/// </summary>
public sealed class AwayPage : LivePage
{
    readonly Label _route = Ui.Bold("", 22);
    readonly Label _routeSub = Ui.Sub("", 14);
    readonly Label _phone = Ui.Sub("", 14);
    readonly Label _pc = Ui.Sub("", 14);
    readonly Label _addr = new() { FontFamily = Ui.FontMonoBold, FontSize = 15, TextColor = Ui.Teal, HorizontalTextAlignment = TextAlignment.End, VerticalOptions = LayoutOptions.Center };
    readonly Border _phoneBadge = Badge("", Ui.Slate), _pcBadge = Badge("", Ui.Slate);
    readonly Switch _allow = NewSwitch(true, Ui.Teal);
    readonly Button _open = Solid("Abrir o Tailscale", Ui.Teal);
    readonly Label _allowHint = Ui.Sub("", 13);
    bool _sync;
    readonly Label _tsSummary = Ui.Bold("", 16);
    readonly Label _tsDetail = Ui.Sub("", 13);
    readonly Button _tsLogin = Solid("Entrar no Tailscale do PC", Ui.Warn);
    readonly Button _tsCheck = Ui.Outline("Conferir agora");
    string? _tsAuthUrl;

    public AwayPage() : base("Fora de casa", "Menu")
    {
        // ----- Agora -----
        Body.Add(Ui.Card(new VerticalStackLayout { Spacing = 4, Children = { Ui.Caption("Conexão agora"), _route, _routeSub } }, 14, Ui.Teal));

        // ----- Celular -----
        Body.Add(Ui.Section("Neste celular", Ui.Accent));
        _open.Margin = new Thickness(0, 10, 0, 0);
        _open.Clicked += async (_, _) => await AwayRoute.OpenTailscaleAsync();
        Body.Add(Ui.Card(new VerticalStackLayout
        {
            Spacing = 4,
            Children = { RowOf("Tailscale", (View?)null, _phoneBadge), _phone, _open },
        }, 14, Ui.Accent));

        // ----- PC -----
        Body.Add(Ui.Section("No PC", Ui.Good));
        _allow.Toggled += async (_, e) => await ToggleAsync(e.Value);
        var addrRow = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto) }, Padding = new Thickness(0, 6, 0, 0) };
        addrRow.Add(new Label { Text = "Endereço no Tailscale", FontFamily = Ui.FontBody, FontSize = 15, TextColor = Ui.Text, VerticalOptions = LayoutOptions.Center }, 0, 0);
        addrRow.Add(_addr, 1, 0);
        Body.Add(Ui.Card(new VerticalStackLayout
        {
            Spacing = 4,
            Children =
            {
                RowOf("Tailscale", (View?)null, _pcBadge), _pc, addrRow, Line(),
                RowOf("Também fora de casa", _allowHint, _allow),
            },
        }, 14, Ui.Good));

        // ----- Tailscale visto pelo PC (3.27+) -----
        Body.Add(Ui.Section("Conferência feita pelo PC", Ui.Teal));
        _tsLogin.Margin = new Thickness(0, 10, 0, 0);
        _tsLogin.IsVisible = false;
        _tsLogin.Clicked += async (_, _) =>
        {
            if (_tsAuthUrl is { Length: > 0 } u) try { await Launcher.Default.OpenAsync(u); } catch { }
        };
        _tsCheck.Margin = new Thickness(0, 8, 0, 0);
        _tsCheck.Clicked += async (_, _) => await LoadTailscaleAsync(fresh: true);
        Body.Add(Ui.Card(new VerticalStackLayout
        {
            Spacing = 4,
            Children =
            {
                Ui.Caption("Tailscale no Windows ou no Debian que está ligado"), _tsSummary, _tsDetail, _tsLogin, _tsCheck,
                Ui.Sub("Cada sistema do PC (Windows e Debian) é um aparelho à parte no Tailscale, com o seu próprio endereço 100.x. Confira nos dois.", 12),
            },
        }, 14, Ui.Teal));

        // ----- Como fazer -----
        Body.Add(Ui.Section("Como deixar pronto (uma vez só)", Ui.Yellow));
        Body.Add(Ui.Card(new VerticalStackLayout
        {
            Spacing = 10,
            Children =
            {
                Step("1", "No PC: instale o Tailscale (grátis, tailscale.com) e entre na sua conta. Pode ser a do Google."),
                Step("2", "No celular: instale o Tailscale pela Play Store e entre com a mesma conta. Deixe ligado."),
                Step("3", "Abra o app uma vez no Wi‑Fi de casa: ele aprende o endereço do PC. Depois disso, fora de casa ele conecta sozinho pelos dados móveis, e volta para o Wi‑Fi quando você chega."),
            },
        }, 14, Ui.Yellow));

        Body.Add(Ui.Section("Segurança e dados", Ui.Blue));
        Body.Add(Ui.Card(new VerticalStackLayout
        {
            Spacing = 8,
            Children =
            {
                Ui.Sub("O PC não fica aberto na internet e não precisa abrir porta no roteador. Só aparelhos da sua conta do Tailscale chegam nele, por um caminho criptografado, e o pareamento continua valendo.", 14),
                Ui.Sub("Gasto de dados: cerca de 1 MB por hora com o app aberto (o PC manda tudo comprimido). Em segundo plano, bem menos.", 14),
                Ui.Sub("Ligar o PC pela rede (Wake-on-LAN) só funciona no Wi‑Fi de casa.", 14),
            },
        }, 14, Ui.Blue));
    }

    static View Step(string n, string text)
    {
        var g = new Grid { ColumnDefinitions = { new(GridLength.Auto), new(GridLength.Star) }, ColumnSpacing = 12 };
        g.Add(new Border
        {
            WidthRequest = 28, HeightRequest = 28, StrokeShape = new Microsoft.Maui.Controls.Shapes.Ellipse(), Stroke = Ui.Yellow, StrokeThickness = 1.5,
            VerticalOptions = LayoutOptions.Start,
            Content = new Label { Text = n, FontFamily = Ui.FontHudBold, FontSize = 14, TextColor = Ui.Yellow, HorizontalOptions = LayoutOptions.Center, VerticalOptions = LayoutOptions.Center },
        }, 0, 0);
        g.Add(new Label { Text = text, FontFamily = Ui.FontBody, FontSize = 14.5, TextColor = Ui.Text }, 1, 0);
        return g;
    }

    protected override int PollSeconds => 5;

    protected override async Task PollAsync()
    {
        if (++_polls % 3 == 1)
        {
            await LiveService.Instance.RefreshAwayAsync();   // pergunta ao PC a cada ~15 s
            await LoadTailscaleAsync(fresh: false);
        }
        Show();
    }

    async Task LoadTailscaleAsync(bool fresh)
    {
        if (Api is not { } api) { _tsSummary.Text = "Sem conexão com o PC."; return; }
        if (fresh) _tsCheck.IsEnabled = false;
        try
        {
            var t = await api.GetAsync<TailscaleDiagDto>(fresh ? "/api/tailscale?fresh=1" : "/api/tailscale");
            _tsSummary.Text = t.Summary ?? (t.Ok ? "Tailscale conectado." : "Tailscale com problema.");
            _tsSummary.TextColor = t.Level switch { 0 => Ui.Good, 1 => Ui.Warn, _ => Ui.Danger };
            _tsDetail.Text = string.Join(" · ", new[]
            {
                t.Os, t.State, t.Ip, t.Reachable ? "o celular chega por aqui" : "o celular ainda não chega por aqui",
            }.Where(x => !string.IsNullOrEmpty(x)));
            _tsAuthUrl = t.AuthUrl;
            _tsLogin.IsVisible = !string.IsNullOrEmpty(t.AuthUrl);
        }
        catch (ApiException e) when (e.Status is System.Net.HttpStatusCode.NotFound or System.Net.HttpStatusCode.MethodNotAllowed)
        {
            _tsSummary.Text = "Esta conferência precisa do programa do PC atualizado (Central do PC 3.27 ou mais nova).";
            _tsSummary.TextColor = Ui.SubText;
        }
        catch (ApiException e) when (e.Status == System.Net.HttpStatusCode.Forbidden) { _tsSummary.Text = "Acesso de visita não vê o Tailscale do PC."; }
        catch (Exception) { }
        finally { _tsCheck.IsEnabled = true; }
    }

    int _polls;

    protected override void Render(StatusDto s) => Show();

    void Show()
    {
        var live = LiveService.Instance;
        bool wifi = ConnectionStore.PhoneOnWifi();
        bool tsOn = AwayRoute.PhoneHasTailscale();
        bool tsInstalled = tsOn || AwayRoute.TailscaleInstalled();
        var saved = ConnectionStore.Current;
        var info = live.AwayInfo;
        bool online = live.State == LinkState.Online;

        // Agora
        if (online && live.Away)
        {
            _route.Text = "Fora de casa · Tailscale";
            _route.TextColor = Ui.Teal;
            _routeSub.Text = wifi ? "Pelo Tailscale (o Wi‑Fi daqui não é o de casa)." : "Pelos dados móveis, criptografado pelo Tailscale.";
        }
        else if (online)
        {
            _route.Text = "Em casa · Wi‑Fi";
            _route.TextColor = Ui.Good;
            _routeSub.Text = saved?.Away is { Count: > 0 }
                ? "Pronto para fora de casa: o app já sabe o endereço do PC no Tailscale."
                : "Ainda não dá para usar fora de casa: veja o que falta abaixo.";
        }
        else
        {
            _route.Text = "Sem conexão";
            _route.TextColor = Ui.Danger;
            _routeSub.Text = live.LastError ?? "O app tenta de novo sozinho.";
        }

        // Celular
        SetBadge(_phoneBadge, tsOn ? "LIGADO" : tsInstalled ? "DESLIGADO" : "NÃO INSTALADO", tsOn ? Ui.Good : tsInstalled ? Ui.Warn : Ui.Slate);
        _phone.Text = tsOn ? "Ligado. Fora de casa o app usa ele sozinho."
            : tsInstalled ? "Instalado, mas desligado. Ligue para usar fora de casa (pode deixar sempre ligado)."
            : "Instale o Tailscale e entre com a mesma conta do PC.";
        _open.Text = tsInstalled ? "ABRIR O TAILSCALE" : "INSTALAR O TAILSCALE";
        _open.IsVisible = !tsOn;

        // PC
        var ts = info?.Tailscale;
        if (info == null)
        {
            bool old = online && saved?.AwayAllowed == null;
            SetBadge(_pcBadge, "?", Ui.Slate);
            _pc.Text = old ? "O programa do PC precisa ser atualizado (Central do PC 3.17 ou mais nova)." : "Conecte ao PC para ver.";
        }
        else if (ts?.Running == true)
        {
            SetBadge(_pcBadge, "LIGADO", Ui.Good);
            _pc.Text = "Ligado e com conta.";
        }
        else
        {
            SetBadge(_pcBadge, ts?.Installed == true ? "DESLIGADO" : "NÃO INSTALADO", ts?.Installed == true ? Ui.Warn : Ui.Slate);
            _pc.Text = ts?.Installed == true ? "Instalado, mas desligado ou sem conta. Abra o Tailscale no PC e entre na conta."
                : "Instale o Tailscale no PC (tailscale.com/download) e entre com a mesma conta.";
        }
        _addr.Text = ts?.Ip ?? ts?.Ipv6 ?? saved?.Away?.FirstOrDefault() ?? "--";

        _sync = true;
        _allow.IsToggled = info?.Away ?? saved?.AwayAllowed ?? true;
        _allow.IsEnabled = online && info != null;
        _sync = false;
        _allowHint.Text = _allow.IsToggled ? "O PC aceita o celular pelo Tailscale" : "Desligado: só no Wi‑Fi de casa";
    }

    static void SetBadge(Border b, string text, Color c)
    {
        if (b.Content is Label l) { l.Text = text; l.TextColor = c; }
        b.Stroke = c;
        b.StrokeThickness = 1.2;
        b.BackgroundColor = c.WithAlpha(0.08f);
    }

    async Task ToggleAsync(bool on)
    {
        if (_sync) return;
        var live = LiveService.Instance;
        if (!on && live.Away && !await DisplayAlertAsync("Desligar fora de casa?",
                "Você está conectado pelo Tailscale: a conexão cai agora e só volta no Wi‑Fi de casa.", "Desligar", "Cancelar"))
        {
            Show();
            return;
        }
        try { await live.SetAwayAsync(on); }
        catch (Exception ex) when (ex is not ApiException { Unauthorized: true }) { await Ui.Toast(Friendly(ex)); }
        Show();
    }
}
