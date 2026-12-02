using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using ControleVentoinhas;
using SkiaSharp;

namespace CentralDoPC.Janela;

/// <summary>Aba "Versões": histórico do programa, do aplicativo e do relógio (a mesma cena do Windows e do celular).</summary>
public sealed class PaginaVersoes : Pagina
{
    public override string Nome => "Versões";

    readonly CenaVersoes _cena = new();
    bool _online;

    public PaginaVersoes()
    {
        Content = _cena;
        var s = _cena.Scene;
        s.SetInstalled("pc", AppInfo.Version);
        try { s.SetHistory(VersionHistory.LoadBuiltIn()); }
        catch (Exception ex) { s.Note = "Não consegui ler o histórico: " + ex.Message; }
        s.Note ??= "lista deste programa";
    }

    public override void Mostrada()
    {
        _cena.Focus();
        if (_online || App.Prints) return;
        _online = true;
        _ = Atualizar();
    }

    /// <summary>Pega a lista da internet (mostra versões que saíram depois desta).</summary>
    async Task Atualizar()
    {
        var s = _cena.Scene;
        if (s.History == null) return;
        string cache = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "centraldopc", "versoes.json");
        var best = await VersionHistory.LoadBestAsync(s.History, cache);
        lock (s)
        {
            if (best != s.History) s.SetHistory(best);
            s.Note = best.Online ? "lista atualizada pela internet" : "lista deste programa";
        }
        _cena.InvalidateVisual();
    }
}

/// <summary>Desenha a <see cref="VersionsScene"/> direto no Skia da janela e repassa mouse, roda e teclas.</summary>
public sealed class CenaVersoes : Control
{
    public VersionsScene Scene { get; } = new();
    SkiaHudCanvas? _canvas;

    public CenaVersoes() { ClipToBounds = true; Focusable = true; }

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
        lock (Scene) Scene.Wheel((float)e.Delta.Y * 72);
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        lock (Scene)
        {
            switch (e.Key)
            {
                case Key.Down: Scene.ScrollBy(48); break;
                case Key.Up: Scene.ScrollBy(-48); break;
                case Key.PageDown: case Key.Space: Scene.ScrollPage(1); break;
                case Key.PageUp: Scene.ScrollPage(-1); break;
                case Key.Home: Scene.ScrollHome(false); break;
                case Key.End: Scene.ScrollHome(true); break;
                case Key.D1 when e.KeyModifiers == KeyModifiers.None: Scene.SelectIndex(0); break;
                case Key.D2 when e.KeyModifiers == KeyModifiers.None: Scene.SelectIndex(1); break;
                case Key.D3 when e.KeyModifiers == KeyModifiers.None: Scene.SelectIndex(2); break;
                default: return;
            }
        }
        e.Handled = true;
        InvalidateVisual();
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

    sealed class Op(Rect bounds, CenaVersoes owner) : ICustomDrawOperation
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
