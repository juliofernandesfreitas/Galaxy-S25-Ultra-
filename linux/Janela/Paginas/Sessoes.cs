using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using ControleVentoinhasMobile.Services;

namespace CentralDoPC.Janela;

/// <summary>
/// Aba Sessões: o datalog de cada jogo (temperaturas, rotação e consumo), com relatório em PDF, CSV e a análise da IA.
/// </summary>
public sealed class PaginaSessoes : Pagina
{
    public override string Nome => "Sessões";

    readonly Button _gravar = Hud.Btn("Gravar agora", Icone.Tipo.Play, Hud.Lime, primary: true);
    readonly TextBlock _gravando = Hud.T("", 12.5, Hud.SubText, font: Hud.Mono);
    readonly ToggleSwitch _auto = Hud.Toggle(true, Hud.Lime);
    readonly ToggleSwitch _jogos = Hud.Toggle(true, Hud.Lime);
    readonly TextBox _apps = new() { Watermark = "ex.: blender, obs, davinci-resolve", Width = 340 };
    readonly NumericUpDown _keep = new() { Minimum = 5, Maximum = 500, Increment = 5, FormatString = "0", Width = 110 };
    readonly StackPanel _lista = new() { Spacing = 8 };
    readonly StackPanel _detalhe = new() { Spacing = 12 };
    readonly TextBlock _vazio = Hud.Sub("Nenhuma sessão gravada ainda. Abra um jogo (com a gravação automática ligada) ou clique em Gravar agora.", 13);
    readonly Grid _grid = new();
    readonly DispatcherTimer _timer;
    SessionsDto? _dados;
    string? _sel;
    bool _lendo, _loading, _datalogLido;
    string _listaForma = "", _detForma = "";

    public PaginaSessoes()
    {
        var head = new DockPanel();
        var rec = Hud.Row(12, _gravando, _gravar);
        DockPanel.SetDock(rec, Dock.Right);
        head.Children.Add(rec);
        head.Children.Add(Hud.CardTitle("Sessões", "Datalog de cada jogo: temperaturas, ventoinhas e consumo", Hud.Lime));
        var prefs = new WrapPanel { Orientation = Orientation.Horizontal };
        Control Pref(string text, Control c) { var r = Hud.Row(8, c, Hud.T(text, 12.5)); r.Margin = new Thickness(0, 4, 24, 4); return r; }
        prefs.Children.Add(Pref("Gravar sozinho quando um jogo abrir", _auto));
        prefs.Children.Add(Pref("Detectar jogos (Steam, Proton, Lutris, Heroic)", _jogos));
        var apps = Hud.Row(8, Hud.T("Programas que também contam:", 12.5), _apps);
        apps.Margin = new Thickness(0, 4, 24, 4);
        prefs.Children.Add(apps);
        var keep = Hud.Row(8, Hud.T("Guardar as últimas", 12.5), _keep, Hud.T("sessões", 12.5));
        keep.Margin = new Thickness(0, 4, 0, 4);
        prefs.Children.Add(keep);
        var top = new Cartao(Hud.Col(10, head, prefs), Hud.Lime);

        _auto.IsCheckedChanged += (_, _) => SalvarDatalog();
        _jogos.IsCheckedChanged += (_, _) => SalvarDatalog();
        _keep.ValueChanged += (_, _) => SalvarDatalog();
        _apps.LostFocus += (_, _) => SalvarDatalog();
        _apps.KeyDown += (_, e) => { if (e.Key == Key.Enter) SalvarDatalog(); };
        _gravar.Click += (_, _) =>
        {
            bool on = _dados?.Recording == null;
            _ = Acao.Rodar(async api => { _dados = await api.PostAsync<SessionsDto>("/api/sessions/record", new { on }); Montar(); }, "Não mudei a gravação");
        };

        var listCard = new Cartao(Hud.Col(10, Hud.CardTitle("Gravadas", "As mais novas primeiro", Hud.Lime), _vazio, _lista), Hud.Lime);
        var detCard = new Cartao(_detalhe, Hud.Sky);
        _grid.ColumnDefinitions = new ColumnDefinitions("380,*");
        _grid.Children.Add(listCard);
        detCard.Margin = new Thickness(14, 0, 0, 0);
        Grid.SetColumn(detCard, 1);
        _grid.Children.Add(detCard);
        Content = Rolagem(Hud.Col(14, top, _grid));
        _timer = new DispatcherTimer(TimeSpan.FromSeconds(3), DispatcherPriority.Background, (_, _) => _ = Ler());
    }

    public override void Mostrada() { _ = Ler(); _timer.Start(); }
    public override void Escondida() => _timer.Stop();

    async Task Ler()
    {
        if (_lendo || Api == null) return;
        _lendo = true;
        try
        {
            if (!_datalogLido)
            {
                var j = await Acao.Json(api => api.GetAsync<JsonElement>("/api/local/datalog"), silencioso: true);
                if (j is JsonElement d)
                {
                    _datalogLido = true;
                    _loading = true;
                    _auto.IsChecked = d.B("autoRecord", true);
                    _jogos.IsChecked = d.B("detectGames", true);
                    _apps.Text = string.Join(", ", d.Strs("apps"));
                    _keep.Value = (decimal)(d.N("keep") ?? 60);
                    _loading = false;
                }
            }
            var s = await Acao.Pegar(api => api.GetAsync<SessionsDto>("/api/sessions"), silencioso: true);
            if (s != null) { _dados = s; Montar(); }
        }
        finally { _lendo = false; }
    }

    void SalvarDatalog()
    {
        if (_loading || !_datalogLido) return;
        var apps = (_apps.Text ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Take(50).ToArray();
        var body = new { autoRecord = _auto.IsChecked == true, detectGames = _jogos.IsChecked == true, apps, keep = (int)(_keep.Value ?? 60) };
        _ = Acao.Rodar(api => api.PostAsync<JsonElement>("/api/local/datalog", body), "Não salvei a opção");
    }

    public override void Leitura(StatusDto s)
    {
        if (s.Recording is { } r)
        {
            _gravando.Text = $"● gravando {r.Name} · {r.Seconds / 60}:{r.Seconds % 60:00}";
            _gravando.Foreground = Hud.B(Hud.Red);
        }
        else { _gravando.Text = ""; }
        PintarGravar(s.Recording != null);
    }

    void PintarGravar(bool rec)
    {
        var sp = (StackPanel)_gravar.Content!;
        ((Icone)sp.Children[0]).Kind = rec ? Icone.Tipo.Pausa : Icone.Tipo.Play;
        ((TextBlock)sp.Children[1]).Text = rec ? "Parar gravação" : "Gravar agora";
        _gravar.Background = Hud.B(rec ? Hud.Danger : Hud.Lime);
    }

    static Color Nivel(int level) => level switch { 0 => Hud.Good, 1 => Hud.Warn, _ => Hud.Danger };

    void Montar()
    {
        var d = _dados;
        if (d == null) return;
        PintarGravar(d.Recording != null);
        _vazio.IsVisible = d.Sessions.Count == 0;
        if (_sel == null || d.Sessions.All(x => x.Id != _sel)) _sel = d.Sessions.FirstOrDefault()?.Id;
        string forma = string.Join("|", d.Sessions.Select(x => x.Id + x.Level + x.Seconds)) + "#" + _sel;
        if (forma != _listaForma)
        {
            _listaForma = forma;
            _lista.Children.Clear();
            foreach (var s in d.Sessions) _lista.Children.Add(Item(s));
        }
        Detalhe(d.Sessions.FirstOrDefault(x => x.Id == _sel));
    }

    Control Item(SessionDto s)
    {
        var c = Nivel(s.Level);
        bool sel = s.Id == _sel;
        var right = Hud.Col(2, Hud.T(s.Duration, 12, Hud.Text, FontWeight.SemiBold, Hud.Mono), Hud.T(s.EnergyWh is float wh ? $"{wh:0} Wh" : "", 10.5, Hud.SubText, font: Hud.Mono));
        right.HorizontalAlignment = HorizontalAlignment.Right;
        var row = new DockPanel();
        DockPanel.SetDock(right, Dock.Right);
        row.Children.Add(right);
        var dot = new Border { Width = 8, Height = 8, CornerRadius = new CornerRadius(4), Background = Hud.B(c), Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
        row.Children.Add(Hud.Row(0, dot, Hud.Col(1, Hud.T(s.Name, 13.5, Hud.Text, FontWeight.SemiBold), Hud.T(s.Start.ToString("ddd dd/MM · HH:mm") + (s.Problems > 0 ? $" · {s.Problems} alerta(s)" : ""), 11, Hud.SubText))));
        var b = new Border
        {
            Child = row, Padding = new Thickness(12, 9), CornerRadius = new CornerRadius(9), Cursor = new Cursor(StandardCursorType.Hand),
            Background = Hud.B(sel ? Hud.Mix(Hud.Surface2, Hud.Lime, .14) : Hud.Surface2), BorderBrush = Hud.B(sel ? Hud.Lime : Hud.HudBorder), BorderThickness = new Thickness(sel ? 1.4 : 1),
        };
        var id = s.Id;
        b.PointerReleased += (_, _) => { _sel = id; _detForma = ""; Montar(); };
        return b;
    }

    void Detalhe(SessionDto? s)
    {
        string forma = s == null ? "" : $"{s.Id}|{s.AiBusy}|{s.AiText?.Length}|{s.AiError}|{s.Seconds}|{s.HasPdf}";
        if (forma == _detForma && _detalhe.Children.Count > 0) return;
        _detForma = forma;
        _detalhe.Children.Clear();
        if (s == null)
        {
            _detalhe.Children.Add(Hud.CardTitle("Detalhes", null, Hud.Sky));
            _detalhe.Children.Add(Hud.Sub("Escolha uma sessão na lista.", 13));
            return;
        }
        var c = Nivel(s.Level);
        var acoes = Hud.Row(8);
        var pdf = Hud.Btn("Relatório PDF", Icone.Tipo.Download, Hud.Sky, primary: true);
        var csv = Hud.Btn("Planilha CSV", Icone.Tipo.Download);
        var ia = Hud.Btn(s.AiBusy ? "A IA está analisando…" : "Analisar com IA", Icone.Tipo.Faisca);
        ia.IsEnabled = !s.AiBusy;
        var del = Hud.IconBtn(Icone.Tipo.Lixo, "Excluir esta sessão", Hud.Danger);
        acoes.Children.Add(pdf); acoes.Children.Add(csv); acoes.Children.Add(ia); acoes.Children.Add(del);
        pdf.Click += (_, _) => _ = Baixar(s, "pdf");
        csv.Click += (_, _) => _ = Baixar(s, "csv");
        ia.Click += (_, _) => _ = Acao.Rodar(async api => { await api.PostAsync<SessionDto>($"/api/sessions/{ApiClient.Id(s.Id)}/ai"); _detForma = ""; await Ler(); }, "A IA não analisou");
        del.Click += async (_, _) =>
        {
            if (!await Dialogo.Confirmar(JanelaPrincipal.Atual, "Excluir sessão", $"Excluir a sessão \"{s.Name}\" de {s.Start:dd/MM HH:mm}? O PDF e o datalog somem também.", "Excluir", perigo: true)) return;
            if (await Acao.Rodar(api => api.DeleteAsync($"/api/sessions/{ApiClient.Id(s.Id)}"), "Não excluí")) { _sel = null; await Ler(); }
        };
        var head = new DockPanel();
        DockPanel.SetDock(acoes, Dock.Right);
        head.Children.Add(acoes);
        head.Children.Add(Hud.Col(2, Hud.Row(10, Hud.Head(s.Name, 18), Hud.Chip(s.Level == 0 ? "TUDO CERTO" : s.Level == 1 ? "ATENÇÃO" : "PROBLEMA", c)),
            Hud.T($"{s.Start:dddd, dd/MM/yyyy · HH:mm} · {s.Duration} · perfil {s.Profile ?? "—"}" + (s.Exe != null ? $" · {s.Exe}" : ""), 11.5, Hud.SubText)));
        _detalhe.Children.Add(head);

        // Números da sessão
        var tiles = new WrapPanel { Orientation = Orientation.Horizontal };
        void Tile(string label, string value, Color col)
        {
            tiles.Children.Add(new Border
            {
                Child = Hud.Col(2, Hud.T(label, 9.5, Hud.SubText, FontWeight.SemiBold, Hud.Mono), Hud.Num(value, 19, col)),
                Padding = new Thickness(12, 8), Margin = new Thickness(0, 0, 8, 8), CornerRadius = new CornerRadius(8), MinWidth = 140,
                Background = Hud.B(Hud.Mix(Hud.Surface2, col, .06)), BorderBrush = Hud.B(Hud.Alpha(col, .35)), BorderThickness = new Thickness(1),
            });
        }
        Tile("ENERGIA", s.EnergyWh is float e ? $"{e:0} Wh" : "—", Hud.Teal);
        Tile("MÉDIA", s.AvgW is float a ? $"{a:0} W" : "—", Hud.Teal);
        Tile("PICO", s.PeakW is float p ? $"{p:0} W" : "—", Hud.Orange);
        Tile("CUSTO", s.Cost is float cost ? cost.ToString("C2") : "—", Hud.Lime);
        foreach (var st in s.Stats.Where(x => x.Unit == "°C").Take(2)) Tile(Curto(st.Label).ToUpperInvariant(), st.Max is float mx ? $"máx {mx:0}°" : "—", Hud.Heat(st.Max));
        _detalhe.Children.Add(tiles);

        // O que a análise achou
        foreach (var f in s.Findings)
        {
            var fc = Nivel(f.Level);
            _detalhe.Children.Add(new Border
            {
                Child = Hud.ComIcone(new Icone(f.Level == 0 ? Icone.Tipo.Check : Icone.Tipo.Alerta, fc) { Width = 18, Height = 18 },
                    Hud.Col(2, Hud.T(f.Title, 13, Hud.Text, FontWeight.SemiBold, wrap: true), Hud.Sub(f.Detail, 12))),
                Padding = new Thickness(12, 9), CornerRadius = new CornerRadius(8), Background = Hud.B(Hud.Alpha(fc, .08)), BorderBrush = Hud.B(Hud.Alpha(fc, .35)), BorderThickness = new Thickness(1),
            });
        }

        // Tabela de médias e máximas
        var table = new Grid { ColumnDefinitions = new ColumnDefinitions("*,90,90") };
        int row = 0;
        void Cell(string t, int col, Color color, bool bold = false, bool mono = false)
        {
            var tb = Hud.T(t, 12, color, bold ? FontWeight.SemiBold : FontWeight.Normal, mono ? Hud.Mono : null);
            if (col > 0) tb.TextAlignment = TextAlignment.Right;
            tb.Margin = new Thickness(0, 3);
            Grid.SetColumn(tb, col); Grid.SetRow(tb, row);
            table.Children.Add(tb);
        }
        table.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        Cell("LEITURA", 0, Hud.SubText, true, true); Cell("MÉDIA", 1, Hud.SubText, true, true); Cell("MÁXIMA", 2, Hud.SubText, true, true);
        foreach (var st in s.Stats)
        {
            row++;
            table.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            string fmt = st.Unit == "RPM" ? "0" : "0.0";
            Cell(Curto(st.Label), 0, Hud.Text);
            Cell(st.Avg is float av ? $"{av.ToString(fmt)} {st.Unit}" : "—", 1, Hud.SubText, mono: true);
            Cell(st.Max is float mx ? $"{mx.ToString(fmt)} {st.Unit}" : "—", 2, st.Unit == "°C" ? Hud.Heat(st.Max) : Hud.Text, mono: true);
        }
        _detalhe.Children.Add(new TituloHud("Médias e máximas", Hud.Sky));
        _detalhe.Children.Add(table);

        // IA
        if (s.AiBusy || s.AiText != null || s.AiError != null)
        {
            _detalhe.Children.Add(new TituloHud("Análise da IA", Hud.Accent, s.AiBusy ? "PENSANDO…" : null));
            if (s.AiText != null) _detalhe.Children.Add(Hud.T(s.AiText, 13, Hud.Text, wrap: true));
            if (s.AiError != null) _detalhe.Children.Add(Hud.T(s.AiError, 12.5, Hud.Danger, wrap: true));
        }
    }

    static string Curto(string label)
    {
        foreach (var p in new[] { "Placa-mãe: ", "CPU: ", "GPU: " }) if (label.StartsWith(p)) label = label[p.Length..];
        return label.Length > 44 ? label[..44] : label;
    }

    /// <summary>Baixa o PDF ou o CSV para ~/Documentos/Central do PC e abre.</summary>
    async Task Baixar(SessionDto s, string kind)
    {
        string docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        if (string.IsNullOrEmpty(docs)) docs = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string dir = Path.Combine(docs, "Central do PC");
        string name = string.Concat($"Sessão {s.Name} {s.Start:yyyy-MM-dd HH-mm}.{kind}".Split(Path.GetInvalidFileNameChars()));
        string file = Path.Combine(dir, name);
        if (await Acao.Rodar(async api =>
        {
            var bytes = await api.GetBytesAsync($"/api/sessions/{ApiClient.Id(s.Id)}/{kind}");
            Directory.CreateDirectory(dir);
            await File.WriteAllBytesAsync(file, bytes);
        }, kind == "pdf" ? "Não baixei o relatório" : "Não baixei o datalog"))
        {
            Hud.Open(file);
            JanelaPrincipal.Atual?.Aviso(kind == "pdf" ? "Relatório salvo" : "Planilha salva", file);
        }
    }
}
