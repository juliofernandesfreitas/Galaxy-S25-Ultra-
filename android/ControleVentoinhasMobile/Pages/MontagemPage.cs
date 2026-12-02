using System.Globalization;
using Microsoft.Maui.Controls.Shapes;
using ControleVentoinhas;
using ControleVentoinhasMobile.Services;
using ControleVentoinhasMobile.Views;

namespace ControleVentoinhasMobile.Pages;

/// <summary>
/// Assistente de montagem: o PC testa cada ventoinha em cada lugar do gabinete Hayom (e nos dois sentidos) na
/// simulação dos fluidos e mostra as melhores. A montagem escolhida aparece no gabinete 3D.
/// </summary>
public sealed class MontagemPage : LivePage
{
    static readonly CultureInfo Br = new("pt-BR");
    readonly Chassis3DView _view = new() { HeightRequest = 360 };
    readonly Button _go;
    readonly ProgressBar _bar = Ui.Meter(Ui.Good);
    readonly Label _summary = new() { FontFamily = Ui.FontBody, FontSize = 16, TextColor = Ui.Text };
    readonly Label _meta = Ui.Sub("", 13);
    readonly VerticalStackLayout _plans = new() { Spacing = 10 };
    readonly Label _planTitle = new() { FontFamily = Ui.FontHudBold, FontSize = 18, TextColor = Ui.Good };
    readonly Label _why = new() { FontFamily = Ui.FontBody, FontSize = 15, TextColor = Ui.Text };
    readonly VerticalStackLayout _steps = new() { Spacing = 6 };
    readonly Label _nums = new() { FontFamily = Ui.FontMono, FontSize = 13.5, TextColor = Ui.SubText };
    readonly View _detail;
    readonly List<(Border card, MountPlan plan)> _cards = new();
    DateTime? _shown;
    MountPlan? _sel;

    public MontagemPage() : base("Assistente de montagem", "Menu")
    {
        _go = new Button { Text = "✦  ACHAR A MELHOR MONTAGEM", FontFamily = Ui.FontHudBold, FontSize = 16, CharacterSpacing = 1.6, CornerRadius = 4, HeightRequest = 54, BackgroundColor = Ui.Good, TextColor = Ui.OnAccent };
        _go.Clicked += async (_, _) => await StartAsync();
        _bar.IsVisible = false;
        Body.Add(Ui.Sub("O PC testa cada ventoinha em cada lugar do gabinete (frente, topo e traseira) e nos dois sentidos, com o ar de um jogo, e mostra as melhores. Toque numa para ver no 3D.", 14));
        Body.Add(new ContentView { HeightRequest = 10 });
        Body.Add(Ui.Card(new VerticalStackLayout { Spacing = 8, Children = { _go, _bar, _summary, _meta } }, 16, Ui.Good));
        Body.Add(Ui.Section("Montagens", Ui.Good));
        Body.Add(_plans);
        Body.Add(Ui.Section("No gabinete 3D", Ui.Teal));
        Body.Add(Ui.Card(_view, 4));
        _detail = Ui.Card(new VerticalStackLayout { Spacing = 8, Children = { _planTitle, _why, _steps, _nums } }, 16, Ui.Good);
        Body.Add(new ContentView { HeightRequest = 12 });
        Body.Add(_detail);
        _detail.IsVisible = false;
    }

    protected override int PollSeconds => 1;

    protected override async Task PollAsync()
    {
        var s = await Call(a => a.GetAsync<MountState>("/api/montagem"), quiet: true);
        if (s != null) Show(s);
    }

    protected override void Render(StatusDto s) => _view.Update(s);

    async Task StartAsync()
    {
        var s = await Call(a => a.PostAsync<MountState>("/api/montagem", new { }));
        if (s != null) Show(s);
    }

    void Show(MountState s)
    {
        _go.IsEnabled = !s.Busy;
        _go.Text = s.Busy ? $"SIMULANDO… {s.Progress * 100:0}%" : s.Report == null ? "✦  ACHAR A MELHOR MONTAGEM" : "✦  SIMULAR DE NOVO";
        _bar.IsVisible = s.Busy;
        _bar.Progress = s.Progress;
        var r = s.Report;
        if (s.Error != null) { _summary.Text = s.Error; _summary.TextColor = Ui.Danger; }
        else { _summary.TextColor = Ui.Text; _summary.Text = r?.Summary ?? (s.Busy ? "Simulando o ar de cada montagem…" : "Ainda não simulado."); }
        _meta.Text = r == null ? "" : $"{r.Tested} montagens testadas, {r.Simulated} na simulação dos fluidos · {r.CpuW:0} W no processador e {r.GpuW:0} W na placa de vídeo · {r.Seconds:0} s";
        if (r == null || r.At == _shown) return;
        _shown = r.At;
        _plans.Clear();
        _cards.Clear();
        for (int i = 0; i < r.Plans.Count; i++)
        {
            var p = r.Plans[i];
            var c = p.Current ? Ui.Slate : i == 1 ? Ui.Good : i == 2 ? Ui.Teal : Ui.Accent;
            var card = PlanCard(p, c);
            _cards.Add((card, p));
            _plans.Add(card);
        }
        Select(r.Plans.Count > 1 ? r.Plans[1] : r.Plans[0]);
    }

    Border PlanCard(MountPlan p, Color c)
    {
        var head = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto) } };
        head.Add(new Label { Text = p.Title.ToUpperInvariant(), FontFamily = Ui.FontHudBold, FontSize = 17, CharacterSpacing = 1.2, TextColor = Ui.Text, VerticalOptions = LayoutOptions.Center }, 0, 0);
        head.Add(Badge(p.Badge, c), 1, 0);
        string sub = p.Current ? p.Why : p.Steps.Count > 0 ? p.Steps[0] : p.Why;
        var col = new VerticalStackLayout { Spacing = 4, Children = { head, new Label { Text = sub, FontFamily = Ui.FontBody, FontSize = 14, TextColor = Ui.SubText, MaxLines = 3, LineBreakMode = LineBreakMode.TailTruncation } } };
        var b = new Border
        {
            BackgroundColor = Ui.Surface, Stroke = Ui.HudBorder, StrokeThickness = 1, StrokeShape = new RoundRectangle { CornerRadius = 6 },
            Padding = new Thickness(14, 12), Content = col,
        };
        b.GestureRecognizers.Add(new TapGestureRecognizer { Command = new Command(() => { try { HapticFeedback.Default.Perform(HapticFeedbackType.Click); } catch { } Select(p); }) });
        return b;
    }

    void Select(MountPlan p)
    {
        _sel = p;
        for (int i = 0; i < _cards.Count; i++)
        {
            bool on = ReferenceEquals(_cards[i].plan, p);
            var c = _cards[i].plan.Current ? Ui.Slate : i == 1 ? Ui.Good : i == 2 ? Ui.Teal : Ui.Accent;
            _cards[i].card.Stroke = on ? c : Ui.HudBorder;
            _cards[i].card.StrokeThickness = on ? 2 : 1;
            _cards[i].card.BackgroundColor = on ? c.WithAlpha(0.10f) : Ui.Surface;
        }
        _view.CaseOverride = p.Current ? null : p.ToSetup(LiveService.Instance.Status?.Case ?? CaseSetup.Default());
        if (LiveService.Instance.Status is { } st) _view.Update(st);
        _detail.IsVisible = true;
        _planTitle.Text = p.Title.ToUpperInvariant();
        _planTitle.TextColor = p.Current ? Ui.SubText : Ui.Good;
        _why.Text = p.Why;
        _steps.Clear();
        int n = 0;
        foreach (var s in p.Steps)
        {
            bool tip = s.StartsWith("Dica");
            _steps.Add(new Label { Text = tip ? s : $"{++n}. {s}", FontFamily = Ui.FontBody, FontSize = tip ? 13 : 15, TextColor = tip ? Ui.SubText : Ui.Text, Margin = tip ? new Thickness(0, 4, 0, 0) : 0 });
        }
        string F(float v, string f) => v.ToString(f, Br);
        _nums.Text = $"Ar no processador: {F(p.CpuAirC, "0.0")} °C ({F(p.CpuDeltaC, "+0.0;−0.0;0.0")})\n" +
                     $"Ar na placa de vídeo: {F(p.GpuAirC, "0.0")} °C ({F(p.GpuDeltaC, "+0.0;−0.0;0.0")})\n" +
                     $"Pressão: {F(p.PressurePa, "+0.0;−0.0;0.0")} Pa · {F(p.UnfilteredPct, "0")}% sem filtro · {F(p.ThroughCfm, "0")} CFM";
    }
}
