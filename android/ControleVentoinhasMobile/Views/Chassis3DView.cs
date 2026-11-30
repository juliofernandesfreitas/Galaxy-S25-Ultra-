using ControleVentoinhas;
using ControleVentoinhasMobile.Services;

namespace ControleVentoinhasMobile.Views;

/// <summary>
/// Gabinete 3D do celular: o mesmo desenho e a mesma física do programa do PC (ChassisScene3D + CaseFluid,
/// compartilhados). Arrastar para os lados gira o gabinete; tocar numa peça mostra os dados dela.
/// No celular a grade da física é um pouco maior (25 mm) e há menos fumaça, para não pesar.
/// </summary>
public sealed class Chassis3DView : GraphicsView, IDrawable
{
    const float BaseH = 440;
    readonly ChassisScene3D _scene = new() { CellMm = 25, PuffMax = 1100 };
    readonly ChassisData _data = new();
    readonly MauiHudCanvas _canvas = new();
    IDispatcherTimer? _timer;
    float _k = 1, _ox;
    PointF _down, _last;
    bool _dragged;

    public event Action<string?>? PartClicked;
    public ChassisData Data => _data;

    public Chassis3DView()
    {
        Drawable = this;
        BackgroundColor = Colors.Transparent;
        _scene.Layers = (CaseLayer)Math.Clamp(Preferences.Default.Get("caseLayers", (int)CaseLayer.Fluxo), 0, 15);
        Resize();
        SizeChanged += (_, _) => Resize();
        Loaded += (_, _) => Start();
        Unloaded += (_, _) => Stop();
        StartInteraction += (_, e) => { _down = _last = e.Touches[0]; _dragged = false; };
        DragInteraction += (_, e) =>
        {
            var p = e.Touches[0];
            float dx = p.X - _last.X, dy = p.Y - _last.Y;
            if (!_dragged && Math.Abs(p.X - _down.X) + Math.Abs(p.Y - _down.Y) < 8) return;
            _dragged = true;
            _scene.Orbit(-dx * 0.45f, dy * 0.2f);
            _last = p;
            Invalidate();
        };
        EndInteraction += (_, e) =>
        {
            if (_dragged || !e.IsInsideBounds) return;
            var p = e.Touches.Length > 0 ? e.Touches[0] : _down;
            var id = _scene.HitTest((p.X - _ox) / _k, p.Y / _k);
            _scene.Selected = id == _scene.Selected ? null : id;
            PartClicked?.Invoke(_scene.Selected);
            Invalidate();
        };
    }

    float SceneH => BaseH + ChassisScene3D.FooterHeight(_scene.Layers);

    void Resize()
    {
        if (Width <= 0) { HeightRequest = SceneH; return; }
        double h = Width * SceneH / ChassisScene3D.W;
        if (Math.Abs(HeightRequest - h) > 1) HeightRequest = h;
    }

    /// <summary>Camadas ligadas juntas (fluxo, térmico, pressão, CFM). Fica guardado.</summary>
    public CaseLayer Layers
    {
        get => _scene.Layers;
        set
        {
            _scene.Layers = value;
            Preferences.Default.Set("caseLayers", (int)value);
            Resize();
            Invalidate();
        }
    }

    public void Start()
    {
        if (_timer != null) return;
        _timer = Dispatcher.CreateTimer();
        _timer.Interval = TimeSpan.FromMilliseconds(33);
        var last = DateTime.UtcNow;
        _timer.Tick += (_, _) =>
        {
            var now = DateTime.UtcNow;
            _scene.Step((float)Math.Min(0.1, (now - last).TotalSeconds));
            last = now;
            Invalidate();
        };
        _timer.Start();
    }

    public void Stop() { _timer?.Stop(); _timer = null; }

    public void Update(StatusDto s)
    {
        ChassisView.Fill(_data, s);
        if (_timer == null) Invalidate();
    }

    public void Draw(ICanvas canvas, RectF r)
    {
        float h = SceneH;
        float k = r.Width / ChassisScene3D.W;
        if (h * k > r.Height && r.Height > 0) k = r.Height / h;
        _k = k; _ox = r.Left + (r.Width - ChassisScene3D.W * k) / 2;
        canvas.SaveState();
        canvas.Translate(_ox, r.Top);
        canvas.Scale(k, k);
        _canvas.Canvas = canvas;
        _scene.Draw(_canvas, h, _data, ChassisView.Palette);
        canvas.RestoreState();
    }
}
