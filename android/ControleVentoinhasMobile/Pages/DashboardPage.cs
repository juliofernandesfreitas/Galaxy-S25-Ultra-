using ControleVentoinhas;
using Microsoft.Maui.Controls.Shapes;
using ControleVentoinhasMobile.Services;
using ControleVentoinhasMobile.Views;

namespace ControleVentoinhasMobile.Pages;

/// <summary>
/// Painel (cabe numa tela): fluxo térmico do gabinete animado, RPM de cada ventoinha,
/// CPU/GPU/energia, troca rápida de perfil, pausar e modo jogo.
/// </summary>
public sealed class DashboardPage : LivePage
{
    readonly ChassisView _chassis = new();
    readonly Label _ssd = new() { FontFamily = Ui.FontMono, FontSize = 11, TextColor = Ui.SubText, HorizontalTextAlignment = TextAlignment.Center, Margin = new Thickness(0, 2, 0, 6), MaxLines = 1, LineBreakMode = LineBreakMode.TailTruncation };
    readonly HorizontalStackLayout _views = new() { Spacing = 6, Margin = new Thickness(0, 2, 0, 4) };
    readonly Mini _cpu = new("CPU", Ui.Cpu), _gpu = new("GPU", Ui.Gpu), _power = new("ENERGIA", Ui.Power);
    // Clima lá fora (PC 3.12.0+): temperatura de Santa Luzia e quanto as curvas subiram
    readonly ContentView _climaBox = new() { Margin = new Thickness(0, 8, 0, 0), IsVisible = false };
    readonly Label _climaTitle = Ui.Caption("LÁ FORA", Ui.Accent);
    readonly Label _climaTemp = new() { LineBreakMode = LineBreakMode.NoWrap };
    readonly Label _climaFoot = new() { FontFamily = Ui.FontBody, FontSize = 13, TextColor = Ui.SubText, MaxLines = 2, LineBreakMode = LineBreakMode.TailTruncation };
    readonly Label _climaBoost = new() { FontFamily = Ui.FontHudBold, FontSize = 14, CharacterSpacing = 1.2, HorizontalTextAlignment = TextAlignment.Center, VerticalTextAlignment = TextAlignment.Center };
    readonly Border _climaChip;
    string _climaKey = "";
    readonly Grid _profiles = new() { ColumnSpacing = 8, RowSpacing = 8 };
    readonly Button _pause;
    readonly Dictionary<string, Button> _profileButtons = new();
    List<string> _profileNames = new();
    string? _pendingProfile;
    bool _busy;

    public DashboardPage() : base("Painel")
    {
        Body.Add(new UpdateCard());
        var head = new Grid { ColumnDefinitions = { new(GridLength.Auto), new(GridLength.Star) }, ColumnSpacing = 10 };
        head.Add(new Ellipse { WidthRequest = 12, HeightRequest = 12, Fill = Ui.Teal, VerticalOptions = LayoutOptions.Center }, 0, 0);
        head.Add(new Label { Text = "FLUXO TÉRMICO DO GABINETE", FontFamily = Ui.FontHudBold, FontSize = 16, CharacterSpacing = 1.2, TextColor = Ui.Text, MaxLines = 1, LineBreakMode = LineBreakMode.TailTruncation }, 1, 0);
        var sub = new Label { Text = "Visto pela janela · estimativa com os dados das ventoinhas", FontFamily = Ui.FontMono, FontSize = 11, TextColor = Ui.SubText, Margin = new Thickness(0, 2, 0, 4), MaxLines = 1, LineBreakMode = LineBreakMode.TailTruncation };

        Body.Add(new ContentView
        {
            Margin = new Thickness(0, 0, 0, 10),
            Content = Ui.Card(new VerticalStackLayout { Spacing = 0, Children = { head, sub, new ScrollView { Orientation = ScrollOrientation.Horizontal, HorizontalScrollBarVisibility = ScrollBarVisibility.Never, Content = _views }, _chassis, _ssd } }, 8, Ui.Teal)
        });

        BuildViewChips();

        var minis = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Star), new(GridLength.Star) }, ColumnSpacing = 8 };
        minis.Add(_cpu.View, 0, 0);
        minis.Add(_gpu.View, 1, 0);
        minis.Add(_power.View, 2, 0);
        Body.Add(minis);

        _climaChip = new Border
        {
            StrokeThickness = 1, StrokeShape = new RoundRectangle { CornerRadius = 4 }, Padding = new Thickness(10, 6),
            VerticalOptions = LayoutOptions.Center, Content = _climaBoost,
        };
        var climaGrid = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto) }, ColumnSpacing = 10 };
        climaGrid.Add(new VerticalStackLayout { Spacing = 0, Children = { _climaTitle, _climaTemp, _climaFoot } }, 0, 0);
        climaGrid.Add(_climaChip, 1, 0);
        _climaBox.Content = Ui.Card(climaGrid, 12, Ui.Accent);
        _climaBox.GestureRecognizers.Add(new TapGestureRecognizer { Command = new Command(async () => await Shell.Current.GoToAsync("config")) });
        Body.Add(_climaBox);

        Body.Add(Ui.Section("Perfil · troca rápida"));
        Body.Add(_profiles);

        _pause = Ui.Outline("❚❚  Pausar");
        _pause.HeightRequest = 56;
        _pause.FontSize = 17;
        _pause.Clicked += async (_, _) => await TogglePauseAsync();
        var game = new Button
        {
            Text = "🎮  MODO JOGO", FontFamily = Ui.FontHudBold, FontSize = 17, CharacterSpacing = 2.5, CornerRadius = 4, HeightRequest = 56,
            BackgroundColor = Ui.Accent, TextColor = Ui.OnAccent,
        };
        game.Clicked += async (_, _) => await Shell.Current.GoToAsync("jogo");
        var actions = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Star) }, ColumnSpacing = 10, Margin = new Thickness(0, 10, 0, 0) };
        actions.Add(_pause, 0, 0);
        actions.Add(game, 1, 0);
        Body.Add(actions);
    }

    /// <summary>Mini cartão "CPU 66°C / uso 34%".</summary>
    sealed class Mini
    {
        public readonly View View;
        readonly Label _value = new() { LineBreakMode = LineBreakMode.NoWrap };
        readonly Label _foot = new() { FontFamily = Ui.FontBody, FontSize = 13, TextColor = Ui.SubText };
        readonly ProgressBar _bar;
        readonly Color _color;

        public Mini(string title, Color color)
        {
            _color = color;
            _bar = Ui.Meter(color);
            View = Ui.Card(new VerticalStackLayout { Spacing = 0, Children = { Ui.Caption(title, color), _value, _bar, _foot } }, 12, color);
        }

        public void Set(string value, string unit, Color valueColor, float? bar, string foot)
        {
            Ui.SetBig(_value, value, unit, valueColor, 30);
            _bar.SetSmooth((bar ?? 0) / 100.0);
            _foot.Text = foot.ToUpperInvariant();
        }
    }

    protected override void Render(StatusDto s)
    {
        _chassis.Update(s);
        var disk = s.Disks.FirstOrDefault();
        _ssd.Text = disk == null ? "" : disk.Name.ToUpperInvariant() + (disk.LifePercent is { } life ? $" · vida {life:0}%" : "");
        _ssd.IsVisible = disk != null;

        var cpu = s.Temp("virtual:cpu")?.Value;
        var gpu = s.Temp("virtual:gpu")?.Value;
        var p = s.Perf;
        _cpu.Set(Ui.Temp(cpu), "°C", Ui.Heat(cpu) == Ui.Good ? Ui.Good : Ui.Heat(cpu), p?.CpuLoad, p?.CpuLoad is { } cl ? $"uso {cl:0}%" : "uso --");
        _gpu.Set(Ui.Temp(gpu), "°C", Ui.Heat(gpu), p?.GpuLoad, p?.GpuLoad is { } gl ? $"uso {gl:0}%" : "uso --");
        float? watts = p?.PcPowerW ?? (p?.CpuPowerW + p?.GpuPowerW);
        _power.Set(Ui.Num(watts), "W", Ui.Text, watts is { } w ? Math.Min(100, w / 4) : null, p?.PcPowerW != null ? "PC todo" : "CPU + GPU");

        Clima(s.Clima);

        // Perfis: até 4 por linha
        if (!s.Profiles.SequenceEqual(_profileNames))
        {
            _profileNames = s.Profiles.ToList();
            _profiles.Clear();
            _profiles.RowDefinitions.Clear();
            _profiles.ColumnDefinitions.Clear();
            _profileButtons.Clear();
            int cols = Math.Clamp(s.Profiles.Count, 1, 4);
            for (int c = 0; c < cols; c++) _profiles.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
            for (int i = 0; i < s.Profiles.Count; i++)
            {
                if (i % cols == 0) _profiles.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
                string name = s.Profiles[i];
                var b = Ui.ProfileTile(name.StartsWith("BIOS", StringComparison.OrdinalIgnoreCase) ? "BIOS" : name);
                b.FontSize = 12.5;
                b.CharacterSpacing = 0.3;
                b.HeightRequest = 56;
                b.Padding = new Thickness(2, 2);
                b.Clicked += async (_, _) => await SetProfileAsync(name);
                _profileButtons[name] = b;
                _profiles.Add(b, i % cols, i / cols);
            }
        }
        string active = _pendingProfile ?? s.ActiveProfile;
        foreach (var (name, b) in _profileButtons) Ui.StyleTile(b, name == active);

        _pause.Text = s.Paused ? "▶  RETOMAR" : "❚❚  PAUSAR";
        _pause.BorderColor = s.Paused ? Ui.Warn : Ui.HudBorder;
        _pause.TextColor = s.Paused ? Ui.Warn : Ui.Text;
    }

    /// <summary>Cartão do clima: só refaz quando algo muda (cada troca mede a tela de novo).</summary>
    void Clima(ClimaDto? c)
    {
        bool show = c is { Enabled: true };
        _climaBox.IsVisible = show;
        if (!show) return;
        string key = $"{c!.Temp}|{c.Boost}|{c.Hot}|{c.Description}|{c.TodayMax}|{c.Error}|{c.AdjustCurves}";
        if (key == _climaKey) return;
        _climaKey = key;
        _climaTitle.Text = $"LÁ FORA · {c.CityShort.ToUpperInvariant()}";
        Color tint = c.Boost > 0 ? Ui.Orange : c.Hot ? Ui.Yellow : Ui.Accent;
        if (c.Temp is float t)
        {
            Ui.SetBig(_climaTemp, $"{t:0}", "°C", tint, 30);
            _climaFoot.Text = (c.Description ?? "") + (c.TodayMax is float mx ? $" · máx {mx:0}°" : "") + (c.Humidity is float h ? $" · {h:0}% umidade" : "");
        }
        else
        {
            Ui.SetBig(_climaTemp, "--", "°C", Ui.SubText, 30);
            _climaFoot.Text = c.Error ?? "Buscando o clima…";
        }
        _climaBoost.Text = c.Boost > 0 ? $"CURVAS\n+{c.Boost:0}%" : c.AdjustCurves ? "CURVAS\nNORMAIS" : "REFORÇO\nDESLIGADO";
        Color chip = c.Boost > 0 ? Ui.Orange : c.AdjustCurves ? Ui.Teal : Ui.Slate;
        _climaBoost.TextColor = chip;
        _climaChip.Stroke = chip.WithAlpha(0.6f);
        _climaChip.BackgroundColor = chip.WithAlpha(0.12f);
    }

    /// <summary>Variações do desenho: fluxo de ar, mapa térmico, pressão e CFM.</summary>
    void BuildViewChips()
    {
        _views.Clear();
        for (int i = 0; i < ChassisScene.ViewNames.Length; i++)
        {
            int idx = i;
            var b = Ui.Chip(ChassisScene.ViewShort[i], i == _chassis.View);
            b.FontSize = 12.5;
            b.Padding = new Thickness(10, 4);
            b.MinimumHeightRequest = 34;
            b.Margin = new Thickness(0);
            b.Clicked += (_, _) =>
            {
                _chassis.View = idx;
                try { HapticFeedback.Default.Perform(HapticFeedbackType.Click); } catch { }
                for (int k = 0; k < _views.Count; k++) Ui.StyleChip((Button)_views[k], k == idx);
            };
            _views.Add(b);
        }
    }

    async Task SetProfileAsync(string name)
    {
        if (_busy) return;
        _busy = true;
        _pendingProfile = name;
        foreach (var (n, b) in _profileButtons) Ui.StyleTile(b, n == name);
        try { HapticFeedback.Default.Perform(HapticFeedbackType.Click); } catch { }
        try { await LiveService.Instance.SetProfileAsync(name); }
        catch (ApiException ex) when (ex.Unauthorized) { }
        catch (Exception ex) { await Ui.Toast(ex.Message); }
        finally
        {
            _busy = false;
            _pendingProfile = null;
            if (LiveService.Instance.Status is { } s) Render(s);
        }
    }

    async Task TogglePauseAsync()
    {
        var s = LiveService.Instance.Status;
        if (s == null || _busy) return;
        _busy = true;
        try { await LiveService.Instance.SetPauseAsync(!s.Paused); }
        catch (ApiException ex) when (ex.Unauthorized) { }
        catch (Exception ex) { await Ui.Toast(ex.Message); }
        finally { _busy = false; }
    }
}
