using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using ControleVentoinhas;
using ControleVentoinhasMobile.Services;

namespace CentralDoPC.Janela;

/// <summary>
/// Aba RGB: as luzes da placa-mãe (ASUS Aura) e do que estiver nos conectores RGB/ARGB, pelo OpenRGB.
/// O serviço faz o trabalho; aqui só escolhe efeito, cor, brilho e velocidade. A fita de LEDs usa a mesma conta das luzes.
/// </summary>
public sealed class PaginaRgb : Pagina
{
    public override string Nome => "RGB";

    static readonly RgbEffect[] Ordem = RgbNames.Effects.Select(e => e.Effect).ToArray();
    static readonly Color[] CoresEfeito = Ordem.Select(e => e switch
    {
        RgbEffect.Static => Hud.Sky, RgbEffect.Breathing => Hud.Teal, RgbEffect.Temperature => Hud.Orange,
        RgbEffect.Wave => Hud.Blue, RgbEffect.Off => Hud.Slate, _ => Hud.Yellow,
    }).ToArray();

    readonly Cartao _estadoCard, _efeitoCard;
    readonly ToggleSwitch _ligado = Hud.Toggle(false, Hud.Lime);
    readonly TextBlock _estado = Hud.Head("—", 15);
    readonly TextBlock _msg = Hud.Sub("", 12.5);
    readonly Button _procurar = Hud.Btn("Procurar de novo", Icone.Tipo.Atualizar);
    readonly Button _site = Hud.Btn("Baixar o OpenRGB (openrgb.org)", Icone.Tipo.Download);
    readonly Segmentado _efeito = new(RgbNames.Effects.Select(e => e.Name).ToArray()) { Colors = CoresEfeito };
    readonly TextBlock _dica = Hud.Sub("", 12);
    readonly FitaLed _fita = new() { Height = 54 };
    readonly StackPanel _corBox = new() { Spacing = 6 };
    readonly WrapPanel _amostras = new() { Orientation = Orientation.Horizontal };
    readonly BarraMatiz _matiz = new() { Height = 28, Width = 520 };
    readonly TextBlock _hex = Hud.T("", 13, Hud.Text, FontWeight.SemiBold, Hud.Mono);
    readonly Slider _brilho = new() { Minimum = 0, Maximum = 100, Width = 420 };
    readonly TextBlock _brilhoTxt = Hud.T("", 12.5, Hud.Text, font: Hud.Mono);
    readonly StackPanel _velBox = new() { Spacing = 2 };
    readonly Slider _vel = new() { Minimum = 0, Maximum = 100, Width = 420 };
    readonly TextBlock _velTxt = Hud.T("", 12.5, Hud.Text, font: Hud.Mono);
    readonly StackPanel _tempBox = new() { Spacing = 4 };
    readonly ComboBox _fonte = new() { Width = 320 };
    readonly TextBlock _tempAgora = Hud.T("", 12.5, Hud.Text, font: Hud.Mono);
    readonly StackPanel _aparelhos = new() { Spacing = 6 };
    readonly ToggleSwitch _aviso = Hud.Toggle(true, Hud.Red), _noite = Hud.Toggle(false, Hud.Blue), _espelho = Hud.Toggle(true, Hud.Sky), _abrir = Hud.Toggle(true, Hud.Teal);
    readonly TextBox _de = new() { Width = 70 }, _ate = new() { Width = 70 }, _host = new() { Width = 150 }, _caminho = new() { Width = 380, Watermark = "/usr/bin/openrgb" };
    readonly NumericUpDown _porta = new() { Minimum = 1, Maximum = 65535, Increment = 1, FormatString = "0", Width = 130 };
    readonly DispatcherTimer _timer;
    RgbStateDto? _s;
    bool _sync, _lendo;
    string _assinatura = "";
    double _ultimoMatiz;

    public PaginaRgb()
    {
        // ----- Situação -----
        _procurar.Click += (_, _) => _ = Acao.Rodar(async api => Montar(await api.PostAsync<RgbStateDto>("/api/rgb/reconnect")), "Não consegui procurar o OpenRGB");
        _site.Click += (_, _) => Hud.Open("https://openrgb.org/releases.html");
        _ligado.IsCheckedChanged += (_, _) => Mudar(new JsonObject { ["enabled"] = _ligado.IsChecked == true });
        var cabeca = Hud.Row(12, _ligado, _estado);
        _estadoCard = new Cartao(Hud.Col(8, Hud.CardTitle("Luzes RGB da placa-mãe", "Pelo OpenRGB (gratuito) · o serviço abre ele sozinho, já com o servidor ligado", Hud.Lime),
            cabeca, _msg, Hud.Row(8, _procurar, _site)), Hud.Lime);

        // ----- Efeito e cor -----
        _efeito.Changed += i => Mudar(new JsonObject { ["effect"] = Ordem[i].ToString() });
        _fita.Look = Previa;
        foreach (var (nome, hex) in RgbNames.Presets)
        {
            var c = Color.Parse(hex);
            var b = new Border
            {
                Width = 30, Height = 30, CornerRadius = new CornerRadius(15), Background = Hud.B(c), Margin = new Thickness(0, 0, 8, 4),
                BorderBrush = Hud.B(Hud.HudBorder), BorderThickness = new Thickness(2), Cursor = new Cursor(StandardCursorType.Hand), Tag = hex,
            };
            ToolTip.SetTip(b, nome);
            b.PointerReleased += (_, _) => Mudar(new JsonObject { ["color"] = hex });
            _amostras.Children.Add(b);
        }
        _matiz.Escolhido += (h, fim) =>
        {
            // Arrastando: no máximo ~8 mudanças por segundo (cada uma vai para as luzes e é salva)
            if (!fim && Anim.Now - _ultimoMatiz < 0.12) return;
            _ultimoMatiz = Anim.Now;
            Mudar(new JsonObject { ["color"] = RgbColor.FromHue((float)h).Hex });
        };
        _corBox.Children.Add(Hud.T("Cor", 11.5, Hud.SubText));
        _corBox.Children.Add(_amostras);
        _corBox.Children.Add(Hud.Row(12, _matiz, _hex));
        // Slider: manda o valor quando para de mexer (200 ms), não a cada pixel
        var brilhoT = Atraso(() => Mudar(new JsonObject { ["brightness"] = (int)Math.Round(_brilho.Value) }));
        var velT = Atraso(() => Mudar(new JsonObject { ["speed"] = (int)Math.Round(_vel.Value) }));
        _brilho.PropertyChanged += (_, e) =>
        {
            if (e.Property != Slider.ValueProperty) return;
            _brilhoTxt.Text = $"{_brilho.Value:0}%";
            if (!_sync) { brilhoT.Stop(); brilhoT.Start(); }
        };
        _vel.PropertyChanged += (_, e) =>
        {
            if (e.Property != Slider.ValueProperty) return;
            _velTxt.Text = $"{_vel.Value:0}%";
            if (!_sync) { velT.Stop(); velT.Start(); }
        };
        _velBox.Children.Add(Hud.T("Velocidade", 11.5, Hud.SubText));
        _velBox.Children.Add(Hud.Row(12, _vel, _velTxt));
        _fonte.SelectionChanged += (_, _) =>
        {
            if (_fonte.SelectedItem is ComboBoxItem { Tag: string id }) Mudar(new JsonObject { ["tempSource"] = id });
        };
        _tempBox.Children.Add(Hud.T("Temperatura que as luzes seguem", 11.5, Hud.SubText));
        _tempBox.Children.Add(Hud.Row(12, _fonte, _tempAgora));
        _tempBox.Children.Add(Hud.Sub("35 °C ou menos fica azul, 55 °C verde, 65 °C amarelo e 85 °C ou mais vermelho.", 11.5));
        _efeitoCard = new Cartao(Hud.Col(10, Hud.CardTitle("Efeito das luzes", "A fita abaixo usa a mesma conta das luzes de verdade", Hud.Sky),
            _efeito, _dica, _fita, _corBox,
            Hud.Col(2, Hud.T("Brilho", 11.5, Hud.SubText), Hud.Row(12, _brilho, _brilhoTxt)), _velBox, _tempBox), Hud.Sky);

        // ----- Aparelhos -----
        var aparelhos = new Cartao(Hud.Col(10, Hud.CardTitle("Aparelhos que a Central controla", "O que o OpenRGB achou · desligue para a Central não mexer (ele volta como estava)", Hud.Yellow),
            _aparelhos), Hud.Yellow);

        // ----- Opções -----
        _aviso.IsCheckedChanged += (_, _) => Mudar(new JsonObject { ["alertFlash"] = _aviso.IsChecked == true });
        _noite.IsCheckedChanged += (_, _) => Mudar(new JsonObject { ["nightOff"] = _noite.IsChecked == true });
        _espelho.IsCheckedChanged += (_, _) => Mudar(new JsonObject { ["caseMirror"] = _espelho.IsChecked == true });
        _abrir.IsCheckedChanged += (_, _) => Mudar(new JsonObject { ["startOpenRgb"] = _abrir.IsChecked == true });
        void Texto(TextBox t, Func<string?> atual, string campo)
        {
            void Enviar() { if (!_sync && (t.Text ?? "").Trim() is var v && v != (atual() ?? "")) Mudar(new JsonObject { [campo] = v }); }
            t.LostFocus += (_, _) => Enviar();
            t.KeyDown += (_, e) => { if (e.Key == Key.Enter) Enviar(); };
        }
        Texto(_de, () => _s?.NightFrom, "nightFrom");
        Texto(_ate, () => _s?.NightTo, "nightTo");
        Texto(_host, () => _s?.Host, "host");
        Texto(_caminho, () => _s?.OpenRgbPath, "openRgbPath");
        _porta.ValueChanged += (_, _) => { if (!_sync && _porta.Value is decimal p && (int)p != _s?.Port) Mudar(new JsonObject { ["port"] = (int)p }); };
        var opcoes = new Cartao(Hud.Col(8, Hud.CardTitle("Opções", null, Hud.Teal),
            Hud.Field("Piscar em vermelho quando uma temperatura passar do aviso", _aviso, "Vale até no efeito Livre"),
            Hud.Field("Apagar à noite", Hud.Row(8, _noite, Hud.T("das", 12.5), _de, Hud.T("às", 12.5), _ate)),
            Hud.Field("As luzes do gabinete no desenho seguem as de verdade", _espelho, "Aqui e no celular"),
            Hud.Field("Abrir o OpenRGB sozinho quando ele estiver fechado", _abrir),
            Hud.Field("Onde está o OpenRGB", _caminho, "Vazio = procurar em /usr/bin, /usr/local/bin e no Flatpak"),
            Hud.Field("Servidor do OpenRGB", Hud.Row(8, _host, Hud.T("porta", 12.5, Hud.SubText), _porta))), Hud.Teal);

        // ----- Ajuda -----
        var ajuda = new Cartao(Hud.Col(8, Hud.CardTitle("Como ligar as luzes na placa", null, Hud.Warn),
            Passo("1", "Ventoinhas e fitas ARGB (3 pinos, 5 V) vão no conector ADD_GEN2 da placa; as RGB comuns (4 pinos, 12 V) vão nos AURA RGB. Nunca ligue 5 V num conector de 12 V: queima os LEDs."),
            Passo("2", "Se as ventoinhas estão numa controladora do gabinete, ligue o cabo de sincronia dela (3 pinos, \"SYNC\" ou \"M/B\") no ADD_GEN2. Sem esse cabo a placa não manda nas cores."),
            Passo("3", "Instale o OpenRGB (pacote openrgb ou o AppImage do site) e as regras de acesso dele (udev). O serviço abre o OpenRGB sozinho."),
            Passo("4", "O conector ARGB começa com 0 LEDs no OpenRGB; a Central já põe 60. Se sobrar ou faltar luz no fim da fita, ajuste em Aparelhos.")), Hud.Warn);

        var esquerda = Hud.Col(14, _estadoCard, _efeitoCard);
        var direita = Hud.Col(14, aparelhos, opcoes, ajuda);
        var grade = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*") };
        grade.Children.Add(esquerda);
        direita.Margin = new Thickness(14, 0, 0, 0);
        Grid.SetColumn(direita, 1);
        grade.Children.Add(direita);
        Content = Rolagem(grade);

        _timer = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => Ler());
    }

    static Control Passo(string n, string texto) =>
        Hud.ComIcone(new Border
        {
            Width = 22, Height = 22, CornerRadius = new CornerRadius(11), Background = Hud.B(Hud.Alpha(Hud.Warn, .15)), BorderBrush = Hud.B(Hud.Alpha(Hud.Warn, .6)),
            BorderThickness = new Thickness(1), Child = new TextBlock { Text = n, FontSize = 11.5, FontWeight = FontWeight.Bold, Foreground = Hud.B(Hud.Warn), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        }, Hud.T(texto, 12.5, Hud.Text, wrap: true));

    public override void Mostrada() { Ler(); _timer.Start(); }
    public override void Escondida() => _timer.Stop();

    void Ler()
    {
        if (_lendo) return;
        _lendo = true;
        _ = Lendo();
        async Task Lendo()
        {
            try { if (await Acao.Pegar(api => api.GetAsync<RgbStateDto>("/api/rgb"), silencioso: true) is { } s) Montar(s); }
            finally { _lendo = false; }
        }
    }

    void Mudar(JsonObject body)
    {
        if (_sync) return;
        _ = Acao.Rodar(async api => Montar(await api.PostAsync<RgbStateDto>("/api/rgb", body)), "Não mudei as luzes");
    }

    static DispatcherTimer Atraso(Action a)
    {
        var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        t.Tick += (_, _) => { t.Stop(); a(); };
        return t;
    }

    /// <summary>O que a fita mostra: o que as luzes mostram agora (com aviso e noite) ou o efeito escolhido.</summary>
    RgbLook? Previa()
    {
        if (_s is not { } s || RgbNames.Parse(s.Effect) is not RgbEffect e) return CaseLights.Look;
        if (e == RgbEffect.Free && !s.AlertNow) return CaseLights.Look;
        return new RgbLook(e, RgbColor.Parse(s.Color) ?? new RgbColor(0, 180, 255), s.Brightness / 100f, s.Speed / 100f, s.Temp ?? 50, s.AlertNow, s.NightNow && s.Enabled);
    }

    void Montar(RgbStateDto s)
    {
        _s = s;
        _sync = true;
        try
        {
            _ligado.IsChecked = s.Enabled;
            var e = RgbNames.Parse(s.Effect) ?? RgbEffect.Static;
            int ei = Array.IndexOf(Ordem, e);
            _efeito.SelectedIndex = Math.Max(0, ei);
            _dica.Text = RgbNames.Effects.FirstOrDefault(x => x.Effect == e).Hint ?? "";
            _efeitoCard.Tint(null, CoresEfeito[Math.Max(0, ei)]);
            var cor = RgbColor.Parse(s.Color) ?? RgbColor.Black;
            _hex.Text = s.Color;
            _matiz.Cor = cor;
            foreach (var b in _amostras.Children.OfType<Border>())
            {
                bool sel = b.Tag is string hex && RgbColor.Parse(hex) is { } pc && RgbColor.Distance(pc, cor) < 3;
                b.BorderBrush = Hud.B(sel ? Hud.Text : Hud.HudBorder);
            }
            if (!_brilho.IsPointerOver) _brilho.Value = s.Brightness;
            _brilhoTxt.Text = $"{s.Brightness}%";
            if (!_vel.IsPointerOver) _vel.Value = s.Speed;
            _velTxt.Text = $"{s.Speed}%";
            _corBox.IsVisible = e is RgbEffect.Static or RgbEffect.Breathing;
            _velBox.IsVisible = e is RgbEffect.Breathing or RgbEffect.Wave;
            _tempBox.IsVisible = e == RgbEffect.Temperature;
            _brilho.IsEnabled = e is not (RgbEffect.Off or RgbEffect.Free);
            if (_fonte.ItemCount != s.TempSources.Count)
            {
                _fonte.Items.Clear();
                foreach (var t in s.TempSources) _fonte.Items.Add(new ComboBoxItem { Content = t.Label, Tag = t.Id });
            }
            _fonte.SelectedItem = _fonte.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string?)i.Tag == s.TempSource);
            _tempAgora.Text = s.Temp is float tv ? $"agora {tv:0.0} °C" : "";
            _aviso.IsChecked = s.AlertFlash;
            _noite.IsChecked = s.NightOff;
            if (!_de.IsFocused) _de.Text = s.NightFrom;
            if (!_ate.IsFocused) _ate.Text = s.NightTo;
            _espelho.IsChecked = s.CaseMirror;
            _abrir.IsChecked = s.StartOpenRgb;
            if (!_host.IsFocused) _host.Text = s.Host;
            if (!_caminho.IsFocused) _caminho.Text = s.OpenRgbPath ?? "";
            _porta.Value = s.Port;

            (string titulo, Color c) = s.State switch
            {
                "connected" => (s.Controlling ? "Luzes conectadas" : "Conectado · efeito Livre", Hud.Lime),
                "off" => ("Integração desligada", Hud.Slate),
                "starting" => ("Abrindo o OpenRGB…", Hud.Sky),
                "searching" => ("Procurando o OpenRGB…", Hud.Sky),
                "missing" => ("OpenRGB não encontrado", Hud.Warn),
                "noServer" => ("OpenRGB sem o servidor", Hud.Warn),
                _ => ("Problema com o OpenRGB", Hud.Danger),
            };
            if (s.Connected && s.AlertNow) (titulo, c) = ("Aviso de temperatura: piscando em vermelho", Hud.Red);
            else if (s.Connected && s.NightNow) titulo += " · apagadas (noite)";
            _estado.Text = titulo.ToUpperInvariant();
            _estado.Foreground = Hud.B(Hud.Mix(c, Hud.Text, .2));
            _estadoCard.Tint(c, c);
            _msg.Text = s.Message;
            _procurar.IsVisible = s.Enabled;
            _site.IsVisible = s.Enabled && s.State == "missing";
            Aparelhos(s);
        }
        finally { _sync = false; }
        _fita.Animar();
    }

    void Aparelhos(RgbStateDto s)
    {
        string sig = string.Join(";", s.Devices.Select(d => $"{d.Key}/{d.Included}/{d.Leds}/{d.Mode}/{string.Join(",", d.Zones.Select(z => z.Leds))}")) + "|" + s.State;
        if (sig == _assinatura) return;
        _assinatura = sig;
        _aparelhos.Children.Clear();
        if (s.Devices.Count == 0)
            _aparelhos.Children.Add(Hud.Sub(s.Connected ? "O OpenRGB não achou nenhum aparelho. Confira as regras de acesso (udev) e reinicie o OpenRGB."
                : "Os aparelhos aparecem aqui quando o serviço conectar no OpenRGB.", 12.5));
        foreach (var d in s.Devices)
        {
            var tg = Hud.Toggle(d.Included, Hud.Yellow);
            string key = d.Key;
            tg.IsCheckedChanged += (_, _) => _ = Acao.Rodar(async api => Montar(await api.PostAsync<RgbStateDto>("/api/rgb/device", new { device = key, included = tg.IsChecked == true })), "Não mudei o aparelho");
            var linha = Hud.Row(10, tg, Hud.T(d.Name, 13, Hud.Text, FontWeight.SemiBold), Hud.Chip($"{d.Type.ToUpperInvariant()} · {d.Leds} LEDs", Hud.Yellow, size: 9.5));
            if (d.Mode.Length > 0) linha.Children.Add(Hud.Chip("MODO " + d.Mode.ToUpperInvariant(), Hud.Slate, size: 9.5));
            _aparelhos.Children.Add(linha);
            foreach (var z in d.Zones.Where(z => z.Resizable))
            {
                var n = new NumericUpDown { Minimum = z.Min, Maximum = z.Max, Increment = 1, FormatString = "0", Value = z.Leds, Width = 130 };
                var aplicar = Hud.Btn("Aplicar", Icone.Tipo.Check);
                int zone = z.Index;
                aplicar.Click += (_, _) => _ = Acao.Rodar(async api =>
                    Montar(await api.PostAsync<RgbStateDto>("/api/rgb/zone", new { device = key, zone, leds = (int)(n.Value ?? z.Leds) })), "Não mudei os LEDs");
                var zr = Hud.Row(8, Hud.T($"{z.Name}: LEDs na fita", 12.5, Hud.SubText), n, aplicar);
                zr.Margin = new Thickness(52, 0, 0, 2);
                _aparelhos.Children.Add(zr);
            }
        }
    }

    /// <summary>Fita de LEDs desenhada com a mesma conta das luzes de verdade (anima enquanto aparece).</summary>
    sealed class FitaLed : Control
    {
        public Func<RgbLook?>? Look;
        Func<double, bool>? _anim;
        const int N = 30;

        public void Animar()
        {
            InvalidateVisual();
            Anim.Run(_anim ??= _ => { InvalidateVisual(); return IsEffectivelyVisible && Look?.Invoke() is not { Animated: false }; });
        }

        public override void Render(DrawingContext g)
        {
            var look = Look?.Invoke();
            var r = new Rect(0.5, 6, Math.Max(0, Bounds.Width - 1), Math.Max(0, Bounds.Height - 12));
            g.DrawRectangle(Hud.B(Hud.Surface2), new Pen(Hud.B(Hud.HudBorder), 1), r, 10, 10);
            double step = (r.Width - 24) / N, d = Math.Min(step * 0.62, r.Height - 18), y = r.Center.Y;
            double t = CaseLights.PcNow;
            for (int i = 0; i < N; i++)
            {
                float pos = i / (float)(N - 1);
                RgbColor c;
                if (look != null) c = look.At(pos, t);
                else { var rr = ChassisScene.RgbAt(pos, (float)(t * 0.15)); c = new RgbColor(rr.R, rr.G, rr.B); }
                var col = Color.FromRgb(c.R, c.G, c.B);
                double x = r.X + 12 + step * (i + 0.5);
                if (!c.IsBlack) g.DrawEllipse(Hud.B(Hud.Alpha(col, .28)), null, new Point(x, y), d, d);
                g.DrawEllipse(Hud.B(c.IsBlack ? Hud.Mix(Hud.Surface2, Hud.Slate, .25) : col), null, new Point(x, y), d / 2, d / 2);
            }
        }
    }

    /// <summary>Barra de matiz do vermelho ao azul (sem rosa e sem roxo): clique ou arraste.</summary>
    sealed class BarraMatiz : Control
    {
        public event Action<double, bool>? Escolhido;
        double? _h;
        bool _arrasto;

        public RgbColor Cor
        {
            set
            {
                int max = Math.Max(value.R, Math.Max(value.G, value.B)), min = Math.Min(value.R, Math.Min(value.G, value.B));
                double? h = null;
                if (max > 0 && max - min >= 40)
                {
                    double r = value.R / 255.0, g = value.G / 255.0, b = value.B / 255.0, d = (max - min) / 255.0;
                    double hh = max == value.R ? 60 * (((g - b) / d) % 6) : max == value.G ? 60 * ((b - r) / d + 2) : 60 * ((r - g) / d + 4);
                    if (hh < 0) hh += 360;
                    h = hh > RgbLook.WaveMaxHue + 10 ? null : Math.Min(hh, RgbLook.WaveMaxHue);
                }
                if (!_arrasto) { _h = h; InvalidateVisual(); }
            }
        }

        public BarraMatiz() { Cursor = new Cursor(StandardCursorType.Hand); }

        double MatizEm(double x) => Math.Clamp((x - 10) / Math.Max(1, Bounds.Width - 20), 0, 1) * RgbLook.WaveMaxHue;

        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            base.OnPointerPressed(e);
            _arrasto = true;
            e.Pointer.Capture(this);
            _h = MatizEm(e.GetPosition(this).X);
            InvalidateVisual();
            Escolhido?.Invoke(_h.Value, false);
        }

        protected override void OnPointerMoved(PointerEventArgs e)
        {
            base.OnPointerMoved(e);
            if (!_arrasto) return;
            _h = MatizEm(e.GetPosition(this).X);
            InvalidateVisual();
            Escolhido?.Invoke(_h.Value, false);
        }

        protected override void OnPointerReleased(PointerReleasedEventArgs e)
        {
            base.OnPointerReleased(e);
            if (!_arrasto) return;
            _arrasto = false;
            e.Pointer.Capture(null);
            _h = MatizEm(e.GetPosition(this).X);
            Escolhido?.Invoke(_h.Value, true);
        }

        public override void Render(DrawingContext g)
        {
            var r = new Rect(10, 5, Math.Max(0, Bounds.Width - 20), Math.Max(0, Bounds.Height - 10));
            var br = new LinearGradientBrush { StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative) };
            for (int i = 0; i <= 12; i++)
            {
                var c = RgbColor.FromHue(i / 12f * RgbLook.WaveMaxHue);
                br.GradientStops.Add(new GradientStop(Color.FromRgb(c.R, c.G, c.B), i / 12.0));
            }
            g.DrawRectangle(br, new Pen(Hud.B(Hud.HudBorder), 1), r, r.Height / 2, r.Height / 2);
            if (_h is double h)
            {
                double x = r.X + r.Width * h / RgbLook.WaveMaxHue;
                var c = RgbColor.FromHue((float)h);
                g.DrawEllipse(Hud.B(Color.FromRgb(c.R, c.G, c.B)), new Pen(Brushes.White, 2.2), new Point(x, Bounds.Height / 2), 9, 9);
            }
        }
    }
}
