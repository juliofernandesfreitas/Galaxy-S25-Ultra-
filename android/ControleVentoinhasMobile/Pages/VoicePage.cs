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
    readonly Entry _test = new() { Placeholder = "ou escreva: jogar no PC", FontFamily = Ui.FontBody, FontSize = 16, TextColor = Ui.Text, PlaceholderColor = Ui.SubText };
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
            Children = { Ui.Sub("Diga \"jogar no PC\" ou \"como está o PC\". O celular entende sozinho, sem internet, e responde falando.", 14), new ContentView { HeightRequest = 12 }, talk, typed }
        }, 14, Ui.Accent));

        Body.Add(Ui.Section("Atalhos", Ui.Teal));
        Body.Add(Ui.Card(new VerticalStackLayout
        {
            Spacing = 10,
            Children =
            {
                Tip("Ícone do app", "Segure o ícone da Central do PC: “Comando de voz” abre o microfone e “Jogar no PC” já liga o perfil de jogo. Dá para arrastar esses atalhos para a tela inicial."),
                Tip("Cortina", "Adicione o botão “Comando de voz” na cortina (editar botões)."),
                Tip("Bixby e Gemini", "“Oi Bixby, abrir Central do PC” abre o app; o Bixby e o Gemini ainda não deixam apps de fora da loja receberem comandos direto."),
                Tip("Modos e Rotinas", "Use o atalho “Jogar no PC” do app (por exemplo, ao abrir a Steam)."),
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
            }
        }, 14));

        _speak.IsToggled = Preferences.Get("voz.falar", true);
        _speak.Toggled += (_, e) => { if (!_sync) Preferences.Set("voz.falar", e.Value); };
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

/// <summary>Abre o comando de voz (no Android).</summary>
public static partial class VoiceShortcuts
{
    static partial void Start(string? text);

    public static void Listen(string? text = null) => Start(text);
}
