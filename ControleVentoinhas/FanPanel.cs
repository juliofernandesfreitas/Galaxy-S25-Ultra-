using System.Drawing.Drawing2D;

namespace ControleVentoinhas;

/// <summary>Cartão de uma ventoinha.</summary>
public class FanPanel : Panel
{
    readonly FanChannel _fan;
    readonly HardwareService _hw;
    readonly AppConfig _cfg;
    readonly Action _save;
    FanSettings S => _cfg.Settings(_fan.Id);

    readonly FlowLayoutPanel _body = new() { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Location = new Point(12, 10) };
    readonly TextBox _name = new() { Width = 180, Font = new Font("Segoe UI", 10.5f, FontStyle.Bold), BorderStyle = BorderStyle.None };
    readonly Label _rpm = new() { AutoSize = true, Font = new Font("Segoe UI", 13f, FontStyle.Bold) };
    readonly Label _pct = new() { AutoSize = true, Font = new Font("Segoe UI", 10f) };
    readonly Label _status = new() { AutoSize = true };
    readonly RadioButton _rbAuto = new() { Text = "Automático (BIOS)", AutoSize = true };
    readonly RadioButton _rbManual = new() { Text = "Manual", AutoSize = true };
    readonly RadioButton _rbCurva = new() { Text = "Curva", AutoSize = true };
    readonly Button _identify = Theme.FlatButton("🔍 Identificar");
    readonly Button _hide = Theme.FlatButton("Ocultar");
    readonly Button _advBtn = Theme.FlatButton("Avançado ▾");

    readonly FlowLayoutPanel _manualRow = Row();
    readonly TrackBar _track = new() { Minimum = 0, Maximum = 100, TickFrequency = 10, Width = 360, AutoSize = false, Height = 32 };
    readonly NumericUpDown _manualNum = new() { Minimum = 0, Maximum = 100, Width = 60 };

    readonly FlowLayoutPanel _curveRow = Row();
    readonly ComboBox _source = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 240 };
    readonly Button _presetBtn = Theme.FlatButton("Predefinição ▾");
    readonly Button _copyBtn = Theme.FlatButton("Copiar para ▾");
    readonly CurveEditor _curve = new();

    readonly FlowLayoutPanel _advRow = Row();
    readonly NumericUpDown _min = Num(0, 100), _max = Num(0, 100), _up = Num(0.5m, 100), _down = Num(0.5m, 100), _hyst = Num(0, 15);

    bool _loading, _advOpen;

    public event EventHandler? HideRequested;
    public event EventHandler? SettingsCopied;
    public FanChannel Fan => _fan;

    static FlowLayoutPanel Row() => new() { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false, Margin = new Padding(0, 2, 0, 2) };
    static NumericUpDown Num(decimal min, decimal max) => new() { Minimum = min, Maximum = max, Width = 58, DecimalPlaces = 0, Margin = new Padding(2, 3, 12, 0) };
    static Label L(string t, int top = 6) => new() { Text = t, AutoSize = true, Margin = new Padding(0, top, 2, 0), ForeColor = Theme.SubText };

    public FanPanel(FanChannel fan, HardwareService hw, AppConfig cfg, Action save)
    {
        _fan = fan; _hw = hw; _cfg = cfg; _save = save;
        DoubleBuffered = true;
        BackColor = Theme.Surface;
        ForeColor = Theme.Text;
        Font = new Font("Segoe UI", 9f);
        _name.BackColor = Theme.Surface; _name.ForeColor = Theme.Text;
        _track.BackColor = Theme.Surface;

        // Cabeçalho
        var head = Row();
        _name.Margin = new Padding(0, 6, 10, 0);
        _rpm.Margin = new Padding(0, 2, 6, 0);
        _pct.Margin = new Padding(0, 6, 10, 0);
        _status.Margin = new Padding(0, 7, 16, 0);
        head.Controls.AddRange(new Control[] { _name, _rpm, _pct, _status });

        var modes = Row();
        foreach (var rb in new[] { _rbAuto, _rbManual, _rbCurva }) rb.Margin = new Padding(0, 5, 14, 0);
        modes.Controls.AddRange(new Control[] { _rbAuto, _rbManual, _rbCurva, _advBtn, _identify, _hide });

        _manualRow.Controls.Add(_track);
        _manualNum.Margin = new Padding(6, 4, 2, 0);
        _manualRow.Controls.Add(_manualNum);
        _manualRow.Controls.Add(L("%"));

        _curveRow.Controls.Add(L("Seguir:"));
        _source.Margin = new Padding(2, 3, 8, 0);
        _curveRow.Controls.AddRange(new Control[] { _source, _presetBtn, _copyBtn });
        _curve.Margin = new Padding(0, 2, 0, 2);

        _advRow.Controls.AddRange(new Control[]
        {
            L("Mín."), _min, L("Máx."), _max, L("Subida %/s"), _up, L("Descida %/s"), _down, L("Histerese °C"), _hyst
        });
        var tip = new ToolTip();
        tip.SetToolTip(_min, "Velocidade mínima nos modos Manual e Curva");
        tip.SetToolTip(_max, "Velocidade máxima nos modos Manual e Curva (a segurança ignora este limite)");
        tip.SetToolTip(_up, "Quanto a velocidade pode subir por segundo no modo Curva");
        tip.SetToolTip(_down, "Quanto a velocidade pode descer por segundo no modo Curva");
        tip.SetToolTip(_hyst, "A temperatura precisa cair esse tanto antes de a ventoinha desacelerar (evita sobe-e-desce)");
        tip.SetToolTip(_identify, "Coloca esta ventoinha em 100% por 5 segundos para você descobrir qual é");

        _body.Controls.AddRange(new Control[] { head, modes, _manualRow, _curveRow, _curve, _advRow });
        Controls.Add(_body);

        foreach (var t in hw.Temps) _source.Items.Add(t);
        BuildPresetMenu();
        Reload();
        Wire();
    }

    void BuildPresetMenu()
    {
        var m = new ContextMenuStrip();
        foreach (var (name, _) in CurvePresets.All)
            m.Items.Add(name, null, (_, _) => { S.Curve = CurvePresets.Get(name); _curve.Points = S.Curve; _save(); });
        _presetBtn.Click += (_, _) => m.Show(_presetBtn, new Point(0, _presetBtn.Height));
    }

    public void SetCopyTargets(IEnumerable<FanChannel> others)
    {
        var m = new ContextMenuStrip();
        var list = others.Where(f => f != _fan).ToList();
        foreach (var f in list)
            m.Items.Add(f.Info.Name, null, (_, _) => CopyTo(new[] { f }));
        if (list.Count > 1)
        {
            m.Items.Add(new ToolStripSeparator());
            m.Items.Add("Todas as outras", null, (_, _) => CopyTo(list));
        }
        _copyBtn.Click -= CopyClick;
        _copyBtn.Tag = m;
        _copyBtn.Click += CopyClick;
    }

    void CopyClick(object? s, EventArgs e) => (_copyBtn.Tag as ContextMenuStrip)?.Show(_copyBtn, new Point(0, _copyBtn.Height));

    void CopyTo(IEnumerable<FanChannel> targets)
    {
        foreach (var f in targets)
        {
            var c = S.Clone();
            if (f.IsGpu != _fan.IsGpu && c.TempSource is TempIds.Cpu or TempIds.Gpu)
                c.TempSource = f.IsGpu ? TempIds.Gpu : TempIds.Cpu;
            _cfg.Active.Fans[f.Id] = c;
        }
        _save();
        SettingsCopied?.Invoke(this, EventArgs.Empty);
    }

    void Wire()
    {
        _name.TextChanged += (_, _) => { if (_loading) return; _fan.Info.Name = _name.Text; _save(); };
        foreach (var rb in new[] { _rbAuto, _rbManual, _rbCurva })
            rb.CheckedChanged += (_, _) =>
            {
                if (!rb.Checked || _loading) return;
                S.Mode = _rbManual.Checked ? FanMode.Manual : _rbCurva.Checked ? FanMode.Curva : FanMode.Auto;
                _save(); UpdateSections();
            };
        _track.ValueChanged += (_, _) => { if (_loading) return; SetManual(_track.Value); };
        _manualNum.ValueChanged += (_, _) => { if (_loading) return; SetManual((int)_manualNum.Value); };
        _source.SelectedIndexChanged += (_, _) =>
        {
            if (_loading || _source.SelectedItem is not TempSource ts) return;
            S.TempSource = ts.Id; _save();
        };
        _curve.CurveChanged += (_, _) => _save();
        _hide.Click += (_, _) => HideRequested?.Invoke(this, EventArgs.Empty);
        _identify.Click += (_, _) => _hw.Identify(_fan);
        _advBtn.Click += (_, _) => { _advOpen = !_advOpen; UpdateSections(); };

        void Adv(NumericUpDown n, Action<float> set) =>
            n.ValueChanged += (_, _) => { if (_loading) return; set((float)n.Value); _save(); };
        Adv(_min, v => { S.MinPercent = v; _curve.MinPercent = v; });
        Adv(_max, v => S.MaxPercent = v);
        Adv(_up, v => S.RampUp = v);
        Adv(_down, v => S.RampDown = v);
        Adv(_hyst, v => S.Hysteresis = v);
    }

    void SetManual(int v)
    {
        _loading = true;
        _track.Value = Math.Clamp(v, _track.Minimum, _track.Maximum);
        _manualNum.Value = Math.Clamp(v, _manualNum.Minimum, _manualNum.Maximum);
        _loading = false;
        S.ManualPercent = v;
        _save();
    }

    /// <summary>Recarrega tudo a partir do perfil ativo.</summary>
    public void Reload()
    {
        _loading = true;
        var s = S;
        _name.Text = _fan.Info.Name;
        _rbAuto.Checked = s.Mode == FanMode.Auto;
        _rbManual.Checked = s.Mode == FanMode.Manual;
        _rbCurva.Checked = s.Mode == FanMode.Curva;
        int hwMin = (int)Math.Ceiling(_fan.HwMin);
        _track.Minimum = hwMin; _manualNum.Minimum = hwMin;
        _track.Value = (int)Math.Clamp(s.ManualPercent, hwMin, 100);
        _manualNum.Value = _track.Value;
        _source.SelectedItem = _hw.FindTemp(s.TempSource);
        _curve.MinPercent = Math.Max(s.MinPercent, _fan.HwMin);
        _curve.Points = s.Curve;
        _min.Value = (decimal)Math.Clamp(s.MinPercent, 0, 100);
        _max.Value = (decimal)Math.Clamp(s.MaxPercent, 0, 100);
        _up.Value = (decimal)Math.Clamp(s.RampUp, 0.5f, 100);
        _down.Value = (decimal)Math.Clamp(s.RampDown, 0.5f, 100);
        _hyst.Value = (decimal)Math.Clamp(s.Hysteresis, 0, 15);
        _hide.Text = _fan.Info.Visible ? "Ocultar" : "Mostrar";
        _loading = false;
        UpdateSections();
    }

    void UpdateSections()
    {
        SuspendLayout();
        _manualRow.Visible = S.Mode == FanMode.Manual;
        _curveRow.Visible = _curve.Visible = S.Mode == FanMode.Curva;
        _advRow.Visible = _advOpen;
        _advBtn.Text = _advOpen ? "Avançado ▴" : "Avançado ▾";
        ResumeLayout();
        FitHeight();
    }

    public void SetWidth(int w)
    {
        Width = w;
        _curve.Width = w - 26;
        _track.Width = Math.Max(200, w - 140);
        FitHeight();
    }

    void FitHeight()
    {
        _body.PerformLayout();
        Height = _body.PreferredSize.Height + 22;
    }

    /// <summary>Mostra a leitura mais recente desta ventoinha (vinda da thread de hardware).</summary>
    public void RefreshReadings(HardwareSnapshot snap)
    {
        var r = snap.Fans[_fan.Index];
        float? rpm = r.Rpm;
        SetText(_rpm, rpm is null ? "—" : $"{rpm:0} RPM");
        _rpm.ForeColor = rpm is null or < 1 ? Theme.SubText : Theme.Text;
        SetText(_pct, r.Applied is float a ? $"{a:0}%" : r.ControlPercent is float v ? $"{v:0}% (BIOS)" : "");
        SetText(_status, r.Status);
        _status.ForeColor = r.Alert ? Theme.Danger : Theme.SubText;
        if (_curve.Visible)
            _curve.SetLive(snap.ReadTemp(S.TempSource), r.Applied);
        var state = (r.Alert, r.Applied != null);
        if (state != _lastState) { _lastState = state; Invalidate(false); }
    }

    // Trocar o texto de um Label AutoSize refaz o layout; só troca quando muda.
    static void SetText(Label l, string text)
    {
        if (l.Text != text) l.Text = text;
    }

    (bool alert, bool controlled) _lastState;

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var (alert, controlled) = _lastState;
        using var pen = new Pen(alert ? Theme.Danger : Theme.Border, alert ? 2f : 1f);
        var r = new Rectangle(0, 0, Width - 1, Height - 1);
        using var path = Rounded(r, 8);
        g.DrawPath(pen, path);
        using var acc = new SolidBrush(controlled ? Theme.Accent : Theme.Border);
        g.FillRectangle(acc, 1, 10, 3, Height - 20);
    }

    static GraphicsPath Rounded(Rectangle r, int rad)
    {
        var p = new GraphicsPath();
        int d = rad * 2;
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }
}
