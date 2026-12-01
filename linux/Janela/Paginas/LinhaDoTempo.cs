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

/// <summary>Aba "Linha do tempo": a mesma cena do Windows, com os eventos lidos do serviço.</summary>
public sealed class PaginaLinhaDoTempo : Pagina
{
    public override string Nome => "Linha do tempo";

    readonly CenaLinhaDoTempo _cena = new();
    readonly TimelineCache _cache = new();
    readonly DispatcherTimer _timer;
    bool _lendo;
    long _detalhePedido;

    public PaginaLinhaDoTempo()
    {
        Content = _cena;
        _timer = new DispatcherTimer(TimeSpan.FromSeconds(3), DispatcherPriority.Background, (_, _) => _ = Ler());
        _cena.Scene.SelectionChanged += id => _ = Detalhe(id);
        _cena.Scene.Command += cmd => _ = Comando(cmd);
    }

    public override void Mostrada() { _ = Ler(); _timer.Start(); }
    public override void Escondida() => _timer.Stop();

    /// <summary>Abre já no evento (clique numa marca do gráfico).</summary>
    public async void Abrir(long id)
    {
        await Ler();
        lock (_cena.Scene) _cena.Scene.Select(id, scrollTo: true);
        _cena.InvalidateVisual();
    }

    async Task Ler()
    {
        if (_lendo || Api == null) return;
        _lendo = true;
        try
        {
            var r = await Acao.Pegar(api => api.GetAsync<TimelineList>(_cache.Query()), silencioso: true);
            if (r == null) return;
            bool mudou = _cache.Merge(r);
            var s = _cena.Scene;
            Monitor.Enter(s);
            try {
            s.Enabled = r.Settings?.Enabled ?? true;
            s.Note = r.Fps?.Reason;
            if (mudou)
            {
                s.SetEvents(_cache.Events);
                // O escolhido mudou (terminou, ganhou o gráfico): busca de novo
                if (s.Selected != 0 && r.Events.Any(e => e.Id == s.Selected)) _ = Detalhe(s.Selected);
            }
            } finally { Monitor.Exit(s); }
            _cena.InvalidateVisual();
        }
        finally { _lendo = false; }
    }

    async Task Detalhe(long id)
    {
        _detalhePedido = id;
        var e = await Acao.Pegar(api => api.GetAsync<TimelineEvent>($"/api/timeline/{id}"), silencioso: true);
        if (e == null || _detalhePedido != id) return;
        lock (_cena.Scene) _cena.Scene.Detail = e;
        _cena.InvalidateVisual();
    }

    async Task Comando(string cmd)
    {
        if (cmd == "clear") await Acao.Rodar(api => api.DeleteAsync<TimelineList>("/api/timeline"), "Não consegui apagar");
        else if (cmd == "toggle") await Acao.Rodar(api => api.PostAsync<TimelineList>("/api/timeline/settings", new { enabled = !_cena.Scene.Enabled }), "Não consegui mudar");
        _cache.Reset();
        await Ler();
    }
}

/// <summary>Desenha a <see cref="TimelineScene"/> direto no Skia da janela e repassa mouse e roda.</summary>
public sealed class CenaLinhaDoTempo : Control
{
    public TimelineScene Scene { get; } = new();
    SkiaHudCanvas? _canvas;
    readonly DispatcherTimer _relogio;

    public CenaLinhaDoTempo()
    {
        ClipToBounds = true;
        Focusable = true;
        // "Agora" e "Hoje/Ontem" andam com o relógio
        _relogio = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => { if (IsEffectivelyVisible && Scene.Events.Any(e => e.Open)) InvalidateVisual(); });
        _relogio.Start();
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
        Scene.Now = DateTime.Now;
        lock (Scene) try { Scene.Draw(hc, (float)Bounds.Width, (float)Bounds.Height, CenaPaleta.Get()); } catch { }
    }

    sealed class Op(Rect bounds, CenaLinhaDoTempo owner) : ICustomDrawOperation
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
