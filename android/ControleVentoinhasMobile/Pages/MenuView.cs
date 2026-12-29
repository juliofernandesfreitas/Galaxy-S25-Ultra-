using Microsoft.Maui.Controls.Shapes;
using ControleVentoinhasMobile.Services;
using ControleVentoinhasMobile.Views;

namespace ControleVentoinhasMobile.Pages;

/// <summary>
/// Menu lateral (☰), aberto de qualquer tela: PC conectado, troca rápida de perfil,
/// todas as seções do app agrupadas e as chaves de pausar e gravar.
/// </summary>
public sealed class MenuView : ContentView
{
    public const double MenuWidth = 318;

    /// <summary>(grupo, ícone, nome = título da página, cor, rota, novo)</summary>
    public static readonly (string Group, string Icon, string Name, Color Color, string Route, bool New)[] Items =
    {
        ("Monitorar", "⌂", "Painel", Ui.Accent, "//painel", false),
        ("Monitorar", "🌡", "Sensores", Ui.Orange, "//sensores", false),
        ("Monitorar", "📈", "Gráficos", Ui.Blue, "//mais/graficos", false),
        ("Monitorar", "⚙", "Desempenho", Ui.Accent, "//mais/desempenho", false),
        ("Monitorar", "⚙", "Desempenho Plus", Ui.Teal, "//mais/desempenhoplus", true),
        ("Monitorar", "⏱", "Linha do tempo", Ui.Yellow, "//mais/linha", false),
        ("Monitorar", "♥", "Saúde", Ui.Danger, "//mais/saude", true),
        ("Monitorar", "💾", "Discos", Ui.Blue, "//mais/discos", false),
        ("Monitorar", "▤", "Processos", Ui.Orange, "//mais/processos", true),
        ("Monitorar", "🔍", "Diagnóstico", Ui.Teal, "//mais/diagnostico", true),
        ("Monitorar", "▣", "Gabinete", Ui.Teal, "//mais/gabinete", false),
        ("Monitorar", "✣", "Assistente de montagem", Ui.Good, "//mais/montagem", true),
        ("Monitorar", "▭", "Tela do PC", Ui.Accent, "//mais/tela", true),
        ("Controlar", "✣", "Ventoinhas", Ui.Teal, "//ventoinhas", false),
        ("Controlar", "☰", "Perfis", Ui.Accent, "//mais/perfis", false),
        ("Controlar", "⚡", "Overclock", Ui.Orange, "//mais/overclock", false),
        ("Controlar", "🎮", "Modo jogo", Ui.Warn, "//mais/jogo", false),
        ("Controlar", "💡", "Luzes RGB", Ui.Good, "//mais/rgb", true),
        ("Energia e histórico", "⏻", "Energia", Ui.Yellow, "//energia", false),
        ("Energia e histórico", "●", "Sessões", Ui.Good, "//mais/sessoes", false),
        ("Energia e histórico", "🔔", "Alertas", Ui.Warn, "//mais/alertas", false),
        ("Sistema", "🎤", "Comandos de voz", Ui.Accent, "//mais/voz", true),
        ("Sistema", "✦", "Assistente de IA", Ui.Teal, "//mais/ia", false),
        ("Sistema", "⏼", "Ligar e desligar o PC", Ui.Danger, "//mais/ligar", false),
        ("Sistema", "🖥", "PCs pareados", Ui.Slate, "//mais/pcs", false),
        ("Sistema", "🌐", "Fora de casa", Ui.Teal, "//mais/fora", true),
        ("Sistema", "⛁", "Backup", Ui.Good, "//mais/backup", true),
        ("Sistema", "🖥", "Monitor", Ui.Orange, "//mais/monitor", false),
        ("Sistema", "👥", "Visitas", Ui.Blue, "//mais/visitas", false),
        ("Sistema", "🏷", "Versões", Ui.Teal, "//mais/versoes", true),
        ("Sistema", "⚙", "Configurações", Ui.Slate, "//mais/config", false),
    };

    readonly Func<Task> _close;
    readonly Label _pc = new() { FontFamily = Ui.FontHud, FontSize = 13, TextColor = Ui.SubText, MaxLines = 1, LineBreakMode = LineBreakMode.TailTruncation };
    readonly Ellipse _dot = new() { WidthRequest = 8, HeightRequest = 8, Fill = Ui.Good, VerticalOptions = LayoutOptions.Center };
    readonly Grid _profiles = new() { ColumnSpacing = 5, RowSpacing = 5, Margin = new Thickness(0, 10, 0, 0) };
    readonly Switch _pause = new() { OnColor = Ui.Accent, ThumbColor = Ui.Text };
    readonly Switch _record = new() { OnColor = Ui.Danger, ThumbColor = Ui.Text };
    readonly Label _version = new() { FontFamily = Ui.FontMono, FontSize = 10.5, TextColor = Color.FromArgb("#64748B") };
    readonly Dictionary<string, Button> _profileButtons = new();
    List<string> _names = new();
    bool _sync;

    public MenuView(string current, Func<Task> close)
    {
        _close = close;
        WidthRequest = MenuWidth;
        HorizontalOptions = LayoutOptions.Start;
        BackgroundColor = Ui.Surface2;

        // Cabeçalho
        var logo = new Image { Source = "logo_ventoinha.png", WidthRequest = 40, HeightRequest = 40 };
        var status = new Grid { ColumnDefinitions = { new(GridLength.Auto), new(GridLength.Star) }, ColumnSpacing = 6 };
        status.Add(_dot, 0, 0);
        status.Add(_pc, 1, 0);
        var change = new Button
        {
            Text = "TROCAR", FontFamily = Ui.FontHud, FontSize = 11, CharacterSpacing = 1, Padding = new Thickness(8, 0), HeightRequest = 32, MinimumHeightRequest = 32,
            BackgroundColor = Ui.Surface2, TextColor = Ui.Text, BorderColor = Ui.HudBorder, BorderWidth = 1, CornerRadius = 4, VerticalOptions = LayoutOptions.Center,
        };
        change.Clicked += async (_, _) =>
        {
            if (await Ui.CurrentPage!.DisplayAlertAsync("Trocar de PC?", "Volta para a lista de PCs da rede. O pareamento deste continua salvo.", "Trocar", "Cancelar"))
            { await _close(); App.ShowConnect(); }
        };
        var top = new Grid { ColumnDefinitions = { new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto) }, ColumnSpacing = 10 };
        top.Add(logo, 0, 0);
        top.Add(new VerticalStackLayout
        {
            VerticalOptions = LayoutOptions.Center,
            Children = { new Label { Text = "CENTRAL DO PC", FontFamily = Ui.FontHudBold, FontSize = 18, CharacterSpacing = 1.5, TextColor = Ui.Text, MaxLines = 1 }, status }
        }, 1, 0);
        top.Add(change, 2, 0);
        var head = new VerticalStackLayout { Padding = new Thickness(16, 14, 16, 12), Children = { top, _profiles } };

        // Itens
        var list = new VerticalStackLayout { Padding = new Thickness(0, 2, 0, 8) };
        string? group = null;
        foreach (var it in Items)
        {
            if (it.Group != group)
            {
                group = it.Group;
                list.Add(new Label
                {
                    Text = group.ToUpperInvariant(), FontFamily = Ui.FontHud, FontSize = 11.5, CharacterSpacing = 2,
                    TextColor = Color.FromArgb("#64748B"), Margin = new Thickness(18, 9, 16, 2)
                });
            }
            list.Add(Item(it, it.Name == current));
        }

        // Rodapé
        var foot = new VerticalStackLayout
        {
            Padding = new Thickness(16, 6, 16, 10),
            Children = { SwitchRow("Pausar o controle", _pause), SwitchRow("Gravar sessão agora", _record), _version }
        };
        _pause.Toggled += async (_, e) =>
        {
            if (_sync) return;
            try { await LiveService.Instance.SetPauseAsync(e.Value); }
            catch (Exception ex) when (ex is not ApiException { Unauthorized: true }) { await Ui.Toast(LivePage.Friendly(ex)); Render(); }
        };
        _record.Toggled += async (_, e) =>
        {
            if (_sync || LiveService.Instance.Api is not { } api) return;
            try { await api.PostAsync<SessionsDto>("/api/sessions/record", new { on = e.Value }); await LiveService.Instance.RefreshAsync(); }
            catch (Exception ex) when (ex is not ApiException { Unauthorized: true }) { await Ui.Toast(LivePage.Friendly(ex)); Render(); }
        };

        var root = new Grid { RowDefinitions = { new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto) } };
        root.Add(new Border
        {
            StrokeThickness = 0, Content = head,
            Background = new LinearGradientBrush(new GradientStopCollection { new(Ui.Accent.WithAlpha(0.08f), 0), new(Colors.Transparent, 1) }, new Point(0, 0), new Point(0, 1)),
        }, 0, 0);
        root.Add(new ScrollView { Content = list }, 0, 1);
        root.Add(new VerticalStackLayout { Children = { new BoxView { HeightRequest = 1, Color = Ui.Border }, foot } }, 0, 2);
        // Sem Shadow do MAUI: no Android ele refaz uma imagem borrada do tamanho da tela a cada abertura e a cada
        // mudança de layout do menu. A sombra agora é uma faixa em degradê que anda junto (LivePage).
        Content = new Border { StrokeThickness = 0, Padding = 0, Content = root, BackgroundColor = Ui.Surface2 };
        // Borda direita
        var edge = new BoxView { WidthRequest = 1, Color = Ui.HudBorder, HorizontalOptions = LayoutOptions.End };
        root.Add(edge, 0, 0);
        Grid.SetRowSpan(edge, 3);

        Render();
    }

    View Item((string Group, string Icon, string Name, Color Color, string Route, bool New) it, bool on)
    {
        var g = new Grid
        {
            ColumnDefinitions = { new(new GridLength(3)), new(new GridLength(34)), new(GridLength.Star), new(GridLength.Auto) },
            HeightRequest = 40, BackgroundColor = on ? Ui.Accent.WithAlpha(0.10f) : Colors.Transparent, Padding = new Thickness(0, 0, 16, 0),
        };
        if (on) g.Add(new BoxView { Color = Ui.Accent, Margin = new Thickness(0, 7) }, 0, 0);
        g.Add(new Label { Text = it.Icon, FontSize = 16, TextColor = it.Color, HorizontalTextAlignment = TextAlignment.Center, VerticalOptions = LayoutOptions.Center, Margin = new Thickness(12, 0, 0, 0) }, 1, 0);
        g.Add(new Label { Text = it.Name, FontFamily = Ui.FontHud, FontSize = 16.5, CharacterSpacing = 0.4, TextColor = on ? Ui.Accent : Ui.Text, VerticalOptions = LayoutOptions.Center, Margin = new Thickness(12, 0, 0, 0) }, 2, 0);
        if (it.New)
            g.Add(new Border
            {
                StrokeThickness = 0, BackgroundColor = Ui.Teal, StrokeShape = new RoundRectangle { CornerRadius = 3 }, Padding = new Thickness(5, 1), VerticalOptions = LayoutOptions.Center,
                Content = new Label { Text = "NOVO", FontFamily = Ui.FontHudBold, FontSize = 10, CharacterSpacing = 1.2, TextColor = Ui.OnAccent }
            }, 3, 0);
        g.GestureRecognizers.Add(new TapGestureRecognizer
        {
            Command = new Command(async () =>
            {
                // Fecha o menu deslizando e só então abre a tela: montar a tela nova segura a thread da tela,
                // e com as duas coisas juntas o menu parava no meio do caminho
                await _close();
                if (on) return;
                try { await Shell.Current.GoToAsync(it.Route); } catch { }
            })
        });
        return g;
    }

    static View SwitchRow(string title, Switch sw)
    {
        var g = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto) }, Padding = new Thickness(0, 2) };
        g.Add(new Label { Text = title, FontFamily = Ui.FontHudBold, FontSize = 16, TextColor = Ui.Text, VerticalOptions = LayoutOptions.Center }, 0, 0);
        sw.VerticalOptions = LayoutOptions.Center;
        g.Add(sw, 1, 0);
        return g;
    }

    /// <summary>Atualiza com o status mais recente (chamado ao abrir e a cada status enquanto aberto).</summary>
    public void Render()
    {
        var live = LiveService.Instance;
        var s = live.Status;
        string pc = s?.Name is { Length: > 0 } n ? n : ConnectionStore.Name;
        _dot.Fill = live.State == LinkState.Online ? (s?.Paused == true ? Ui.Warn : Ui.Good) : live.State == LinkState.Connecting ? Ui.SubText : Ui.Danger;
        _pc.Text = pc.ToUpperInvariant() + " · " + (live.State == LinkState.Online ? (s?.Paused == true ? "pausado" : "online") : live.State == LinkState.Connecting ? "conectando" : "sem conexão");
        _version.Text = $"App {AppInfo.Current.VersionString}" + (s?.Version is { Length: > 0 } v ? $" · PC {v}" : "");
        if (s == null) return;

        _sync = true;
        _pause.IsToggled = s.Paused;
        _record.IsToggled = s.Recording != null;
        _sync = false;

        if (!s.Profiles.SequenceEqual(_names))
        {
            _names = s.Profiles.ToList();
            _profiles.Clear();
            _profiles.ColumnDefinitions.Clear();
            _profiles.RowDefinitions.Clear();
            _profileButtons.Clear();
            int cols = Math.Clamp(_names.Count, 1, 4);
            for (int c = 0; c < cols; c++) _profiles.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
            for (int i = 0; i < _names.Count; i++)
            {
                if (i % cols == 0) _profiles.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
                string name = _names[i];
                var b = new Button
                {
                    Text = Short(name), FontSize = 11.5, CharacterSpacing = 0.3, CornerRadius = 3, Padding = new Thickness(1, 0), HeightRequest = 32, MinimumHeightRequest = 32, BorderWidth = 1,
                };
                b.Clicked += async (_, _) =>
                {
                    try { await LiveService.Instance.SetProfileAsync(name); }
                    catch (Exception ex) when (ex is not ApiException { Unauthorized: true }) { await Ui.Toast(LivePage.Friendly(ex)); }
                };
                _profileButtons[name] = b;
                _profiles.Add(b, i % cols, i / cols);
            }
        }
        foreach (var (name, b) in _profileButtons)
        {
            bool on = name == s.ActiveProfile;
            b.BackgroundColor = on ? Ui.Accent : Ui.Elevated;
            b.TextColor = on ? Ui.OnAccent : Ui.Text;
            b.BorderColor = on ? Ui.Accent : Ui.HudBorder;
            b.FontFamily = on ? Ui.FontHudBold : Ui.FontHud;
        }
    }

    /// <summary>"Silencioso" → "SILENC." para caber 4 numa linha.</summary>
    static string Short(string name)
    {
        if (name.StartsWith("BIOS", StringComparison.OrdinalIgnoreCase)) return "BIOS";
        var up = name.ToUpperInvariant();
        return up.Length <= 7 ? up : up[..6].TrimEnd() + ".";
    }
}
