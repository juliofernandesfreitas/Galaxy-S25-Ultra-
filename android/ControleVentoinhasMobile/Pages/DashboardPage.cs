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
    readonly Grid _legend = new() { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Star) }, ColumnSpacing = 10, RowSpacing = 2 };
    readonly Mini _cpu = new("CPU", Ui.Cpu), _gpu = new("GPU", Ui.Gpu), _power = new("ENERGIA", Ui.Power);
    readonly Grid _profiles = new() { ColumnSpacing = 8, RowSpacing = 8 };
    readonly Button _pause;
    readonly Dictionary<string, Button> _profileButtons = new();
    List<string> _profileNames = new();
    string _legendKey = "";
    string? _pendingProfile;
    bool _busy;

    public DashboardPage() : base("Painel")
    {
        Body.Add(new UpdateCard());
        var head = new Grid { ColumnDefinitions = { new(GridLength.Auto), new(GridLength.Star) }, ColumnSpacing = 10 };
        head.Add(new Ellipse { WidthRequest = 12, HeightRequest = 12, Fill = Ui.Teal, VerticalOptions = LayoutOptions.Center }, 0, 0);
        head.Add(new Label { Text = "FLUXO TÉRMICO DO GABINETE", FontFamily = Ui.FontHudBold, FontSize = 16, CharacterSpacing = 1.2, TextColor = Ui.Text, MaxLines = 1, LineBreakMode = LineBreakMode.TailTruncation }, 1, 0);
        var sub = new Label { Text = "Caminho do ar · leituras reais", FontFamily = Ui.FontMono, FontSize = 11, TextColor = Ui.SubText, Margin = new Thickness(0, 2, 0, 4), MaxLines = 1, LineBreakMode = LineBreakMode.TailTruncation };

        Body.Add(new ContentView
        {
            Margin = new Thickness(0, 0, 0, 10),
            Content = Ui.Card(new VerticalStackLayout { Spacing = 0, Children = { head, sub, _chassis, _ssd, _legend } }, 8, Ui.Teal)
        });

        var minis = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Star), new(GridLength.Star) }, ColumnSpacing = 8 };
        minis.Add(_cpu.View, 0, 0);
        minis.Add(_gpu.View, 1, 0);
        minis.Add(_power.View, 2, 0);
        Body.Add(minis);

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
            _value.FormattedText = Ui.Big(value, unit, valueColor, 30);
            _bar.Progress = Math.Clamp((bar ?? 0) / 100.0, 0, 1);
            _foot.Text = foot.ToUpperInvariant();
        }
    }

    protected override void Render(StatusDto s)
    {
        _chassis.Update(s);
        var disk = s.Disks.FirstOrDefault();
        _ssd.Text = disk == null ? "" : disk.Name.ToUpperInvariant() + (disk.LifePercent is { } life ? $" · vida {life:0}%" : "");
        _ssd.IsVisible = disk != null;
        RenderLegend(s);

        var cpu = s.Temp("virtual:cpu")?.Value;
        var gpu = s.Temp("virtual:gpu")?.Value;
        var p = s.Perf;
        _cpu.Set(Ui.Temp(cpu), "°C", Ui.Heat(cpu) == Ui.Good ? Ui.Good : Ui.Heat(cpu), p?.CpuLoad, p?.CpuLoad is { } cl ? $"uso {cl:0}%" : "uso --");
        _gpu.Set(Ui.Temp(gpu), "°C", Ui.Heat(gpu), p?.GpuLoad, p?.GpuLoad is { } gl ? $"uso {gl:0}%" : "uso --");
        float? watts = p?.PcPowerW ?? (p?.CpuPowerW + p?.GpuPowerW);
        _power.Set(Ui.Num(watts), "W", Ui.Text, watts is { } w ? Math.Min(100, w / 4) : null, p?.PcPowerW != null ? "PC todo" : "CPU + GPU");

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

    void RenderLegend(StatusDto s)
    {
        // Admissão à esquerda; CPU, exaustão e GPU à direita (como na maquete)
        var fans = s.Fans.Select(f => (f, role: FanRoles.Of(f))).ToList();
        var left = fans.Where(x => x.role is "intake" or "other").ToList();
        var right = fans.Where(x => x.role is "cpu" or "exhaust" or "gpu").OrderBy(x => x.role == "cpu" ? 0 : x.role == "exhaust" ? 1 : 2).ToList();
        string key = string.Join("|", left.Select(x => x.f.Id)) + "#" + string.Join("|", right.Select(x => x.f.Id));
        int rows = Math.Max(left.Count, right.Count);
        if (key != _legendKey)
        {
            _legendKey = key;
            _legend.Clear();
            _legend.RowDefinitions.Clear();
            for (int i = 0; i < rows; i++) _legend.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            for (int i = 0; i < left.Count; i++) _legend.Add(LegendLabel(), 0, i);
            for (int i = 0; i < right.Count; i++) _legend.Add(LegendLabel(), 1, i);
        }
        int k = 0;
        foreach (var (f, _) in left.Concat(right))
        {
            if (k >= _legend.Count) break;
            var lbl = (Label)_legend[k++];
            var color = FanRoles.ColorOf(f);
            lbl.FormattedText = new FormattedString
            {
                Spans =
                {
                    new Span { Text = "● ", TextColor = color },
                    new Span { Text = ShortName(f) + " ", TextColor = color },
                    new Span { Text = f.Rpm is { } r ? $"{r:0}" : "--", TextColor = Ui.Text, FontFamily = Ui.FontMonoBold },
                    new Span { Text = " rpm", TextColor = Ui.SubText },
                }
            };
        }
    }

    static Label LegendLabel() => new() { FontFamily = Ui.FontMono, FontSize = 12, MaxLines = 1, LineBreakMode = LineBreakMode.TailTruncation, Margin = new Thickness(0, 1) };

    /// <summary>Nome curto para caber em meia linha ("Placa de vídeo" vira "GPU").</summary>
    static string ShortName(FanDto f)
    {
        string n = f.Name.Trim();
        if (f.IsGpu || n.StartsWith("Placa de v", StringComparison.OrdinalIgnoreCase)) return "GPU";
        if (n.Equals("CPU Fan", StringComparison.OrdinalIgnoreCase) || n.Equals("CPU_FAN", StringComparison.OrdinalIgnoreCase)) return "CPU";
        n = n.Replace("Fan ", "", StringComparison.OrdinalIgnoreCase).Replace(" Fan", "", StringComparison.OrdinalIgnoreCase);
        return n.Length > 12 ? n[..12] : n;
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
