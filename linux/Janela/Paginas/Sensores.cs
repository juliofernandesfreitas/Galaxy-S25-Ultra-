using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using ControleVentoinhasMobile.Services;

namespace CentralDoPC.Janela;

/// <summary>
/// Aba Sensores: nome de cada sensor, se aparece no gráfico (chave amarela), aviso acima de uma temperatura
/// (chave verde), "tudo em 100%" e esconder. Em cima, a saúde dos SSDs.
/// </summary>
public sealed class PaginaSensores : Pagina
{
    public override string Nome => "Sensores";

    readonly StackPanel _discos = new() { Spacing = 12 };
    readonly StackPanel _grupos = new() { Spacing = 14 };
    readonly TextBlock _resumo = Hud.T("", 11.5, Hud.SubText, font: Hud.Mono);
    readonly Dictionary<string, LinhaSensor> _linhas = new();
    readonly DispatcherTimer _timer;
    int _tick;
    bool _lendo;
    string _forma = "";

    public PaginaSensores()
    {
        var intro = Hud.Sub("Dê nomes aos sensores, escolha quais aparecem no gráfico e crie avisos (por exemplo, VRM acima de 90 °C). " +
                            "Os sensores \"Auxiliar\" (AUXTIN) dependem de como a placa foi montada: se um deles fica parado num valor que não muda, " +
                            "não tem nada ligado nele e pode ser escondido no olho.", 12.5);
        var introHead = new DockPanel();
        DockPanel.SetDock(_resumo, Dock.Right);
        introHead.Children.Add(_resumo);
        introHead.Children.Add(Hud.CardTitle("Sensores de temperatura", null, Hud.Orange));
        var card = new Cartao(Hud.Col(8, introHead, intro), Hud.Orange);
        Content = Rolagem(Hud.Col(14, card, _discos, _grupos));
        _timer = new DispatcherTimer(TimeSpan.FromSeconds(2), DispatcherPriority.Background, (_, _) => _ = Ler());
    }

    public override void Mostrada()
    {
        _tick = 0;
        _ = Ler();
        _timer.Start();
    }

    public override void Escondida() => _timer.Stop();

    async Task Ler()
    {
        if (_lendo || Api == null) return;
        _lendo = true;
        try
        {
            // Com a aba aberta, o serviço lê todos os sensores (não só os usados nas curvas)
            if (_tick++ % 10 == 0) _ = Acao.Rodar(api => api.PostAsync("/api/local/sensors/watch"), "Sensores");
            var r = await Acao.Pegar(api => api.GetAsync<SensorsDto>("/api/sensors"), silencioso: true);
            if (r != null) Montar(r.Sensors);
        }
        finally { _lendo = false; }
    }

    public override void Leitura(StatusDto s) => Discos(s.Disks);

    void Montar(List<SensorDto> list)
    {
        string forma = string.Join("|", list.Select(s => s.Id + s.Group));
        if (forma != _forma)
        {
            _forma = forma;
            _grupos.Children.Clear();
            _linhas.Clear();
            foreach (var g in list.GroupBy(s => s.Group))
            {
                var color = g.Key switch { "Processador" => Hud.Cpu, "Placa de vídeo" => Hud.Gpu, "Placa-mãe" => Hud.Board, _ => Hud.Drive };
                var rows = Hud.Col(2, Cabecalho());
                foreach (var s in g)
                {
                    var l = new LinhaSensor(s);
                    _linhas[s.Id] = l;
                    rows.Children.Add(l);
                }
                _grupos.Children.Add(new Cartao(Hud.Col(10, Hud.CardTitle(g.Key, $"{g.Count()} sensor(es)", color), rows), color));
            }
        }
        foreach (var s in list) if (_linhas.TryGetValue(s.Id, out var l)) l.Atualizar(s);
        int hot = list.Count(s => s.AlertActive);
        _resumo.Text = $"{list.Count(s => !s.Hidden)} visíveis · {list.Count(s => s.InChart)} no gráfico · " + (hot == 0 ? "nada acima do limite" : hot == 1 ? "1 acima do limite agora" : $"{hot} acima do limite agora");
        _resumo.Foreground = Hud.B(hot > 0 ? Hud.Danger : Hud.SubText);
    }

    static Control Cabecalho()
    {
        var g = LinhaSensor.Grade();
        string[] names = { "SENSOR", "AGORA", "NOME QUE VOCÊ QUER VER", "NO GRÁFICO", "AVISAR ACIMA DE", "TUDO EM 100%", "MOSTRAR" };
        for (int i = 0; i < names.Length; i++)
        {
            var t = Hud.T(names[i], 9.5, Hud.SubText, FontWeight.SemiBold, Hud.Mono);
            Grid.SetColumn(t, i);
            g.Children.Add(t);
        }
        g.Margin = new Thickness(0, 0, 0, 4);
        return g;
    }

    // ----- Saúde dos SSDs -----
    string _discosForma = "";
    void Discos(List<DiskDto> disks)
    {
        string forma = string.Join("|", disks.Select(d => $"{d.Id}{d.Name}{d.Health}{d.LifePercent:0}{d.WrittenTb:0.0}{d.Temp:0}{d.Alert}"));
        if (forma == _discosForma) return;
        _discosForma = forma;
        _discos.Children.Clear();
        foreach (var d in disks)
        {
            var c = d.Alert ? Hud.Danger : d.LifePercent is < 30 ? Hud.Warn : Hud.Good;
            var bar = new BarraPct { Color = c, Height = 8 };
            bar.Set(d.LifePercent);
            var head = new DockPanel();
            var pill = Hud.Chip("SAÚDE " + (string.IsNullOrEmpty(d.Health) ? "—" : d.Health).ToUpperInvariant(), c, size: 10);
            DockPanel.SetDock(pill, Dock.Right);
            head.Children.Add(pill);
            head.Children.Add(Hud.Row(10, new Icone(Icone.Tipo.Disco, Hud.Drive) { Width = 20, Height = 20 }, Hud.Head(d.Name, 15)));
            var nums = Hud.Row(28,
                Hud.Col(0, Hud.T("VIDA ÚTIL", 9.5, Hud.SubText, FontWeight.SemiBold, Hud.Mono), Hud.Num(d.LifePercent is float lp ? $"{lp:0}%" : "—", 22, c)),
                Hud.Col(0, Hud.T("ESCRITO", 9.5, Hud.SubText, FontWeight.SemiBold, Hud.Mono), Hud.Num(d.WrittenTb is float tb ? $"{tb:0.0} TB" : "—", 22)),
                Hud.Col(0, Hud.T("TEMPERATURA", 9.5, Hud.SubText, FontWeight.SemiBold, Hud.Mono), Hud.Num(d.Temp is float t ? $"{t:0} °C" : "—", 22, Hud.Heat(d.Temp))));
            var body = Hud.Col(10, head, nums, bar);
            if (!string.IsNullOrEmpty(d.Reason)) body.Children.Add(Hud.T(d.Reason!, 12, d.Alert ? Hud.Danger : Hud.SubText, wrap: true));
            _discos.Children.Add(new Cartao(body, Hud.Drive, c));
        }
    }
}

/// <summary>Uma linha da tabela de sensores.</summary>
public sealed class LinhaSensor : Border
{
    SensorDto _s;
    readonly TextBlock _padrao = Hud.T("", 12.5, Hud.Text);
    readonly TextBlock _valor = Hud.T("—", 15, Hud.Text, FontWeight.Bold, Hud.Mono);
    readonly TextBox _nome = new() { MaxLength = 40, Margin = new Thickness(0, 0, 14, 0) };
    readonly ToggleSwitch _grafico = Hud.Toggle(false, Hud.BrasilAmarelo);
    readonly ToggleSwitch _aviso = Hud.Toggle(false, Hud.BrasilVerde);
    readonly NumericUpDown _limite = new() { Minimum = 40, Maximum = 120, Increment = 1, FormatString = "0", Width = 124 };
    readonly CheckBox _cheio = new();
    readonly Button _olho = Hud.IconBtn(Icone.Tipo.Olho, "Olho aberto: o sensor aparece. Fechado: sai das listas, do gráfico e das análises (use para entradas sem nada ligado)");
    bool _loading;

    public static Grid Grade() => new() { ColumnDefinitions = new ColumnDefinitions("2*,90,2*,100,220,110,80") };

    public LinhaSensor(SensorDto s)
    {
        _s = s;
        var g = Grade();
        void Add(Control c, int col) { Grid.SetColumn(c, col); c.VerticalAlignment = VerticalAlignment.Center; g.Children.Add(c); }
        Add(_padrao, 0);
        Add(_valor, 1);
        _nome.Watermark = "nome padrão";
        Add(_nome, 2);
        Add(_grafico, 3);
        _limite.Margin = new Thickness(6, 0, 0, 0);
        Add(Hud.Row(0, _aviso, _limite), 4);
        Add(_cheio, 5);
        Add(_olho, 6);
        Child = g;
        Padding = new Thickness(8, 5);
        CornerRadius = new CornerRadius(7);
        ToolTip.SetTip(_grafico, "Mostrar este sensor no gráfico de temperaturas");
        ToolTip.SetTip(_aviso, "Avisar quando este sensor passar do limite");
        ToolTip.SetTip(_cheio, "Além de avisar, coloca todas as ventoinhas em 100% enquanto este sensor estiver acima do limite");

        _nome.LostFocus += (_, _) => SalvarNome();
        _nome.KeyDown += (_, e) => { if (e.Key == Key.Enter) { SalvarNome(); TopLevel.GetTopLevel(this)?.FocusManager?.ClearFocus(); } };
        _grafico.IsCheckedChanged += (_, _) => { if (!_loading) Enviar(new JsonObject { ["inChart"] = _grafico.IsChecked == true }); };
        _aviso.IsCheckedChanged += (_, _) =>
        {
            if (_loading) return;
            _limite.IsEnabled = _cheio.IsEnabled = _aviso.IsChecked == true;
            Enviar(new JsonObject { ["alertTemp"] = _aviso.IsChecked == true ? (double)(_limite.Value ?? Padrao(_s)) : null });
        };
        _limite.ValueChanged += (_, _) => { if (!_loading && _aviso.IsChecked == true) Enviar(new JsonObject { ["alertTemp"] = (double)(_limite.Value ?? 80) }); };
        _cheio.IsCheckedChanged += (_, _) => { if (!_loading) Enviar(new JsonObject { ["alertFull"] = _cheio.IsChecked == true }); };
        _olho.Click += (_, _) => Enviar(new JsonObject { ["hidden"] = !_s.Hidden });
        Atualizar(s, force: true);
    }

    static int Padrao(SensorDto s) => (s.DefaultLabel ?? s.Label).Contains("VRM") ? 95 : (s.DefaultLabel ?? s.Label).Contains("Chipset") ? 85 : 80;

    void SalvarNome()
    {
        string n = (_nome.Text ?? "").Trim();
        string atual = _s.Label == (_s.DefaultLabel ?? _s.Label) ? "" : _s.Label;
        if (n == atual) return;
        Enviar(new JsonObject { ["name"] = n });
    }

    void Enviar(JsonObject body)
    {
        var id = _s.Id;
        _ = Acao.Rodar(async api =>
        {
            var r = await api.PostAsync<SensorsDto>("/api/sensors/" + ApiClient.Id(id), body);
            var me = r.Sensors.FirstOrDefault(x => x.Id == id);
            if (me != null) Atualizar(me, force: true);
        }, "Não salvei o sensor");
    }

    public void Atualizar(SensorDto s, bool force = false)
    {
        bool changedPrefs = force || s.InChart != _s.InChart || s.AlertTemp != _s.AlertTemp || s.AlertFull != _s.AlertFull || s.Hidden != _s.Hidden || s.Label != _s.Label;
        _s = s;
        _valor.Text = s.Value is float v ? $"{v:0.0}°" : "—";
        _valor.Foreground = Hud.B(s.AlertActive ? Hud.Danger : s.Value is float t ? Hud.Heat(t) : Hud.SubText);
        Background = Hud.B(s.AlertActive ? Hud.Alpha(Hud.Danger, .12) : Colors.Transparent);
        if (!changedPrefs) return;
        _loading = true;
        try
        {
            string def = s.DefaultLabel ?? s.Label;
            _padrao.Text = Curto(def);
            ToolTip.SetTip(_padrao, def);
            if (!_nome.IsFocused) _nome.Text = s.Label == def ? "" : Curto(s.Label);
            _grafico.IsChecked = s.InChart;
            _aviso.IsChecked = s.AlertTemp != null;
            _limite.Value = (decimal)(s.AlertTemp ?? Padrao(s));
            _limite.IsEnabled = _cheio.IsEnabled = s.AlertTemp != null;
            _cheio.IsChecked = s.AlertFull;
            ((Icone)_olho.Content!).Kind = s.Hidden ? Icone.Tipo.OlhoFechado : Icone.Tipo.Olho;
            ((Icone)_olho.Content!).Color = s.Hidden ? Hud.SubText : Hud.Accent;
            Opacity = s.Hidden ? .55 : 1;
        }
        finally { _loading = false; }
    }

    static string Curto(string label)
    {
        foreach (var p in new[] { "Placa-mãe: ", "CPU: ", "GPU: " }) if (label.StartsWith(p)) label = label[p.Length..];
        int i = label.IndexOf(": ");
        if (label.StartsWith("Disco") && i > 0) label = label[(i + 2)..];
        return label;
    }
}
