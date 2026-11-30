using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using ControleVentoinhasMobile.Services;

namespace CentralDoPC.Janela;

/// <summary>
/// Assistente de IA: diga o que vai fazer (jogar, renderizar, dormir…) e a IA monta um perfil com as leituras deste PC.
/// Também responde perguntas sobre as temperaturas. Quem pensa é o serviço (Gemini, Claude ou Ollama).
/// </summary>
public sealed class AssistenteIA : Window
{
    readonly TextBox _atividade = new() { Watermark = "Ex.: vou jogar Cyberpunk à noite e quero pouco barulho", AcceptsReturn = false, MaxLength = 500 };
    readonly Segmentado _prioridade = new("Silencioso", "Equilibrado", "Frio") { SelectedIndex = 1 };
    readonly Button _montar = Hud.Btn("Montar perfil", Icone.Tipo.Faisca, primary: true);
    readonly TextBox _pergunta = new() { Watermark = "Ex.: por que a GPU esquenta tanto quando jogo?", MaxLength = 500 };
    readonly Button _perguntar = Hud.Btn("Perguntar", Icone.Tipo.Lupa);
    readonly StackPanel _resultado = new() { Spacing = 10 };
    readonly TextBlock _aviso = Hud.T("", 12.5, Hud.Warn, wrap: true);
    readonly TextBlock _quem = Hud.T("", 11, Hud.SubText, font: Hud.Mono);
    readonly DispatcherTimer _poll;
    string? _uso;
    bool _aplicando;

    public AssistenteIA()
    {
        Title = "Assistente IA · Central do PC";
        Width = 760; Height = 720; MinWidth = 560; MinHeight = 480;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = Hud.B(Hud.Back);

        var usos = Hud.Row(8);
        foreach (var (text, use, icon) in new[] { ("Jogar", "jogar", Icone.Tipo.Play), ("Trabalhar", "trabalhar", Icone.Tipo.Editar), ("Renderizar", "renderizar", Icone.Tipo.Chip), ("Noite", "noite", Icone.Tipo.Relogio) })
        {
            var b = Hud.Btn(text, icon);
            string u = use;
            b.Click += (_, _) =>
            {
                _uso = _uso == u ? null : u;
                foreach (var x in usos.Children.OfType<Button>()) { bool on = x == b && _uso != null; x.Background = Hud.B(on ? Hud.Alpha(Hud.Accent, .22) : Hud.Surface2); x.BorderBrush = Hud.B(on ? Hud.Accent : Hud.HudBorder); }
            };
            usos.Children.Add(b);
        }
        _prioridade.Colors = new[] { Hud.Teal, Hud.Sky, Hud.Blue };
        var perfil = new Cartao(Hud.Col(10,
            Hud.CardTitle("Montar um perfil", "A IA olha as temperaturas e as ventoinhas deste PC", Hud.Accent),
            usos, _atividade,
            Hud.Row(10, Hud.T("Prioridade:", 12.5, Hud.SubText), _prioridade),
            Hud.Row(10, _montar)), Hud.Accent);
        var perguntar = new Cartao(Hud.Col(10,
            Hud.CardTitle("Perguntar", "Sobre as temperaturas, ventoinhas e o consumo", Hud.Sky),
            _pergunta, Hud.Row(10, _perguntar)), Hud.Sky);
        var res = new Cartao(Hud.Col(8, _aviso, _resultado), Hud.Teal);

        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
        DockPanel.SetDock(_quem, Dock.Right);
        head.Children.Add(_quem);
        head.Children.Add(Hud.Row(10, new Icone(Icone.Tipo.Faisca, Hud.Accent) { Width = 22, Height = 22 }, Hud.Head("Assistente IA", 20)));
        Content = new Panel
        {
            Children =
            {
                new HudFundo(),
                new ScrollViewer { Content = new Border { Padding = new Thickness(18), Child = Hud.Col(14, head, perfil, perguntar, res) } },
            },
        };

        _montar.Click += (_, _) => _ = Montar();
        _perguntar.Click += (_, _) => _ = Perguntar();
        _atividade.KeyDown += (_, e) => { if (e.Key == Key.Enter) _ = Montar(); };
        _pergunta.KeyDown += (_, e) => { if (e.Key == Key.Enter) _ = Perguntar(); };
        _poll = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => _ = Ler());
        Opened += (_, _) => { _ = Ler(); _atividade.Focus(); };
        Closed += (_, _) => _poll.Stop();
    }

    string Prioridade => _prioridade.SelectedIndex switch { 0 => "silencioso", 2 => "frio", _ => "equilibrado" };

    async Task Montar()
    {
        string act = (_atividade.Text ?? "").Trim();
        if (_uso == null && act.Length == 0) { _aviso.Text = "Escolha um uso (Jogar, Trabalhar…) ou escreva o que vai fazer."; return; }
        object body = _uso != null
            ? (act.Length > 0 ? new { use = _uso, activity = act, priority = Prioridade } : new { use = _uso, priority = Prioridade })
            : new { activity = act, priority = Prioridade };
        AiStateDto? r = null;
        if (await Acao.Rodar(async api => r = await api.PostAsync<AiStateDto>("/api/ai/profile", body), "A IA não começou"))
        {
            if (r != null) Mostrar(r);
            _poll.Start();
        }
    }

    async Task Perguntar()
    {
        string q = (_pergunta.Text ?? "").Trim();
        if (q.Length == 0) return;
        AiStateDto? r = null;
        if (await Acao.Rodar(async api => r = await api.PostAsync<AiStateDto>("/api/ai/ask", new { question = q }), "A IA não começou"))
        {
            if (r != null) Mostrar(r);
            _poll.Start();
        }
    }

    async Task Ler()
    {
        var s = await Acao.Pegar(api => api.GetAsync<AiStateDto>("/api/ai"), silencioso: true);
        if (s == null) return;
        Mostrar(s);
        if (!s.Busy) _poll.Stop();
    }

    void Mostrar(AiStateDto s)
    {
        _quem.Text = s.AiName != null ? "IA: " + s.AiName : "";
        bool ok = s.Configured != false;
        _montar.IsEnabled = _perguntar.IsEnabled = ok && !s.Busy;
        _resultado.Children.Clear();
        if (!ok)
        {
            _aviso.Text = s.Missing ?? "A IA não está configurada.";
            var cfg = Hud.Btn("Abrir Configurações", Icone.Tipo.Engrenagem, primary: true);
            cfg.Click += (_, _) => { Close(); JanelaPrincipal.Atual?.Mostrar("Configurações"); };
            _resultado.Children.Add(cfg);
            return;
        }
        _aviso.Text = s.Error ?? "";
        _aviso.IsVisible = s.Error != null;
        if (s.Busy)
        {
            _resultado.Children.Add(Hud.Row(10, new Icone(Icone.Tipo.Relogio, Hud.Accent) { Width = 16, Height = 16 }, Hud.T("A IA está pensando… (uns 5 a 30 segundos)", 13, Hud.Text)));
            if (s.Request != null) _resultado.Children.Add(Hud.Sub("Pedido: " + s.Request, 12));
            return;
        }
        if (s.Kind == "profile" && s.Suggestion is { } sug)
        {
            _resultado.Children.Add(Hud.Row(10, Hud.Head(sug.Name, 17), Hud.Chip(sug.Applied ? "APLICADO" : "SUGESTÃO", sug.Applied ? Hud.Good : Hud.Accent)));
            if (!string.IsNullOrWhiteSpace(sug.Explanation)) _resultado.Children.Add(Hud.T(sug.Explanation!, 13, Hud.Text, wrap: true));
            foreach (var f in sug.Fans)
            {
                _resultado.Children.Add(new Border
                {
                    Child = Hud.Col(2, Hud.Row(8, new Icone(Icone.Tipo.Ventoinha, Hud.Accent) { Width = 14, Height = 14 }, Hud.T(f.Name, 13, Hud.Text, FontWeight.SemiBold), Hud.T(f.Summary, 12, Hud.Accent, font: Hud.Mono)),
                        Hud.Sub(f.Reason ?? "", 12)),
                    Padding = new Thickness(10, 7), CornerRadius = new CornerRadius(8), Background = Hud.B(Hud.Surface2), BorderBrush = Hud.B(Hud.HudBorder), BorderThickness = new Thickness(1),
                });
            }
            if (!sug.Applied)
            {
                var apply = Hud.Btn("Aplicar este perfil", Icone.Tipo.Check, Hud.Lime, primary: true);
                apply.Click += async (_, _) =>
                {
                    if (_aplicando) return;
                    _aplicando = true;
                    if (await Acao.Rodar(async api => Conexao.Atual.Publish(await api.PostAsync<StatusDto>("/api/ai/profile/apply", new { name = sug.Name })), "Não apliquei o perfil"))
                    {
                        JanelaPrincipal.Atual?.Aviso("Perfil aplicado", $"\"{sug.Name}\" já está controlando as ventoinhas.");
                        Close();
                        JanelaPrincipal.Atual?.Mostrar("Ventoinhas");
                    }
                    _aplicando = false;
                };
                _resultado.Children.Add(apply);
            }
        }
        else if (!string.IsNullOrWhiteSpace(s.Text))
        {
            if (s.Request != null) _resultado.Children.Add(Hud.T(s.Request, 12.5, Hud.Accent, FontWeight.SemiBold, wrap: true));
            _resultado.Children.Add(Hud.T(s.Text!, 13, Hud.Text, wrap: true));
        }
        else _resultado.Children.Add(Hud.Sub("As respostas aparecem aqui.", 12.5));
    }
}
