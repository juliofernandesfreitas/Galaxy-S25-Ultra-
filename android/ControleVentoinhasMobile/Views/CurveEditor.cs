using ControleVentoinhas;
using ControleVentoinhasMobile.Services;

namespace ControleVentoinhasMobile.Views;

/// <summary>
/// Editor de curva por toque: arrastar move o ponto, toque duplo adiciona, segurar apaga.
/// Linha tracejada amarela = temperatura atual da fonte e a % aplicada agora.
/// </summary>
public sealed class CurveEditor : GraphicsView, IDrawable, IHudDrawable
{
    public List<CurvePointDto> Points { get; private set; } = new();
    public float? CurrentTemp { get; set; }
    public float? CurrentPercent { get; set; }
    public Color LineColor { get; set; } = Ui.Blue;

    /// <summary>A curva mudou (fim do arrasto, ponto novo ou apagado).</summary>
    public event Action? Edited;

    RectF _plot;
    float _xMin = 20, _xMax = 100;
    int _drag = -1;
    PointF _downAt;
    DateTime _downTime, _lastTap;
    PointF _lastTapAt;
    bool _moved;
    IDispatcherTimer? _hold;

    public CurveEditor()
    {
        Drawable = this;
        HeightRequest = 240;
        BackgroundColor = Colors.Transparent;
        StartInteraction += (_, e) => Down(e.Touches.FirstOrDefault());
        DragInteraction += (_, e) => Move(e.Touches.FirstOrDefault());
        EndInteraction += (_, e) => Up();
        CancelInteraction += (_, _) => Up();
    }

    public void SetPoints(IEnumerable<CurvePointDto> pts)
    {
        if (_drag >= 0) return;
        Points = pts.Select(p => new CurvePointDto { Temp = p.Temp, Percent = p.Percent }).OrderBy(p => p.Temp).ToList();
        Invalidate();
    }

    float Px(float t) => _plot.Left + (t - _xMin) / (_xMax - _xMin) * _plot.Width;
    float Py(float p) => _plot.Bottom - p / 100f * _plot.Height;
    float T(float x) => _xMin + (x - _plot.Left) / _plot.Width * (_xMax - _xMin);
    float P(float y) => (_plot.Bottom - y) / _plot.Height * 100f;

    int Hit(PointF p)
    {
        int best = -1;
        float bestD = 30 * 30;
        for (int i = 0; i < Points.Count; i++)
        {
            float dx = Px(Points[i].Temp) - p.X, dy = Py(Points[i].Percent) - p.Y;
            float d = dx * dx + dy * dy;
            if (d < bestD) { bestD = d; best = i; }
        }
        return best;
    }

    void Down(PointF p)
    {
        DisallowParentScroll(true);
        _downAt = p;
        _downTime = DateTime.UtcNow;
        _moved = false;
        _drag = Hit(p);

        // Toque duplo num lugar vazio: adiciona ponto
        bool dbl = (DateTime.UtcNow - _lastTap).TotalMilliseconds < 350 && Dist(p, _lastTapAt) < 40;
        if (dbl && _drag < 0 && Points.Count < 12 && _plot.Contains(p))
        {
            float t = MathF.Round(Math.Clamp(T(p.X), 0, 110));
            if (Points.All(x => Math.Abs(x.Temp - t) >= 1))
            {
                Points.Add(new CurvePointDto { Temp = t, Percent = MathF.Round(Math.Clamp(P(p.Y), 0, 100)) });
                Points.Sort((a, b) => a.Temp.CompareTo(b.Temp));
                Feedback();
                Edited?.Invoke();
            }
            _lastTap = DateTime.MinValue;
            Invalidate();
            return;
        }
        _lastTap = DateTime.UtcNow;
        _lastTapAt = p;

        // Segurar um ponto: apaga (mínimo de 2)
        if (_drag >= 0)
        {
            int idx = _drag;
            _hold?.Stop();
            _hold = Dispatcher.CreateTimer();
            _hold.Interval = TimeSpan.FromMilliseconds(650);
            _hold.IsRepeating = false;
            _hold.Tick += (_, _) =>
            {
                if (_moved || _drag != idx || Points.Count <= 2) return;
                Points.RemoveAt(idx);
                _drag = -1;
                Feedback();
                Edited?.Invoke();
                Invalidate();
            };
            _hold.Start();
        }
        Invalidate();
    }

    static float Dist(PointF a, PointF b) => MathF.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

    void Move(PointF p)
    {
        if (_drag < 0 || _drag >= Points.Count) return;
        if (!_moved && Dist(p, _downAt) < 6) return;
        _moved = true;
        float lo = _drag > 0 ? Points[_drag - 1].Temp + 1 : 0;
        float hi = _drag < Points.Count - 1 ? Points[_drag + 1].Temp - 1 : 110;
        Points[_drag].Temp = MathF.Round(Math.Clamp(T(p.X), lo, hi));
        Points[_drag].Percent = MathF.Round(Math.Clamp(P(p.Y), 0, 100));
        Invalidate();
    }

    void Up()
    {
        _hold?.Stop();
        DisallowParentScroll(false);
        if (_drag >= 0 && _moved) Edited?.Invoke();
        _drag = -1;
        Invalidate();
    }

    static void Feedback()
    {
        try { HapticFeedback.Default.Perform(HapticFeedbackType.LongPress); } catch { }
    }

    /// <summary>Impede a rolagem da tela de "roubar" o arrasto do ponto.</summary>
    void DisallowParentScroll(bool on)
    {
#if ANDROID
        if (Handler?.PlatformView is Android.Views.View v) v.Parent?.RequestDisallowInterceptTouchEvent(on);
#endif
    }

    public void Draw(ICanvas canvas, RectF r) => Hud.Draw(canvas, r, this);

    static readonly string[] PercentText = { "0%", "50%", "100%" };
    static readonly Dictionary<int, string> TempText = new();
    static readonly float[] Dash = { 7.5f, 6 };   // o mesmo traço de antes (5 e 4 vezes a largura de 1,5)
    readonly float[] _grid = new float[16 * 4];
    float[] _xy = new float[32];
    string? _nowText, _tipText;
    float _nowT = float.NaN, _nowP = float.NaN, _tipT = float.NaN, _tipP = float.NaN;

    /// <summary>
    /// Desenho direto no Canvas do Android (<see cref="Hud"/>): arrastando um ponto o editor redesenha a cada
    /// quadro, e pelo MAUI cada texto virava um StaticLayout e cada linha um caminho Java novo.
    /// </summary>
    public void DrawHud(IHudCanvas c, RectF r)
    {
        const float left = 44, bottom = 24, top = 10, right = 12;
        _plot = new RectF(r.Left + left, r.Top + top, r.Width - left - right, r.Height - top - bottom);
        if (_drag < 0)
        {
            float lo = float.MaxValue, hi = float.MinValue;
            foreach (var p in Points) { lo = Math.Min(lo, p.Temp); hi = Math.Max(hi, p.Temp); }
            _xMin = Math.Min(20, Points.Count > 0 ? MathF.Floor(lo / 10) * 10 : 20);
            _xMax = Math.Max(100, Points.Count > 0 ? MathF.Ceiling(hi / 10) * 10 : 100);
        }

        // Grade: 3 linhas da % e uma a cada 20 °C, todas numa chamada só
        int g = 0;
        for (int i = 0; i < 3; i++)
        {
            float y = Py(i * 50);
            _grid[g++] = _plot.Left; _grid[g++] = y; _grid[g++] = _plot.Right; _grid[g++] = y;
        }
        float t0 = MathF.Ceiling(_xMin / 20) * 20;
        for (float t = t0; t <= _xMax && g + 3 < _grid.Length; t += 20)
        {
            _grid[g++] = Px(t); _grid[g++] = _plot.Top; _grid[g++] = Px(t); _grid[g++] = _plot.Bottom;
        }
        c.Lines(_grid.AsSpan(0, g), Hud.Grid, 1);
        for (int i = 0; i < 3; i++)
            c.Text(PercentText[i], r.Left, Py(i * 50) - 8, left - 6, 16, Hud.SubText, 11, HudFont.Mono, -1);
        for (float t = t0; t <= _xMax; t += 20)
            c.Text(TempLabel(t), Px(t) - 20, _plot.Bottom + 4, 40, 13, Hud.SubText, 11, HudFont.Mono, 0);
        if (Points.Count == 0) return;

        var line = LineColor.ToRgba();
        // Curva: reta antes do 1º ponto e depois do último; embaixo dela, a área preenchida
        int n = Points.Count + 2;
        if (_xy.Length < n * 2 + 4) _xy = new float[n * 2 + 4];
        int k = 0;
        _xy[k++] = _plot.Left; _xy[k++] = Py(Points[0].Percent);
        foreach (var p in Points) { _xy[k++] = Px(p.Temp); _xy[k++] = Py(p.Percent); }
        _xy[k++] = _plot.Right; _xy[k++] = Py(Points[^1].Percent);
        _xy[k] = _plot.Right; _xy[k + 1] = _plot.Bottom;
        _xy[k + 2] = _plot.Left; _xy[k + 3] = _plot.Bottom;
        c.FillPoly(_xy.AsSpan(0, k + 4), line.Alpha(0.13f));
        c.Polyline(_xy.AsSpan(0, k), line, 3, false);

        // Temperatura atual
        if (CurrentTemp is { } ct && ct >= _xMin && ct <= _xMax)
        {
            float x = Px(ct);
            c.Line(x, _plot.Top, x, _plot.Bottom, Hud.Warn, 1.5f, Dash);
            float cpNow = CurrentPercent ?? float.NaN;
            if (_nowText == null || ct != _nowT || !Same(cpNow, _nowP))
            {
                _nowT = ct;
                _nowP = cpNow;
                _nowText = $"{ct:0}°C" + (CurrentPercent is { } cp ? $" · {cp:0}%" : "");
            }
            bool rightSide = x < _plot.Center.X;
            c.Text(_nowText, rightSide ? x + 6 : x - 126, _plot.Top + 2, 120, 13, Hud.Warn, 11, HudFont.Mono, rightSide ? -1 : 1);
        }

        for (int i = 0; i < Points.Count; i++)
        {
            var p = Points[i];
            float rad = i == _drag ? 13 : 9;
            c.FillCircle(Px(p.Temp), Py(p.Percent), rad, Hud.Back);
            c.StrokeCircle(Px(p.Temp), Py(p.Percent), rad, line, 3);
        }

        if (_drag >= 0 && _drag < Points.Count)
        {
            var p = Points[_drag];
            if (_tipText == null || p.Temp != _tipT || p.Percent != _tipP)
            {
                _tipT = p.Temp;
                _tipP = p.Percent;
                _tipText = $"{p.Temp:0}° → {p.Percent:0}%";
            }
            float w = 100, h = 26;
            float x = Math.Clamp(Px(p.Temp) - w - 16, _plot.Left, _plot.Right - w);
            float y = Math.Clamp(Py(p.Percent) - h - 6, _plot.Top, _plot.Bottom - h);
            c.FillRound(x, y, w, h, 4, line);
            c.Text(_tipText, x, y, w, h, Hud.OnAccent, 13, HudFont.Title, 0);
        }
    }

    static bool Same(float a, float b) => a == b || (float.IsNaN(a) && float.IsNaN(b));

    static string TempLabel(float t)
    {
        int k = (int)MathF.Round(t);
        if (!TempText.TryGetValue(k, out var s)) TempText[k] = s = $"{k}°";
        return s;
    }
}
