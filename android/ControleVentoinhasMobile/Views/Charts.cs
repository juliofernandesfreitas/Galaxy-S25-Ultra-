using Microsoft.Maui.Graphics;
using Font = Microsoft.Maui.Graphics.Font;

namespace ControleVentoinhasMobile.Views;

/// <summary>Uma linha do gráfico.</summary>
public sealed class ChartSeries
{
    public string Key { get; init; } = "";
    public string Label { get; init; } = "";
    public string Unit { get; init; } = "";
    public Color Color { get; init; } = Ui.Accent;
    public IReadOnlyList<float?> Values { get; init; } = Array.Empty<float?>();
    public bool Visible { get; set; } = true;
    public float? Last => Values.LastOrDefault(v => v != null);
}

/// <summary>
/// Gráfico de linhas no estilo do PC: grade discreta, eixo Y com 5 marcas, "-N min" e "agora".
/// Arrastar o dedo mostra os valores daquele instante (evento <see cref="Scrub"/>).
/// </summary>
public sealed class LineChart : GraphicsView, IDrawable
{
    public List<ChartSeries> Series { get; private set; } = new();
    public float? FixedMin { get; set; }
    public float? FixedMax { get; set; }
    public float? Threshold { get; set; }
    public bool Fill { get; set; }
    public string LeftLabel { get; set; } = "";
    public string RightLabel { get; set; } = "agora";
    public string AxisSuffix { get; set; } = "";
    int? _cursor;

    /// <summary>Índice sob o dedo (null quando solta).</summary>
    public event Action<int?>? Scrub;

    public LineChart()
    {
        Drawable = this;
        BackgroundColor = Colors.Transparent;
        HeightRequest = 200;
        StartInteraction += (_, e) => { HoldParent(true); MoveCursor(e.Touches.FirstOrDefault()); };
        DragInteraction += (_, e) => MoveCursor(e.Touches.FirstOrDefault());
        EndInteraction += (_, _) => { HoldParent(false); _cursor = null; Scrub?.Invoke(null); Invalidate(); };
        CancelInteraction += (_, _) => { HoldParent(false); _cursor = null; Scrub?.Invoke(null); Invalidate(); };
    }

    /// <summary>Enquanto o dedo está no gráfico, a tela não rola.</summary>
    void HoldParent(bool on)
    {
#if ANDROID
        if (Handler?.PlatformView is Android.Views.View v) v.Parent?.RequestDisallowInterceptTouchEvent(on);
#endif
    }

    public void SetData(List<ChartSeries> series)
    {
        Series = series;
        Invalidate();
    }

    RectF _plot;
    int Count => Series.Count == 0 ? 0 : Series.Max(s => s.Values.Count);

    void MoveCursor(PointF p)
    {
        int n = Count;
        if (n < 2 || _plot.Width <= 0) return;
        float f = Math.Clamp((p.X - _plot.Left) / _plot.Width, 0, 1);
        int c = (int)Math.Round(f * (n - 1));
        if (c == _cursor) return; // mesmo ponto: nada a redesenhar
        _cursor = c;
        Scrub?.Invoke(_cursor);
        Invalidate();
    }

    public void Draw(ICanvas canvas, RectF r)
    {
        const float left = 40, bottom = 22, top = 6, right = 6;
        _plot = new RectF(r.Left + left, r.Top + top, r.Width - left - right, r.Height - top - bottom);
        // Sem LINQ aqui: arrastando o dedo, o gráfico redesenha a cada quadro (120 por segundo)
        var vis = _vis;
        vis.Clear();
        float lo = float.MaxValue, hi = float.MinValue;
        foreach (var s in Series)
        {
            if (!s.Visible) continue;
            vis.Add(s);
            var vals = s.Values;
            for (int i = 0; i < vals.Count; i++)
                if (vals[i] is { } v) { if (v < lo) lo = v; if (v > hi) hi = v; }
        }
        bool any = lo <= hi;
        float min = FixedMin ?? (any ? lo : 0);
        float max = FixedMax ?? (any ? hi : 1);
        if (Threshold is { } th) max = Math.Max(max, th);
        if (FixedMin == null) { float pad = Math.Max(1, (max - min) * 0.12f); min = Math.Max(0, min - pad); max += pad; }
        if (max - min < 1) max = min + 1;
        // Números redondos no eixo
        float step = NiceStep((max - min) / 4);
        if (FixedMin == null) min = MathF.Floor(min / step) * step;
        if (FixedMax == null) max = min + step * 4;

        canvas.Font = MonoFont;
        canvas.FontSize = 10.5f;
        for (int i = 0; i <= 4; i++)
        {
            float v = min + (max - min) * i / 4f;
            float y = _plot.Bottom - _plot.Height * i / 4f;
            canvas.StrokeColor = Ui.HudGrid;
            canvas.StrokeSize = 1;
            canvas.DrawLine(_plot.Left, y, _plot.Right, y);
            canvas.FontColor = Ui.SubText;
            canvas.DrawString(AxisText(i, v), r.Left, y - 8, left - 6, 16, HorizontalAlignment.Left, VerticalAlignment.Center);
        }
        canvas.FontColor = Ui.SubText;
        canvas.DrawString(LeftLabel, _plot.Left, _plot.Bottom + 4, 120, 16, HorizontalAlignment.Left, VerticalAlignment.Top);
        canvas.DrawString(RightLabel, _plot.Right - 120, _plot.Bottom + 4, 120, 16, HorizontalAlignment.Right, VerticalAlignment.Top);

        float Y(float v) => _plot.Bottom - (Math.Clamp(v, min, max) - min) / (max - min) * _plot.Height;

        if (Threshold is { } t)
        {
            canvas.StrokeColor = DangerLine;
            canvas.StrokeDashPattern = Dash;
            canvas.DrawLine(_plot.Left, Y(t), _plot.Right, Y(t));
            canvas.StrokeDashPattern = null;
        }

        int n = Count;
        if (n < 2) return;
        float X(int i) => _plot.Left + _plot.Width * i / (n - 1);

        foreach (var s in vis)
        {
            var path = new PathF();
            bool open = false;
            int first = -1, lastIdx = -1;
            int offset = n - s.Values.Count;
            for (int i = 0; i < s.Values.Count; i++)
            {
                if (s.Values[i] is not { } v) { open = false; continue; }
                float x = X(i + offset), y = Y(v);
                if (!open) { path.MoveTo(x, y); open = true; if (first < 0) first = i + offset; }
                else path.LineTo(x, y);
                lastIdx = i + offset;
            }
            if (Fill && vis.Count == 1 && first >= 0)
            {
                var fill = new PathF(path);
                fill.LineTo(X(lastIdx), _plot.Bottom);
                fill.LineTo(X(first), _plot.Bottom);
                fill.Close();
                canvas.FillColor = s.Color.WithAlpha(0.14f);
                canvas.FillPath(fill);
            }
            canvas.StrokeColor = s.Color;
            canvas.StrokeSize = 2;
            canvas.StrokeLineJoin = LineJoin.Round;
            canvas.DrawPath(path);
        }

        if (_cursor is { } c)
        {
            float x = X(c);
            canvas.StrokeColor = CursorLine;
            canvas.StrokeSize = 1;
            canvas.DrawLine(x, _plot.Top, x, _plot.Bottom);
            foreach (var s in vis)
            {
                int i = c - (n - s.Values.Count);
                if (i < 0 || i >= s.Values.Count || s.Values[i] is not { } v) continue;
                canvas.FillColor = s.Color;
                canvas.FillCircle(x, Y(v), 4);
            }
        }
    }

    static readonly Font MonoFont = new("monospace");
    static readonly float[] Dash = { 5, 5 };
    static readonly Color DangerLine = Ui.Danger.WithAlpha(0.7f), CursorLine = Ui.Text.WithAlpha(0.6f);
    readonly List<ChartSeries> _vis = new();
    readonly string?[] _axisText = new string?[5];
    readonly float[] _axisValue = new float[5];

    /// <summary>Texto das marcas do eixo, refeito só quando o número muda.</summary>
    string AxisText(int i, float v)
    {
        if (_axisText[i] == null || _axisValue[i] != v) { _axisValue[i] = v; _axisText[i] = $"{v:0}{AxisSuffix}"; }
        return _axisText[i]!;
    }

    static float NiceStep(float raw)
    {
        if (raw <= 0) return 1;
        float mag = MathF.Pow(10, MathF.Floor(MathF.Log10(raw)));
        float n = raw / mag;
        float nice = n <= 1 ? 1 : n <= 2 ? 2 : n <= 2.5f ? 2.5f : n <= 5 ? 5 : 10;
        return nice * mag;
    }
}

/// <summary>Cartão com título, gráfico e legenda (tocar na legenda esconde a linha).</summary>
public sealed class ChartCard : ContentView
{
    readonly Label _title;
    public LineChart Chart { get; } = new();
    readonly FlexLayout _legend = new() { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap, Margin = new Thickness(0, 6, 0, 0) };
    readonly HashSet<string> _hidden = new();
    int? _cursor;
    string _unitShort = "";

    public ChartCard(string title, double height = 200)
    {
        _title = Ui.Bold(title.ToUpperInvariant(), 17);
        Chart.HeightRequest = height;
        Chart.Scrub += i => { _cursor = i; LegendSoon(i == null); };
        Content = Ui.Card(new VerticalStackLayout { Spacing = 6, Children = { _title, Chart, _legend } }, 14);
    }

    public string Title { set => _title.Text = value.ToUpperInvariant(); }

    public void SetData(List<ChartSeries> series, string unitShort)
    {
        _unitShort = unitShort;
        foreach (var s in series) s.Visible = !_hidden.Contains(s.Key);
        Chart.SetData(series);
        RenderLegend();
    }

    long _legendAt;
    bool _legendPending;

    /// <summary>
    /// Arrastando o dedo, a legenda (que mexe no layout) muda no máximo 20 vezes por segundo;
    /// a linha do cursor continua a 120 fps. Ao soltar, atualiza na hora.
    /// </summary>
    void LegendSoon(bool now)
    {
        long t = Environment.TickCount64;
        if (now || t - _legendAt >= 50) { _legendAt = t; RenderLegend(); return; }
        if (_legendPending) return;
        _legendPending = true;
        Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(50), () =>
        {
            _legendPending = false;
            _legendAt = Environment.TickCount64;
            RenderLegend();
        });
    }

    void RenderLegend()
    {
        var series = Chart.Series;
        while (_legend.Count > series.Count) _legend.RemoveAt(_legend.Count - 1);
        int n = series.Count == 0 ? 0 : series.Max(s => s.Values.Count);
        for (int i = 0; i < series.Count; i++)
        {
            var s = series[i];
            Label lbl;
            if (i < _legend.Count) lbl = (Label)_legend[i];
            else
            {
                lbl = new Label { FontFamily = Ui.FontMono, FontSize = 13, Margin = new Thickness(0, 2, 14, 2) };
                var tap = new TapGestureRecognizer();
                tap.Tapped += (_, _) =>
                {
                    if (lbl.BindingContext is not ChartSeries cs) return;
                    if (!_hidden.Add(cs.Key)) _hidden.Remove(cs.Key);
                    cs.Visible = !_hidden.Contains(cs.Key);
                    Chart.Invalidate();
                    RenderLegend();
                };
                lbl.GestureRecognizers.Add(tap);
                _legend.Add(lbl);
            }
            lbl.BindingContext = s;
            float? v = _cursor is { } c && c - (n - s.Values.Count) is var k && k >= 0 && k < s.Values.Count ? s.Values[k] : s.Last;
            lbl.Opacity = s.Visible ? 1 : 0.4;
            string valueText = v is { } x0 ? $"{x0:0}{_unitShort}" : "--";
            string key = s.Label + "\u0001" + valueText + "\u0001" + s.Color.ToArgbHex();
            if (lbl.ClassId == key) continue; // igual ao que já está: não mexe no layout
            lbl.ClassId = key;
            lbl.FormattedText = new FormattedString
            {
                Spans =
                {
                    new Span { Text = "■ ", TextColor = s.Color },
                    new Span { Text = s.Label + " ", TextColor = Ui.Text },
                    new Span { Text = valueText, TextColor = s.Color },
                }
            };
        }
    }
}

/// <summary>Barras simples (consumo dos últimos 30 dias); a última fica destacada.</summary>
public sealed class BarChart : GraphicsView, IDrawable
{
    IReadOnlyList<float> _values = Array.Empty<float>();
    public Color BarColor { get; set; } = Color.FromArgb("#1E3A4A");
    public Color LastColor { get; set; } = Ui.Teal;

    public BarChart() { Drawable = this; BackgroundColor = Colors.Transparent; HeightRequest = 84; }

    public void SetData(IReadOnlyList<float> values) { _values = values; Invalidate(); }

    public void Draw(ICanvas canvas, RectF r)
    {
        int n = _values.Count;
        if (n == 0) return;
        float max = Math.Max(0.001f, _values.Max());
        float gap = 3, w = (r.Width - gap * (n - 1)) / n;
        for (int i = 0; i < n; i++)
        {
            float h = Math.Max(2, _values[i] / max * (r.Height - 2));
            canvas.FillColor = i == n - 1 ? LastColor : BarColor;
            canvas.FillRectangle(r.Left + i * (w + gap), r.Bottom - h, w, h);
        }
    }
}

/// <summary>Barra fina de temperatura com o tracinho da máxima.</summary>
public sealed class HeatBar : GraphicsView, IDrawable
{
    float? _value, _max;
    float _shown;
    Color _color = Ui.Good;
    readonly SmoothValue _anim;
    public float Range { get; set; } = 100;

    public HeatBar()
    {
        Drawable = this; HeightRequest = 14; BackgroundColor = Colors.Transparent; InputTransparent = true;
        // A barra desliza até a leitura nova no ritmo da tela
        _anim = new SmoothValue(v => { _shown = v; Invalidate(); }, 0.16f, 0.03f);
    }

    public void Set(float? value, float? max, Color color)
    {
        if (_value == value && _max == max && _color == color) return;
        bool redraw = _max != max || _color != color || value == null || _value == null;
        _value = value; _max = max; _color = color;
        if (value is { } v) _anim.Set(v);
        if (redraw) Invalidate();
    }

    public void Draw(ICanvas canvas, RectF r)
    {
        float y = r.Center.Y - 2.5f;
        canvas.FillColor = Ui.Surface2;
        canvas.FillRectangle(r.Left, y, r.Width, 5);
        if (_value != null)
        {
            canvas.FillColor = _color;
            canvas.FillRectangle(r.Left, y, r.Width * Math.Clamp(_shown / Range, 0, 1), 5);
        }
        if (_max is { } m)
        {
            float x = r.Left + r.Width * Math.Clamp(m / Range, 0, 1);
            canvas.FillColor = Ui.HudCorner;
            canvas.FillRectangle(x - 1, r.Top, 2, r.Height);
        }
    }
}
