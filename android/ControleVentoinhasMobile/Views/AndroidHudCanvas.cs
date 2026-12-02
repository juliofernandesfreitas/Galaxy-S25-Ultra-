#if ANDROID
using Android.Graphics;
using Android.Runtime;
using ControleVentoinhas;
using ACanvas = Android.Graphics.Canvas;
using AColor = Android.Graphics.Color;
using APaint = Android.Graphics.Paint;
using APath = Android.Graphics.Path;
using ARect = Android.Graphics.Rect;
using ARectF = Android.Graphics.RectF;

namespace ControleVentoinhasMobile.Views;

/// <summary>
/// "Pincel" do gabinete 3D direto no Canvas do Android, sem a camada do Microsoft.Maui.Graphics. A cada quadro
/// o gabinete faz centenas de chamadas; aqui nenhuma delas cria objeto Java novo (pincéis e caminho reaproveitados,
/// degradês guardados por cor e posicionados com uma matriz), o texto sai sem StaticLayout e a imagem do ar vai
/// para um Bitmap só na parte que mudou. As coordenadas são as da cena: a escala já está no Canvas.
/// </summary>
sealed class AndroidHudCanvas : IHudCanvas, IDisposable
{
    ACanvas _c = null!;
    float _px = 1;
    readonly APaint _fill = new(PaintFlags.AntiAlias);
    readonly APaint _stroke = new(PaintFlags.AntiAlias);
    readonly APaint _text = new(PaintFlags.AntiAlias | PaintFlags.SubpixelText);
    readonly APaint _img = new(PaintFlags.FilterBitmap);
    readonly APath _path = new();
    readonly Android.Graphics.Matrix _m = new();
    readonly ARect _src = new();
    readonly ARectF _dst = new();
    int _fillColor, _strokeColor, _textColor;
    float _strokeW = -1, _textSize = -1;
    HudFont _textFont = (HudFont)(-1);
    float[] _arr = new float[64];
    readonly Dictionary<(Rgba, Rgba), LinearGradient> _linear = new();
    readonly Dictionary<(Rgba, Rgba), RadialGradient> _radial = new();
    static readonly Typeface Mono = Typeface.Monospace!, MonoBold = Typeface.Create(Typeface.Monospace, TypefaceStyle.Bold)!;

    public AndroidHudCanvas()
    {
        _fill.SetStyle(APaint.Style.Fill);
        _stroke.SetStyle(APaint.Style.Stroke);
        _stroke.StrokeCap = APaint.Cap.Round;
        _stroke.StrokeJoin = APaint.Join.Round;
        _fillColor = _strokeColor = _textColor = 1;   // nenhuma cor real tem esse valor: a primeira sempre é aplicada
    }

    /// <summary>Começa um quadro. pixelScale = pixels da tela por unidade da cena.</summary>
    public void Begin(ACanvas c, float pixelScale)
    {
        if (_vividVer != VividColors.Version || _vivid != VividColors.Active)
        {
            // Ligou/desligou as cores vivas: refaz pincéis e degradês
            _vividVer = VividColors.Version;
            _vivid = VividColors.Active;
            _fillColor = _strokeColor = _textColor = 1;
            foreach (var g in _linear.Values) g.Dispose();
            foreach (var g in _radial.Values) g.Dispose();
            _linear.Clear();
            _radial.Clear();
        }
        _c = c;
        _px = pixelScale;
    }

    public void End()
    {
        // Muitas cores diferentes (ex.: temperatura mudando): solta os degradês guardados
        if (_linear.Count > 160) { foreach (var g in _linear.Values) g.Dispose(); _linear.Clear(); }
        if (_radial.Count > 64) { foreach (var g in _radial.Values) g.Dispose(); _radial.Clear(); }
    }

    bool _vivid;
    int _vividVer = -1;
    static ColorSpace? _p3;
    static readonly Dictionary<int, long> _p3Cache = new();

    /// <summary>Mesma cor lida como Display P3 (mais saturada na tela do S25), guardada por cor.</summary>
    static long P3(int argb)
    {
        if (_p3Cache.TryGetValue(argb, out var v)) return v;
        if (_p3Cache.Count > 4096) _p3Cache.Clear();
        _p3 ??= ColorSpace.Get(ColorSpace.Named.DisplayP3!);
        // "Color long" do Android: R, G, B em meia precisão, alfa em 10 bits e o número do espaço de cor
        static ulong H(int c) => BitConverter.HalfToUInt16Bits((Half)(c / 255f));
        ulong a10 = (ulong)Math.Round(((argb >> 24) & 255) / 255.0 * 1023);
        v = (long)(H((argb >> 16) & 255) << 48 | H((argb >> 8) & 255) << 32 | H(argb & 255) << 16 | a10 << 6 | (ulong)(uint)(_p3!.Id & 63));
        _p3Cache[argb] = v;
        return v;
    }

    void SetColor(APaint p, int argb)
    {
        if (_vivid) p.SetColor(P3(argb));
        else p.Color = new AColor(argb);
    }

    static int Argb(Rgba c) => c.A << 24 | c.R << 16 | c.G << 8 | c.B;

    APaint Fill(Rgba c)
    {
        int v = Argb(c);
        if (v != _fillColor) { SetColor(_fill, v); _fillColor = v; }
        return _fill;
    }

    APaint Stroke(Rgba c, float width)
    {
        int v = Argb(c);
        if (v != _strokeColor) { SetColor(_stroke, v); _strokeColor = v; }
        width = Math.Max(0.6f / _px, width);      // pelo menos ~0,6 pixel (igual ao PC)
        if (width != _strokeW) { _stroke.StrokeWidth = width; _strokeW = width; }
        return _stroke;
    }

    void Dashed(float[]? dash, float offset, float width)
    {
        if (dash == null) return;
        var d = new float[Math.Max(2, dash.Length)];
        for (int i = 0; i < d.Length; i++) d[i] = Math.Max(0.1f, i < dash.Length ? dash[i] : dash[0]);
        var eff = new DashPathEffect(d, offset);
        _stroke.SetPathEffect(eff);
        eff.Dispose();
    }

    void NoDash() => _stroke.SetPathEffect(null);

    public void FillRect(float x, float y, float w, float h, Rgba c) => _c.DrawRect(x, y, x + w, y + h, Fill(c));

    public void FillRound(float x, float y, float w, float h, float r, Rgba c) => _c.DrawRoundRect(x, y, x + w, y + h, r, r, Fill(c));

    public void StrokeRound(float x, float y, float w, float h, float r, Rgba c, float width, float[]? dash = null)
    {
        var p = Stroke(c, width);
        Dashed(dash, 0, width);
        _c.DrawRoundRect(x, y, x + w, y + h, r, r, p);
        if (dash != null) NoDash();
    }

    public void Line(float x1, float y1, float x2, float y2, Rgba c, float width, float[]? dash = null, float dashOffset = 0)
    {
        var p = Stroke(c, width);
        Dashed(dash, dashOffset, width);
        _c.DrawLine(x1, y1, x2, y2, p);
        if (dash != null) NoDash();
    }

    public void FillCircle(float cx, float cy, float r, Rgba c) => _c.DrawCircle(cx, cy, r, Fill(c));

    public void StrokeCircle(float cx, float cy, float r, Rgba c, float width, float[]? dash = null)
    {
        var p = Stroke(c, width);
        Dashed(dash, 0, width);
        _c.DrawCircle(cx, cy, r, p);
        if (dash != null) NoDash();
    }

    void BuildPath(ReadOnlySpan<float> xy, bool close)
    {
        _path.Rewind();
        _path.MoveTo(xy[0], xy[1]);
        for (int i = 2; i + 1 < xy.Length; i += 2) _path.LineTo(xy[i], xy[i + 1]);
        if (close) _path.Close();
    }

    public void FillPolygon(float[] xy, Rgba c) => FillPoly(xy, c);

    public void FillPolygonLinear(float[] xy, float x1, float y1, Rgba c1, float x2, float y2, Rgba c2) => FillPolyLinear(xy, x1, y1, c1, x2, y2, c2);

    public void StrokePolyline(float[] xy, Rgba c, float width) => Polyline(xy, c, width, false);

    public void FillGlow(float cx, float cy, float rx, float ry, Rgba inner, Rgba outer)
    {
        if (rx <= 0 || ry <= 0) return;
        if (!_radial.TryGetValue((inner, outer), out var g))
            _radial[(inner, outer)] = g = _vivid ? new RadialGradient(0, 0, 1, P3(Argb(inner)), P3(Argb(outer)), Shader.TileMode.Clamp!)
                : new RadialGradient(0, 0, 1, new AColor(Argb(inner)), new AColor(Argb(outer)), Shader.TileMode.Clamp!);
        _m.Reset();
        _m.SetScale(rx, ry);
        _m.PostTranslate(cx, cy);
        g.SetLocalMatrix(_m);
        _fill.SetShader(g);
        _c.DrawOval(cx - rx, cy - ry, cx + rx, cy + ry, _fill);
        _fill.SetShader(null);
    }

    // ---- Caminhos rápidos ----

    public float PixelScale => _px;
    // Memória do Bitmap ARGB_8888 do Android: bytes R, G, B, A com a cor já multiplicada pelo alfa
    public (bool premultiplied, bool swapRB) ImageFormat => (true, true);

    public void FillPoly(ReadOnlySpan<float> xy, Rgba c)
    {
        if (xy.Length < 6) return;
        BuildPath(xy, true);
        _c.DrawPath(_path, Fill(c));
    }

    public void FillPolyLinear(ReadOnlySpan<float> xy, float x1, float y1, Rgba c1, float x2, float y2, Rgba c2)
    {
        if (xy.Length < 6) return;
        float dx = x2 - x1, dy = y2 - y1;
        if (Math.Abs(dx) + Math.Abs(dy) < 0.2f) { FillPoly(xy, Rgba.Mix(c1, c2, 0.5f)); return; }
        // Degradê guardado de (0,0) a (1,0); a matriz leva esse eixo até (x1,y1) → (x2,y2)
        if (!_linear.TryGetValue((c1, c2), out var g))
            _linear[(c1, c2)] = g = _vivid ? new LinearGradient(0, 0, 1, 0, P3(Argb(c1)), P3(Argb(c2)), Shader.TileMode.Clamp!)
                : new LinearGradient(0, 0, 1, 0, new AColor(Argb(c1)), new AColor(Argb(c2)), Shader.TileMode.Clamp!);
        _m.Reset();
        _m.SetValues(Mat(dx, -dy, x1, dy, dx, y1));
        g.SetLocalMatrix(_m);
        BuildPath(xy, true);
        _fill.SetShader(g);
        _c.DrawPath(_path, _fill);
        _fill.SetShader(null);
    }

    readonly float[] _mat = new float[9];
    float[] Mat(float a, float b, float c, float d, float e, float f)
    {
        _mat[0] = a; _mat[1] = b; _mat[2] = c; _mat[3] = d; _mat[4] = e; _mat[5] = f; _mat[6] = 0; _mat[7] = 0; _mat[8] = 1;
        return _mat;
    }

    public void Polyline(ReadOnlySpan<float> xy, Rgba c, float width, bool closed)
    {
        if (xy.Length < 4) return;
        BuildPath(xy, closed);
        _c.DrawPath(_path, Stroke(c, width));
    }

    public void Lines(ReadOnlySpan<float> segs, Rgba c, float width)
    {
        int n = segs.Length & ~3;
        if (n == 0) return;
        // Um array do tamanho exato (o Android copia o array inteiro a cada chamada)
        if (_arr.Length != n) _arr = new float[n];
        segs[..n].CopyTo(_arr);
        _c.DrawLines(_arr, 0, n, Stroke(c, width));
    }

    public void Circles(ReadOnlySpan<float> xyr, Rgba c)
    {
        var p = Fill(c);
        for (int i = 0; i + 2 < xyr.Length; i += 3) _c.DrawCircle(xyr[i], xyr[i + 1], xyr[i + 2], p);
    }

    /// <summary>Bitmap do sistema guardado na própria imagem, com um buffer direto para copiar os pixels sem cópia extra.</summary>
    sealed class Native : IDisposable
    {
        public Bitmap Bmp = null!;
        public Java.Nio.ByteBuffer Buf = null!;
        public IntPtr Addr;
        public int W, H;
        public void Dispose() { try { Bmp.Recycle(); } catch { } Bmp.Dispose(); Buf.Dispose(); }
    }

    public void DrawImage(AirImage img, float x, float y, float w, float h)
    {
        if (img.W <= 0 || img.H <= 0 || img.Px.Length < img.W * img.H) return;
        if (img.Native is not Native nat || nat.W != img.W || nat.H != img.H)
        {
            (img.Native as IDisposable)?.Dispose();
            nat = new Native { W = img.W, H = img.H };
            nat.Bmp = _vivid ? Bitmap.CreateBitmap(img.W, img.H, Bitmap.Config.Argb8888!, true, _p3 ??= ColorSpace.Get(ColorSpace.Named.DisplayP3!)!)!
                : Bitmap.CreateBitmap(img.W, img.H, Bitmap.Config.Argb8888!)!;
            nat.Buf = Java.Nio.ByteBuffer.AllocateDirect(img.W * img.H * 4)!;
            nat.Addr = JNIEnv.GetDirectBufferAddress(nat.Buf.Handle);
            img.Native = nat;
            img.NativeVersion = -1;
        }
        if (img.NativeVersion != img.Version)
        {
            int x0 = 0, y0 = 0, x1 = img.W, y1 = img.H;
            if (img.NativeVersion == img.Version - 1)
            {
                x0 = Math.Max(0, img.DX0); y0 = Math.Max(0, img.DY0); x1 = Math.Min(img.W, img.DX1); y1 = Math.Min(img.H, img.DY1);
            }
            if (x1 > x0 && y1 > y0 && nat.Addr != IntPtr.Zero)
            {
                // O buffer guarda a imagem inteira; só as linhas que mudaram são copiadas para ele
                for (int row = y0; row < y1; row++)
                    System.Runtime.InteropServices.Marshal.Copy(img.Px, row * img.W + x0, nat.Addr + (row * img.W + x0) * 4, x1 - x0);
                nat.Buf.Rewind();
                nat.Bmp.CopyPixelsFromBuffer(nat.Buf);
            }
            img.NativeVersion = img.Version;
        }
        int cx0 = img.CX0, cy0 = img.CY0, cx1 = img.CX1, cy1 = img.CY1;
        if (cx1 <= cx0 || cy1 <= cy0) { cx0 = 0; cy0 = 0; cx1 = img.W; cy1 = img.H; }
        float ux = w / img.W, uy = h / img.H;
        _src.Set(cx0, cy0, cx1, cy1);
        _dst.Set(x + cx0 * ux, y + cy0 * uy, x + cx1 * ux, y + cy1 * uy);
        _c.DrawBitmap(nat.Bmp, _src, _dst, _img);
    }

    // ---- Texto ----

    public float MeasureText(string s, float size, HudFont font)
    {
        if (string.IsNullOrEmpty(s)) return 0;
        TextStyle(new Rgba(255, 255, 255), size, font);
        return _text.MeasureText(s);
    }

    void TextStyle(Rgba c, float size, HudFont font)
    {
        int v = Argb(c);
        if (v != _textColor) { SetColor(_text, v); _textColor = v; }
        if (size != _textSize) { _text.TextSize = size; _textSize = size; }
        if (font != _textFont)
        {
            _text.SetTypeface(font switch
            {
                HudFont.Title => Typeface.DefaultBold,
                HudFont.MonoBold => MonoBold,
                HudFont.Mono => Mono,
                _ => Typeface.Default,
            });
            _textFont = font;
        }
    }

    public void Text(string s, float x, float y, float w, float h, Rgba c, float size, HudFont font, int align = -1, bool wrap = false)
    {
        if (string.IsNullOrEmpty(s)) return;
        TextStyle(c, size, font);
        float asc = _text.Ascent(), desc = _text.Descent();
        if (!wrap)
        {
            // Uma linha, centrada na vertical da caixa; corta com "…" se não couber
            float tw = _text.MeasureText(s);
            if (tw > w + 0.5f)
            {
                int n = s.Length;
                while (n > 1 && _text.MeasureText(s[..n] + "…") > w) n = Math.Max(1, n - Math.Max(1, (n - 1) / 8));
                s = s[..n].TrimEnd() + "…";
                tw = _text.MeasureText(s);
            }
            float tx = align < 0 ? x : align == 0 ? x + (w - tw) / 2 : x + w - tw;
            _c.DrawText(s, tx, y + h / 2 - (asc + desc) / 2, _text);
            return;
        }
        // Várias linhas: quebra nas palavras
        float lineH = (desc - asc) * 1.1f, ty = y - asc;
        int start = 0;
        while (start < s.Length && ty - asc <= y + h + size)
        {
            int end = start, lastSpace = -1;
            while (end < s.Length && s[end] != '\n')
            {
                if (s[end] == ' ') lastSpace = end;
                if (_text.MeasureText(s, start, end + 1) > w && end > start) { if (lastSpace > start) end = lastSpace; break; }
                end++;
            }
            var line = s[start..end].TrimEnd();
            float tw = _text.MeasureText(line);
            float tx = align < 0 ? x : align == 0 ? x + (w - tw) / 2 : x + w - tw;
            _c.DrawText(line, tx, ty, _text);
            ty += lineH;
            start = end < s.Length && (s[end] == ' ' || s[end] == '\n') ? end + 1 : end;
        }
    }

    public void Dispose()
    {
        foreach (var g in _linear.Values) g.Dispose();
        foreach (var g in _radial.Values) g.Dispose();
        _linear.Clear(); _radial.Clear();
        _fill.Dispose(); _stroke.Dispose(); _text.Dispose(); _img.Dispose(); _path.Dispose(); _m.Dispose(); _src.Dispose(); _dst.Dispose();
    }
}
#endif
