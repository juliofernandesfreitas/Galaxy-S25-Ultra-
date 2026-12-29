using System.Net;
using ControleVentoinhasMobile.Services;
using ControleVentoinhasMobile.Views;

namespace ControleVentoinhasMobile.Pages;

/// <summary>
/// Monitor (PC 3.30+): brilho, contraste, volume, entrada e energia da tela física, por DDC/CI.
/// Valores só vão ao PC quando o dedo solta o controle; trocar a entrada e desligar pedem confirmação (e digital/PIN).
/// Não consulta o monitor em laço (cada leitura conversa com ele): lê ao abrir, ao tocar em Atualizar e depois de cada mudança.
/// </summary>
public sealed class MonitorPage : LivePage
{
    readonly Label _hint = Ui.Sub("", 14);
    readonly VerticalStackLayout _list = new() { Spacing = 12 };
    readonly VerticalStackLayout _screen = new() { Spacing = 8 };
    readonly Button _refresh = Ui.Outline("Procurar de novo");
    bool _busy, _loaded;

    public MonitorPage() : base("Monitor", "Menu")
    {
        Body.Add(_hint);
        Body.Add(_list);
        Body.Add(_screen);
        _refresh.Clicked += async (_, _) => await LoadAsync(fresh: true);
        Body.Add(_refresh);
        Body.Add(Ui.Sub("Fala com o monitor pelo cabo de vídeo (DDC/CI). Se nada aparecer, ligue o DDC/CI no menu do monitor. Quem entrou como visita não vê nem muda o monitor.", 12));
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        if (!_loaded) _ = LoadAsync(fresh: false);
    }

    protected override void Render(StatusDto s) { }

    async Task LoadAsync(bool fresh)
    {
        if (Api is not { } api || _busy) return;
        _busy = true;
        try
        {
            MonitorsDto? r = null;
            for (int i = 0; i < 6; i++) // a primeira procura pode demorar: o PC devolve scanning e pede para repetir
            {
                try { r = await api.GetAsync<MonitorsDto>("/api/monitors" + (fresh && i == 0 ? "?fresh=1" : "")); }
                catch (Exception ex) when (i < 5 && (ex is TaskCanceledException || ex is ApiException { Offline: true }))
                {
                    // a primeira procura passa do prazo de 6 s da conexão: o PC segue procurando, então só pergunta de novo (sem fresh)
                    r = new MonitorsDto { Scanning = true };
                }
                if (!r.Scanning) break;
                _hint.TextColor = Ui.SubText;
                _hint.Text = "Procurando os monitores…";
                await Task.Delay(2000);
            }
            _loaded = true;
            Show(r!);
        }
        catch (ApiException e) when (e.Status == HttpStatusCode.Forbidden) { Warn("Quem entrou como visita não vê nem muda o monitor."); }
        catch (ApiException e) when (e.Status is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed)
        { Warn("O monitor precisa do programa do PC atualizado (Central do PC 3.30 ou mais nova)."); }
        catch (ApiException e) when (e.Unauthorized) { }
        catch (Exception e) { Warn(Friendly(e)); }
        finally { _busy = false; }
    }

    void Warn(string text)
    {
        _hint.TextColor = Ui.Warn;
        _hint.Text = text;
    }

    void Show(MonitorsDto r)
    {
        _list.Clear();
        _screen.Clear();
        _hint.TextColor = Ui.SubText;
        _hint.Text = "";
        if (!r.Supported)
        {
            Warn(string.IsNullOrWhiteSpace(r.Reason) ? "Este PC não consegue controlar o monitor." : r.Reason!);
            if (r.ScreenOffSupported) _screen.Add(ScreenCard()); // apagar as telas pelo Windows não depende do DDC/CI
            return;
        }
        if (r.Monitors.Count == 0)
            Warn(r.Invalid.Count > 0 ? "Nenhum monitor respondeu: " + string.Join(", ", r.Invalid) + "." : "Nenhum monitor com DDC/CI encontrado.");
        foreach (var m in r.Monitors) _list.Add(Card(m));
        if (r.Invalid.Count > 0 && r.Monitors.Count > 0)
            _list.Add(Ui.Sub("Sem resposta: " + string.Join(", ", r.Invalid), 13));
        if (r.ScreenOffSupported) _screen.Add(ScreenCard());
    }

    View ScreenCard()
    {
        var off = Ui.Outline("Apagar as telas");
        off.TextColor = Ui.Warn;
        off.Clicked += async (_, _) =>
        {
            if (await Call(a => a.PostAsync("/api/monitors/screen", new { state = "off" })))
                await Ui.Toast("Telas apagadas. Mexer no mouse ou no teclado do PC acende de novo.");
        };
        var on = Ui.Outline("Acender as telas");
        on.Clicked += async (_, _) => { await Call(a => a.PostAsync("/api/monitors/screen", new { state = "on" })); };
        var row = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Star) }, ColumnSpacing = 8 };
        row.Add(off, 0, 0);
        row.Add(on, 1, 0);
        return Ui.Card(new VerticalStackLayout
        {
            Spacing = 8,
            Children =
            {
                Ui.Caption("Telas pelo Windows", Ui.Teal),
                Ui.Sub("Apaga as imagens sem desligar o monitor; qualquer mexida no mouse ou teclado acende.", 13),
                row,
            }
        }, 14, Ui.Teal);
    }

    View Card(MonitorDto m)
    {
        var box = new VerticalStackLayout { Spacing = 8 };
        string title = (m.Primary ? "★ " : "") + (string.IsNullOrWhiteSpace(m.Name) ? "Monitor" : m.Name);
        box.Add(new Label { Text = title, FontFamily = Ui.FontHudBold, FontSize = 18, TextColor = Ui.Text });
        if (!string.IsNullOrWhiteSpace(m.Connector)) box.Add(Ui.Sub(m.Connector!, 13));
        if (m.Settling) box.Add(Note("O monitor ainda não confirmou. Espere uns segundos e toque em Procurar de novo.", Ui.Warn));
        if (!m.Ok)
        {
            box.Add(Note(string.IsNullOrWhiteSpace(m.Error) ? "O monitor não respondeu agora (desligado ou em outra entrada)." : m.Error!, Ui.Danger));
            box.Add(PowerRow(m));
            return Ui.Card(box, 14, Ui.Danger);
        }
        if (m.Brightness is { } b) box.Add(SliderRow("Brilho", b, Ui.Yellow, m, "brightness"));
        if (m.Contrast is { } c) box.Add(SliderRow("Contraste", c, Ui.Teal, m, "contrast"));
        if (m.Volume is { } v) box.Add(SliderRow("Volume", v, Ui.Blue, m, "volume"));
        if (m.Input is { } i) box.Add(InputRow(m, i));
        if (m.Power != null) box.Add(PowerRow(m));
        return Ui.Card(box, 14, Ui.Accent);
    }

    static Label Note(string text, Color color) => new() { Text = text, FontFamily = Ui.FontBody, FontSize = 13, TextColor = color };

    View SliderRow(string label, MonitorValueDto v, Color color, MonitorDto m, string field)
    {
        var val = new Label { Text = v.Value + "%", FontFamily = Ui.FontMonoBold, FontSize = 16, TextColor = color, WidthRequest = 52, HorizontalTextAlignment = TextAlignment.End, VerticalOptions = LayoutOptions.Center };
        var s = new Slider { Minimum = 0, Maximum = 100, Value = Math.Clamp(v.Value, 0, 100), MinimumTrackColor = color, ThumbColor = color, VerticalOptions = LayoutOptions.Center };
        s.ValueChanged += (_, e) => val.Text = (int)Math.Round(e.NewValue) + "%";
        string id = m.Id;
        s.DragCompleted += async (_, _) =>
        {
            int target = (int)Math.Round(s.Value);
            var body = new Dictionary<string, object> { [field] = target };
            await SendAsync(id, body, reload: false);
        };
        var g = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto) }, ColumnSpacing = 8 };
        g.Add(s, 0, 0);
        g.Add(val, 1, 0);
        return new VerticalStackLayout { Spacing = 0, Children = { Ui.Caption(label, color), g } };
    }

    View InputRow(MonitorDto m, MonitorInputDto inp)
    {
        var col = new VerticalStackLayout { Spacing = 6 };
        col.Add(Ui.Caption("Entrada · agora " + (string.IsNullOrWhiteSpace(inp.Name) ? "?" : inp.Name), Ui.Orange));
        var flex = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap, Direction = Microsoft.Maui.Layouts.FlexDirection.Row };
        foreach (var o in inp.Options)
        {
            bool cur = o.Value == inp.Value;
            var b = new Button
            {
                Text = o.Name, FontFamily = Ui.FontHudBold, FontSize = 13, CornerRadius = 4, HeightRequest = 40, Padding = new Thickness(12, 0),
                Margin = new Thickness(0, 0, 8, 6),
                BackgroundColor = cur ? Ui.Orange : Ui.Surface2, TextColor = cur ? Ui.OnAccent : Ui.Orange, BorderColor = Ui.Orange, BorderWidth = 1,
            };
            string name = o.Name, id = m.Id;
            int value = o.Value;
            b.Clicked += async (_, _) =>
            {
                if (cur) return;
                if (!await DisplayAlertAsync("Trocar a entrada?", $"O monitor vai para {name}. Se não houver sinal nela, a tela pode ficar preta; aí use o botão do monitor para voltar.", "Trocar", "Cancelar")) return;
                await SendAsync(id, new Dictionary<string, object> { ["input"] = value, ["confirm"] = true }, reload: true);
            };
            flex.Add(b);
        }
        col.Add(flex);
        if (!inp.OptionsKnown)
            col.Add(Ui.Sub("O monitor não informou as outras entradas; só a atual aparece.", 12));
        return col;
    }

    View PowerRow(MonitorDto m)
    {
        string id = m.Id;
        var on = Ui.Outline("Ligar");
        on.Clicked += async (_, _) => await SendAsync(id, new Dictionary<string, object> { ["power"] = "on" }, reload: true);
        var off = Ui.Outline("Desligar");
        off.TextColor = Ui.Danger;
        off.Clicked += async (_, _) =>
        {
            if (!await DisplayAlertAsync("Desligar o monitor?", "Ele pode não ligar de novo pelo app (depende do monitor). Se isso acontecer, use o botão dele.", "Desligar", "Cancelar")) return;
            if (!await SecureConfirm.AskAsync("Desligar o monitor", "Confirme para desligar o monitor")) return;
            await SendAsync(id, new Dictionary<string, object> { ["power"] = "off", ["confirm"] = true }, reload: true);
        };
        var g = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Star) }, ColumnSpacing = 8, Margin = new Thickness(0, 4, 0, 0) };
        g.Add(on, 0, 0);
        g.Add(off, 1, 0);
        return new VerticalStackLayout { Spacing = 4, Children = { Ui.Caption("Energia do monitor", Ui.Danger), g } };
    }

    /// <summary>Manda a mudança; o erro do PC (409 etc.) aparece com o texto dele, em português.</summary>
    async Task SendAsync(string id, Dictionary<string, object> body, bool reload)
    {
        if (Api is not { } api) return;
        try
        {
            var r = await api.PostAsync<MonitorDto>("/api/monitors/" + id, body);
            if (r.Settling) await Ui.Toast("O monitor está trocando. Espere uns segundos.");
            if (reload)
            {
                await Task.Delay(r.Settling ? 3000 : 800);
                await LoadAsync(fresh: false);
            }
        }
        catch (ApiException e) when (e.Unauthorized) { }
        catch (ApiException e) when (e.Status == HttpStatusCode.NotFound)
        {
            await Ui.Toast("O monitor saiu da lista. Procurando de novo…");
            await LoadAsync(fresh: true);
        }
        catch (ApiException e) when (e.Status is HttpStatusCode.Conflict or HttpStatusCode.BadRequest)
        {
            await Ui.Toast(string.IsNullOrWhiteSpace(e.Message) || e.Message.StartsWith("HTTP") ? "O monitor recusou o comando." : e.Message);
            await LoadAsync(fresh: false); // volta o controle para o valor que vale
        }
        catch (Exception e) { await Ui.Toast(Friendly(e)); }
    }
}
