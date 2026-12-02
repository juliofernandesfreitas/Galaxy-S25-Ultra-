using Microsoft.Maui.Controls.Shapes;
using ControleVentoinhasMobile.Services;
using ControleVentoinhasMobile.Views;

namespace ControleVentoinhasMobile.Pages;

/// <summary>Alertas no celular: o que avisar, com o app fechado ou não, os últimos alertas e os atalhos do Android.</summary>
public sealed class AlertsPage : LivePage
{
    readonly Switch _bg = NewSwitch(ConnectionStore.AlertsBackground);
    readonly Button _temp = PickButton($"{ConnectionStore.AlertTemp:0} °C");
    readonly Switch _fan = NewSwitch(ConnectionStore.AlertFanStop), _disk = NewSwitch(ConnectionStore.AlertDisk),
        _off = NewSwitch(ConnectionStore.AlertOffline), _ses = NewSwitch(ConnectionStore.AlertSessionEnd), _game = NewSwitch(ConnectionStore.AlertGameEnd), _pairSw = NewSwitch(ConnectionStore.AlertPaired), _fixed = NewSwitch(ConnectionStore.PersistentTemps);
    readonly VerticalStackLayout _history = new();
    readonly Switch _nDownload = NewSwitch(true, Ui.Teal), _nRender = NewSwitch(true, Ui.Teal), _nGame = NewSwitch(true, Ui.Teal);
    readonly Label _nHint = Ui.Sub("", 12);
    readonly View _noticesCard;
    bool _nSync;

    public AlertsPage() : base("Alertas", "Menu")
    {
        Body.Add(Ui.Card(new VerticalStackLayout
        {
            Children =
            {
                RowOf("Avisar com o app fechado", "Notificação no celular, como uma mensagem", _bg),
                Line(),
                RowOf("CPU ou GPU acima de", (string?)null, _temp),
                Line(),
                RowOf("Ventoinha parada", "Quando uma ventoinha marcar 0 RPM em uso", _fan),
                Line(),
                RowOf("SSD com problema", "Saúde do disco em Atenção ou Crítica", _disk),
                Line(),
                RowOf("PC desconectou", "Avisa se o PC sumir da rede (travou ou desligou)", _off),
                Line(),
                RowOf("Fim da sessão de jogo", "Resumo: temperatura máxima, duração, custo", _ses),
                Line(),
                RowOf("Jogo fechado", "Quando o jogo fecha (3 min ou mais): tempo, temperatura máxima, FPS médio e energia, mesmo sem gravar sessão", _game),
                Line(),
                RowOf("Novo aparelho pareado", "Avisa quando outro celular for pareado com o PC (Central do PC 3.25 ou mais nova)", _pairSw),
            }
        }, 14, Ui.Danger));
        Body.Add(Ui.Section("Avisos do PC", Ui.Teal));
        var test = Solid("Mandar um aviso de teste", Ui.Teal);
        test.Margin = new Thickness(0, 10, 0, 0);
        test.Clicked += async (_, _) =>
        {
            if (await Call(a => a.PostAsync<NoticesDto>("/api/notices/test")) is { } r) { ShowNotices(r); await Ui.Toast("Pedido enviado. A notificação chega em alguns segundos."); }
        };
        _noticesCard = Ui.Card(new VerticalStackLayout
        {
            Children =
            {
                RowOf("Download terminou", "Arquivo novo na pasta Downloads do PC que parou de crescer", _nDownload),
                Line(),
                RowOf("Render pronto", "Blender, Premiere, DaVinci, HandBrake, FFmpeg... depois de trabalhar 1 min ou mais", _nRender),
                Line(),
                RowOf("Jogo atualizado", "Jogos da Steam que terminaram de baixar ou atualizar", _nGame),
                _nHint, test,
            }
        }, 14, Ui.Teal);
        Body.Add(_noticesCard);
        _nDownload.Toggled += async (_, e) => await SetNoticeAsync("download", e.Value);
        _nRender.Toggled += async (_, e) => await SetNoticeAsync("render", e.Value);
        _nGame.Toggled += async (_, e) => await SetNoticeAsync("gameUpdate", e.Value);
        Body.Add(new ContentView { HeightRequest = 6 });

        Body.Add(Ui.Sub("Cada tipo vibra de um jeito: temperatura = 3 longas, ventoinha parada = 4 curtinhas, PC desconectado = 2 longas e lentas, disco = curta e longa, fim de sessão = 1 toque leve, avisos do PC = 2 toques leves, aparelho pareado = 3 médias.", 12));
        Body.Add(new ContentView { HeightRequest = 6 });
        Body.Add(Ui.Sub("Com o app aberto os avisos sempre chegam. Com ele fechado, o Android mostra uma notificação fixa enquanto vigia o PC.", 12));

        var clear = new Button { Text = "LIMPAR", FontFamily = Ui.FontHud, FontSize = 12, CharacterSpacing = 1, BackgroundColor = Colors.Transparent, TextColor = Ui.SubText, Padding = new Thickness(8, 0), HeightRequest = 34, MinimumHeightRequest = 34, HorizontalOptions = LayoutOptions.End };
        clear.Clicked += (_, _) => AlertMonitor.Clear();
        var histHead = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto) } };
        histHead.Add(Ui.Section("Últimos alertas", Ui.Danger), 0, 0);
        histHead.Add(clear, 1, 0);
        Body.Add(histHead);
        Body.Add(Ui.Card(_history, 14));

        Body.Add(Ui.Section("Atalhos do Android", Ui.Accent));
        Body.Add(Ui.Card(new VerticalStackLayout
        {
            Children =
            {
                RowOf("Botão na cortina", "Puxe a cortina do Android, toque no lápis e arraste \"Perfil do PC\". Mostra o perfil e as temperaturas da CPU e da GPU; cada toque troca o perfil.", Badge("Novo", Ui.Teal)),
                Line(),
                RowOf("Notificação fixa com as temperaturas", "CPU, GPU e consumo sempre à vista, também com a tela desligada e na Now Bar da tela de bloqueio", _fixed),
            }
        }, 14, Ui.Accent));

        _bg.Toggled += async (_, e) => await SetBackgroundAsync(() => ConnectionStore.AlertsBackground = e.Value, e.Value, _bg);
        _fixed.Toggled += async (_, e) => await SetBackgroundAsync(() => ConnectionStore.PersistentTemps = e.Value, e.Value, _fixed);
        _fan.Toggled += (_, e) => ConnectionStore.AlertFanStop = e.Value;
        _disk.Toggled += (_, e) => ConnectionStore.AlertDisk = e.Value;
        _off.Toggled += (_, e) => ConnectionStore.AlertOffline = e.Value;
        _ses.Toggled += (_, e) => ConnectionStore.AlertSessionEnd = e.Value;
        _game.Toggled += (_, e) => ConnectionStore.AlertGameEnd = e.Value;
        _pairSw.Toggled += (_, e) => ConnectionStore.AlertPaired = e.Value;
        _temp.Clicked += async (_, _) =>
        {
            var options = new[] { 70, 75, 80, 85, 90, 95 }.Select(t => $"{t} °C").ToArray();
            var pick = await DisplayActionSheetAsync("Avisar quando CPU ou GPU passar de", "Cancelar", null, options);
            if (pick == null || !pick.EndsWith("°C")) return;
            ConnectionStore.AlertTemp = float.Parse(pick.Split(' ')[0]);
            _temp.Text = pick.ToUpperInvariant() + "  ▾";
        };
    }

    protected override async Task PollAsync()
    {
        try { ShowNotices(await Api!.GetAsync<NoticesDto>("/api/notices")); }
        catch (ApiException e) when (e.Status == System.Net.HttpStatusCode.NotFound)
        {
            _noticesCard.IsEnabled = false;
            _nHint.Text = "Atualize a Central do PC (3.23 ou mais nova) para receber esses avisos.";
        }
        catch { }
    }

    void ShowNotices(NoticesDto n)
    {
        _nSync = true;
        _nDownload.IsToggled = n.Download;
        _nRender.IsToggled = n.Render;
        _nGame.IsToggled = n.GameUpdate;
        _nSync = false;
        var parts = new List<string>();
        parts.Add(n.DownloadDirs.Count > 0 ? "Pasta: " + string.Join(", ", n.DownloadDirs.Take(2)) : "Pasta Downloads não encontrada no PC");
        parts.Add(n.SteamLibraries > 0 ? $"Steam: {n.SteamLibraries} biblioteca(s)" : "Steam não encontrada no PC");
        _nHint.Text = string.Join(" · ", parts) + ". Precisa do \"Avisar com o app fechado\" ligado para chegar com o app fechado.";
        _nHint.Margin = new Thickness(0, 6, 0, 0);
    }

    async Task SetNoticeAsync(string key, bool on)
    {
        if (_nSync) return;
        var body = new System.Text.Json.Nodes.JsonObject { [key] = on };
        if (await Call(a => a.PostAsync<NoticesDto>("/api/notices", body)) is { } r) ShowNotices(r);
    }

    async Task SetBackgroundAsync(Action save, bool on, Switch sw)
    {
        if (on && !await BackgroundMonitor.EnsureNotificationPermissionAsync())
        {
            sw.IsToggled = false;
            await Ui.Toast("Sem permissão de notificação o Android não mostra os avisos. Libere em Configurações do Android → Apps → Central do PC → Notificações.");
            return;
        }
        save();
        BackgroundMonitor.Sync();
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        AlertMonitor.Changed += RenderHistory;
        RenderHistory();
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        AlertMonitor.Changed -= RenderHistory;
    }

    void RenderHistory()
    {
        _history.Clear();
        var list = AlertMonitor.History();
        if (list.Count == 0)
        {
            _history.Add(Ui.Sub("Nenhum alerta ainda. Quando algo acontecer no PC, aparece aqui (mesmo que a notificação tenha sido apagada).", 14));
            return;
        }
        for (int i = 0; i < Math.Min(list.Count, 15); i++)
        {
            var a = list[i];
            if (i > 0) _history.Add(Line());
            var color = a.Level >= 2 ? Ui.Danger : a.Level == 1 ? Ui.Warn : Ui.Good;
            var g = new Grid { ColumnDefinitions = { new(new GridLength(22)), new(GridLength.Star) }, Padding = new Thickness(0, 6) };
            g.Add(new Ellipse { WidthRequest = 10, HeightRequest = 10, Fill = color, VerticalOptions = LayoutOptions.Start, Margin = new Thickness(0, 7, 0, 0) }, 0, 0);
            g.Add(new VerticalStackLayout
            {
                Children =
                {
                    Ui.Bold(a.Title, 17),
                    Ui.Sub(When(a.At) + (string.IsNullOrEmpty(a.Detail) ? "" : " · " + a.Detail), 14),
                }
            }, 1, 0);
            _history.Add(g);
        }
    }

    static string When(DateTime at)
    {
        var day = at.Date == DateTime.Today ? "hoje" : at.Date == DateTime.Today.AddDays(-1) ? "ontem"
            : at.ToString("ddd", new System.Globalization.CultureInfo("pt-BR")).TrimEnd('.');
        return $"{day} {at:HH:mm}";
    }
}
