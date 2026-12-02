using Android.Content;
using Android.Graphics;
using AColor = Android.Graphics.Color;

namespace CentralRelogio;

/// <summary>
/// Tela 2, energia: um anel dividido em sete setores iguais (Ligar, Suspender, Reiniciar, Desligar e os timers de
/// 15 min, 30 min e 1 h) em volta de um centro que mostra o estado do PC ou a contagem do desligamento.
/// Suspender, Reiniciar e Desligar pedem um segundo toque (armam por 3 s). Com contagem ativa, tocar no centro cancela.
/// </summary>
sealed class PowerPage(Context ctx, HudState st) : RoundPage(ctx, st)
{
    const int N = 7;
    const float Gap = 3.4f;
    readonly RectF _r = new();
    int _total = 1;
    string? _key;

    record Seg(string Id, string Label, string Ask, bool Confirm);

    static readonly Seg[] Segs =
    {
        new("wake", "Ligar", "Ligar o PC", false),
        new("sleep", "Suspender", "suspender", true),
        new("restart", "Reiniciar", "reiniciar", true),
        new("shutdown", "Desligar", "desligar", true),
        new("t15", "15 min", "", false),
        new("t30", "30 min", "", false),
        new("t60", "1 h", "", false),
    };

    AColor ColorOf(string id) => id switch
    {
        "wake" => Pal.Good, "sleep" => Pal.Accent, "restart" => Pal.Warn, "shutdown" => Pal.Bad, _ => Pal.Secondary,
    };

    bool Active => St.S.Online && St.S.ShutdownKind != null && St.S.ShutdownKind != "schedule";

    protected override void OnTap(float x, float y)
    {
        float w = Width, c = w / 2f, dx = x - c, dy = y - c, r = (float)Math.Sqrt(dx * dx + dy * dy);
        if (r < w * 0.235f)
        {
            if (Active) { Hud.Haptic(this, true); St.Power?.Invoke("cancel"); }
            return;
        }
        if (r > w * 0.5f) return;
        double ang = Math.Atan2(dx, -dy); // 0 = em cima, cresce para a direita
        if (ang < 0) ang += Math.PI * 2;
        int k = (int)Math.Floor(ang / (Math.PI * 2 / N) + 0.5) % N;
        var seg = Segs[k];
        Hud.Haptic(this, !seg.Confirm);
        if (seg.Confirm)
        {
            if (St.ArmedNow(seg.Id)) { St.Armed = null; St.Power?.Invoke(seg.Id); }
            else { St.Armed = seg.Id; St.ArmedUntil = HudState.Now + 3000; Invalidate(); PostDelayed(Invalidate, 3100); }
        }
        else St.Power?.Invoke(seg.Id);
    }

    protected override void OnDraw(Canvas canvas)
    {
        float w = Width, c = w / 2f, rm = w * 0.335f, th = w * 0.19f;
        canvas.DrawColor(Pal.Black);
        _r.Set(c - rm, c - rm, c + rm, c + rm);
        float span = 360f / N;
        for (int k = 0; k < N; k++)
        {
            var seg = Segs[k];
            var col = ColorOf(seg.Id);
            bool armed = St.ArmedNow(seg.Id);
            float start = -90 + k * span - span / 2 + Gap / 2;
            P.SetStyle(Paint.Style.Stroke);
            P.StrokeCap = Paint.Cap.Butt;
            P.StrokeWidth = th;
            P.Color = armed ? col : Pal.Tint(col, 46);
            canvas.DrawArc(_r, start, span - Gap, false, P);
            // Filete fino na borda externa, na cor do setor: mostra de relance o que é cada um.
            _r.Inset(-th / 2f + w * 0.004f, -th / 2f + w * 0.004f);
            P.StrokeWidth = w * 0.008f;
            P.Color = col;
            canvas.DrawArc(_r, start, span - Gap, false, P);
            _r.Set(c - rm, c - rm, c + rm, c + rm);

            double a = k * Math.PI * 2 / N;
            float x = c + rm * (float)Math.Sin(a), y = c - rm * (float)Math.Cos(a);
            Hud.Line(canvas, seg.Label, x, y + w * 0.017f, w * 0.052f, armed ? Pal.Black : Pal.Text, Pal.Body, w * 0.17f, bold: true);
        }
        Hub(canvas, w, c);
    }

    void Hub(Canvas canvas, float w, float c)
    {
        var s = St.S;
        float rr = w * 0.185f;
        string? armed = Segs.FirstOrDefault(sg => St.ArmedNow(sg.Id))?.Ask is { Length: > 0 } ask ? ask : null;
        string? flash = St.FlashNow;

        if (Active)
        {
            string key = s.ShutdownKind + "|" + s.ShutdownAction;
            int? left = s.ShutdownLeft;
            if (key != _key) { _key = key; _total = left ?? 1; }
            else if (left is int l && l > _total) _total = l;
            bool urgent = s.ShutdownKind == "pending";
            var col = urgent ? Pal.Bad : Pal.Warn;
            _r.Set(c - rr, c - rr, c + rr, c + rr);
            P.SetStyle(Paint.Style.Stroke);
            P.StrokeCap = Paint.Cap.Round;
            P.StrokeWidth = w * 0.03f;
            P.Color = Pal.Track;
            canvas.DrawArc(_r, -90, 360, false, P);
            float frac = left is int lf ? Math.Clamp(lf / (float)Math.Max(1, _total), 0, 1) : 1;
            if (frac > 0.005f) { P.Color = col; canvas.DrawArc(_r, -90, 360 * frac, false, P); }
            string verb = s.ShutdownAction == "restart" ? "Reinicia em" : "Desliga em";
            Hud.Line(canvas, verb, c, c - w * 0.08f, w * 0.05f, Pal.Sub, Pal.Body, w * 0.27f);
            Hud.Line(canvas, left is int sec ? PcStore.Clock(sec) : "--", c, c + w * 0.045f, w * 0.15f, Pal.Text, Pal.Num, w * 0.27f);
            Hud.Line(canvas, armed != null ? "Toque de novo" : "Toque: cancelar", c, c + w * 0.115f, w * 0.045f, armed != null ? Pal.Warn : col, Pal.Body, w * 0.27f);
            return;
        }
        _key = null;
        Hud.Line(canvas, s.Name, c, c - w * 0.055f, w * 0.062f, Pal.Text, Pal.Body, w * 0.27f, bold: true);
        string line; AColor lc;
        if (armed != null) { line = "Toque de novo"; lc = Pal.Warn; }
        else if (flash != null) { line = flash; lc = St.MsgColor; }
        else if (!s.Online) { line = "Offline"; lc = Pal.Bad; }
        else { line = "Online"; lc = Pal.Good; }
        Hud.Line(canvas, line, c, c + w * 0.02f, w * 0.054f, lc, Pal.Body, w * 0.27f);
        if (armed != null) Hud.Line(canvas, "para " + armed, c, c + w * 0.085f, w * 0.045f, Pal.Sub, Pal.Body, w * 0.27f);
    }
}
