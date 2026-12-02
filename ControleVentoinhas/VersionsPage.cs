namespace ControleVentoinhas;

/// <summary>Aba "Versões" do Windows: o histórico do programa, do aplicativo e do relógio (cena comum, GDI+).</summary>
public sealed class VersionsPage : Control
{
    readonly VersionsScene _scene = new();
    readonly GdiHudCanvas _canvas = new();
    bool _online;

    public VersionsPage()
    {
        DoubleBuffered = true;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        BackColor = Theme.Surface;
        _scene.SetInstalled("pc", AppInfo.Version);
        try { _scene.SetHistory(VersionHistory.LoadBuiltIn()); _scene.Note = "lista deste programa"; }
        catch (Exception ex) { _scene.Note = "Não consegui ler o histórico: " + ex.Message; }
        _scene.ProductChanged += _ => Invalidate();
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        if (!Visible) return;
        Invalidate();
        if (!_online) { _online = true; _ = RefreshOnline(); }
    }

    /// <summary>Pega a lista da internet (mostra versões que saíram depois desta).</summary>
    async Task RefreshOnline()
    {
        if (_scene.History == null) return;
        string cache = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ControleVentoinhas", "versoes.json");
        var best = await VersionHistory.LoadBestAsync(_scene.History, cache);
        if (IsDisposed) return;
        void Apply()
        {
            if (best != _scene.History) _scene.SetHistory(best);
            _scene.Note = best.Online ? "lista atualizada pela internet" : "lista deste programa";
            Invalidate();
        }
        if (InvokeRequired) BeginInvoke(Apply); else Apply();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Ui.Smooth(g);
        _canvas.Begin(g, 1, 0, 0);
        _scene.Draw(_canvas, Width, Height, TimelinePage.ScenePaletteNow());
        _canvas.End();
    }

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
        Focus();
        _scene.Click(e.X, e.Y);
        Invalidate();
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        _scene.Wheel(e.Delta * 0.6f);
        Invalidate();
    }

    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); Focus(); }

    protected override bool IsInputKey(Keys keyData) => keyData is Keys.Up or Keys.Down or Keys.PageUp or Keys.PageDown or Keys.Home or Keys.End || base.IsInputKey(keyData);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        switch (e.KeyCode)
        {
            case Keys.Down: _scene.ScrollBy(48); break;
            case Keys.Up: _scene.ScrollBy(-48); break;
            case Keys.PageDown: case Keys.Space: _scene.ScrollPage(1); break;
            case Keys.PageUp: _scene.ScrollPage(-1); break;
            case Keys.Home: _scene.ScrollHome(false); break;
            case Keys.End: _scene.ScrollHome(true); break;
            case Keys.D1 when e.Modifiers == Keys.None: _scene.SelectIndex(0); break;
            case Keys.D2 when e.Modifiers == Keys.None: _scene.SelectIndex(1); break;
            case Keys.D3 when e.Modifiers == Keys.None: _scene.SelectIndex(2); break;
            default: return;
        }
        e.Handled = true;
        Invalidate();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _canvas.Dispose();
        base.Dispose(disposing);
    }
}
