using System.Drawing.Drawing2D;

namespace ControleVentoinhas;

/// <summary>Cartão de uma ventoinha.</summary>
public class FanPanel : Card
{
    readonly FanChannel _fan;
    readonly HardwareService _hw;
    readonly AppConfig _cfg;
    readonly Action _save;
    FanSettings S => _cfg.Settings(_fan.Id);

    readonly FlowLayoutPanel _body = new() { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Location = new Point(18, 14), BackColor = Theme.Surface };

    // Cabeçalho
    readonly Panel _head = new() { Height = 46, BackColor = Theme.Surface };
    readonly FanBadge _badge = new() { Location = new Point(0, 2) };
    readonly TextBox _name = new() { Width = 230, Font = Ui.Hud(12.5f), BorderStyle = BorderStyle.None, Location = new Point(54, 3) };
    readonly Label _sub = new() { AutoSize = true, Font = Ui.F(8.5f), Location = new Point(55, 27) };
    readonly SmoothLabel _rpm = new() { AutoSize = false, Font = Ui.Hud(19f), TextAlign = ContentAlignment.MiddleRight };
    readonly Smooth _rpmShown = new() { Tau = .3f, Eps = 1f };
    Func<float, bool>? _rpmAnim;
    readonly Pill _status = new();
    readonly Sparkline _spark = new();
    readonly Chip _tag = new();
    readonly PercentBar _bar = new() { Height = 6, Margin = new Padding(0, 6, 0, 10) };

    // Títulos das seções (tema CyberHUD)
    readonly HudTitle _manualTitle = new("Controle manual // PWM") { Dot = Theme.ModeManual, Badge = "CLIQUE OU ARRASTE", BadgeColor = Theme.ModeManual, Margin = new Padding(0, 4, 0, 4) };
    readonly HudTitle _curveTitle = new("Curva dinâmica // temperatura") { Dot = Theme.ModeCurve, Badge = "ARRASTE OS PONTOS", BadgeColor = Theme.ModeCurve, Margin = new Padding(0, 4, 0, 4) };
    readonly FlowLayoutPanel _quickRow = Row();
    readonly Panel _modeSpacer = new() { Height = 1, Width = 1, BackColor = Theme.Surface, Margin = new Padding(0) };

    // Modo
    readonly FlowLayoutPanel _modeRow = Row();
    readonly Segmented _mode = new("Automático (BIOS)", "Manual", "Curva") { Margin = new Padding(0, 0, 12, 0) };
    readonly NiceButton _advBtn = new("Avançado", NiceButton.Kind.Ghost, Icon2.Gear);
    readonly NiceButton _identify = new("Identificar", NiceButton.Kind.Ghost, Icon2.Search);
    readonly NiceButton _hide = new("Ocultar", NiceButton.Kind.Ghost, Icon2.EyeOff);

    // Manual
    readonly FlowLayoutPanel _manualRow = Row();
    readonly Slider _track = new() { Width = 420, Margin = new Padding(0, 4, 8, 0) };
    readonly NumericUpDown _manualNum = new() { Minimum = 0, Maximum = 100, Width = 60 };

    // Curva
    readonly FlowLayoutPanel _sourcesRow = Row();
    readonly FlowLayoutPanel _curveRow = Row();
    readonly NiceCombo _source = new() { Width = 280 };
    readonly NiceButton _presetBtn = new("Predefinição ▾");
    readonly NiceButton _copyBtn = new("Copiar para ▾", NiceButton.Kind.Secondary, Icon2.Copy);
    readonly CurveEditor _curve = new();
    int _selCurve;   // 0 = curva principal; 1.. = extras

    // Avançado
    readonly FlowLayoutPanel _advBox = new() { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, BackColor = Theme.Surface, Margin = new Padding(0, 8, 0, 0) };
    readonly NumericUpDown _min = Num(0, 100), _max = Num(0, 100), _up = Num(0.5m, 100), _down = Num(0.5m, 100), _hyst = Num(0, 15), _smooth = Num(0, 30);
    readonly CheckBox _zeroOn = new() { Text = "Parar a ventoinha (0 RPM) quando tudo estiver abaixo de", AutoSize = true, Margin = new Padding(0, 6, 4, 0) };
    readonly NumericUpDown _zeroTemp = Num(25, 70);
    readonly NiceButton _calBtn = new("Calibrar", NiceButton.Kind.Secondary, Icon2.Wand);
    readonly Label _calInfo = new() { AutoSize = true, Margin = new Padding(6, 9, 0, 0) };

    bool _loading, _advOpen;

    public event EventHandler? HideRequested;
    public event EventHandler? SettingsCopied;
    public FanChannel Fan => _fan;

    static FlowLayoutPanel Row() => new() { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false, Margin = new Padding(0, 3, 0, 3), BackColor = Theme.Surface };
    static NumericUpDown Num(decimal min, decimal max) => new()
    {
        Minimum = min, Maximum = max, Width = 58, DecimalPlaces = 0, Margin = new Padding(2, 3, 14, 0),
        BackColor = Theme.Surface2, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle
    };
    static Label L(string t, int top = 7) => new() { Text = t, AutoSize = true, Margin = new Padding(0, top, 2, 0), ForeColor = Theme.SubText };

    public FanPanel(FanChannel fan, HardwareService hw, AppConfig cfg, Action save)
    {
        _fan = fan; _hw = hw; _cfg = cfg; _save = save;
        Radius = 14;
        Stripe = FanAccent; _badge.Tint = FanAccent; _bar.HeatColors = false; _bar.Tint = FanAccent;
        _mode.ItemColors = new[] { Theme.ModeAuto, Theme.ModeManual, Theme.ModeCurve };
        ForeColor = Theme.Text;
        Font = Ui.F(9f);
        _name.BackColor = Theme.Surface; _name.ForeColor = Theme.Text;
        _sub.ForeColor = Theme.SubText; _sub.BackColor = Theme.Surface;
        _rpm.BackColor = Theme.Surface;
        _rpm.Size = new Size(TextRenderer.MeasureText("00000 RPM", _rpm.Font).Width + 6, 36);
        _rpm.Text = "—";
        _spark.Tint = FanAccent; _spark.BackColor = Theme.Surface;
        _track.Tint = FanAccent; _track.Height = 30;
        _curve.Tint = FanAccent;
        foreach (var c in new Control[] { _source, _manualNum }) { c.BackColor = Theme.Surface2; c.ForeColor = Theme.Text; }
        _calInfo.ForeColor = Theme.SubText;
        _zeroOn.ForeColor = Theme.Text;

        // Cabeçalho: ícone, nome, rotação e status
        _head.Controls.AddRange(new Control[] { _badge, _name, _tag, _sub, _spark, _rpm, _status });
        _tag.Text = TagText();
        _tag.BackColor = Theme.Surface;

        _modeRow.Controls.AddRange(new Control[] { _mode, _modeSpacer, _advBtn, _identify, _hide });
        _modeRow.Margin = new Padding(0, 10, 0, 0);

        // Atalhos do modo manual: 25/50/75/100% e ajuste fino
        foreach (var (txt, val, rel) in new[] { ("25% SILENCIOSO", 25, false), ("50% NORMAL", 50, false), ("75% FORTE", 75, false), ("100% MÁXIMO", 100, false),
                                                ("-5%", -5, true), ("-1%", -1, true), ("+1%", 1, true), ("+5%", 5, true) })
        {
            var b = new NiceButton(txt, NiceButton.Kind.Secondary) { Height = 26, Font = Ui.Mono(7.5f), Margin = new Padding(0, 2, rel ? 4 : 6, 2), Radius = 6 };
            if (txt == "-5%") b.Margin = new Padding(18, 2, 4, 2);
            int v = val; bool relative = rel;
            b.Click += (_, _) => SetManual(Math.Clamp(relative ? _track.Value + v : v, _track.Minimum, 100));
            _quickRow.Controls.Add(b);
        }

        _manualRow.Controls.Add(_track);
        _manualNum.Margin = new Padding(6, 3, 2, 0);
        _manualRow.Controls.Add(_manualNum);
        _manualRow.Controls.Add(L("%"));

        _curveRow.Controls.Add(L("Seguir:"));
        _source.Margin = new Padding(4, 4, 8, 0);
        _curveRow.Controls.AddRange(new Control[] { _source, _presetBtn, _copyBtn });
        _curve.Margin = new Padding(0, 4, 0, 2);

        var advA = Row();
        advA.Controls.AddRange(new Control[]
        {
            L("Mín. %"), _min, L("Máx. %"), _max, L("Subida %/s"), _up, L("Descida %/s"), _down,
        });
        var advB = Row();
        advB.Controls.AddRange(new Control[] { L("Histerese °C"), _hyst, L("Suavizar temperatura (s)"), _smooth });
        var advC = Row();
        advC.Controls.AddRange(new Control[] { _zeroOn, _zeroTemp, L("°C") });
        var advD = Row();
        advD.Controls.AddRange(new Control[] { _calBtn, _calInfo });
        advD.Margin = new Padding(0, 8, 0, 0);
        _advBox.Controls.AddRange(new Control[] { Divider(), advA, advB, advC, advD });

        var tip = new ToolTip();
        tip.SetToolTip(_min, "Velocidade mínima nos modos Manual e Curva");
        tip.SetToolTip(_max, "Velocidade máxima nos modos Manual e Curva (a segurança ignora este limite)");
        tip.SetToolTip(_up, "Quanto a velocidade pode subir por segundo no modo Curva");
        tip.SetToolTip(_down, "Quanto a velocidade pode descer por segundo no modo Curva");
        tip.SetToolTip(_hyst, "A temperatura precisa cair esse tanto antes de a ventoinha desacelerar (evita sobe-e-desce)");
        tip.SetToolTip(_smooth, "Média da temperatura nos últimos segundos. Evita que picos rápidos do Ryzen acelerem a ventoinha à toa. 0 = desligado");
        tip.SetToolTip(_zeroOn, "Boa para ventoinhas do gabinete. Não use na ventoinha do processador. Volta a girar 3 °C acima do limite; a segurança sempre funciona");
        tip.SetToolTip(_identify, "Coloca esta ventoinha em 100% por 5 segundos para você descobrir qual é");
        tip.SetToolTip(_calBtn, "Testa a ventoinha de 100% a 0% (1 a 2 minutos) para descobrir a rotação máxima e o % mínimo em que ela gira");

        _body.Controls.AddRange(new Control[] { _head, _bar, _manualTitle, _manualRow, _quickRow, _curveTitle, _sourcesRow, _curveRow, _curve, _advBox, _modeRow });
        Controls.Add(_body);

        foreach (var t in hw.Temps) if ((!t.IsLimit && !_cfg.SensorHidden(t.Id)) || t.Id == S.TempSource) _source.Items.Add(t);
        BuildPresetMenu();
        Reload();
        Wire();
        if (_fan.RpmSensor == null) { _calBtn.Enabled = false; _calInfo.Text = "Sem sensor de rotação: não dá para calibrar."; }
    }

    static Control Divider() => new Panel { Height = 1, Width = 10, BackColor = Theme.Border, Margin = new Padding(0, 0, 0, 8), Tag = "divider" };

    void BuildPresetMenu()
    {
        var m = new ContextMenuStrip();
        foreach (var (name, _) in CurvePresets.All)
            m.Items.Add(name, null, (_, _) =>
            {
                var c = SelectedCurve();
                c.Curve = CurvePresets.Get(name);
                if (_selCurve == 0) S.Curve = c.Curve;
                _curve.Points = c.Curve; _save();
            });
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
        _name.TextChanged += (_, _) => { LayoutName(); if (_loading) return; _fan.Info.Name = _name.Text; _save(); };
        _mode.SelectedIndexChanged += (_, _) =>
        {
            if (_loading) return;
            S.Mode = _mode.SelectedIndex switch { 1 => FanMode.Manual, 2 => FanMode.Curva, _ => FanMode.Auto };
            _save(); UpdateSections();
        };
        _track.ValueChanged += (_, _) => { if (_loading) return; SetManual(_track.Value); };
        _manualNum.ValueChanged += (_, _) => { if (_loading) return; SetManual((int)_manualNum.Value); };
        _source.SelectedIndexChanged += (_, _) =>
        {
            if (_loading || _source.SelectedItem is not TempSource ts) return;
            if (_selCurve == 0) S.TempSource = ts.Id;
            else S.ExtraCurves[_selCurve - 1].TempSource = ts.Id;
            _save(); BuildSourceChips();
        };
        _curve.CurveChanged += (_, _) => _save();
        _hide.Click += (_, _) => HideRequested?.Invoke(this, EventArgs.Empty);
        _identify.Click += (_, _) => _hw.Identify(_fan);
        _advBtn.Click += (_, _) => { _advOpen = !_advOpen; UpdateSections(); };
        _calBtn.Click += (_, _) =>
        {
            if (_hw.Latest.Fans[_fan.Index].Calibrating) { _hw.CancelCalibration(_fan); return; }
            if (MessageBox.Show(FindForm(), $"Calibrar \"{_fan.Info.Name}\"?\n\nA ventoinha vai para 100% e depois desce até parar, para medir a rotação e o % mínimo. " +
                    "Leva de 1 a 2 minutos. Faça com o PC em repouso (sem jogos abertos). Se esquentar, a calibração para sozinha.",
                    "Calibração automática", MessageBoxButtons.OKCancel, MessageBoxIcon.Information) != DialogResult.OK) return;
            if (_hw.StartCalibration(_fan)) { _calBtn.Text = "Cancelar calibração"; _calInfo.Text = "Calibrando…"; }
        };

        void Adv(NumericUpDown n, Action<float> set) =>
            n.ValueChanged += (_, _) => { if (_loading) return; set((float)n.Value); _save(); };
        Adv(_min, v => { S.MinPercent = v; _curve.MinPercent = v; });
        Adv(_max, v => S.MaxPercent = v);
        Adv(_up, v => S.RampUp = v);
        Adv(_down, v => S.RampDown = v);
        Adv(_hyst, v => S.Hysteresis = v);
        Adv(_smooth, v => S.SmoothingSec = v);
        Adv(_zeroTemp, v => { if (_zeroOn.Checked) S.ZeroRpmBelow = v; });
        _zeroOn.CheckedChanged += (_, _) =>
        {
            if (_loading) return;
            S.ZeroRpmBelow = _zeroOn.Checked ? (float)_zeroTemp.Value : null;
            _zeroTemp.Enabled = _zeroOn.Checked;
            _save();
        };
    }

    void SetManual(int v)
    {
        _loading = true;
        _track.Value = v;
        _manualNum.Value = Math.Clamp(v, _manualNum.Minimum, _manualNum.Maximum);
        _loading = false;
        S.ManualPercent = v;
        _save();
    }

    SourceCurve SelectedCurve()
    {
        var s = S;
        if (_selCurve > s.ExtraCurves.Count) _selCurve = 0;
        return _selCurve == 0 ? new SourceCurve { TempSource = s.TempSource, Curve = s.Curve } : s.ExtraCurves[_selCurve - 1];
    }

    string ShortName(string id) => id switch
    {
        TempIds.Cpu => "CPU",
        TempIds.Gpu => "GPU",
        TempIds.Max => "Maior CPU/GPU",
        TempIds.Media => "Média CPU/GPU",
        _ => _hw.TempLabel(id).Replace("Placa-mãe: ", "")
    };

    /// <summary>Botões de cada temperatura que a ventoinha segue (cada uma tem sua curva).</summary>
    void BuildSourceChips()
    {
        _sourcesRow.SuspendLayout();
        foreach (Control c in _sourcesRow.Controls.Cast<Control>().ToList()) { _sourcesRow.Controls.Remove(c); c.Dispose(); }
        _sourcesRow.Controls.Add(L("Curvas:", 8));
        var s = S;
        int i = 0;
        foreach (var c in s.AllCurves())
        {
            int idx = i++;
            var chip = new NiceButton(ShortName(c.TempSource), idx == _selCurve ? NiceButton.Kind.Primary : NiceButton.Kind.Secondary, Icon2.Thermo)
            { Height = 28, Radius = 14, Font = Ui.Semi(8.5f), Margin = new Padding(4, 2, 0, 2) };
            chip.Click += (_, _) => { _selCurve = idx; LoadSelectedCurve(); BuildSourceChips(); };
            _sourcesRow.Controls.Add(chip);
        }
        if (s.ExtraCurves.Count < 3)
        {
            var add = new NiceButton("Temperatura", NiceButton.Kind.Ghost, Icon2.Plus) { Height = 28, Font = Ui.F(8.5f), Margin = new Padding(6, 2, 0, 2) };
            add.Click += (_, _) =>
            {
                var used = S.AllCurves().Select(x => x.TempSource).ToHashSet();
                string next = new[] { TempIds.Gpu, TempIds.Cpu }.FirstOrDefault(x => !used.Contains(x))
                              ?? _hw.Temps.First(t => t.Sensor != null && !t.IsLimit && !used.Contains(t.Id)).Id;
                S.ExtraCurves.Add(new SourceCurve { TempSource = next, Curve = FanSettings.CopyCurve(S.Curve) });
                _selCurve = S.ExtraCurves.Count;
                _save(); LoadSelectedCurve(); BuildSourceChips(); FitHeight();
            };
            _sourcesRow.Controls.Add(add);
        }
        if (_selCurve > 0)
        {
            var rem = new NiceButton("Remover esta", NiceButton.Kind.Ghost, Icon2.Trash) { Height = 28, Font = Ui.F(8.5f), Margin = new Padding(2, 2, 0, 2) };
            rem.Click += (_, _) => { S.ExtraCurves.RemoveAt(_selCurve - 1); _selCurve = 0; _save(); LoadSelectedCurve(); BuildSourceChips(); };
            _sourcesRow.Controls.Add(rem);
        }
        if (s.ExtraCurves.Count > 0)
            _sourcesRow.Controls.Add(new Label { Text = "vale a curva que pedir mais velocidade", AutoSize = true, ForeColor = Theme.SubText, Margin = new Padding(8, 8, 0, 0) });
        _sourcesRow.ResumeLayout();
    }

    void LoadSelectedCurve()
    {
        _loading = true;
        var c = SelectedCurve();
        _source.SelectedItem = _hw.FindTemp(c.TempSource);
        _curve.Points = c.Curve;
        _loading = false;
    }

    /// <summary>Atualiza os nomes na lista de temperaturas (depois de renomear sensores).</summary>
    public void RefreshSources()
    {
        _loading = true;
        var sel = _source.SelectedItem;
        _source.BeginUpdate();
        _source.Items.Clear();
        foreach (var t in _hw.Temps) if ((!t.IsLimit && !_cfg.SensorHidden(t.Id)) || t == sel) _source.Items.Add(t);
        _source.SelectedItem = sel;
        _source.EndUpdate();
        _loading = false;
        BuildSourceChips();
    }

    /// <summary>Recarrega tudo a partir do perfil ativo.</summary>
    public void Reload()
    {
        _loading = true;
        var s = S;
        _name.Text = _fan.Info.Name;
        _mode.SelectedIndex = s.Mode switch { FanMode.Manual => 1, FanMode.Curva => 2, _ => 0 };
        int hwMin = (int)Math.Ceiling(Math.Max(_fan.HwMin, AppConfig.MinManualPercent));
        _track.Minimum = hwMin; _manualNum.Minimum = hwMin;
        _track.Value = (int)Math.Clamp(s.ManualPercent, hwMin, 100);
        _manualNum.Value = _track.Value;
        _curve.MinPercent = Math.Max(s.MinPercent, _fan.HwMin);
        _min.Value = (decimal)Math.Clamp(s.MinPercent, 0, 100);
        _max.Value = (decimal)Math.Clamp(s.MaxPercent, 0, 100);
        _up.Value = (decimal)Math.Clamp(s.RampUp, 0.5f, 100);
        _down.Value = (decimal)Math.Clamp(s.RampDown, 0.5f, 100);
        _hyst.Value = (decimal)Math.Clamp(s.Hysteresis, 0, 15);
        _smooth.Value = (decimal)Math.Clamp(s.SmoothingSec, 0, 30);
        _zeroOn.Checked = s.ZeroRpmBelow != null;
        _zeroTemp.Value = (decimal)Math.Clamp(s.ZeroRpmBelow ?? 40, 25, 70);
        _zeroTemp.Enabled = _zeroOn.Checked;
        _hide.Text = _fan.Info.Visible ? "Ocultar" : "Mostrar";
        _hide.Glyph = _fan.Info.Visible ? Icon2.EyeOff : Icon2.Eye;
        LayoutModeRow();
        _loading = false;
        _selCurve = Math.Min(_selCurve, s.ExtraCurves.Count);
        LoadSelectedCurve();
        BuildSourceChips();
        UpdateCalInfo();
        UpdateSections();
    }

    void UpdateCalInfo()
    {
        var c = _fan.Info.Calibration;
        _sub.Text = (_fan.IsGpu ? "Placa de vídeo" : "Placa-mãe") + (c != null ? $" · máx. {c.MaxRpm:0} RPM" : "");
        if (_fan.RpmSensor == null) return;
        _calBtn.Enabled = true;
        _calInfo.Text = c == null
            ? "Ainda não calibrada."
            : $"Calibrada em {c.When:dd/MM}: máx. {c.MaxRpm:0} RPM · para abaixo de {c.StopPercent:0}% · volta a girar com {c.StartPercent:0}%";
        _sub.Text = (_fan.IsGpu ? "Placa de vídeo" : "Placa-mãe") + (c != null ? $" · máx. {c.MaxRpm:0} RPM" : "");
    }

    /// <summary>Chamado quando a calibração termina ou é cancelada.</summary>
    public void CalibrationDone(string msg)
    {
        _calBtn.Text = "Calibrar";
        UpdateCalInfo();
        if (_fan.Info.Calibration == null || !msg.StartsWith("Calibração concluída")) _calInfo.Text = msg;
        else if (S.MinPercent < _fan.Info.Calibration.StopPercent + 5 && S.ZeroRpmBelow == null && _fan.Info.Calibration.StopPercent > 0)
            _calInfo.Text += $"  ·  dica: use Mín. {_fan.Info.Calibration.StopPercent + 5:0}% para ela nunca parar sem querer";
    }

    void UpdateSections()
    {
        SuspendLayout();
        var m = S.Mode;
        _manualRow.Visible = _manualTitle.Visible = _quickRow.Visible = m == FanMode.Manual;
        _sourcesRow.Visible = _curveRow.Visible = _curve.Visible = _curveTitle.Visible = m == FanMode.Curva;
        _advBox.Visible = _advOpen;
        _advBtn.Style = _advOpen ? NiceButton.Kind.Secondary : NiceButton.Kind.Ghost;
        _advBtn.Invalidate();
        ResumeLayout();
        FitHeight();
    }

    public void SetWidth(int w)
    {
        Width = w;
        int inner = w - 36;
        _head.Width = inner;
        _bar.Width = inner;
        _curve.Width = inner;
        _track.Width = Math.Max(200, inner - 110);
        _manualTitle.Width = _curveTitle.Width = inner;
        foreach (Control c in _advBox.Controls) if ((c.Tag as string) == "divider") c.Width = inner;
        LayoutModeRow();
        LayoutHead();
        FitHeight();
    }

    /// <summary>Modo à esquerda e Avançado/Identificar/Ocultar encostados à direita.</summary>
    void LayoutModeRow()
    {
        int inner = Width - 36;
        int used = _mode.Width + _mode.Margin.Horizontal;
        foreach (var b in new Control[] { _advBtn, _identify, _hide }) used += b.Width + b.Margin.Horizontal;
        _modeSpacer.Width = Math.Max(1, inner - used - 2);
    }

    void LayoutHead()
    {
        int right = _head.Width;
        _status.Location = new Point(right - _status.Width, 11);
        _rpm.Location = new Point(right - _status.Width - 14 - _rpm.Width, 4);
        _spark.Location = new Point(_rpm.Left - 18 - _spark.Width, 2);
        LayoutName();
        _spark.Visible = _spark.Left > (_tag.Visible ? _tag.Right : _name.Right) + 10;
    }

    void FitHeight()
    {
        _body.PerformLayout();
        Height = _body.PreferredSize.Height + 28;
    }

    public void RefreshReadings(HardwareSnapshot snap)
    {
        var r = snap.Fans[_fan.Index];
        float? rpm = r.Rpm;
        // O sensor de RPM da placa pode aparecer alguns segundos depois de abrir o programa
        if (!_calBtn.Enabled && _fan.RpmSensor != null && r.Calibrating == false) UpdateCalInfo();
        bool relayout = false;
        // O número desliza até a leitura nova (não pula)
        if (_rpmShown.Set(rpm))
            Anim.Run(_rpmAnim ??= dt => { bool more = _rpmShown.Step(dt); SetRpmText(_rpmShown.Current); return more && !IsDisposed; });
        else SetRpmText(rpm);
        _rpm.ForeColor = rpm is null or < 1 ? Theme.SubText : Theme.Text;

        string pct = r.Applied is float a ? $"{a:0}%" : r.ControlPercent is float v ? $"{v:0}% (BIOS)" : "";
        string st = string.IsNullOrEmpty(pct) ? r.Status : $"{pct} · {r.Status}";
        if (_status.Text != st) { _status.Text = st; relayout = true; }
        _status.Color = r.Alert ? Theme.Danger : r.Calibrating ? Theme.Yellow : r.ZeroRpm ? Theme.Good : ModeColor;
        if (_manualTitle.Visible && r.Applied is float ap) _manualTitle.Set("", $"{ap:0}% DUTY CYCLE");
        _bar.Value = r.Applied ?? r.ControlPercent;
        _bar.Muted = false;
        _badge.Spin(rpm ?? 0, true);
        _spark.Push(rpm);
        string cap = $"HISTÓRICO {30 * _cfg.IntervalMs / 1000}S";
        if (_spark.Caption != cap) _spark.Caption = cap;
        if (relayout) LayoutHead();

        if (_curve.Visible)
        {
            var c = SelectedCurve();
            _curve.SetLive(snap.ReadTemp(c.TempSource), r.Applied);
        }
        if (!r.Calibrating && _calBtn.Text != "Calibrar" && _hw.Latest.Fans[_fan.Index].Calibrating == false && _calInfo.Text == "Calibrando…") _calBtn.Text = "Calibrar";
        var state = (r.Alert, r.Applied != null);
        if (state != _lastState) { _lastState = state; BorderColor = r.Alert ? Theme.Danger : null; Stripe = r.Alert ? Theme.Danger : FanAccent; Invalidate(); }
    }

    void SetRpmText(float? rpm)
    {
        string t = rpm is float v ? $"{v:0} RPM" : "—";
        if (_rpm.Text != t) _rpm.Text = t;
    }

    /// <summary>Nome do tamanho do texto, com a etiqueta logo depois (o nome continua editável).</summary>
    void LayoutName()
    {
        int tw = TextRenderer.MeasureText(string.IsNullOrEmpty(_name.Text) ? "M" : _name.Text, _name.Font).Width + 8;
        _name.Width = Math.Clamp(tw, 60, 300);
        _tag.Location = new Point(_name.Right + 6, 5);
        _tag.Visible = _tag.Width > 0;
    }

    /// <summary>Etiqueta ao lado do nome: modelo da placa de vídeo ou o canal da placa-mãe.</summary>
    string TagText()
    {
        if (_fan.IsGpu)
        {
            var n = _hw.GpuTemp?.Hardware.Name ?? "";
            foreach (var p in new[] { "NVIDIA GeForce ", "NVIDIA ", "AMD Radeon ", "AMD " }) if (n.StartsWith(p)) n = n[p.Length..];
            return n.Trim();
        }
        return (_fan.ControlSensor.Name ?? "").Replace("Fan Control", "Canal").Trim();
    }

    /// <summary>Cor própria desta ventoinha (faixa lateral, ícone e brilho).</summary>
    Color FanAccent => _fan.IsGpu ? Theme.Gpu : Theme.FanColor(_fan.Index);
    Color ModeColor => S.Mode switch { FanMode.Manual => Theme.ModeManual, FanMode.Curva => Theme.ModeCurve, _ => Theme.ModeAuto };

    (bool alert, bool controlled) _lastState = (false, false);
}

/// <summary>Ícone da ventoinha que gira mais rápido conforme a rotação (60 quadros/s, acelera e freia aos poucos).</summary>
public class FanBadge : Control
{
    float _angle, _speed, _rpm;
    /// <summary>Cor do ícone.</summary>
    public Color Tint { get; set; } = Theme.Accent;
    Func<float, bool>? _anim;

    public FanBadge()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        Size = new Size(40, 40);
    }

    /// <summary>Velocidade de giro na tela (graus/s) para uma rotação real. 1400 RPM ≈ 1 volta por segundo.</summary>
    static float VisualSpeed(float rpm) => rpm < 1 ? 0 : Math.Min(900, 60 + rpm * 0.22f);

    public void Spin(float rpm, bool controlled)
    {
        _rpm = rpm;
        if (VisualSpeed(rpm) > 0 || _speed > 0.5f) Anim.Run(_anim ??= Step);
    }

    bool Step(float dt)
    {
        if (!Anim.OnScreen(this)) return false;
        float target = VisualSpeed(_rpm);
        _speed += (target - _speed) * (1 - MathF.Exp(-dt / 0.7f));
        if (target == 0 && _speed < 0.5f) _speed = 0;
        _angle = (_angle + _speed * dt) % 360;
        Invalidate();
        return _speed > 0 || target > 0;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Theme.Surface);
        Ui.Smooth(g);
        var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        using (var path = Ui.Round(r, 12))
        {
            using (var b = new SolidBrush(Theme.Mix(Theme.Surface2, Tint, Theme.Dark ? .10f : .08f))) g.FillPath(b, path);
            using (var bp = new Pen(Theme.Alpha(Tint, 90))) g.DrawPath(bp, path);
        }
        var st = g.Save();
        g.TranslateTransform(Width / 2f, Height / 2f);
        g.RotateTransform(_angle);
        Ui.DrawIcon(g, Icon2.Fan, new RectangleF(-11, -11, 22, 22), Tint);
        g.Restore(st);
    }
}
