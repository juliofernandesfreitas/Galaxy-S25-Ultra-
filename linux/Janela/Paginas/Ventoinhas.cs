using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using ControleVentoinhasMobile.Services;

namespace CentralDoPC.Janela;

/// <summary>
/// Aba Ventoinhas: telemetria (CPU, GPU e placa), o fluxo de ar do gabinete, os perfis e um cartão por ventoinha
/// (automático da BIOS, manual ou curva), igual ao programa do Windows.
/// </summary>
public sealed class PaginaVentoinhas : Pagina
{
    public override string Nome => "Ventoinhas";

    readonly Medidor _cpu = new() { Label = "CPU", Color = Hud.Cpu, Max = 100 };
    readonly Medidor _gpu = new() { Label = "GPU", Color = Hud.Gpu, Max = 100 };
    readonly Medidor _placa = new() { Label = "Placa", Color = Hud.Board, Max = 100 };
    readonly TextBlock _teleSub = Hud.T("", 10.5, Hud.SubText, font: Hud.Mono);
    // Etiqueta da Telemetria: o clima lá fora quando o serviço tem (senão "LINUX · HWMON")
    readonly Decorator _badge = new();
    string _badgeTexto = "LINUX · HWMON";
    readonly CenaGabinete _cena = new(false);
    readonly Segmentado _vista = new("Fluxo", "Térmico", "Pressão", "CFM");
    readonly WrapPanel _perfis = new() { Orientation = Orientation.Horizontal };
    readonly CheckBox _ocultas = new() { Content = "Mostrar ventoinhas ocultas", VerticalAlignment = VerticalAlignment.Center };
    readonly StackPanel _fans = new() { Spacing = 12 };
    readonly TextBlock _semFans = Hud.Sub("Procurando as ventoinhas…", 13);
    readonly Dictionary<string, CartaoVentoinha> _cards = new();
    readonly Grid _grid = new() { MaxWidth = MaxConteudo };
    readonly StackPanel _left, _right;
    readonly Cartao _tele, _flow;
    // Embaixo: gráfico dos últimos 60 s + carga vs dissipação (como no Windows)
    readonly Grid _baixo = new();
    readonly GraficoLinhas _mini = new() { Unit = "°C", MinHeight = 120 };
    readonly WrapPanel _miniLegenda = new() { Margin = new Thickness(0, 6, 0, 2) };
    readonly BarrasCarga _carga = new();
    readonly TextBlock _dica = Hud.Sub("Dica: use Identificar para descobrir qual ventoinha é qual, e renomeie pelo lápis ao lado do nome.", 12);
    readonly Dictionary<string, Color> _cores = new();
    Dictionary<string, float> _bios = new();   // % que a BIOS está dando para cada ventoinha no automático
    readonly DispatcherTimer _poll;
    List<string> _perfisAtuais = new();
    string _perfilAtivo = "";
    bool _syncOcultas, _carregando, _lendoHist;

    public PaginaVentoinhas()
    {
        // ----- Telemetria -----
        Control Gauge(Medidor m)
        {
            m.Height = 196;
            return new Border
            {
                Child = m, Margin = new Thickness(4), Padding = new Thickness(6, 8, 6, 6), CornerRadius = new CornerRadius(12),
                Background = Hud.B(Hud.Alpha(Hud.Surface2, .85)), BorderBrush = Hud.B(Hud.HudBorder), BorderThickness = new Thickness(1),
            };
        }
        var gauges = new UniformGrid { Columns = 3, Children = { Gauge(_cpu), Gauge(_gpu), Gauge(_placa) } };
        var teleHead = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        _badge.Child = Hud.Chip("LINUX · HWMON", Hud.Accent, size: 9.5);
        _badge.VerticalAlignment = VerticalAlignment.Top;
        DockPanel.SetDock(_badge, Dock.Right);
        teleHead.Children.Add(_badge);
        teleHead.Children.Add(Hud.Col(2, Hud.CardTitle("Telemetria orbital"), _teleSub));
        _tele = new Cartao(Hud.Col(0, teleHead, gauges), Hud.Accent);

        // ----- Fluxo de ar -----
        var flowHead = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        _vista.Colors = new[] { Hud.Teal, Hud.Orange, Hud.Sky, Hud.Lime };
        DockPanel.SetDock(_vista, Dock.Right);
        flowHead.Children.Add(_vista);
        flowHead.Children.Add(Hud.CardTitle("Fluxo térmico do gabinete", "Caminho do ar · leituras reais dos sensores", Hud.Teal));
        _vista.Changed += i =>
        {
            _cena.View = i;
            _ = Acao.Rodar(api => api.PostAsync<JsonElement>("/api/local/case", new { view = i }), "Não salvei a vista");
        };
        _cena.MinHeight = 160;
        _flow = new Cartao(Hud.Col(0, flowHead, _cena), Hud.Teal);
        _left = Hud.Col(Vao, _tele, _flow);

        // ----- Perfis + ventoinhas -----
        var perfisBar = new DockPanel();
        DockPanel.SetDock(_ocultas, Dock.Right);
        perfisBar.Children.Add(_ocultas);
        perfisBar.Children.Add(_perfis);
        var perfisCard = new Cartao(perfisBar) { Padding = new Thickness(14, 8, 12, 8), Corners = false };
        _ocultas.IsCheckedChanged += (_, _) =>
        {
            if (_syncOcultas) return;
            bool on = _ocultas.IsChecked == true;
            _ = Task.Run(async () =>
            {
                if (await Acao.Rodar(api => api.PostAsync<JsonElement>("/api/settings", new { showHidden = on }), "Não mudei a opção"))
                    Dispatcher.UIThread.Post(() => _ = Carregar());
            });
        };
        _right = Hud.Col(12, perfisCard, _semFans, _fans);
        _left.VerticalAlignment = _right.VerticalAlignment = VerticalAlignment.Top;

        // ----- Embaixo: gráfico de 60 s + carga vs dissipação -----
        var miniBox = new DockPanel();
        var miniHead = Hud.CardTitle("Telemetria térmica multi-canal (60 s)", "Os sensores marcados em Sensores › No gráfico", Hud.Orange);
        DockPanel.SetDock(miniHead, Dock.Top);
        DockPanel.SetDock(_miniLegenda, Dock.Top);
        miniBox.Children.Add(miniHead);
        miniBox.Children.Add(_miniLegenda);
        miniBox.Children.Add(_mini);
        var miniCard = new Cartao(miniBox) { Padding = new Thickness(14, 12), Margin = new Thickness(0, 0, Vao / 2, 0) };
        var cargaHead = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        var aoVivo = Hud.Chip("TEMPO REAL", Hud.Good, size: 9.5);
        aoVivo.VerticalAlignment = VerticalAlignment.Top;
        DockPanel.SetDock(aoVivo, Dock.Right);
        cargaHead.Children.Add(aoVivo);
        cargaHead.Children.Add(Hud.CardTitle("Carga vs dissipação", "Rotação das ventoinhas e calor de CPU e GPU agora", Hud.Orange));
        var cargaCard = new Cartao(Hud.Col(0, cargaHead, _carga)) { Padding = new Thickness(16, 12), Margin = new Thickness(Vao / 2, 0, 0, 0) };
        Grid.SetColumn(cargaCard, 1);
        _baixo.Children.Add(miniCard);
        _baixo.Children.Add(cargaCard);
        _dica.Margin = new Thickness(2, 10, 0, 0);

        _grid.Children.Add(_left);
        _grid.Children.Add(_right);
        _grid.Children.Add(_dica);
        Arrumar(1400);
        _grid.SizeChanged += (_, e) => Arrumar(e.NewSize.Width);
        // O gabinete acompanha a altura da janela e a coluna das ventoinhas
        SizeChanged += (_, _) => AjustarCena();
        _right.SizeChanged += (_, _) => AjustarCena();
        _tele.SizeChanged += (_, _) => AjustarCena();
        Content = Rolagem(_grid);

        _poll = new DispatcherTimer(TimeSpan.FromSeconds(2), DispatcherPriority.Background, (_, _) => { _ = Carregar(); _ = Historico(); });
    }

    enum Modo { Uma, Duas, Larga }
    Modo? _modo;
    double _leftW = 600, _chrome = 90;
    /// <summary>Largura máxima do conteúdo (em monitor ultralargo ficam margens dos lados), igual ao Windows.</summary>
    const double MaxConteudo = 1800;
    /// <summary>A partir desta largura o gráfico e as cargas sobem para baixo das ventoinhas (tudo cabe sem rolar).</summary>
    const double LargaDesde = 1500, DuasDesde = 1180, Vao = 14;

    /// <summary>
    /// Igual ao Windows. Tela larga: telemetria e gabinete à esquerda (limitados em tamanho e na altura da janela),
    /// perfis, ventoinhas e a faixa gráfico + cargas à direita. Tela média: gabinete à esquerda, ventoinhas à direita e a
    /// faixa embaixo. Estreita: uma coluna só.
    /// </summary>
    void Arrumar(double w)
    {
        var modo = w >= LargaDesde ? Modo.Larga : w >= DuasDesde ? Modo.Duas : Modo.Uma;
        double leftW = modo == Modo.Larga ? Math.Clamp(w * 0.40, 560, 700) : Math.Clamp(w * 0.44, 380, 940);
        if (_modo != modo)
        {
            _modo = modo;
            if (_baixo.Parent is Panel antes) antes.Children.Remove(_baixo);
            if (modo == Modo.Larga) _right.Children.Add(_baixo); else _grid.Children.Add(_baixo);
            _baixo.ColumnDefinitions = new ColumnDefinitions(modo == Modo.Larga ? "52*,48*" : "58*,42*");
            _baixo.Margin = new Thickness(0, modo == Modo.Larga ? 2 : Vao, 0, 0);
            // Medidores menores na tela larga (como no Windows): sobra altura para o gabinete
            foreach (var m in new[] { _cpu, _gpu, _placa }) m.Height = modo == Modo.Larga ? 150 : 196;
            if (modo == Modo.Uma)
            {
                _grid.ColumnDefinitions = new ColumnDefinitions("*");
                _grid.RowDefinitions = new RowDefinitions("Auto,Auto,Auto,Auto");
                Pos(_right, 0, 0); Pos(_left, 0, 1); Pos(_baixo, 0, 2); Pos(_dica, 0, 3);
                _left.Margin = new Thickness(0, Vao, 0, 0);
                _right.Margin = new Thickness(0);
            }
            else
            {
                // Montadas uma a uma: "625,6,*" (vírgula decimal do português) viraria três colunas
                _grid.ColumnDefinitions = new ColumnDefinitions { new ColumnDefinition(leftW, GridUnitType.Pixel), new ColumnDefinition(1, GridUnitType.Star) };
                _grid.RowDefinitions = new RowDefinitions(modo == Modo.Larga ? "Auto,Auto" : "Auto,Auto,Auto");
                Pos(_left, 0, 0); Pos(_right, 1, 0);
                if (modo == Modo.Duas) { Pos(_baixo, 0, 1, 2); Pos(_dica, 0, 2, 2); }
                else Pos(_dica, 0, 1, 2);
                _left.Margin = new Thickness(0, 0, Vao / 2, 0);
                _right.Margin = new Thickness(Vao / 2, 0, 0, 0);
            }
        }
        if (modo != Modo.Uma && _grid.ColumnDefinitions.Count == 2 && Math.Abs(_grid.ColumnDefinitions[0].Width.Value - leftW) > 0.5)
            _grid.ColumnDefinitions[0].Width = new GridLength(leftW);
        _leftW = leftW;
        Dispatcher.UIThread.Post(AjustarCena, DispatcherPriority.Background);   // depois do layout novo
    }

    static void Pos(Control c, int col, int row, int span = 1) { Grid.SetColumn(c, col); Grid.SetRow(c, row); Grid.SetColumnSpan(c, span); }

    /// <summary>Altura do desenho do gabinete, com as mesmas contas do Windows.</summary>
    void AjustarCena()
    {
        if (_modo is not Modo m || Bounds.Height <= 0) return;
        if (_flow.Bounds.Height > 0 && _cena.Bounds.Height > 0) _chrome = _flow.Bounds.Height - _cena.Bounds.Height;
        double vista = Bounds.Height - 32;                     // a parte visível da aba (sem as margens da rolagem)
        double tele = _tele.Bounds.Height > 0 ? _tele.Bounds.Height : 250;
        double direita = _right.Bounds.Height;
        double flowH;
        if (m == Modo.Larga)
            // Acompanha a coluna da direita, sem passar da altura da janela (nem ficar menor que 300)
            flowH = Math.Clamp(direita - tele - Vao, 300, Math.Max(300, vista - tele - Vao));
        else if (m == Modo.Duas)
        {
            double min = Math.Clamp(_leftW * 0.78, 500, 720), max = Math.Max(min, _leftW * 1.2);
            flowH = Math.Clamp(direita - tele - Vao, min, max);
        }
        else
            // Uma coluna: a largura toda, mas cabendo na janela
            flowH = Math.Min(_left.Bounds.Width * 0.94 + _chrome, Math.Max(360, vista));
        double h = Math.Max(160, Math.Round(flowH - _chrome));
        if (double.IsNaN(_cena.Height) || Math.Abs(_cena.Height - h) > 1) _cena.Height = h;
    }

    public override void Mostrada()
    {
        _ = Carregar();
        _ = Historico();
        _ = Task.Run(async () =>
        {
            var c = await Acao.Json(api => api.GetAsync<JsonElement>("/api/local/case"), silencioso: true);
            if (c is JsonElement j && j.N("view") is double v) Dispatcher.UIThread.Post(() => { _vista.SelectedIndex = (int)v; _cena.View = (int)v; });
        });
        _poll.Start();
    }

    public override void Escondida() => _poll.Stop();

    /// <summary>Todas as ventoinhas (também as escondidas) com os ajustes do perfil ativo.</summary>
    async Task Carregar()
    {
        if (_carregando || Api == null) return;
        _carregando = true;
        try
        {
            var j = await Acao.Json(api => api.GetAsync<JsonElement>("/api/local/fans"), silencioso: true);
            if (j is not JsonElement root) return;
            bool show = root.B("showHidden");
            var bios = new Dictionary<string, float>();
            foreach (var f in root.A("fans"))
                if (f.S("id") is string fid && f.N("controlPercent") is double cp) bios[fid] = (float)cp;
            _bios = bios;
            var calib = root.Strs("calibrating").ToHashSet();
            var list = root.A("fans").Select(f => f.Deserialize<FanDetailDto>(Json.Options)!).Where(f => f != null).ToList();
            _syncOcultas = true; _ocultas.IsChecked = show; _syncOcultas = false;
            _ocultas.IsVisible = list.Any(f => !f.Visible);
            var vis = list.Where(f => f.Visible || show).ToList();
            // Monta os cartões que faltam e tira os que sumiram (na ordem da placa)
            var keep = new List<CartaoVentoinha>();
            int placa = 0;
            foreach (var f in vis)
            {
                int idx = list.IndexOf(f);
                _cores[f.Id] = f.IsGpu ? Hud.Gpu : Hud.FanColor(idx);
                if (!_cards.TryGetValue(f.Id, out var card))
                {
                    card = new CartaoVentoinha(f, _cores[f.Id], f.IsGpu ? GpuCurta() : $"Fan #{placa + 1}");
                    card.Mudou += () => _ = Carregar();
                    _cards[f.Id] = card;
                }
                else card.Atualizar(f);
                card.Calibrando = calib.Contains(f.Id);
                if (!f.IsGpu) placa++;
                keep.Add(card);
            }
            foreach (var id in _cards.Keys.Except(vis.Select(f => f.Id)).ToList()) _cards.Remove(id);
            if (!_fans.Children.SequenceEqual(keep))
            {
                _fans.Children.Clear();
                foreach (var c in keep) _fans.Children.Add(c);
            }
            _semFans.IsVisible = keep.Count == 0;
            if (keep.Count == 0) _semFans.Text = list.Count == 0
                ? "Nenhuma ventoinha controlável encontrada. No Linux, a placa ASUS precisa do módulo nct6775 (veja Configurações › Sobre)."
                : "Todas as ventoinhas estão ocultas. Marque \"Mostrar ventoinhas ocultas\".";
            if (Conexao.Atual.Status is { } s) foreach (var c in keep) c.Leitura(s);
        }
        finally { _carregando = false; }
    }

    static string GpuCurta()
    {
        var n = Conexao.Atual.Status?.Hardware?.Gpu ?? "GPU";
        foreach (var p in new[] { "NVIDIA GeForce ", "NVIDIA ", "AMD Radeon ", "AMD " }) if (n.StartsWith(p)) n = n[p.Length..];
        return n.Trim();
    }

    public override void Leitura(StatusDto s)
    {
        var cpu = s.CpuShown ?? s.Temp("virtual:cpu");
        var gpu = s.Temp("virtual:gpu");
        var board = Placa(s);
        _cpu.Set(cpu?.Value); _cpu.Detail = Detalhe(cpu?.Label, "CPU");
        _gpu.Set(gpu?.Value); _gpu.Detail = gpu?.Value == null ? "sem leitura" : Detalhe(gpu?.Label, "GPU");
        _placa.Set(board?.Value); _placa.Detail = Detalhe(board?.Label, "Placa-mãe");
        foreach (var m in new[] { _cpu, _gpu, _placa }) m.Color = m.Value is double v && v >= 80 ? Hud.Heat((float)v) : m == _cpu ? Hud.Cpu : m == _gpu ? Hud.Gpu : Hud.Board;
        var hw = s.Hardware;
        _teleSub.Text = string.Join(" · ", new[] { Curto(hw?.Cpu), Curto(hw?.Gpu), hw?.Board }.Where(x => !string.IsNullOrWhiteSpace(x)));
        Clima(s.Clima);
        _cena.Update(s);
        Perfis(s);
        foreach (var c in _cards.Values) c.Leitura(s);
        Cargas(s);
    }

    void Clima(ClimaDto? c)
    {
        string texto; Color cor;
        if (c is not { Enabled: true, Temp: float t }) { texto = "LINUX · HWMON"; cor = Hud.Accent; }
        else
        {
            texto = $"LÁ FORA {t:0}°" + (c.Boost > 0 ? $" · CURVAS +{c.Boost:0}%" : "");
            cor = c.Boost > 0 ? Hud.Orange : c.Hot ? Hud.Warn : Hud.Sky;
        }
        if (texto == _badgeTexto) return;
        _badgeTexto = texto;
        _badge.Child = Hud.Chip(texto, cor, size: 9.5);
        ToolTip.SetTip(_badge, c?.Temp is float ? $"{c.City}: {c.Description}. Curvas {(c.Boost > 0 ? $"{c.Boost:0}% mais altas" : "normais")}." : null);
    }

    /// <summary>Carga vs dissipação: rotação e % de cada ventoinha e a temperatura da CPU e da GPU (só leituras reais).</summary>
    void Cargas(StatusDto s)
    {
        var rows = new List<(string label, string value, double frac, Color color)>();
        foreach (var f in s.Fans)
        {
            float? pct = f.Applied ?? (_bios.TryGetValue(f.Id, out var b) ? b : null);
            string modo = f.Applied != null ? "controlada" : "BIOS";
            string val = (f.Rpm is float rpm ? $"{rpm:0} RPM" : "— RPM") + (pct is float p ? $" · {p:0}%" : "");
            var cor = _cores.TryGetValue(f.Id, out var c) ? c : f.IsGpu ? Hud.Gpu : Hud.FanColor(rows.Count);
            rows.Add(($"{f.Name} ({modo})", val, pct is float pp ? pp / 100.0 : 0, cor));
        }
        var tc = s.Temp("virtual:cpu")?.Value;
        var tg = s.Temp("virtual:gpu")?.Value;
        rows.Add(($"Carga térmica CPU ({Curto(s.Hardware?.Cpu) ?? "CPU"})", tc is float c1 ? $"{c1:0}°C" : "—", tc is float c2 ? Math.Clamp((c2 - 20) / 80.0, 0, 1) : 0, Hud.Cpu));
        rows.Add(($"Carga térmica GPU ({Curto(s.Hardware?.Gpu) ?? "GPU"})", tg is float g1 ? $"{g1:0}°C" : "—", tg is float g2 ? Math.Clamp((g2 - 20) / 80.0, 0, 1) : 0, Hud.Orange));
        _carga.Set(rows);
    }

    /// <summary>Gráfico dos últimos 60 s (as mesmas linhas da aba Gráficos › Temperaturas).</summary>
    async Task Historico()
    {
        if (_lendoHist || Api == null) return;
        _lendoHist = true;
        try
        {
            var h = await Acao.Pegar(api => api.GetAsync<HistoryDto>("/api/history?minutes=1&points=120"), silencioso: true);
            if (h == null) return;
            _mini.StepSec = Math.Max(0.25, h.StepMs / 1000.0);
            _mini.Series.Clear();
            int i = 0;
            foreach (var x in h.Series.Where(x => x.Group == "temp"))
                _mini.Series.Add(new Serie { Key = x.Key, Label = x.Label, Unit = x.Unit, Color = PaginaGraficos.Cor("temp", x.Key, i++), Values = x.Values.ToArray() });
            _mini.Refresh();
            var keys = string.Join("|", _mini.Series.Select(x => x.Key + x.Label));
            if (_miniLegenda.Tag as string == keys) return;
            _miniLegenda.Tag = keys;
            _miniLegenda.Children.Clear();
            foreach (var x in _mini.Series)
            {
                var dot = new Border { Width = 8, Height = 8, CornerRadius = new CornerRadius(4), Background = Hud.B(x.Color), VerticalAlignment = VerticalAlignment.Center };
                _miniLegenda.Children.Add(new Border { Child = Hud.Row(5, dot, Hud.T(PaginaGraficos.Curto(x.Label), 11, Hud.SubText)), Margin = new Thickness(0, 0, 12, 2) });
            }
        }
        finally { _lendoHist = false; }
    }

    static TempDto? Placa(StatusDto s) =>
        s.Temps.FirstOrDefault(t => t.Value != null && (t.Label.Contains("Placa-mãe") || t.Label.Contains("Motherboard") || t.Label.Contains("SYSTIN"))) ??
        s.Temps.FirstOrDefault(t => t.Value != null && t.Id.Contains("/lpc/"));

    static string Detalhe(string? label, string fallback)
    {
        if (string.IsNullOrWhiteSpace(label)) return fallback;
        int p = label.LastIndexOf(':');
        var s = p >= 0 ? label[(p + 1)..].Trim() : label;
        if (s.StartsWith("(") && s.EndsWith(")")) s = s[1..^1];
        return s.Length > 26 ? s[..26] : s;
    }

    static string? Curto(string? n)
    {
        if (string.IsNullOrWhiteSpace(n)) return null;
        foreach (var p in new[] { "AMD ", "NVIDIA GeForce ", "NVIDIA ", "Intel(R) Core(TM) ", " 8-Core Processor", " 6-Core Processor", " Processor" }) n = n.Replace(p, "");
        return n.Trim();
    }

    void Perfis(StatusDto s)
    {
        if (s.Profiles.SequenceEqual(_perfisAtuais) && s.ActiveProfile == _perfilAtivo) return;
        _perfisAtuais = s.Profiles.ToList();
        _perfilAtivo = s.ActiveProfile;
        _perfis.Children.Clear();
        _perfis.Children.Add(new TextBlock { Text = "PERFIS:", FontFamily = Hud.Title, FontWeight = FontWeight.Bold, FontSize = 14, Foreground = Hud.B(Hud.Accent), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) });
        foreach (var n in s.Profiles)
        {
            bool on = n == s.ActiveProfile;
            var b = Hud.Btn(n, primary: on);
            b.Padding = new Thickness(11, 5);
            b.Margin = new Thickness(0, 3, 6, 3);
            string name = n;
            b.Click += (_, _) =>
            {
                if (name == Conexao.Atual.Status?.ActiveProfile) return;
                _ = Acao.Rodar(async api => { Conexao.Atual.Publish(await api.SetProfileAsync(name)); }, "Não troquei de perfil")
                    .ContinueWith(_ => Dispatcher.UIThread.Post(() => _ = Carregar()));
            };
            _perfis.Children.Add(b);
        }
    }
}

/// <summary>Cartão de uma ventoinha: cabeçalho com RPM, controle manual, curva e o avançado.</summary>
public sealed class CartaoVentoinha : Cartao
{
    FanDetailDto _d;
    readonly Color _cor;
    readonly string _tagText;
    string _settingsJson = "";
    public string Id => _d.Id;
    public event Action? Mudou;

    // Cabeçalho
    readonly IconeVentoinha _icone = new();
    readonly TextBlock _nome = Hud.Head("", 16);
    readonly TextBlock _sub = Hud.T("", 11.5, Hud.SubText);
    readonly Sparkline _spark = new() { Width = 120, Height = 36 };
    readonly TextBlock _rpm = Hud.T("—", 24, Hud.Text, FontWeight.Bold, Hud.Title);
    readonly Border _status = new() { CornerRadius = new CornerRadius(11), Padding = new Thickness(9, 3), BorderThickness = new Thickness(1), VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock _statusText = Hud.T("", 10.5, Hud.Text, FontWeight.SemiBold, Hud.Mono);
    readonly Border _statusDot = new() { Width = 6, Height = 6, CornerRadius = new CornerRadius(3) };
    readonly BarraPct _barra = new() { Height = 5, Margin = new Thickness(0, 10, 0, 4) };
    readonly Smooth _rpmShown = new() { Tau = .3, Eps = 1 };
    Func<double, bool>? _rpmAnim;

    // Manual
    readonly StackPanel _manual = new() { Spacing = 6 };
    readonly TituloHud _manualTitulo = new("Controle manual // PWM", Hud.ModeManual, "CLIQUE OU ARRASTE");
    readonly CelulasPwm _celulas = new();
    readonly NumericUpDown _manualNum = new() { Minimum = 0, Maximum = 100, Increment = 1, FormatString = "0", Width = 108, VerticalAlignment = VerticalAlignment.Center };

    // Curva
    readonly StackPanel _curva = new() { Spacing = 6 };
    readonly WrapPanel _curvas = new() { Orientation = Orientation.Horizontal };
    readonly ComboBox _fonte = new() { Width = 300, VerticalAlignment = VerticalAlignment.Center };
    readonly Button _preset = Hud.Btn("Predefinição ▾");
    readonly EditorCurva _editor = new();
    int _selCurva;

    // Avançado
    readonly StackPanel _avancado = new() { Spacing = 8, IsVisible = false };
    readonly NumericUpDown _min = Num(0, 100), _max = Num(0, 100), _subida = Num(0.5m, 100), _descida = Num(0.5m, 100), _hist = Num(0, 15), _suav = Num(0, 30), _zeroTemp = Num(25, 70);
    readonly CheckBox _zeroOn = new() { Content = "Parar a ventoinha (0 RPM) quando tudo estiver abaixo de" };
    readonly Button _calBtn = Hud.Btn("Calibrar", Icone.Tipo.Varinha);
    readonly TextBlock _calInfo = Hud.Sub("", 12);

    // Rodapé
    readonly Segmentado _modo = new("Automático (BIOS)", "Manual", "Curva") { Colors = new[] { Hud.ModeAuto, Hud.ModeManual, Hud.ModeCurve } };
    readonly Button _btnAvancado, _btnIdent, _btnOcultar;
    readonly TextBlock _ocultarText;

    readonly DispatcherTimer _save;
    bool _loading, _pending, _calibrando;

    static NumericUpDown Num(decimal min, decimal max) => new() { Minimum = min, Maximum = max, Increment = 1, FormatString = "0.#", Width = 104, VerticalAlignment = VerticalAlignment.Center };

    public CartaoVentoinha(FanDetailDto d, Color cor, string tag)
    {
        _d = d; _cor = cor; _tagText = tag;
        Stripe = cor; Glow = cor;
        _icone.Color = cor;
        _spark.Color = cor;
        _barra.Color = cor;
        _celulas.Color = Hud.ModeManual;
        _editor.Color = cor;

        // ----- Cabeçalho -----
        var edit = new Button
        {
            Content = new Icone(Icone.Tipo.Editar, Hud.SubText) { Width = 12, Height = 12 }, Padding = new Thickness(5), Background = Brushes.Transparent,
            BorderThickness = new Thickness(0), Cursor = new Cursor(StandardCursorType.Hand), VerticalAlignment = VerticalAlignment.Center,
        };
        edit.Classes.Add("fantasma");
        ToolTip.SetTip(edit, "Renomear a ventoinha");
        edit.Click += async (_, _) =>
        {
            var n = await Dialogo.Pergunta(JanelaPrincipal.Atual, "Renomear ventoinha", "Nome que aparece na janela e no celular:", _d.Name);
            if (n == null || n == _d.Name) return;
            await Info(new { name = n });
        };
        var nameRow = Hud.Row(8, _nome, Hud.Chip(tag, cor, size: 9.5), edit);
        var title = Hud.Col(1, nameRow, _sub);
        _status.Child = Hud.Row(6, _statusDot, _statusText);
        var head = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto,Auto") };
        _icone.Margin = new Thickness(0, 0, 12, 0);
        head.Children.Add(_icone);
        Grid.SetColumn(title, 1); head.Children.Add(title);
        _spark.Margin = new Thickness(10, 0, 16, 0);
        Grid.SetColumn(_spark, 2); head.Children.Add(_spark);
        _rpm.Margin = new Thickness(0, 0, 14, 0);
        _rpm.MinWidth = 120; _rpm.TextAlignment = TextAlignment.Right;
        Grid.SetColumn(_rpm, 3); head.Children.Add(_rpm);
        Grid.SetColumn(_status, 4); head.Children.Add(_status);
        head.SizeChanged += (_, e) => _spark.IsVisible = e.NewSize.Width > 640;

        // ----- Manual -----
        var manualRow = new DockPanel();
        var pctBox = Hud.Row(6, _manualNum, Hud.T("%", 12, Hud.SubText));
        pctBox.Margin = new Thickness(12, 0, 0, 0);
        DockPanel.SetDock(pctBox, Dock.Right);
        manualRow.Children.Add(pctBox);
        manualRow.Children.Add(_celulas);
        var quick = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var (txt, val, rel) in new[] { ("25% SILENCIOSO", 25, false), ("50% NORMAL", 50, false), ("75% FORTE", 75, false), ("100% MÁXIMO", 100, false), ("-5%", -5, true), ("-1%", -1, true), ("+1%", 1, true), ("+5%", 5, true) })
        {
            var b = new Button
            {
                Content = Hud.T(txt, 10, Hud.Text, FontWeight.SemiBold, Hud.Mono), Padding = new Thickness(9, 4), CornerRadius = new CornerRadius(6),
                Background = Hud.B(Hud.Surface2), BorderBrush = Hud.B(Hud.HudBorder), BorderThickness = new Thickness(1), Cursor = new Cursor(StandardCursorType.Hand),
                Margin = new Thickness(txt == "-5%" ? 14 : 0, 2, 6, 2),
            };
            b.Classes.Add("hud");
            int v = val; bool relative = rel;
            b.Click += (_, _) => SetManual(Math.Clamp(relative ? (double)_celulas.Value + v : v, MinManual, 100));
            quick.Children.Add(b);
        }
        _manual.Children.Add(_manualTitulo);
        _manual.Children.Add(manualRow);
        _manual.Children.Add(quick);
        _celulas.Changed += v => { _manualNum.Value = (decimal)Math.Round(v); };
        _celulas.Committed += v => SetManual(v);
        _manualNum.ValueChanged += (_, e) =>
        {
            if (_loading || e.NewValue is not decimal nv) return;
            if (Math.Abs((double)nv - _celulas.Value) >= 0.5) SetManual((double)nv);
        };

        // ----- Curva -----
        var follow = Hud.Row(8, Hud.T("Seguir:", 12.5, Hud.SubText), _fonte, _preset);
        _curva.Children.Add(new TituloHud("Curva dinâmica // temperatura", Hud.ModeCurve, "ARRASTE OS PONTOS"));
        _curva.Children.Add(_curvas);
        _curva.Children.Add(follow);
        _curva.Children.Add(_editor);
        _curva.Children.Add(Hud.Sub("Clique duplo cria um ponto · botão direito apaga · a linha laranja é o mínimo", 11));
        _fonte.SelectionChanged += (_, _) =>
        {
            if (_loading || _fonte.SelectedItem is not ComboBoxItem { Tag: string id }) return;
            if (_selCurva == 0) _d.Settings.TempSource = id;
            else if (_selCurva - 1 < _d.Settings.ExtraCurves.Count) _d.Settings.ExtraCurves[_selCurva - 1].TempSource = id;
            Chips();
            Salvar();
        };
        _editor.Changed += () =>
        {
            var pts = _editor.Points.Select(p => new CurvePointDto { Temp = p.T, Percent = p.P }).ToList();
            if (_selCurva == 0) _d.Settings.Curve = pts;
            else if (_selCurva - 1 < _d.Settings.ExtraCurves.Count) _d.Settings.ExtraCurves[_selCurva - 1].Curve = pts;
            Salvar();
        };
        _preset.Click += async (_, _) =>
        {
            var list = await Presets();
            if (list.Count == 0) return;
            var menu = new MenuFlyout();
            foreach (var p in list)
            {
                var mi = new MenuItem { Header = p.Name };
                var curve = p.Curve;
                mi.Click += (_, _) =>
                {
                    var pts = curve.Select(c => new CurvePointDto { Temp = c.Temp, Percent = c.Percent }).ToList();
                    if (_selCurva == 0) _d.Settings.Curve = pts; else _d.Settings.ExtraCurves[_selCurva - 1].Curve = pts;
                    CarregarCurva();
                    Salvar();
                };
                menu.Items.Add(mi);
            }
            menu.ShowAt(_preset);
        };

        // ----- Avançado -----
        Control L(string t) => Hud.T(t, 12.5, Hud.SubText);
        var advA = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var (t, n, tip) in new[]
        {
            ("Mín. %", _min, "Velocidade mínima nos modos Manual e Curva"), ("Máx. %", _max, "Velocidade máxima nos modos Manual e Curva (a segurança ignora este limite)"),
            ("Subida %/s", _subida, "Quanto a velocidade pode subir por segundo no modo Curva"), ("Descida %/s", _descida, "Quanto a velocidade pode descer por segundo no modo Curva"),
            ("Histerese °C", _hist, "A temperatura precisa cair esse tanto antes de a ventoinha desacelerar (evita sobe-e-desce)"),
            ("Suavizar (s)", _suav, "Média da temperatura nos últimos segundos. Evita que picos rápidos do Ryzen acelerem a ventoinha à toa. 0 = desligado"),
        })
        {
            var cell = Hud.Row(6, L(t), n);
            cell.Margin = new Thickness(0, 2, 18, 2);
            ToolTip.SetTip(cell, tip);
            advA.Children.Add(cell);
            n.ValueChanged += (_, _) => { if (!_loading) LerAvancado(); };
        }
        var zero = Hud.Row(6, _zeroOn, _zeroTemp, L("°C"));
        ToolTip.SetTip(_zeroOn, "Boa para ventoinhas do gabinete. Não use na ventoinha do processador. Volta a girar 3 °C acima do limite; a segurança sempre funciona");
        _zeroOn.IsCheckedChanged += (_, _) => { if (!_loading) LerAvancado(); };
        _zeroTemp.ValueChanged += (_, _) => { if (!_loading) LerAvancado(); };
        var cal = Hud.Row(10, _calBtn, _calInfo);
        ToolTip.SetTip(_calBtn, "Testa a ventoinha de 100% a 0% (1 a 2 minutos) para descobrir a rotação máxima e o % mínimo em que ela gira");
        _calBtn.Click += async (_, _) =>
        {
            bool cancel = _calibrando;
            if (await Acao.Rodar(api => api.PostAsync<JsonElement>($"/api/local/fans/{ApiClient.Id(Id)}/calibrate", new { cancel }), "Não deu para calibrar"))
            {
                Calibrando = !cancel;
                if (!cancel) JanelaPrincipal.Atual?.Aviso("Calibrando " + _d.Name, "A ventoinha vai de 100% a 0% (1 a 2 minutos). As outras continuam no controle.");
            }
        };
        _avancado.Children.Add(Hud.Separator());
        _avancado.Children.Add(advA);
        _avancado.Children.Add(zero);
        _avancado.Children.Add(cal);

        // ----- Rodapé -----
        _btnAvancado = Fantasma("Avançado", Icone.Tipo.Engrenagem, out _);
        _btnIdent = Fantasma("Identificar", Icone.Tipo.Lupa, out _);
        _btnOcultar = Fantasma("Ocultar", Icone.Tipo.OlhoFechado, out _ocultarText);
        ToolTip.SetTip(_btnIdent, "Coloca esta ventoinha em 100% por 5 segundos para você descobrir qual é");
        _btnAvancado.Click += (_, _) => _avancado.IsVisible = !_avancado.IsVisible;
        _btnIdent.Click += async (_, _) =>
        {
            if (await Acao.Rodar(api => api.PostAsync<JsonElement>($"/api/local/fans/{ApiClient.Id(Id)}/identify"), "Não deu para identificar"))
                JanelaPrincipal.Atual?.Aviso("Identificando " + _d.Name, "Ela vai para 100% por 5 segundos. Olhe (ou escute) qual acelerou.");
        };
        _btnOcultar.Click += async (_, _) => await Info(new { visible = !_d.Visible });
        var foot = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
        var actions = Hud.Row(2, _btnAvancado, _btnIdent, _btnOcultar);
        DockPanel.SetDock(actions, Dock.Right);
        foot.Children.Add(actions);
        _modo.HorizontalAlignment = HorizontalAlignment.Left;
        foot.Children.Add(_modo);
        _modo.Changed += i =>
        {
            _d.Settings.Mode = FanModes.All[i];
            if (i == 1 && _d.Settings.ManualPercent < MinManual) _d.Settings.ManualPercent = (float)MinManual;
            Modo();
            Salvar(now: true);
        };

        Child = Hud.Col(0, head, _barra, _manual, _curva, _avancado, foot);

        _save = new DispatcherTimer(TimeSpan.FromMilliseconds(450), DispatcherPriority.Background, (_, _) => { _save!.Stop(); _ = Enviar(); });
        Carregar(d, force: true);
    }

    static Button Fantasma(string text, Icone.Tipo icon, out TextBlock label)
    {
        label = Hud.T(text, 12, Hud.SubText, FontWeight.Medium);
        var b = new Button
        {
            Content = Hud.Row(6, new Icone(icon, Hud.SubText) { Width = 13, Height = 13 }, label), Padding = new Thickness(9, 6),
            Background = Brushes.Transparent, BorderThickness = new Thickness(1), BorderBrush = Brushes.Transparent, CornerRadius = new CornerRadius(7),
            Cursor = new Cursor(StandardCursorType.Hand),
        };
        b.Classes.Add("fantasma");
        return b;
    }

    double MinManual => Math.Max(1, _d.HwMinPercent ?? 0);

    // ================= Dados =================

    public void Atualizar(FanDetailDto d) => Carregar(d, force: false);

    void Carregar(FanDetailDto d, bool force)
    {
        bool editing = _pending || _save.IsEnabled || _celulas.Arrastando || _editor.IsPointerOver && Mouse(_editor);
        var json = JsonSerializer.Serialize(d.Settings, Json.Options);
        var old = _d;
        _d = d;
        _nome.Text = d.Name.ToUpperInvariant();
        _sub.Text = (d.IsGpu ? "Placa de vídeo" : "Placa-mãe") + (d.Visible ? "" : " · oculta");
        _ocultarText.Text = d.Visible ? "Ocultar" : "Mostrar";
        ((Icone)((StackPanel)_btnOcultar.Content!).Children[0]).Kind = d.Visible ? Icone.Tipo.OlhoFechado : Icone.Tipo.Olho;
        Opacity = d.Visible ? 1 : .7;
        InfoCalibragem();
        if (!force && (editing || json == _settingsJson))
        {
            // Mantém o que a pessoa está mexendo (os ajustes que chegaram são os mesmos ou serão substituídos)
            if (editing) _d.Settings = old.Settings;
            return;
        }
        _settingsJson = json;
        _loading = true;
        try
        {
            var s = d.Settings;
            _modo.SelectedIndex = Math.Max(0, Array.IndexOf(FanModes.All, s.Mode));
            _celulas.Min = MinManual;
            _celulas.Value = s.ManualPercent;
            _manualNum.Minimum = (decimal)MinManual;
            _manualNum.Value = (decimal)Math.Round(s.ManualPercent);
            _min.Value = (decimal)s.MinPercent; _max.Value = (decimal)s.MaxPercent;
            _subida.Value = (decimal)s.RampUp; _descida.Value = (decimal)s.RampDown;
            _hist.Value = (decimal)s.Hysteresis; _suav.Value = (decimal)s.SmoothingSec;
            _zeroOn.IsChecked = s.ZeroRpmBelow != null;
            _zeroTemp.Value = (decimal)(s.ZeroRpmBelow ?? 40);
            _zeroTemp.IsEnabled = s.ZeroRpmBelow != null;
            _selCurva = Math.Min(_selCurva, s.ExtraCurves.Count);
            CarregarCurva();
            Modo();
        }
        finally { _loading = false; }
    }

    static bool Mouse(Control c) => c.IsPointerOver;

    void CarregarCurva()
    {
        _loading = true;
        try
        {
            var s = _d.Settings;
            string src = _selCurva == 0 ? s.TempSource : s.ExtraCurves[_selCurva - 1].TempSource;
            var curve = _selCurva == 0 ? s.Curve : s.ExtraCurves[_selCurva - 1].Curve;
            _editor.Points.Clear();
            _editor.Points.AddRange(curve.Select(p => (p.Temp, p.Percent)));
            _editor.MinPercent = Math.Max(s.MinPercent, _d.HwMinPercent ?? 0);
            _editor.InvalidateVisual();
            var items = _d.Sources.Select(x => new ComboBoxItem { Content = x.Label, Tag = x.Id }).ToList();
            if (!_d.Sources.Any(x => x.Id == src)) items.Insert(0, new ComboBoxItem { Content = src + " (sumiu)", Tag = src });
            _fonte.ItemsSource = items;
            _fonte.SelectedItem = items.FirstOrDefault(i => (string)i.Tag! == src);
            Chips();
        }
        finally { _loading = false; }
    }

    /// <summary>Uma curva por sensor (a principal + até 3 extras): vale a que pedir mais velocidade.</summary>
    void Chips()
    {
        var s = _d.Settings;
        _curvas.Children.Clear();
        _curvas.Children.Add(Hud.T("Curvas:", 12, Hud.SubText));
        var all = new List<string> { s.TempSource };
        all.AddRange(s.ExtraCurves.Select(e => e.TempSource));
        for (int i = 0; i < all.Count; i++)
        {
            int idx = i;
            var label = _d.Sources.FirstOrDefault(x => x.Id == all[i])?.Label ?? all[i];
            var b = Hud.Btn(Curto(label), Icone.Tipo.Termo, primary: i == _selCurva);
            b.Padding = new Thickness(9, 4);
            b.Margin = new Thickness(8, 2, 0, 2);
            b.Click += (_, _) => { _selCurva = idx; CarregarCurva(); };
            _curvas.Children.Add(b);
        }
        if (s.ExtraCurves.Count < 3)
        {
            var add = Hud.Btn("Sensor", Icone.Tipo.Mais);
            add.Padding = new Thickness(9, 4);
            add.Margin = new Thickness(8, 2, 0, 2);
            ToolTip.SetTip(add, "Mais uma curva seguindo outro sensor: vale a que pedir mais velocidade");
            add.Click += (_, _) =>
            {
                var used = new HashSet<string> { s.TempSource };
                foreach (var e in s.ExtraCurves) used.Add(e.TempSource);
                var next = _d.Sources.FirstOrDefault(x => !used.Contains(x.Id))?.Id;
                if (next == null) return;
                s.ExtraCurves.Add(new ExtraCurveDto { TempSource = next, Curve = s.Curve.Select(p => new CurvePointDto { Temp = p.Temp, Percent = p.Percent }).ToList() });
                _selCurva = s.ExtraCurves.Count;
                CarregarCurva();
                Salvar();
            };
            _curvas.Children.Add(add);
        }
        if (_selCurva > 0)
        {
            var rem = Hud.Btn("Tirar esta", Icone.Tipo.Lixo, Hud.Danger);
            rem.Padding = new Thickness(9, 4);
            rem.Margin = new Thickness(8, 2, 0, 2);
            rem.Click += (_, _) => { s.ExtraCurves.RemoveAt(_selCurva - 1); _selCurva = 0; CarregarCurva(); Salvar(); };
            _curvas.Children.Add(rem);
        }
        _curvas.IsVisible = true;
    }

    static string Curto(string label)
    {
        var s = label;
        int p = s.IndexOf(" (");
        if (p > 0) s = s[..p];
        return s.Length > 26 ? s[..26] : s;
    }

    void Modo()
    {
        var m = _d.Settings.Mode;
        _manual.IsVisible = m == FanModes.Manual;
        _curva.IsVisible = m == FanModes.Curva;
        var c = m == FanModes.Manual ? Hud.ModeManual : m == FanModes.Curva ? Hud.ModeCurve : Hud.ModeAuto;
        _modo.InvalidateVisual();
        PintarStatus(c);
    }

    void SetManual(double v)
    {
        v = Math.Clamp(Math.Round(v), MinManual, 100);
        _loading = true;
        _celulas.Value = v;
        _manualNum.Value = (decimal)v;
        _loading = false;
        _d.Settings.ManualPercent = (float)v;
        Salvar();
    }

    void LerAvancado()
    {
        var s = _d.Settings;
        s.MinPercent = (float)(_min.Value ?? 0); s.MaxPercent = (float)(_max.Value ?? 100);
        s.RampUp = (float)(_subida.Value ?? 8); s.RampDown = (float)(_descida.Value ?? 2);
        s.Hysteresis = (float)(_hist.Value ?? 2); s.SmoothingSec = (float)(_suav.Value ?? 0);
        s.ZeroRpmBelow = _zeroOn.IsChecked == true ? (float)(_zeroTemp.Value ?? 40) : null;
        _zeroTemp.IsEnabled = _zeroOn.IsChecked == true;
        _editor.MinPercent = Math.Max(s.MinPercent, _d.HwMinPercent ?? 0);
        _editor.InvalidateVisual();
        Salvar();
    }

    void Salvar(bool now = false)
    {
        _pending = true;
        _save.Stop();
        if (now) _ = Enviar(); else _save.Start();
    }

    async Task Enviar()
    {
        var settings = _d.Settings;
        FanDetailDto? r = null;
        bool ok = await Acao.Rodar(async api => r = await api.PutAsync<FanDetailDto>($"/api/fans/{ApiClient.Id(Id)}/settings", settings), "Não salvei o ajuste");
        _pending = _save.IsEnabled;
        if (ok && r != null && !_pending) { _settingsJson = ""; Carregar(r, force: false); _settingsJson = JsonSerializer.Serialize(r.Settings, Json.Options); }
        else if (!ok) Mudou?.Invoke();   // volta ao que está valendo no serviço
    }

    async Task Info(object body)
    {
        FanDetailDto? r = null;
        if (await Acao.Rodar(async api => r = await api.PostAsync<FanDetailDto>($"/api/fans/{ApiClient.Id(Id)}/info", body), "Não mudei a ventoinha"))
        {
            if (r != null) Carregar(r, force: false);
            Mudou?.Invoke();
        }
    }

    static Task<List<PresetDto>>? _presets;
    static async Task<List<PresetDto>> Presets()
    {
        _presets ??= Task.Run(async () => (await Acao.Pegar(api => api.GetAsync<PresetsDto>("/api/presets")))?.Presets ?? new List<PresetDto>());
        var list = await _presets;
        if (list.Count == 0) _presets = null;
        return list;
    }

    // ================= Calibração =================

    public bool Calibrando
    {
        get => _calibrando;
        set { if (_calibrando != value) { _calibrando = value; InfoCalibragem(); } }
    }

    void InfoCalibragem()
    {
        var label = (TextBlock)((StackPanel)_calBtn.Content!).Children[^1];
        label.Text = _calibrando ? "Cancelar calibração" : "Calibrar";
        if (_calibrando) _calInfo.Text = "Calibrando… a ventoinha vai de 100% a 0% (1 a 2 minutos).";
        else if (_d.Calibrated) _calInfo.Text = $"Calibrada: até {_d.MaxRpm:0} RPM" + (_d.StopPercent is float sp ? $" · para abaixo de {sp:0}%" : "");
        else _calInfo.Text = _d.Rpm == null ? "Sem sensor de rotação: não dá para calibrar." : "Ainda não calibrada.";
        _calBtn.IsEnabled = _calibrando || _d.Rpm != null || _d.Calibrated;
    }

    // ================= Leituras ao vivo =================

    public void Leitura(StatusDto s)
    {
        var f = s.Fans.FirstOrDefault(x => x.Id == Id);
        float? rpm = f?.Rpm ?? _d.Rpm, applied = f?.Applied ?? _d.Applied;
        string status = f?.Status ?? _d.Status ?? "";
        bool alert = f?.Alert ?? false;
        if (_rpmShown.Set(rpm)) Anim.Run(_rpmAnim ??= dt => { bool more = _rpmShown.Step(dt); Rpm(_rpmShown.Current); return more && IsEffectivelyVisible; });
        else Rpm(rpm);
        _rpm.Foreground = Hud.B(rpm is null or < 1 ? Hud.SubText : Hud.Text);
        _icone.SetRpm(rpm);
        _spark.Push(rpm);
        _barra.Set(applied);
        string pct = applied is float a ? $"{a:0}%" : "";
        _statusText.Text = string.IsNullOrEmpty(pct) ? status : status.Length == 0 ? pct : $"{pct} · {status}";
        if (f != null && !_pending && !_save.IsEnabled && f.Mode != _d.Settings.Mode && FanModes.All.Contains(f.Mode))
        {
            // Mudou pelo celular
            _d.Settings.Mode = f.Mode;
            _loading = true; _modo.SelectedIndex = Array.IndexOf(FanModes.All, f.Mode); _loading = false;
            Modo();
        }
        var c = alert ? Hud.Danger : status.StartsWith("Calibrando") ? Hud.Yellow : _d.Settings.Mode == FanModes.Manual ? Hud.ModeManual : _d.Settings.Mode == FanModes.Curva ? Hud.ModeCurve : Hud.ModeAuto;
        PintarStatus(c);
        if (_manual.IsVisible && applied is float ap) _manualTitulo.Selo = $"{ap:0}% DUTY CYCLE";
        if (_curva.IsVisible)
        {
            var src = _selCurva == 0 ? _d.Settings.TempSource : _d.Settings.ExtraCurves.ElementAtOrDefault(_selCurva - 1)?.TempSource;
            _editor.CurrentTemp = src == null ? null : s.Temp(src)?.Value;
            _editor.CurrentPercent = applied;
            _editor.InvalidateVisual();
        }
        BorderColor = alert ? Hud.Danger : null;
        Stripe = alert ? Hud.Danger : _cor;
        InvalidateVisual();
    }

    void Rpm(double? v) => _rpm.Text = v is double r ? $"{r:0} RPM" : "—";

    void PintarStatus(Color c)
    {
        _statusText.Foreground = Hud.B(Hud.Mix(c, Hud.Text, .15));
        _statusDot.Background = Hud.B(c);
        _status.Background = Hud.B(Hud.Alpha(c, .1));
        _status.BorderBrush = Hud.B(Hud.Alpha(c, .5));
    }
}

/// <summary>Barra de células do controle manual (20 células de 5%): clique ou arraste.</summary>
public sealed class CelulasPwm : Control
{
    const int Cells = 20;
    double _v;
    public double Min { get; set; } = 1;
    public Color Color { get; set; } = Hud.ModeManual;
    public bool Arrastando { get; private set; }
    public event Action<double>? Changed, Committed;

    public CelulasPwm() { Height = 30; Cursor = new Cursor(StandardCursorType.Hand); }

    public double Value { get => _v; set { _v = Math.Clamp(value, 0, 100); InvalidateVisual(); } }

    double At(Point p) => Math.Clamp(Math.Round(p.X / Math.Max(1, Bounds.Width) * 100), Min, 100);

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        Arrastando = true;
        e.Pointer.Capture(this);
        Value = At(e.GetPosition(this));
        Changed?.Invoke(Value);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (!Arrastando) return;
        Value = At(e.GetPosition(this));
        Changed?.Invoke(Value);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (!Arrastando) return;
        Arrastando = false;
        e.Pointer.Capture(null);
        Committed?.Invoke(Value);
    }

    public override void Render(DrawingContext g)
    {
        double w = Bounds.Width, h = Bounds.Height;
        const double gap = 4;
        double cw = (w - gap * (Cells - 1)) / Cells;
        if (cw < 2) return;
        for (int i = 0; i < Cells; i++)
        {
            var r = new Rect(i * (cw + gap), 0, cw, h);
            double fill = Math.Clamp((_v - i * 5) / 5, 0, 1);
            g.DrawRectangle(Hud.B(Hud.Surface2), new Pen(Hud.B(Hud.Alpha(Hud.HudBorder, .9)), 1), r.Deflate(0.5), 3, 3);
            if (fill > 0)
            {
                var c = Hud.Mix(Hud.Mix(Color, Hud.Back, .35), Color, i / (double)(Cells - 1));
                var fr = new Rect(r.X, r.Y, r.Width * fill, r.Height).Deflate(1.5);
                g.DrawRectangle(Hud.B(c), null, fr, 2, 2);
                if (fill >= 1) g.DrawRectangle(null, new Pen(Hud.B(Hud.Alpha(Hud.Mix(c, Colors.White, .3), .5)), 1), r.Deflate(0.5), 3, 3);
            }
        }
    }
}

/// <summary>
/// Barras "carga vs dissipação" (como no Windows): rotação/% de cada ventoinha e temperatura da CPU e da GPU.
/// As barras deslizam até o valor novo.
/// </summary>
public sealed class BarrasCarga : Control
{
    const double Linha = 36;
    readonly List<(string label, string value, double frac, Color color)> _rows = new();
    readonly List<Smooth> _shown = new();
    Func<double, bool>? _anim;

    public void Set(List<(string label, string value, double frac, Color color)> rows)
    {
        bool outraAltura = rows.Count != _rows.Count;
        _rows.Clear();
        _rows.AddRange(rows);
        while (_shown.Count < _rows.Count) _shown.Add(new Smooth { Tau = .3, Eps = .002 });
        if (_shown.Count > _rows.Count) _shown.RemoveRange(_rows.Count, _shown.Count - _rows.Count);
        bool anim = false;
        for (int i = 0; i < _rows.Count; i++) anim |= _shown[i].Set(_rows[i].frac);
        if (anim) Anim.Run(_anim ??= dt =>
        {
            bool more = false;
            foreach (var sm in _shown) more |= sm.Step(dt);
            InvalidateVisual();
            return more && IsEffectivelyVisible;
        });
        if (outraAltura) InvalidateMeasure();
        InvalidateVisual();
    }

    protected override Size MeasureOverride(Size available) => new(0, Math.Max(1, _rows.Count) * Linha + 4);

    public override void Render(DrawingContext g)
    {
        double w = Bounds.Width;
        if (w < 60) return;
        for (int i = 0; i < _rows.Count; i++)
        {
            var (label, value, frac, color) = _rows[i];
            if (i < _shown.Count && _shown[i].Target != null) frac = _shown[i].Current;
            double y = i * Linha;
            var vt = Draw.Text(value, 11.5, color, Hud.Mono, FontWeight.SemiBold);
            g.DrawText(vt, new Point(w - vt.Width, y + 1));
            var lt = Draw.Text(label, 12.5, Hud.Text, null, FontWeight.SemiBold);
            lt.MaxTextWidth = Math.Max(10, w - vt.Width - 10);
            lt.MaxLineCount = 1;
            lt.Trimming = TextTrimming.CharacterEllipsis;
            g.DrawText(lt, new Point(0, y));
            g.DrawRectangle(Hud.B(Hud.Grid), null, new Rect(0, y + 22, w - 1, 5), 2.5, 2.5);
            if (frac > 0.005) g.DrawRectangle(Hud.B(color), null, new Rect(0, y + 22, Math.Max(5, (w - 1) * Math.Clamp(frac, 0, 1)), 5), 2.5, 2.5);
        }
    }
}
