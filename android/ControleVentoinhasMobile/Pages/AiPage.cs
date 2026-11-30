using Microsoft.Maui.Controls.Shapes;
using ControleVentoinhasMobile.Services;
using ControleVentoinhasMobile.Views;

namespace ControleVentoinhasMobile.Pages;

/// <summary>Assistente de IA do PC: monta um perfil de ventoinhas para o uso escolhido e responde perguntas.</summary>
public sealed class AiPage : LivePage
{
    static readonly (string Key, string Icon, string Name)[] Uses =
    {
        ("jogar", "🎮", "Jogar"), ("trabalhar", "💼", "Trabalhar"), ("renderizar", "🎬", "Renderizar"), ("noite", "🌙", "Noite"),
    };
    static readonly (string Key, string Name)[] Priorities = { ("silencioso", "Mais silencioso"), ("equilibrado", "Equilibrado"), ("frio", "Mais frio") };

    readonly Dictionary<string, Button> _useButtons = new(), _prioButtons = new();
    readonly Button _generate;
    readonly Label _meta = Ui.Sub("", 13);
    readonly Label _text = new() { FontFamily = Ui.FontBody, FontSize = 16, TextColor = Ui.Text };
    readonly VerticalStackLayout _fans = new();
    readonly View _fansBox;
    readonly Grid _applyRow;
    readonly View _answer;
    readonly Entry _ask;
    string _use = "jogar", _prio = "equilibrado";
    bool _hideSuggestion;
    AiStateDto? _state;

    public AiPage() : base("Assistente de IA", "Mais")
    {
        var uses = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Star) }, ColumnSpacing = 8, RowSpacing = 8, RowDefinitions = { new(GridLength.Auto), new(GridLength.Auto) } };
        for (int i = 0; i < Uses.Length; i++)
        {
            var (key, icon, name) = Uses[i];
            var b = new Button { Text = $"{icon}  {name.ToUpperInvariant()}", FontSize = 16, CharacterSpacing = 1.5, CornerRadius = 4, HeightRequest = 60, BorderWidth = 1 };
            b.Clicked += (_, _) => { _use = key; Paint(); };
            _useButtons[key] = b;
            uses.Add(b, i % 2, i / 2);
        }
        var prio = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Star), new(GridLength.Star) }, ColumnSpacing = 4, Padding = 3, BackgroundColor = Ui.Surface2 };
        for (int i = 0; i < Priorities.Length; i++)
        {
            var (key, name) = Priorities[i];
            var b = new Button { Text = name.ToUpperInvariant(), FontSize = 13, CharacterSpacing = 0.8, CornerRadius = 3, HeightRequest = 44, Padding = new Thickness(2, 0) };
            b.Clicked += (_, _) => { _prio = key; Paint(); };
            _prioButtons[key] = b;
            prio.Add(b, i, 0);
        }
        _generate = new Button { Text = "✦  GERAR PERFIL", FontFamily = Ui.FontHudBold, FontSize = 17, CharacterSpacing = 2.5, CornerRadius = 4, HeightRequest = 54, BackgroundColor = Ui.Teal, TextColor = Ui.OnAccent, Margin = new Thickness(0, 12, 0, 0) };
        _generate.Clicked += async (_, _) => await GenerateAsync();

        Body.Add(Ui.Section("Assistente de IA", Ui.Teal));
        Body.Add(Ui.Card(new VerticalStackLayout
        {
            Spacing = 8,
            Children =
            {
                Ui.Bold("O que você vai fazer no PC?", 19), uses,
                Ui.Sub("Prioridade", 15),
                new Border { StrokeThickness = 0, StrokeShape = new RoundRectangle { CornerRadius = 4 }, Content = prio },
                _generate,
            }
        }, 16, Ui.Teal));

        var create = new Button { Text = "CRIAR E ATIVAR", FontFamily = Ui.FontHudBold, CharacterSpacing = 2, CornerRadius = 4, HeightRequest = 52, BackgroundColor = Ui.Teal, TextColor = Ui.OnAccent };
        var close = Ui.Outline("Fechar");
        create.Clicked += async (_, _) => await ApplyAsync();
        close.Clicked += (_, _) => { _hideSuggestion = true; if (_state != null) Show(_state); };
        _applyRow = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Star) }, ColumnSpacing = 10, Margin = new Thickness(0, 12, 0, 0) };
        _applyRow.Add(create, 0, 0);
        _applyRow.Add(close, 1, 0);
        _fansBox = new Border
        {
            BackgroundColor = Ui.Surface2, Stroke = Ui.HudBorder, StrokeThickness = 1, StrokeShape = new RoundRectangle { CornerRadius = 4 },
            Padding = new Thickness(14, 6), Margin = new Thickness(0, 12, 0, 0), Content = _fans
        };
        _answer = new VerticalStackLayout
        {
            Children = { Ui.Section("Resposta"), Ui.Card(new VerticalStackLayout { Spacing = 6, Children = { _meta, _text, _fansBox, _applyRow } }, 16) }
        };
        Body.Add(_answer);

        _ask = new Entry { Placeholder = "Pergunte algo sobre o seu PC…", PlaceholderColor = Ui.SubText, TextColor = Ui.Text, FontFamily = Ui.FontBody, FontSize = 16, BackgroundColor = Colors.Transparent, ReturnType = ReturnType.Send, MaxLength = 500 };
        var send = new Button { Text = "➤", FontSize = 22, BackgroundColor = Colors.Transparent, TextColor = Ui.Teal, Padding = 0, WidthRequest = 48 };
        var askRow = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto) } };
        askRow.Add(_ask, 0, 0);
        askRow.Add(send, 1, 0);
        Body.Add(new Border
        {
            Stroke = Ui.Teal, StrokeThickness = 1.5, StrokeShape = new RoundRectangle { CornerRadius = 28 }, Padding = new Thickness(18, 2, 6, 2),
            BackgroundColor = Ui.Surface, Margin = new Thickness(0, 16, 0, 0), Content = askRow,
        });
        _ask.Completed += async (_, _) => await AskAsync();
        send.Clicked += async (_, _) => await AskAsync();
        Paint();
        _answer.IsVisible = false;
    }

    void Paint()
    {
        foreach (var (k, b) in _useButtons)
        {
            bool on = k == _use;
            b.BackgroundColor = on ? Ui.Teal : Ui.Elevated;
            b.TextColor = on ? Ui.OnAccent : Ui.Text;
            b.BorderColor = on ? Ui.Teal : Ui.HudBorder;
            b.FontFamily = on ? Ui.FontHudBold : Ui.FontHud;
        }
        foreach (var (k, b) in _prioButtons)
        {
            bool on = k == _prio;
            b.BackgroundColor = on ? Ui.Accent : Colors.Transparent;
            b.TextColor = on ? Ui.OnAccent : Ui.SubText;
            b.FontFamily = on ? Ui.FontHudBold : Ui.FontHud;
        }
    }

    protected override int PollSeconds => 2;

    protected override async Task PollAsync()
    {
        var s = await Call(a => a.GetAsync<AiStateDto>("/api/ai"), quiet: true);
        if (s != null) Show(s);
    }

    void Show(AiStateDto s)
    {
        _state = s;
        _generate.IsEnabled = !s.Busy && s.Configured != false;
        if (s.Configured == false) SetNotice(s.Missing ?? "A IA não está configurada no PC. Configure em Configurações → Assistente de IA, no programa do PC.");
        _generate.Text = s.Busy ? "A IA ESTÁ PENSANDO…" : "✦  GERAR PERFIL";
        bool has = s.Busy || s.Text != null || s.Error != null;
        _answer.IsVisible = has;
        if (!has) return;
        _meta.Text = (s.AiName ?? "IA") + (s.At is { } at ? $" · {at:HH:mm}" : "") + (s.Busy ? " · pensando…" : "");
        _text.Text = s.Error ?? s.Text ?? "…";
        _text.TextColor = s.Error != null ? Ui.Danger : Ui.Text;
        var sug = _hideSuggestion || s.Suggestion?.Applied == true ? null : s.Suggestion;
        _fansBox.IsVisible = _applyRow.IsVisible = sug != null && sug.Fans.Count > 0;
        // Refaz a lista só quando a sugestão muda (antes era a cada 2 s, com travadinhas na rolagem)
        string key = sug == null ? "" : sug.Name + "#" + string.Join("|", sug.Fans.Select(f => f.Name + "=" + f.Summary + "=" + f.Reason));
        if (!ListChanged(_fans, key)) return;
        _fans.Clear();
        if (sug == null) return;
        _fans.Add(new Label { Text = sug.Name, FontFamily = Ui.FontHudBold, FontSize = 16, TextColor = Ui.Teal, Margin = new Thickness(0, 4) });
        foreach (var f in sug.Fans)
        {
            var row = KeyValue(f.Name, f.Summary);
            _fans.Add(row);
            if (f.Reason is { Length: > 0 } r) _fans.Add(new Label { Text = r, FontFamily = Ui.FontBody, FontSize = 12, TextColor = Ui.SubText, Margin = new Thickness(0, -4, 0, 4) });
        }
    }

    async Task GenerateAsync()
    {
        _hideSuggestion = false;
        if (await Call(a => a.PostAsync("/api/ai/profile", new { use = _use, priority = _prio })))
        {
            _generate.IsEnabled = false;
            _generate.Text = "A IA ESTÁ PENSANDO…";
        }
    }

    async Task ApplyAsync()
    {
        var name = _state?.Suggestion?.Name;
        var s = await Call(a => a.PostAsync<StatusDto>("/api/ai/profile/apply", new { name }));
        if (s == null) return;
        await LiveService.Instance.RefreshAsync();
        _hideSuggestion = true;
        if (_state != null) Show(_state);
        await Ui.Toast($"Perfil \"{name}\" criado e ativado no PC.");
    }

    async Task AskAsync()
    {
        var q = _ask.Text?.Trim();
        if (string.IsNullOrEmpty(q)) return;
        if (await Call(a => a.PostAsync("/api/ai/ask", new { question = q })))
        {
            _ask.Text = "";
            _hideSuggestion = true;
            _answer.IsVisible = true;
            _meta.Text = "IA · pensando…";
            _text.Text = "“" + q + "”";
            _fansBox.IsVisible = _applyRow.IsVisible = false;
        }
    }
}
