using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using Avalonia.Threading;
using ControleVentoinhas;
using ControleVentoinhasMobile.Services;
using SkiaSharp;

namespace CentralDoPC.Janela;

/// <summary>Aba "Saúde": a mesma cena do Windows, com os dados lidos do serviço.</summary>
public sealed class PaginaSaude : Pagina
{
    public override string Nome => "Saúde";

    readonly CenaSaude _cena = new();
    readonly DispatcherTimer _timer;
    bool _lendo;
    int _tick;

    public PaginaSaude()
    {
        Content = _cena;
        _timer = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) =>
        {
            // Teste rodando: a cada segundo; parado, a cada 10 s
            if (_cena.Scene.Info?.Running != null || ++_tick % 10 == 0) _ = Ler();
        });
        _cena.Scene.Command += cmd => _ = Comando(cmd);
    }

    public override void Mostrada() { _ = Ler(); _timer.Start(); }
    public override void Escondida() => _timer.Stop();

    async Task Ler()
    {
        if (_lendo || Api == null) return;
        _lendo = true;
        try
        {
            var r = await Acao.Pegar(api => api.GetAsync<SaudeInfo>("/api/saude"), silencioso: true);
            if (r == null) return;
            lock (_cena.Scene) _cena.Scene.Info = r;
            _cena.InvalidateVisual();
        }
        finally { _lendo = false; }
    }

    async Task Comando(string cmd)
    {
        string? erro = null;
        try
        {
            var api = Api;
            if (api == null) return;
            SaudeInfo? r = null;
            if (cmd.StartsWith("test:del:")) r = await api.DeleteAsync<SaudeInfo>("/api/saude/teste/" + cmd[9..]);
            else if (cmd == "test:cancel") r = await api.DeleteAsync<SaudeInfo>("/api/saude/teste");
            else if (cmd.StartsWith("test:")) r = await api.PostAsync<SaudeInfo>("/api/saude/teste", new { kind = cmd[5..], room = _cena.Scene.Room });
            else if (cmd == "noise:toggle") r = await api.PostAsync<SaudeInfo>("/api/saude/ruido", new { enabled = !(_cena.Scene.Info?.Noise.Enabled ?? false) });
            else if (cmd.StartsWith("noise:limit:") && float.TryParse(cmd[12..], NumberStyles.Float, CultureInfo.InvariantCulture, out float lim))
                r = await api.PostAsync<SaudeInfo>("/api/saude/ruido", new { limitDb = lim });
            if (r != null) lock (_cena.Scene) _cena.Scene.Info = r;
        }
        catch (Exception ex) { erro = ex.Message; }
        lock (_cena.Scene) _cena.Scene.Message = erro;
        _cena.InvalidateVisual();
        await Ler();
    }
}

/// <summary>Desenha a <see cref="SaudeScene"/> direto no Skia da janela e repassa mouse e roda.</summary>
public sealed class CenaSaude : Control
{
    public SaudeScene Scene { get; } = new();
    SkiaHudCanvas? _canvas;

    public CenaSaude()
    {
        ClipToBounds = true;
        Focusable = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var p = e.GetPosition(this);
        bool link;
        lock (Scene) { Scene.Hover((float)p.X, (float)p.Y); link = Scene.IsLink((float)p.X, (float)p.Y); }
        Cursor = link ? new Cursor(StandardCursorType.Hand) : Cursor.Default;
        InvalidateVisual();
    }

    protected override void OnPointerExited(PointerEventArgs e) { base.OnPointerExited(e); lock (Scene) Scene.Leave(); InvalidateVisual(); }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (e.InitialPressMouseButton != MouseButton.Left) return;
        var p = e.GetPosition(this);
        lock (Scene) Scene.Click((float)p.X, (float)p.Y);
        InvalidateVisual();
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        var p = e.GetPosition(this);
        lock (Scene) Scene.Wheel((float)p.X, (float)p.Y, (float)e.Delta.Y * 72);
        InvalidateVisual();
        e.Handled = true;
    }

    public override void Render(DrawingContext context)
    {
        if (Bounds.Width < 10 || Bounds.Height < 10) return;
        context.Custom(new Op(new Rect(Bounds.Size), this));
    }

    void Desenhar(SKCanvas canvas)
    {
        var hc = _canvas ??= new SkiaHudCanvas();
        hc.Canvas = canvas;
        hc.K = 1;
        lock (Scene) try { Scene.Draw(hc, (float)Bounds.Width, (float)Bounds.Height, CenaPaleta.Get()); } catch { }
    }

    sealed class Op(Rect bounds, CenaSaude owner) : ICustomDrawOperation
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
            owner.Desenhar(lease.SkCanvas);
        }
    }
}
