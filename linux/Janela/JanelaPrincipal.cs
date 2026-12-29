using System.Text.Json;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using ControleVentoinhasMobile.Services;

namespace CentralDoPC.Janela;

/// <summary>
/// Janela principal: barra de cima (marca, situação, perfil ativo, pausar, assistente), abas embaixo
/// (como no Windows) e os avisos. Tudo vem do serviço pela mesma API do celular.
/// </summary>
public sealed partial class JanelaPrincipal : Window
{
    public static JanelaPrincipal? Atual { get; private set; }
    public static readonly string[] NomesPaginas = { "Ventoinhas", "Gabinete", "Gráficos", "Linha do tempo", "Sensores", "Sessões", "Energia", "Saúde", "RGB", "Configurações", "Versões", "Desempenho Plus" };

    readonly Dictionary<string, Pagina> _paginas = new();
    public Pagina? Pagina(string nome) => _paginas.GetValueOrDefault(nome);
    readonly Dictionary<string, ItemDock> _dock = new();
    readonly Panel _host = new();
    string _atual = "";

    // Barra de cima
    readonly TextBlock _placa = Hud.T("", 10, Hud.SubText, font: Hud.Mono);
    readonly Border _status = new();
    readonly TextBlock _statusText = Hud.T("Conectando", 10.5, Hud.Good, FontWeight.SemiBold, Hud.Mono);
    readonly Border _statusDot = new() { Width = 7, Height = 7, CornerRadius = new CornerRadius(4) };
    readonly ComboBox _perfil = new() { Width = 200, VerticalAlignment = VerticalAlignment.Center };
    readonly Button _pausar = Hud.Btn("Pausar", Icone.Tipo.Pausa);
    readonly Button _ia = Hud.Btn("Assistente IA", Icone.Tipo.Faisca, primary: true);
    readonly Button _diag = Hud.Btn("Diagnóstico", Icone.Tipo.Lupa);
    bool _syncPerfil;

    // Avisos e capa de "sem serviço"
    readonly StackPanel _avisos = new() { Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 76, 18, 0) };
    readonly Border _faixa = new() { IsVisible = false, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 74, 0, 0) };
    readonly TextBlock _faixaText = Hud.T("", 13, Hud.Text, FontWeight.SemiBold);
    readonly Border _capa = new() { IsVisible = false };
    Conexao.Estado? _estadoSimulado;
    string? _erroSimulado;
    readonly DispatcherTimer _energia;
    PowerDto? _power;
    DateTime _powerAt;

    public JanelaPrincipal()
    {
        Atual = this;
        Title = "Central do PC";
        Width = 1500; Height = 930; MinWidth = 980; MinHeight = 640;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = Hud.B(Hud.Back);
        try { Icon = new WindowIcon(AssetLoader.Open(new Uri("avares://centraldopc/Imagens/logo.png"))); } catch { }

        foreach (var p in new Pagina[] { new PaginaVentoinhas(), new PaginaGabinete(), new PaginaGraficos(), new PaginaLinhaDoTempo(), new PaginaSensores(), new PaginaSessoes(), new PaginaEnergia(), new PaginaSaude(), new PaginaRgb(), new PaginaConfiguracoes(), new PaginaVersoes(), new PaginaDesempenhoPlus() })
        {
            _paginas[p.Nome] = p;
            p.IsVisible = false;
            p.Opacity = 0;
            p.Transitions = new Transitions { new DoubleTransition { Property = OpacityProperty, Duration = TimeSpan.FromMilliseconds(160) } };
            _host.Children.Add(p);
        }

        var dock = new DockPanel();
        var top = BarraDeCima();
        DockPanel.SetDock(top, Dock.Top);
        dock.Children.Add(top);
        var bottom = BarraDeAbas();
        DockPanel.SetDock(bottom, Dock.Bottom);
        dock.Children.Add(bottom);
        dock.Children.Add(_host);

        MontarFaixa();
        MontarCapa();
        Content = new Panel { Children = { new HudFundo(), dock, _faixa, _capa, _avisos } };

        var c = Conexao.Atual;
        c.StateChanged += AtualizarEstado;
        c.StatusChanged += () => { if (c.Status is { } s) NovaLeitura(s); };
        c.Event += Evento;
        c.Start();

        _energia = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => TickDesligamento());
        _energia.Start();

        // As animações andam nos quadros desta janela, no ritmo do monitor (75 Hz no monitor do Júlio). Mudou de
        // monitor: confere a taxa do novo (meio segundo depois de parar de arrastar)
        var taxa = new DispatcherTimer(TimeSpan.FromMilliseconds(500), DispatcherPriority.Background, (s, _) => { ((DispatcherTimer)s!).Stop(); Tela.Ajustar(this); });
        Opened += (_, _) => { Anim.Host = this; Tela.Ajustar(this); };
        if (Environment.GetEnvironmentVariable("CENTRALDOPC_MEDIR") is { Length: > 0 } pasta) Opened += (_, _) => _ = AutoTesteAsync(pasta);
        PositionChanged += (_, _) => { taxa.Stop(); taxa.Start(); };

        KeyDown += (_, e) =>
        {
            if (e.Key == Key.F12) { _ = SalvarFotos(); e.Handled = true; }
            else if (e.KeyModifiers == KeyModifiers.Control && e.Key >= Key.D1 && e.Key <= Key.D9) { Mostrar(NomesPaginas[e.Key - Key.D1]); e.Handled = true; }
        };

        string inicial = Program.PaginaInicial is string pi && _paginas.Keys.FirstOrDefault(k => k.StartsWith(pi, StringComparison.OrdinalIgnoreCase)) is string k ? k : "Ventoinhas";
        Mostrar(inicial);
        AtualizarEstado();
    }

    // ================= Barra de cima =================

    Control BarraDeCima()
    {
        var logo = new Border
        {
            Width = 40, Height = 40, CornerRadius = new CornerRadius(20), BorderThickness = new Thickness(1.5), BorderBrush = Hud.B(Hud.Alpha(Hud.Accent, .8)),
            Background = Hud.B(Hud.Alpha(Hud.Accent, .1)), BoxShadow = new BoxShadows(new BoxShadow { Blur = 14, Color = Hud.Alpha(Hud.Accent, .45) }),
            Child = new Icone(Icone.Tipo.Ventoinha, Hud.Accent) { Width = 22, Height = 22, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };
        try
        {
            var bmp = new Bitmap(AssetLoader.Open(new Uri("avares://centraldopc/Imagens/logo.png")));
            logo.Child = new Image { Source = bmp, Width = 26, Height = 26 };
        }
        catch { }
        var nome = Hud.Row(8, Hud.T("CENTRAL DO PC", 19, Hud.Text, FontWeight.Bold, Hud.Title), Hud.Chip("v" + AppInfo.Version, Hud.Accent, size: 9.5), Hud.Chip("LINUX", Hud.Lime, size: 9.5));
        _placa.MaxWidth = 300;
        var marca = Hud.Row(12, logo, Hud.Col(1, nome, _placa));

        _status.Child = Hud.Row(7, _statusDot, _statusText);
        _status.Padding = new Thickness(10, 4);
        _status.CornerRadius = new CornerRadius(12);
        _status.BorderThickness = new Thickness(1);
        _status.VerticalAlignment = VerticalAlignment.Center;
        _status.Margin = new Thickness(18, 0, 0, 0);
        var left = Hud.Row(0, marca, _status);

        // Perfil ativo
        var add = Hud.Btn("Novo", Icone.Tipo.Mais);
        add.Classes.Clear(); add.Classes.Add("fantasma");
        add.Background = Brushes.Transparent; add.BorderThickness = new Thickness(0); add.Padding = new Thickness(8, 6);
        var ren = Hud.IconBtn(Icone.Tipo.Editar, "Renomear perfil");
        var del = Hud.IconBtn(Icone.Tipo.Lixo, "Excluir perfil");
        foreach (var b in new[] { ren, del }) { b.Background = Brushes.Transparent; b.BorderThickness = new Thickness(0); b.Classes.Clear(); b.Classes.Add("fantasma"); }
        ToolTip.SetTip(add, "Novo perfil (cópia do atual)");
        var perfilBox = new Border
        {
            Padding = new Thickness(12, 4, 6, 4), CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1.2),
            BorderBrush = Hud.B(Hud.Alpha(Hud.Accent, .45)), Background = Hud.B(Hud.Alpha(Hud.Bar, .9)), VerticalAlignment = VerticalAlignment.Center,
            Child = Hud.Row(8, Hud.T("PERFIL ATIVO", 10, Hud.Accent, FontWeight.SemiBold, Hud.Mono), _perfil, add, ren, del),
        };
        _perfil.SelectionChanged += (_, _) =>
        {
            if (_syncPerfil || _perfil.SelectedItem is not string n || n == Conexao.Atual.Status?.ActiveProfile) return;
            _ = Acao.Rodar(async api => Conexao.Atual.Publish(await api.SetProfileAsync(n)), "Não troquei de perfil");
        };
        add.Click += async (_, _) =>
        {
            var n = await Dialogo.Pergunta(this, "Novo perfil", "Nome do novo perfil (começa como cópia do atual):");
            if (n == null) return;
            if (await Acao.Rodar(api => api.PostAsync<JsonElement>("/api/profiles", new { name = n, activate = true }), "Não criei o perfil")) await RecarregarStatus();
        };
        ren.Click += async (_, _) =>
        {
            var atual = Conexao.Atual.Status?.ActiveProfile;
            if (atual == null) return;
            var n = await Dialogo.Pergunta(this, "Renomear perfil", "Novo nome:", atual);
            if (n == null || n == atual) return;
            if (await Acao.Rodar(api => api.PostAsync<JsonElement>("/api/profiles/rename", new { from = atual, to = n }), "Não renomeei o perfil")) await RecarregarStatus();
        };
        del.Click += async (_, _) =>
        {
            var atual = Conexao.Atual.Status?.ActiveProfile;
            if (atual == null) return;
            if (!await Dialogo.Confirmar(this, "Excluir perfil", $"Excluir o perfil \"{atual}\"? O programa volta para outro perfil.", "Excluir", perigo: true)) return;
            // O perfil ativo não pode ser apagado: troca para outro antes
            var outro = Conexao.Atual.Status?.Profiles.FirstOrDefault(p => p != atual);
            if (outro == null) return;
            if (!await Acao.Rodar(async api => Conexao.Atual.Publish(await api.SetProfileAsync(outro)))) return;
            if (await Acao.Rodar(api => api.DeleteAsync<JsonElement>("/api/profiles/" + ApiClient.Id(atual)), "Não excluí o perfil")) await RecarregarStatus();
        };

        ToolTip.SetTip(_pausar, "Devolve todas as ventoinhas para a BIOS temporariamente");
        ToolTip.SetTip(_ia, "Diga o que vai fazer (jogar, renderizar, dormir…) e a IA monta um perfil para você");
        _pausar.Click += (_, _) =>
        {
            bool p = Conexao.Atual.Status?.Paused ?? false;
            _ = Acao.Rodar(async api => Conexao.Atual.Publish(await api.SetPauseAsync(!p)));
        };
        _ia.Click += (_, _) => new AssistenteIA().ShowDialog(this);
        ToolTip.SetTip(_diag, "Diagnóstico com um toque: temperaturas, discos, RAM, drivers e sistema, com a lista do que melhorar");
        _diag.Click += (_, _) => new DiagnosticoJanela().ShowDialog(this);
        var right = Hud.Row(8, _pausar, _diag, _ia);
        right.HorizontalAlignment = HorizontalAlignment.Right;

        var g = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,*"), Margin = new Thickness(18, 0) };
        g.Children.Add(left);
        Grid.SetColumn(perfilBox, 1);
        g.Children.Add(perfilBox);
        Grid.SetColumn(right, 2);
        g.Children.Add(right);
        // Esconde o que não cabe quando a janela está estreita
        g.SizeChanged += (_, e) =>
        {
            double w = e.NewSize.Width;
            _status.IsVisible = w > 1240;
            _placa.IsVisible = w > 1100;
            _ia.IsVisible = w > 1060;
            _diag.IsVisible = w > 1180;
        };
        return new Border
        {
            Height = 68, Child = g, Background = Hud.B(Hud.Alpha(Hud.Bar, .92)),
            BorderBrush = Hud.B(Hud.Alpha(Hud.Accent, .22)), BorderThickness = new Thickness(0, 0, 0, 1),
        };
    }

    async Task RecarregarStatus()
    {
        var s = await Acao.Pegar(api => api.GetStatusAsync(), silencioso: true);
        if (s != null) Conexao.Atual.Publish(s);
    }

    // ================= Abas =================

    Control BarraDeAbas()
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        foreach (var (nome, icone) in new[]
        {
            ("Ventoinhas", Icone.Tipo.Ventoinha), ("Gabinete", Icone.Tipo.Gabinete), ("Gráficos", Icone.Tipo.Grafico), ("Linha do tempo", Icone.Tipo.Relogio), ("Sensores", Icone.Tipo.Termo),
            ("Desempenho Plus", Icone.Tipo.Faisca),
            ("Sessões", Icone.Tipo.Play), ("Energia", Icone.Tipo.Tomada), ("Saúde", Icone.Tipo.Coracao), ("RGB", Icone.Tipo.Lampada), ("Configurações", Icone.Tipo.Engrenagem), ("Versões", Icone.Tipo.Etiqueta),
        })
        {
            if (nome == "Gabinete" && OperatingSystem.IsWindows()) continue;   // no Windows fica na tela atual por enquanto
            var item = new ItemDock(nome, icone, Tinta(nome));
            if (nome is "Configurações" or "Linha do tempo" or "Desempenho Plus") item.MinWidth = 104;
            item.Clicado += () => Mostrar(nome);
            _dock[nome] = item;
            row.Children.Add(item);
        }
        var pill = new Border
        {
            Child = row, Padding = new Thickness(6), CornerRadius = new CornerRadius(16), HorizontalAlignment = HorizontalAlignment.Center,
            Background = Hud.B(Hud.Alpha(Hud.Bar, .96)), BorderBrush = Hud.B(Hud.Alpha(Hud.Accent, .32)), BorderThickness = new Thickness(1),
            BoxShadow = new BoxShadows(new BoxShadow { Blur = 24, OffsetY = 4, Color = Color.FromArgb(110, 0, 0, 0) }),
        };
        return new Border { Child = new Viewbox { Child = pill, StretchDirection = StretchDirection.DownOnly, MaxHeight = 92 }, Padding = new Thickness(8, 6, 8, 10) };
    }

    public static Color Tinta(string pagina) => pagina switch
    {
        "Ventoinhas" => Hud.Sky, "Gabinete" => Hud.Red, "Gráficos" => Hud.Blue, "Sensores" => Hud.Orange,
        "Sessões" => Hud.Lime, "Energia" => Hud.Teal, "RGB" => Hud.Lime, "Linha do tempo" => Hud.Orange, "Saúde" => Hud.Red, "Versões" => Hud.Teal, "Desempenho Plus" => Hud.Teal, _ => Hud.Slate,
    };

    /// <summary>Abre a aba Linha do tempo no evento (clique numa marca do gráfico).</summary>
    public void AbrirEvento(long id)
    {
        Mostrar("Linha do tempo");
        if (_paginas.GetValueOrDefault("Linha do tempo") is PaginaLinhaDoTempo p) p.Abrir(id);
    }

    public void Mostrar(string nome)
    {
        if (!_paginas.TryGetValue(nome, out var p) || nome == _atual) return;
        if (_atual.Length > 0 && _paginas.TryGetValue(_atual, out var old))
        {
            old.Opacity = 0;
            old.IsVisible = false;
            old.Escondida();
        }
        _atual = nome;
        foreach (var (k, d) in _dock) d.Selecionado = k == nome;
        p.IsVisible = true;
        p.Opacity = 1;
        p.Mostrada();
        if (Conexao.Atual.Status is { } s) p.Leitura(s);
    }

    public Pagina? PaginaAtual => _paginas.GetValueOrDefault(_atual);

    // ================= Leituras =================

    void NovaLeitura(StatusDto s)
    {
        _syncPerfil = true;
        if (!(_perfil.ItemsSource is List<string> old && old.SequenceEqual(s.Profiles))) _perfil.ItemsSource = s.Profiles.ToList();
        _perfil.SelectedItem = s.ActiveProfile;
        _syncPerfil = false;
        _placa.Text = (s.Hardware?.Board ?? "").ToUpperInvariant();

        Color c; string text;
        if (s.SafetyActive) { c = Hud.Danger; text = "Segurança: tudo no máximo"; }
        else if (s.Paused) { c = Hud.Warn; text = "Pausado: BIOS no controle"; }
        else if (s.Recording is { } r) { c = Hud.Red; text = $"Gravando {r.Name} · {r.Seconds / 60}:{r.Seconds % 60:00}"; }
        else if (s.Fans.Any(f => f.Alert)) { c = Hud.Warn; text = "Ventoinha parada?"; }
        else { c = Hud.Good; text = "Tudo funcionando"; }
        PintarStatus(c, text);

        var pc = (StackPanel)_pausar.Content!;
        ((Icone)pc.Children[0]).Kind = s.Paused ? Icone.Tipo.Play : Icone.Tipo.Pausa;
        ((TextBlock)pc.Children[1]).Text = s.Paused ? "Retomar controle" : "Pausar";
        _pausar.Background = Hud.B(s.Paused ? Hud.Alpha(Hud.Warn, .2) : Hud.Surface2);
        _pausar.BorderBrush = Hud.B(s.Paused ? Hud.Warn : Hud.HudBorder);

        PaginaAtual?.Leitura(s);
    }

    void PintarStatus(Color c, string text)
    {
        _statusText.Text = text;
        _statusText.Foreground = Hud.B(Hud.Mix(c, Hud.Text, .15));
        _statusDot.Background = Hud.B(c);
        _statusDot.BoxShadow = new BoxShadows(new BoxShadow { Blur = 8, Color = Hud.Alpha(c, .9) });
        _status.Background = Hud.B(Hud.Alpha(c, .1));
        _status.BorderBrush = Hud.B(Hud.Alpha(c, .45));
    }

    // ================= Avisos =================

    void Evento(JsonElement e)
    {
        string title = e.S("title") ?? "Central do PC", text = e.S("text") ?? "";
        string? page = e.S("page");
        Aviso(title, text, e.B("urgent"), page);
    }

    public void Aviso(string titulo, string texto, bool urgente = false, string? pagina = null)
    {
        Toast? t = null;
        void Fechar() { if (t != null) _avisos.Children.Remove(t); }
        Action? clique = pagina != null && _paginas.ContainsKey(pagina) ? () => Mostrar(pagina) : null;
        t = new Toast(titulo, texto, urgente, clique, Fechar);
        _avisos.Children.Insert(0, t);
        while (_avisos.Children.Count > 4) _avisos.Children.RemoveAt(_avisos.Children.Count - 1);
        DispatcherTimer.RunOnce(Fechar, TimeSpan.FromSeconds(urgente ? 20 : 9));
    }

    // Desligamento agendado (o celular ou o horário marcado): faixa com contagem e Cancelar
    void MontarFaixa()
    {
        var cancel = Hud.Btn("Cancelar", Icone.Tipo.Fechar, Hud.Danger);
        cancel.Click += (_, _) => _ = Acao.Rodar(async api => { _power = await api.PostAsync<PowerDto>("/api/power", new { action = "cancel" }); _powerAt = DateTime.UtcNow; TickDesligamento(); });
        _faixa.Child = Hud.Row(14, new Icone(Icone.Tipo.Desligar, Hud.Danger) { Width = 18, Height = 18 }, _faixaText, cancel);
        _faixa.Padding = new Thickness(16, 8, 8, 8);
        _faixa.CornerRadius = new CornerRadius(12);
        _faixa.Background = Hud.B(Hud.Mix(Hud.Surface, Hud.Danger, .16));
        _faixa.BorderBrush = Hud.B(Hud.Alpha(Hud.Danger, .7));
        _faixa.BorderThickness = new Thickness(1.2);
        _faixa.BoxShadow = new BoxShadows(new BoxShadow { Blur = 22, Color = Hud.Alpha(Hud.Danger, .35) });
    }

    int _tick;
    void TickDesligamento()
    {
        if (Conexao.Atual.State == Conexao.Estado.Conectado && ++_tick % 3 == 0)
            _ = Task.Run(async () =>
            {
                var p = await Acao.Pegar(api => api.GetAsync<PowerDto>("/api/power"), silencioso: true);
                Dispatcher.UIThread.Post(() => { if (p != null) { _power = p; _powerAt = DateTime.UtcNow; } });
            });
        var pend = _power?.Pending;
        if (pend == null || Conexao.Atual.State != Conexao.Estado.Conectado) { _faixa.IsVisible = false; return; }
        int left = Math.Max(0, (pend.SecondsLeft ?? 0) - (int)(DateTime.UtcNow - _powerAt).TotalSeconds);
        string acao = pend.Action switch { "restart" => "reiniciar", "sleep" => "suspender", "lock" => "bloquear", _ => "desligar" };
        _faixaText.Text = $"O PC vai {acao} em {left / 60}:{left % 60:00}" + (string.IsNullOrEmpty(pend.Reason) ? "" : $" · {pend.Reason}");
        _faixa.IsVisible = true;
    }

    // ================= Sem serviço / sem permissão =================

    readonly TextBlock _capaTitulo = Hud.Head("", 20);
    readonly TextBlock _capaTexto = Hud.Sub("", 13.5);
    readonly TextBlock _capaErro = Hud.T("", 12, Hud.Danger, wrap: true);
    readonly StackPanel _capaBotoes = Hud.Row(10);
    readonly Icone _capaIcone = new(Icone.Tipo.Alerta, Hud.Warn) { Width = 40, Height = 40, HorizontalAlignment = HorizontalAlignment.Left };

    void MontarCapa()
    {
        var card = new Cartao(Hud.Col(14, _capaIcone, _capaTitulo, _capaTexto, _capaErro, _capaBotoes), Hud.Warn, Hud.Warn)
        {
            Width = 600, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Padding = new Thickness(26, 22),
        };
        _capa.Background = Hud.B(Hud.Alpha(Hud.Back, .86));
        _capa.Child = card;
    }

    public void SimularEstado(Conexao.Estado estado, string? erro)
    {
        _estadoSimulado = estado; _erroSimulado = erro;
        AtualizarEstado();
    }

    bool _avisouServico;

    void AtualizarEstado()
    {
        var c = Conexao.Atual;
        var estado = _estadoSimulado ?? c.State;
        string? erro = _estadoSimulado != null ? _erroSimulado : c.Erro;
        if (estado == Conexao.Estado.Conectado)
        {
            _capa.IsVisible = false;
            PaginaAtual?.Mostrada();
            // AppImage novo e serviço instalado da versão anterior: avisa uma vez
            string? sv = c.Info?.S("version");
            if (!_avisouServico && Atualizacao.ServicoAtrasado(sv))
            {
                _avisouServico = true;
                Aviso("Atualize o serviço", $"O serviço instalado é a versão {sv} e esta janela é a {AppInfo.Version}. Clique para atualizar em Configurações › Sobre.", true, "Configurações");
            }
            return;
        }
        _capa.IsVisible = true;
        _capaErro.IsVisible = false;
        _capaBotoes.Children.Clear();
        PintarStatus(Hud.Slate, "Sem conexão");
        Button Botao(string text, Icone.Tipo icon, Func<Task<string?>> action, bool primary = true)
        {
            var b = Hud.Btn(text, icon, primary: primary);
            b.Click += async (_, _) =>
            {
                b.IsEnabled = false;
                var err = await action();
                b.IsEnabled = true;
                if (err != null) { _capaErro.Text = err; _capaErro.IsVisible = true; }
            };
            return b;
        }
        switch (estado)
        {
            case Conexao.Estado.Procurando:
                _capaIcone.Kind = Icone.Tipo.Relogio; _capaIcone.Color = Hud.Accent;
                _capaTitulo.Text = "CONECTANDO AO SERVIÇO…";
                _capaTexto.Text = "A janela conversa com o serviço da Central do PC, que controla as ventoinhas mesmo com ela fechada.";
                break;
            case Conexao.Estado.SemPermissao:
                _capaIcone.Kind = Icone.Tipo.Alerta; _capaIcone.Color = Hud.Warn;
                _capaTitulo.Text = "FALTA LIBERAR O ACESSO";
                _capaTexto.Text = "A chave do serviço só pode ser lida pelos administradores do PC. Clique abaixo e digite a sua senha uma vez: a janela guarda a chave só para o seu usuário.";
                _capaBotoes.Children.Add(Botao("Liberar acesso", Icone.Tipo.Check, () => c.UnlockAsync()));
                break;
            default:
                _capaIcone.Kind = Icone.Tipo.Desligar; _capaIcone.Color = Hud.Warn;
                if (erro == "nao-instalado")
                {
                    _capaTitulo.Text = "O SERVIÇO NÃO ESTÁ INSTALADO";
                    _capaTexto.Text = "É ele que lê os sensores e controla as ventoinhas (roda como administrador, mesmo com a janela fechada). Clique para instalar: o Linux vai pedir a sua senha.";
                    _capaBotoes.Children.Add(Botao("Instalar o serviço", Icone.Tipo.Download, () => c.InstallServiceAsync()));
                }
                else if (erro == "parado" || erro == null)
                {
                    _capaTitulo.Text = "O SERVIÇO ESTÁ DESLIGADO";
                    _capaTexto.Text = "Sem ele as ventoinhas ficam com a BIOS. Clique para ligar (e deixar ligado quando o PC iniciar): o Linux vai pedir a sua senha.";
                    _capaBotoes.Children.Add(Botao("Ligar o serviço", Icone.Tipo.Play, () => c.StartServiceAsync()));
                }
                else
                {
                    _capaTitulo.Text = "O SERVIÇO NÃO RESPONDEU";
                    _capaTexto.Text = "Ele está rodando, mas a conexão com a janela falhou. Ele tenta de novo sozinho.";
                    _capaErro.Text = erro; _capaErro.IsVisible = true;
                }
                break;
        }
        var again = Hud.Btn("Tentar de novo", Icone.Tipo.Atualizar);
        again.Click += (_, _) => { _estadoSimulado = null; c.Restart(); };
        _capaBotoes.Children.Add(again);
    }

    // ================= Fotos (F12) =================

    /// <summary>Salva uma imagem de cada aba em ~/Imagens (para mandar quando algo estiver estranho).</summary>
    async Task SalvarFotos()
    {
        try
        {
            string pics = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
            if (string.IsNullOrEmpty(pics)) pics = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string dir = Path.Combine(pics, "CentralDoPC-prints", DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss"));
            Directory.CreateDirectory(dir);
            string current = _atual;
            int n = 1;
            var size = new PixelSize((int)Bounds.Width, (int)Bounds.Height);
            foreach (var name in NomesPaginas)
            {
                Mostrar(name);
                await Task.Delay(name == "Gabinete" ? 1500 : 700);
                using var bmp = new RenderTargetBitmap(size, new Vector(96, 96));
                bmp.Render(this);
                bmp.Save(Path.Combine(dir, $"{n++}-{name}.png"));
            }
            Mostrar(current);
            Hud.Open(dir);
            Aviso("Imagens salvas", dir);
        }
        catch (Exception ex) { Aviso("Não consegui salvar as imagens", ex.Message, true); }
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        _energia.Stop();
        Conexao.Atual.Stop();
    }
}
