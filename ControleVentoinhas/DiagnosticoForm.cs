using System.Globalization;

namespace ControleVentoinhas;

/// <summary>
/// Janela do diagnóstico com um toque: nota de 0 a 100, a lista do que melhorar (com o que fazer) e o que foi olhado.
/// O mesmo diagnóstico aparece no celular (<see cref="PcDiagnostics.Shared"/>).
/// </summary>
public sealed class DiagnosticoForm : Form
{
    readonly AppConfig _cfg;
    readonly Func<PcDiagnostics.Input> _collect;
    readonly NiceButton _go = new("Diagnosticar agora", NiceButton.Kind.Primary, Icon2.Search) { Height = 38 };
    readonly NiceButton _close = new("Fechar") { Height = 38, DialogResult = DialogResult.Cancel };
    readonly ScoreRing _ring = new() { Size = new Size(132, 132) };
    readonly Label _summary = new() { AutoSize = false, ForeColor = Theme.Text, Font = Ui.Semi(11f) };
    readonly Label _meta = new() { AutoSize = false, ForeColor = Theme.SubText, Font = Ui.F(8.5f) };
    readonly Label _state = new() { AutoSize = false, ForeColor = Theme.SubText, Font = Ui.F(9f) };
    readonly FlowLayoutPanel _list = new() { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, BackColor = Theme.Back };
    DiagReport? _shown;

    public DiagnosticoForm(AppConfig cfg, Func<PcDiagnostics.Input> collect)
    {
        _cfg = cfg; _collect = collect;
        Text = "Diagnóstico do PC";
        Font = Ui.F(9.5f);
        BackColor = Theme.Back; ForeColor = Theme.Text;
        FormBorderStyle = FormBorderStyle.Sizable; MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent; ShowInTaskbar = false;
        ClientSize = new Size(760, 780);
        MinimumSize = new Size(620, 520);
        CancelButton = _close;
        HandleCreated += (_, _) => AppInfo.StyleTitleBar(this);

        var head = new Card { Dock = DockStyle.Top, Height = 186, Padding = new Padding(20, 16, 20, 14), Stripe = Theme.Teal };
        var title = new HudTitle("Diagnóstico com um toque", "Temperaturas, ventoinhas, discos, RAM, drivers e sistema") { Dock = DockStyle.Top, Dot = Theme.Teal, Badge = "IA", BadgeColor = Theme.Sky };
        var body = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Surface };
        body.Controls.AddRange(new Control[] { _ring, _summary, _meta, _go, _state });
        head.Controls.Add(body);
        head.Controls.Add(title);
        body.Resize += (_, _) =>
        {
            int w = body.ClientSize.Width;
            _ring.Location = new Point(0, 4);
            int x = _ring.Right + 18;
            _summary.Bounds = new Rectangle(x, 8, w - x, 54);
            _meta.Bounds = new Rectangle(x, 62, w - x, 20);
            _go.Location = new Point(x, 90);
            _go.Width = 200;
            _state.Bounds = new Rectangle(_go.Right + 12, 98, Math.Max(40, w - _go.Right - 12), 34);
        };
        foreach (Control c in body.Controls) c.BackColor = Theme.Surface;

        var foot = new Panel { Dock = DockStyle.Bottom, Height = 58, BackColor = Theme.Back, Padding = new Padding(16, 10, 16, 10) };
        _close.Dock = DockStyle.Right; _close.Width = 110;
        foot.Controls.Add(_close);

        var mid = new Panel { Dock = DockStyle.Fill, Padding = new Padding(16, 12, 16, 0), BackColor = Theme.Back };
        _list.Dock = DockStyle.Fill;
        mid.Controls.Add(_list);
        _list.Resize += (_, _) => FitRows();

        var outer = new Panel { Dock = DockStyle.Top, Height = 186 + 16, Padding = new Padding(16, 16, 16, 0), BackColor = Theme.Back };
        outer.Controls.Add(head);
        Controls.Add(mid);
        Controls.Add(foot);
        Controls.Add(outer);

        _go.Click += (_, _) => Start();
        PcDiagnostics.Shared.Changed += OnChanged;
        Disposed += (_, _) => PcDiagnostics.Shared.Changed -= OnChanged;
        Shown += (_, _) =>
        {
            Refresh(PcDiagnostics.Shared.State(_cfg));
            // Sem diagnóstico ainda, ou o último tem mais de 1 hora: já começa (é "um toque")
            var st = PcDiagnostics.Shared.State(_cfg);
            if (!st.Busy && (st.Report == null || (DateTime.Now - st.Report.At).TotalHours > 1)) Start();
        };
    }

    void OnChanged()
    {
        if (IsDisposed || !IsHandleCreated) return;
        try { BeginInvoke(() => { if (!Disposing && !IsDisposed) Refresh(PcDiagnostics.Shared.State(_cfg)); }); } catch (InvalidOperationException) { }
    }

    void Start()
    {
        try
        {
            if (!PcDiagnostics.Shared.Start(_collect())) return;
        }
        catch (Exception ex) { _state.ForeColor = Theme.Danger; _state.Text = "Não deu para ler o PC: " + ex.Message; }
    }

    void Refresh(DiagState st)
    {
        _go.Enabled = !st.Busy;
        _go.Text = st.Busy ? "Diagnosticando…" : st.Report == null ? "Diagnosticar agora" : "Diagnosticar de novo";
        _go.Invalidate();
        _state.ForeColor = st.Error != null ? Theme.Danger : Theme.SubText;
        _state.Text = st.Busy ? st.Step ?? "Lendo o PC…" : st.Error ?? (st.AiConfigured ? $"IA: {st.AiName}" : "Sem IA: só as regras do programa (configure em Configurações › Assistente de IA).");
        _ring.Busy = st.Busy;
        var r = st.Report;
        if (r == null)
        {
            _ring.Score = null;
            _summary.Text = st.Busy ? "Olhando tudo…" : "Toque em Diagnosticar para ver o que melhorar no PC.";
            _meta.Text = "";
            return;
        }
        _ring.Score = r.Score;
        _ring.Previous = st.PreviousScore;
        _summary.Text = r.Summary;
        string when = r.At.Date == DateTime.Today ? $"hoje às {r.At:HH:mm}" : r.At.ToString("dd/MM 'às' HH:mm", CultureInfo.GetCultureInfo("pt-BR"));
        _meta.Text = $"{when} · {(r.ByAi ? "revisado por " + r.AiName : "regras do programa")} · {r.Seconds:0.#} s" +
                     (st.PreviousScore is int p ? $" · antes: {p}" : "");
        if (!ReferenceEquals(r, _shown)) { _shown = r; Fill(r); }
    }

    void Fill(DiagReport r)
    {
        _list.SuspendLayout();
        while (_list.Controls.Count > 0) _list.Controls[0].Dispose();
        _list.Controls.Clear();
        if (r.AiNote != null)
            _list.Controls.Add(new DiagRow(new DiagItem { Level = DiagLevels.Dica, Area = "Sistema", Title = "Sem a revisão da IA", Detail = r.AiNote }) { Muted = true });
        foreach (var it in r.Items) _list.Controls.Add(new DiagRow(it));
        if (r.Facts.Count > 0)
        {
            var facts = new Label
            {
                AutoSize = false, ForeColor = Theme.SubText, BackColor = Theme.Back, Font = Ui.F(8.5f), Margin = new Padding(0, 10, 0, 10),
                Text = "O que foi olhado\n" + string.Join("\n", r.Facts.Select(f => $"• {f.Area} · {f.Label}: {f.Value}")),
            };
            _list.Controls.Add(facts);
        }
        _list.ResumeLayout();
        FitRows();
    }

    void FitRows()
    {
        int w = _list.ClientSize.Width - 4;
        foreach (Control c in _list.Controls)
        {
            c.Width = w;
            if (c is DiagRow row) row.Height = row.MeasureHeight(w);
            else if (c is Label l) l.Height = TextRenderer.MeasureText(l.Text, l.Font, new Size(w, 0), TextFormatFlags.WordBreak).Height + 6;
        }
    }
}

/// <summary>Um item do diagnóstico: faixa da cor da gravidade, selo, título, detalhe e o que fazer.</summary>
sealed class DiagRow : Control
{
    readonly DiagItem _it;
    public bool Muted { get; init; }
    const TextFormatFlags Wrap = TextFormatFlags.WordBreak | TextFormatFlags.NoPadding | TextFormatFlags.Left;

    public DiagRow(DiagItem it)
    {
        _it = it;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Margin = new Padding(0, 0, 0, 8);
        Height = 80;
    }

    public static Color ColorOf(string level) => level switch
    {
        DiagLevels.Critico => Theme.Danger, DiagLevels.Atencao => Theme.Warn, DiagLevels.Dica => Theme.Sky, _ => Theme.Good,
    };

    static readonly Font TitleF = Ui.Semi(10.5f), BodyF = Ui.F(9f), ActF = Ui.Semi(9f), ChipF = Ui.Mono(7.5f);

    public int MeasureHeight(int w)
    {
        int tw = Math.Max(60, w - 34);
        int h = 12 + 20 + 4;
        h += TextRenderer.MeasureText(_it.Title, TitleF, new Size(tw, 0), Wrap).Height + 4;
        if (!string.IsNullOrEmpty(_it.Detail)) h += TextRenderer.MeasureText(_it.Detail, BodyF, new Size(tw, 0), Wrap).Height + 4;
        if (!string.IsNullOrEmpty(_it.Action)) h += TextRenderer.MeasureText("→ " + _it.Action, ActF, new Size(tw, 0), Wrap).Height + 4;
        return h + 10;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Theme.Back);
        Ui.Smooth(g);
        var c = Muted ? Theme.SubText : ColorOf(_it.Level);
        var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        using (var p = Ui.Round(r, 10))
        {
            using (var b = new SolidBrush(Theme.Mix(Theme.Surface, c, .07f))) g.FillPath(b, p);
            using (var pen = new Pen(Theme.Alpha(c, 110))) g.DrawPath(pen, p);
        }
        using (var sb = new SolidBrush(c)) g.FillRectangle(sb, 1, 10, 4, Height - 20);
        int x = 20, y = 12, tw = Width - 34;
        string chip = Muted ? "AVISO" : DiagLevels.Label(_it.Level).ToUpperInvariant();
        var cs = TextRenderer.MeasureText(chip, ChipF);
        var cr = new Rectangle(x, y, cs.Width + 12, 20);
        using (var cp = Ui.Round(cr, 5))
        {
            using (var cb = new SolidBrush(Theme.Alpha(c, 40))) g.FillPath(cb, cp);
        }
        TextRenderer.DrawText(g, chip, ChipF, cr, c, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        TextRenderer.DrawText(g, _it.Area, Ui.F(8.5f), new Rectangle(cr.Right + 10, y + 2, tw - cr.Width - 10, 18), Theme.SubText, TextFormatFlags.Left | TextFormatFlags.NoPadding);
        y += 24;
        int th = TextRenderer.MeasureText(_it.Title, TitleF, new Size(tw, 0), Wrap).Height;
        TextRenderer.DrawText(g, _it.Title, TitleF, new Rectangle(x, y, tw, th), Theme.Text, Wrap);
        y += th + 4;
        if (!string.IsNullOrEmpty(_it.Detail))
        {
            int dh = TextRenderer.MeasureText(_it.Detail, BodyF, new Size(tw, 0), Wrap).Height;
            TextRenderer.DrawText(g, _it.Detail, BodyF, new Rectangle(x, y, tw, dh), Theme.SubText, Wrap);
            y += dh + 4;
        }
        if (!string.IsNullOrEmpty(_it.Action))
        {
            string a = "→ " + _it.Action;
            int ah = TextRenderer.MeasureText(a, ActF, new Size(tw, 0), Wrap).Height;
            TextRenderer.DrawText(g, a, ActF, new Rectangle(x, y, tw, ah), Muted ? Theme.SubText : Theme.Mix(c, Theme.Text, .25f), Wrap);
        }
    }
}

/// <summary>Anel da nota (0 a 100) com a cor da faixa; gira enquanto o diagnóstico roda.</summary>
sealed class ScoreRing : Control
{
    int? _score;
    public int? Score { get => _score; set { _score = value; Invalidate(); } }
    public int? Previous { get; set; }
    bool _busy;
    readonly System.Windows.Forms.Timer _spin = new() { Interval = 16 };
    float _angle;

    public bool Busy
    {
        get => _busy;
        set { _busy = value; _spin.Enabled = value; Invalidate(); }
    }

    public ScoreRing()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        _spin.Tick += (_, _) => { _angle = (_angle + 6) % 360; Invalidate(); };
    }

    public static Color ColorFor(int s) => s >= 80 ? Theme.Good : s >= 55 ? Theme.Warn : Theme.Danger;

    protected override void Dispose(bool disposing) { if (disposing) _spin.Dispose(); base.Dispose(disposing); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Ui.ClearBg(g, this, Theme.Surface);
        Ui.Smooth(g);
        float d = Math.Min(Width, Height) - 14;
        var r = new RectangleF((Width - d) / 2, (Height - d) / 2, d, d);
        using (var bg = new Pen(Theme.Grid, 10)) g.DrawEllipse(bg, r);
        var c = _score is int s ? ColorFor(s) : Theme.Teal;
        if (_busy)
        {
            using var p = new Pen(Theme.Teal, 10) { StartCap = System.Drawing.Drawing2D.LineCap.Round, EndCap = System.Drawing.Drawing2D.LineCap.Round };
            g.DrawArc(p, r, _angle - 90, 80);
        }
        else if (_score is int sc)
        {
            using var p = new Pen(c, 10) { StartCap = System.Drawing.Drawing2D.LineCap.Round, EndCap = System.Drawing.Drawing2D.LineCap.Round };
            g.DrawArc(p, r, -90, Math.Max(2, 360f * sc / 100));
        }
        string big = _busy ? "…" : _score?.ToString() ?? "--";
        using var bf = Ui.Mono(26f);
        using var sf = Ui.F(8f);
        var bs = TextRenderer.MeasureText(big, bf);
        TextRenderer.DrawText(g, big, bf, new Point((int)(Width - bs.Width) / 2, (int)(Height / 2 - bs.Height / 2 - 6)), _busy ? Theme.Teal : c, TextFormatFlags.NoPadding);
        string sub = _busy ? "olhando" : "de 100";
        var ss = TextRenderer.MeasureText(sub, sf);
        TextRenderer.DrawText(g, sub, sf, new Point((Width - ss.Width) / 2, Height / 2 + 16), Theme.SubText, TextFormatFlags.NoPadding);
    }
}
