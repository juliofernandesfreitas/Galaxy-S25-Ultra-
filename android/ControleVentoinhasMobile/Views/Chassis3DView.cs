using ControleVentoinhas;
using ControleVentoinhasMobile.Services;

namespace ControleVentoinhasMobile.Views;

/// <summary>
/// Gabinete 3D do celular: o mesmo desenho e a mesma física do programa do PC (ChassisScene3D + CaseFluid,
/// compartilhados). Arrastar para os lados gira o gabinete; tocar numa peça mostra os dados dela.
/// No celular a grade da física é um pouco maior (25 mm) e há menos fumaça, para não pesar.
/// Anda no ritmo da tela (120 Hz) pelo <see cref="ViewLoop"/>; a física e a imagem do ar rodam em linhas
/// separadas, então a tela só desenha. No Android desenha direto no Canvas nativo (<see cref="AndroidHudCanvas"/>).
/// </summary>
public sealed class Chassis3DView : GraphicsView, IDrawable
{
    const float BaseH = 440;
    // Ar a 55% da resolução da tela (é macio; a placa de vídeo amplia de graça). Aparelho de ponta (8 núcleos,
    // como o Snapdragon do S25 Ultra) monta com 4 núcleos; os mais simples ficam com 2 e 40%.
    readonly ChassisScene3D _scene = new()
    {
        CellMm = 25, PuffMax = 1100, AirResolution = Environment.ProcessorCount >= 8 ? 0.55f : 0.4f, AirThreads = Environment.ProcessorCount >= 8 ? 4 : Math.Clamp(Environment.ProcessorCount / 4, 1, 2),
    };
    readonly ChassisData _data = new();
    readonly MauiHudCanvas _canvas = new();
#if ANDROID
    readonly AndroidHudCanvas _native = new();
    // Ar pela placa de vídeo (OpenGL ES): resolução quase cheia; se falhar, volta sozinho ao processador
    readonly GpuAir _gpu = new();
#endif
    static readonly float CpuAirRes = Environment.ProcessorCount >= 8 ? 0.55f : 0.4f;
    const float GpuAirRes = 0.85f;
    readonly ViewLoop _loop;

    /// <summary>Monta o ar na placa de vídeo (Android 10+). Fica guardado.</summary>
    public bool UseGpu
    {
#if ANDROID
        get => _gpu.Enabled;
        set
        {
            _gpu.Enabled = value && OperatingSystem.IsAndroidVersionAtLeast(29);
            Preferences.Default.Set("caseGpu", value);
            _scene.AirResolution = _gpu.Active ? GpuAirRes : CpuAirRes;
            Invalidate();
        }
#else
        get => false;
        set { }
#endif
    }

    /// <summary>A placa de vídeo deu erro e o ar voltou para o processador (texto do erro).</summary>
#if ANDROID
    public string? GpuError => _gpu.Failed ? _gpu.Error ?? "erro" : null;
#else
    public string? GpuError => null;
#endif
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
        _scene.Style = (AirStyle)Math.Clamp(Preferences.Default.Get("caseAirStyle", 0), 0, ChassisScene3D.StyleInfo.Length - 1);
        _scene.ShowNames = Preferences.Default.Get("caseShowNames", true);
        _scene.ShowFanSpeeds = Preferences.Default.Get("caseShowFanSpeeds", true);
#if ANDROID
        _scene.AirGpu = _gpu;
        UseGpu = Preferences.Default.Get("caseGpu", true);
#endif
        Resize();
        SizeChanged += (_, _) => Resize();
        // Quadros no ritmo da tela enquanto aparece (começa no Loaded, para no Unloaded, dorme escondido)
        _loop = new ViewLoop(this, dt => _scene.Step(dt));
        // Saiu da tela de vez (voltou do Gabinete): para as linhas da física e do ar. Se voltar, elas recomeçam.
        Unloaded += (_, _) => _scene.Dispose();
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

    double _maxH = double.PositiveInfinity;

    /// <summary>Altura máxima (tela cheia na horizontal: a cena encolhe para caber e fica centralizada).</summary>
    public double MaxSceneHeight
    {
        get => _maxH;
        set { _maxH = value; Resize(); }
    }

    void Resize()
    {
        if (Width <= 0) { HeightRequest = Math.Min(SceneH, _maxH); return; }
        double h = Math.Min(Width * SceneH / ChassisScene3D.W, _maxH);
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

    /// <summary>Como o ar aparece (fumaça, feixes, fios, quente e frio). Fica guardado.</summary>
    public AirStyle AirStyle
    {
        get => _scene.Style;
        set { _scene.Style = value; Preferences.Default.Set("caseAirStyle", (int)value); Invalidate(); }
    }

    /// <summary>Nomes das peças. Fica guardado.</summary>
    public bool ShowNames
    {
        get => _scene.ShowNames;
        set { _scene.ShowNames = value; Preferences.Default.Set("caseShowNames", value); Invalidate(); }
    }

    /// <summary>Velocidade (RPM) das ventoinhas. Fica guardado.</summary>
    public bool ShowFanSpeeds
    {
        get => _scene.ShowFanSpeeds;
        set { _scene.ShowFanSpeeds = value; Preferences.Default.Set("caseShowFanSpeeds", value); Invalidate(); }
    }

    public void Start() => _loop.Start();

    public void Stop() => _loop.Stop();

    /// <summary>Gabinete para desenhar no lugar do que o PC manda (assistente de montagem). null = o de verdade.</summary>
    public ControleVentoinhas.CaseSetup? CaseOverride { get; set; }

    public void Update(StatusDto s)
    {
        ChassisView.Fill(_data, s, CaseOverride);
        if (!_loop.Running) Invalidate();
    }

    public void Draw(ICanvas canvas, RectF r)
    {
        _loop.OnDraw();
#if ANDROID
        if (_gpu.Failed && _scene.AirResolution != CpuAirRes) _scene.AirResolution = CpuAirRes;   // voltou ao processador
#endif
        float h = SceneH;
        float k = r.Width / ChassisScene3D.W;
        if (h * k > r.Height && r.Height > 0) k = r.Height / h;
        _k = k; _ox = r.Left + (r.Width - ChassisScene3D.W * k) / 2;
#if ANDROID
        // Direto no Canvas do Android: o MAUI guarda a escala da tela (densidade) só para ele, o Canvas nativo
        // chega sem escala nenhuma
        if (canvas is ScalingCanvas sc && sc.ParentCanvas is Microsoft.Maui.Graphics.Platform.PlatformCanvas pc && pc.Canvas is Android.Graphics.Canvas nc)
        {
            float dens = sc.GetScale();
            int save = nc.Save();
            try
            {
                nc.Scale(dens, dens);
                nc.Translate(_ox, r.Top);
                nc.Scale(k, k);
                _native.Begin(nc, k * dens);
                _scene.Draw(_native, h, _data, ChassisView.Palette);
                _native.End();
            }
            finally { nc.RestoreToCount(save); }
            return;
        }
#endif
        canvas.SaveState();
        canvas.Translate(_ox, r.Top);
        canvas.Scale(k, k);
        _canvas.Canvas = canvas;
        _scene.Draw(_canvas, h, _data, ChassisView.Palette);
        canvas.RestoreState();
    }
}
