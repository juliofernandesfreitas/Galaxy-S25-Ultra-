using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using ControleVentoinhasMobile.Services;

namespace CentralDoPC.Janela;

/// <summary>Aba Gráficos: temperaturas, rotação das ventoinhas e consumo ao vivo (1 a 60 minutos).</summary>
public sealed class PaginaGraficos : Pagina
{
    public override string Nome => "Gráficos";

    static readonly int[] Minutos = { 1, 5, 15, 30, 60 };
    readonly Segmentado _periodo = new("1 min", "5 min", "15 min", "30 min", "60 min") { SelectedIndex = 1 };
    readonly (string group, string title, string sub, Color color, GraficoLinhas chart, WrapPanel legend, TextBlock stats)[] _charts;
    readonly HashSet<string> _escondidas = new();
    readonly DispatcherTimer _timer;
    HistoryDto? _h;
    bool _lendo;

    public PaginaGraficos()
    {
        _charts = new[]
        {
            ("temp", "Temperaturas", "Os sensores marcados em Sensores › No gráfico", Hud.Orange, new GraficoLinhas { Unit = "°C", Height = 290 }, new WrapPanel(), Hud.Sub("", 11.5)),
            ("rpm", "Rotação das ventoinhas", "RPM lido de cada ventoinha", Hud.Sky, new GraficoLinhas { Unit = "RPM", Height = 230, FixedMin = 0 }, new WrapPanel(), Hud.Sub("", 11.5)),
            ("power", "Consumo", "Estimativa na tomada e medição do processador e da placa de vídeo", Hud.Teal, new GraficoLinhas { Unit = "W", Height = 200, FixedMin = 0 }, new WrapPanel(), Hud.Sub("", 11.5)),
        };
        var col = Hud.Col(14);
        var head = new DockPanel();
        DockPanel.SetDock(_periodo, Dock.Right);
        _periodo.Colors = Enumerable.Repeat(Hud.Blue, 5).ToArray();
        head.Children.Add(_periodo);
        head.Children.Add(Hud.CardTitle("Gráficos ao vivo", "Passe o mouse para ver os valores · clique na legenda para esconder uma linha", Hud.Blue));
        col.Children.Add(new Cartao(head, Hud.Blue) { Padding = new Thickness(16, 10) });
        foreach (var c in _charts)
        {
            c.stats.FontFamily = Hud.Mono;
            c.stats.FontSize = 11;
            col.Children.Add(new Cartao(Hud.Col(8, Hud.CardTitle(c.title, c.sub, c.color), c.legend, c.chart, c.stats), c.color));
        }
        Content = Rolagem(col);
        foreach (var c in _charts) c.chart.MarkClicked += id => JanelaPrincipal.Atual?.AbrirEvento(id);
        _periodo.Changed += i => { _ = Ler(); };
        _timer = new DispatcherTimer(TimeSpan.FromSeconds(2), DispatcherPriority.Background, (_, _) => _ = Ler());
    }

    public override void Mostrada() { _ = Ler(); _timer.Start(); }
    public override void Escondida() => _timer.Stop();

    async Task Ler()
    {
        if (_lendo || Api == null) return;
        _lendo = true;
        try
        {
            int min = Minutos[Math.Clamp(_periodo.SelectedIndex, 0, Minutos.Length - 1)];
            var h = await Acao.Pegar(api => api.GetAsync<HistoryDto>($"/api/history?minutes={min}&points=300"), silencioso: true);
            if (h != null) { _h = h; Desenhar(); }
        }
        finally { _lendo = false; }
    }

    void Desenhar()
    {
        if (_h == null) return;
        foreach (var (group, _, _, _, chart, legend, stats) in _charts)
        {
            var list = _h.Series.Where(s => s.Group == group).ToList();
            chart.StepSec = Math.Max(0.5, _h.StepMs / 1000.0);
            chart.Series.Clear();
            int i = 0;
            foreach (var s in list)
            {
                var color = Cor(group, s.Key, i++);
                chart.Series.Add(new Serie { Key = s.Key, Label = s.Label, Unit = s.Unit, Color = color, Values = s.Values.ToArray(), Visible = !_escondidas.Contains(s.Key) });
            }
            chart.Marks = _h.Events;
            chart.Refresh();
            Legenda(legend, chart);
            var vis = chart.Series.Where(s => s.Visible).ToList();
            stats.Text = vis.Count == 0 ? "" : string.Join("   ·   ", vis.Take(6).Select(s =>
            {
                var v = s.Values.Where(x => x is float f && float.IsFinite(f)).Select(x => x!.Value).ToList();
                return v.Count == 0 ? $"{Curto(s.Label)}: —" : $"{Curto(s.Label)}: méd {v.Average():0.#} · máx {v.Max():0.#}";
            }));
        }
    }

    internal static Color Cor(string group, string key, int i) => key switch
    {
        "cpu" => Hud.Cpu, "gpu" => Hud.Gpu, "pw:wall" => Hud.Teal, "pw:cpu" => Hud.Cpu, "pw:gpu" => Hud.Gpu,
        _ => group == "rpm" ? Hud.FanColor(i) : Hud.Series[(i + 2) % Hud.Series.Length],
    };

    internal static string Curto(string label)
    {
        var s = label;
        int p = s.IndexOf(" (");
        if (p > 0) s = s[..p];
        p = s.IndexOf(": ");
        if (p > 0 && s.StartsWith("Disco")) s = s[..p];
        return s.Length > 22 ? s[..22] : s;
    }

    void Legenda(WrapPanel w, GraficoLinhas chart)
    {
        var keys = chart.Series.Select(s => s.Key + (s.Visible ? "1" : "0") + s.Label).ToList();
        if (w.Tag is List<string> old && old.SequenceEqual(keys)) return;
        w.Tag = keys;
        w.Children.Clear();
        foreach (var s in chart.Series)
        {
            var key = s.Key;
            var dot = new Border { Width = 10, Height = 10, CornerRadius = new CornerRadius(5), Background = Hud.B(s.Visible ? s.Color : Hud.Alpha(s.Color, .25)), VerticalAlignment = VerticalAlignment.Center };
            var item = new Border
            {
                Child = Hud.Row(6, dot, Hud.T(Curto(s.Label), 11.5, s.Visible ? Hud.Text : Hud.SubText)),
                Padding = new Thickness(8, 3), Margin = new Thickness(0, 0, 6, 4), CornerRadius = new CornerRadius(6),
                Background = Hud.B(s.Visible ? Hud.Alpha(s.Color, .1) : Colors.Transparent), BorderBrush = Hud.B(Hud.Alpha(s.Color, s.Visible ? .5 : .2)),
                BorderThickness = new Thickness(1), Cursor = new Cursor(StandardCursorType.Hand),
            };
            item.PointerReleased += (_, _) =>
            {
                if (!_escondidas.Add(key)) _escondidas.Remove(key);
                Desenhar();
            };
            w.Children.Add(item);
        }
    }
}
