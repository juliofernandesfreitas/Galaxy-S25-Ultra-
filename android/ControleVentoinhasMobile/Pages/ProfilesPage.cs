using System.Net;
using System.Text.Json.Nodes;
using ControleVentoinhasMobile.Services;
using ControleVentoinhasMobile.Views;

namespace ControleVentoinhasMobile.Pages;

/// <summary>Perfis: ativar, criar (copia o atual), renomear, duplicar, apagar e a troca automática (jogo e noite).</summary>
public sealed class ProfilesPage : LivePage
{
    readonly VerticalStackLayout _list = new() { Spacing = 10 };
    readonly Button _game = PickButton("Desligado");
    readonly Button _night = PickButton("Desligado");
    readonly TimePicker _from = TimeBox(), _to = TimeBox();
    readonly Switch _autoOn = NewSwitch(false);
    readonly Label _autoNow = new() { FontFamily = Ui.FontBody, FontSize = 14, TextColor = Ui.Teal, IsVisible = false, Margin = new Thickness(0, 4, 0, 0) };
    readonly View _autoCard;
    ProfilesDto? _data;
    string _key = "";
    bool _sync, _oldServer;

    public ProfilesPage() : base("Perfis", "Menu")
    {
        Body.Add(Ui.Sub("Os perfis guardam o modo e a curva de cada ventoinha. Toque em ⋯ para renomear, duplicar ou apagar.", 14));
        Body.Add(new ContentView { HeightRequest = 10 });
        Body.Add(_list);

        var add = new Button
        {
            Text = "+  NOVO PERFIL (COPIA O ATUAL)", FontFamily = Ui.FontHudBold, FontSize = 14, CharacterSpacing = 1.6, CornerRadius = 4,
            BackgroundColor = Colors.Transparent, TextColor = Ui.Accent, BorderColor = Ui.HudBorder, BorderWidth = 1.5, HeightRequest = 54, Margin = new Thickness(0, 10, 0, 0),
        };
        add.Clicked += async (_, _) => await CreateAsync(null);
        Body.Add(add);

        Body.Add(Ui.Section("Troca automática", Ui.Teal));
        var nightHint = new HorizontalStackLayout { Spacing = 4, Children = { Ui.Sub("Das", 14), _from, Ui.Sub("às", 14), _to } };
        foreach (var v in nightHint.Children.OfType<Label>()) v.VerticalOptions = LayoutOptions.Center;
        _autoCard = Ui.Card(new VerticalStackLayout
        {
            Children =
            {
                RowOf("Quando um jogo abrir", "Volta ao perfil anterior quando o jogo fechar", _game),
                Line(),
                RowOf("À noite", nightHint, _night),
                Line(),
                RowOf("Ligar as trocas automáticas", (string?)null, _autoOn),
                _autoNow,
            }
        }, 14, Ui.Teal);
        Body.Add(_autoCard);
        Body.Add(Ui.Sub("O jogo vence a noite. Se você trocar o perfil na mão, o PC não volta por cima.", 12));

        _game.Clicked += async (_, _) =>
        {
            var pick = await PickProfileAsync("Perfil quando um jogo abrir");
            if (pick != null) await SaveAutoAsync(game: pick == "" ? null : pick, setGame: true);
        };
        _night.Clicked += async (_, _) =>
        {
            var pick = await PickProfileAsync("Perfil à noite");
            if (pick != null) await SaveAutoAsync(night: pick == "" ? null : pick, setNight: true);
        };
        _autoOn.Toggled += async (_, e) => { if (!_sync) await SaveAutoAsync(enabled: e.Value); };
        _from.PropertyChanged += async (_, e) => { if (e.PropertyName == nameof(TimePicker.Time) && !_sync) await SaveAutoAsync(setNight: true, night: _data?.Auto?.Night?.Profile); };
        _to.PropertyChanged += async (_, e) => { if (e.PropertyName == nameof(TimePicker.Time) && !_sync) await SaveAutoAsync(setNight: true, night: _data?.Auto?.Night?.Profile); };
    }

    static TimePicker TimeBox() => new()
    {
        Format = "HH:mm", FontFamily = Ui.FontMonoBold, FontSize = 15, TextColor = Ui.Accent, VerticalOptions = LayoutOptions.Center,
        Time = TimeSpan.FromHours(23), MinimumWidthRequest = 56,
    };

    protected override int PollSeconds => 5;

    protected override async Task PollAsync()
    {
        if (_oldServer || Api is not { } api) return;
        try
        {
            Show(await api.GetAsync<ProfilesDto>("/api/profiles"));
            SetNotice(null);
        }
        catch (ApiException e) when (e.Status is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed)
        {
            _oldServer = true;
            SetNotice("Para criar, renomear e trocar perfis sozinho, atualize o programa do PC (Central do PC 3.5.1 ou mais nova). Por enquanto dá para ativar.");
            Render(LiveService.Instance.Status ?? new StatusDto());
        }
        catch (ApiException e) when (e.Unauthorized) { }
        catch (Exception e) { SetNotice(Friendly(e)); }
    }

    protected override void Render(StatusDto s)
    {
        if (!_oldServer)
        {
            // Servidor novo: a lista vem de /api/profiles; aqui só acende o perfil ativo na hora
            if (_data != null && _data.Active != s.ActiveProfile && s.ActiveProfile.Length > 0)
            {
                _data.Active = s.ActiveProfile;
                _key = "";
                Show(_data);
            }
            return;
        }
        Show(new ProfilesDto
        {
            Active = s.ActiveProfile,
            Profiles = s.Profiles.Select(n => new ProfileItemDto { Name = n }).ToList(),
        });
    }

    void Show(ProfilesDto d)
    {
        _data = d;
        _autoCard.IsVisible = d.Auto != null;
        if (d.Auto is { } a)
        {
            _sync = true;
            _autoOn.IsToggled = a.Enabled;
            _game.Text = (a.Game ?? "Desligado").ToUpperInvariant() + "  ▾";
            _night.Text = (a.Night?.Profile ?? "Desligado").ToUpperInvariant() + "  ▾";
            if (TimeSpan.TryParse(a.Night?.From ?? "23:00", out var f)) _from.Time = f;
            if (TimeSpan.TryParse(a.Night?.To ?? "07:00", out var t)) _to.Time = t;
            _from.IsEnabled = _to.IsEnabled = a.Night != null;
            _sync = false;
            _autoNow.IsVisible = a.Enabled && a.Applied != null;
            _autoNow.Text = a.Reason == "game" ? $"Agora: {a.Applied}, porque tem um jogo aberto." : $"Agora: {a.Applied}, pelo horário da noite.";
        }

        string key = d.Active + "|" + string.Join("|", d.Profiles.Select(p => p.Name + p.Summary + p.CanRename + p.CanDelete));
        if (key == _key) return;
        _key = key;
        _list.Clear();
        foreach (var p in d.Profiles) _list.Add(Card(p, p.Name == d.Active));
    }

    View Card(ProfileItemDto p, bool active)
    {
        var head = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto) }, ColumnSpacing = 10 };
        head.Add(new Label { Text = p.Name, FontFamily = Ui.FontHudBold, FontSize = 19, TextColor = Ui.Text, MaxLines = 1, LineBreakMode = LineBreakMode.TailTruncation, VerticalOptions = LayoutOptions.Center }, 0, 0);
        if (active) head.Add(Badge("Ativo", Ui.Accent), 1, 0);

        var go = active
            ? new Button
            {
                Text = "EM USO", FontFamily = Ui.FontHudBold, FontSize = 15, CharacterSpacing = 2, CornerRadius = 4, HeightRequest = 50,
                BackgroundColor = Colors.Transparent, TextColor = Ui.Accent, BorderColor = Ui.Accent, BorderWidth = 1.5,
            }
            : Solid("Ativar", Ui.Accent);
        if (!active)
            go.Clicked += async (_, _) =>
            {
                go.IsEnabled = false;
                try { await LiveService.Instance.SetProfileAsync(p.Name); _key = ""; await PollOnceAsync(); }
                catch (Exception ex) when (ex is not ApiException { Unauthorized: true }) { await Ui.Toast(Friendly(ex)); }
                finally { go.IsEnabled = true; }
            };
        var more = new Button
        {
            Text = "⋯", FontSize = 22, CornerRadius = 4, WidthRequest = 58, HeightRequest = 50, Padding = 0,
            BackgroundColor = Ui.Surface2, TextColor = Ui.Text, BorderColor = Ui.HudBorder, BorderWidth = 1, IsVisible = !_oldServer,
        };
        more.Clicked += async (_, _) => await MoreAsync(p);
        var buttons = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto) }, ColumnSpacing = 10, Margin = new Thickness(0, 10, 0, 0) };
        buttons.Add(go, 0, 0);
        buttons.Add(more, 1, 0);

        var box = new VerticalStackLayout { Children = { head } };
        if (!string.IsNullOrEmpty(p.Summary)) box.Add(Ui.Sub(p.Summary, 14));
        box.Add(buttons);
        return Ui.Card(box, 14, active ? Ui.Accent : null);
    }

    async Task MoreAsync(ProfileItemDto p)
    {
        var options = new List<string>();
        if (p.CanRename) options.Add("Renomear");
        options.Add("Duplicar");
        if (p.CanDelete) options.Add("Apagar");
        string title = p.Builtin ? $"{p.Name} (perfil do programa: dá para duplicar e mexer na cópia)" : p.Name;
        var pick = await DisplayActionSheetAsync(title, "Cancelar", null, options.ToArray());
        switch (pick)
        {
            case "Renomear":
                var name = await DisplayPromptAsync("Renomear perfil", "Nome novo (até 40 letras):", "Salvar", "Cancelar", initialValue: p.Name, maxLength: 40);
                if (!string.IsNullOrWhiteSpace(name) && name.Trim() != p.Name)
                    await Change(a => a.PostAsync<ProfilesDto>("/api/profiles/rename", new { from = p.Name, to = name.Trim() }));
                break;
            case "Duplicar":
                await CreateAsync(p.Name);
                break;
            case "Apagar":
                if (await DisplayAlertAsync($"Apagar \"{p.Name}\"?", "As curvas e os ajustes desse perfil somem do PC.", "Apagar", "Cancelar"))
                    await Change(a => a.DeleteAsync<ProfilesDto>("/api/profiles/" + ApiClient.Id(p.Name)));
                break;
        }
    }

    async Task CreateAsync(string? copyFrom)
    {
        if (_oldServer) { await Ui.Toast("Precisa do programa do PC 3.5.1 ou mais novo."); return; }
        string baseName = copyFrom ?? _data?.Active ?? "Perfil";
        if (baseName.StartsWith("BIOS", StringComparison.OrdinalIgnoreCase)) baseName = "Meu perfil";
        var name = await DisplayPromptAsync(copyFrom == null ? "Novo perfil" : $"Duplicar {copyFrom}",
            $"Copia as ventoinhas de \"{copyFrom ?? _data?.Active}\". Nome (até 40 letras):", "Criar", "Cancelar",
            initialValue: copyFrom == null ? "" : $"{baseName} (cópia)", maxLength: 40);
        if (string.IsNullOrWhiteSpace(name)) return;
        var body = new JsonObject { ["name"] = name.Trim() };
        if (copyFrom != null) body["copyFrom"] = copyFrom;
        await Change(a => a.PostAsync<ProfilesDto>("/api/profiles", body));
    }

    async Task<string?> PickProfileAsync(string title)
    {
        var names = (_data?.Profiles.Select(p => p.Name) ?? Enumerable.Empty<string>()).ToList();
        names.Add("Desligado");
        var pick = await DisplayActionSheetAsync(title, "Cancelar", null, names.ToArray());
        if (pick == null || pick == "Cancelar") return null;
        return pick == "Desligado" ? "" : pick;
    }

    async Task SaveAutoAsync(bool? enabled = null, string? game = null, bool setGame = false, string? night = null, bool setNight = false)
    {
        var body = new JsonObject();
        if (enabled is { } e) body["enabled"] = e;
        if (setGame) body["game"] = game;
        if (setNight)
            body["night"] = night == null ? null : new JsonObject
            {
                ["profile"] = night,
                ["from"] = $"{_from.Time:hh\\:mm}",
                ["to"] = $"{_to.Time:hh\\:mm}",
            };
        // Escolher um perfil já liga as trocas
        if (enabled == null && (game != null || night != null) && _data?.Auto?.Enabled == false) body["enabled"] = true;
        await Change(a => a.PostAsync<ProfilesDto>("/api/profiles/auto", body));
    }

    async Task Change(Func<ApiClient, Task<ProfilesDto>> f)
    {
        var r = await Call(f);
        if (r != null)
        {
            _key = "";
            Show(r);
            await LiveService.Instance.RefreshAsync();
        }
        else if (_data != null) { _key = ""; Show(_data); }
    }
}
