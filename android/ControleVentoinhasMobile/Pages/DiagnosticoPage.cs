using Microsoft.Maui.Controls.Shapes;
using ControleVentoinhas;
using ControleVentoinhasMobile.Services;
using ControleVentoinhasMobile.Views;

namespace ControleVentoinhasMobile.Pages;

/// <summary>
/// Diagnóstico com um toque: o PC olha temperaturas, ventoinhas, discos, RAM, drivers e sistema (e a IA revisa)
/// e devolve a lista do que melhorar, com a nota de 0 a 100. Abrir a tela já começa (se o último tiver mais de 1 hora).
/// </summary>
public sealed class DiagnosticoPage : LivePage
{
    readonly GraphicsView _ring;
    readonly ScoreDrawable _score = new();
    readonly Label _summary = new() { FontFamily = Ui.FontBody, FontSize = 17, TextColor = Ui.Text };
    readonly Label _meta = Ui.Sub("", 13);
    readonly Label _step = Ui.Sub("", 14);
    readonly Button _go;
    readonly VerticalStackLayout _items = new() { Spacing = 10 };
    readonly VerticalStackLayout _facts = new() { Spacing = 2 };
    readonly View _factsCard;
    bool _autoStarted;
    DateTime? _shown;

    public DiagnosticoPage() : base("Diagnóstico", "Mais")
    {
        _ring = new GraphicsView { Drawable = _score, HeightRequest = 150, WidthRequest = 150, BackgroundColor = Colors.Transparent };
        _go = new Button { Text = "🔍  DIAGNOSTICAR AGORA", FontFamily = Ui.FontHudBold, FontSize = 17, CharacterSpacing = 2, CornerRadius = 4, HeightRequest = 54, BackgroundColor = Ui.Teal, TextColor = Ui.OnAccent, Margin = new Thickness(0, 8, 0, 0) };
        _go.Clicked += async (_, _) => await StartAsync();

        Body.Add(Ui.Section("Diagnóstico com um toque", Ui.Teal));
        var top = new Grid { ColumnDefinitions = { new(GridLength.Auto), new(GridLength.Star) }, ColumnSpacing = 14 };
        top.Add(_ring, 0, 0);
        top.Add(new VerticalStackLayout { Spacing = 4, VerticalOptions = LayoutOptions.Center, Children = { _summary, _meta } }, 1, 0);
        Body.Add(Ui.Card(new VerticalStackLayout { Spacing = 6, Children = { Ui.Sub("Temperaturas, ventoinhas, discos, RAM, drivers e sistema.", 14), top, _go, _step } }, 16, Ui.Teal));
        Body.Add(Ui.Section("O que melhorar"));
        Body.Add(_items);
        _factsCard = new VerticalStackLayout { Children = { Ui.Section("O que foi olhado", Ui.Slate), Ui.Card(_facts, 14) } };
        Body.Add(_factsCard);
        _factsCard.IsVisible = false;
    }

    protected override int PollSeconds => 1;

    protected override async Task PollAsync()
    {
        var s = await Call(a => a.GetAsync<DiagState>("/api/diagnostico"), quiet: true);
        if (s == null) return;
        Show(s);
        if (!_autoStarted && !s.Busy && (s.Report == null || (DateTime.Now - s.Report.At).TotalHours > 1))
        {
            _autoStarted = true;
            await StartAsync();
        }
        _autoStarted = true;
    }

    async Task StartAsync()
    {
        var s = await Call(a => a.PostAsync<DiagState>("/api/diagnostico", new { }));
        if (s != null) Show(s);
    }

    public static Color ColorOf(string level) => level switch
    {
        DiagLevels.Critico => Ui.Danger, DiagLevels.Atencao => Ui.Warn, DiagLevels.Dica => Ui.Accent, _ => Ui.Good,
    };

    void Show(DiagState s)
    {
        _go.IsEnabled = !s.Busy;
        _go.Text = s.Busy ? "OLHANDO O PC…" : s.Report == null ? "🔍  DIAGNOSTICAR AGORA" : "🔍  DIAGNOSTICAR DE NOVO";
        _step.Text = s.Busy ? s.Step ?? "Lendo o PC…" : s.Error ?? (s.AiConfigured ? "IA: " + s.AiName : "Sem IA no PC: só as regras do programa.");
        _step.TextColor = s.Error != null ? Ui.Danger : Ui.SubText;
        var r = s.Report;
        if (_score.Busy != s.Busy || _score.Score != r?.Score) { _score.Busy = s.Busy; _score.Score = r?.Score; _ring.Invalidate(); }
        if (r == null)
        {
            _summary.Text = s.Busy ? "Olhando tudo…" : "Toque em Diagnosticar para ver o que melhorar no PC.";
            _meta.Text = "";
            return;
        }
        _summary.Text = r.Summary;
        string when = r.At.Date == DateTime.Today ? $"hoje às {r.At:HH:mm}" : r.At.ToString("dd/MM 'às' HH:mm");
        _meta.Text = $"{when} · {(r.ByAi ? "revisado pela IA" : "regras do programa")}" + (s.PreviousScore is int p ? $" · antes: {p}" : "");
        if (_shown == r.At) return;
        _shown = r.At;
        _items.Clear();
        if (r.AiNote != null) _items.Add(Item(new DiagItem { Level = DiagLevels.Dica, Area = "Sistema", Title = "Sem a revisão da IA", Detail = r.AiNote }, Ui.Slate, "AVISO"));
        foreach (var it in r.Items) _items.Add(Item(it, ColorOf(it.Level), DiagLevels.Label(it.Level)));
        _facts.Clear();
        foreach (var f in r.Facts) _facts.Add(new Label { Text = $"{f.Area} · {f.Label}: {f.Value}", FontFamily = Ui.FontBody, FontSize = 13, TextColor = Ui.SubText });
        _factsCard.IsVisible = r.Facts.Count > 0;
    }

    static View Item(DiagItem it, Color c, string badge)
    {
        var head = new HorizontalStackLayout { Spacing = 10, Children = { Badge(badge, c), new Label { Text = it.Area, FontFamily = Ui.FontBody, FontSize = 13, TextColor = Ui.SubText, VerticalOptions = LayoutOptions.Center } } };
        var col = new VerticalStackLayout { Spacing = 4, Children = { head, new Label { Text = it.Title, FontFamily = Ui.FontHudBold, FontSize = 18, TextColor = Ui.Text } } };
        if (!string.IsNullOrEmpty(it.Detail)) col.Add(new Label { Text = it.Detail, FontFamily = Ui.FontBody, FontSize = 14, TextColor = Ui.SubText });
        if (!string.IsNullOrEmpty(it.Action)) col.Add(new Label { Text = "→ " + it.Action, FontFamily = Ui.FontBody, FontAttributes = FontAttributes.Bold, FontSize = 14, TextColor = c });
        var stripe = new BoxView { Color = c, WidthRequest = 4, CornerRadius = 2 };
        var g = new Grid { ColumnDefinitions = { new(GridLength.Auto), new(GridLength.Star) }, ColumnSpacing = 12 };
        g.Add(stripe, 0, 0);
        g.Add(col, 1, 0);
        return new Border
        {
            BackgroundColor = Ui.Surface, Stroke = c.WithAlpha(0.45f), StrokeThickness = 1, StrokeShape = new RoundRectangle { CornerRadius = 6 },
            Padding = new Thickness(10, 12, 14, 12), Content = g,
        };
    }

    /// <summary>Anel da nota (0 a 100). Parado: sem animação (não gasta a tela de 120 Hz à toa).</summary>
    sealed class ScoreDrawable : IDrawable
    {
        public int? Score;
        public bool Busy;

        public static Color ColorFor(int s) => s >= 80 ? Ui.Good : s >= 55 ? Ui.Warn : Ui.Danger;

        public void Draw(ICanvas canvas, RectF r)
        {
            float d = Math.Min(r.Width, r.Height) - 16;
            float x = r.Center.X - d / 2, y = r.Center.Y - d / 2;
            canvas.StrokeSize = 10;
            canvas.StrokeLineCap = LineCap.Round;
            canvas.StrokeColor = Ui.Surface2;
            canvas.DrawEllipse(x, y, d, d);
            var c = Busy ? Ui.Teal : Score is int s ? ColorFor(s) : Ui.SubText;
            if (Busy || Score is int)
            {
                float sweep = Busy ? 300 : Math.Max(2, 360f * Score!.Value / 100);
                canvas.StrokeColor = Busy ? Ui.Teal.WithAlpha(0.45f) : c;
                canvas.DrawArc(x, y, d, d, 90, 90 - sweep, true, false);
            }
            canvas.FontColor = c;
            canvas.Font = new Microsoft.Maui.Graphics.Font(Ui.FontMono, 700);
            canvas.FontSize = 40;
            canvas.DrawString(Busy ? "…" : Score?.ToString() ?? "--", r.X, r.Center.Y - 30, r.Width, 44, HorizontalAlignment.Center, VerticalAlignment.Center);
            canvas.FontColor = Ui.SubText;
            canvas.Font = new Microsoft.Maui.Graphics.Font(Ui.FontBody);
            canvas.FontSize = 13;
            canvas.DrawString(Busy ? "olhando" : "de 100", r.X, r.Center.Y + 14, r.Width, 20, HorizontalAlignment.Center, VerticalAlignment.Center);
        }
    }
}
