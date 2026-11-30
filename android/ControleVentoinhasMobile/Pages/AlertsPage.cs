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
        _off = NewSwitch(ConnectionStore.AlertOffline), _ses = NewSwitch(ConnectionStore.AlertSessionEnd), _fixed = NewSwitch(ConnectionStore.PersistentTemps);
    readonly VerticalStackLayout _history = new();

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
            }
        }, 14, Ui.Danger));
        Body.Add(Ui.Sub("Cada tipo vibra de um jeito: temperatura = 3 longas, ventoinha parada = 4 curtinhas, PC desconectado = 2 longas e lentas, disco = curta e longa, fim de sessão = 1 toque leve.", 12));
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
                RowOf("Botão na cortina", "Puxe a cortina do Android, toque no lápis e arraste \"Perfil do PC\". Cada toque troca o perfil.", Badge("Novo", Ui.Teal)),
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
        _temp.Clicked += async (_, _) =>
        {
            var options = new[] { 70, 75, 80, 85, 90, 95 }.Select(t => $"{t} °C").ToArray();
            var pick = await DisplayActionSheetAsync("Avisar quando CPU ou GPU passar de", "Cancelar", null, options);
            if (pick == null || !pick.EndsWith("°C")) return;
            ConnectionStore.AlertTemp = float.Parse(pick.Split(' ')[0]);
            _temp.Text = pick.ToUpperInvariant() + "  ▾";
        };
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
