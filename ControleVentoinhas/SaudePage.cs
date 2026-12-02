namespace ControleVentoinhas;

/// <summary>Aba "Saúde" do Windows: a cena comum desenhada com GDI+, com os dados direto do <see cref="CoolingHealth"/>.</summary>
public sealed class SaudePage : Control
{
    readonly CoolingHealth _sd;
    readonly Action _save;
    readonly SaudeScene _scene = new();
    readonly GdiHudCanvas _canvas = new();
    readonly System.Windows.Forms.Timer _clock = new() { Interval = 1000 };
    DateTime _lastInfo = DateTime.MinValue;

    public SaudePage(CoolingHealth sd, Action save)
    {
        _sd = sd; _save = save;
        DoubleBuffered = true;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = Theme.Surface;
        _scene.Command += OnCommand;
        // Teste rodando: atualiza a cada segundo; parado, a cada 10 s
        _clock.Tick += (_, _) =>
        {
            if (!Visible) return;
            if (_sd.TestRunning || (DateTime.Now - _lastInfo).TotalSeconds >= 10) { Reload(); Invalidate(); }
        };
        _clock.Start();
    }

    void Reload()
    {
        _scene.Info = _sd.Info();
        _lastInfo = DateTime.Now;
    }

    void OnCommand(string cmd)
    {
        string? err = null;
        if (cmd.StartsWith("test:del:") && long.TryParse(cmd[9..], out long id)) _sd.DeleteTest(id);
        else if (cmd == "test:cancel") _sd.CancelTest();
        else if (cmd.StartsWith("test:")) err = _sd.StartTest(null, cmd[5..], _scene.Room);
        else if (cmd == "noise:toggle") err = _sd.SetNoise(!_scene.Info?.Noise.Enabled ?? true, null, null, null);
        else if (cmd.StartsWith("noise:limit:") && float.TryParse(cmd[12..], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float lim))
            err = _sd.SetNoise(null, lim, null, null);
        _scene.Message = err;
        _save();
        Reload();
        Invalidate();
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        if (Visible) { Reload(); Invalidate(); }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        if (_scene.Info == null) Reload();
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
