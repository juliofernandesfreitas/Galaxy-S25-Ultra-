using ControleVentoinhasMobile.Services;
using Font = Microsoft.Maui.Graphics.Font;

namespace ControleVentoinhasMobile.Views;

/// <summary>
/// Editor de curva por toque: arrastar move o ponto, toque duplo adiciona, segurar apaga.
/// Linha tracejada amarela = temperatura atual da fonte e a % aplicada agora.
/// </summary>
public sealed class CurveEditor : GraphicsView, IDrawable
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

    public void Draw(ICanvas canvas, RectF r)
    {
        const float left = 44, bottom = 24, top = 10, right = 12;
        _plot = new RectF(r.Left + left, r.Top + top, r.Width - left - right, r.Height - top - bottom);
        if (_drag < 0)
        {
            _xMin = Math.Min(20, Points.Count > 0 ? MathF.Floor(Points.Min(p => p.Temp) / 10) * 10 : 20);
            _xMax = Math.Max(100, Points.Count > 0 ? MathF.Ceiling(Points.Max(p => p.Temp) / 10) * 10 : 100);
        }

        canvas.Font = new Font("monospace");
        canvas.FontSize = 11;
        canvas.FontColor = Ui.SubText;
        canvas.StrokeColor = Ui.HudGrid;
        canvas.StrokeSize = 1;
        foreach (int p in new[] { 0, 50, 100 })
        {
            canvas.DrawLine(_plot.Left, Py(p), _plot.Right, Py(p));
            canvas.DrawString($"{p}%", r.Left, Py(p) - 8, left - 6, 16, HorizontalAlignment.Left, VerticalAlignment.Center);
        }
        for (float t = MathF.Ceiling(_xMin / 20) * 20; t <= _xMax; t += 20)
        {
            canvas.DrawLine(Px(t), _plot.Top, Px(t), _plot.Bottom);
            canvas.DrawString($"{t:0}°", Px(t) - 20, _plot.Bottom + 4, 40, 16, HorizontalAlignment.Center, VerticalAlignment.Top);
        }
        if (Points.Count == 0) return;

        // Curva: reta antes do 1º ponto e depois do último
        var path = new PathF();
        path.MoveTo(_plot.Left, Py(Points[0].Percent));
        foreach (var p in Points) path.LineTo(Px(p.Temp), Py(p.Percent));
        path.LineTo(_plot.Right, Py(Points[^1].Percent));
        var fill = new PathF(path);
        fill.LineTo(_plot.Right, _plot.Bottom);
        fill.LineTo(_plot.Left, _plot.Bottom);
        fill.Close();
        canvas.FillColor = LineColor.WithAlpha(0.13f);
        canvas.FillPath(fill);
        canvas.StrokeColor = LineColor;
        canvas.StrokeSize = 3;
        canvas.StrokeLineJoin = LineJoin.Round;
        canvas.DrawPath(path);

        // Temperatura atual
        if (CurrentTemp is { } ct && ct >= _xMin && ct <= _xMax)
        {
            canvas.StrokeColor = Ui.Warn;
            canvas.StrokeSize = 1.5f;
            canvas.StrokeDashPattern = new float[] { 5, 4 };
            canvas.DrawLine(Px(ct), _plot.Top, Px(ct), _plot.Bottom);
            canvas.StrokeDashPattern = null;
            canvas.FontColor = Ui.Warn;
            string lbl = $"{ct:0}°C" + (CurrentPercent is { } cp ? $" · {cp:0}%" : "");
            bool rightSide = Px(ct) < _plot.Center.X;
            canvas.DrawString(lbl, rightSide ? Px(ct) + 6 : Px(ct) - 126, _plot.Top + 2, 120, 16,
                rightSide ? HorizontalAlignment.Left : HorizontalAlignment.Right, VerticalAlignment.Top);
        }

        for (int i = 0; i < Points.Count; i++)
        {
            var p = Points[i];
            float rad = i == _drag ? 13 : 9;
            canvas.FillColor = Ui.Back;
            canvas.FillCircle(Px(p.Temp), Py(p.Percent), rad);
            canvas.StrokeColor = LineColor;
            canvas.StrokeSize = 3;
            canvas.DrawCircle(Px(p.Temp), Py(p.Percent), rad);
        }

        if (_drag >= 0 && _drag < Points.Count)
        {
            var p = Points[_drag];
            string tip = $"{p.Temp:0}° → {p.Percent:0}%";
            float w = 100, h = 26;
            float x = Math.Clamp(Px(p.Temp) - w - 16, _plot.Left, _plot.Right - w);
            float y = Math.Clamp(Py(p.Percent) - h - 6, _plot.Top, _plot.Bottom - h);
            canvas.FillColor = LineColor;
            canvas.FillRoundedRectangle(x, y, w, h, 4);
            canvas.FontColor = Ui.OnAccent;
            canvas.FontSize = 13;
            canvas.Font = Font.DefaultBold;
            canvas.DrawString(tip, x, y, w, h, HorizontalAlignment.Center, VerticalAlignment.Center);
        }
    }
}
