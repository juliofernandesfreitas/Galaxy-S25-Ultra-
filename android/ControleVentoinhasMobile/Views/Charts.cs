using ControleVentoinhasMobile.Services;
using Microsoft.Maui.Graphics;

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
public sealed class LineChart : GraphicsView, IDrawable, IHudDrawable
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
    /// <summary>Eventos da linha do tempo (posição i..j nos valores), desenhados como faixa e selo.</summary>
    public List<HistoryMarkDto>? Marks { get; set; }
    /// <summary>Tocou num selo: abre o evento.</summary>
    public event Action<long>? MarkTapped;
    readonly List<(float X, float Y, long Id)> _markHits = new();
    float _downY;

    /// <summary>Índice sob o dedo (null quando solta).</summary>
    public event Action<int?>? Scrub;

    public LineChart()
    {
        Drawable = this;
        BackgroundColor = Colors.Transparent;
        HeightRequest = 200;
        StartInteraction += (_, e) =>
        {
            HoldParent(true);
            _moved = false;
            if (e.Touches.Length >= 2) BeginPinch(e.Touches);
            else { _downX = e.Touches.FirstOrDefault().X; _downY = e.Touches.FirstOrDefault().Y; MoveCursor(e.Touches.FirstOrDefault()); }
        };
        DragInteraction += (_, e) =>
        {
            if (e.Touches.Length >= 2)
            {
                if (!_pinching) BeginPinch(e.Touches);
                Pinch(e.Touches);
            }
            else if (!_pinching)
            {
                var p = e.Touches.FirstOrDefault();
                if (Math.Abs(p.X - _downX) > 6) _moved = true;
                MoveCursor(p);
            }
        };
        EndInteraction += (_, _) => { EndGesture(); };
        CancelInteraction += (_, _) => { _moved = true; EndGesture(); };
    }

    // ---------- Zoom: pinça para aproximar (e mover), dois toques para voltar ao todo ----------

    float _z0, _z1 = 1;                // janela visível, em fração do histórico (0 = mais antigo, 1 = agora)
    bool _pinching, _moved;
    float _pd0, _pm0, _pz0, _pz1, _downX;
    long _lastTap;

    public bool Zoomed => _z1 - _z0 < 0.999f;

    void BeginPinch(PointF[] t)
    {
        _pinching = true;
        _moved = true;
        _pd0 = Math.Max(10, Math.Abs(t[0].X - t[1].X));
        _pm0 = (t[0].X + t[1].X) / 2;
        _pz0 = _z0; _pz1 = _z1;
        if (_cursor != null) { _cursor = null; Scrub?.Invoke(null); }
    }

    void Pinch(PointF[] t)
    {
        if (_plot.Width <= 0) return;
        float d = Math.Max(10, Math.Abs(t[0].X - t[1].X)), m = (t[0].X + t[1].X) / 2;
        int n = Count;
        float minSpan = n > 5 ? Math.Max(4f / (n - 1), 0.02f) : 1;
        float span0 = _pz1 - _pz0;
        float span = Math.Clamp(span0 * _pd0 / d, minSpan, 1);
        // O ponto do histórico que estava sob o meio dos dedos continua sob o meio dos dedos
        float fm = _pz0 + Math.Clamp((_pm0 - _plot.Left) / _plot.Width, 0, 1) * span0;
        float z0 = fm - Math.Clamp((m - _plot.Left) / _plot.Width, 0, 1) * span;
        z0 = Math.Clamp(z0, 0, 1 - span);
        if (Math.Abs(z0 - _z0) < 1e-5f && Math.Abs(span - (_z1 - _z0)) < 1e-5f) return;
        _z0 = z0; _z1 = z0 + span;
        Invalidate();
    }

    void EndGesture()
    {
        HoldParent(false);
        bool wasPinch = _pinching;
        _pinching = false;
        _cursor = null;
        Scrub?.Invoke(null);
        if (!wasPinch && !_moved)
        {
            foreach (var (mx, my, id) in _markHits)
                if (Math.Abs(mx - _downX) <= 16 && Math.Abs(my - _downY) <= 16) { MarkTapped?.Invoke(id); Invalidate(); return; }
            long now = Environment.TickCount64;
            if (now - _lastTap < 350 && Zoomed) { _z0 = 0; _z1 = 1; _lastTap = 0; }   // dois toques: volta ao todo
            else _lastTap = now;
        }
        Invalidate();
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
        int c = (int)Math.Round((_z0 + f * (_z1 - _z0)) * (n - 1));
        if (c == _cursor) return; // mesmo ponto: nada a redesenhar
        _cursor = c;
        Scrub?.Invoke(_cursor);
        Invalidate();
    }

    public void Draw(ICanvas canvas, RectF r) => Hud.Draw(canvas, r, this);

    /// <summary>
    /// Desenho direto no Canvas do Android (<see cref="Hud"/>): arrastando o dedo o gráfico redesenha a cada
    /// quadro, e pelo MAUI cada texto virava um StaticLayout e cada linha um caminho Java novo.
    /// </summary>
    public void DrawHud(ControleVentoinhas.IHudCanvas c, RectF r)
    {
        const float left = 40, bottom = 22, top = 6, right = 6;
        _plot = new RectF(r.Left + left, r.Top + top, r.Width - left - right, r.Height - top - bottom);
        // Sem LINQ aqui: arrastando o dedo, o gráfico redesenha a cada quadro (120 por segundo)
        var vis = _vis;
        vis.Clear();
        int n = Count;
        // Janela visível (zoom), em índices do histórico
        float ia = _z0 * Math.Max(1, n - 1), ib = _z1 * Math.Max(1, n - 1);
        if (ib - ia < 1e-3f) ib = ia + 1;
        int i0v = (int)MathF.Floor(ia), i1v = (int)MathF.Ceiling(ib);
        float lo = float.MaxValue, hi = float.MinValue;
        foreach (var s in Series)
        {
            if (!s.Visible) continue;
            vis.Add(s);
            var vals = s.Values;
            int off = n - vals.Count;
            for (int i = Math.Max(0, i0v - off); i < vals.Count && i + off <= i1v; i++)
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

        // Grade (as 5 linhas numa chamada só) e números do eixo
        var grid = _gridSegs;
        for (int i = 0; i <= 4; i++)
        {
            float y = _plot.Bottom - _plot.Height * i / 4f;
            grid[i * 4] = _plot.Left; grid[i * 4 + 1] = y; grid[i * 4 + 2] = _plot.Right; grid[i * 4 + 3] = y;
        }
        c.Lines(grid, Hud.Grid, 1);
        for (int i = 0; i <= 4; i++)
        {
            float v = min + (max - min) * i / 4f;
            float y = _plot.Bottom - _plot.Height * i / 4f;
            c.Text(AxisText(i, v), r.Left, y - 8, left - 6, 16, Hud.SubText, 10.5f, ControleVentoinhas.HudFont.Mono, -1);
        }
        c.Text(Zoomed ? ZoomText() : LeftLabel, _plot.Left, _plot.Bottom + 4, Zoomed ? 220 : 120, 13, Hud.SubText, 10.5f, ControleVentoinhas.HudFont.Mono, -1);
        c.Text(RightLabel, _plot.Right - 120, _plot.Bottom + 4, 120, 13, Hud.SubText, 10.5f, ControleVentoinhas.HudFont.Mono, 1);

        float Y(float v) => _plot.Bottom - (Math.Clamp(v, min, max) - min) / (max - min) * _plot.Height;

        if (Threshold is { } t)
            c.Line(_plot.Left, Y(t), _plot.Right, Y(t), DangerLine, 1, Dash);

        if (n < 2) return;
        float span = ib - ia;
        float X(int i) => Math.Clamp(_plot.Left + _plot.Width * (i - ia) / span, _plot.Left, _plot.Right);

        foreach (var s in vis)
        {
            var col = s.Color.ToRgba();
            var vals = s.Values;
            int offset = n - vals.Count;
            if (_xy.Length < vals.Count * 2 + 4) _xy = new float[vals.Count * 2 + 4];
            bool fill = Fill && vis.Count == 1;
            // Cada trecho sem buraco vira uma linha (e, com preenchimento, uma área até o chão)
            // Só a parte visível (com um ponto a mais de cada lado, preso na borda)
            int i0 = Math.Max(0, i0v - offset), iEnd = Math.Min(vals.Count, i1v - offset + 1);
            while (i0 < iEnd)
            {
                while (i0 < iEnd && vals[i0] == null) i0++;
                int k = 0, first = i0;
                while (i0 < iEnd && vals[i0] is { } v)
                {
                    _xy[k++] = X(i0 + offset);
                    _xy[k++] = Y(v);
                    i0++;
                }
                if (k == 0) break;
                if (k == 2) continue; // ponto solto: sem linha (igual antes)
                if (fill)
                {
                    _xy[k] = X(i0 - 1 + offset); _xy[k + 1] = _plot.Bottom;
                    _xy[k + 2] = X(first + offset); _xy[k + 3] = _plot.Bottom;
                    c.FillPoly(_xy.AsSpan(0, k + 4), col.Alpha(0.14f));
                }
                c.Polyline(_xy.AsSpan(0, k), col, 2, false);
            }
        }

        // Eventos da linha do tempo: faixa na cor do tipo e o selo em cima (toque para abrir)
        _markHits.Clear();
        if (Marks is { Count: > 0 } marks)
        {
            float lastX = float.NegativeInfinity;
            foreach (var mk in marks)
            {
                if (mk.J < i0v || mk.I > i1v) continue;
                var info = ControleVentoinhas.TimelineKinds.Of(mk.Kind);
                float x1 = X(mk.I), x2 = X(mk.J);
                if (x2 - x1 >= 2) c.FillRect(x1, _plot.Top, x2 - x1, _plot.Height, info.Color.Alpha(mk.Level >= 2 ? 0.16f : 0.11f));
                c.Line(x1, _plot.Top + 16, x1, _plot.Bottom, info.Color.Alpha(0.8f), 1.2f, Dash);
                float by = _plot.Top + 9 + (x1 - lastX < 18 ? 16 : 0);
                lastX = x1;
                ControleVentoinhas.TimelineDraw.Badge(c, mk.Kind, x1, by, mk.Level >= 2 ? 9 : 8, Hud.Back);
                _markHits.Add((x1, by, mk.Id));
            }
        }

        if (_cursor is { } cur && cur >= i0v && cur <= i1v)
        {
            float x = X(cur);
            c.Line(x, _plot.Top, x, _plot.Bottom, CursorLine, 1);
            foreach (var s in vis)
            {
                int i = cur - (n - s.Values.Count);
                if (i < 0 || i >= s.Values.Count || s.Values[i] is not { } v) continue;
                c.FillCircle(x, Y(v), 4, s.Color.ToRgba());
            }
        }
    }

    string? _zoomText;
    float _zoomTextSpan = -1;

    string ZoomText()
    {
        float sp = _z1 - _z0;
        if (sp != _zoomTextSpan) { _zoomTextSpan = sp; _zoomText = $"ZOOM {1 / sp:0.#}× · 2 toques volta"; }
        return _zoomText!;
    }

    static readonly float[] Dash = { 5, 5 };
    static readonly ControleVentoinhas.Rgba DangerLine = Ui.Danger.WithAlpha(0.7f).ToRgba(), CursorLine = Ui.Text.WithAlpha(0.6f).ToRgba();
    readonly List<ChartSeries> _vis = new();
    readonly float[] _gridSegs = new float[5 * 4];
    float[] _xy = new float[64];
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
public sealed class BarChart : GraphicsView, IDrawable, IHudDrawable
{
    IReadOnlyList<float> _values = Array.Empty<float>();
    public Color BarColor { get; set; } = Color.FromArgb("#1E3A4A");
    public Color LastColor { get; set; } = Ui.Teal;

    public BarChart() { Drawable = this; BackgroundColor = Colors.Transparent; HeightRequest = 84; }

    public void SetData(IReadOnlyList<float> values) { _values = values; Invalidate(); }

    public void Draw(ICanvas canvas, RectF r) => Hud.Draw(canvas, r, this);

    public void DrawHud(ControleVentoinhas.IHudCanvas c, RectF r)
    {
        int n = _values.Count;
        if (n == 0) return;
        float max = 0.001f;
        for (int i = 0; i < n; i++) max = Math.Max(max, _values[i]);
        float gap = 3, w = (r.Width - gap * (n - 1)) / n;
        var bar = BarColor.ToRgba();
        var last = LastColor.ToRgba();
        for (int i = 0; i < n; i++)
        {
            float h = Math.Max(2, _values[i] / max * (r.Height - 2));
            c.FillRect(r.Left + i * (w + gap), r.Bottom - h, w, h, i == n - 1 ? last : bar);
        }
    }
}

/// <summary>Barra fina de temperatura com o tracinho da máxima.</summary>
public sealed class HeatBar : GraphicsView, IDrawable, IHudDrawable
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
        _anim = new SmoothValue(v => { _shown = v; Invalidate(); }, 0.16f, 0.03f, this);
    }

    public void Set(float? value, float? max, Color color)
    {
        if (_value == value && _max == max && _color == color) return;
        bool redraw = _max != max || _color != color || value == null || _value == null;
        _value = value; _max = max; _color = color;
        if (value is { } v) _anim.Set(v);
        if (redraw) Invalidate();
    }

    public void Draw(ICanvas canvas, RectF r) => Hud.Draw(canvas, r, this);

    public void DrawHud(ControleVentoinhas.IHudCanvas c, RectF r)
    {
        float y = r.Center.Y - 2.5f;
        c.FillRect(r.Left, y, r.Width, 5, Hud.Surface2);
        if (_value != null)
        {
            float w = r.Width * Math.Clamp(_shown / Range, 0, 1);
            if (w > 0) c.FillRect(r.Left, y, w, 5, _color.ToRgba());
        }
        if (_max is { } m)
        {
            float x = r.Left + r.Width * Math.Clamp(m / Range, 0, 1);
            c.FillRect(x - 1, r.Top, 2, r.Height, Hud.Corner);
        }
    }
}
