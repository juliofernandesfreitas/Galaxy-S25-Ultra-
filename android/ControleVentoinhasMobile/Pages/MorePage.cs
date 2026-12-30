using ControleVentoinhasMobile.Services;
using ControleVentoinhasMobile.Views;

namespace ControleVentoinhasMobile.Pages;

/// <summary>Mais: atalhos para tudo o que o PC tem e duas chaves rápidas (pausar e gravar sessão).</summary>
public sealed class MorePage : LivePage
{
    readonly Switch _pause = new() { OnColor = Ui.Accent, ThumbColor = Ui.Text };
    readonly Switch _record = new() { OnColor = Ui.Danger, ThumbColor = Ui.Text };
    readonly Label _recordHint = Ui.Sub("Começa um datalog no PC", 14);
    readonly UpdateCard _update = new();
    bool _syncing;

    public MorePage() : base("Mais")
    {
        Body.Add(_update);
        Body.Add(Ui.Section("Tudo da Central do PC"));
        var grid = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Star) }, ColumnSpacing = 10, RowSpacing = 10 };
        var tiles = new (string Icon, string Title, string Sub, Color Color, string Route)[]
        {
            ("🔍", "Diagnóstico", "Um toque: o que melhorar no PC", Ui.Teal, "diagnostico"),
            ("✣", "Montagem", "Onde pôr cada ventoinha", Ui.Good, "montagem"),
            ("📈", "Gráficos", "Temperaturas e rotação ao vivo", Ui.Blue, "graficos"),
            ("⏱", "Linha do tempo", "Quedas de FPS, calor e travamentos", Ui.Yellow, "linha"),
            ("♥", "Saúde", "Barulho, antes e depois, desgaste", Ui.Danger, "saude"),
            ("●", "Sessões", "Gravações de jogo, datalog e PDF", Ui.Good, "sessoes"),
            ("⚡", "Overclock", "Placa de vídeo, teste de estabilidade", Ui.Orange, "overclock"),
            ("🎮", "Modo jogo", "FPS e medidores em tela cheia", Ui.Warn, "jogo"),
            ("💡", "Luzes RGB", "Placa-mãe e ventoinhas, pelo OpenRGB", Ui.Good, "rgb"),
            ("✦", "Assistente de IA", "Monta perfis e analisa sessões", Ui.Teal, "ia"),
            ("⚙", "Desempenho", "Uso de CPU, GPU, RAM e FPS", Ui.Accent, "desempenho"),
            ("⚙", "Desempenho Plus", "Tudo, na ordem que você quiser", Ui.Teal, "desempenhoplus"),
            ("💾", "Discos", "Saúde e vida útil dos SSDs", Ui.Blue, "discos"),
            ("▤", "Processos", "O que pesa no PC, fechar programas", Ui.Orange, "processos"),
            ("🎤", "Comandos de voz", "Bixby, Gemini e “Central, modo jogo”", Ui.Accent, "voz"),
            ("☰", "Perfis", "Criar, renomear, troca automática", Ui.Accent, "perfis"),
            ("🔔", "Alertas", "Avisos com o app fechado", Ui.Warn, "alertas"),
            ("⏼", "Ligar e desligar", "Suspender, desligar, ligar pela rede", Ui.Danger, "ligar"),
            ("🖥", "PCs pareados", "Trocar de PC sem parear de novo", Ui.Slate, "pcs"),
            ("🌐", "Fora de casa", "Pelos dados móveis, com o Tailscale", Ui.Teal, "fora"),
            ("⚙", "Desempenho Plus", "Tudo, na ordem que você quiser", Ui.Teal, "desempenhoplus"),
            ("🖵", "Monitor", "Brilho, entrada e energia da tela", Ui.Orange, "monitor"),
            ("👥", "Visitas", "QR temporário só para ver o PC", Ui.Blue, "visitas"),
            ("⚙", "Configurações", "Segurança, avisos, celular, sobre", Ui.Slate, "config"),
            ("🏷", "Versões", "Tudo o que mudou em cada versão", Ui.Teal, "versoes"),
        };
        for (int i = 0; i < tiles.Length; i++)
        {
            if (i % 2 == 0) grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            grid.Add(Tile(tiles[i]), i % 2, i / 2);
        }
        Body.Add(grid);

        Body.Add(Ui.Section("Atalhos"));
        Body.Add(Ui.Card(new VerticalStackLayout
        {
            Children =
            {
                SwitchRow("Pausar o controle", Ui.Sub("Devolve as ventoinhas para a BIOS", 14), _pause),
                new BoxView { HeightRequest = 1, Color = Ui.Border, Margin = new Thickness(0, 10) },
                SwitchRow("Gravar sessão agora", _recordHint, _record),
            }
        }, 16));

        _pause.Toggled += async (_, e) =>
        {
            if (_syncing) return;
            try { await LiveService.Instance.SetPauseAsync(e.Value); }
            catch (Exception ex) when (ex is not ApiException { Unauthorized: true }) { await Ui.Toast(Friendly(ex)); }
        };
        _record.Toggled += async (_, e) =>
        {
            if (_syncing) return;
            var r = await Call(a => a.PostAsync<SessionsDto>("/api/sessions/record", new { on = e.Value }));
            if (r == null) { _syncing = true; _record.IsToggled = !e.Value; _syncing = false; }
            else await LiveService.Instance.RefreshAsync();
        };
    }

    static View Tile((string Icon, string Title, string Sub, Color Color, string Route) t)
    {
        var icon = new Label { Text = t.Icon, FontSize = 30, TextColor = t.Color, HeightRequest = 42 };
        var title = new Label { Text = t.Title.ToUpperInvariant(), FontFamily = Ui.FontHudBold, FontSize = 19, CharacterSpacing = 1.5, TextColor = Ui.Text, Margin = new Thickness(0, 8, 0, 2) };
        var sub = new Label { Text = t.Sub, FontFamily = Ui.FontBody, FontSize = 14, TextColor = Ui.SubText };
        var card = Ui.Card(new VerticalStackLayout { Children = { icon, title, sub }, MinimumHeightRequest = 150 }, 16, t.Color);
        card.GestureRecognizers.Add(new TapGestureRecognizer { Command = new Command(async () => await Shell.Current.GoToAsync(t.Route)) });
        return card;
    }

    static View SwitchRow(string title, Label hint, Switch sw)
    {
        var g = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto) } };
        g.Add(new VerticalStackLayout { Children = { Ui.Bold(title, 18), hint } }, 0, 0);
        sw.VerticalOptions = LayoutOptions.Center;
        g.Add(sw, 1, 0);
        return g;
    }

    protected override void Render(StatusDto s)
    {
        _syncing = true;
        _pause.IsToggled = s.Paused;
        _record.IsToggled = s.Recording != null;
        _syncing = false;
        _recordHint.Text = s.Recording is { } r ? $"Gravando {r.Name} · {TimeSpan.FromSeconds(r.Seconds):hh\\:mm\\:ss}" : "Começa um datalog no PC";
        _recordHint.TextColor = s.Recording != null ? Ui.Danger : Ui.SubText;
    }

}
