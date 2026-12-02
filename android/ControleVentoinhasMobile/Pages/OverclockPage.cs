using ControleVentoinhasMobile.Services;
using ControleVentoinhasMobile.Views;

namespace ControleVentoinhasMobile.Pages;

/// <summary>Overclock da placa de vídeo: valores atuais, leitura ao vivo, perfis estáveis, aplicar, padrão de fábrica e o teste em andamento.</summary>
public sealed class OverclockPage : LivePage
{
    readonly Label _gpu = new() { FontFamily = Ui.FontHudBold, FontSize = 19, TextColor = Ui.Text };
    readonly Label _state = Ui.Sub("", 14);
    readonly Label _core = new(), _mem = new(), _power = new();
    readonly Grid _live = new() { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Star) }, ColumnSpacing = 10 };
    Label[]? _liveValues;
    readonly View _testCard;
    readonly Label _testText = new() { FontFamily = Ui.FontBody, FontSize = 15, TextColor = Ui.Text };
    readonly ProgressBar _testBar = Ui.Meter(Ui.Orange);
    readonly VerticalStackLayout _profiles = new() { Spacing = 10 };
    readonly VerticalStackLayout _main = new();
    readonly Label _unavailable = Ui.Sub("", 15);
    string _profilesKey = "";

    public OverclockPage() : base("Overclock", "Mais")
    {
        var values = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Star), new(GridLength.Star) }, ColumnSpacing = 8, Margin = new Thickness(0, 12, 0, 0) };
        values.Add(new VerticalStackLayout { Children = { Ui.Caption("Núcleo", Ui.Orange), _core } }, 0, 0);
        values.Add(new VerticalStackLayout { Children = { Ui.Caption("Memória", Ui.Blue), _mem } }, 1, 0);
        values.Add(new VerticalStackLayout { Children = { Ui.Caption("Energia", Ui.Yellow), _power } }, 2, 0);
        _main.Add(Ui.Card(new VerticalStackLayout { Children = { _gpu, _state, values } }, 14, Ui.Orange));

        _main.Add(Ui.Section("Agora", Ui.Orange));
        _main.Add(_live);

        var stop = Ui.Outline("■  Parar o teste");
        stop.TextColor = Ui.Danger;
        stop.Margin = new Thickness(0, 10, 0, 0);
        stop.Clicked += async (_, _) =>
        {
            if (!await DisplayAlertAsync("Parar o teste?", "A placa volta para o último ajuste estável.", "Parar", "Continuar")) return;
            var r = await Call(a => a.PostAsync<GpuOcDto>("/api/gpuoc/stop"));
            if (r != null) Show(r);
        };
        _testCard = new ContentView
        {
            Margin = new Thickness(0, 12, 0, 0), IsVisible = false,
            Content = Ui.Card(new VerticalStackLayout { Children = { Ui.Caption("Teste de estabilidade em andamento", Ui.Orange), _testText, _testBar, stop } }, 14, Ui.Orange)
        };
        _main.Add(_testCard);

        _main.Add(Ui.Section("Perfis testados", Ui.Orange));
        _main.Add(_profiles);

        var reset = Ui.Outline("Voltar ao padrão de fábrica");
        reset.Margin = new Thickness(0, 14, 0, 0);
        reset.Clicked += async (_, _) =>
        {
            if (!await DisplayAlertAsync("Padrão de fábrica?", "Tira todo o overclock da placa de vídeo.", "Voltar ao padrão", "Cancelar")) return;
            var r = await Call(a => a.PostAsync<GpuOcDto>("/api/gpuoc/reset"));
            if (r != null) Show(r);
        };
        _main.Add(reset);
        _main.Add(new Label
        {
            Text = "Começar um teste novo continua só no PC, porque alguém precisa olhar o jogo enquanto a IA sobe os clocks. Daqui dá para aplicar o que já foi testado, acompanhar e parar o teste.",
            FontFamily = Ui.FontBody, FontSize = 12, TextColor = Ui.SubText, Margin = new Thickness(0, 10, 0, 0)
        });
        Body.Add(_unavailable);
        Body.Add(_main);
    }

    protected override int PollSeconds => 2;

    protected override async Task PollAsync()
    {
        var r = await Call(a => a.GetAsync<GpuOcDto>("/api/gpuoc"), quiet: true);
        if (r != null) Show(r);
    }

    static string Signed(float v, string unit) => (v > 0 ? "+" : "") + $"{v:0} {unit}";

    void Show(GpuOcDto o)
    {
        _unavailable.IsVisible = !o.Available;
        _main.IsVisible = o.Available;
        if (!o.Available) { _unavailable.Text = o.Why ?? "Overclock indisponível nesta placa de vídeo."; return; }

        _gpu.Text = o.Gpu ?? "Placa de vídeo";
        var active = o.Profiles.FirstOrDefault(p => p.Key == o.ActiveKey);
        _state.Text = o.Current.Stock ? "Padrão de fábrica" : active != null ? $"Perfil aplicado: {active.Name}" : $"Ajuste: {o.Phase}";
        Ui.SetBig(_core, o.Current.CoreMhz.ToString("+0;-0;0"), " MHz", Ui.Orange, 24);
        Ui.SetBig(_mem, o.Current.MemMhz.ToString("+0;-0;0"), " MHz", Ui.Blue, 24);
        Ui.SetBig(_power, $"{o.Current.PowerPercent:0}", "%", Ui.Yellow, 24);

        if (o.Live is { } l)
        {
            var cells = new (string, string, Color)[]
            {
                ("Temperatura", l.TempC is { } t ? $"{t:0} °C" : "--", Ui.Heat(l.TempC)),
                ("Uso", l.UtilPct is { } u ? $"{u:0}%" : "--", Ui.LoadColor(l.UtilPct)),
                ("Clock núcleo", l.CoreMhz is { } c ? $"{c:0} MHz" : "--", Ui.Orange),
                ("Clock memória", l.MemMhz is { } m ? $"{m:0} MHz" : "--", Ui.Blue),
                ("Consumo", l.PowerW is { } p ? $"{p:0} W" : "--", Ui.Yellow),
            };
            // Os cartões são feitos uma vez; a cada leitura só os números mudam (antes eram refeitos a cada 2 s)
            if (_liveValues == null)
            {
                _live.Clear();
                _live.RowDefinitions.Clear();
                _liveValues = new Label[cells.Length];
                for (int i = 0; i < cells.Length; i++)
                {
                    if (i % 2 == 0) _live.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
                    _liveValues[i] = new Label { FontFamily = Ui.FontMonoBold, FontSize = 20 };
                    var cell = Ui.Card(new VerticalStackLayout { Children = { Ui.Caption(cells[i].Item1), _liveValues[i] } }, 10);
                    cell.Margin = new Thickness(0, 0, 0, 8);
                    _live.Add(cell, i % 2, i / 2);
                }
            }
            for (int i = 0; i < cells.Length; i++)
            {
                _liveValues[i].Text = cells[i].Item2;
                _liveValues[i].TextColor = cells[i].Item3;
            }
        }
        else if (_liveValues != null || _live.Count == 0)
        {
            _liveValues = null;
            _live.Clear();
            _live.RowDefinitions.Clear();
            _live.Add(Ui.Sub("O PC não mandou a leitura ao vivo.", 14));
        }

        _testCard.IsVisible = o.TestRunning;
        if (o.TestRunning)
        {
            _testText.Text = (o.TestText ?? "Testando…") + (o.TestStep is { } st && o.TestSteps is { } ts ? $"\nEtapa {st} de {ts}" : "");
            _testBar.SetSmooth(o.TestStep is { } a && o.TestSteps is { } b && b > 0 ? Math.Clamp(a / (double)b, 0, 1) : 0);
        }

        string key = string.Join("|", o.Profiles.Select(p => p.Key + p.Status + p.Suspect + p.Stable?.CoreMhz + p.Stable?.MemMhz + p.Stable?.PowerPercent)) + o.ActiveKey + o.TestRunning;
        if (key == _profilesKey) return;
        _profilesKey = key;
        _profiles.Clear();
        foreach (var p in o.Profiles) _profiles.Add(ProfileCard(p, p.Key == o.ActiveKey && !o.Current.Stock, o.TestRunning));
        if (o.Profiles.Count == 0) _profiles.Add(Ui.Card(Ui.Sub("Nenhum perfil testado ainda. Faça o primeiro teste na aba Overclock do PC.")));
    }

    View ProfileCard(OcProfileDto p, bool active, bool testRunning)
    {
        var color = p.Suspect ? Ui.Warn : p.Stable != null ? Ui.Good : Ui.SubText;
        var info = new VerticalStackLayout
        {
            Spacing = 2,
            Children =
            {
                new Label { Text = p.Name, FontFamily = Ui.FontHudBold, FontSize = 18, TextColor = Ui.Text },
                new Label { Text = p.Status + (p.Suspect ? " · pode estar instável" : "") + (p.Updated is { } u ? $" · {u:dd/MM}" : ""), FontFamily = Ui.FontBody, FontSize = 13, TextColor = color },
                new Label
                {
                    Text = p.Stable is { } s ? $"núcleo {Signed(s.CoreMhz, "MHz")} · memória {Signed(s.MemMhz, "MHz")} · {s.PowerPercent:0}%" : "sem ajuste estável",
                    FontFamily = Ui.FontMono, FontSize = 12, TextColor = Ui.SubText
                },
            }
        };
        var g = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto) }, ColumnSpacing = 10 };
        g.Add(info, 0, 0);
        var apply = new Button
        {
            Text = active ? "ATIVO" : "APLICAR", FontFamily = Ui.FontHudBold, CharacterSpacing = 1.5, CornerRadius = 4, Padding = new Thickness(14, 0), HeightRequest = 44,
            BackgroundColor = active ? Ui.Surface2 : Ui.Orange, TextColor = active ? Ui.Orange : Ui.OnAccent, BorderColor = Ui.Orange, BorderWidth = active ? 1 : 0,
            IsEnabled = !active && p.Stable != null && !testRunning, VerticalOptions = LayoutOptions.Center,
        };
        apply.Clicked += async (_, _) =>
        {
            if (!await SecureConfirm.AskAsync($"Aplicar o overclock {p.Name}?", "Confirme com a digital")) return;
            var r = await Call(a => a.PostAsync<GpuOcDto>("/api/gpuoc/apply", new { key = p.Key }));
            if (r != null) { _profilesKey = ""; Show(r); }
        };
        g.Add(apply, 1, 0);
        return Ui.Card(g, 14, active ? Ui.Orange : null);
    }
}
