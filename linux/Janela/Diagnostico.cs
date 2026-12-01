using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using ControleVentoinhas;
using ControleVentoinhasMobile.Services;

namespace CentralDoPC.Janela;

/// <summary>
/// Diagnóstico com um toque: o serviço olha temperaturas, ventoinhas, discos, RAM, drivers e sistema (e a IA revisa)
/// e devolve a lista do que melhorar. O mesmo resultado aparece no celular.
/// </summary>
public sealed class DiagnosticoJanela : Window
{
    readonly Button _go = Hud.Btn("Diagnosticar agora", Icone.Tipo.Lupa, primary: true);
    readonly NotaAnel _anel = new() { Width = 132, Height = 132 };
    readonly TextBlock _resumo = Hud.T("", 16, Hud.Text, FontWeight.SemiBold, wrap: true);
    readonly TextBlock _meta = Hud.T("", 11.5, Hud.SubText, font: Hud.Mono, wrap: true);
    readonly TextBlock _passo = Hud.T("", 12.5, Hud.SubText, wrap: true);
    readonly StackPanel _lista = new() { Spacing = 8 };
    readonly DispatcherTimer _poll;
    DiagReport? _mostrado;
    /// <summary>Terminou e mostrou um resultado (para as fotos de prévia).</summary>
    public bool Pronto { get; private set; }

    public DiagnosticoJanela()
    {
        Title = "Diagnóstico · Central do PC";
        Width = 780; Height = 780; MinWidth = 560; MinHeight = 480;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = Hud.B(Hud.Back);

        var texto = Hud.Col(6, _resumo, _meta, Hud.Row(12, _go), _passo);
        texto.VerticalAlignment = VerticalAlignment.Center;
        var topo = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        topo.Children.Add(_anel);
        Grid.SetColumn(texto, 1);
        texto.Margin = new Thickness(18, 0, 0, 0);
        topo.Children.Add(texto);
        var cab = new Cartao(Hud.Col(10, Hud.CardTitle("Diagnóstico com um toque", "Temperaturas, ventoinhas, discos, RAM, drivers e sistema", Hud.Teal), topo), Hud.Teal);

        Content = new Panel
        {
            Children =
            {
                new HudFundo(),
                new ScrollViewer { Content = new Border { Padding = new Thickness(18), Child = Hud.Col(14, cab, _lista) } },
            },
        };
        _go.Click += (_, _) => _ = Comecar();
        _poll = new DispatcherTimer(TimeSpan.FromSeconds(0.7), DispatcherPriority.Background, (_, _) => _ = Ler());
        Opened += async (_, _) =>
        {
            var st = await Ler();
            if (st is { Busy: false } && (st.Report == null || (DateTime.Now - st.Report.At).TotalHours > 1)) await Comecar();
        };
        Closed += (_, _) => _poll.Stop();
    }

    async Task Comecar()
    {
        DiagState? st = null;
        if (await Acao.Rodar(async api => st = await api.PostAsync<DiagState>("/api/diagnostico", new { }), "O diagnóstico não começou"))
        {
            if (st != null) Mostrar(st);
            _poll.Start();
        }
    }

    async Task<DiagState?> Ler()
    {
        var st = await Acao.Pegar(api => api.GetAsync<DiagState>("/api/diagnostico"), silencioso: true);
        if (st == null) return null;
        Mostrar(st);
        if (st.Busy) _poll.Start(); else _poll.Stop();
        return st;
    }

    void Mostrar(DiagState st)
    {
        _go.IsEnabled = !st.Busy;
        ((StackPanel)_go.Content!).Children.OfType<TextBlock>().Last().Text = st.Busy ? "Diagnosticando…" : st.Report == null ? "Diagnosticar agora" : "Diagnosticar de novo";
        _passo.Foreground = Hud.B(st.Error != null ? Hud.Danger : Hud.SubText);
        _passo.Text = st.Busy ? st.Step ?? "Lendo o PC…" : st.Error ?? (st.AiConfigured ? "IA: " + st.AiName : "Sem IA: só as regras do programa (configure em Configurações › Assistente de IA).");
        _anel.Ocupado = st.Busy;
        if (st.Busy) Pronto = false; else if (st.Report != null && _mostrado == st.Report) Pronto = true;
        var r = st.Report;
        if (r == null)
        {
            _anel.Nota = null;
            _resumo.Text = st.Busy ? "Olhando tudo…" : "Toque em Diagnosticar para ver o que melhorar no PC.";
            _meta.Text = "";
            return;
        }
        _anel.Nota = r.Score;
        _resumo.Text = r.Summary;
        string quando = r.At.Date == DateTime.Today ? $"hoje às {r.At:HH:mm}" : r.At.ToString("dd/MM 'às' HH:mm");
        _meta.Text = $"{quando} · {(r.ByAi ? "revisado por " + r.AiName : "regras do programa")} · {r.Seconds:0.#} s" + (st.PreviousScore is int p ? $" · antes: {p}" : "");
        if (_mostrado != null && _mostrado.At == r.At) return;
        _mostrado = r;
        Pronto = !st.Busy;
        _lista.Children.Clear();
        if (r.AiNote != null) _lista.Children.Add(Item(new DiagItem { Level = DiagLevels.Dica, Area = "Sistema", Title = "Sem a revisão da IA", Detail = r.AiNote }, Hud.SubText, "AVISO"));
        foreach (var it in r.Items) _lista.Children.Add(Item(it, Cor(it.Level), DiagLevels.Label(it.Level).ToUpperInvariant()));
        if (r.Facts.Count > 0)
            _lista.Children.Add(new Cartao(Hud.Col(4, new Control[] { Hud.Head("O que foi olhado", 13) }
                .Concat(r.Facts.Select(f => (Control)Hud.T($"{f.Area} · {f.Label}: {f.Value}", 11.5, Hud.SubText, wrap: true))).ToArray()), Hud.Slate));
    }

    public static Color Cor(string level) => level switch
    {
        DiagLevels.Critico => Hud.Danger, DiagLevels.Atencao => Hud.Warn, DiagLevels.Dica => Hud.Sky, _ => Hud.Good,
    };

    static Control Item(DiagItem it, Color c, string selo)
    {
        var col = Hud.Col(4,
            Hud.Row(10, Hud.Chip(selo, c, size: 9.5), Hud.T(it.Area, 11.5, Hud.SubText)),
            Hud.T(it.Title, 14.5, Hud.Text, FontWeight.SemiBold, wrap: true));
        if (!string.IsNullOrEmpty(it.Detail)) col.Children.Add(Hud.T(it.Detail, 12.5, Hud.SubText, wrap: true));
        if (!string.IsNullOrEmpty(it.Action)) col.Children.Add(Hud.T("→ " + it.Action, 12.5, Hud.Mix(c, Hud.Text, .25), FontWeight.SemiBold, wrap: true));
        return new Border
        {
            Child = col, Padding = new Thickness(16, 12, 14, 12), CornerRadius = new CornerRadius(10),
            Background = Hud.B(Hud.Mix(Hud.Surface, c, .07)), BorderBrush = Hud.B(Hud.Alpha(c, .45)), BorderThickness = new Thickness(4, 1, 1, 1),
        };
    }
}

/// <summary>Anel da nota (0 a 100); gira enquanto o diagnóstico roda.</summary>
public sealed class NotaAnel : Control
{
    int? _nota;
    bool _ocupado;
    double _ang;
    readonly DispatcherTimer _gira;

    public NotaAnel()
    {
        _gira = new DispatcherTimer(TimeSpan.FromMilliseconds(1000 / 75.0), DispatcherPriority.Render, (_, _) => { _ang = (_ang + 5) % 360; InvalidateVisual(); });
    }

    public int? Nota { get => _nota; set { _nota = value; InvalidateVisual(); } }
    public bool Ocupado { get => _ocupado; set { _ocupado = value; _gira.IsEnabled = value; InvalidateVisual(); } }

    public static Color CorDa(int n) => n >= 80 ? Hud.Good : n >= 55 ? Hud.Warn : Hud.Danger;

    public override void Render(DrawingContext g)
    {
        double d = Math.Min(Bounds.Width, Bounds.Height) - 14;
        var c = new Point(Bounds.Width / 2, Bounds.Height / 2);
        g.DrawEllipse(null, new Pen(Hud.B(Hud.Grid), 10), c, d / 2, d / 2);
        var cor = _nota is int n ? CorDa(n) : Hud.Teal;
        double ini = _ocupado ? _ang - 90 : -90, var = _ocupado ? 80 : _nota is int s ? Math.Max(2, 360.0 * s / 100) : 0;
        if (var > 0) g.DrawGeometry(null, new Pen(Hud.B(_ocupado ? Hud.Teal : cor), 10, lineCap: PenLineCap.Round), Arco(c, d / 2, ini, var));
        var big = Draw.Text(_ocupado ? "…" : _nota?.ToString() ?? "--", 34, _ocupado ? Hud.Teal : cor, Hud.Mono, FontWeight.Bold);
        g.DrawText(big, new Point(c.X - big.Width / 2, c.Y - big.Height / 2 - 6));
        var sub = Draw.Text(_ocupado ? "olhando" : "de 100", 11, Hud.SubText);
        g.DrawText(sub, new Point(c.X - sub.Width / 2, c.Y + 18));
    }

    static Geometry Arco(Point c, double r, double startDeg, double sweepDeg)
    {
        if (sweepDeg >= 359.9) return new EllipseGeometry(new Rect(c.X - r, c.Y - r, 2 * r, 2 * r));
        double a0 = startDeg * Math.PI / 180, a1 = (startDeg + sweepDeg) * Math.PI / 180;
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(new Point(c.X + r * Math.Cos(a0), c.Y + r * Math.Sin(a0)), false);
            ctx.ArcTo(new Point(c.X + r * Math.Cos(a1), c.Y + r * Math.Sin(a1)), new Size(r, r), 0, sweepDeg > 180, SweepDirection.Clockwise);
        }
        return g;
    }
}
