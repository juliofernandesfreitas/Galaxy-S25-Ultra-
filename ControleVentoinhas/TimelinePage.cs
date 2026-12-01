namespace ControleVentoinhas;

/// <summary>Aba "Linha do tempo" do Windows: a cena comum desenhada com GDI+.</summary>
public sealed class TimelinePage : Control
{
    readonly AppConfig _cfg;
    readonly EventTimeline _tl;
    readonly Action _save;
    readonly TimelineScene _scene = new();
    readonly GdiHudCanvas _canvas = new();
    readonly System.Windows.Forms.Timer _clock = new() { Interval = 1000 };
    bool _dirty = true;

    public TimelinePage(AppConfig cfg, EventTimeline tl, Action save)
    {
        _cfg = cfg; _tl = tl; _save = save;
        DoubleBuffered = true;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = Theme.Surface;
        _tl.Changed += _ => { _dirty = true; if (Visible) Invalidate(); };
        _tl.Cleared += () => { _dirty = true; if (Visible) Invalidate(); };
        _scene.SelectionChanged += id => { _scene.Detail = _tl.Find(id); Invalidate(); };
        _scene.Command += cmd =>
        {
            if (cmd == "clear") _tl.Clear();
            else if (cmd == "toggle") { _cfg.Timeline.Enabled = !_cfg.Timeline.Enabled; _save(); _tl.PrefsChanged(); }
            _dirty = true; Invalidate();
        };
        // Evento "acontecendo agora" e os textos "Hoje/Ontem" andam com o relógio
        _clock.Tick += (_, _) => { if (Visible && _tl.Events.Any(e => e.Open)) Invalidate(); };
        _clock.Start();
    }

    /// <summary>Abre a aba já com o evento escolhido (clique numa marca do gráfico).</summary>
    public void Show(long id)
    {
        Refresh_();
        _scene.Select(id, scrollTo: true);
        Invalidate();
    }

    void Refresh_()
    {
        if (!_dirty) return;
        _dirty = false;
        _scene.SetEvents(_tl.Events.ToList());
        if (_scene.Selected != 0) _scene.Detail = _tl.Find(_scene.Selected);
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        if (Visible) Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Refresh_();
        _scene.Now = DateTime.Now;
        _scene.Enabled = _cfg.Timeline.Enabled;
        _scene.Note = _tl.FpsProblem ?? (_tl.FpsSupported ? "o FPS do jogo aberto é medido para achar quedas e engasgos" : null);
        var g = e.Graphics;
        Ui.Smooth(g);
        _canvas.Begin(g, 1, 0, 0);
        _scene.Draw(_canvas, Width, Height, ScenePaletteNow());
        _canvas.End();
    }

    static Rgba C(Color c) => new(c.R, c.G, c.B, c.A);

    public static ScenePalette ScenePaletteNow() => new()
    {
        Dark = Theme.Dark,
        Surface = C(Theme.Surface), Surface2 = C(Theme.Surface2), Text = C(Theme.Text), SubText = C(Theme.SubText), Border = C(Theme.Border),
        Teal = C(Theme.Teal), Sky = C(Theme.Sky), Lime = C(Theme.Lime), Blue = C(Theme.Blue), Orange = C(Theme.Orange),
        Yellow = C(Theme.Yellow), Red = C(Theme.Red), Slate = C(Theme.Slate),
    };

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        _scene.Hover(e.X, e.Y);
        Cursor = _scene.IsLink(e.X, e.Y) ? Cursors.Hand : Cursors.Default;
        Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _scene.Leave(); Invalidate(); }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        if (e.Button != MouseButtons.Left) return;
        _scene.Click(e.X, e.Y);
        Invalidate();
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        _scene.Wheel(e.X, e.Y, e.Delta * 0.6f);
        Invalidate();
    }

    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); Focus(); }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _clock.Dispose(); _canvas.Dispose(); }
        base.Dispose(disposing);
    }
}
