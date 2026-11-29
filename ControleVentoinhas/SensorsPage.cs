using LibreHardwareMonitor.Hardware;

namespace ControleVentoinhas;

/// <summary>
/// Aba Sensores: todos os sensores de temperatura, com valor ao vivo, nome editável,
/// escolha do gráfico e aviso de temperatura (ex.: VRM, chipset). Visual CyberHUD:
/// cada sensor é uma linha com régua colorida, chaves liga/desliga e campos escuros.
/// </summary>
public class SensorsPage : Panel
{
    readonly AppConfig _cfg;
    readonly HardwareService _hw;
    readonly Action _changed;
    readonly List<SensorRow> _rows = new();
    readonly List<SensorCard> _cards = new();
    readonly System.Windows.Forms.Timer _debounce = new() { Interval = 600 };
    readonly FlowLayoutPanel _stack;
    readonly Card _intro;
    readonly HudTitle _introTitle = new("Sensores de temperatura", "Nomes, gráfico e avisos de cada sensor do PC") { Dot = Theme.Orange };
    readonly FlowLayoutPanel _pills = new() { WrapContents = false, BackColor = Theme.Surface, Margin = new Padding(0) };
    readonly Pill _pCount = new() { Color = Theme.Accent }, _pChart = new() { Color = SensorRow.BrasilAmarelo }, _pAlert = new() { Color = SensorRow.BrasilVerde }, _pHot = new() { Color = Theme.Good };
    readonly Label _introText = new() { AutoSize = false, ForeColor = Theme.SubText, BackColor = Theme.Surface };
    readonly ToolTip _tip = new();

    public SensorsPage(AppConfig cfg, HardwareService hw, Action changed)
    {
        _cfg = cfg; _hw = hw; _changed = changed;
        BackColor = Theme.Back;
        AutoScroll = true;
        Padding = new Padding(16, 14, 16, 18);
        Ui.HudBackground(this);
        _debounce.Tick += (_, _) => { _debounce.Stop(); _changed(); };

        _stack = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, BackColor = Theme.Back };
        Controls.Add(_stack);

        // ---- Cabeçalho ----
        _intro = new Card { Padding = new Padding(18, 12, 18, 12), Margin = new Padding(0, 0, 0, 14), Stripe = Theme.Orange };
        _introText.Text = "Dê nomes aos sensores, escolha quais aparecem no gráfico e crie avisos (por exemplo, VRM acima de 90 °C). " +
                          "Os sensores \"Auxiliar\" (AUXTIN) dependem de como a placa foi montada: se um deles fica parado num valor que não muda, " +
                          "não tem nada ligado nele e pode ser escondido no olho. Os limites fixos dos SSDs aparecem no título do disco, não como leitura.";
        foreach (var p in new[] { _pCount, _pChart, _pAlert, _pHot }) { p.Margin = new Padding(0, 0, 8, 0); _pills.Controls.Add(p); }
        _intro.Controls.AddRange(new Control[] { _introTitle, _pills, _introText });
        _stack.Controls.Add(_intro);

        // ---- Um cartão por componente ----
        var groups = _hw.Temps.Where(t => t.Sensor != null).GroupBy(t => (Name: GroupName(t.Sensor!.Hardware), Color: GroupColor(t.Sensor!.Hardware)));
        foreach (var grp in groups)
        {
            var hwNames = grp.Select(t => t.Sensor!.Hardware.Name).Distinct().ToList();
            var card = new SensorCard(grp.Key.Name, string.Join(" · ", hwNames), grp.Key.Color) { Margin = new Padding(0, 0, 0, 14) };
            var first = grp.First().Sensor!.Hardware;
            if (first.HardwareType == HardwareType.Storage) card.DiskId = first.Identifier.ToString();
            foreach (var src in grp)
            {
                // Limites fixos do SSD (aviso/crítico) não são leituras: vão para o título do cartão.
                if (src.IsLimit) { card.Limits.Add(src); continue; }
                var row = AddRow(src, grp.Key.Color);
                card.AddRow(row);
            }
            if (card.RowCount == 0 && card.Limits.Count == 0) { card.Dispose(); continue; }
            _cards.Add(card);
            _stack.Controls.Add(card);
        }

        Resize += (_, _) => FitWidths();
        UpdateSummary(null);
    }

    static Color GroupColor(IHardware h) => h.HardwareType switch
    {
        HardwareType.Cpu => Theme.Cpu,
        HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel => Theme.Gpu,
        HardwareType.Storage => Theme.Drive,
        _ => Theme.Board
    };

    internal static string GroupName(IHardware h) => h.HardwareType switch
    {
        HardwareType.Cpu => "Processador",
        HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel => "Placa de vídeo",
        _ when SensorNames.IsBoard(h) => "Placa-mãe",
        HardwareType.Storage => SensorNames.DriveName(h),
        _ => h.Name
    };

    void FitWidths()
    {
        Ui.CenterPadding(this);
        int w = Math.Max(700, ClientSize.Width - Padding.Horizontal - 4);
        SuspendLayout();
        // Cabeçalho: título, etiquetas e o texto (altura conforme a largura)
        int inner = w - _intro.Padding.Horizontal;
        int y = _intro.Padding.Top;
        _introTitle.SetBounds(_intro.Padding.Left, y, inner, _introTitle.Height); y += _introTitle.Height + 2;
        _pills.SetBounds(_intro.Padding.Left, y, inner, 26); y += 32;
        int th = TextRenderer.MeasureText(_introText.Text, _introText.Font, new Size(inner, 0), TextFormatFlags.WordBreak).Height + 4;
        _introText.SetBounds(_intro.Padding.Left, y, inner, th); y += th;
        _intro.Size = new Size(w, y + _intro.Padding.Bottom);
        foreach (var c in _cards) c.Fit(w);
        ResumeLayout(true);
    }

    SensorPrefs Prefs(string id)
    {
        if (!_cfg.Sensors.TryGetValue(id, out var p)) _cfg.Sensors[id] = p = new SensorPrefs();
        return p;
    }

    void Changed(bool now)
    {
        // Tira entradas vazias para o config.json não crescer à toa.
        foreach (var k in _cfg.Sensors.Where(kv => kv.Value.Name == null && kv.Value.InChart == null && kv.Value.AlertTemp == null && !kv.Value.AlertFullSpeed && !kv.Value.Hidden).Select(kv => kv.Key).ToList())
            _cfg.Sensors.Remove(k);
        if (now) { _debounce.Stop(); _changed(); }
        else { _debounce.Stop(); _debounce.Start(); }
        UpdateSummary(null);
    }

    bool _syncing;

    /// <summary>A configuração mudou por fora (celular): mostra os valores novos sem gravar de novo.</summary>
    public void ReloadFromConfig()
    {
        _syncing = true;
        try
        {
            foreach (var row in _rows)
            {
                _cfg.Sensors.TryGetValue(row.Src.Id, out var p);
                string name = p?.Name ?? "";
                if (row.NameBox.Box.Text != name) row.NameBox.Box.Text = name;
                row.Chart.Checked = p?.InChart ?? _hw.DefaultChartTemps.Contains(row.Src);
                if (p?.AlertTemp is float at) row.AlertTemp.Value = (decimal)Math.Clamp(MathF.Round(at), 40, 120);
                row.AlertOn.Checked = p?.AlertTemp != null;
                row.AlertTemp.Enabled = row.Full.Enabled = row.AlertOn.Checked;
                row.Full.Checked = p?.AlertFullSpeed ?? false;
                row.Eye.Checked = !(p?.Hidden ?? false);
                row.SetHidden(!row.Eye.Checked);
            }
        }
        finally { _syncing = false; }
        UpdateSummary(null);
    }

    SensorRow AddRow(TempSource src, Color accent)
    {
        _cfg.Sensors.TryGetValue(src.Id, out var p);
        string label = src.DefaultLabel.Replace("Placa-mãe: ", "").Replace("CPU: ", "").Replace("GPU: ", "").Replace(SensorNames.DriveName(src.Sensor!.Hardware) + ": ", "");
        var row = new SensorRow(src, label, accent);
        bool inChartDefault = _hw.DefaultChartTemps.Contains(src);
        row.NameBox.Box.Text = p?.Name ?? "";
        row.NameBox.Box.PlaceholderText = "(automático)";
        row.Chart.Checked = p?.InChart ?? inChartDefault;
        row.AlertOn.Checked = p?.AlertTemp != null;
        row.AlertTemp.Value = (decimal)Math.Clamp(MathF.Round(p?.AlertTemp ?? DefaultAlert(src)), 40, 120);
        row.AlertTemp.Enabled = row.Full.Enabled = row.AlertOn.Checked;
        row.Full.Checked = p?.AlertFullSpeed ?? false;
        row.Eye.Checked = !(p?.Hidden ?? false);
        row.SetHidden(!row.Eye.Checked);

        row.NameBox.Box.TextChanged += (_, _) => { if (_syncing) return; Prefs(src.Id).Name = string.IsNullOrWhiteSpace(row.NameBox.Box.Text) ? null : row.NameBox.Box.Text.Trim(); Changed(false); };
        row.Chart.CheckedChanged += (_, _) => { if (_syncing) return; Prefs(src.Id).InChart = row.Chart.Checked == inChartDefault ? null : row.Chart.Checked; Changed(true); };
        row.AlertOn.CheckedChanged += (_, _) =>
        {
            if (_syncing) return;
            Prefs(src.Id).AlertTemp = row.AlertOn.Checked ? (float)row.AlertTemp.Value : null;
            row.AlertTemp.Enabled = row.Full.Enabled = row.AlertOn.Checked;
            Changed(true);
        };
        row.AlertTemp.ValueChanged += (_, _) => { if (!_syncing && row.AlertOn.Checked) { Prefs(src.Id).AlertTemp = (float)row.AlertTemp.Value; Changed(false); } };
        row.Full.CheckedChanged += (_, _) => { if (_syncing) return; Prefs(src.Id).AlertFullSpeed = row.Full.Checked; Changed(true); };
        row.Eye.CheckedChanged += (_, _) =>
        {
            if (_syncing) return;
            bool hidden = !row.Eye.Checked;
            Prefs(src.Id).Hidden = hidden;
            if (hidden && row.Chart.Checked) row.Chart.Checked = false;
            row.SetHidden(hidden);
            Changed(true);
        };

        _tip.SetToolTip(row, src.Id);
        _tip.SetToolTip(row.Chart, "Mostrar este sensor no gráfico de temperaturas");
        _tip.SetToolTip(row.AlertOn, "Avisar perto do relógio quando este sensor passar do limite");
        _tip.SetToolTip(row.Full, "Além de avisar, coloca todas as ventoinhas em 100% enquanto este sensor estiver acima do limite");
        _tip.SetToolTip(row.Eye, "Olho aberto: o sensor aparece. Fechado: sai das listas, do gráfico e das análises (use para entradas sem nada ligado)");
        _rows.Add(row);
        return row;
    }

    static float DefaultAlert(TempSource s) =>
        s.Sensor?.Hardware.HardwareType == HardwareType.Storage ? 70 :
        s.DefaultLabel.Contains("VRM") ? 95 : s.DefaultLabel.Contains("Chipset") ? 85 : 80;

    void UpdateSummary(HardwareSnapshot? snap)
    {
        int total = _rows.Count;
        int chart = _rows.Count(r => r.Chart.Checked && r.Eye.Checked);
        int alerts = _rows.Count(r => r.AlertOn.Checked);
        int hot = snap?.AlertsActive.Count ?? 0;
        void Set(Pill p, string t) { if (p.Text != t) p.Text = t; }
        Set(_pCount, $"{total} sensores");
        Set(_pChart, $"{chart} no gráfico");
        Set(_pAlert, alerts == 1 ? "1 aviso ligado" : $"{alerts} avisos ligados");
        Set(_pHot, hot == 0 ? "nada acima do limite" : hot == 1 ? "1 acima do limite agora" : $"{hot} acima do limite agora");
        _pHot.Color = hot == 0 ? Theme.Good : Theme.Danger;
    }

    public void RefreshValues(HardwareSnapshot snap)
    {
        foreach (var row in _rows)
        {
            var v = snap.Temps.GetValueOrDefault(row.Src.Id);
            bool alert = snap.AlertsActive.Contains(row.Src.Id);
            bool hidden = _cfg.SensorHidden(row.Src.Id);
            row.Meter.Set(v, row.AlertOn.Checked ? (float)row.AlertTemp.Value : null, alert, hidden);
            row.SetAlert(alert);
        }
        var disks = _hw.Disks;
        foreach (var c in _cards)
        {
            if (c.DiskId != null) c.SetHealth(disks.FirstOrDefault(d => d.Id == c.DiskId));
            if (c.Limits.Count == 0) continue;
            var parts = c.Limits.Select(l => (Name: l.Sensor!.Name, V: snap.Temps.GetValueOrDefault(l.Id)))
                .Where(x => x.V is float f && !float.IsNaN(f) && f > 0)
                .Select(x => (x.Name.StartsWith("Critical", StringComparison.OrdinalIgnoreCase) ? "CRÍTICO " : "AVISO ") + $"{x.V:0}°");
            c.SetBadge(string.Join(" · ", parts));
        }
        UpdateSummary(snap);
    }

    protected override void Dispose(bool disposing) { if (disposing) { _debounce.Dispose(); _tip.Dispose(); } base.Dispose(disposing); }
}

/// <summary>Cartão de um componente: título, cabeçalho das colunas e as linhas de sensores.</summary>
sealed class SensorCard : Card
{
    readonly HudTitle _title;
    readonly ColumnHeader _header = new();
    readonly List<SensorRow> _rows = new();
    public readonly List<TempSource> Limits = new();
    public int RowCount => _rows.Count;
    /// <summary>Identificador do SSD/HD deste cartão (mostra a saúde lida do SMART).</summary>
    public string? DiskId { get; set; }
    readonly DiskHealthStrip _health = new() { Visible = false };
    DiskHealth? _lastHealth;

    public SensorCard(string title, string sub, Color color)
    {
        Padding = new Padding(18, 12, 18, 10);
        Stripe = color;
        _title = new HudTitle(title, sub) { Dot = color };
        Controls.Add(_title);
        Controls.Add(_health);
        Controls.Add(_header);
    }

    /// <summary>Saúde do disco (vida útil, total gravado). Muda o tamanho do cartão na primeira vez que aparece.</summary>
    public void SetHealth(DiskHealth? d)
    {
        if (ReferenceEquals(d, _lastHealth)) return;
        _lastHealth = d;
        bool show = d != null;
        _health.Set(d);
        if (_health.Visible != show) { _health.Visible = show; Fit(Width); }
    }

    public void AddRow(SensorRow r) { _rows.Add(r); Controls.Add(r); }

    public void SetBadge(string text)
    {
        if (text.Length > 0) text = "LIMITES DO DISCO · " + text;
        _title.BadgeColor = Theme.Warn;
        _title.Set(_title.Sub, text);
    }

    public void Fit(int width)
    {
        int inner = width - Padding.Horizontal, x = Padding.Left, y = Padding.Top;
        _title.SetBounds(x, y, inner, _title.Height); y += _title.Height + 2;
        if (_health.Visible) { _health.SetBounds(x, y, inner, DiskHealthStrip.H); y += DiskHealthStrip.H + 6; }
        _header.Visible = _rows.Count > 0;
        if (_rows.Count > 0) { _header.SetBounds(x, y, inner, 22); y += 22; }
        foreach (var r in _rows) { r.SetBounds(x, y, inner, SensorRow.H); y += SensorRow.H; }
        Size = new Size(width, y + Padding.Bottom);
    }
}

/// <summary>Títulos das colunas, alinhados com <see cref="SensorRow.Cols"/>.</summary>
sealed class ColumnHeader : Control
{
    static readonly string[] Names = { "SENSOR", "AGORA", "NOME QUE VOCÊ QUER VER", "NO GRÁFICO", "AVISAR ACIMA DE", "TUDO EM 100%", "MOSTRAR" };

    public ColumnHeader()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Ui.ClearBg(g, this, Theme.Surface);
        var cols = SensorRow.Cols(Width);
        using var f = Ui.Mono(7f, false);
        for (int i = 0; i < Names.Length; i++)
            TextRenderer.DrawText(g, Names[i], f, new Rectangle(cols[i].X + (i == 0 ? 12 : 0), 2, cols[i].W + 10, 16), Theme.SubText, TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
        using var pen = new Pen(Theme.HudBorder);
        g.DrawLine(pen, 0, Height - 1, Width, Height - 1);
    }
}

/// <summary>Uma linha da aba Sensores: nome, temperatura ao vivo, nome personalizado, gráfico, aviso, 100% e mostrar.</summary>
sealed class SensorRow : Panel
{
    public const int H = 46;
    public readonly TempSource Src;
    readonly string _label;
    readonly Color _accent;
    bool _hidden, _alert;

    public readonly TempMeter Meter = new();
    public readonly HudTextBox NameBox = new();
    // Amarelo e verde da bandeira do Brasil (pedido do usuário)
    public static readonly Color BrasilAmarelo = Color.FromArgb(0xFE, 0xDD, 0x00), BrasilVerde = Color.FromArgb(0x00, 0x97, 0x39);
    public readonly Toggle Chart = new() { Tint = BrasilAmarelo };
    public readonly Toggle AlertOn = new() { Tint = BrasilVerde };
    public readonly HudStepper AlertTemp = new() { Minimum = 40, Maximum = 120, Tint = Theme.Warn };
    public readonly Toggle Full = new() { Tint = Theme.Danger };
    public readonly IconToggle Eye = new(Icon2.Eye, Icon2.EyeOff) { Tint = Theme.Accent };

    public SensorRow(TempSource src, string label, Color accent)
    {
        Src = src; _label = label; _accent = accent;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = Theme.Surface;
        Height = H;
        NameBox.Tint = accent;
        Controls.AddRange(new Control[] { Meter, NameBox, Chart, AlertOn, AlertTemp, Full, Eye });
    }

    /// <summary>Posição (x) e largura de cada coluna para a largura da linha. As colunas do nome se ajustam.</summary>
    public static (int X, int W)[] Cols(int width)
    {
        const int gap = 12, temp = 172, chart = 72, alert = 160, full = 86, show = 60;
        int flex = width - (temp + chart + alert + full + show) - gap * 6;
        int name = Math.Clamp((int)(flex * .45f), 130, 300);
        int box = Math.Clamp(flex - name, 130, 320);
        var w = new[] { name, temp, box, chart, alert, full, show };
        var res = new (int, int)[w.Length];
        int x = 0;
        for (int i = 0; i < w.Length; i++) { res[i] = (x, w[i]); x += w[i] + gap; }
        return res;
    }

    public void SetHidden(bool hidden) { if (_hidden == hidden) return; _hidden = hidden; Invalidate(); }

    public void SetAlert(bool alert)
    {
        if (_alert == alert) return;
        _alert = alert;
        BackColor = alert ? Theme.Mix(Theme.Surface, Theme.Danger, Theme.Dark ? .12f : .08f) : Theme.Surface;
        Invalidate(true);
    }

    protected override void OnLayout(LayoutEventArgs levent)
    {
        base.OnLayout(levent);
        var c = Cols(Width);
        Meter.SetBounds(c[1].X, (H - 24) / 2, c[1].W, 24);
        NameBox.SetBounds(c[2].X, (H - 28) / 2, c[2].W, 28);
        Chart.SetBounds(c[3].X + 8, (H - 22) / 2, 40, 22);
        AlertOn.SetBounds(c[4].X, (H - 22) / 2, 40, 22);
        AlertTemp.SetBounds(c[4].X + 48, (H - 28) / 2, Math.Min(104, c[4].W - 48), 28);
        Full.SetBounds(c[5].X + 12, (H - 22) / 2, 40, 22);
        Eye.SetBounds(c[6].X + 6, (H - 28) / 2, 34, 28);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);
        Ui.Smooth(g);
        var c = Cols(Width);
        var ac = _alert ? Theme.Danger : _hidden ? Theme.Mix(_accent, Theme.Surface, .6f) : _accent;
        using (var ab = new SolidBrush(ac))
        using (var ap = Ui.Round(new RectangleF(2, (H - 18) / 2f, 3, 18), 1.5f))
            g.FillPath(ab, ap);
        using (var f = Ui.Semi(9.5f))
            TextRenderer.DrawText(g, _label, f, new Rectangle(c[0].X + 12, 0, c[0].W - 6, H), _hidden ? Theme.SubText : Theme.Text,
                TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
        using var pen = new Pen(Theme.Alpha(Theme.HudBorder, 140));
        g.DrawLine(pen, 0, H - 1, Width, H - 1);
    }
}

/// <summary>Faixa com a saúde do SSD: selo (boa/atenção/crítica), barra da vida útil, total gravado e reserva.</summary>
sealed class DiskHealthStrip : Control
{
    public const int H = 34;
    DiskHealth? _d;

    public DiskHealthStrip()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Height = H;
    }

    public void Set(DiskHealth? d) { _d = d; Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Ui.ClearBg(g, this, Theme.Surface);
        Ui.Smooth(g);
        if (_d is not { } d || Width < 200) return;
        var c = d.Level == 2 ? Theme.Danger : d.Level == 1 ? Theme.Warn : Theme.Good;
        var box = new RectangleF(.5f, .5f, Width - 1.5f, Height - 1.5f);
        using (var p = Ui.Round(box, 8))
        {
            using (var b = new SolidBrush(Theme.Mix(Theme.Surface2, c, .08f))) g.FillPath(b, p);
            using (var pen = new Pen(Theme.Alpha(c, 110))) g.DrawPath(pen, p);
        }
        using var bf = Ui.Hud(8.5f);
        using var lf = Ui.Mono(7.5f);
        using var vf = Ui.Mono(9f);
        int x = 10, cy = Height / 2;

        // Selo
        string pill = "SAÚDE " + d.HealthText.ToUpperInvariant();
        var ps = TextRenderer.MeasureText(pill, bf);
        var pr = new RectangleF(x, cy - 10, ps.Width + 16, 20);
        using (var pp = Ui.Round(pr, 10))
        {
            using (var pb = new SolidBrush(Theme.Alpha(c, 40))) g.FillPath(pb, pp);
            using (var pen = new Pen(c)) g.DrawPath(pen, pp);
        }
        TextRenderer.DrawText(g, pill, bf, Rectangle.Round(pr), c, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        x = (int)pr.Right + 16;

        void Item(string label, string value, Color vc)
        {
            var ls = TextRenderer.MeasureText(label, lf);
            TextRenderer.DrawText(g, label, lf, new Point(x, cy - ls.Height / 2), Theme.SubText, TextFormatFlags.NoPadding);
            x += ls.Width + 6;
            var vs = TextRenderer.MeasureText(value, vf);
            TextRenderer.DrawText(g, value, vf, new Point(x, cy - vs.Height / 2), vc, TextFormatFlags.NoPadding);
            x += vs.Width + 18;
        }

        if (d.LifePercent is float life)
        {
            var lc = life < 10 ? Theme.Danger : life < 25 ? Theme.Warn : Theme.Good;
            var ls = TextRenderer.MeasureText("VIDA ÚTIL", lf);
            TextRenderer.DrawText(g, "VIDA ÚTIL", lf, new Point(x, cy - ls.Height / 2), Theme.SubText, TextFormatFlags.NoPadding);
            x += ls.Width + 8;
            var track = new RectangleF(x, cy - 3, 110, 6);
            using (var tp = Ui.Round(track, 3)) using (var tb = new SolidBrush(Theme.Grid)) g.FillPath(tb, tp);
            var fill = new RectangleF(x, cy - 3, Math.Max(6, 110 * life / 100f), 6);
            using (var fp = Ui.Round(fill, 3)) using (var fb = new SolidBrush(lc)) g.FillPath(fb, fp);
            x += 118;
            var vs = TextRenderer.MeasureText($"{life:0}%", vf);
            TextRenderer.DrawText(g, $"{life:0}%", vf, new Point(x, cy - vs.Height / 2), lc, TextFormatFlags.NoPadding);
            x += vs.Width + 18;
        }
        else Item("VIDA ÚTIL", "não informada", Theme.SubText);
        if (d.WrittenTb is float tb2) Item("GRAVADO", tb2 >= 10 ? $"{tb2:0.0} TB" : $"{tb2:0.00} TB", Theme.Text);
        if (d.Spare is float sp) Item("RESERVA", $"{sp:0}%", sp < (d.SpareThreshold ?? 10) ? Theme.Danger : Theme.Text);
        if (d.Level > 0 && x < Width - 60)
            TextRenderer.DrawText(g, "· " + d.Reason, lf, new Rectangle(x, 0, Width - x - 10, Height), c,
                TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
    }
}
