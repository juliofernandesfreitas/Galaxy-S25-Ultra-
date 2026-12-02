using Android.Content;
using Android.Graphics;
using Android.Views;
using AColor = Android.Graphics.Color;

namespace CentralRelogio;

/// <summary>
/// Tela 2, perfis: uma lista de pílulas largas (BIOS (auto) e os perfis do PC) que rola com o dedo e com a coroa, e embaixo
/// o seletor de duração (Permanente, 15, 30 e 60 min) com ícones desenhados no Canvas. Cada item acompanha a curva da tela
/// (a largura segue a corda do círculo e a borda de cima e de baixo some devagar). O perfil ativo tem contorno forte e
/// preenchimento suave; com duração, o relógio troca agora e volta ao perfil de antes quando o tempo acaba.
/// </summary>
sealed class PerfisPage(Context ctx, HudState st) : RoundPage(ctx, st)
{
    readonly int _slop = ViewConfiguration.Get(ctx)!.ScaledTouchSlop;
    readonly RectF _r = new();
    float _scroll, _lastY;
    bool _drag, _init;
    int _names;

    record Item(string Kind, int Idx, RectF Rect, float Alpha, float Scale);

    // Alturas (frações da largura)
    const float Pill = 0.112f, Gap = 0.018f, Info = 0.075f, Label = 0.06f, Dur = 0.105f;

    /// <summary>Monta as posições na rolagem de agora: serve para desenhar e para saber onde o toque caiu.</summary>
    List<Item> Layout(float w, out float content)
    {
        float c = w / 2f, top = w * 0.1f, bottom = w * 0.9f, y = w * 0.14f;
        var kinds = new List<(string K, int I, float H)>();
        if (St.TimerAt > 0 && St.TimerPrev != null) kinds.Add(("info", 0, Info));
        for (int i = 0; i < St.Names.Count; i++) kinds.Add(("pill", i, Pill));
        kinds.Add(("label", 0, Label));
        kinds.Add(("dur", 0, Dur));
        kinds.Add(("dur", 2, Dur));
        float total = y;
        foreach (var k in kinds) total += w * (k.H + Gap);
        content = total + w * 0.1f;
        float max = Math.Max(0, content - bottom);

        if (!_init || _names != St.Names.Count)
        {
            // Primeira vez (ou lista nova): o perfil ativo fica no meio da tela.
            float ay = y;
            foreach (var k in kinds) { if (k.K == "pill" && k.I == St.Current) break; ay += w * (k.H + Gap); }
            _scroll = Math.Clamp(ay + w * Pill / 2f - c, 0, max);
            _init = true;
            _names = St.Names.Count;
        }
        _scroll = Math.Clamp(_scroll, 0, max);

        var res = new List<Item>();
        float yy = y - _scroll;
        foreach (var k in kinds)
        {
            float h = w * k.H, cy = yy + h / 2f;
            yy += h + w * Gap;
            if (cy + h / 2f < top - w * 0.02f || cy - h / 2f > bottom + w * 0.02f) continue;
            // Corda do círculo na altura do item: a largura nunca passa da borda.
            float dy = (cy - c) / w;
            float half = (float)Math.Sqrt(Math.Max(0, 0.25 - dy * dy)) * w - w * 0.07f;
            half = Math.Min(half, w * 0.39f);
            if (half < w * 0.1f) continue;
            float edge = Math.Min(cy - top, bottom - cy);
            float alpha = Math.Clamp(edge / (w * 0.09f), 0f, 1f);
            if (alpha <= 0.02f) continue;
            float scale = 0.84f + 0.16f * Math.Clamp(1f - Math.Abs(cy - c) / (w * 0.42f), 0f, 1f);
            res.Add(new Item(k.K, k.I, new RectF(c - half, cy - h / 2f, c + half, cy + h / 2f), alpha, scale));
        }
        return res;
    }

    /// <summary>A coroa rola a lista: units em unidades de giro (horário = para baixo).</summary>
    public void CrownScroll(float units)
    {
        _scroll += units * Width * 0.13f;
        Invalidate();
    }

    public override bool OnTouchEvent(MotionEvent? e)
    {
        if (e != null)
        {
            switch (e.Action)
            {
                case MotionEventActions.Down: _lastY = e.GetY(); _drag = false; break;
                case MotionEventActions.Move:
                    float dy = e.GetY() - _lastY;
                    if (_drag || Math.Abs(dy) > _slop) { _drag = true; _scroll -= dy; _lastY = e.GetY(); Invalidate(); }
                    break;
            }
        }
        return base.OnTouchEvent(e);
    }

    protected override void OnTap(float x, float y)
    {
        foreach (var it in Layout(Width, out _))
        {
            if (!it.Rect.Contains(x, y)) continue;
            switch (it.Kind)
            {
                case "pill": Hud.Haptic(this, true); St.PickProfile?.Invoke(it.Idx); break;
                case "info": Hud.Haptic(this); St.KeepProfile?.Invoke(); break;
                case "dur":
                    // Duas colunas por linha: metade esquerda e direita.
                    int col = x < it.Rect.CenterX() ? 0 : 1;
                    Hud.Haptic(this);
                    St.PickDuration?.Invoke(DurValue(it.Idx + col));
                    break;
            }
            return;
        }
    }

    static int DurValue(int slot) => slot switch { 0 => 0, 1 => 15, 2 => 30, _ => 60 };

    protected override void OnDraw(Canvas canvas)
    {
        float w = Width, c = w / 2f;
        canvas.DrawColor(Pal.Black);
        foreach (var it in Layout(w, out _))
        {
            int a = (int)(255 * it.Alpha);
            switch (it.Kind)
            {
                case "pill": DrawPill(canvas, it, w, a); break;
                case "info": DrawInfo(canvas, it, w, a); break;
                case "label":
                    Hud.Line(canvas, "Por quanto tempo", c, it.Rect.CenterY() + w * 0.016f, w * 0.043f * it.Scale, Pal.Tint(Pal.Sub, a), Pal.Body, it.Rect.Width());
                    break;
                case "dur": DrawDur(canvas, it, w, a); break;
            }
        }
    }

    void DrawPill(Canvas canvas, Item it, float w, int a)
    {
        bool active = it.Idx == St.Shown, previewing = St.Previewing && active;
        var col = previewing ? Pal.Warn : Pal.Accent;
        var r = it.Rect;
        float rad = r.Height() / 2f;
        P.SetStyle(Paint.Style.Fill);
        P.Color = active ? Pal.Tint(col, (int)(46 * it.Alpha)) : Pal.Tint(Pal.Track, (int)(255 * it.Alpha));
        canvas.DrawRoundRect(r, rad, rad, P);
        P.SetStyle(Paint.Style.Stroke);
        P.StrokeWidth = active ? w * 0.011f : w * 0.005f;
        P.Color = active ? Pal.Tint(col, a) : Pal.Tint(Pal.Line, a);
        canvas.DrawRoundRect(r, rad, rad, P);
        float size = w * 0.058f * it.Scale;
        Hud.Line(canvas, St.Names[it.Idx], r.CenterX(), r.CenterY() + size * 0.34f, size, active ? Pal.Tint(Pal.Text, a) : Pal.Tint(Pal.Sub, a), Pal.Body, r.Width() - w * 0.07f, bold: active);
    }

    void DrawInfo(Canvas canvas, Item it, float w, int a)
    {
        var r = it.Rect;
        long left = Math.Max(0, St.TimerAt - Java.Lang.JavaSystem.CurrentTimeMillis()) / 1000;
        string t = $"Volta a {St.TimerPrev} em {PcStore.Clock((int)left)}";
        P.SetStyle(Paint.Style.Fill);
        P.Color = Pal.Tint(Pal.Warn, (int)(34 * it.Alpha));
        canvas.DrawRoundRect(r, r.Height() / 2f, r.Height() / 2f, P);
        Hud.Line(canvas, t, r.CenterX(), r.CenterY() + w * 0.013f, w * 0.041f * it.Scale, Pal.Tint(Pal.Warn, a), Pal.Body, r.Width() - w * 0.06f);
    }

    /// <summary>Uma linha de duas opções: ícone desenhado + texto, a escolhida com contorno forte.</summary>
    void DrawDur(Canvas canvas, Item it, float w, int a)
    {
        var r = it.Rect;
        float gap = w * 0.016f, cw = (r.Width() - gap) / 2f;
        for (int col = 0; col < 2; col++)
        {
            int slot = it.Idx + col, v = DurValue(slot);
            bool sel = St.Duration == v;
            float l = r.Left + col * (cw + gap);
            _r.Set(l, r.Top, l + cw, r.Bottom);
            float rad = _r.Height() / 2f;
            P.SetStyle(Paint.Style.Fill);
            P.Color = sel ? Pal.Tint(Pal.Accent, (int)(46 * it.Alpha)) : Pal.Tint(Pal.Track, (int)(255 * it.Alpha));
            canvas.DrawRoundRect(_r, rad, rad, P);
            P.SetStyle(Paint.Style.Stroke);
            P.StrokeWidth = sel ? w * 0.01f : w * 0.005f;
            P.Color = sel ? Pal.Tint(Pal.Accent, a) : Pal.Tint(Pal.Line, a);
            canvas.DrawRoundRect(_r, rad, rad, P);
            var ic = sel ? Pal.Tint(Pal.Accent, a) : Pal.Tint(Pal.Sub, a);
            string text = v == 0 ? "Permanente" : v + " min";
            float size = w * 0.042f * it.Scale, tw = Math.Min(Hud.Measure(text, size, Pal.Body), cw - w * 0.1f);
            float iconW = w * 0.04f, total = iconW + w * 0.012f + tw, x0 = _r.CenterX() - total / 2f;
            if (v == 0) Infinity(canvas, x0 + iconW / 2f, _r.CenterY(), iconW, ic, w); else Timer(canvas, x0 + iconW / 2f, _r.CenterY(), iconW, ic, w);
            Hud.Line(canvas, text, x0 + iconW + w * 0.012f + tw / 2f, _r.CenterY() + size * 0.34f, size, sel ? Pal.Tint(Pal.Text, a) : Pal.Tint(Pal.Sub, a), Pal.Body, cw - w * 0.1f, bold: sel);
        }
    }

    readonly Android.Graphics.Path _path = new();

    /// <summary>Relógio de contagem: círculo com o ponteiro e o botão de cima.</summary>
    void Timer(Canvas canvas, float cx, float cy, float d, AColor col, float w)
    {
        float r = d * 0.42f;
        P.SetStyle(Paint.Style.Stroke);
        P.StrokeCap = Paint.Cap.Round;
        P.StrokeWidth = w * 0.0065f;
        P.Color = col;
        canvas.DrawCircle(cx, cy + d * 0.07f, r, P);
        canvas.DrawLine(cx, cy + d * 0.07f, cx, cy + d * 0.07f - r * 0.62f, P);
        canvas.DrawLine(cx, cy + d * 0.07f, cx + r * 0.42f, cy + d * 0.07f + r * 0.2f, P);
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
        P.SetStyle(Paint.Style.Stroke);
        P.StrokeCap = Paint.Cap.Round;
        P.StrokeWidth = w * 0.0065f;
        P.Color = col;
        canvas.DrawPath(_path, P);
    }
}
