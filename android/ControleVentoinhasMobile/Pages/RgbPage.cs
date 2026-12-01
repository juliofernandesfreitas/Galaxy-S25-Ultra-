using System.Net;
using System.Text.Json.Nodes;
using ControleVentoinhas;
using ControleVentoinhasMobile.Services;
using ControleVentoinhasMobile.Views;

namespace ControleVentoinhasMobile.Pages;

/// <summary>
/// Luzes RGB da placa-mãe (e do que estiver nos conectores RGB/ARGB) pelo PC: efeito, cor, brilho, velocidade,
/// aparelhos e opções. O PC faz o trabalho pelo OpenRGB; a fita no topo usa a mesma conta das luzes de verdade.
/// </summary>
public sealed class RgbPage : LivePage
{
    static readonly RgbEffect[] Order = RgbNames.Effects.Select(e => e.Effect).ToArray();
    static readonly Color[] EffectColors = Order.Select(e => e switch
    {
        RgbEffect.Static => Ui.Accent, RgbEffect.Breathing => Ui.Teal, RgbEffect.Temperature => Ui.Orange,
        RgbEffect.Wave => Ui.Blue, RgbEffect.Off => Ui.Slate, _ => Ui.Yellow,
    }).ToArray();

    readonly Label _state = Ui.Bold("", 20);
    readonly Label _msg = Ui.Sub("", 14);
    readonly Switch _enabled = NewSwitch(false, Ui.Good);
    readonly Button _retry = Ui.Outline("Procurar de novo");
    readonly Button _armoury = Ui.Outline("Parar as luzes da Armoury Crate");
    readonly ContentView _stateCard = new();
    readonly LedStripView _strip = new();
    readonly FlexLayout _effects = new() { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap };
    readonly Label _hint = Ui.Sub("", 14);
    readonly View _colorCard;
    readonly FlexLayout _swatches = new() { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap, Margin = new Thickness(0, 6, 0, 4) };
    readonly HueBarView _hue = new();
    readonly Label _hex = new() { FontFamily = Ui.FontMonoBold, FontSize = 15, TextColor = Ui.Text, HorizontalOptions = LayoutOptions.End };
    readonly Slider _bright = new() { Minimum = 0, Maximum = 100, MinimumTrackColor = Ui.Accent, ThumbColor = Ui.Accent };
    readonly Label _brightVal = new() { FontFamily = Ui.FontMonoBold, FontSize = 15, TextColor = Ui.Text, WidthRequest = 56, HorizontalTextAlignment = TextAlignment.End, VerticalOptions = LayoutOptions.Center };
    readonly VerticalStackLayout _speedBox = new();
    readonly Slider _speed = new() { Minimum = 0, Maximum = 100, MinimumTrackColor = Ui.Teal, ThumbColor = Ui.Teal };
    readonly Label _speedVal = new() { FontFamily = Ui.FontMonoBold, FontSize = 15, TextColor = Ui.Text, WidthRequest = 56, HorizontalTextAlignment = TextAlignment.End, VerticalOptions = LayoutOptions.Center };
    readonly VerticalStackLayout _tempBox = new();
    readonly Button _tempPick = PickButton("A maior", Ui.Orange);
    readonly Label _tempNow = Ui.Sub("", 14);
    readonly VerticalStackLayout _devices = new();
    readonly Switch _alert = NewSwitch(true, Ui.Danger), _night = NewSwitch(false, Ui.Blue), _mirror = NewSwitch(true, Ui.Accent), _autoStart = NewSwitch(true, Ui.Teal);
    readonly TimePicker _from = new() { Format = "HH:mm", FontFamily = Ui.FontMonoBold, FontSize = 15, TextColor = Ui.Blue, VerticalOptions = LayoutOptions.Center };
    readonly TimePicker _to = new() { Format = "HH:mm", FontFamily = Ui.FontMonoBold, FontSize = 15, TextColor = Ui.Blue, VerticalOptions = LayoutOptions.Center };
    readonly View _body;
    RgbStateDto? _s;
    bool _sync, _oldServer, _dragging;
    double _lastHue;

    public RgbPage() : base("Luzes RGB", "Menu")
    {
        // ----- Situação -----
        _retry.Clicked += async (_, _) => { if (await Call(a => a.PostAsync<RgbStateDto>("/api/rgb/reconnect")) is { } s) Show(s); };
        _armoury.TextColor = Ui.Warn;
        _armoury.BorderColor = Ui.Warn;
        _armoury.Clicked += async (_, _) =>
        {
            if (!await DisplayAlertAsync("Parar as luzes da Armoury Crate?",
                    "Para o serviço de luzes da Armoury Crate (LightingService) no PC, para ele não brigar com a Central. O resto da Armoury Crate continua.",
                    "Parar", "Cancelar")) return;
            if (await Call(a => a.PostAsync<RgbStateDto>("/api/rgb/armoury/stop")) is { } s) Show(s);
        };
        _enabled.Toggled += (_, e) => Send(new JsonObject { ["enabled"] = e.Value });
        _stateCard.Content = Ui.Card(new VerticalStackLayout
        {
            Spacing = 6,
            Children = { Ui.Caption("Placa-mãe · OpenRGB"), RowOf("Controlar as luzes pelo PC", (View?)null, _enabled), _state, _msg, _retry, _armoury },
        }, 14, Ui.Good);
        _retry.IsVisible = _armoury.IsVisible = false;
        Body.Add(_stateCard);

        // ----- Efeito -----
        var page = new VerticalStackLayout();
        page.Add(Ui.Section("Efeito", Ui.Accent));
        for (int i = 0; i < Order.Length; i++)
        {
            var b = Ui.Chip(RgbNames.Effects[i].Name, false);
            var eff = Order[i];
            b.Clicked += (_, _) => Send(new JsonObject { ["effect"] = eff.ToString() });
            _effects.Add(b);
        }
        _strip.Look = Preview;
        page.Add(Ui.Card(new VerticalStackLayout { Spacing = 8, Children = { _strip, _effects, _hint } }, 14, Ui.Accent));

        // ----- Cor -----
        foreach (var (name, hex) in RgbNames.Presets)
        {
            var dot = new Border
            {
                WidthRequest = 40, HeightRequest = 40, StrokeShape = new Microsoft.Maui.Controls.Shapes.Ellipse(), BackgroundColor = Color.FromArgb(hex),
                Stroke = Ui.HudBorder, StrokeThickness = 2, Margin = new Thickness(0, 0, 10, 10), ClassId = hex,
            };
            SemanticProperties.SetDescription(dot, name);
            var tap = new TapGestureRecognizer();
            tap.Tapped += (_, _) => Send(new JsonObject { ["color"] = hex });
            dot.GestureRecognizers.Add(tap);
            _swatches.Add(dot);
        }
        _hue.Picked += (h, end) =>
        {
            // Arrastando: no máximo ~8 mudanças por segundo (cada uma vai para as luzes e é salva no PC)
            double now = CaseLights.Now;
            if (!end && now - _lastHue < 0.12) return;
            _lastHue = now;
            Send(new JsonObject { ["color"] = RgbColor.FromHue(h).Hex });
        };
        var hexRow = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto) } };
        hexRow.Add(Ui.Caption("Cor"), 0, 0);
        hexRow.Add(_hex, 1, 0);
        _colorCard = Ui.Card(new VerticalStackLayout { Children = { hexRow, _swatches, _hue, Ui.Sub("Arraste na barra para escolher qualquer cor do vermelho ao azul.", 12) } }, 14, Ui.Good);
        page.Add(new ContentView { Margin = new Thickness(0, 10, 0, 0), Content = _colorCard });

        // ----- Brilho, velocidade e temperatura -----
        _bright.ValueChanged += (_, e) => _brightVal.Text = $"{e.NewValue:0}%";
        _bright.DragStarted += (_, _) => _dragging = true;
        _bright.DragCompleted += (_, _) => { _dragging = false; Send(new JsonObject { ["brightness"] = (int)Math.Round(_bright.Value) }); };
        _speed.ValueChanged += (_, e) => _speedVal.Text = $"{e.NewValue:0}%";
        _speed.DragStarted += (_, _) => _dragging = true;
        _speed.DragCompleted += (_, _) => { _dragging = false; Send(new JsonObject { ["speed"] = (int)Math.Round(_speed.Value) }); };
        _speedBox.Add(Line());
        _speedBox.Add(Ui.Caption("Velocidade"));
        _speedBox.Add(SliderRow(_speed, _speedVal));
        _tempPick.Clicked += async (_, _) =>
        {
            if (_s is not { } s || s.TempSources.Count == 0) return;
            var pick = await DisplayActionSheetAsync("Temperatura que as luzes seguem", "Cancelar", null, s.TempSources.Select(t => t.Label).ToArray());
            if (s.TempSources.FirstOrDefault(t => t.Label == pick) is { } src) Send(new JsonObject { ["tempSource"] = src.Id });
        };
        _tempBox.Add(Line());
        _tempBox.Add(RowOf("Temperatura", _tempNow, _tempPick));
        _tempBox.Add(Ui.Sub("35 °C ou menos fica azul, 55 °C verde, 65 °C amarelo e 85 °C ou mais vermelho.", 12));
        page.Add(new ContentView
        {
            Margin = new Thickness(0, 10, 0, 0),
            Content = Ui.Card(new VerticalStackLayout { Children = { Ui.Caption("Brilho"), SliderRow(_bright, _brightVal), _speedBox, _tempBox } }, 14, Ui.Teal),
        });

        // ----- Aparelhos -----
        page.Add(Ui.Section("Aparelhos", Ui.Warn));
        page.Add(Ui.Card(new VerticalStackLayout
        {
            Children = { Ui.Sub("O que o OpenRGB achou no PC. Desligue para a Central não mexer (ele volta como estava).", 13), _devices }
        }, 14, Ui.Warn));

        // ----- Opções -----
        page.Add(Ui.Section("Opções", Ui.Teal));
        _alert.Toggled += (_, e) => Send(new JsonObject { ["alertFlash"] = e.Value });
        _night.Toggled += (_, e) => Send(new JsonObject { ["nightOff"] = e.Value });
        _mirror.Toggled += (_, e) => Send(new JsonObject { ["caseMirror"] = e.Value });
        _autoStart.Toggled += (_, e) => Send(new JsonObject { ["startOpenRgb"] = e.Value });
        _from.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(TimePicker.Time)) Send(new JsonObject { ["nightFrom"] = $"{_from.Time:hh\\:mm}" }); };
        _to.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(TimePicker.Time)) Send(new JsonObject { ["nightTo"] = $"{_to.Time:hh\\:mm}" }); };
        var nightHint = new HorizontalStackLayout { Spacing = 4, Children = { Ui.Sub("das", 14), _from, Ui.Sub("às", 14), _to } };
        foreach (var l in nightHint.Children.OfType<Label>()) l.VerticalOptions = LayoutOptions.Center;
        page.Add(Ui.Card(new VerticalStackLayout
        {
            Children =
            {
                RowOf("Piscar em vermelho no aviso", "Quando uma temperatura passar do aviso (vale até no Livre)", _alert),
                Line(),
                RowOf("Apagar à noite", nightHint, _night),
                Line(),
                RowOf("Gabinete do painel segue as luzes", "O desenho do gabinete acende igual às de verdade", _mirror),
                Line(),
                RowOf("Abrir o OpenRGB sozinho", "Quando ele estiver fechado no PC", _autoStart),
            }
        }, 14, Ui.Teal));

        // ----- Ajuda -----
        page.Add(Ui.Section("Como ligar", Ui.Warn));
        page.Add(Ui.Card(new VerticalStackLayout
        {
            Spacing = 6,
            Children =
            {
                Ui.Sub("• Ventoinhas e fitas ARGB (3 pinos, 5 V) vão no ADD_GEN2 da placa; RGB comum (4 pinos, 12 V) nos AURA RGB. Nunca 5 V em conector de 12 V.", 13),
                Ui.Sub("• Ventoinhas numa controladora do gabinete: ligue o cabo de sincronia dela (3 pinos, \"SYNC\" ou \"M/B\") no ADD_GEN2. Sem ele a placa não manda nas cores.", 13),
                Ui.Sub("• No PC, feche a Armoury Crate (ou pare só as luzes dela aqui em cima). A Central abre o OpenRGB sozinha.", 13),
            }
        }, 14, Ui.Warn));
        _body = page;
        Body.Add(page);
    }

    static Grid SliderRow(Slider s, Label value)
    {
        var g = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto) }, ColumnSpacing = 8, Padding = new Thickness(0, 2, 0, 6) };
        s.VerticalOptions = LayoutOptions.Center;
        g.Add(s, 0, 0);
        g.Add(value, 1, 0);
        return g;
    }

    protected override int PollSeconds => 2;

    protected override async Task PollAsync()
    {
        if (_oldServer || Api is not { } api) return;
        try
        {
            Show(await api.GetAsync<RgbStateDto>("/api/rgb"));
            SetNotice(null);
        }
        catch (ApiException e) when (e.Status is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed)
        {
            _oldServer = true;
            _body.IsVisible = false;
            _stateCard.Content = null;
            SetNotice("Para controlar as luzes RGB pelo celular, atualize o programa do PC (Central do PC 3.12 ou mais nova).");
        }
        catch (ApiException e) when (e.Unauthorized) { }
        catch (Exception ex) { SetNotice(Friendly(ex)); }
    }

    protected override void Render(StatusDto s)
    {
        // O status traz as luzes a cada segundo: a fita acompanha sem esperar a consulta da tela
        if (_s != null) _strip.SetAnimated(Preview() is { Animated: true });
    }

    void Send(JsonObject body)
    {
        if (_sync) return;
        _ = SendAsync();
        async Task SendAsync()
        {
            if (await Call(a => a.PostAsync<RgbStateDto>("/api/rgb", body)) is { } s) Show(s);
        }
    }

    /// <summary>O que a fita mostra: o que as luzes mostram agora (com aviso e noite) ou o efeito escolhido.</summary>
    RgbLook? Preview()
    {
        if (_s is not { } s || RgbNames.Parse(s.Effect) is not RgbEffect e) return CaseLights.Look;
        if (e == RgbEffect.Free && !s.AlertNow) return CaseLights.Look;
        return new RgbLook(e, RgbColor.Parse(s.Color) ?? new RgbColor(0, 180, 255), s.Brightness / 100f, s.Speed / 100f, s.Temp ?? 50, s.AlertNow, s.NightNow && s.Enabled);
    }

    void Show(RgbStateDto s)
    {
        _s = s;
        _sync = true;
        try
        {
            var effect = RgbNames.Parse(s.Effect) ?? RgbEffect.Static;
            int ei = Math.Max(0, Array.IndexOf(Order, effect));
            for (int i = 0; i < _effects.Count; i++)
                if (_effects[i] is Button b)
                {
                    Ui.StyleChip(b, i == ei);
                    if (i == ei) { b.BackgroundColor = EffectColors[i]; b.BorderColor = EffectColors[i]; }
                }
            _hint.Text = RgbNames.Effects[ei].Hint;
            var col = RgbColor.Parse(s.Color) ?? RgbColor.Black;
            _hex.Text = s.Color;
            _hue.Color = col;
            foreach (var d in _swatches.Children.OfType<Border>())
            {
                bool sel = RgbColor.Parse(d.ClassId) is { } c && RgbColor.Distance(c, col) < 3;
                d.Stroke = sel ? Ui.Text : Ui.HudBorder;
                d.StrokeThickness = sel ? 3 : 2;
            }
            _colorCard.IsVisible = effect is RgbEffect.Static or RgbEffect.Breathing;
            _speedBox.IsVisible = effect is RgbEffect.Breathing or RgbEffect.Wave;
            _tempBox.IsVisible = effect == RgbEffect.Temperature;
            _bright.IsEnabled = effect is not (RgbEffect.Off or RgbEffect.Free);
            if (!_dragging)
            {
                if (Math.Abs(_bright.Value - s.Brightness) > 0.5) _bright.Value = s.Brightness;
                _brightVal.Text = $"{s.Brightness}%";
                if (Math.Abs(_speed.Value - s.Speed) > 0.5) _speed.Value = s.Speed;
                _speedVal.Text = $"{s.Speed}%";
            }
            _tempPick.Text = ((s.TempSources.FirstOrDefault(t => t.Id == s.TempSource)?.Label ?? "A maior").Split(' ')[0]).ToUpperInvariant() + "  ▾";
            _tempNow.Text = s.Temp is float tv ? $"Agora {tv:0.0} °C" : "Segue a temperatura do PC";
            _enabled.IsToggled = s.Enabled;
            _alert.IsToggled = s.AlertFlash;
            _night.IsToggled = s.NightOff;
            if (TimeSpan.TryParse(s.NightFrom, out var a) && _from.Time != a) _from.Time = a;
            if (TimeSpan.TryParse(s.NightTo, out var z) && _to.Time != z) _to.Time = z;
            _mirror.IsToggled = s.CaseMirror;
            _autoStart.IsToggled = s.StartOpenRgb;
            ShowState(s);
            ShowDevices(s);
        }
        finally { _sync = false; }
        _strip.SetAnimated(Preview() is { Animated: true });
        _strip.Invalidate();
    }

    void ShowState(RgbStateDto s)
    {
        (string title, Color c) = s.State switch
        {
            "connected" => (s.Controlling ? "Luzes conectadas" : "Conectado · efeito Livre", Ui.Good),
            "off" => ("Controle das luzes desligado", Ui.Slate),
            "starting" => ("Abrindo o OpenRGB no PC…", Ui.Accent),
            "searching" => ("Procurando o OpenRGB…", Ui.Accent),
            "missing" => ("OpenRGB não encontrado no PC", Ui.Warn),
            "noServer" => ("OpenRGB sem o servidor", Ui.Warn),
            _ => ("Problema com o OpenRGB", Ui.Danger),
        };
        if (s.Connected && s.AlertNow) (title, c) = ("Aviso: piscando em vermelho", Ui.Danger);
        else if (s.Connected && s.NightNow) title += " · apagadas (noite)";
        string up = title.ToUpperInvariant();
        if (_state.Text != up) _state.Text = up;
        _state.TextColor = c;
        if (_msg.Text != s.Message) _msg.Text = s.Message;
        _retry.IsVisible = s.Enabled;
        _armoury.IsVisible = s.Windows && s.ArmouryRunning;
    }

    void ShowDevices(RgbStateDto s)
    {
        string key = string.Join(";", s.Devices.Select(d => $"{d.Key}/{d.Included}/{d.Leds}/{string.Join(",", d.Zones.Select(z => z.Leds))}")) + "|" + s.State;
        if (!ListChanged(_devices, key)) return;
        _devices.Clear();
        if (s.Devices.Count == 0)
        {
            _devices.Add(Ui.Sub(s.Connected ? "O OpenRGB não achou nenhum aparelho. Feche a Armoury Crate e reinicie o OpenRGB." : "Os aparelhos aparecem aqui quando o PC conectar no OpenRGB.", 14));
            return;
        }
        foreach (var d in s.Devices)
        {
            var sw = NewSwitch(d.Included, Ui.Warn);
            string dk = d.Key;
            sw.Toggled += async (_, e) =>
            {
                if (await Call(a => a.PostAsync<RgbStateDto>("/api/rgb/device", new { device = dk, included = e.Value })) is { } st) Show(st);
            };
            _devices.Add(Line());
            _devices.Add(RowOf(d.Name, $"{d.Type} · {d.Leds} LEDs · modo {d.Mode}", sw));
            foreach (var z in d.Zones.Where(z => z.Resizable))
            {
                var entry = new Entry
                {
                    Text = z.Leds.ToString(), Keyboard = Keyboard.Numeric, FontFamily = Ui.FontMonoBold, FontSize = 16, TextColor = Ui.Text,
                    WidthRequest = 70, HorizontalTextAlignment = TextAlignment.Center, BackgroundColor = Ui.Surface2,
                };
                var apply = Ui.Outline("Aplicar");
                apply.MinimumHeightRequest = 42;
                apply.HeightRequest = 42;
                int zone = z.Index, min = z.Min, max = z.Max;
                apply.Clicked += async (_, _) =>
                {
                    if (!int.TryParse(entry.Text, out int n)) { await Ui.Toast($"Digite um número de {min} a {max}."); return; }
                    n = Math.Clamp(n, min, max);
                    if (await Call(a => a.PostAsync<RgbStateDto>("/api/rgb/zone", new { device = dk, zone, leds = n })) is { } st) { Show(st); await Ui.Toast($"{z.Name}: {n} LEDs."); }
                };
                var row = new HorizontalStackLayout { Spacing = 8, Children = { entry, apply } };
                _devices.Add(RowOf(z.Name, $"LEDs na fita ({min} a {max})", row));
            }
        }
    }
}

/// <summary>Fita de LEDs desenhada com a mesma conta das luzes do PC; anima a 120 Hz só quando o efeito anda.</summary>
sealed class LedStripView : GraphicsView, IDrawable, IHudDrawable
{
    public Func<RgbLook?>? Look;
    readonly ViewLoop _loop;
    const int N = 24;
    static readonly Rgba Back = C(Ui.Surface2), Edge = C(Ui.HudBorder), Unlit = Rgba.Mix(C(Ui.Surface2), C(Ui.Slate), 0.25f);

    static Rgba C(Color c) => new((byte)(c.Red * 255), (byte)(c.Green * 255), (byte)(c.Blue * 255), (byte)(c.Alpha * 255));

    public LedStripView()
    {
        Drawable = this;
        BackgroundColor = Colors.Transparent;
        HeightRequest = 52;
        _loop = new ViewLoop(this, _ => { });
    }

    public void SetAnimated(bool on)
    {
        if (on) { if (!_loop.Running) _loop.Start(); }
        else if (_loop.Running) _loop.Stop();
    }

    public void Draw(ICanvas canvas, RectF r)
    {
        _loop.OnDraw();
        Hud.Draw(canvas, r, this);
    }

    void IHudDrawable.DrawHud(IHudCanvas c, RectF r)
    {
        var look = Look?.Invoke();
        float x0 = r.X + 0.5f, y0 = r.Y + 4, w = r.Width - 1, h = r.Height - 8;
        c.FillRound(x0, y0, w, h, 8, Back);
        c.StrokeRound(x0, y0, w, h, 8, Edge, 1);
        float step = (w - 16) / N, d = Math.Min(step * 0.62f, h - 14), cy = y0 + h / 2;
        double t = CaseLights.PcNow;
        for (int i = 0; i < N; i++)
        {
            float pos = i / (float)(N - 1);
            Rgba col;
            if (look != null) { var k = look.At(pos, t); col = new Rgba(k.R, k.G, k.B); }
            else col = ChassisScene.RgbAt(pos, (float)(t * 0.15));
            float x = x0 + 8 + step * (i + 0.5f);
            bool lit = col.R + col.G + col.B > 0;
            if (lit) c.FillCircle(x, cy, d, col.Alpha(0.28f));
            c.FillCircle(x, cy, d / 2, lit ? col : Unlit);
        }
    }
}

/// <summary>Barra de matiz do vermelho ao azul (sem rosa e sem roxo): toque ou arraste para escolher a cor.</summary>
sealed class HueBarView : GraphicsView, IDrawable, IHudDrawable
{
    public event Action<float, bool>? Picked;
    float? _hue;
    bool _drag;
    static readonly Rgba Edge = new(25, 52, 72), White = new(255, 255, 255);

    public HueBarView()
    {
        Drawable = this;
        BackgroundColor = Colors.Transparent;
        HeightRequest = 46;
        StartInteraction += (_, e) => { _drag = true; Hold(true); Pick(e.Touches.FirstOrDefault().X, false); };
        DragInteraction += (_, e) => { if (_drag) Pick(e.Touches.FirstOrDefault().X, false); };
        EndInteraction += (_, e) => { if (_drag) { _drag = false; Hold(false); Pick(e.Touches.FirstOrDefault().X, true); } };
        CancelInteraction += (_, _) => { _drag = false; Hold(false); };
    }

    /// <summary>Cor atual: marca na barra se for uma cor pura entre o vermelho e o azul.</summary>
    public RgbColor Color
    {
        set
        {
            if (_drag) return;
            int max = Math.Max(value.R, Math.Max(value.G, value.B)), min = Math.Min(value.R, Math.Min(value.G, value.B));
            float? h = null;
            if (max > 0 && max - min >= 40)
            {
                float r = value.R / 255f, g = value.G / 255f, b = value.B / 255f, d = (max - min) / 255f;
                float hh = max == value.R ? 60 * (((g - b) / d) % 6) : max == value.G ? 60 * ((b - r) / d + 2) : 60 * ((r - g) / d + 4);
                if (hh < 0) hh += 360;
                h = hh > RgbLook.WaveMaxHue + 10 ? null : Math.Min(hh, RgbLook.WaveMaxHue);
            }
            if (h != _hue) { _hue = h; Invalidate(); }
        }
    }

    void Hold(bool on)
    {
#if ANDROID
        if (Handler?.PlatformView is Android.Views.View v) v.Parent?.RequestDisallowInterceptTouchEvent(on);
#endif
    }

    void Pick(float x, bool end)
    {
        float w = (float)Width;
        if (w <= 24) return;
        _hue = Math.Clamp((x - 12) / (w - 24), 0, 1) * RgbLook.WaveMaxHue;
        Invalidate();
        Picked?.Invoke(_hue.Value, end);
    }

    public void Draw(ICanvas canvas, RectF r) => Hud.Draw(canvas, r, this);

    void IHudDrawable.DrawHud(IHudCanvas c, RectF r)
    {
        float x0 = r.X + 12, w = r.Width - 24, y0 = r.Y + r.Height / 2 - 9, h = 18;
        const int n = 12;
        Span<float> quad = stackalloc float[8];
        for (int i = 0; i < n; i++)
        {
            float a = x0 + w * i / n, b = x0 + w * (i + 1) / n + 0.6f;
            var c0 = RgbColor.FromHue(i / (float)n * RgbLook.WaveMaxHue);
            var c1 = RgbColor.FromHue((i + 1) / (float)n * RgbLook.WaveMaxHue);
            quad[0] = a; quad[1] = y0; quad[2] = b; quad[3] = y0; quad[4] = b; quad[5] = y0 + h; quad[6] = a; quad[7] = y0 + h;
            c.FillPolyLinear(quad, a, y0, new Rgba(c0.R, c0.G, c0.B), b, y0, new Rgba(c1.R, c1.G, c1.B));
        }
        // Pontas arredondadas
        var first = RgbColor.FromHue(0);
        var last = RgbColor.FromHue(RgbLook.WaveMaxHue);
        c.FillCircle(x0, y0 + h / 2, h / 2, new Rgba(first.R, first.G, first.B));
        c.FillCircle(x0 + w, y0 + h / 2, h / 2, new Rgba(last.R, last.G, last.B));
        c.StrokeRound(x0 - h / 2, y0, w + h, h, h / 2, Edge, 1);
        if (_hue is float hv)
        {
            float x = x0 + w * hv / RgbLook.WaveMaxHue, cy = y0 + h / 2;
            var k = RgbColor.FromHue(hv);
            c.FillCircle(x, cy, 13, new Rgba(k.R, k.G, k.B));
            c.StrokeCircle(x, cy, 13, White, 2.5f);
        }
    }
}
