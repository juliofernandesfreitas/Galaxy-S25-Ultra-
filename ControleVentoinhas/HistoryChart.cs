using System.ComponentModel;
using System.Drawing.Drawing2D;

namespace ControleVentoinhas;

/// <summary>Guarda os últimos valores de cada série (temperaturas, RPM).</summary>
public class History
{
    public const int Capacity = 3600;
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
}

public record ChartSeries(string Key, string Label, Color Color);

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

    int _mouseX = -1;

    // Reaproveitados entre pinturas (o gráfico redesenha a cada leitura).
    static readonly Font TitleFont = new("Segoe UI", 10.5f, FontStyle.Bold);
    static readonly Font SmallFont = new("Segoe UI", 8f);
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

    Rectangle Plot => new(52, 46, Math.Max(10, Width - 66), Math.Max(10, Height - 72));

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Theme.Surface);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var r = Plot;
        var titleFont = TitleFont;
        var small = SmallFont;
        using var textB = new SolidBrush(Theme.Text);
        using var subB = new SolidBrush(Theme.SubText);
        using var gridPen = new Pen(Theme.Grid);
        g.DrawString(Title, titleFont, textB, 10, 6);

        // Legenda clicável
        _legendHits.Clear();
        float lx = 12;
        foreach (var s in Series)
        {
            bool off = _hidden.Contains(s.Key);
            float last = Source?.Latest(s.Key) ?? float.NaN;
            string cur = !float.IsNaN(last) ? $" {last:0}{Unit}" : "";
            string text = s.Label + cur;
            var sz = g.MeasureString(text, small);
            using var cb = new SolidBrush(off ? Theme.Grid : s.Color);
            g.FillRectangle(cb, lx, 30, 10, 10);
            g.DrawString(text, small, off ? subB : textB, lx + 13, 27);
            _legendHits.Add((new Rectangle((int)lx, 26, (int)sz.Width + 16, 16), s.Key));
            lx += sz.Width + 24;
        }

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
            g.DrawString($"{v:0}", small, subB, 4, y - 7);
        }
        int totalSec = n * IntervalMs / 1000;
        for (int i = 0; i <= 4; i++)
        {
            float x = r.Left + r.Width * i / 4f;
            g.DrawLine(gridPen, x, r.Top, x, r.Bottom);
            int secAgo = totalSec - totalSec * i / 4;
            string lbl = secAgo == 0 ? "agora" : secAgo >= 60 ? $"-{secAgo / 60}min{(secAgo % 60 > 0 ? $"{secAgo % 60}s" : "")}" : $"-{secAgo}s";
            g.DrawString(lbl, small, subB, x - 14, r.Bottom + 4);
        }

        float X(int i) => r.Left + (n <= 1 ? 0 : r.Width * i / (float)(n - 1));
        float Y(float v) => r.Bottom - (v - lo) / (hi - lo) * r.Height;

        if (_points.Length < n) _points = new PointF[n];
        foreach (var (s, vals) in data)
        {
            using var pen = new Pen(s.Color, 2f) { LineJoin = LineJoin.Round };
            int count = 0;
            for (int i = 0; i < vals.Length; i++)
            {
                if (float.IsNaN(vals[i]))
                {
                    if (count > 1) g.DrawLines(pen, _points.AsSpan(0, count));
                    count = 0;
                    continue;
                }
                _points[count++] = new PointF(X(i), Y(vals[i]));
            }
            if (count > 1) g.DrawLines(pen, _points.AsSpan(0, count));
        }

        // Cursor com valores
        if (_mouseX >= r.Left && _mouseX <= r.Right && n > 1)
        {
            int idx = (int)Math.Round((_mouseX - r.Left) / (float)r.Width * (n - 1));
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

    protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); _mouseX = e.X; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _mouseX = -1; Invalidate(); }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        foreach (var (rect, key) in _legendHits)
            if (rect.Contains(e.Location))
            {
                if (!_hidden.Remove(key)) _hidden.Add(key);
                Invalidate();
                return;
            }
    }
}
