using ControleVentoinhasMobile.Services;
using ControleVentoinhasMobile.Views;

namespace ControleVentoinhasMobile.Pages;

/// <summary>Painel: CPU/GPU (temperatura e uso), troca rápida de perfil, ventoinhas, discos e pausar.</summary>
public sealed class DashboardPage : LivePage
{
    readonly Label _cpu = new(), _gpu = new();
    readonly Label _cpuLoad = Ui.Sub(), _gpuLoad = Ui.Sub();
    readonly ProgressBar _cpuBar = Ui.Meter(Ui.Cpu), _gpuBar = Ui.Meter(Ui.Gpu);
    readonly Grid _profiles = new() { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Star) }, ColumnSpacing = 10, RowSpacing = 10 };
    readonly VerticalStackLayout _fans = new();
    readonly Dictionary<string, FanCard> _fanCards = new();
    readonly VerticalStackLayout _temps = new() { Spacing = 0 };
    readonly VerticalStackLayout _disks = new() { Spacing = 0 };
    readonly View _disksSection;
    readonly View _disksCard;
    readonly Button _pause = Ui.Outline("❚❚  Pausar (devolver à BIOS)");
    readonly Dictionary<string, Button> _profileButtons = new();
    List<string> _profileNames = new();
    string? _pendingProfile;
    bool _busy;

    public DashboardPage() : base("Painel")
    {
        var temps = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Star) }, ColumnSpacing = 10 };
        temps.Add(Ui.Card(new VerticalStackLayout { Children = { Ui.Caption("CPU", Ui.Cpu), _cpu, _cpuLoad, _cpuBar } }, 14, Ui.Cpu), 0, 0);
        temps.Add(Ui.Card(new VerticalStackLayout { Children = { Ui.Caption("GPU", Ui.Gpu), _gpu, _gpuLoad, _gpuBar } }, 14, Ui.Gpu), 1, 0);

        var game = new Button { Text = "🎮  MODO JOGO", FontFamily = Ui.FontHudBold, CharacterSpacing = 2, CornerRadius = 4, HeightRequest = 52, Margin = new Thickness(0, 12, 0, 0) };
        game.Clicked += async (_, _) => await Shell.Current.GoToAsync("//jogo");

        _pause.Margin = new Thickness(0, 10, 0, 0);
        _pause.Clicked += async (_, _) => await TogglePauseAsync();

        _disksSection = Ui.Section("Discos", Ui.Ram);
        _disksCard = Ui.Card(_disks, 12);
        _disksSection.IsVisible = _disksCard.IsVisible = false;

        Body.Add(temps);
        Body.Add(game);
        Body.Add(Ui.Section("Perfil · troca rápida"));
        Body.Add(_profiles);
        Body.Add(_pause);
        Body.Add(Ui.Section("Ventoinhas"));
        Body.Add(_fans);
        Body.Add(Ui.Section("Temperaturas"));
        Body.Add(Ui.Card(_temps, 12));
        Body.Add(_disksSection);
        Body.Add(_disksCard);
    }

    protected override void Render(StatusDto s)
    {
        var cpu = s.Temp("virtual:cpu")?.Value;
        var gpu = s.Temp("virtual:gpu")?.Value;
        _cpu.FormattedText = Ui.Big(Ui.Temp(cpu), " °C", Ui.Heat(cpu));
        _gpu.FormattedText = Ui.Big(Ui.Temp(gpu), " °C", Ui.Heat(gpu));
        _cpuLoad.Text = s.Perf?.CpuLoad is { } cl ? $"USO {cl:0}%" : "USO --";
        _gpuLoad.Text = s.Perf?.GpuLoad is { } gl ? $"USO {gl:0}%" : "USO --";
        _cpuBar.Progress = (s.Perf?.CpuLoad ?? 0) / 100.0;
        _gpuBar.Progress = (s.Perf?.GpuLoad ?? 0) / 100.0;

        // Perfis: botões grandes 2 por linha
        if (!s.Profiles.SequenceEqual(_profileNames))
        {
            _profileNames = s.Profiles.ToList();
            _profiles.Clear();
            _profiles.RowDefinitions.Clear();
            _profileButtons.Clear();
            for (int i = 0; i < s.Profiles.Count; i++)
            {
                if (i % 2 == 0) _profiles.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
                string name = s.Profiles[i];
                var b = Ui.ProfileTile(name);
                b.Clicked += async (_, _) => await SetProfileAsync(name);
                _profileButtons[name] = b;
                _profiles.Add(b, i % 2, i / 2);
            }
        }
        string active = _pendingProfile ?? s.ActiveProfile;
        foreach (var (name, b) in _profileButtons) Ui.StyleTile(b, name == active);

        SyncFans(_fans, _fanCards, s.Fans, withControls: false);

        _pause.Text = s.Paused ? "▶  RETOMAR CONTROLE" : "❚❚  PAUSAR (DEVOLVER À BIOS)";
        _pause.BorderColor = s.Paused ? Ui.Warn : Ui.HudBorder;
        _pause.TextColor = s.Paused ? Ui.Warn : Ui.Text;

        SyncRows(_temps, s.Temps.Select(t => (t.Label, t.Value is { } v ? $"{v:0.0} °C" : "--", Ui.Heat(t.Value))).ToList());

        bool hasDisks = s.Disks.Count > 0;
        _disksSection.IsVisible = _disksCard.IsVisible = hasDisks;
        if (hasDisks)
            SyncRows(_disks, s.Disks.Select(d => (
                d.Name,
                string.Join(" · ", new[]
                {
                    d.LifePercent is { } l ? $"vida {l:0}%" : null,
                    d.WrittenTb is { } w ? $"{w:0.0} TB" : null,
                    d.Temp is { } t ? $"{t:0} °C" : null,
                    d.Health is { Length: > 0 } h ? h : null,
                }.Where(x => x != null)),
                d.Alert || d.Health == "Crítica" ? Ui.Danger : d.Health == "Atenção" ? Ui.Warn : Ui.Good)).ToList());
    }

    /// <summary>Linhas "nome ........ valor" reaproveitadas a cada atualização.</summary>
    static void SyncRows(VerticalStackLayout list, List<(string Name, string Value, Color Color)> rows)
    {
        while (list.Count > rows.Count) list.RemoveAt(list.Count - 1);
        for (int i = 0; i < rows.Count; i++)
        {
            Grid row;
            if (i < list.Count) row = (Grid)list[i];
            else
            {
                row = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto) }, ColumnSpacing = 8, Padding = new Thickness(4, 6) };
                row.Add(new Label { FontSize = 15, FontFamily = Ui.FontBody, LineBreakMode = LineBreakMode.TailTruncation }, 0, 0);
                row.Add(new Label { FontSize = 14, FontFamily = Ui.FontMono }, 1, 0);
                list.Add(row);
            }
            ((Label)row[0]).Text = rows[i].Name;
            var v = (Label)row[1];
            v.Text = rows[i].Value;
            v.TextColor = rows[i].Color;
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
