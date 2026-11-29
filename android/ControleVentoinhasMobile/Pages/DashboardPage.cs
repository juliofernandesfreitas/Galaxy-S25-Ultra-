using ControleVentoinhasMobile.Services;
using ControleVentoinhasMobile.Views;

namespace ControleVentoinhasMobile.Pages;

/// <summary>Painel: CPU/GPU, perfis, ventoinhas e pausar.</summary>
public sealed class DashboardPage : LivePage
{
    readonly Label _cpuLabel = Ui.Sub("CPU", 14), _gpuLabel = Ui.Sub("GPU", 14);
    readonly Label _cpu = new(), _gpu = new();
    readonly FlexLayout _profiles = new() { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap };
    readonly VerticalStackLayout _fans = new();
    readonly Dictionary<string, FanCard> _fanCards = new();
    readonly VerticalStackLayout _temps = new() { Spacing = 0 };
    readonly Button _pause = Ui.Outline("❚❚  Pausar (devolver à BIOS)");
    readonly Dictionary<string, Button> _profileButtons = new();
    List<string> _profileNames = new();
    string? _pendingProfile;
    bool _busy;

    public DashboardPage() : base("Painel")
    {
        var temps = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Star) }, ColumnSpacing = 12 };
        temps.Add(Ui.Card(new VerticalStackLayout { Children = { _cpuLabel, _cpu } }, 16), 0, 0);
        temps.Add(Ui.Card(new VerticalStackLayout { Children = { _gpuLabel, _gpu } }, 16), 1, 0);

        _pause.Margin = new Thickness(0, 6, 0, 0);
        _pause.Clicked += async (_, _) => await TogglePauseAsync();

        Body.Add(temps);
        Body.Add(Ui.Section("Perfil"));
        Body.Add(_profiles);
        Body.Add(Ui.Section("Ventoinhas"));
        Body.Add(_fans);
        Body.Add(_pause);
        Body.Add(Ui.Section("Temperaturas"));
        Body.Add(Ui.Card(_temps, 12));

        ToolbarItems.Add(new ToolbarItem("Atualizar", null, async () => await LiveService.Instance.RefreshAsync()));
    }

    static FormattedString BigTemp(float? t) => new()
    {
        Spans =
        {
            new Span { Text = Ui.Temp(t), FontSize = 40, FontFamily = "OpenSansSemibold", TextColor = Ui.Heat(t) },
            new Span { Text = " °C", FontSize = 18, FontFamily = "OpenSansSemibold", TextColor = Ui.Heat(t) },
        }
    };

    protected override void Render(StatusDto s)
    {
        var cpu = s.Temp("virtual:cpu");
        var gpu = s.Temp("virtual:gpu");
        _cpu.FormattedText = BigTemp(cpu?.Value);
        _gpu.FormattedText = BigTemp(gpu?.Value);

        // Perfis
        if (!s.Profiles.SequenceEqual(_profileNames))
        {
            _profileNames = s.Profiles.ToList();
            _profiles.Clear();
            _profileButtons.Clear();
            foreach (var p in s.Profiles)
            {
                var b = Ui.Chip(p, false);
                string name = p;
                b.Clicked += async (_, _) => await SetProfileAsync(name);
                _profileButtons[p] = b;
                _profiles.Add(b);
            }
        }
        string active = _pendingProfile ?? s.ActiveProfile;
        foreach (var (name, b) in _profileButtons) Ui.StyleChip(b, name == active);

        SyncFans(_fans, _fanCards, s.Fans, withControls: false);

        _pause.Text = s.Paused ? "▶  Retomar controle" : "❚❚  Pausar (devolver à BIOS)";
        _pause.BorderColor = s.Paused ? Ui.Warn : Ui.Border;

        // Lista de todas as temperaturas
        while (_temps.Count > s.Temps.Count) _temps.RemoveAt(_temps.Count - 1);
        for (int i = 0; i < s.Temps.Count; i++)
        {
            var t = s.Temps[i];
            Grid row;
            if (i < _temps.Count) row = (Grid)_temps[i];
            else
            {
                row = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto) }, Padding = new Thickness(4, 6) };
                row.Add(new Label { FontSize = 14 }, 0, 0);
                row.Add(new Label { FontSize = 14, FontFamily = "OpenSansSemibold" }, 1, 0);
                _temps.Add(row);
            }
            ((Label)row[0]).Text = t.Label;
            var v = (Label)row[1];
            v.Text = t.Value is { } val ? $"{val:0.0} °C" : "--";
            v.TextColor = Ui.Heat(t.Value);
        }
    }

    async Task SetProfileAsync(string name)
    {
        if (_busy) return;
        _busy = true;
        _pendingProfile = name;
        foreach (var (n, b) in _profileButtons) Ui.StyleChip(b, n == name);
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
