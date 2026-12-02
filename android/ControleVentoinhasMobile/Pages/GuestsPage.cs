using System.Net;
using ControleVentoinhasMobile.Services;
using ControleVentoinhasMobile.Views;
using ZXing.Net.Maui;
using ZXing.Net.Maui.Controls;

namespace ControleVentoinhasMobile.Pages;

/// <summary>
/// Acesso de visita (PC 3.27+): QR com token de 1, 4 ou 24 h que só deixa ver o PC e trocar o perfil de ventoinhas.
/// Cria, lista e revoga (1 toque). A visita abre o QR no app dela (ou o link cventoinhas://guest) e entra sem código.
/// </summary>
public sealed class GuestsPage : LivePage
{
    readonly VerticalStackLayout _created = new() { Spacing = 8 };
    readonly VerticalStackLayout _list = new() { Spacing = 8 };
    readonly Label _hint = Ui.Sub("", 13);
    readonly Button _revokeAll = Ui.Outline("Revogar todas");
    readonly Label _empty = Ui.Sub("Nenhuma visita ativa.", 14);
    DateTime _listAt;
    bool _busy;

    public GuestsPage() : base("Visitas", "Menu")
    {
        Body.Add(Ui.Card(new VerticalStackLayout
        {
            Spacing = 8,
            Children =
            {
                Ui.Caption("Criar acesso de visita"),
                Ui.Sub("A visita lê o QR no app Central do PC dela e vê as temperaturas e os perfis, e pode trocar o perfil de ventoinhas. Não desliga, não reinicia, não troca de sistema e não mexe em curvas nem configurações.", 14),
                DurationRow(),
                _hint,
            }
        }, 14, Ui.Blue));
        Body.Add(_created);

        Body.Add(Ui.Section("Visitas ativas", Ui.Blue));
        Body.Add(Ui.Card(new VerticalStackLayout { Spacing = 6, Children = { _list, _empty } }, 14));
        _revokeAll.Margin = new Thickness(0, 8, 0, 0);
        _revokeAll.TextColor = Ui.Danger;
        _revokeAll.IsVisible = false;
        _revokeAll.Clicked += async (_, _) =>
        {
            if (!await DisplayAlertAsync("Revogar todas as visitas?", "Todo mundo que entrou por QR perde o acesso na hora.", "Revogar todas", "Cancelar")) return;
            if (await Call(a => a.DeleteAsync("/api/guests"))) await LoadAsync();
        };
        Body.Add(_revokeAll);
        Body.Add(Ui.Sub("Só um aparelho pareado cria e revoga. Cada criação e revogação vai para a Linha do tempo do PC, com o nome deste celular.", 12));
    }

    View DurationRow()
    {
        var g = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Star), new(GridLength.Star) }, ColumnSpacing = 8, Margin = new Thickness(0, 4, 0, 0) };
        int col = 0;
        foreach (var (label, h) in new[] { ("1 HORA", 1), ("4 HORAS", 4), ("24 HORAS", 24) })
        {
            var b = new Button
            {
                Text = label, FontFamily = Ui.FontHudBold, FontSize = 14, CharacterSpacing = 1, CornerRadius = 4, HeightRequest = 48,
                BackgroundColor = Ui.Surface2, TextColor = Ui.Blue, BorderColor = Ui.Blue, BorderWidth = 1.2,
            };
            int hours = h;
            b.Clicked += async (_, _) => await CreateAsync(hours);
            g.Add(b, col++, 0);
        }
        return g;
    }

    async Task CreateAsync(int hours)
    {
        if (_busy) return;
        _busy = true;
        try
        {
            string? name = await DisplayPromptAsync("Nome da visita", "Opcional (aparece na lista e na linha do tempo).", "Criar", "Cancelar", "Ex.: Ana", 40, Keyboard.Text, "");
            if (name == null) return;
            var r = await Call(a => a.PostAsync<GuestDto>("/api/guests", new { hours, name = name.Trim() }));
            if (r == null) return;
            ShowCreated(r);
            await LoadAsync();
        }
        finally { _busy = false; }
    }

    void ShowCreated(GuestDto g)
    {
        _created.Clear();
        if (string.IsNullOrEmpty(g.Link)) return;
        var qr = new BarcodeGeneratorView
        {
            Format = BarcodeFormat.QrCode, Value = g.Link, WidthRequest = 240, HeightRequest = 240,
            ForegroundColor = Colors.Black, BackgroundColor = Colors.White, HorizontalOptions = LayoutOptions.Center,
        };
        var share = Ui.Outline("Compartilhar o link");
        share.Clicked += async (_, _) =>
        {
            try { await Share.Default.RequestAsync(new ShareTextRequest { Text = g.Link, Title = "Acesso de visita ao PC" }); } catch { }
        };
        var revoke = Ui.Outline("Revogar agora");
        revoke.TextColor = Ui.Danger;
        revoke.Clicked += async (_, _) =>
        {
            if (await Call(a => a.DeleteAsync("/api/guests/" + g.Id))) { _created.Clear(); await LoadAsync(); }
        };
        _created.Add(Ui.Card(new VerticalStackLayout
        {
            Spacing = 8,
            Children =
            {
                Ui.Caption($"QR de {(string.IsNullOrEmpty(g.Name) ? "visita" : g.Name)} · vale {g.Hours} h"),
                new Border { BackgroundColor = Colors.White, Padding = 10, StrokeThickness = 0, HorizontalOptions = LayoutOptions.Center, Content = qr },
                Ui.Sub($"Mostre este QR para a visita ler no app Central do PC (Conectar › Ler QR code) ou use a câmera do celular dela. Vence {Expiry(g.ExpiresAt)}. Depois que sair desta tela o QR não aparece de novo: crie outro se precisar.", 13),
                share, revoke,
            }
        }, 14, Ui.Good));
    }

    protected override int PollSeconds => 10;

    protected override async Task PollAsync()
    {
        if ((DateTime.Now - _listAt).TotalSeconds < 4) return;
        await LoadAsync();
    }

    async Task LoadAsync()
    {
        if (Api is not { } api) return;
        try
        {
            var r = await api.GetAsync<GuestListDto>("/api/guests");
            _listAt = DateTime.Now;
            _hint.Text = "";
            Show(r.Guests);
        }
        catch (ApiException e) when (e.Status is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed)
        {
            _hint.TextColor = Ui.Warn;
            _hint.Text = "Visitas precisam do programa do PC atualizado (Central do PC 3.27 ou mais nova).";
        }
        catch (ApiException e) when (e.Status == HttpStatusCode.Forbidden)
        {
            _hint.TextColor = Ui.Warn;
            _hint.Text = "Quem entrou como visita não cria nem revoga visitas.";
        }
        catch (Exception) { }
    }

    protected override void Render(StatusDto s) { }

    void Show(List<GuestDto> guests)
    {
        _list.Clear();
        foreach (var g in guests.OrderBy(g => g.ExpiresAt))
        {
            var revoke = new Button
            {
                Text = "REVOGAR", FontFamily = Ui.FontHudBold, FontSize = 12, CharacterSpacing = 1, CornerRadius = 4, HeightRequest = 38,
                BackgroundColor = Ui.Surface2, TextColor = Ui.Danger, BorderColor = Ui.Danger, BorderWidth = 1, Padding = new Thickness(10, 0),
                VerticalOptions = LayoutOptions.Center,
            };
            string id = g.Id;
            revoke.Clicked += async (_, _) =>
            {
                if (await Call(a => a.DeleteAsync("/api/guests/" + id))) await LoadAsync();
            };
            string left = g.SecondsLeft is int s ? Left(s) : Expiry(g.ExpiresAt);
            var info = new VerticalStackLayout
            {
                Spacing = 1,
                Children =
                {
                    new Label { Text = (g.Online ? "● " : "○ ") + (string.IsNullOrEmpty(g.Name) ? "Visita" : g.Name), FontFamily = Ui.FontHudBold, FontSize = 17, TextColor = g.Online ? Ui.Good : Ui.Text },
                    Ui.Sub($"vence em {left}" + (g.LastSeen is { } seen ? $" · visto {seen:HH:mm}" : " · ainda não entrou"), 13),
                }
            };
            var row = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto) }, ColumnSpacing = 8 };
            row.Add(info, 0, 0);
            row.Add(revoke, 1, 0);
            _list.Add(row);
        }
        _empty.IsVisible = guests.Count == 0;
        _revokeAll.IsVisible = guests.Count > 1;
    }

    static string Left(int sec)
    {
        var t = TimeSpan.FromSeconds(Math.Max(0, sec));
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours} h {t.Minutes:00} min" : $"{Math.Max(1, t.Minutes)} min";
    }

    static string Expiry(DateTime? at) => at is { } d ? $"às {d:HH:mm}" + (d.Date != DateTime.Today ? $" de {d:dd/MM}" : "") : "";
}
