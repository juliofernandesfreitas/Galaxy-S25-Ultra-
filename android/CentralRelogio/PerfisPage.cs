using Android.Animation;
using Android.Content;
using Android.Graphics;
using Android.Views;
using Android.Views.Animations;
using AColor = Android.Graphics.Color;

namespace CentralRelogio;

/// <summary>
/// Tela 2, perfis: um carrossel vertical de cartões, um perfil por tela. Arrastar para cima ou para baixo (ou girar a coroa)
/// puxa o próximo cartão e ele encaixa no meio; o do centro fica em escala 1,0 e opacidade 1,0 e os vizinhos encolhem até
/// 0,85 e 0,4. Cada cartão tem a própria cor, um ícone desenhado, o nome, uma linha de explicação, o botão ATIVAR/ATIVO e a
/// pílula de duração (toque alterna Permanente → 15 → 30 → 60 min). Ativar dá um pulso na borda e uma vibração.
/// Os cartões são os perfis que o PC tem (BIOS (auto) primeiro); a cor e o ícone vêm do nome do perfil.
/// </summary>
sealed class PerfisPage(Context ctx, HudState st) : RoundPage(ctx, st)
{
    readonly int _slop = ViewConfiguration.Get(ctx)!.ScaledTouchSlop;
    readonly RectF _r = new();
    readonly Android.Graphics.Path _clip = new(), _path = new();
    float _pos, _lastY, _pulse = -1;
    bool _drag, _init, _moving;
    int _names, _snapGen, _tickIdx, _pulseIdx = -1;
    float[] _act = Array.Empty<float>();
    ValueAnimator? _anim, _pulseAnim;
    VelocityTracker? _vt;

    // Medidas (frações da largura w), em torno do centro do cartão.
    const float CardW = 0.78f, CardH = 0.71f, CardR = 0.17f, Pitch = 0.80f;
    const float IconY = -0.255f, TitleY = -0.105f, SubY = -0.05f;
    const float BtnTop = -0.01f, BtnBot = 0.15f, BtnHalf = 0.33f;
    const float PillTop = 0.185f, PillBot = 0.29f, PillHalf = 0.25f;

    // ---------- Identidade de cada perfil ----------

    enum Kind { Bios, Silent, Balanced, Perf, Game, Ai, Other }

    static Kind KindOf(string name)
    {
        string n = name.Trim().ToLowerInvariant();
        if (n.StartsWith("bios")) return Kind.Bios;
        if (n.StartsWith("silenc")) return Kind.Silent;
        if (n.StartsWith("equilibr")) return Kind.Balanced;
        if (n.StartsWith("desempenho")) return Kind.Perf;
        if (n == "ia" || n.StartsWith("ia ") || n.StartsWith("ia·") || n.StartsWith("ia•")) return Kind.Ai;
        if (n.Contains("game") || n.Contains("jogo")) return Kind.Game;
        return Kind.Other;
    }

    // Nunca rosa, roxo nem magenta: a IA usa verde-limão neon.
    static readonly AColor Emerald = AColor.ParseColor("#19E68C"), Cyan = AColor.ParseColor("#5CE0F2"),
        Electric = AColor.ParseColor("#3D7BFF"), Amber = AColor.ParseColor("#FFB327"),
        Orange = AColor.ParseColor("#FF6B1A"), Lime = AColor.ParseColor("#B8F53A");

    static AColor ColorOf(Kind k) => k switch
    {
        Kind.Bios => Emerald, Kind.Silent => Cyan, Kind.Balanced => Electric, Kind.Perf => Amber,
        Kind.Game => Orange, Kind.Ai => Lime, _ => Pal.Accent,
    };

    static string SubOf(Kind k) => k switch
    {
        Kind.Bios => "Curva nativa da placa‑mãe",
        Kind.Silent => "Mínimo ruído • Uso leve",
        Kind.Balanced => "Fluxo moderado • Dia a dia",
        Kind.Perf => "Resfriamento intenso",
        Kind.Game => "Exaustão máxima em jogos",
        Kind.Ai => "Ajuste dinâmico inteligente",
        _ => "Perfil do PC",
    };

    static AColor Argb(AColor c, float a) => AColor.Argb((int)Math.Clamp(a, 0, 255), c.R, c.G, c.B);
    static AColor Mix(AColor a, AColor b, float t) => AColor.Rgb((int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));

    // ---------- Posição, coroa e arrasto ----------

    float Pitch_(float w) => w * Pitch;

    void Fit()
    {
        int n = St.Names.Count;
        if (_act.Length != n) _act = new float[n];
        if (!_init || _names != n)
        {
            _pos = Math.Clamp(St.Current, 0, Math.Max(0, n - 1));
            for (int i = 0; i < n; i++) _act[i] = i == St.Shown ? 1 : 0;
            _init = true; _names = n; _tickIdx = (int)Math.Round(_pos);
        }
    }

    float Max => Math.Max(0, St.Names.Count - 1);

    void SnapTo(int idx)
    {
        idx = Math.Clamp(idx, 0, (int)Max);
        _anim?.Cancel();
        var a = ValueAnimator.OfFloat(_pos, idx)!;
        a.SetDuration(240);
        a.SetInterpolator(new DecelerateInterpolator(1.6f));
        a.Update += (_, _) => { _pos = (float)a.AnimatedValue!; Invalidate(); };
        a.AnimationEnd += (_, _) => { if (idx != _tickIdx) { _tickIdx = idx; Hud.Haptic(this); } };
        _anim = a;
        a.Start();
    }

    /// <summary>A coroa puxa os cartões: units em unidades de giro (horário = próximo cartão), e encaixa quando para.</summary>
    public void CrownScroll(float units)
    {
        Fit();
        _anim?.Cancel();
        _pos = Math.Clamp(_pos + units * 0.55f, -0.15f, Max + 0.15f);
        int idx = (int)Math.Round(Math.Clamp(_pos, 0, Max));
        if (idx != _tickIdx) { _tickIdx = idx; Hud.Haptic(this); }
        Invalidate();
        int g = ++_snapGen;
        PostDelayed(() => { if (g == _snapGen && !_drag) SnapTo((int)Math.Round(_pos)); }, 180);
    }

    public override bool OnTouchEvent(MotionEvent? e)
    {
        if (e != null)
        {
            Fit();
            switch (e.Action)
            {
                case MotionEventActions.Down:
                    _anim?.Cancel(); _snapGen++;
                    _lastY = e.GetY(); _drag = false;
                    _vt?.Recycle(); _vt = VelocityTracker.Obtain();
                    _vt!.AddMovement(e);
                    break;
                case MotionEventActions.Move:
                    _vt?.AddMovement(e);
                    float dy = e.GetY() - _lastY;
                    if (_drag || Math.Abs(dy) > _slop)
                    {
                        _drag = true;
                        _pos = Math.Clamp(_pos - dy / Pitch_(Width), -0.15f, Max + 0.15f);
                        _lastY = e.GetY();
                        Invalidate();
                    }
                    break;
                case MotionEventActions.Up:
                case MotionEventActions.Cancel:
                    if (_drag)
                    {
                        _vt?.AddMovement(e);
                        float cps = 0;
                        if (_vt != null) { _vt.ComputeCurrentVelocity(1000); cps = _vt.YVelocity / Pitch_(Width); }
                        int target = (int)Math.Round(_pos - cps * 0.12f);
                        int from = (int)Math.Round(_pos);
                        SnapTo(Math.Clamp(target, from - 1, from + 1));
                        _drag = false;
                    }
                    _vt?.Recycle(); _vt = null;
                    break;
            }
        }
        return base.OnTouchEvent(e);
    }

    // ---------- Toques nos controles do cartão ----------

    static RectF Abs(float c, float w, float top, float bot, float half, float pad) =>
        new(c - half * w - pad, c + top * w - pad, c + half * w + pad, c + bot * w + pad);

    protected override void OnTap(float x, float y)
    {
        Fit();
        if (St.Names.Count == 0 || Math.Abs(_pos - Math.Round(_pos)) > 0.08f) return;
        float w = Width, c = w / 2f, pad = w * 0.02f;
        int idx = (int)Math.Round(_pos);
        if (Abs(c, w, BtnTop, BtnBot, BtnHalf, pad).Contains(x, y))
        {
            if (idx == St.Shown)
            {
                if (TimerRunning) { Hud.Haptic(this); St.KeepProfile?.Invoke(); }
                return;
            }
            Hud.Haptic(this, true);
            Pulse(idx);
            St.PickProfile?.Invoke(idx);
        }
        else if (Abs(c, w, PillTop, PillBot, PillHalf, pad).Contains(x, y))
        {
            Hud.Haptic(this);
            St.PickDuration?.Invoke(NextDuration(St.Duration));
        }
    }

    static int NextDuration(int d) => d switch { 0 => 15, 15 => 30, 30 => 60, _ => 0 };

    bool TimerRunning => St.TimerAt > 0 && St.TimerPrev != null;

    void Pulse(int idx)
    {
        _pulseAnim?.Cancel();
        _pulseIdx = idx;
        var a = ValueAnimator.OfFloat(0f, 1f)!;
        a.SetDuration(520);
        a.SetInterpolator(new DecelerateInterpolator());
        a.Update += (_, _) => { _pulse = (float)a.AnimatedValue!; Invalidate(); };
        a.AnimationEnd += (_, _) => { _pulse = -1; _pulseIdx = -1; Invalidate(); };
        _pulseAnim = a;
        a.Start();
    }

    // ---------- Desenho ----------

    protected override void OnDraw(Canvas canvas)
    {
        Fit();
        float w = Width, c = w / 2f;
        canvas.DrawColor(Pal.Black);
        int n = St.Names.Count;
        if (n == 0) return;

        _moving = false;
        for (int i = 0; i < n; i++) _act[i] = Ease(_act[i], i == St.Shown ? 1f : 0f, ref _moving);

        int cur = (int)Math.Round(Math.Clamp(_pos, 0, Max));
        var headCol = ColorOf(KindOf(St.Names[cur]));
        Hud.Line(canvas, $"PERFIS ({cur + 1}/{n})", c, w * 0.088f, w * 0.038f, Argb(headCol, 230), Pal.Body, w * 0.5f, bold: true);

        int lo = Math.Max(0, (int)Math.Floor(_pos) - 1), hi = Math.Min(n - 1, (int)Math.Ceiling(_pos) + 1);
        // Vizinhos primeiro, o cartão do centro por cima.
        foreach (int i in Enumerable.Range(lo, hi - lo + 1).OrderByDescending(i => Math.Abs(i - _pos)))
        {
            float d = i - _pos, ad = Math.Min(1f, Math.Abs(d));
            float scale = 1f - 0.15f * ad, alpha = 1f - 0.6f * ad;
            canvas.Save();
            canvas.Translate(c, c + d * Pitch_(w));
            canvas.Scale(scale, scale);
            DrawCard(canvas, i, w, alpha);
            canvas.Restore();
        }
        if (_moving) PostInvalidateOnAnimation();
    }

    void DrawCard(Canvas canvas, int i, float w, float alpha)
    {
        string name = St.Names[i];
        var kind = KindOf(name);
        var col = ColorOf(kind);
        float act = _act[i];
        float cw = w * CardW, ch = w * CardH, rad = w * CardR;
        _r.Set(-cw / 2, -ch / 2, cw / 2, ch / 2);
        float A = 255 * alpha;

        // Fundo escuro profundo, com um brilho radial da cor do perfil atrás do ícone.
        P.SetStyle(Paint.Style.Fill);
        P.Color = Argb(Mix(AColor.Black, col, 0.07f + 0.05f * act), A);
        canvas.DrawRoundRect(_r, rad, rad, P);
        _clip.Reset();
        _clip.AddRoundRect(_r, rad, rad, Android.Graphics.Path.Direction.Cw!);
        canvas.Save();
        canvas.ClipPath(_clip);
        P.SetShader(new RadialGradient(0, w * IconY, cw * 0.68f, Argb(col, A * (0.30f + 0.22f * act)), Argb(col, 0), Shader.TileMode.Clamp!));
        canvas.DrawRect(_r, P);
        P.SetShader(null);
        canvas.Restore();

        // Borda: fina e discreta; luminosa no perfil que está ativo no PC.
        P.SetStyle(Paint.Style.Stroke);
        if (act > 0.02f)
        {
            P.StrokeWidth = w * 0.032f;
            P.Color = Argb(col, A * 0.16f * act);
            canvas.DrawRoundRect(_r, rad, rad, P);
        }
        P.StrokeWidth = w * (0.005f + 0.007f * act);
        P.Color = Argb(Mix(col, AColor.Black, 0.45f * (1 - act)), A * (0.55f + 0.45f * act));
        canvas.DrawRoundRect(_r, rad, rad, P);
        if (_pulseIdx == i && _pulse >= 0)
        {
            float grow = w * 0.055f * _pulse;
            _r.Set(-cw / 2 - grow, -ch / 2 - grow, cw / 2 + grow, ch / 2 + grow);
            P.StrokeWidth = w * 0.012f;
            P.Color = Argb(col, A * (1 - _pulse) * 0.9f);
            canvas.DrawRoundRect(_r, rad + grow, rad + grow, P);
        }

        // Ícone grande dentro de um disco da cor do perfil.
        float iy = w * IconY, dd = w * 0.13f;
        P.SetStyle(Paint.Style.Fill);
        P.Color = Argb(col, A * 0.16f);
        canvas.DrawCircle(0, iy, dd * 0.68f, P);
        DrawIcon(canvas, kind, 0, iy, dd, Argb(col, A), w);

        // Nome e uma linha de explicação (com contagem quando há tempo marcado).
        float tw = cw - w * 0.1f;
        Hud.Line(canvas, name, 0, w * (TitleY + 0.026f), w * 0.07f, Argb(Pal.Text, A), Pal.Body, tw, bold: true);
        bool timer = i == St.Shown && TimerRunning;
        if (timer)
        {
            long left = Math.Max(0, St.TimerAt - Java.Lang.JavaSystem.CurrentTimeMillis()) / 1000;
            Hud.Line(canvas, $"Volta a {St.TimerPrev} em {PcStore.Clock((int)left)}", 0, w * (SubY + 0.03f), w * 0.04f, Argb(Pal.Warn, A), Pal.Body, tw);
        }
        else Hud.Line(canvas, SubOf(kind), 0, w * (SubY + 0.03f), w * 0.04f, Argb(Pal.Sub, A), Pal.Body, tw);

        // Botão principal: ATIVAR (cheio) ou ATIVO (contorno, com ✓).
        _r.Set(-w * BtnHalf, w * BtnTop, w * BtnHalf, w * BtnBot);
        float br = _r.Height() / 2f;
        P.SetStyle(Paint.Style.Fill);
        P.Color = Argb(col, A * (1f - 0.78f * act));
        canvas.DrawRoundRect(_r, br, br, P);
        if (act > 0.02f)
        {
            P.SetStyle(Paint.Style.Stroke);
            P.StrokeWidth = w * 0.007f;
            P.Color = Argb(col, A * act);
            canvas.DrawRoundRect(_r, br, br, P);
        }
        var bt = Argb(Mix(AColor.Black, col, act), A);
        string label = act > 0.5f ? "ATIVO" : "ATIVAR";
        float bs = w * 0.062f, bw = Hud.Measure(label, bs, Pal.Body);
        float chk = act > 0.5f ? w * 0.05f : 0, bx = -(bw + chk) / 2f + chk;
        if (chk > 0) Check(canvas, bx - chk * 0.9f, w * (BtnTop + BtnBot) / 2f, chk, bt, w);
        Hud.Line(canvas, label, bx + bw / 2f, w * (BtnTop + BtnBot) / 2f + bs * 0.34f, bs, bt, Pal.Body, _r.Width() - w * 0.1f, bold: true);

        // Pílula de duração.
        _r.Set(-w * PillHalf, w * PillTop, w * PillHalf, w * PillBot);
        float pr = _r.Height() / 2f;
        P.SetStyle(Paint.Style.Fill);
        P.Color = Argb(Pal.Track, A);
        canvas.DrawRoundRect(_r, pr, pr, P);
        P.SetStyle(Paint.Style.Stroke);
        P.StrokeWidth = w * 0.005f;
        P.Color = Argb(Mix(col, AColor.Black, 0.35f), A * 0.9f);
        canvas.DrawRoundRect(_r, pr, pr, P);
        int dur = St.Duration;
        string text = dur == 0 ? "Permanente" : dur + " min";
        float ts = w * 0.045f, iw = w * 0.05f, gap = w * 0.014f;
        float textW = Math.Min(Hud.Measure(text, ts, Pal.Body), _r.Width() - iw - w * 0.1f), x0 = -(iw + gap + textW) / 2f;
        float py = w * (PillTop + PillBot) / 2f;
        var pc = Argb(dur == 0 ? Pal.Sub : col, A);
        if (dur == 0) Infinity(canvas, x0 + iw / 2f, py, iw, pc, w); else TimerIcon(canvas, x0 + iw / 2f, py, iw, pc, w);
        Hud.Line(canvas, text, x0 + iw + gap + textW / 2f, py + ts * 0.34f, ts, Argb(Pal.Text, A), Pal.Body, textW + 2, bold: dur != 0);
    }

    // ---------- Ícones desenhados (traço, pontas redondas) ----------

    void Stroke(float w, AColor col)
    {
        P.SetStyle(Paint.Style.Stroke);
        P.StrokeCap = Paint.Cap.Round;
        P.StrokeJoin = Paint.Join.Round;
        P.StrokeWidth = w * 0.0105f;
        P.Color = col;
    }

    void DrawIcon(Canvas cv, Kind k, float cx, float cy, float d, AColor col, float w)
    {
        Stroke(w, col);
        switch (k)
        {
            case Kind.Bios: // chip
                _r.Set(cx - d * 0.29f, cy - d * 0.29f, cx + d * 0.29f, cy + d * 0.29f);
                cv.DrawRoundRect(_r, d * 0.07f, d * 0.07f, P);
                cv.DrawRect(cx - d * 0.12f, cy - d * 0.12f, cx + d * 0.12f, cy + d * 0.12f, P);
                for (int s = -1; s <= 1; s += 2)
                    for (int q = -1; q <= 1; q++)
                    {
                        cv.DrawLine(cx + q * d * 0.17f, cy + s * d * 0.29f, cx + q * d * 0.17f, cy + s * d * 0.44f, P);
                        cv.DrawLine(cx + s * d * 0.29f, cy + q * d * 0.17f, cx + s * d * 0.44f, cy + q * d * 0.17f, P);
                    }
                break;
            case Kind.Silent: // folha
                _path.Reset();
                _path.MoveTo(cx - d * 0.34f, cy + d * 0.36f);
                _path.CubicTo(cx - d * 0.46f, cy - d * 0.2f, cx + d * 0.02f, cy - d * 0.42f, cx + d * 0.4f, cy - d * 0.38f);
                _path.CubicTo(cx + d * 0.44f, cy + d * 0.08f, cx + d * 0.1f, cy + d * 0.42f, cx - d * 0.34f, cy + d * 0.36f);
                _path.Close();
                cv.DrawPath(_path, P);
                cv.DrawLine(cx - d * 0.34f, cy + d * 0.36f, cx + d * 0.12f, cy - d * 0.1f, P);
                break;
            case Kind.Balanced: // ajustes
                float[] ys = { -0.27f, 0f, 0.27f }, xs = { -0.14f, 0.16f, -0.04f };
                for (int s = 0; s < 3; s++)
                {
                    cv.DrawLine(cx - d * 0.42f, cy + ys[s] * d, cx + d * 0.42f, cy + ys[s] * d, P);
                    P.SetStyle(Paint.Style.Fill); P.Color = Pal.Black;
                    cv.DrawCircle(cx + xs[s] * d, cy + ys[s] * d, d * 0.095f, P);
                    Stroke(w, col);
                    cv.DrawCircle(cx + xs[s] * d, cy + ys[s] * d, d * 0.095f, P);
                }
                break;
            case Kind.Perf: // velocímetro
                _r.Set(cx - d * 0.42f, cy - d * 0.42f, cx + d * 0.42f, cy + d * 0.42f);
                cv.DrawArc(_r, 150, 240, false, P);
                cv.DrawLine(cx, cy + d * 0.04f, cx + d * 0.22f, cy - d * 0.2f, P);
                P.SetStyle(Paint.Style.Fill);
                cv.DrawCircle(cx, cy + d * 0.04f, d * 0.06f, P);
                break;
            case Kind.Game: // controle
                _r.Set(cx - d * 0.44f, cy - d * 0.24f, cx + d * 0.44f, cy + d * 0.26f);
                cv.DrawRoundRect(_r, d * 0.22f, d * 0.22f, P);
                cv.DrawLine(cx - d * 0.26f, cy, cx - d * 0.1f, cy, P);
                cv.DrawLine(cx - d * 0.18f, cy - d * 0.08f, cx - d * 0.18f, cy + d * 0.08f, P);
                P.SetStyle(Paint.Style.Fill);
                cv.DrawCircle(cx + d * 0.14f, cy - d * 0.04f, d * 0.04f, P);
                cv.DrawCircle(cx + d * 0.26f, cy + d * 0.06f, d * 0.04f, P);
                break;
            case Kind.Ai: // brilho
                Spark(cv, cx - d * 0.06f, cy + d * 0.05f, d * 0.4f);
                Spark(cv, cx + d * 0.3f, cy - d * 0.3f, d * 0.15f);
                break;
            default: // perfil comum: ventoinha de três pás
                cv.DrawCircle(cx, cy, d * 0.07f, P);
                for (int s = 0; s < 3; s++)
                {
                    float a = (float)(s * 2 * Math.PI / 3 - Math.PI / 2);
                    float ex = cx + (float)Math.Cos(a) * d * 0.4f, ey = cy + (float)Math.Sin(a) * d * 0.4f;
                    float ox = (float)Math.Cos(a + 1.1) * d * 0.22f, oy = (float)Math.Sin(a + 1.1) * d * 0.22f;
                    _path.Reset();
                    _path.MoveTo(cx + (float)Math.Cos(a) * d * 0.1f, cy + (float)Math.Sin(a) * d * 0.1f);
                    _path.QuadTo(cx + (float)Math.Cos(a) * d * 0.3f + ox, cy + (float)Math.Sin(a) * d * 0.3f + oy, ex, ey);
                    cv.DrawPath(_path, P);
                }
                break;
        }
    }

    /// <summary>Estrela de quatro pontas.</summary>
    void Spark(Canvas cv, float cx, float cy, float r)
    {
        _path.Reset();
        float k = r * 0.22f;
        _path.MoveTo(cx, cy - r);
        _path.QuadTo(cx + k, cy - k, cx + r, cy);
        _path.QuadTo(cx + k, cy + k, cx, cy + r);
        _path.QuadTo(cx - k, cy + k, cx - r, cy);
        _path.QuadTo(cx - k, cy - k, cx, cy - r);
        _path.Close();
        cv.DrawPath(_path, P);
    }

    void Check(Canvas cv, float cx, float cy, float d, AColor col, float w)
    {
        Stroke(w, col);
        P.StrokeWidth = w * 0.011f;
        _path.Reset();
        _path.MoveTo(cx - d * 0.34f, cy);
        _path.LineTo(cx - d * 0.06f, cy + d * 0.28f);
        _path.LineTo(cx + d * 0.38f, cy - d * 0.26f);
        cv.DrawPath(_path, P);
    }

    /// <summary>Relógio de contagem: círculo com o ponteiro e o botão de cima.</summary>
    void TimerIcon(Canvas canvas, float cx, float cy, float d, AColor col, float w)
    {
        Stroke(w, col);
        P.StrokeWidth = w * 0.0075f;
        float r = d * 0.4f, y = cy + d * 0.07f;
        canvas.DrawCircle(cx, y, r, P);
        canvas.DrawLine(cx, y, cx, y - r * 0.62f, P);
        canvas.DrawLine(cx, y, cx + r * 0.42f, y + r * 0.2f, P);
        canvas.DrawLine(cx - d * 0.12f, cy - d * 0.5f, cx + d * 0.12f, cy - d * 0.5f, P);
    }

    /// <summary>Infinito (sem limite de tempo): duas voltas ligadas no meio.</summary>
    void Infinity(Canvas canvas, float cx, float cy, float d, AColor col, float w)
    {
        float a = d * 0.5f, h = d * 0.26f;
        _path.Reset();
        _path.MoveTo(cx, cy);
        _path.CubicTo(cx + a * 0.35f, cy - h * 1.9f, cx + a, cy - h * 1.9f, cx + a, cy);
        _path.CubicTo(cx + a, cy + h * 1.9f, cx + a * 0.35f, cy + h * 1.9f, cx, cy);
        _path.CubicTo(cx - a * 0.35f, cy - h * 1.9f, cx - a, cy - h * 1.9f, cx - a, cy);
        _path.CubicTo(cx - a, cy + h * 1.9f, cx - a * 0.35f, cy + h * 1.9f, cx, cy);
        Stroke(w, col);
        P.StrokeWidth = w * 0.0075f;
        canvas.DrawPath(_path, P);
    }
}
