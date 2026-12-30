using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using ControleVentoinhas;
using ControleVentoinhasMobile.Services;
using SkiaSharp;

namespace CentralDoPC.Janela;

/// <summary>"Pincel" da cena do gabinete com o Skia (o mesmo desenho do Windows e do celular).</summary>
sealed class SkiaHudCanvas : IHudCanvas
{
    public SKCanvas Canvas = null!;
    /// <summary>Pixels da tela por unidade da cena (o "filme" do ar sai nesta resolução).</summary>
    public float K = 1;
    readonly SKPaint _img = new() { IsAntialias = false, FilterQuality = SKFilterQuality.Low };
    readonly SKPath _path = new();
    readonly SKPaint _fill = new() { IsAntialias = true, Style = SKPaintStyle.Fill };
    readonly SKPaint _stroke = new() { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeCap = SKStrokeCap.Round, StrokeJoin = SKStrokeJoin.Round };
    readonly SKPaint _text = new() { IsAntialias = true, SubpixelText = true };

    static SKTypeface? _title, _mono, _monoBold, _body;
    static SKTypeface Load(string file)
    {
        try
        {
            using var s = AssetLoader.Open(new Uri("avares://centraldopc/Fontes/" + file));
            using var ms = new MemoryStream();
            s.CopyTo(ms);
            ms.Position = 0;
            return SKTypeface.FromStream(ms) ?? SKTypeface.Default;
        }
        catch { return SKTypeface.Default; }
    }
    static SKTypeface Font(HudFont f) => f switch
    {
        HudFont.Title => _title ??= Load("Rajdhani_700Bold.ttf"),
        HudFont.Mono => _mono ??= Load("JetBrainsMono_600SemiBold.ttf"),
        HudFont.MonoBold => _monoBold ??= Load("JetBrainsMono_700Bold.ttf"),
        _ => _body ??= Load("Rajdhani_600SemiBold.ttf"),
    };

    static SKColor Col(Rgba c) => new(c.R, c.G, c.B, c.A);

    SKPaint Fill(Rgba c) { _fill.Shader = null; _fill.Color = Col(c); return _fill; }

    SKPaint Stroke(Rgba c, float w, float[]? dash, float offset = 0)
    {
        _stroke.Color = Col(c);
        _stroke.StrokeWidth = w;
        _stroke.PathEffect?.Dispose();
        _stroke.PathEffect = dash is { Length: >= 2 } ? SKPathEffect.CreateDash(dash, offset) : null;
        return _stroke;
    }

    public void FillRect(float x, float y, float w, float h, Rgba c) => Canvas.DrawRect(x, y, w, h, Fill(c));
    public void FillRound(float x, float y, float w, float h, float r, Rgba c) => Canvas.DrawRoundRect(x, y, w, h, r, r, Fill(c));
    public void StrokeRound(float x, float y, float w, float h, float r, Rgba c, float width, float[]? dash = null) =>
        Canvas.DrawRoundRect(x, y, w, h, r, r, Stroke(c, width, dash));
    public void Line(float x1, float y1, float x2, float y2, Rgba c, float width, float[]? dash = null, float dashOffset = 0) =>
        Canvas.DrawLine(x1, y1, x2, y2, Stroke(c, width, dash, -dashOffset));
    public void FillCircle(float cx, float cy, float r, Rgba c) => Canvas.DrawCircle(cx, cy, r, Fill(c));
    public void StrokeCircle(float cx, float cy, float r, Rgba c, float width, float[]? dash = null) => Canvas.DrawCircle(cx, cy, r, Stroke(c, width, dash));

    static SKPath Path(float[] xy, bool close)
    {
        var p = new SKPath();
        p.MoveTo(xy[0], xy[1]);
        for (int i = 2; i + 1 < xy.Length; i += 2) p.LineTo(xy[i], xy[i + 1]);
        if (close) p.Close();
        return p;
    }

    public void FillPolygon(float[] xy, Rgba c)
    {
        if (xy.Length < 6) return;
        using var p = Path(xy, true);
        Canvas.DrawPath(p, Fill(c));
    }

    public void FillPolygonLinear(float[] xy, float x1, float y1, Rgba c1, float x2, float y2, Rgba c2)
    {
        if (xy.Length < 6) return;
        using var p = Path(xy, true);
        using var sh = SKShader.CreateLinearGradient(new SKPoint(x1, y1), new SKPoint(x2, y2), new[] { Col(c1), Col(c2) }, null, SKShaderTileMode.Clamp);
        _fill.Shader = sh;
        _fill.Color = SKColors.White;
        Canvas.DrawPath(p, _fill);
        _fill.Shader = null;
    }

    public void StrokePolyline(float[] xy, Rgba c, float width)
    {
        if (xy.Length < 4) return;
        using var p = Path(xy, false);
        Canvas.DrawPath(p, Stroke(c, width, null));
    }

    public void FillGlow(float cx, float cy, float rx, float ry, Rgba inner, Rgba outer)
    {
        float r = Math.Max(1, Math.Max(rx, ry));
        Canvas.Save();
        Canvas.Translate(cx, cy);
        Canvas.Scale(Math.Max(0.01f, rx / r), Math.Max(0.01f, ry / r));
        using var sh = SKShader.CreateRadialGradient(new SKPoint(0, 0), r, new[] { Col(inner), Col(outer) }, null, SKShaderTileMode.Clamp);
        _fill.Shader = sh;
        _fill.Color = SKColors.White;
        Canvas.DrawCircle(0, 0, r, _fill);
        _fill.Shader = null;
        Canvas.Restore();
    }

    public void Text(string s, float x, float y, float w, float h, Rgba c, float size, HudFont font, int align = -1, bool wrap = false)
    {
        if (string.IsNullOrEmpty(s)) return;
        _text.Typeface = Font(font);
        _text.TextSize = size * (font is HudFont.Title or HudFont.Body ? 1.12f : 1f);
        _text.Color = Col(c);
        var m = _text.FontMetrics;
        if (!wrap)
        {
            if (_text.MeasureText(s) > w && w > 8)
            {
                while (s.Length > 1 && _text.MeasureText(s + "…") > w) s = s[..^1];
                s += "…";
            }
            float tw = _text.MeasureText(s);
            float tx = align < 0 ? x : align == 0 ? x + (w - tw) / 2 : x + w - tw;
            float baseline = y + h / 2 - (m.Ascent + m.Descent) / 2;
            Canvas.DrawText(s, tx, baseline, _text);
            return;
        }
        float line = (m.Descent - m.Ascent) * 1.08f, yy = y - m.Ascent;
        foreach (var l in WrapLines(s, w))
        {
            float tw = _text.MeasureText(l);
            float tx = align < 0 ? x : align == 0 ? x + (w - tw) / 2 : x + w - tw;
            Canvas.DrawText(l, tx, yy, _text);
            yy += line;
        }
    }

    public float MeasureText(string s, float size, HudFont font)
    {
        if (string.IsNullOrEmpty(s)) return 0;
        _text.Typeface = Font(font);
        _text.TextSize = size * (font is HudFont.Title or HudFont.Body ? 1.12f : 1f);
        return _text.MeasureText(s);
    }

    // ---- Caminhos rápidos do gabinete 3D (centenas de peças por quadro, sem criar arrays) ----

    public float PixelScale => K;
    // Skia: BGRA8888 com alfa multiplicado = 0xAARRGGBB num int (little-endian), sem trocar R e B
    public (bool premultiplied, bool swapRB) ImageFormat => (true, false);

    SKPath Poly(ReadOnlySpan<float> xy, bool close)
    {
        _path.Reset();
        _path.MoveTo(xy[0], xy[1]);
        for (int i = 2; i + 1 < xy.Length; i += 2) _path.LineTo(xy[i], xy[i + 1]);
        if (close) _path.Close();
        return _path;
    }

    public void FillPoly(ReadOnlySpan<float> xy, Rgba c)
    {
        if (xy.Length < 6) return;
        Canvas.DrawPath(Poly(xy, true), Fill(c));
    }

    public void FillPolyLinear(ReadOnlySpan<float> xy, float x1, float y1, Rgba c1, float x2, float y2, Rgba c2)
    {
        if (xy.Length < 6) return;
        using var sh = SKShader.CreateLinearGradient(new SKPoint(x1, y1), new SKPoint(x2, y2), new[] { Col(c1), Col(c2) }, null, SKShaderTileMode.Clamp);
        _fill.Shader = sh;
        _fill.Color = SKColors.White;
        Canvas.DrawPath(Poly(xy, true), _fill);
        _fill.Shader = null;
    }

    public void Polyline(ReadOnlySpan<float> xy, Rgba c, float width, bool closed)
    {
        if (xy.Length < 4) return;
        Canvas.DrawPath(Poly(xy, closed), Stroke(c, width, null));
    }

    public void Lines(ReadOnlySpan<float> segs, Rgba c, float width)
    {
        if (segs.Length < 4) return;
        _path.Reset();
        for (int i = 0; i + 3 < segs.Length; i += 4) { _path.MoveTo(segs[i], segs[i + 1]); _path.LineTo(segs[i + 2], segs[i + 3]); }
        Canvas.DrawPath(_path, Stroke(c, width, null));
    }

    public void Circles(ReadOnlySpan<float> xyr, Rgba c)
    {
        var paint = Fill(c);
        for (int i = 0; i + 2 < xyr.Length; i += 3) Canvas.DrawCircle(xyr[i], xyr[i + 1], xyr[i + 2], paint);
    }

    /// <summary>O ar desenhado pelo AirRaster: guarda um SKBitmap por imagem e só copia a parte que mudou.</summary>
    public void DrawImage(AirImage img, float x, float y, float w, float h)
    {
        if (img.W <= 0 || img.H <= 0 || img.Px.Length < img.W * img.H) return;
        if (img.Native is not SKBitmap bmp || bmp.Width != img.W || bmp.Height != img.H)
        {
            (img.Native as IDisposable)?.Dispose();
            img.Native = bmp = new SKBitmap(new SKImageInfo(img.W, img.H, SKColorType.Bgra8888, SKAlphaType.Premul));
            img.NativeVersion = -1;
        }
        if (img.NativeVersion != img.Version)
        {
            bool parte = img.NativeVersion == img.Version - 1;
            int x0 = parte ? Math.Max(0, img.DX0) : 0, y0 = parte ? Math.Max(0, img.DY0) : 0;
            int x1 = parte ? Math.Min(img.W, img.DX1) : img.W, y1 = parte ? Math.Min(img.H, img.DY1) : img.H;
            if (x1 > x0 && y1 > y0)
            {
                IntPtr dst = bmp.GetPixels();
                int stride = bmp.RowBytes;
                for (int row = y0; row < y1; row++)
                    System.Runtime.InteropServices.Marshal.Copy(img.Px, row * img.W + x0, dst + row * stride + x0 * 4, x1 - x0);
                bmp.NotifyPixelsChanged();
            }
            img.NativeVersion = img.Version;
        }
        int cx0 = img.CX0, cy0 = img.CY0, cx1 = img.CX1, cy1 = img.CY1;
        if (cx1 <= cx0 || cy1 <= cy0) { cx0 = 0; cy0 = 0; cx1 = img.W; cy1 = img.H; }
        float ux = w / img.W, uy = h / img.H;   // unidades da cena por pixel da imagem
        Canvas.DrawBitmap(bmp, new SKRect(cx0, cy0, cx1, cy1), new SKRect(x + cx0 * ux, y + cy0 * uy, x + cx1 * ux, y + cy1 * uy), _img);
    }

    IEnumerable<string> WrapLines(string s, float w)
    {
        foreach (var para in s.Split('\n'))
        {
            string cur = "";
            foreach (var word in para.Split(' '))
            {
                string t = cur.Length == 0 ? word : cur + " " + word;
                if (_text.MeasureText(t) > w && cur.Length > 0) { yield return cur; cur = word; }
                else cur = t;
            }
            yield return cur;
        }
    }
}

/// <summary>Cores da cena a partir do tema da janela.</summary>
static class CenaPaleta
{
    static Rgba C(Color c) => new(c.R, c.G, c.B, c.A);
    public static ScenePalette Get() => new()
    {
        Dark = Hud.Dark,
        Surface = C(Hud.Surface), Surface2 = C(Hud.Surface2), Text = C(Hud.Text), SubText = C(Hud.SubText), Border = C(Hud.Border),
        Teal = C(Hud.Teal), Sky = C(Hud.Accent), Lime = C(Hud.Good), Blue = C(Hud.Blue), Orange = C(Hud.Orange),
        Yellow = C(Hud.Warn), Red = C(Hud.Danger), Slate = C(Hud.Slate),
    };

    /// <summary>Passa as leituras do PC para o desenho (igual ao celular).</summary>
    public static void Fill(ChassisData d, StatusDto s)
    {
        var hw = s.Hardware;
        d.CpuName = Shorten(hw?.Cpu) ?? "Processador";
        d.GpuName = Shorten(hw?.Gpu) ?? "Placa de vídeo";
        d.CpuT = (s.CpuShown ?? s.Temp("virtual:cpu"))?.Value;
        d.GpuT = s.Temp("virtual:gpu")?.Value;
        d.CpuW = s.Perf?.CpuPowerW;
        d.GpuW = s.Perf?.GpuPowerW;
        d.HasGpu = s.Temp("virtual:gpu")?.Value != null || s.Fans.Any(f => f.IsGpu);
        d.BoardT = s.Temps.FirstOrDefault(t => t.Label.Contains("SYSTIN") || t.Label.EndsWith(": Placa-mãe"))?.Value;
        var roles = s.Fans.Select(f => (f, role: Papel(f))).ToList();
        d.CpuRpm = roles.FirstOrDefault(x => x.role == "cpu").f?.Rpm;
        d.GpuRpm = roles.FirstOrDefault(x => x.role == "gpu").f?.Rpm;
        var disk = s.Disks.FirstOrDefault(x => x.Temp != null);
        d.SsdT = disk?.Temp;
        d.SsdName = disk?.Name ?? "";
        d.Air = AirflowModel.Compute(s.Case ?? CaseSetup.Default(), roles.Select(x => (x.f.Name, x.f.Rpm, x.role is "cpu" or "gpu")), d.CpuW, d.GpuW);
    }

    public static string Papel(FanDto f)
    {
        if (!string.IsNullOrEmpty(f.Role) && f.Role != "other") return f.Role!;
        if (f.IsGpu) return "gpu";
        string n = f.Name.ToLowerInvariant();
        if (n.Contains("cpu") || n.Contains("pump") || n.Contains("bomba") || n.Contains("aio")) return "cpu";
        return "other";
    }

    static string? Shorten(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        foreach (var p in new[] { "AMD ", "Intel(R) ", "Intel ", "NVIDIA GeForce ", "NVIDIA ", "AMD Radeon ", "Core(TM) ", "(R)", "(TM)" })
            name = name.Replace(p, "", StringComparison.OrdinalIgnoreCase);
        name = name.Replace(" Processor", "").Replace(" 8-Core", "").Replace(" 6-Core", "").Trim();
        return name.Length > 22 ? name[..22] : name;
    }
}

/// <summary>
/// Desenho do gabinete (2D da aba Ventoinhas ou 3D da aba Gabinete), com animação.
/// A cena é desenhada direto no Skia da janela; o passo da física e o desenho não rodam ao mesmo tempo (lock).
/// </summary>
public sealed class CenaGabinete : Control
{
    readonly ChassisScene? _2d;
    readonly ChassisScene3D? _3d;
    readonly ChassisData _data = new();
    readonly object _lock = new();
    ScenePalette _pal = CenaPaleta.Get();
    Func<double, bool>? _passo;   // anda um quadro (no relógio da janela: 75 por segundo num monitor de 75 Hz)
    bool _anexado;
    float _k = 1, _ox;
    SkiaHudCanvas? _canvas;   // um só: guarda os pincéis e o caminho reaproveitado
    Point _down, _last;
    bool _dragging, _dragged;
    public event Action<string?>? PartClicked;

    public CenaGabinete(bool tresD)
    {
        // A imagem do ar é montada com um pedaço por núcleo de verdade (8 no Ryzen 7 5700X)
        if (tresD) _3d = new ChassisScene3D { CellMm = 20, AirThreads = Math.Clamp(Environment.ProcessorCount / 2, 1, 8) };
        else _2d = new ChassisScene();
        ClipToBounds = true;
        if (tresD) Cursor = new Cursor(StandardCursorType.SizeWestEast);
    }

    public float BaseHeight => _3d != null ? 470 + ChassisScene3D.FooterHeight(_3d.Layers) : 380;

    // Medidas para Configurações › Sobre (o desenho roda na linha de desenho do Avalonia)
    public static CenaGabinete? Ultima3D { get; private set; }
    public static CenaGabinete? Ultima2D { get; private set; }
    double _desenhoMs, _porSeg;
    long _contaIni, _contaUlt;
    int _conta;
    /// <summary>Tempo médio de um desenho (ms).</summary>
    public double DesenhoMs => _desenhoMs;
    /// <summary>Desenhos por segundo (o último segundo na tela).</summary>
    public double DesenhosPorSegundo => _porSeg;
    /// <summary>Tempo para montar a imagem do ar (ms), nas outras linhas; 0 no 2D.</summary>
    public double ArMs => _3d?.AirMs ?? 0;
    public int Nucleos => _3d?.AirThreads ?? 0;

    void Medir(long t0)
    {
        long agora = Stopwatch.GetTimestamp();
        double ms = (agora - t0) * 1000.0 / Stopwatch.Frequency;
        _desenhoMs = _desenhoMs == 0 ? ms : _desenhoMs + (ms - _desenhoMs) * 0.1;
        // Desenhos por segundo; parou mais de 1/4 s: recomeça a contar
        if (_contaIni == 0 || (agora - _contaUlt) * 4 > Stopwatch.Frequency) { _contaIni = agora; _conta = 0; }
        else if (++_conta > 0 && agora - _contaIni >= Stopwatch.Frequency)
        {
            _porSeg = _conta * (double)Stopwatch.Frequency / (agora - _contaIni);
            _contaIni = agora; _conta = 0;
        }
        _contaUlt = agora;
        if (_3d != null) Ultima3D = this; else Ultima2D = this;
    }
    public float SceneWidth => _3d != null ? ChassisScene3D.W : ChassisScene.W;

    public CaseLayer Layers
    {
        get => _3d?.Layers ?? CaseLayer.Fluxo;
        set { if (_3d != null) { lock (_lock) _3d.Layers = value; InvalidateMeasure(); InvalidateVisual(); } }
    }

    public int View
    {
        get => _2d?.View ?? 0;
        set { if (_2d != null) { _2d.View = Math.Clamp(value, 0, ChassisScene.ViewNames.Length - 1); InvalidateVisual(); } }
    }

    public string? Selected => _3d?.Selected ?? _2d?.Selected;

    /// <summary>Como o ar aparece no 3D: fumaça, feixes de luz, fios de corrente ou quente e frio.</summary>
    public AirStyle Estilo
    {
        get => _3d?.Style ?? AirStyle.Fumaca;
        set { if (_3d != null) { lock (_lock) _3d.Style = value; InvalidateVisual(); } }
    }

    public bool MostrarNomes
    {
        get => _3d?.ShowNames ?? true;
        set { if (_3d != null) { lock (_lock) _3d.ShowNames = value; InvalidateVisual(); } }
    }

    public bool MostrarRpm
    {
        get => _3d?.ShowFanSpeeds ?? true;
        set { if (_3d != null) { lock (_lock) _3d.ShowFanSpeeds = value; InvalidateVisual(); } }
    }

    /// <summary>Muda os dados depois da leitura (o simulador da aba Gabinete troca o ar e as temperaturas).</summary>
    public Action<ChassisData, StatusDto>? Ajuste { get; set; }
    public ChassisData Dados => _data;

    public void Update(StatusDto s)
    {
        lock (_lock) { CenaPaleta.Fill(_data, s); Ajuste?.Invoke(_data, s); }
        // Coberta por um jogo em tela cheia: nem a leitura nova redesenha (a física fica parada)
        if (!Anim.Paused) InvalidateVisual();
    }

    protected override Size MeasureOverride(Size available)
    {
        double w = double.IsInfinity(available.Width) ? SceneWidth : available.Width;
        double h = w * BaseHeight / SceneWidth;
        if (!double.IsInfinity(available.Height) && h > available.Height) h = available.Height;
        return new Size(w, h);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _anexado = true;
        Andar();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _anexado = false;
    }

    /// <summary>Ar, poeira e hélices andam a cada quadro enquanto a cena está à vista; escondida, para (e volta no próximo desenho).</summary>
    void Andar() => Anim.Run(_passo ??= dt =>
    {
        if (!_anexado || !IsEffectivelyVisible) return false;
        lock (_lock) { if (_3d != null) _3d.Step((float)dt); else _2d!.Step((float)dt); }
        InvalidateVisual();
        return true;
    });

    /// <summary>Avança a física sem esperar o relógio (para as fotos de prévia).</summary>
    public void Advance(float seconds)
    {
        lock (_lock)
            for (float t = 0; t < seconds; t += 0.033f)
            {
                if (_3d != null) _3d.Step(0.033f); else _2d!.Step(0.033f);
            }
        InvalidateVisual();
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        _down = _last = e.GetPosition(this);
        _dragging = true; _dragged = false;
        e.Pointer.Capture(this);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (!_dragging || _3d == null) return;
        var p = e.GetPosition(this);
        if (!_dragged && Math.Abs(p.X - _down.X) + Math.Abs(p.Y - _down.Y) < 6) return;
        _dragged = true;
        lock (_lock) _3d.Orbit(-(float)(p.X - _last.X) * 0.45f, (float)(p.Y - _last.Y) * 0.2f);
        _last = p;
        InvalidateVisual();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        e.Pointer.Capture(null);
        if (!_dragging) return;
        _dragging = false;
        if (_dragged) return;
        var p = e.GetPosition(this);
        float sx = (float)((p.X - _ox) / _k), sy = (float)(p.Y / _k);
        lock (_lock)
        {
            if (_3d != null) { var id = _3d.HitTest(sx, sy); _3d.Selected = id == _3d.Selected ? null : id; }
            else { var id = _2d!.HitTest(sx, sy); _2d.Selected = id == _2d.Selected ? null : id; }
        }
        PartClicked?.Invoke(Selected);
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        float w = (float)Bounds.Width, h = (float)Bounds.Height;
        if (w < 10 || h < 10) return;
        if (_anexado && !App.Prints) Andar();   // voltou a aparecer (troca de aba): o relógio volta a andar
        float sceneH = BaseHeight;
        float k = w / SceneWidth;
        // Como no Windows: no 2D a altura da cena acompanha o cartão (de 340 a 560) e tudo escala junto
        if (_2d != null) sceneH = Math.Clamp(h / k, 340, 560);
        if (sceneH * k > h) k = h / sceneH;
        _k = k; _ox = (w - SceneWidth * k) / 2;
        context.Custom(new Op(new Rect(Bounds.Size), this, k, _ox, sceneH));
    }

    void DrawScene(SKCanvas canvas, float k, float ox, float sceneH)
    {
        long t0 = Stopwatch.GetTimestamp();
        try { DrawSceneNow(canvas, k, ox, sceneH); }
        finally { Medir(t0); }
    }

    void DrawSceneNow(SKCanvas canvas, float k, float ox, float sceneH)
    {
        var hc = _canvas ??= new SkiaHudCanvas();
        hc.Canvas = canvas;
        hc.K = k;
        canvas.Save();
        canvas.Translate(ox, 0);
        canvas.Scale(k, k);
        lock (_lock)
        {
            try
            {
                if (_3d != null) _3d.Draw(hc, sceneH, _data, _pal);
                else _2d!.Draw(hc, sceneH, _data, _pal);
            }
            catch { }
        }
        canvas.Restore();
    }

    sealed class Op(Rect bounds, CenaGabinete owner, float k, float ox, float sceneH) : ICustomDrawOperation
    {
        public Rect Bounds => bounds;
        public bool HitTest(Point p) => bounds.Contains(p);
        public bool Equals(ICustomDrawOperation? other) => false;
        public void Dispose() { }

        public void Render(ImmediateDrawingContext context)
        {
            var feature = context.TryGetFeature<ISkiaSharpApiLeaseFeature>();
            if (feature == null) return;
            using var lease = feature.Lease();
            owner.DrawScene(lease.SkCanvas, k, ox, sceneH);
        }
    }
}
