using ControleVentoinhasMobile.Services;
using ControleVentoinhasMobile.Views;

namespace ControleVentoinhasMobile.Pages;

/// <summary>
/// Modo jogo: o celular vira um painel ao lado do PC. FPS grande, medidores de temperatura e uso
/// de CPU/GPU, consumo e troca de perfil com um toque. Mantém a tela ligada e pede atualização rápida.
/// </summary>
public sealed class GamePage : LivePage
{
    readonly Label _fps = new() { HorizontalTextAlignment = TextAlignment.Center };
    readonly Label _fpsInfo = new() { HorizontalTextAlignment = TextAlignment.Center, TextColor = Ui.SubText, FontFamily = Ui.FontHud, FontSize = 15, CharacterSpacing = 1 };
    readonly ArcGauge _cpuTemp, _gpuTemp, _cpuLoad, _gpuLoad;
    readonly Grid _gauges = new() { ColumnSpacing = 8, RowSpacing = 8 };
    readonly Label _extra = new() { FontFamily = Ui.FontMono, FontSize = 13, TextColor = Ui.SubText, HorizontalTextAlignment = TextAlignment.Center };
    readonly HorizontalStackLayout _profiles = new() { Spacing = 8 };
    readonly Dictionary<string, Button> _profileButtons = new();
    readonly Button _full = Ui.Outline("⛶  Tela cheia");
    List<string> _names = new();
    string? _pending;
    bool _busy, _fullScreen, _wide;
    double _gaugeSize;

    public GamePage() : base("Modo jogo")
    {
        _gaugeSize = 160;
        _cpuTemp = new ArcGauge(_gaugeSize);
        _gpuTemp = new ArcGauge(_gaugeSize);
        _cpuLoad = new ArcGauge(_gaugeSize);
        _gpuLoad = new ArcGauge(_gaugeSize);
        LayoutGauges(false);

        _full.Margin = new Thickness(0, 12, 0, 0);
        _full.Clicked += (_, _) => SetFullScreen(!_fullScreen);

        Body.Add(Ui.Card(new VerticalStackLayout
        {
            Spacing = 0,
            Children = { Ui.Caption("FPS", Ui.Fps), _fps, _fpsInfo }
        }, 12, Ui.Fps));
        Body.Add(new BoxView { HeightRequest = 10, Color = Colors.Transparent });
        Body.Add(_gauges);
        Body.Add(new BoxView { HeightRequest = 6, Color = Colors.Transparent });
        Body.Add(_extra);
        Body.Add(Ui.Section("Perfil · um toque"));
        Body.Add(new ScrollView { Orientation = ScrollOrientation.Horizontal, Content = _profiles, HorizontalScrollBarVisibility = ScrollBarVisibility.Never });
        Body.Add(_full);
        Body.Add(Ui.Sub("A tela fica ligada enquanto o modo jogo está aberto. O FPS aparece para jogos DirectX (9 a 12) em primeira tela no PC.", 13));

        SizeChanged += (_, _) =>
        {
            if (Width <= 0) return;
            bool wide = Width > Height;
            double size = wide ? Math.Min((Width - 32 - 24) / 4, Height * 0.45) : Math.Min((Width - 32 - 8) / 2, 220);
            if (wide != _wide || Math.Abs(size - _gaugeSize) > 2)
            {
                _wide = wide; _gaugeSize = size;
                foreach (var g in new[] { _cpuTemp, _gpuTemp, _cpuLoad, _gpuLoad }) g.Resize(size);
                LayoutGauges(wide);
            }
        };
    }

    void LayoutGauges(bool wide)
    {
        _gauges.Clear();
        _gauges.ColumnDefinitions.Clear();
        _gauges.RowDefinitions.Clear();
        int cols = wide ? 4 : 2;
        for (int i = 0; i < cols; i++) _gauges.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
        var all = new View[] { _cpuTemp, _gpuTemp, _cpuLoad, _gpuLoad };
        for (int i = 0; i < all.Length; i++)
        {
            if (i % cols == 0) _gauges.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var cell = Ui.Card(all[i], 4);
            _gauges.Add(cell, i % cols, i / cols);
        }
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        LiveService.Instance.FastUpdates = true;
        DeviceDisplay.Current.KeepScreenOn = true;
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        LiveService.Instance.FastUpdates = false;
        DeviceDisplay.Current.KeepScreenOn = ConnectionStore.KeepScreenOn;
        if (_fullScreen) SetFullScreen(false);
    }

    protected override bool OnBackButtonPressed()
    {
        if (_fullScreen) { SetFullScreen(false); return true; }
        return base.OnBackButtonPressed();
    }

    void SetFullScreen(bool on)
    {
        _fullScreen = on;
        Shell.SetTabBarIsVisible(this, !on);
        Shell.SetNavBarIsVisible(this, !on);
        _full.Text = on ? "✕  SAIR DA TELA CHEIA" : "⛶  TELA CHEIA";
#if ANDROID
        try
        {
            var window = Platform.CurrentActivity?.Window;
            if (window != null)
            {
                var controller = AndroidX.Core.View.WindowCompat.GetInsetsController(window, window.DecorView);
                var bars = AndroidX.Core.View.WindowInsetsCompat.Type.SystemBars();
                if (controller == null) return;
                if (on)
                {
                    controller.Hide(bars);
                    controller.SystemBarsBehavior = AndroidX.Core.View.WindowInsetsControllerCompat.BehaviorShowTransientBarsBySwipe;
                }
                else controller.Show(bars);
            }
        }
        catch { }
#endif
    }

    protected override void Render(StatusDto s)
    {
        var p = s.Perf;
        bool hasFps = p?.Fps is > 0;
        _fps.FormattedText = Ui.Big(hasFps ? $"{p!.Fps:0}" : "--", "", hasFps ? Ui.Fps : Ui.SubText, _wide ? 56 : 72);
        _fpsInfo.Text = hasFps
            ? $"{(p!.FpsApp is { Length: > 0 } app ? app.ToUpperInvariant() + " · " : "")}{(p.FrameTimeMs is { } ft ? $"{ft:0.0} ms" : "")}"
            : p == null ? "ATUALIZE O PROGRAMA DO PC PARA VER FPS E USO" : "NENHUM JOGO NA TELA DO PC";

        float? ct = s.Temp("virtual:cpu")?.Value, gt = s.Temp("virtual:gpu")?.Value;
        _cpuTemp.Set(ct, 100, Ui.Temp(ct), "°C", "CPU temp", Ui.Heat(ct));
        _gpuTemp.Set(gt, 100, Ui.Temp(gt), "°C", "GPU temp", Ui.Heat(gt));
        _cpuLoad.Set(p?.CpuLoad, 100, Ui.Num(p?.CpuLoad), "%", "CPU uso", p?.CpuLoad is null ? Ui.SubText : Ui.Cpu);
        _gpuLoad.Set(p?.GpuLoad, 100, Ui.Num(p?.GpuLoad), "%", "GPU uso", p?.GpuLoad is null ? Ui.SubText : Ui.Gpu);

        var parts = new List<string>();
        if (p?.RamLoad is { } ram) parts.Add($"RAM {ram:0}%");
        if (p?.CpuClockMhz is { } cc) parts.Add($"CPU {cc / 1000:0.00} GHz");
        if (p?.GpuClockMhz is { } gc) parts.Add($"GPU {gc:0} MHz");
        if (p?.CpuPowerW is { } cw) parts.Add($"CPU {cw:0} W");
        if (p?.GpuPowerW is { } gw) parts.Add($"GPU {gw:0} W");
        if (p?.PcPowerW is { } pw) parts.Add($"PC ~{pw:0} W");
        _extra.Text = string.Join("   ·   ", parts);
        _extra.IsVisible = parts.Count > 0;

        if (!s.Profiles.SequenceEqual(_names))
        {
            _names = s.Profiles.ToList();
            _profiles.Clear();
            _profileButtons.Clear();
            foreach (var name in s.Profiles)
            {
                var b = Ui.ProfileTile(name.StartsWith("BIOS", StringComparison.OrdinalIgnoreCase) ? "BIOS" : name);
                b.WidthRequest = 128;
                string n = name;
                b.Clicked += async (_, _) => await SetProfileAsync(n);
                _profileButtons[name] = b;
                _profiles.Add(b);
            }
        }
        string active = _pending ?? s.ActiveProfile;
        foreach (var (n, b) in _profileButtons) Ui.StyleTile(b, n == active);
    }

    async Task SetProfileAsync(string name)
    {
        if (_busy) return;
        _busy = true;
        _pending = name;
        foreach (var (n, b) in _profileButtons) Ui.StyleTile(b, n == name);
        try { HapticFeedback.Default.Perform(HapticFeedbackType.Click); } catch { }
        try { await LiveService.Instance.SetProfileAsync(name); }
        catch (ApiException ex) when (ex.Unauthorized) { }
        catch (Exception ex) { await Ui.Toast(ex.Message); }
        finally
        {
            _busy = false;
            _pending = null;
            if (LiveService.Instance.Status is { } s) Render(s);
        }
    }
}
