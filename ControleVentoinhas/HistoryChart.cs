#if WINDOWS
using System.ComponentModel;
using System.Drawing.Drawing2D;
#endif

namespace ControleVentoinhas;

/// <summary>Guarda os últimos valores de cada série (temperaturas, RPM).</summary>
public class History
{
    /// <summary>Quantas leituras guarda (60 min mesmo lendo a cada 0,25 s).</summary>
    public const int Capacity = 14400;
    /// <summary>Momento (Anim.Now) da última leitura: usado para o gráfico rolar suave entre leituras.</summary>
    public double LastPush { get; private set; }
    /// <summary>Hora da última leitura (para achar a posição de um evento no gráfico).</summary>
    public DateTime LastTime { get; private set; }
    readonly Dictionary<string, float[]> _data = new();
    public int Count { get; private set; }
    int _head;

    public void Push(Dictionary<string, float?> values)
    {
        foreach (var (k, v) in values)
        {
            if (!_data.TryGetValue(k, out var arr))
            {
                arr = new float[Capacity];
                Array.Fill(arr, float.NaN);
                _data[k] = arr;
            }
            arr[_head] = v ?? float.NaN;
        }
        _head = (_head + 1) % Capacity;
        Count = Math.Min(Count + 1, Capacity);
        LastPush = Anim.Now;
        LastTime = DateTime.Now;
    }

    /// <summary>Últimos n valores, do mais antigo ao mais recente.</summary>
    public float[] Last(string key, int n)
    {
        var res = new float[Math.Min(n, Count)];
        CopyLast(key, res);
        return res;
    }

    /// <summary>Copia os últimos dest.Length valores para dest (sem alocar), do mais antigo ao mais recente.</summary>
    public void CopyLast(string key, Span<float> dest)
    {
        int n = Math.Min(dest.Length, Count);
        if (!_data.TryGetValue(key, out var arr)) { dest.Fill(float.NaN); return; }
        int start = ((_head - n) % Capacity + Capacity) % Capacity;
        int first = Math.Min(n, Capacity - start);
        arr.AsSpan(start, first).CopyTo(dest);
        arr.AsSpan(0, n - first).CopyTo(dest[first..]);
    }

    /// <summary>Valor mais recente (NaN se não houver).</summary>
    public float Latest(string key) =>
        Count > 0 && _data.TryGetValue(key, out var arr) ? arr[(_head - 1 + Capacity) % Capacity] : float.NaN;

    // ---------- Guardar entre reinícios (atualização, reiniciar o programa) ----------

    const int FileVersion = 1;
    public static string FilePath => Path.Combine(AppConfig.Folder, "historico.bin");

    /// <summary>Grava a última hora para o gráfico continuar depois de reabrir. Falha em silêncio.</summary>
    public void Save(int intervalMs)
    {
        try
        {
            using var fs = File.Create(FilePath);
            using var w = new BinaryWriter(fs);
            w.Write(FileVersion);
            w.Write(DateTime.UtcNow.Ticks);
            w.Write(intervalMs);
            w.Write(Count);
            w.Write(_data.Count);
            var buf = new float[Count];
            foreach (var (k, _) in _data)
            {
                w.Write(k);
                CopyLast(k, buf);
                foreach (var v in buf) w.Write(v);
            }
        }
        catch { }
    }

    /// <summary>
    /// Recupera o que foi gravado há menos de 1 hora com o mesmo intervalo de leitura.
    /// O tempo em que o programa ficou fechado vira um buraco no gráfico. Chamar antes da primeira leitura.
    /// </summary>
    public void Load(int intervalMs)
    {
        try
        {
            if (Count > 0 || !File.Exists(FilePath)) return;
            using var fs = File.OpenRead(FilePath);
            using var r = new BinaryReader(fs);
            if (r.ReadInt32() != FileVersion) return;
            var age = DateTime.UtcNow - new DateTime(r.ReadInt64(), DateTimeKind.Utc);
            int savedInterval = r.ReadInt32(), n = r.ReadInt32(), keys = r.ReadInt32();
            if (savedInterval != intervalMs || age < TimeSpan.Zero || age > TimeSpan.FromHours(1) || n <= 0 || n > Capacity || keys <= 0 || keys > 500) return;
            var cols = new Dictionary<string, float[]>(keys);
            for (int i = 0; i < keys; i++)
            {
                string k = r.ReadString();
                var col = new float[n];
                for (int j = 0; j < n; j++) col[j] = r.ReadSingle();
                cols[k] = col;
            }
            int gap = (int)Math.Min(Capacity, age.TotalMilliseconds / Math.Max(100, intervalMs));
            int skip = Math.Max(0, n + gap - Capacity);   // só cabe a última hora
            var row = new Dictionary<string, float?>(keys);
            for (int j = skip; j < n; j++)
            {
                foreach (var (k, col) in cols) row[k] = float.IsNaN(col[j]) ? null : col[j];
                Push(row);
            }
            foreach (var k in cols.Keys) row[k] = null;
            for (int j = 0; j < gap; j++) Push(row);
        }
        catch { }
    }
}

public record ChartSeries(string Key, string Label, Color Color);

// O gráfico desenhado (WinForms) só existe no Windows; a versão Linux usa só o History acima.
#if WINDOWS
public class HistoryChart : Control
{
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public History? Source { get; set; }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public List<ChartSeries> Series { get; set; } = new();
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string Title { get; set; } = "";
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string Unit { get; set; } = "";
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int Samples { get; set; } = 300;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public float MinRange { get; set; } = 10;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public float? FixedMin { get; set; }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int IntervalMs { get; set; } = 1000;
    /// <summary>Linha de limite (ex.: temperatura de segurança). null = sem linha.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public float? Limit { get; set; }

    /// <summary>Eventos da linha do tempo para marcar no gráfico (a partir de uma hora).</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Func<DateTime, IEnumerable<TimelineEvent>>? Marks { get; set; }
    /// <summary>Clicou numa marca: abre o evento na linha do tempo.</summary>
    public event Action<long>? MarkClicked;
    readonly List<(RectangleF rect, TimelineEvent e)> _markHits = new();
    GdiHudCanvas? _hud;

    int _mouseX = -1, _mouseY = -1;
    Func<float, bool>? _anim;
    // Rola no ritmo do monitor se o desenho couber; senão um quadro sim, um não
    readonly FramePacer _pacer = new();

    // Reaproveitados entre pinturas (o gráfico redesenha a cada leitura).
    static readonly Font TitleFont = new(Theme.FontHud, 10.5f, FontStyle.Bold);
    static readonly Font SmallFont = new(Theme.FontSemibold, 8.25f);
    static readonly Font AxisFont = new(Theme.FontMono, 7.25f);
    static readonly Font BadgeFont = new(Theme.FontMono, 7f, FontStyle.Bold);
    readonly List<(ChartSeries s, float[] vals)> _data = new();
    readonly Dictionary<string, float[]> _buffers = new();
    PointF[] _points = Array.Empty<PointF>();
    readonly HashSet<string> _hidden = new();
    readonly List<(Rectangle rect, string key)> _legendHits = new();

    public HistoryChart()
    {
        DoubleBuffered = true;
        ResizeRedraw = true;
    }

    bool _legendOneRow;
    Rectangle Plot => new(48, _legendOneRow ? 38 : 50, Math.Max(10, Width - 60), Math.Max(10, Height - (_legendOneRow ? 62 : 74)));

    // Mede o desenho inteiro (com a cópia do buffer para a tela), não só o OnPaint
    protected override void WndProc(ref Message m)
    {
        if (m.Msg != 0x000F /* WM_PAINT */) { base.WndProc(ref m); return; }
        _pacer.BeginPaint();
        try { base.WndProc(ref m); }
        finally { _pacer.EndPaint(); }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Theme.Surface);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var titleFont = TitleFont;
        var small = SmallFont;
        using var textB = new SolidBrush(Theme.Text);
        using var subB = new SolidBrush(Theme.SubText);
        using var gridPen = new Pen(Theme.Grid);
        string title = Title.ToUpperInvariant();
        g.DrawString(title, titleFont, textB, 6, 6);
        float titleRight = 6 + g.MeasureString(title, titleFont).Width;
        if (Limit is float lim)
        {
            string bt = $"LIMITE SEGURANÇA: {lim:0}{Unit}C";
            var bs = g.MeasureString(bt, BadgeFont);
            var br = new RectangleF(titleRight + 6, 6, bs.Width + 8, 18);
            using (var bp = Ui.Round(br, 4))
            {
                using (var bb = new SolidBrush(Theme.Alpha(Theme.Danger, 30))) g.FillPath(bb, bp);
                using (var bpen = new Pen(Theme.Alpha(Theme.Danger, 150))) g.DrawPath(bpen, bp);
            }
            using (var tb = new SolidBrush(Theme.Danger)) g.DrawString(bt, BadgeFont, tb, br.X + 4, br.Y + 3);
            titleRight = br.Right;
        }

        // Legenda clicável (à direita do título quando cabe; senão numa linha embaixo)
        _legendHits.Clear();
        var items = new List<(ChartSeries s, string text, float w)>();
        float total = 0;
        foreach (var s in Series)
        {
            float last = Source?.Latest(s.Key) ?? float.NaN;
            string text = s.Label + (!float.IsNaN(last) ? $" {last:0}{Unit}" : "");
            float w = g.MeasureString(text, small).Width + 14;
            items.Add((s, text, w));
            total += w + 12;
        }
        _legendOneRow = titleRight + 24 + total < Width - 8;
        float lx = _legendOneRow ? Width - 8 - total + 12 : 8, ly = _legendOneRow ? 9 : 31;
        foreach (var (s, text, w) in items)
        {
            bool off = _hidden.Contains(s.Key);
            using var cb = new SolidBrush(off ? Theme.Grid : s.Color);
            g.FillEllipse(cb, lx, ly + 3, 8, 8);
            g.DrawString(text, small, off ? subB : textB, lx + 11, ly - 1);
            _legendHits.Add((new Rectangle((int)lx, (int)ly - 3, (int)w + 2, 18), s.Key));
            lx += w + 12;
        }
        var r = Plot;

        if (Source == null || Source.Count < 2) { g.DrawString("Coletando dados…", small, subB, r.Left + 10, r.Top + 10); return; }

        int n = Math.Min(Samples, Source.Count);
        // Busca os valores em buffers reaproveitados e calcula mínimo/máximo numa passada só.
        _data.Clear();
        float min = float.PositiveInfinity, max = float.NegativeInfinity;
        foreach (var s in Series)
        {
            if (_hidden.Contains(s.Key)) continue;
            if (!_buffers.TryGetValue(s.Key, out var buf) || buf.Length != n) _buffers[s.Key] = buf = new float[n];
            Source.CopyLast(s.Key, buf);
            foreach (var v in buf)
            {
                if (float.IsNaN(v)) continue;
                if (v < min) min = v;
                if (v > max) max = v;
            }
            _data.Add((s, buf));
        }
        bool any = min <= max;
        float lo = FixedMin ?? (any ? min : 0);
        float hi = any ? max : lo + MinRange;
        var data = _data;
        if (hi - lo < MinRange) { float mid = (hi + lo) / 2; lo = FixedMin ?? mid - MinRange / 2; hi = lo + MinRange; }
        float pad = (hi - lo) * 0.08f;
        if (FixedMin == null) lo -= pad;
        hi += pad;
        if (FixedMin is float fm) lo = fm;

        for (int i = 0; i <= 4; i++)
        {
            float v = lo + (hi - lo) * i / 4f;
            float y = r.Bottom - r.Height * i / 4f;
            g.DrawLine(gridPen, r.Left, y, r.Right, y);
            g.DrawString($"{v:0}", AxisFont, subB, 4, y - 7);
        }
        int totalSec = n * IntervalMs / 1000;
        for (int i = 0; i <= 4; i++)
        {
            float x = r.Left + r.Width * i / 4f;
            g.DrawLine(gridPen, x, r.Top, x, r.Bottom);
            int secAgo = totalSec - totalSec * i / 4;
            string lbl = secAgo == 0 ? "agora" : secAgo >= 60 ? $"-{secAgo / 60}min{(secAgo % 60 > 0 ? $"{secAgo % 60}s" : "")}" : $"-{secAgo}s";
            g.DrawString(lbl, AxisFont, subB, x - 14, r.Bottom + 4);
        }

        // Rolagem suave: entre uma leitura e outra as linhas andam para a esquerda aos poucos
        // (só quando cada leitura ocupa pelo menos 1,5 px; senão o movimento nem aparece).
        float stepPx = n <= 1 ? 0 : r.Width / (float)(n - 1);
        float shift = 0;
        if (stepPx >= 1.5f && IntervalMs > 0)
        {
            float frac = (float)Math.Clamp((Anim.Now - Source.LastPush) * 1000 / IntervalMs, 0, 1);
            shift = frac * stepPx;
            // No ritmo do monitor (60, 75, 144 Hz...) se o desenho couber; senão um quadro sim, um não
            Anim.Run(_anim ??= dt =>
            {
                if (!Anim.OnScreen(this)) return false;
                if (_pacer.Due(dt)) Invalidate();
                return true;
            });
        }
        float X(int i) => r.Left - shift + (n <= 1 ? 0 : r.Width * i / (float)(n - 1));
        // Com muitas leituras (60 min a 0,25 s) desenha no máximo ~2 pontos por pixel
        int stride = Math.Max(1, n / Math.Max(1, r.Width * 2));
        var clipState = g.Save();
        g.SetClip(new RectangleF(r.Left, r.Top - 4, r.Width + 1, r.Height + 8));
        float Y(float v) => r.Bottom - (v - lo) / (hi - lo) * r.Height;

        if (Limit is float lv && lv > lo && lv < hi)
        {
            using var lp = new Pen(Theme.Alpha(Theme.Danger, 170), 1.2f) { DashStyle = DashStyle.Dash };
            g.DrawLine(lp, r.Left, Y(lv), r.Right, Y(lv));
        }

        if (_points.Length < n) _points = new PointF[n];
        bool firstSeries = true;
        foreach (var (s, vals) in data)
        {
            using var pen = new Pen(s.Color, 2f) { LineJoin = LineJoin.Round };
            bool area = firstSeries;
            firstSeries = false;
            void Flush(int count)
            {
                if (count < 2) return;
                if (area)
                {
                    // Área sombreada sob a primeira linha (estilo CyberHUD)
                    var poly = new PointF[count + 2];
                    _points.AsSpan(0, count).CopyTo(poly);
                    poly[count] = new PointF(_points[count - 1].X, r.Bottom);
                    poly[count + 1] = new PointF(_points[0].X, r.Bottom);
                    using var ab = new LinearGradientBrush(new RectangleF(r.Left, r.Top - 1, r.Width, r.Height + 2), Theme.Alpha(s.Color, Theme.Dark ? 70 : 50), Theme.Alpha(s.Color, 0), 90f);
                    g.FillPolygon(ab, poly);
                }
                g.DrawLines(pen, _points.AsSpan(0, count));
            }
            int count = 0;
            for (int i = 0; i < vals.Length; i += (i + stride < vals.Length || i == vals.Length - 1) ? stride : Math.Max(1, vals.Length - 1 - i))
            {
                if (float.IsNaN(vals[i]))
                {
                    Flush(count);
                    count = 0;
                    continue;
                }
                _points[count++] = new PointF(X(i), Y(vals[i]));
            }
            Flush(count);
        }
        g.Restore(clipState);

        // Marcas da linha do tempo: faixa na cor do tipo e o selo em cima (passe o mouse para ver, clique para abrir)
        _markHits.Clear();
        TimelineEvent? hoverMark = null;
        if (Marks != null && Source.LastTime != default && IntervalMs > 0)
        {
            var last = Source.LastTime;
            var from = last.AddMilliseconds(-(double)n * IntervalMs);
            float Xt(DateTime t) => r.Left - shift + r.Width * (float)((n - 1) - (last - t).TotalMilliseconds / IntervalMs) / Math.Max(1, n - 1);
            var hud = _hud ??= new GdiHudCanvas();
            hud.Begin(g, 1, 0, 0);
            var surface = new Rgba(Theme.Surface.R, Theme.Surface.G, Theme.Surface.B);
            float lastBadge = float.NegativeInfinity;
            foreach (var ev in Marks(from).OrderBy(m => m.At))
            {
                var info = TimelineKinds.Of(ev.Kind);
                var col = Color.FromArgb(info.Color.R, info.Color.G, info.Color.B);
                float x1 = Math.Max(r.Left, Xt(ev.At)), x2 = Math.Min(r.Right, ev.Open ? r.Right : Xt(ev.End));
                if (x1 > r.Right || x2 < r.Left) continue;
                if (x2 - x1 >= 2) using (var bb = new SolidBrush(Theme.Alpha(col, ev.Level >= 2 ? 38 : 26))) g.FillRectangle(bb, x1, r.Top, x2 - x1, r.Height);
                using (var lp = new Pen(Theme.Alpha(col, 200), 1.2f) { DashStyle = DashStyle.Dash }) g.DrawLine(lp, x1, r.Top + 18, x1, r.Bottom);
                // Selos muito juntos sobem um pouco para não ficar um em cima do outro
                float by = r.Top + 9 + (x1 - lastBadge < 16 ? 14 : 0);
                lastBadge = x1;
                TimelineDraw.Badge(hud, ev.Kind, x1, by, ev.Level >= 2 ? 8.5f : 7.5f, surface);
                var hit = new RectangleF(x1 - 10, by - 10, 20, 20);
                _markHits.Add((hit, ev));
                if (hit.Contains(_mouseX, _mouseY)) hoverMark = ev;
            }
            hud.End();
        }
        if (hoverMark != null)
        {
            var info = TimelineKinds.Of(hoverMark.Kind);
            string l1 = hoverMark.Title, l2 = TimelineText.Clock(hoverMark.At, true) + " · " + (TimelineText.Sub(hoverMark) is { Length: > 0 } sub ? sub : info.Name), l3 = "Clique para ver na linha do tempo";
            float bw = new[] { l1, l2, l3 }.Max(t => g.MeasureString(t, small).Width) + 16, bh = 54;
            float bx = Math.Min(_mouseX + 12, r.Right - bw), by = r.Top + 28;
            using var bb = new SolidBrush(Color.FromArgb(240, Theme.Back));
            using var bp = new Pen(Color.FromArgb(info.Color.R, info.Color.G, info.Color.B));
            g.FillRectangle(bb, bx, by, bw, bh);
            g.DrawRectangle(bp, bx, by, bw, bh);
            g.DrawString(l1, small, textB, bx + 8, by + 4);
            g.DrawString(l2, small, subB, bx + 8, by + 20);
            using var ab = new SolidBrush(Theme.Accent);
            g.DrawString(l3, small, ab, bx + 8, by + 36);
            Cursor = Cursors.Hand;
            return;
        }
        if (Cursor == Cursors.Hand) Cursor = Cursors.Default;

        // Cursor com valores
        if (_mouseX >= r.Left && _mouseX <= r.Right && n > 1)
        {
            int idx = Math.Clamp((int)Math.Round((_mouseX + shift - r.Left) / (float)r.Width * (n - 1)), 0, n - 1);
            float x = X(idx);
            using var cp = new Pen(Theme.SubText) { DashStyle = DashStyle.Dot };
            g.DrawLine(cp, x, r.Top, x, r.Bottom);
            var lines = new List<(string, Color)>();
            int secAgo = (n - 1 - idx) * IntervalMs / 1000;
            lines.Add((secAgo == 0 ? "agora" : $"há {secAgo}s", Theme.SubText));
            foreach (var (s, vals) in data)
                if (!float.IsNaN(vals[idx])) lines.Add(($"{s.Label}: {vals[idx]:0}{Unit}", s.Color));
            float bw = lines.Max(l => g.MeasureString(l.Item1, small).Width) + 12, bh = lines.Count * 15 + 6;
            float bx = x + 10 + bw > r.Right ? x - bw - 10 : x + 10;
            using var bb = new SolidBrush(Color.FromArgb(235, Theme.Back));
            using var bp = new Pen(Theme.Border);
            g.FillRectangle(bb, bx, r.Top + 4, bw, bh);
            g.DrawRectangle(bp, bx, r.Top + 4, bw, bh);
            for (int i = 0; i < lines.Count; i++)
            {
                using var lb = new SolidBrush(lines[i].Item2 == Theme.SubText ? Theme.SubText : Theme.Text);
                if (i > 0) { using var sb = new SolidBrush(lines[i].Item2); g.FillRectangle(sb, bx + 5, r.Top + 12 + i * 15, 4, 8); }
                g.DrawString(lines[i].Item1, small, lb, bx + 12, r.Top + 7 + i * 15);
            }
        }
    }

    protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); _mouseX = e.X; _mouseY = e.Y; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _mouseX = _mouseY = -1; Invalidate(); }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        foreach (var (rect, ev) in _markHits)
            if (rect.Contains(e.Location)) { MarkClicked?.Invoke(ev.Id); return; }
        foreach (var (rect, key) in _legendHits)
            if (rect.Contains(e.Location))
            {
                if (!_hidden.Remove(key)) _hidden.Add(key);
                Invalidate();
                return;
            }
    }
}
#endif
