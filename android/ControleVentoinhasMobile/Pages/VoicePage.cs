using ControleVentoinhasMobile.Services;
using ControleVentoinhasMobile.Views;

namespace ControleVentoinhasMobile.Pages;

/// <summary>
/// Comandos de voz: botão para falar, o que dá para dizer e como chamar pelo Bixby, pelo Gemini,
/// pelo botão lateral e pela cortina. Os comandos são entendidos no próprio celular.
/// </summary>
public sealed class VoicePage : LivePage
{
    readonly Switch _speak = new() { OnColor = Ui.Accent, ThumbColor = Ui.Text };
    readonly Switch _gameIcon = new() { OnColor = Ui.Warn, ThumbColor = Ui.Text };
    readonly Entry _test = new() { Placeholder = "ou escreva: modo jogo", FontFamily = Ui.FontBody, FontSize = 16, TextColor = Ui.Text, PlaceholderColor = Ui.SubText };
    bool _sync;

    public VoicePage() : base("Comandos de voz", "Menu")
    {
        var talk = new Button
        {
            Text = "🎤  FALAR UM COMANDO", FontFamily = Ui.FontHudBold, FontSize = 18, CharacterSpacing = 1.5, HeightRequest = 64, CornerRadius = 6,
            BackgroundColor = Ui.Accent, TextColor = Ui.OnAccent,
        };
        talk.Clicked += (_, _) => Open(null);
        var run = Ui.Outline("Fazer");
        run.Clicked += (_, _) => { if (!string.IsNullOrWhiteSpace(_test.Text)) Open(_test.Text); };
        var typed = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto) }, ColumnSpacing = 10, Margin = new Thickness(0, 10, 0, 0) };
        typed.Add(_test, 0, 0);
        typed.Add(run, 1, 0);
        Body.Add(Ui.Card(new VerticalStackLayout
        {
            Children = { Ui.Sub("Diga \"Central, modo jogo\" ou só \"modo jogo\". O celular entende sozinho, sem internet, e responde falando.", 14), new ContentView { HeightRequest = 12 }, talk, typed }
        }, 14, Ui.Accent));

        Body.Add(Ui.Section("Pelo Bixby, Gemini e atalhos", Ui.Teal));
        Body.Add(Ui.Card(new VerticalStackLayout
        {
            Spacing = 10,
            Children =
            {
                Tip("Bixby", "“Oi Bixby, abrir Central Voz” e depois o comando. Ou “Oi Bixby, abrir Central Modo Jogo”, que já liga o modo jogo."),
                Tip("Bixby: frase própria", "No Bixby › Comandos rápidos, crie “Central modo jogo” com a ação Abrir app › Central Modo Jogo. Aí basta dizer “Oi Bixby, Central modo jogo”."),
                Tip("Gemini e Google", "“Abrir Central Voz” ou “Abrir Central Modo Jogo”."),
                Tip("Botão lateral", "Configurações › Recursos avançados › Botão lateral › Pressionar duas vezes › Abrir app › Central Voz."),
                Tip("Cortina e ícone", "Adicione o botão “Comando de voz” na cortina, ou segure o ícone da Central e toque em Comando de voz."),
                Tip("Modos e Rotinas", "Ação Abrir app › Central Modo Jogo (por exemplo, ao abrir a Steam)."),
            }
        }, 14, Ui.Teal));

        Body.Add(Ui.Section("O que dá para dizer", Ui.Warn));
        var list = new VerticalStackLayout { Spacing = 8 };
        foreach (var (say, does) in VoiceCommands.Examples)
            list.Add(new Label
            {
                FormattedText = new FormattedString
                {
                    Spans =
                    {
                        new Span { Text = "“" + say + "”", FontFamily = Ui.FontHudBold, FontSize = 16, TextColor = Ui.Text },
                        new Span { Text = "  " + does, FontFamily = Ui.FontBody, FontSize = 14, TextColor = Ui.SubText },
                    }
                }
            });
        list.Add(Ui.Sub("Fechar programas, suspender, reiniciar e desligar sempre pedem um toque de confirmação na tela.", 13));
        Body.Add(Ui.Card(list, 14, Ui.Warn));

        Body.Add(Ui.Section("Ajustes", Ui.Slate));
        Body.Add(Ui.Card(new VerticalStackLayout
        {
            Children =
            {
                Row("Responder falando", "A Central fala a resposta (além de mostrar)", _speak),
                new BoxView { HeightRequest = 1, Color = Ui.Border, Margin = new Thickness(0, 10) },
                Row("Ícone “Central Modo Jogo”", "Para o Bixby e o Gemini ligarem o modo jogo direto", _gameIcon),
            }
        }, 14));

        _speak.IsToggled = Preferences.Get("voz.falar", true);
        _gameIcon.IsToggled = VoiceShortcuts.GameIconOn;
        _speak.Toggled += (_, e) => { if (!_sync) Preferences.Set("voz.falar", e.Value); };
        _gameIcon.Toggled += (_, e) => { if (!_sync) VoiceShortcuts.GameIconOn = e.Value; };
    }

    static View Tip(string title, string text) => new VerticalStackLayout
    {
        Spacing = 2,
        Children =
        {
            new Label { Text = title.ToUpperInvariant(), FontFamily = Ui.FontHudBold, FontSize = 14, CharacterSpacing = 1.2, TextColor = Ui.Teal },
            new Label { Text = text, FontFamily = Ui.FontBody, FontSize = 15, TextColor = Ui.Text },
        }
    };

    static View Row(string title, string sub, Switch sw)
    {
        var g = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto) }, ColumnSpacing = 12 };
        g.Add(new VerticalStackLayout { Children = { new Label { Text = title, FontFamily = Ui.FontBody, FontSize = 16, TextColor = Ui.Text }, Ui.Sub(sub, 13) } }, 0, 0);
        sw.VerticalOptions = LayoutOptions.Center;
        g.Add(sw, 1, 0);
        return g;
    }

    protected override void Render(StatusDto s) { }

    static void Open(string? text) => VoiceShortcuts.Listen(text);
}

/// <summary>Abre o comando de voz e liga/desliga o ícone "Central Modo Jogo" (no Android).</summary>
public static partial class VoiceShortcuts
{
    public static bool GameIconOn
    {
        get => Preferences.Get("voz.iconeJogo", true);
        set { Preferences.Set("voz.iconeJogo", value); SetGameIcon(value); }
    }

    static partial void SetGameIcon(bool on);
    static partial void Start(string? text);

    public static void Listen(string? text = null) => Start(text);
}
