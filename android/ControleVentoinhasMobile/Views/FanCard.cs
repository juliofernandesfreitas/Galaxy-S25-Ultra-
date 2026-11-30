using ControleVentoinhasMobile.Services;
using Microsoft.Maui.Controls.Shapes;

namespace ControleVentoinhasMobile.Views;

/// <summary>Cartão de uma ventoinha. Com controles: botões Auto/Manual/Curva e controle deslizante do Manual.</summary>
public sealed class FanCard : ContentView
{
    public string FanId { get; }
    readonly bool _controls;
    readonly View _card;
    readonly Border _alertFrame;
    readonly BoxView _stripe;
    readonly Label _name, _rpm, _status, _percent;
    readonly ProgressBar _bar;
    readonly Dictionary<string, Button> _modeButtons = new();
    readonly Grid? _manualRow;
    readonly Slider? _slider;
    readonly Label? _sliderValue;
    bool _dragging, _busy;
    string? _pendingMode;
    DateTime _ignoreUntil;
    FanDto? _fan;
    string? _rpmText;

    /// <summary>Espaço embaixo dos controles (o editor de curva da aba Ventoinhas).</summary>
    public ContentView Extra { get; } = new();
    /// <summary>Modo mostrado nos botões mudou (inclui o clique antes de o PC confirmar).</summary>
    public event Action<string>? ModeShown;
    public FanDto? Fan => _fan;

    public FanCard(FanDto fan, bool withControls)
    {
        FanId = fan.Id;
        _controls = withControls;

        _stripe = new BoxView { WidthRequest = 3, CornerRadius = 2, Color = Ui.Accent, Margin = new Thickness(0, 2, 12, 2) };
        _name = Ui.Bold(size: 18);
        _name.LineBreakMode = LineBreakMode.TailTruncation;
        _rpm = new Label { FontFamily = Ui.FontMonoBold, FontSize = 20, HorizontalTextAlignment = TextAlignment.End };
        _status = Ui.Sub();
        _percent = Ui.Sub(size: 14);
        _percent.HorizontalTextAlignment = TextAlignment.End;
        _bar = Ui.Meter(Ui.Accent);
        _bar.Margin = new Thickness(0, 8, 0, 0);

        var top = new Grid
        {
            ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) },
            RowDefinitions = { new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Auto) },
            ColumnSpacing = 8
        };
        top.Add(_name, 0, 0);
        top.Add(_rpm, 1, 0);
        top.Add(_status, 0, 1);
        top.Add(_percent, 1, 1);
        top.Add(_bar, 0, 2);
        Grid.SetColumnSpan(_bar, 2);

        var body = new VerticalStackLayout { Spacing = 0 };
        body.Add(top);

        if (withControls)
        {
            var seg = new Grid
            {
                ColumnDefinitions = { new(GridLength.Star), new(GridLength.Star), new(GridLength.Star) },
                ColumnSpacing = 4,
                Padding = 3,
                BackgroundColor = Ui.Surface2,
                Margin = new Thickness(0, 12, 0, 0),
            };
            var segBorder = new Border
            {
                StrokeThickness = 0, StrokeShape = new RoundRectangle { CornerRadius = 4 },
                BackgroundColor = Ui.Surface2, Content = seg, Margin = new Thickness(0, 12, 0, 0)
            };
            seg.Margin = 0;
            int col = 0;
            foreach (var m in FanModes.All)
            {
                var b = new Button
                {
                    Text = m.ToUpperInvariant(),
                    FontSize = 14, CornerRadius = 3, FontFamily = Ui.FontHud, CharacterSpacing = 0.8, Padding = new Thickness(4, 0), MinimumHeightRequest = 36, HeightRequest = 36,
                    BackgroundColor = Colors.Transparent, TextColor = Ui.SubText
                };
                string mode = m;
                b.Clicked += async (_, _) => await ChangeModeAsync(mode, mode == FanModes.Manual ? (float?)(_slider?.Value ?? _fan?.ManualPercent) : null);
                _modeButtons[m] = b;
                seg.Add(b, col++, 0);
            }
            body.Add(segBorder);

            _slider = new Slider { Minimum = 0, Maximum = 100, VerticalOptions = LayoutOptions.Center };
            _sliderValue = Ui.Bold(size: 16);
            _sliderValue.WidthRequest = 52;
            _sliderValue.HorizontalTextAlignment = TextAlignment.End;
            _sliderValue.VerticalOptions = LayoutOptions.Center;
            _slider.ValueChanged += (_, e) => _sliderValue.Text = $"{e.NewValue:0}%";
            _slider.DragStarted += (_, _) => _dragging = true;
            _slider.DragCompleted += async (_, _) =>
            {
                _dragging = false;
                await ChangeModeAsync(FanModes.Manual, (float)Math.Round(_slider.Value));
            };
            _manualRow = new Grid
            {
                ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto) },
                Margin = new Thickness(0, 10, 0, 0),
                IsVisible = false
            };
            _manualRow.Add(_slider, 0, 0);
            _manualRow.Add(_sliderValue, 1, 0);
            body.Add(_manualRow);
            body.Add(Extra);
        }

        var row = new Grid { ColumnDefinitions = { new(GridLength.Auto), new(GridLength.Star) } };
        row.Add(_stripe, 0, 0);
        row.Add(body, 1, 0);

        _card = Ui.Card(row, padding: 14);
        _alertFrame = new Border
        {
            StrokeThickness = 0, BackgroundColor = Colors.Transparent, Padding = 0, Content = _card,
            StrokeShape = new RoundRectangle { CornerRadius = 4 }, Margin = new Thickness(0, 0, 0, 10)
        };
        Content = _alertFrame;
        Update(fan);
    }

    public void Update(FanDto fan)
    {
        _fan = fan;
        _name.Text = fan.Name;
        string rpm = fan.Rpm is { } r ? $"{r:0}" : "--";
        if (rpm != _rpmText) // só refaz o texto (e o layout) quando o número muda
        {
            _rpmText = rpm;
            _rpm.FormattedText = new FormattedString
            {
                Spans =
                {
                    new Span { Text = rpm, FontFamily = Ui.FontMonoBold, FontSize = 20, TextColor = Ui.Text },
                    new Span { Text = " RPM", FontSize = 13, FontFamily = Ui.FontHud, TextColor = Ui.SubText }
                }
            };
        }
        _status.Text = fan.Status;
        _percent.Text = fan.Applied is { } a ? $"{a:0}%" : "BIOS";
        _bar.SetSmooth((fan.Applied ?? 0) / 100.0);

        var roleColor = FanRoles.ColorOf(fan);
        _stripe.Color = fan.Alert ? Ui.Danger : roleColor;
        _bar.ProgressColor = roleColor;
        _alertFrame.Stroke = fan.Alert ? Ui.Danger : Colors.Transparent;
        _alertFrame.StrokeThickness = fan.Alert ? 2 : 0;

        if (!_controls) return;
        if (_busy || DateTime.UtcNow < _ignoreUntil) return; // não pisca enquanto o comando vai ao PC
        ShowMode(fan.Mode);
        if (!_dragging && _slider != null) _slider.Value = fan.ManualPercent;
        if (_sliderValue != null && _slider != null) _sliderValue.Text = $"{_slider.Value:0}%";
    }

    void ShowMode(string mode)
    {
        foreach (var (m, b) in _modeButtons)
        {
            bool on = m == mode;
            b.BackgroundColor = on ? Ui.Accent : Colors.Transparent;
            b.TextColor = on ? Ui.OnAccent : Ui.SubText;
            b.FontFamily = on ? Ui.FontHudBold : Ui.FontHud;
        }
        if (_manualRow != null) _manualRow.IsVisible = mode == FanModes.Manual;
        ModeShown?.Invoke(mode);
    }

    async Task ChangeModeAsync(string mode, float? percent)
    {
        if (_busy) return;
        _busy = true;
        _pendingMode = mode;
        ShowMode(mode);
        try
        {
            await LiveService.Instance.SetFanModeAsync(FanId, mode, percent);
            _ignoreUntil = DateTime.UtcNow.AddSeconds(1.5);
        }
        catch (ApiException ex) when (ex.Unauthorized) { }
        catch (Exception ex)
        {
            await Ui.Toast(ex.Message);
        }
        finally
        {
            _busy = false;
            _pendingMode = null;
            if (_fan != null && DateTime.UtcNow >= _ignoreUntil) ShowMode(_fan.Mode);
        }
    }
}
