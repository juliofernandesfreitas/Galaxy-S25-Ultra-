using System.Diagnostics;
using System.Drawing.Drawing2D;

namespace ControleVentoinhas;

/// <summary>
/// Aba "RGB": as luzes da placa-mãe (ASUS Aura) e do que estiver nos conectores RGB/ARGB, pelo OpenRGB.
/// Efeito, cor, brilho e velocidade; a fita de LEDs no topo usa a mesma conta das luzes de verdade.
/// </summary>
public class RgbPage : Panel
{
    readonly AppConfig _cfg;
    readonly Func<RgbService?> _svc;
    readonly Action _changed;
    readonly FlowLayoutPanel _stack;
    readonly System.Windows.Forms.Timer _timer = new() { Interval = 600 };
    bool _sync;
    RgbPrefs P => _cfg.Rgb;

    static readonly RgbEffect[] EffectOrder = RgbNames.Effects.Select(e => e.Effect).ToArray();
    static readonly Color[] EffectColors = EffectOrder.Select(e => e switch
    {
        RgbEffect.Static => Theme.Sky, RgbEffect.Breathing => Theme.Teal, RgbEffect.Temperature => Theme.Orange,
        RgbEffect.Wave => Theme.Blue, RgbEffect.Off => Theme.Slate, _ => Theme.Yellow,
    }).ToArray();
    static readonly (string Id, string Label)[] TempSources =
    {
        (TempIds.Max, "A maior (processador ou placa de vídeo)"), (TempIds.Cpu, "Processador"), (TempIds.Gpu, "Placa de vídeo"),
    };

    // Situação
    readonly Card _stateCard;
    readonly Toggle _enabled = new() { Tint = Theme.Lime, Margin = new Padding(0, 4, 10, 0) };
    readonly Label _stateTitle = new() { AutoSize = true, Font = Ui.Hud(11.5f), ForeColor = Theme.Text, Margin = new Padding(0, 2, 0, 4) };
    readonly Label _stateMsg = new() { AutoSize = true, ForeColor = Theme.SubText, Margin = new Padding(0, 0, 0, 8) };
    readonly NiceButton _reconnect = new("Procurar de novo", NiceButton.Kind.Secondary, Icon2.Search) { Height = 32, Margin = new Padding(0, 0, 8, 0) };
    readonly NiceButton _armoury = new("Parar a Armoury Crate", NiceButton.Kind.Danger) { Height = 32, Margin = new Padding(0, 0, 8, 0), Visible = false };
    readonly NiceButton _pickExe = new("Mostrar onde está o OpenRGB", NiceButton.Kind.Secondary, Icon2.Search) { Height = 32, Margin = new Padding(0, 0, 8, 0) };
    readonly NiceButton _download = new("Baixar o OpenRGB (openrgb.org)", NiceButton.Kind.Ghost, Icon2.Plus) { Height = 32, Margin = new Padding(0, 0, 8, 0) };

    // Efeito
    readonly Card _effectCard;
    readonly Segmented _effect = new(RgbNames.Effects.Select(e => e.Name).ToArray()) { ItemColors = EffectColors, Margin = new Padding(0, 2, 0, 6) };
    readonly Label _hint = new() { AutoSize = true, ForeColor = Theme.SubText, Margin = new Padding(0, 0, 0, 8) };
    readonly LedStrip _strip = new() { Height = 54, Width = 700, Margin = new Padding(0, 2, 0, 10) };
    readonly FlowLayoutPanel _colorBox = Flow();
    readonly FlowLayoutPanel _swatches = new() { AutoSize = true, WrapContents = false, BackColor = Theme.Surface, Margin = new Padding(0, 2, 0, 6) };
    readonly HueBar _hue = new() { Width = 520, Height = 26, Margin = new Padding(0, 2, 12, 6) };
    readonly Label _hex = new() { AutoSize = true, Font = Ui.Mono(9.5f), ForeColor = Theme.Text, Margin = new Padding(0, 6, 0, 0) };
    readonly Slider _bright = new() { Minimum = 0, Maximum = 100, Width = 420, Margin = new Padding(0, 0, 10, 4) };
    readonly Label _brightVal = new() { AutoSize = true, Font = Ui.Mono(9.5f), ForeColor = Theme.Text, Margin = new Padding(0, 6, 0, 0) };
    readonly FlowLayoutPanel _speedRow = Row();
    readonly Slider _speed = new() { Minimum = 0, Maximum = 100, Width = 420, Margin = new Padding(0, 0, 10, 4) };
    readonly Label _speedVal = new() { AutoSize = true, Font = Ui.Mono(9.5f), ForeColor = Theme.Text, Margin = new Padding(0, 6, 0, 0) };
    readonly FlowLayoutPanel _tempRow = Row();
    readonly NiceCombo _tempSrc = new() { Width = 320, Margin = new Padding(0, 2, 10, 4) };
    readonly Label _tempNow = new() { AutoSize = true, Font = Ui.Mono(9.5f), ForeColor = Theme.Text, Margin = new Padding(0, 6, 0, 0) };

    // Aparelhos
    readonly Card _devCard;
    readonly FlowLayoutPanel _devList = Flow();
    string _devSig = "";

    // Opções
    readonly Toggle _alert = new() { Tint = Theme.Red, Margin = new Padding(0, 4, 10, 0) };
    readonly Toggle _night = new() { Tint = Theme.Blue, Margin = new Padding(0, 4, 10, 0) };
    readonly HudTextBox _from = new() { Width = 70, Tint = Theme.Blue, Margin = new Padding(0, 2, 6, 0) };
    readonly HudTextBox _to = new() { Width = 70, Tint = Theme.Blue, Margin = new Padding(6, 2, 0, 0) };
    readonly Toggle _mirror = new() { Tint = Theme.Sky, Margin = new Padding(0, 4, 10, 0) };
    readonly Toggle _autoStart = new() { Tint = Theme.Teal, Margin = new Padding(0, 4, 10, 0) };
    readonly Label _path = new() { AutoSize = true, ForeColor = Theme.SubText, Margin = new Padding(50, 0, 0, 8) };
    readonly HudTextBox _host = new() { Width = 140, Margin = new Padding(0, 2, 6, 0) };
    readonly HudStepper _port = new() { Minimum = 1, Maximum = 65535, Suffix = "", Width = 110, Height = 28, Tint = Theme.Teal, Margin = new Padding(6, 2, 0, 0) };

    public RgbPage(AppConfig cfg, Func<RgbService?> svc, Action changed)
    {
        _cfg = cfg; _svc = svc; _changed = changed;
        BackColor = Theme.Back;
        AutoScroll = true;
        Padding = new Padding(16, 14, 16, 18);
        _stack = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, BackColor = Theme.Back };
        Controls.Add(_stack);
        Resize += (_, _) => { Ui.CenterPadding(this); FitWidths(); };

        // ---- Situação ----
        _stateCard = NewCard(Theme.Slate);
        var sf = Flow();
        var head = Row();
        head.Controls.Add(_enabled);
        head.Controls.Add(_stateTitle);
        sf.Controls.Add(head);
        sf.Controls.Add(_stateMsg);
        var btns = Row();
        btns.Controls.Add(_reconnect); btns.Controls.Add(_armoury); btns.Controls.Add(_pickExe); btns.Controls.Add(_download);
        sf.Controls.Add(btns);
        sf.Controls.Add(Para("A Central do PC acende as luzes pelo OpenRGB (programa gratuito, código aberto), que conversa com o Aura da placa-mãe. " +
            "Ela abre o OpenRGB sozinha, já com o servidor ligado. A Armoury Crate não pode estar mexendo nas luzes ao mesmo tempo.", 760));
        _stateCard.Controls.Add(sf);
        _stack.Controls.Add(_stateCard);

        _enabled.CheckedChanged += (_, _) => Change(p => p.Enabled = _enabled.Checked);
        _reconnect.Click += async (_, _) =>
        {
            if (_svc() is not { } s) return;
            _reconnect.Enabled = false;
            try { await s.Reconnect(); } catch { }
            _reconnect.Enabled = true;
            RefreshStatus();
        };
        _armoury.Click += async (_, _) =>
        {
            if (MessageBox.Show(FindForm(), "Parar o serviço de luzes da Armoury Crate (LightingService) e deixar ele manual?\n\n" +
                    "A Armoury Crate continua funcionando para o resto; só deixa de mexer nas luzes. Dá para voltar em Serviços do Windows.",
                    "Central do PC", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            _armoury.Enabled = false;
            string? err = await Task.Run(ArmouryCrate.StopLighting);
            if (_svc() is { } s) { try { await s.Reconnect(); } catch { } }
            _armoury.Enabled = true;
            if (err != null) MessageBox.Show(FindForm(), err, "Central do PC", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            RefreshStatus();
        };
        _pickExe.Click += (_, _) => PickOpenRgb();
        _download.Click += (_, _) => { try { Process.Start(new ProcessStartInfo("https://openrgb.org/releases.html") { UseShellExecute = true }); } catch { } };

        // ---- Efeito e cor ----
        _effectCard = NewCard(Theme.Sky);
        var ef = Flow();
        ef.Controls.Add(Title("Efeito das luzes"));
        ef.Controls.Add(_effect);
        ef.Controls.Add(_hint);
        _strip.Look = PreviewLook;
        ef.Controls.Add(_strip);

        _colorBox.BackColor = Theme.Surface;
        _colorBox.Controls.Add(Caption("Cor"));
        foreach (var (name, hex) in RgbNames.Presets)
        {
            var sw = new Swatch(RgbColor.Parse(hex) ?? RgbColor.Black, name) { Margin = new Padding(0, 0, 8, 0) };
            sw.Click += (_, _) => Change(p => p.Color = hex);
            _swatches.Controls.Add(sw);
        }
        _colorBox.Controls.Add(_swatches);
        var hueRow = Row();
        hueRow.Controls.Add(_hue);
        hueRow.Controls.Add(_hex);
        _colorBox.Controls.Add(hueRow);
        ef.Controls.Add(_colorBox);
        _hue.HueChanged += h => Change(p => p.Color = RgbColor.FromHue(h).Hex);

        ef.Controls.Add(Caption("Brilho"));
        var br = Row();
        br.Controls.Add(_bright); br.Controls.Add(_brightVal);
        ef.Controls.Add(br);
        _bright.ValueChanged += (_, _) => { _brightVal.Text = $"{_bright.Value}%"; Change(p => p.Brightness = _bright.Value); };

        _speedRow.FlowDirection = FlowDirection.TopDown;
        _speedRow.Controls.Add(Caption("Velocidade"));
        var sp = Row();
        sp.Controls.Add(_speed); sp.Controls.Add(_speedVal);
        _speedRow.Controls.Add(sp);
        ef.Controls.Add(_speedRow);
        _speed.ValueChanged += (_, _) => { _speedVal.Text = $"{_speed.Value}%"; Change(p => p.Speed = _speed.Value); };

        _tempRow.FlowDirection = FlowDirection.TopDown;
        _tempRow.Controls.Add(Caption("Temperatura que as luzes seguem"));
        var tr = Row();
        foreach (var (_, label) in TempSources) _tempSrc.Items.Add(label);
        _tempSrc.BackColor = Theme.Surface2; _tempSrc.ForeColor = Theme.Text;
        tr.Controls.Add(_tempSrc); tr.Controls.Add(_tempNow);
        _tempRow.Controls.Add(tr);
        _tempRow.Controls.Add(Para("35 °C ou menos fica azul, 55 °C verde, 65 °C amarelo e 85 °C ou mais vermelho.", 760));
        ef.Controls.Add(_tempRow);
        _tempSrc.SelectedIndexChanged += (_, _) =>
        {
            if (_tempSrc.SelectedIndex >= 0 && _tempSrc.SelectedIndex < TempSources.Length) Change(p => p.TempSource = TempSources[_tempSrc.SelectedIndex].Id);
        };
        _effect.SelectedIndexChanged += (_, _) =>
        {
            if (_effect.SelectedIndex >= 0 && _effect.SelectedIndex < EffectOrder.Length) Change(p => p.Effect = EffectOrder[_effect.SelectedIndex]);
        };
        _effectCard.Controls.Add(ef);
        _stack.Controls.Add(_effectCard);

        // ---- Aparelhos ----
        _devCard = NewCard(Theme.Yellow);
        var df = Flow();
        df.Controls.Add(Title("Aparelhos que a Central controla"));
        df.Controls.Add(Para("O que o OpenRGB achou neste PC. Desligue a chave de um aparelho para a Central não mexer nele (ele volta como estava).", 760));
        df.Controls.Add(_devList);
        _devCard.Controls.Add(df);
        _stack.Controls.Add(_devCard);

        // ---- Opções ----
        var oc = NewCard(Theme.Teal);
        var of = Flow();
        of.Controls.Add(Title("Opções"));
        of.Controls.Add(ToggleLine(_alert, "Piscar em vermelho quando uma temperatura passar do aviso", "vale até no efeito Livre"));
        var nightRow = ToggleLine(_night, "Apagar à noite, das", null);
        nightRow.Controls.Add(_from);
        nightRow.Controls.Add(new Label { Text = "às", AutoSize = true, ForeColor = Theme.Text, Margin = new Padding(0, 7, 0, 0) });
        nightRow.Controls.Add(_to);
        of.Controls.Add(nightRow);
        of.Controls.Add(ToggleLine(_mirror, "As luzes do gabinete no desenho (aqui e no celular) seguem as de verdade", null));
        of.Controls.Add(ToggleLine(_autoStart, "Abrir o OpenRGB sozinho quando ele estiver fechado", null));
        of.Controls.Add(_path);
        var hostRow = Row();
        hostRow.Margin = new Padding(0, 4, 0, 0);
        hostRow.Controls.Add(new Label { Text = "Servidor do OpenRGB:", AutoSize = true, ForeColor = Theme.SubText, Margin = new Padding(0, 7, 8, 0) });
        hostRow.Controls.Add(_host);
        hostRow.Controls.Add(new Label { Text = "porta", AutoSize = true, ForeColor = Theme.SubText, Margin = new Padding(4, 7, 0, 0) });
        hostRow.Controls.Add(_port);
        of.Controls.Add(hostRow);
        oc.Controls.Add(of);
        _stack.Controls.Add(oc);
        _alert.CheckedChanged += (_, _) => Change(p => p.AlertFlash = _alert.Checked);
        _night.CheckedChanged += (_, _) => Change(p => p.NightOff = _night.Checked);
        _mirror.CheckedChanged += (_, _) => Change(p => p.CaseMirror = _mirror.Checked);
        _autoStart.CheckedChanged += (_, _) => Change(p => p.StartOpenRgb = _autoStart.Checked);
        _from.Box.Leave += (_, _) => TimeBox(_from, true);
        _to.Box.Leave += (_, _) => TimeBox(_to, false);
        _from.Box.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) TimeBox(_from, true); };
        _to.Box.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) TimeBox(_to, false); };
        _host.Box.Leave += (_, _) => HostBox();
        _host.Box.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) HostBox(); };
        _port.ValueChanged += (_, _) => Change(p => p.Port = (int)_port.Value);

        // ---- Ajuda ----
        var help = NewCard(Theme.Warn);
        var hf = Flow();
        hf.Controls.Add(Title("Como ligar as luzes na placa"));
        hf.Controls.Add(Para(
            "1. Ventoinhas e fitas ARGB (3 pinos, 5 V) vão no conector ADD_GEN2 da placa; as RGB comuns (4 pinos, 12 V) vão nos AURA RGB. Nunca ligue 5 V num conector de 12 V: queima os LEDs.\n" +
            "2. Se as ventoinhas estão numa controladora do gabinete, ligue o cabo de sincronia dela (3 pinos, \"SYNC\" ou \"M/B\") no ADD_GEN2. Sem esse cabo a placa não manda nas cores e só a controladora muda.\n" +
            "3. Feche a Armoury Crate (ou pare só as luzes dela no botão acima) e deixe a Central abrir o OpenRGB.\n" +
            "4. O conector ARGB começa com 0 LEDs no OpenRGB; a Central já põe 60. Se sobrar ou faltar luz no fim da fita, ajuste em \"Aparelhos\".", 760));
        help.Controls.Add(hf);
        _stack.Controls.Add(help);

        _timer.Tick += (_, _) => { if (Anim.OnScreen(this)) RefreshLive(); };
        VisibleChanged += (_, _) => { if (Visible) { RefreshAll(); _timer.Start(); } else _timer.Stop(); };
        RefreshAll();
    }

    /// <summary>O que a fita de prévia mostra: o que as luzes mostram agora (com aviso e noite) ou o efeito escolhido.</summary>
    RgbLook? PreviewLook()
    {
        var p = P;
        var st = _svc()?.Status;
        bool alert = st?.AlertNow ?? false, dark = st?.NightNow ?? false;
        if (p.Effect == RgbEffect.Free && !alert) return CaseLights.Look;
        return new RgbLook(p.Effect, RgbColor.Parse(p.Color) ?? new RgbColor(0, 180, 255), p.Brightness / 100f, p.Speed / 100f,
            st?.Temp ?? 50, alert, dark && p.Enabled);
    }

    void Change(Action<RgbPrefs> edit)
    {
        if (_sync) return;
        var n = P.Clone();
        edit(n);
        n.EnsureDefaults();
        _cfg.Rgb = n;
        _changed();
        RefreshAll();
    }

    void TimeBox(HudTextBox box, bool from)
    {
        if (_sync) return;
        if (PowerPrefs.TryTime(box.Box.Text, out var t))
        {
            string v = $"{t:hh\\:mm}";
            if ((from ? P.NightFrom : P.NightTo) != v) Change(p => { if (from) p.NightFrom = v; else p.NightTo = v; });
        }
        box.Box.Text = from ? P.NightFrom : P.NightTo;
    }

    void HostBox()
    {
        string h = _host.Box.Text.Trim();
        if (h.Length > 0 && h.Length <= 100 && !h.Any(char.IsWhiteSpace) && h != P.Host) Change(p => p.Host = h);
        _host.Box.Text = P.Host;
    }

    void PickOpenRgb()
    {
        using var dlg = new OpenFileDialog
        {
            Title = "Onde está o OpenRGB.exe?",
            Filter = "OpenRGB|OpenRGB.exe;openrgb*|Programas|*.exe",
            CheckFileExists = true,
        };
        try { if (OpenRgbLauncher.Find(P.OpenRgbPath) is string cur) dlg.InitialDirectory = Path.GetDirectoryName(cur) ?? ""; } catch { }
        if (dlg.ShowDialog(FindForm()) != DialogResult.OK) return;
        Change(p => { p.OpenRgbPath = dlg.FileName; p.Enabled = true; });
        if (_svc() is { } s) _ = s.Reconnect();
    }

    /// <summary>Põe nos controles o que está nas preferências e a situação de agora.</summary>
    public void RefreshAll()
    {
        if (IsDisposed) return;
        _sync = true;
        try
        {
            var p = P;
            _enabled.Checked = p.Enabled;
            int ei = Array.IndexOf(EffectOrder, p.Effect);
            if (ei >= 0) _effect.SelectedIndex = ei;
            _hint.Text = RgbNames.Effects.FirstOrDefault(e => e.Effect == p.Effect).Hint ?? "";
            var col = RgbColor.Parse(p.Color) ?? RgbColor.Black;
            _hex.Text = p.Color;
            _hue.Color = col;
            foreach (Swatch s in _swatches.Controls) s.Selected = RgbColor.Distance(s.Color, col) < 3;
            _bright.Value = p.Brightness; _brightVal.Text = $"{p.Brightness}%";
            _speed.Value = p.Speed; _speedVal.Text = $"{p.Speed}%";
            int ti = Array.FindIndex(TempSources, x => x.Id == p.TempSource);
            _tempSrc.SelectedIndex = ti >= 0 ? ti : 0;
            _colorBox.Visible = p.Effect is RgbEffect.Static or RgbEffect.Breathing;
            _speedRow.Visible = p.Effect is RgbEffect.Breathing or RgbEffect.Wave;
            _tempRow.Visible = p.Effect == RgbEffect.Temperature;
            _bright.Enabled = p.Effect is not (RgbEffect.Off or RgbEffect.Free);
            _alert.Checked = p.AlertFlash;
            _night.Checked = p.NightOff;
            if (!_from.Box.Focused) _from.Box.Text = p.NightFrom;
            if (!_to.Box.Focused) _to.Box.Text = p.NightTo;
            _mirror.Checked = p.CaseMirror;
            _autoStart.Checked = p.StartOpenRgb;
            if (!_host.Box.Focused) _host.Box.Text = p.Host;
            _port.SetSilently(p.Port);
            _effectCard.Stripe = p.Effect == RgbEffect.Free ? Theme.Yellow : EffectColors[Math.Max(0, ei)];
            _effectCard.Invalidate();
        }
        finally { _sync = false; }
        RefreshStatus();
    }

    /// <summary>Situação da conexão e lista de aparelhos (chamado quando o serviço das luzes avisa).</summary>
    public void RefreshStatus()
    {
        if (IsDisposed) return;
        var p = P;
        var st = _svc()?.Status ?? RgbStatus.Off;
        (string title, Color c) = st.State switch
        {
            "connected" => (st.Controlling ? "Luzes conectadas" : "Conectado (efeito Livre)", Theme.Lime),
            "off" => ("Integração desligada", Theme.Slate),
            "starting" => ("Abrindo o OpenRGB…", Theme.Sky),
            "searching" => ("Procurando o OpenRGB…", Theme.Sky),
            "missing" => ("OpenRGB não encontrado", Theme.Warn),
            "noServer" => ("OpenRGB sem o servidor", Theme.Warn),
            _ => ("Problema com o OpenRGB", Theme.Danger),
        };
        if (st.Connected && st.AlertNow) (title, c) = ("Aviso de temperatura: piscando em vermelho", Theme.Red);
        else if (st.Connected && st.NightNow) title += " · apagadas (noite)";
        _stateTitle.Text = title;
        _stateMsg.Text = st.Message;
        _stateCard.Stripe = c;
        _stateCard.Invalidate();
        _reconnect.Visible = p.Enabled;
        _armoury.Visible = OperatingSystem.IsWindows() && st.ArmouryRunning;
        _pickExe.Visible = p.Enabled && st.State is "missing" or "error";
        _download.Visible = p.Enabled && st.State == "missing";
        string? path = st.OpenRgbPath ?? OpenRgbLauncher.Find(p.OpenRgbPath);
        _path.Text = path != null ? "OpenRGB: " + path : "OpenRGB ainda não encontrado neste PC.";
        RefreshDevices(st);
        RefreshLive();
    }

    void RefreshLive()
    {
        var st = _svc()?.Status;
        _tempNow.Text = st?.Temp is float t ? $"agora {t:0.0} °C" : "";
        _strip.Invalidate();
    }

    void RefreshDevices(RgbStatus st)
    {
        string sig = string.Join(";", st.Devices.Select(d => $"{d.Key}/{d.Included}/{d.Leds}/{d.Mode}/{string.Join(",", d.Zones.Select(z => z.Leds))}")) + "|" + st.State;
        if (sig == _devSig) return;
        _devSig = sig;
        _devList.SuspendLayout();
        foreach (Control c in _devList.Controls.Cast<Control>().ToList()) c.Dispose();
        _devList.Controls.Clear();
        if (st.Devices.Count == 0)
        {
            _devList.Controls.Add(Para(st.Connected ? "O OpenRGB não achou nenhum aparelho. Feche a Armoury Crate e reinicie o OpenRGB."
                : "Os aparelhos aparecem aqui quando a Central conectar no OpenRGB.", 760));
        }
        foreach (var d in st.Devices)
        {
            var row = Row();
            row.Margin = new Padding(0, 4, 0, 2);
            var tg = new Toggle { Checked = d.Included, Tint = Theme.Yellow, Margin = new Padding(0, 4, 10, 0) };
            string key = d.Key;
            tg.CheckedChanged += (_, _) => Change(p => { p.Excluded.RemoveAll(k => k == key); if (!tg.Checked) p.Excluded.Add(key); });
            row.Controls.Add(tg);
            row.Controls.Add(new Label { Text = d.Name, AutoSize = true, Font = Ui.Semi(9.5f), ForeColor = Theme.Text, Margin = new Padding(0, 6, 10, 0) });
            row.Controls.Add(new Chip { Text = $"{d.Type.ToUpperInvariant()} · {d.Leds} LEDs", Margin = new Padding(0, 6, 6, 0) });
            if (d.Mode.Length > 0) row.Controls.Add(new Chip { Text = "MODO " + d.Mode.ToUpperInvariant(), Margin = new Padding(0, 6, 0, 0) });
            _devList.Controls.Add(row);
            foreach (var z in d.Zones.Where(z => z.Max > z.Min))
            {
                var zr = Row();
                zr.Margin = new Padding(50, 0, 0, 4);
                zr.Controls.Add(new Label { Text = $"{z.Name}: LEDs na fita", AutoSize = true, ForeColor = Theme.SubText, Margin = new Padding(0, 7, 8, 0) });
                var n = new HudStepper { Minimum = z.Min, Maximum = z.Max, Suffix = "", Width = 110, Height = 28, Tint = Theme.Yellow };
                n.SetSilently(z.Leds);
                var apply = new NiceButton("Aplicar", NiceButton.Kind.Secondary) { Height = 28, Margin = new Padding(8, 0, 0, 0) };
                int zone = z.Index;
                apply.Click += async (_, _) =>
                {
                    if (_svc() is not { } s) return;
                    apply.Enabled = false;
                    string? err;
                    try { err = await s.ResizeZone(key, zone, (int)n.Value).WaitAsync(TimeSpan.FromSeconds(8)); }
                    catch (Exception e) { err = e.Message; }
                    if (!apply.IsDisposed) apply.Enabled = true;
                    if (err != null) MessageBox.Show(FindForm(), err, "Central do PC", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                };
                zr.Controls.Add(n);
                zr.Controls.Add(apply);
                _devList.Controls.Add(zr);
            }
        }
        _devList.ResumeLayout();
        FitWidths();
    }

    void FitWidths()
    {
        int w = Math.Max(700, ClientSize.Width - Padding.Horizontal - 4);
        foreach (Control c in _stack.Controls) if (c is Card) c.MinimumSize = new Size(w, 0);
        _strip.Width = Math.Min(980, w - 44);
        _hue.Width = Math.Min(620, w - 140);
        Ui.WidenParagraphs(this, w - 48);
    }

    static Card NewCard(Color? stripe) => new() { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = new Padding(0, 0, 0, 14), Padding = new Padding(20, 14, 20, 14), Stripe = stripe };
    static FlowLayoutPanel Flow() => new() { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, BackColor = Theme.Surface };
    static FlowLayoutPanel Row() => new() { AutoSize = true, WrapContents = false, BackColor = Theme.Surface, Margin = new Padding(0) };
    static Label Title(string t) => new() { Text = t, AutoSize = true, Font = Ui.Hud(11.5f), ForeColor = Theme.Text, Margin = new Padding(0, 0, 0, 6) };
    static Label Caption(string t) => new() { Text = t, AutoSize = true, Font = Ui.Semi(9f), ForeColor = Theme.SubText, Margin = new Padding(0, 4, 0, 2) };
    static Label Para(string t, int w) => new() { Text = t, AutoSize = true, MaximumSize = new Size(w, 0), ForeColor = Theme.SubText, Margin = new Padding(0, 0, 0, 8) };

    static FlowLayoutPanel ToggleLine(Toggle t, string text, string? hint)
    {
        var r = Row();
        r.Margin = new Padding(0, 3, 0, 3);
        r.Controls.Add(t);
        r.Controls.Add(new Label { Text = text, AutoSize = true, ForeColor = Theme.Text, Margin = new Padding(0, 7, 8, 0) });
        if (hint != null) r.Controls.Add(new Label { Text = hint, AutoSize = true, ForeColor = Theme.SubText, Margin = new Padding(0, 7, 0, 0) });
        return r;
    }

    /// <summary>Cor pronta (bolinha com o nome embaixo no tooltip).</summary>
    sealed class Swatch : Control
    {
        public RgbColor Color { get; }
        bool _sel, _hover;
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public bool Selected { get => _sel; set { if (_sel == value) return; _sel = value; Invalidate(); } }
        static readonly ToolTip Tip = new();

        public Swatch(RgbColor c, string name)
        {
            Color = c;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Size = new Size(34, 34);
            Cursor = Cursors.Hand;
            Tip.SetToolTip(this, name);
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hover = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover = false; Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            Ui.ClearBg(g, this, Theme.Surface);
            Ui.Smooth(g);
            var c = System.Drawing.Color.FromArgb(Color.R, Color.G, Color.B);
            if (_sel || _hover)
                using (var glow = new SolidBrush(Theme.Alpha(c, _sel ? 90 : 50))) g.FillEllipse(glow, 0, 0, Width - 1, Height - 1);
            using (var b = new SolidBrush(c)) g.FillEllipse(b, 5, 5, Width - 11, Height - 11);
            using var pen = new Pen(_sel ? Theme.Text : Theme.HudBorder, _sel ? 2f : 1f);
            g.DrawEllipse(pen, 5, 5, Width - 11, Height - 11);
        }
    }

    /// <summary>Barra de matiz do vermelho ao azul (sem rosa e sem roxo). Clique ou arraste para escolher.</summary>
    sealed class HueBar : Control
    {
        public event Action<float>? HueChanged;
        float? _hue;
        bool _drag;
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public RgbColor Color
        {
            set
            {
                // Só marca se a cor for "pura" (veio desta barra); as cores prontas também caem aqui
                float? h = HueOf(value);
                if (h != _hue) { _hue = h; Invalidate(); }
            }
        }

        public HueBar()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Cursor = Cursors.Hand;
        }

        static float? HueOf(RgbColor c)
        {
            int max = Math.Max(c.R, Math.Max(c.G, c.B)), min = Math.Min(c.R, Math.Min(c.G, c.B));
            if (max == 0 || max - min < 40) return null;
            float r = c.R / 255f, g = c.G / 255f, b = c.B / 255f, d = (max - min) / 255f;
            float h = max == c.R ? 60 * (((g - b) / d) % 6) : max == c.G ? 60 * ((b - r) / d + 2) : 60 * ((r - g) / d + 4);
            if (h < 0) h += 360;
            return h > RgbLook.WaveMaxHue + 10 ? null : Math.Min(h, RgbLook.WaveMaxHue);
        }

        float HueAt(int x) => Math.Clamp((x - 8) / (float)Math.Max(1, Width - 16), 0, 1) * RgbLook.WaveMaxHue;

        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); _drag = true; Pick(e.X, false); }
        protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); if (_drag) Pick(e.X, false); }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); if (_drag) { _drag = false; Pick(e.X, true); } }

        double _lastSend;
        void Pick(int x, bool final)
        {
            _hue = HueAt(x);
            Invalidate();
            // Arrastando: no máximo ~12 mudanças por segundo (cada uma salva e manda para as luzes)
            if (final || Anim.Now - _lastSend > 0.08) { _lastSend = Anim.Now; HueChanged?.Invoke(_hue.Value); }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            Ui.ClearBg(g, this, Theme.Surface);
            Ui.Smooth(g);
            var r = new RectangleF(8, 5, Width - 16, Height - 10);
            using (var path = Ui.Round(r, r.Height / 2))
            {
                using var lg = new LinearGradientBrush(r, System.Drawing.Color.Red, System.Drawing.Color.Blue, 0f);
                int n = 12;
                var blend = new ColorBlend(n + 1);
                for (int i = 0; i <= n; i++)
                {
                    var c = RgbColor.FromHue(i / (float)n * RgbLook.WaveMaxHue);
                    blend.Colors[i] = System.Drawing.Color.FromArgb(c.R, c.G, c.B);
                    blend.Positions[i] = i / (float)n;
                }
                lg.InterpolationColors = blend;
                g.FillPath(lg, path);
                using var pen = new Pen(Theme.HudBorder);
                g.DrawPath(pen, path);
            }
            if (_hue is float h)
            {
                float x = r.X + r.Width * h / RgbLook.WaveMaxHue;
                var c = RgbColor.FromHue(h);
                using (var b = new SolidBrush(System.Drawing.Color.FromArgb(c.R, c.G, c.B))) g.FillEllipse(b, x - 9, Height / 2f - 9, 18, 18);
                using var pen = new Pen(System.Drawing.Color.White, 2.2f);
                g.DrawEllipse(pen, x - 9, Height / 2f - 9, 18, 18);
            }
        }
    }

    /// <summary>Fita de LEDs desenhada com a mesma conta das luzes de verdade (anima enquanto a aba está aberta).</summary>
    sealed class LedStrip : Control
    {
        public Func<RgbLook?>? Look;
        Func<float, bool>? _anim;
        const int N = 30;

        public LedStrip()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            Ui.ClearBg(g, this, Theme.Surface);
            Ui.Smooth(g);
            var look = Look?.Invoke();
            var frame = new RectangleF(0.5f, 6, Width - 1.5f, Height - 12);
            using (var path = Ui.Round(frame, 10))
            {
                using (var b = new SolidBrush(Theme.Surface2)) g.FillPath(b, path);
                using var pen = new Pen(Theme.HudBorder);
                g.DrawPath(pen, path);
            }
            float step = (frame.Width - 24) / N, d = Math.Min(step * 0.62f, frame.Height - 18), y = frame.Y + frame.Height / 2;
            double t = CaseLights.PcNow;
            for (int i = 0; i < N; i++)
            {
                float pos = i / (float)(N - 1);
                RgbColor c;
                if (look != null) c = look.At(pos, t);
                else { var r = ChassisScene.RgbAt(pos, (float)(t * 0.15)); c = new RgbColor(r.R, r.G, r.B); }
                var col = System.Drawing.Color.FromArgb(c.R, c.G, c.B);
                float x = frame.X + 12 + step * (i + 0.5f);
                if (!c.IsBlack)
                    using (var glow = new SolidBrush(System.Drawing.Color.FromArgb(70, col))) g.FillEllipse(glow, x - d, y - d, d * 2, d * 2);
                using (var b = new SolidBrush(c.IsBlack ? Theme.Mix(Theme.Surface2, Theme.Slate, 0.25f) : col)) g.FillEllipse(b, x - d / 2, y - d / 2, d, d);
            }
            // Pede o próximo quadro só enquanto aparece na tela e o efeito anda
            if (look is { Animated: true } || look == null)
                Anim.Run(_anim ??= _ => { if (Anim.OnScreen(this)) Invalidate(); return false; });
        }
    }
}
