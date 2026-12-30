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
        if (m.Mode is { } md) box.Add(ModeRow(m, md));
        if (m.Input is { } i) box.Add(InputRow(m, i));
        if (m.Extras is { Count: > 0 } ex) box.Add(ExtrasBox(m, ex));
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

    /// <summary>Modo de imagem (LG: Cinema, Foto, Jogos FPS 1…). Tocar troca; segurar dá um nome ao modo (os códigos do fabricante não são confirmados).</summary>
    View ModeRow(MonitorDto m, MonitorModeDto md)
    {
        var col = new VerticalStackLayout { Spacing = 6 };
        col.Add(Ui.Caption("Modo de imagem · agora " + (string.IsNullOrWhiteSpace(md.Name) ? "0x" + md.Value.ToString("X2") : md.Name), Ui.Good));
        var flex = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap, Direction = Microsoft.Maui.Layouts.FlexDirection.Row };
        string id = m.Id;
        foreach (var o in md.Options)
        {
            bool cur = o.Value == md.Value;
            int value = o.Value;
            string name = string.IsNullOrWhiteSpace(o.Name) ? "Modo 0x" + value.ToString("X2") : o.Name;
            var b = Chip(name, cur, Ui.Good);
            b.Clicked += async (_, _) =>
            {
                if (cur) return;
                await SendAsync(id, new Dictionary<string, object> { ["mode"] = value }, reload: true);
            };
            flex.Add(b);
        }
        col.Add(flex);
        if (md.Options.Count == 0)
        {
            var rename = Ui.Outline("Dar nome ao modo atual");
            rename.Clicked += async (_, _) => await RenameAsync(id, "DC:" + md.Value.ToString("X2"), md.Name, $"o modo 0x{md.Value:X2}");
            col.Add(rename);
            col.Add(Ui.Sub("O monitor não listou os outros modos, então só dá para ver o atual.", 12));
        }
        else
        {
            var ren = new Label { Text = "✎ dar nome a um modo", FontFamily = Ui.FontBody, FontSize = 13, TextColor = Ui.Teal };
            ren.GestureRecognizers.Add(new TapGestureRecognizer
            {
                Command = new Command(async () =>
                {
                    // o código no fim mantém as linhas únicas, mesmo que dois modos tenham o mesmo nome
                    string Nm(MonitorOptionDto o) => (string.IsNullOrWhiteSpace(o.Name) ? "Modo" : o.Name) + " (0x" + o.Value.ToString("X2") + ")";
                    var names = md.Options.Select(Nm).ToArray();
                    var pick = await DisplayActionSheetAsync("Qual modo você quer nomear?", "Cancelar", null, names);
                    int i = Array.IndexOf(names, pick);
                    if (i >= 0) await RenameAsync(id, "DC:" + md.Options[i].Value.ToString("X2"), md.Options[i].Name, $"o modo 0x{md.Options[i].Value:X2}");
                })
            });
            col.Add(ren);
            col.Add(Ui.Sub("Troque para um modo, veja como a imagem fica e dê um nome (ex.: Cinema). O código de cada modo vem do fabricante e não é garantido.", 12));
        }
        return col;
    }

    /// <summary>Ajustes do fabricante (E0 a FF): mostra o nome que o Júlio deu ou o código, para testar e nomear.</summary>
    View ExtrasBox(MonitorDto m, List<MonitorExtraDto> extras)
    {
        var col = new VerticalStackLayout { Spacing = 10 };
        col.Add(Ui.Caption("Ajustes do fabricante (modo jogo e outros)", Ui.Teal));
        col.Add(Ui.Sub("O PC não sabe o que cada código faz: mude, veja o que acontece na tela e dê um nome. Cada mudança pede confirmação.", 12));
        string id = m.Id;
        foreach (var x in extras.OrderBy(x => x.Code, StringComparer.OrdinalIgnoreCase))
        {
            string title = string.IsNullOrWhiteSpace(x.Label) ? "Ajuste 0x" + x.Code : x.Label!;
            string code = x.Code.ToUpperInvariant();
            var head = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto) }, ColumnSpacing = 8 };
            head.Add(new Label { Text = title, FontFamily = Ui.FontHudBold, FontSize = 15, TextColor = Ui.Text, VerticalOptions = LayoutOptions.Center }, 0, 0);
            var ren = new Label { Text = "✎ nomear", FontFamily = Ui.FontBody, FontSize = 13, TextColor = Ui.Teal, VerticalOptions = LayoutOptions.Center };
            ren.GestureRecognizers.Add(new TapGestureRecognizer { Command = new Command(async () => await RenameAsync(id, code, x.Label ?? "", $"o ajuste 0x{code}")) });
            head.Add(ren, 1, 0);
            var item = new VerticalStackLayout { Spacing = 4 };
            item.Add(head);
            if (x.Options.Count > 0)
            {
                var flex = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap, Direction = Microsoft.Maui.Layouts.FlexDirection.Row };
                foreach (int v in x.Options)
                {
                    bool cur = v == x.Value;
                    int value = v;
                    var b = Chip(v.ToString(), cur, Ui.Teal);
                    b.Clicked += async (_, _) =>
                    {
                        if (cur) return;
                        await ChangeExtraAsync(id, code, title, value);
                    };
                    flex.Add(b);
                }
                item.Add(flex);
            }
            else if (x.Max <= 0)
            {
                // o monitor não informou o máximo (leitura não contínua): o PC aceita 0 a 65535, então pede o número em vez de um slider limitado
                var set = Ui.Outline($"Valor agora: {x.Value} · mudar");
                set.Clicked += async (_, _) =>
                {
                    var txt = await DisplayPromptAsync(title, "Novo valor (inteiro de 0 a 65535). O monitor não informou o máximo.", "Continuar", "Cancelar", initialValue: x.Value.ToString(), keyboard: Keyboard.Numeric);
                    if (txt == null || !int.TryParse(txt.Trim(), out var nv) || nv < 0 || nv > 65535) { if (txt != null) await Ui.Toast("Número de 0 a 65535."); return; }
                    if (nv != x.Value) await ChangeExtraAsync(id, code, title, nv);
                };
                item.Add(set);
            }
            else
            {
                int max = x.Max;
                var val = new Label { Text = x.Value.ToString(), FontFamily = Ui.FontMonoBold, FontSize = 16, TextColor = Ui.Teal, WidthRequest = 52, HorizontalTextAlignment = TextAlignment.End, VerticalOptions = LayoutOptions.Center };
                var s = new Slider { Minimum = 0, Maximum = max, Value = Math.Clamp(x.Value, 0, max), MinimumTrackColor = Ui.Teal, ThumbColor = Ui.Teal, VerticalOptions = LayoutOptions.Center };
                s.ValueChanged += (_, e) => val.Text = ((int)Math.Round(e.NewValue)).ToString();
                s.DragCompleted += async (_, _) => await ChangeExtraAsync(id, code, title, (int)Math.Round(s.Value));
                var g = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto) }, ColumnSpacing = 8 };
                g.Add(s, 0, 0);
                g.Add(val, 1, 0);
                item.Add(g);
                item.Add(Ui.Sub($"valor 0 a {max}", 12));
            }
            col.Add(item);
        }
        return col;
    }

    async Task ChangeExtraAsync(string monitorId, string code, string title, int value)
    {
        if (!await DisplayAlertAsync("Mudar ajuste do monitor?", $"“{title}” (0x{code}) vai para {value}. O PC não sabe o que esse código faz no seu monitor; se a imagem estranhar, volte ao valor anterior.", "Mudar", "Cancelar"))
        { await LoadAsync(fresh: false); return; } // devolve o controle ao valor que vale
        await SendAsync(monitorId, new Dictionary<string, object> { ["extras"] = new Dictionary<string, int> { [code] = value }, ["confirm"] = true }, reload: true);
    }

    async Task RenameAsync(string monitorId, string key, string current, string what)
    {
        var txt = await DisplayPromptAsync("Dar nome", $"Nome para {what} (vale no PC e no app; vazio apaga).", "Salvar", "Cancelar", "Ex.: Cinema", 40, Keyboard.Text, current ?? "");
        if (txt == null) return;
        await SendAsync(monitorId, new Dictionary<string, object> { ["labels"] = new Dictionary<string, string> { [key] = txt.Trim() } }, reload: true);
    }

    static Button Chip(string text, bool current, Color color) => new()
    {
        Text = text, FontFamily = Ui.FontHudBold, FontSize = 13, CornerRadius = 4, HeightRequest = 40, Padding = new Thickness(12, 0),
        Margin = new Thickness(0, 0, 8, 6),
        BackgroundColor = current ? color : Ui.Surface2, TextColor = current ? Ui.OnAccent : color, BorderColor = color, BorderWidth = 1,
    };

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
