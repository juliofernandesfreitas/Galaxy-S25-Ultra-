using System.Numerics;
using System.Runtime.CompilerServices;

namespace ControleVentoinhas;

// Arquivo compartilhado com o aplicativo do celular. Sem WinForms nem MAUI.

/// <summary>
/// Imagem pronta para o pincel desenhar (ARGB de 32 bits por pixel). O pincel guarda a imagem do sistema
/// e só copia os pixels quando <see cref="Version"/> muda (e só a parte que mudou: DX0..DX1 × DY0..DY1).
/// </summary>
public sealed class AirImage
{
    public int W, H, Version;
    public int[] Px = Array.Empty<int>();
    /// <summary>true = cores já multiplicadas pelo alfa (GDI+ e Android); false = alfa separado (PNG).</summary>
    public bool Premultiplied;
    /// <summary>true = R e B trocados (0xAABBGGRR: a memória do Bitmap do Android); false = 0xAARRGGBB.</summary>
    public bool SwapRB;
    /// <summary>Pixels por unidade da cena (a imagem cobre W/Scale × H/Scale).</summary>
    public float Scale = 1;
    /// <summary>Parte que mudou desde a versão anterior [DX0, DX1) × [DY0, DY1).</summary>
    public int DX0, DY0, DX1, DY1;
    /// <summary>Parte que tem algo [CX0, CX1) × [CY0, CY1); fora dela é tudo transparente (o pincel pode pular).</summary>
    public int CX0, CY0, CX1, CY1;
    /// <summary>Para o pincel guardar a imagem do sistema dele e a versão que ela tem.</summary>
    public object? Native;
    public int NativeVersion = -1;
    // Ladrilhos que o AirRaster escreveu na última versão (para apagar só o que sobrar)
    internal byte[] TileCur = Array.Empty<byte>();
    internal int[] Tiles = Array.Empty<int>();
    internal int NTiles, TileW = -1, TileH = -1;
}

/// <summary>
/// Placa de vídeo para o ar (opcional, por plataforma: no celular é OpenGL ES). Recebe as primitivas do quadro
/// (12 números cada: x0, y0, w0, x1, y1, w1, sigma, r, g, b, quantidade, cabeça) e o z-buffer das peças, e
/// escreve a imagem pronta. Se falhar, marca <see cref="Failed"/> e o AirRaster volta a montar no processador.
/// </summary>
public interface IAirGpu
{
    /// <summary>Ligada e funcionando.</summary>
    bool Active { get; }
    bool Failed { get; }
    bool Render(AirGpuFrame f, AirImage img);
    /// <summary>Solta a placa de vídeo (chamado na linha que montou).</summary>
    void Release();
}

/// <summary>Um quadro para a placa de vídeo. Coordenadas em pixels da imagem; depth em meia resolução.</summary>
public readonly record struct AirGpuFrame(int W, int H, float Scale, float[] Prims, int Count,
    float[] Depth, int DepthW, int DepthH, bool AnyDepth, float Gain, float White);

/// <summary>
/// "Filme" do ar: em vez de milhares de brilhos e linhas desenhados um a um pelo Windows/Android (lento),
/// cada lufada, rastro ou fio de ar é somado num buffer de luz aqui mesmo (em C#) e vira uma imagem só.
/// - Soma de verdade (a fumaça densa satura como fumaça: alfa = 1 − e^(−densidade));
/// - Profundidade: as peças opacas escondem o ar que passa atrás delas (z-buffer das peças, em meia resolução);
/// - Quatro resoluções: borrões grandes vão para uma grade mais grossa (custa o mesmo que um pequeno);
/// - Ladrilhos de 8×8: só a parte da tela que tem ar é limpa, juntada e pintada.
/// Coordenadas em pixels da grade fina (L0).
/// </summary>
public sealed class AirRaster
{
    const int T = 8;              // lado do ladrilho
    const int Levels = 4;

    sealed class Level
    {
        public int W, H, TW, TH;
        /// <summary>(densidade, R·densidade, G·densidade, B·densidade) de cada pixel.</summary>
        public Vector4[] P = Array.Empty<Vector4>();
        public byte[] Mark = Array.Empty<byte>(), Pend = Array.Empty<byte>();
        public int[] List = Array.Empty<int>(), PList = Array.Empty<int>();
        public int N, PN;

        public void Alloc(int w, int h)
        {
            W = Math.Max(1, w); H = Math.Max(1, h);
            TW = (W + T - 1) / T; TH = (H + T - 1) / T;
            P = new Vector4[W * H];
            Mark = new byte[TW * TH]; Pend = new byte[TW * TH];
            List = new int[TW * TH]; PList = new int[TW * TH];
            N = 0; PN = 0;
        }

        /// <summary>Marca os ladrilhos que o retângulo [x0..x1] × [y0..y1] (pixels, dentro da grade) toca.</summary>
        public void Touch(int x0, int y0, int x1, int y1)
        {
            int tx0 = x0 / T, tx1 = x1 / T, ty1 = y1 / T;
            for (int ty = y0 / T; ty <= ty1; ty++)
            {
                int row = ty * TW;
                for (int tx = tx0; tx <= tx1; tx++)
                    if (Mark[row + tx] == 0) { Mark[row + tx] = 1; List[N++] = row + tx; }
            }
        }

        public void AddPending(int t)
        {
            if (Pend[t] == 0) { Pend[t] = 1; PList[PN++] = t; }
        }

        /// <summary>true = os pixels já foram zerados ao pintar a imagem (só falta desmarcar os ladrilhos).</summary>
        public bool Zeroed;

        public void Clear()
        {
            for (int k = 0; k < N; k++)
            {
                int t = List[k];
                Mark[t] = 0;
                if (Zeroed) continue;
                int x0 = t % TW * T, y0 = t / TW * T, w = Math.Min(T, W - x0), y1 = Math.Min(H, y0 + T);
                for (int y = y0; y < y1; y++) Array.Clear(P, y * W + x0, w);
            }
            N = 0;
            Zeroed = false;
        }
    }

    readonly Level[] _lv = { new(), new(), new(), new() };
    // Profundidade das peças opacas em meia resolução (1/(distância da câmera); 0 = nada)
    float[] _depth = Array.Empty<float>();
    int _dw, _dh;
    bool _anyDepth;

#if AIRSTATS
    public static double TDepth, TDraw, TUp, TClear, TRes; public static long NSplat, PxSplat, NStreak, PxStreak, NTiles;
    static long Now() => System.Diagnostics.Stopwatch.GetTimestamp();
    static double Ms(long t0) => (System.Diagnostics.Stopwatch.GetTimestamp() - t0) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
    long _tDraw0;
    public void MarkDrawStart() => _tDraw0 = Now();
#endif

    public int W { get; private set; }
    public int H { get; private set; }
    /// <summary>Pixels da grade fina por unidade da cena.</summary>
    public float Scale { get; private set; } = 1;
    /// <summary>Linhas (threads) para montar a imagem final. 1 = só esta.</summary>
    public int Threads { get; set; } = 1;

    /// <summary>Placa de vídeo (null = sempre no processador).</summary>
    public IAirGpu? Gpu { get; set; }
    bool _gpuFrame;
    float[] _prims = new float[12 * 1024];
    int _np;

    void Prim(float x0, float y0, float w0, float x1, float y1, float w1, float sigma, float r, float g, float b, float amount, float head)
    {
        int o = _np * 12;
        if (o + 12 > _prims.Length) Array.Resize(ref _prims, _prims.Length * 2);
        var p = _prims;
        p[o] = x0; p[o + 1] = y0; p[o + 2] = w0; p[o + 3] = x1; p[o + 4] = y1; p[o + 5] = w1;
        p[o + 6] = sigma; p[o + 7] = r; p[o + 8] = g; p[o + 9] = b; p[o + 10] = amount; p[o + 11] = head;
        _np++;
    }

    // e^(−x) em tabela (x de 0 a 16)
    const int LutN = 2048; const float LutMax = 16f, LutK = LutN / LutMax;
    static readonly float[] ExpLut = BuildLut();
    static float[] BuildLut()
    {
        var t = new float[LutN + 2];
        for (int i = 0; i < t.Length; i++) t[i] = MathF.Exp(-i / LutK);
        return t;
    }
    static float Exp(float x)
    {
        if (x >= LutMax) return 0;
        if (x <= 0) return 1;
        float f = x * LutK; int i = (int)f; f -= i;
        return ExpLut[i] + (ExpLut[i + 1] - ExpLut[i]) * f;
    }

    /// <summary>Começa um quadro: área da cena (unidades) × escala (pixels por unidade).</summary>
    public void Begin(float sceneW, float sceneH, float scale)
    {
        int w = Math.Max(16, (int)MathF.Ceiling(sceneW * scale)), h = Math.Max(16, (int)MathF.Ceiling(sceneH * scale));
        Scale = scale;
        if (w != W || h != H)
        {
            W = w; H = h;
            for (int l = 0, f = 1; l < Levels; l++, f *= 2) _lv[l].Alloc((w + f - 1) / f, (h + f - 1) / f);
            _dw = (w + 1) / 2; _dh = (h + 1) / 2;
            _depth = new float[_dw * _dh];
            _anyDepth = false;
        }
#if AIRSTATS
        long t0 = Now();
#endif
        _gpuFrame = Gpu?.Active == true;
        _np = 0;
        if (!_gpuFrame) foreach (var l in _lv) l.Clear();
        if (_anyDepth) Array.Clear(_depth);
        _anyDepth = false;
#if AIRSTATS
        TClear += Ms(t0); _tDraw0 = Now();
#endif
    }

    // ---------------- Profundidade (peças opacas) ----------------

    /// <summary>
    /// Polígono opaco no z-buffer. x, y em pixels da grade fina; w = 1/(distância da câmera) em cada vértice
    /// (linear na tela com perspectiva). Maior w = mais perto.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]   // sem aquecimento: já começa otimizado (sem engasgo no começo)
    public void DepthPoly(ReadOnlySpan<float> x, ReadOnlySpan<float> y, ReadOnlySpan<float> w)
    {
        int n = Math.Min(x.Length, 64);
        if (n < 3) return;
        // Em meia resolução
        Span<float> hx = stackalloc float[n], hy = stackalloc float[n];
        for (int i = 0; i < n; i++) { hx[i] = x[i] * 0.5f; hy[i] = y[i] * 0.5f; }
        // Plano w = A·x + B·y + C pelo triângulo de maior área (polígonos são planos)
        float best = 0; int bj = 1;
        for (int j = 1; j < n - 1; j++)
        {
            float ar = MathF.Abs((hx[j] - hx[0]) * (hy[j + 1] - hy[0]) - (hx[j + 1] - hx[0]) * (hy[j] - hy[0]));
            if (ar > best) { best = ar; bj = j; }
        }
        if (best < 0.02f) return;
        int bk = bj + 1;
        float x1 = hx[bj] - hx[0], y1 = hy[bj] - hy[0], w1 = w[bj] - w[0];
        float x2 = hx[bk] - hx[0], y2 = hy[bk] - hy[0], w2 = w[bk] - w[0];
        float det = x1 * y2 - x2 * y1;
        float A = (w1 * y2 - w2 * y1) / det, B = (x1 * w2 - x2 * w1) / det, C = w[0] - A * hx[0] - B * hy[0];

        float ymin = float.MaxValue, ymax = float.MinValue;
        for (int i = 0; i < n; i++) { ymin = Math.Min(ymin, hy[i]); ymax = Math.Max(ymax, hy[i]); }
        int ry0 = Math.Max(0, (int)MathF.Ceiling(ymin - 0.5f)), ry1 = Math.Min(_dh - 1, (int)MathF.Floor(ymax - 0.5f));
        Span<float> xs = stackalloc float[n];
        for (int ry = ry0; ry <= ry1; ry++)
        {
            float py = ry + 0.5f;
            int m = 0;
            for (int i = 0, j = n - 1; i < n; j = i++)
            {
                float ya = hy[i], yb = hy[j];
                if ((ya > py) == (yb > py)) continue;
                xs[m++] = hx[i] + (py - ya) * (hx[j] - hx[i]) / (yb - ya);
            }
            if (m < 2) continue;
            xs[..m].Sort();
            int row = ry * _dw;
            for (int s = 0; s + 1 < m; s += 2)
            {
                int rx0 = Math.Max(0, (int)MathF.Ceiling(xs[s] - 0.5f)), rx1 = Math.Min(_dw - 1, (int)MathF.Floor(xs[s + 1] - 0.5f));
                float wv = A * (rx0 + 0.5f) + B * py + C;
                for (int rx = rx0; rx <= rx1; rx++, wv += A)
                    if (wv > _depth[row + rx]) _depth[row + rx] = wv;
            }
        }
        _anyDepth = true;
    }

    // ---------------- Primitivas ----------------

    /// <summary>
    /// Borrão redondo (gaussiano): centro (x, y), profundidade w, raio sigma (pixels), cor 0–1 e densidade no centro.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public void Splat(float x, float y, float w, float sigma, float r, float g, float b, float amount)
    {
        if (amount <= 0.0004f || float.IsNaN(x) || float.IsNaN(y) || float.IsNaN(sigma)) return;
        if (_gpuFrame)
        {
            if (sigma < 0.55f) { amount *= sigma * sigma / (0.55f * 0.55f); sigma = 0.55f; }
            Prim(x, y, w, x, y, w, sigma, r, g, b, amount, 0);
            return;
        }
        int l = 0;
        while (sigma > 2.4f && l < Levels - 1) { sigma *= 0.5f; x = (x + 0.5f) * 0.5f - 0.5f; y = (y + 0.5f) * 0.5f - 0.5f; l++; }
        if (sigma < 0.55f) { amount *= sigma * sigma / (0.55f * 0.55f); sigma = 0.55f; }   // pequeno demais: mesma "massa", mais largo
        var L = _lv[l];
        int rad = (int)MathF.Ceiling(sigma * 2.6f);
        int cx = (int)MathF.Round(x), cy = (int)MathF.Round(y);
        int x0 = Math.Max(0, cx - rad), x1 = Math.Min(L.W - 1, cx + rad), y0 = Math.Max(0, cy - rad), y1 = Math.Min(L.H - 1, cy + rad);
        if (x0 > x1 || y0 > y1) return;
        float inv = 1 / (2 * sigma * sigma);
        int nx = x1 - x0 + 1;
        Span<float> wx = stackalloc float[nx];
        Span<int> dcol = stackalloc int[nx];
        for (int i = x0; i <= x1; i++)
        {
            float d = i - x; wx[i - x0] = Exp(d * d * inv);
            dcol[i - x0] = Math.Min(_dw - 1, ((i << l) + ((1 << l) >> 1)) >> 1);
        }
        float lim = w * 1.0015f;
        L.Touch(x0, y0, x1, y1);
#if AIRSTATS
        NSplat++; PxSplat += (long)nx * (y1 - y0 + 1) << (2 * l);
#endif
        var col = new Vector4(amount, amount * r, amount * g, amount * b);
        bool dep = _anyDepth;
        var P = L.P;
        for (int j = y0; j <= y1; j++)
        {
            float dy = j - y, wy = Exp(dy * dy * inv);
            if (wy < 0.004f) continue;
            int row = j * L.W;
            int drow = Math.Min(_dh - 1, ((j << l) + ((1 << l) >> 1)) >> 1) * _dw;
            var cw = col * wy;
            for (int i = x0; i <= x1; i++)
            {
                if (dep && _depth[drow + dcol[i - x0]] > lim) continue;
                P[row + i] += cw * wx[i - x0];
            }
        }
    }

    /// <summary>
    /// Rastro (borrão de movimento ou fio): segmento de (x0,y0) a (x1,y1) com seção gaussiana sigma.
    /// head: 0 = igual nas duas pontas; 1 = some na ponta 0 e fica forte na ponta 1 (cometa).
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public void Streak(float x0, float y0, float w0, float x1, float y1, float w1, float sigma, float r, float g, float b, float amount, float head = 0)
    {
        if (amount <= 0.0004f || float.IsNaN(x0 + y0 + x1 + y1 + sigma)) return;
        if (_gpuFrame)
        {
            if (sigma < 0.5f) { amount *= sigma / 0.5f; sigma = 0.5f; }
            Prim(x0, y0, w0, x1, y1, w1, sigma, r, g, b, amount, head);
            return;
        }
        int l = 0;
        while (sigma > 2.4f && l < Levels - 1)
        {
            sigma *= 0.5f; l++;
            x0 = (x0 + 0.5f) * 0.5f - 0.5f; y0 = (y0 + 0.5f) * 0.5f - 0.5f; x1 = (x1 + 0.5f) * 0.5f - 0.5f; y1 = (y1 + 0.5f) * 0.5f - 0.5f;
        }
        if (sigma < 0.5f) { amount *= sigma / 0.5f; sigma = 0.5f; }
        var L = _lv[l];
        float dx = x1 - x0, dy = y1 - y0, len2 = dx * dx + dy * dy;
        if (len2 < 0.04f)
        {
            // Quase um ponto: vira borrão (volta para a grade fina; o Splat escolhe a grade de novo)
            float f = 1 << l;
            Splat((x1 + 0.5f) * f - 0.5f, (y1 + 0.5f) * f - 0.5f, w1, sigma * f, r, g, b, amount);
            return;
        }
        float rad = sigma * 2.6f;
        int bx0 = Math.Max(0, (int)MathF.Floor(Math.Min(x0, x1) - rad)), bx1 = Math.Min(L.W - 1, (int)MathF.Ceiling(Math.Max(x0, x1) + rad));
        int by0 = Math.Max(0, (int)MathF.Floor(Math.Min(y0, y1) - rad)), by1 = Math.Min(L.H - 1, (int)MathF.Ceiling(Math.Max(y0, y1) + rad));
        if (bx0 > bx1 || by0 > by1) return;
        float inv = 1 / (2 * sigma * sigma), il = 1 / len2, r2 = rad * rad;
        L.Touch(bx0, by0, bx1, by1);
#if AIRSTATS
        NStreak++; PxStreak += (long)(bx1 - bx0 + 1) * (by1 - by0 + 1);
#endif
        var col = new Vector4(amount, amount * r, amount * g, amount * b);
        bool dep = _anyDepth;
        var P = L.P;
        // Em cada linha, só a faixa que o segmento (com a largura) ocupa
        float len = MathF.Sqrt(len2), nxn = -dy / len, nyn = dx / len;
        for (int j = by0; j <= by1; j++)
        {
            int row = j * L.W;
            float py = j - y0;
            int drow = Math.Min(_dh - 1, ((j << l) + ((1 << l) >> 1)) >> 1) * _dw;
            int ia = bx0, ib = bx1;
            if (MathF.Abs(nxn) > 0.2f)
            {
                // |(px, py)·n| <= rad → px entre dois valores
                float c = py * nyn, lo = (-rad - c) / nxn, hi = (rad - c) / nxn;
                if (lo > hi) (lo, hi) = (hi, lo);
                ia = Math.Max(bx0, (int)MathF.Floor(x0 + lo)); ib = Math.Min(bx1, (int)MathF.Ceiling(x0 + hi));
            }
            for (int i = ia; i <= ib; i++)
            {
                float px = i - x0;
                float t = (px * dx + py * dy) * il;
                if (t < 0) t = 0; else if (t > 1) t = 1;
                float ex = px - t * dx, ey = py - t * dy, d2 = ex * ex + ey * ey;
                if (d2 > r2) continue;
                if (dep)
                {
                    float wv = w0 + (w1 - w0) * t;
                    int dc = Math.Min(_dw - 1, ((i << l) + ((1 << l) >> 1)) >> 1);
                    if (_depth[drow + dc] > wv * 1.0015f) continue;
                }
                P[row + i] += col * (Exp(d2 * inv) * (1 - head + head * t));
            }
        }
    }

    // ---------------- Montagem da imagem ----------------

    /// <summary>Ladrilhos de d que um ladrilho de s (uma grade 2× mais grossa) atinge ao ampliar.</summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    static void Footprint(Level s, Level d, int t)
    {
        int sx0 = t % s.TW * T, sy0 = t / s.TW * T;
        int sx1 = Math.Min(s.W, sx0 + T) - 1, sy1 = Math.Min(s.H, sy0 + T) - 1;
        // O pixel i da grossa entra nos pixels 2i−1 .. 2i+2 da fina. As pontas (2i−1 e 2i+2) só recebem
        // da coluna/linha da borda do ladrilho: se a borda está vazia, o ladrilho vizinho da fina não precisa.
        var P = s.P;
        bool le = false, ri = false, to = false, bo = false;
        for (int y = sy0; y <= sy1; y++) { int row = y * s.W; le |= P[row + sx0].X > 0; ri |= P[row + sx1].X > 0; }
        int r0 = sy0 * s.W, r1 = sy1 * s.W;
        for (int x = sx0; x <= sx1; x++) { to |= P[r0 + x].X > 0; bo |= P[r1 + x].X > 0; }
        int x0 = Math.Max(0, 2 * sx0 - (le ? 1 : 0)), x1 = Math.Min(d.W - 1, 2 * sx1 + (ri ? 2 : 1));
        int y0 = Math.Max(0, 2 * sy0 - (to ? 1 : 0)), y1 = Math.Min(d.H - 1, 2 * sy1 + (bo ? 2 : 1));
        if (x0 > x1 || y0 > y1) return;
        for (int ty = y0 / T; ty <= y1 / T; ty++)
            for (int tx = x0 / T; tx <= x1 / T; tx++) d.AddPending(ty * d.TW + tx);
    }

    /// <summary>
    /// Ampliação 2× (bilinear, pesos fixos ¼ e ¾) da grade s no ladrilho 8×8 da grade fina que começa em
    /// (x0, y0): o[v·8 + u]. Usa 6×6 pixels da grossa. Devolve false se eles estão todos vazios.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    static bool UpBlock(Level s, int x0, int y0, Vector4[] o)
    {
        int c0 = (x0 >> 1) - 1, rr0 = (y0 >> 1) - 1, sw = s.W - 1, sh = s.H - 1;
        int k0 = Math.Clamp(c0, 0, sw), k1 = Math.Clamp(c0 + 1, 0, sw), k2 = Math.Clamp(c0 + 2, 0, sw),
            k3 = Math.Clamp(c0 + 3, 0, sw), k4 = Math.Clamp(c0 + 4, 0, sw), k5 = Math.Clamp(c0 + 5, 0, sw);
        var P = s.P;
        float any = 0;
        // Na horizontal: 6 linhas da grossa × 8 colunas da fina (em o[64..111])
        for (int r = 0; r < 6; r++)
        {
            int row = Math.Clamp(rr0 + r, 0, sh) * s.W;
            Vector4 a0 = P[row + k0], a1 = P[row + k1], a2 = P[row + k2], a3 = P[row + k3], a4 = P[row + k4], a5 = P[row + k5];
            any += a0.X + a1.X + a2.X + a3.X + a4.X + a5.X;
            int h = 64 + r * 8;
            o[h] = a0 * 0.25f + a1 * 0.75f;
            o[h + 1] = a1 * 0.75f + a2 * 0.25f;
            o[h + 2] = a1 * 0.25f + a2 * 0.75f;
            o[h + 3] = a2 * 0.75f + a3 * 0.25f;
            o[h + 4] = a2 * 0.25f + a3 * 0.75f;
            o[h + 5] = a3 * 0.75f + a4 * 0.25f;
            o[h + 6] = a3 * 0.25f + a4 * 0.75f;
            o[h + 7] = a4 * 0.75f + a5 * 0.25f;
        }
        if (any <= 0) return false;
        // Na vertical
        for (int u = 0; u < 8; u++)
        {
            Vector4 b0 = o[64 + u], b1 = o[72 + u], b2 = o[80 + u], b3 = o[88 + u], b4 = o[96 + u], b5 = o[104 + u];
            o[u] = b0 * 0.25f + b1 * 0.75f;
            o[8 + u] = b1 * 0.75f + b2 * 0.25f;
            o[16 + u] = b1 * 0.25f + b2 * 0.75f;
            o[24 + u] = b2 * 0.75f + b3 * 0.25f;
            o[32 + u] = b2 * 0.25f + b3 * 0.75f;
            o[40 + u] = b3 * 0.75f + b4 * 0.25f;
            o[48 + u] = b3 * 0.25f + b4 * 0.75f;
            o[56 + u] = b4 * 0.75f + b5 * 0.25f;
        }
        return true;
    }

    // Rascunho de cada linha (thread) que pinta: 64 do ladrilho + 48 da passada horizontal
    Vector4[][] _blk = Array.Empty<Vector4[]>();
    Vector4[] Blk(int p)
    {
        if (_blk.Length <= p)
        {
            var a = new Vector4[Math.Max(p + 1, 8)][];
            for (int i = 0; i < a.Length; i++) a[i] = i < _blk.Length ? _blk[i] : new Vector4[112];
            _blk = a;
        }
        return _blk[p];
    }

    /// <summary>Soma a grade s (ampliada 2×) na grade d, só nos ladrilhos que ela atinge.</summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    void UpsampleAdd(Level s, Level d)
    {
        if (s.N == 0) return;
        d.PN = 0;
        for (int k = 0; k < s.N; k++) Footprint(s, d, s.List[k]);
        var o = Blk(0);
        var P = d.P;
        for (int k = 0; k < d.PN; k++)
        {
            int t = d.PList[k];
            d.Pend[t] = 0;
            int x0 = t % d.TW * T, y0 = t / d.TW * T, x1 = Math.Min(d.W, x0 + T), y1 = Math.Min(d.H, y0 + T);
            if (!UpBlock(s, x0, y0, o)) continue;
            for (int y = y0; y < y1; y++)
            {
                int row = y * d.W, ob = (y - y0) * 8 - x0;
                for (int x = x0; x < x1; x++) P[row + x] += o[ob + x];
            }
            if (d.Mark[t] == 0) { d.Mark[t] = 1; d.List[d.N++] = t; }
        }
        d.PN = 0;
    }

    int[] _final = Array.Empty<int>();
    int _nFinal;

    /// <summary>
    /// Junta as grades e escreve os pixels. gain: quanto a densidade cobre (alfa = 1 − e^(−gain·D));
    /// white: o quanto o ar muito denso "estoura" para branco (luz). Devolve false se não há nada para desenhar.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public bool Resolve(AirImage img, float gain, float white)
    {
        if (_gpuFrame)
        {
            if (_np == 0) return false;
            try
            {
                if (Gpu!.Render(new AirGpuFrame(W, H, Scale, _prims, _np, _depth, _dw, _dh, _anyDepth, gain, white), img)) return true;
            }
            catch (Exception) { }
            return false;   // falhou: o próximo quadro já volta para o processador (Gpu.Active = false)
        }
#if AIRSTATS
        TDraw += Ms(_tDraw0);
        long t0 = Now();
#endif
        for (int l = Levels - 1; l >= 2; l--) UpsampleAdd(_lv[l], _lv[l - 1]);
#if AIRSTATS
        TUp += Ms(t0); t0 = Now();
#endif
        var L0 = _lv[0]; var L1 = _lv[1];
        int nt = L0.TW * L0.TH;
        if (img.W != W || img.H != H || img.Px.Length != W * H || img.TileW != L0.TW || img.TileH != L0.TH)
        {
            img.W = W; img.H = H; img.Px = new int[W * H];
            img.TileCur = new byte[nt]; img.Tiles = new int[nt]; img.NTiles = 0;
            img.TileW = L0.TW; img.TileH = L0.TH;
            img.NativeVersion = -1;
        }
        if (_final.Length < nt) _final = new int[nt];
        // Ladrilhos a pintar: os da grade fina + os que a grade de baixo (ampliada) atinge
        L0.PN = 0;
        for (int k = 0; k < L0.N; k++) L0.AddPending(L0.List[k]);
        for (int k = 0; k < L1.N; k++) Footprint(L1, L0, L1.List[k]);
        int n = L0.PN;
        var cur = img.TileCur;
        for (int k = 0; k < n; k++)
        {
            int t = L0.PList[k];
            L0.Pend[t] = 0;
            _final[k] = t;
            cur[t] = 1;
        }
        L0.PN = 0;
        _nFinal = n;

        int dx0 = int.MaxValue, dy0 = int.MaxValue, dx1 = 0, dy1 = 0;
        int tw = L0.TW;
        // Apaga o que esta imagem tinha e não será pintado de novo agora
        var px = img.Px;
        for (int k = 0; k < img.NTiles; k++)
        {
            int t = img.Tiles[k];
            int x0 = t % tw * T, y0 = t / tw * T;
            Grow(x0, y0);
            if (cur[t] != 0) continue;
            int w = Math.Min(T, W - x0), y1 = Math.Min(H, y0 + T);
            for (int y = y0; y < y1; y++) Array.Clear(px, y * W + x0, w);
        }
        img.NTiles = 0;
        int cx0 = int.MaxValue, cy0 = int.MaxValue, cx1 = 0, cy1 = 0;
        for (int k = 0; k < n; k++)
        {
            int t = _final[k];
            cur[t] = 0;
            img.Tiles[img.NTiles++] = t;
            int x0 = t % tw * T, y0 = t / tw * T;
            Grow(x0, y0);
            if (x0 < cx0) cx0 = x0;
            if (y0 < cy0) cy0 = y0;
            if (x0 + T > cx1) cx1 = Math.Min(W, x0 + T);
            if (y0 + T > cy1) cy1 = Math.Min(H, y0 + T);
        }
        img.Version++;
        img.Scale = Scale;
        if (dx1 > dx0 && dy1 > dy0) { img.DX0 = dx0; img.DY0 = dy0; img.DX1 = dx1; img.DY1 = dy1; }
        else { img.DX0 = img.DY0 = img.DX1 = img.DY1 = 0; }
        if (cx1 > cx0 && cy1 > cy0) { img.CX0 = cx0; img.CY0 = cy0; img.CX1 = cx1; img.CY1 = cy1; }
        else { img.CX0 = img.CY0 = img.CX1 = img.CY1 = 0; }
#if AIRSTATS
        TClear += Ms(t0); t0 = Now(); NTiles += n;
#endif
        L0.Zeroed = true;            // pintar zera a grade fina (os ladrilhos dela estão todos na lista)
        if (n == 0) return false;
        int parts = Math.Clamp(Threads, 1, 8);
        if (parts > 1 && n > 48)
        {
            for (int p = 0; p < parts; p++) Blk(p);
            Parallel.For(0, parts, p => { var o = _blk[p]; for (int k = p; k < _nFinal; k += parts) ResolveTile(img, _final[k], gain, white, o); });
        }
        else
        {
            var o = Blk(0);
            for (int k = 0; k < n; k++) ResolveTile(img, _final[k], gain, white, o);
        }
#if AIRSTATS
        TRes += Ms(t0);
#endif
        return true;

        void Grow(int x0, int y0)
        {
            if (x0 < dx0) dx0 = x0;
            if (y0 < dy0) dy0 = y0;
            if (x0 + T > dx1) dx1 = Math.Min(W, x0 + T);
            if (y0 + T > dy1) dy1 = Math.Min(H, y0 + T);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    void ResolveTile(AirImage img, int t, float gain, float white, Vector4[] up)
    {
        var L0 = _lv[0]; var L1 = _lv[1];
        int x0 = t % L0.TW * T, y0 = t / L0.TW * T, x1 = Math.Min(W, x0 + T), y1 = Math.Min(H, y0 + T);
        bool hasUp = L1.N > 0 && UpBlock(L1, x0, y0, up);
        bool pre = img.Premultiplied;
        int sr = img.SwapRB ? 0 : 16, sb = img.SwapRB ? 16 : 0;
        var px = img.Px;
        var P = L0.P;
        float gk = gain * LutK, wk = white * LutK;
        var one = Vector4.One;
        for (int y = y0; y < y1; y++)
        {
            int row = y * W, ub = (y - y0) * 8 - x0;
            for (int x = x0; x < x1; x++)
            {
                var v = P[row + x];
                P[row + x] = default;
                if (hasUp) v += up[ub + x];
                float d = v.X;
                if (d < 0.002f) { px[row + x] = 0; continue; }
                float a = 1 - ExpK(d * gk);
                if (a < 0.004f) { px[row + x] = 0; continue; }
                var c = new Vector4(v.Y, v.Z, v.W, 0) * (1 / d);
                if (wk > 0) c += (one - c) * (1 - ExpK(d * wk));
                c = Vector4.Min(c, one) * (pre ? a * 255 : 255);
                px[row + x] = (int)(a * 255 + 0.5f) << 24 | (int)(c.X + 0.5f) << sr | (int)(c.Y + 0.5f) << 8 | (int)(c.Z + 0.5f) << sb;
            }
        }
    }

    /// <summary>e^(−x/LutK) pela tabela (x já multiplicado por LutK, x ≥ 0).</summary>
    static float ExpK(float f)
    {
        if (f >= LutN) return 0;
        int i = (int)f; f -= i;
        float a = ExpLut[i];
        return a + (ExpLut[i + 1] - a) * f;
    }
}
