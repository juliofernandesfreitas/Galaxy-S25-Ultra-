using Android.Content;
using Android.Graphics;
using AColor = Android.Graphics.Color;

namespace CentralRelogio;

/// <summary>
/// Tela 2, energia, em duas partes que cabem no redondo: quatro botões grandes (Ligar, Suspender, Reiniciar e
/// Desligar, os três últimos pedem um segundo toque) e, embaixo, "Desligar PC em:" com 15 min, 30 min e 1 h.
/// Com um desligamento marcado, a parte de baixo vira a contagem regressiva; tocar nela cancela.
/// </summary>
sealed class PowerPage(Context ctx, HudState st) : RoundPage(ctx, st)
{
    readonly RectF _r = new();
    readonly Android.Graphics.Path _clip = new();
    int _total = 1;
    string? _key;

    record Btn(string Id, string Label, string Ask, bool Confirm);

    static readonly Btn[] Main =
    {
        new("wake", "Ligar", "ligar o PC", true),
        new("sleep", "Suspender", "suspender", true),
        new("restart", "Reiniciar", "reiniciar", true),
        new("shutdown", "Desligar", "desligar", true),
    };

    static readonly Btn[] Timers = { new("t15", "15m", "", false), new("t30", "30m", "", false), new("t60", "1h", "", false) };

    AColor ColorOf(string id) => id switch
    {
        "wake" => Pal.Good, "sleep" => Pal.Accent, "restart" => Pal.Warn, "shutdown" => Pal.Bad, _ => Pal.Secondary,
    };

    bool Active => St.S.Online && St.S.ShutdownKind != null && St.S.ShutdownKind != "schedule";

    // Medidas (em frações da largura w): tudo simétrico em torno do eixo central.
    RectF MainRect(int i, float w)
    {
        float c = w / 2f, bw = w * 0.30f, gap = w * 0.022f, h = w * 0.158f;
        float left = i % 2 == 0 ? c - gap / 2f - bw : c + gap / 2f;
        float top = i / 2 == 0 ? w * 0.125f : w * 0.305f;
        return new RectF(left, top, left + bw, top + h);
    }

    RectF TimerRect(int i, float w)
    {
        float c = w / 2f, bw = w * 0.205f, gap = w * 0.02f, total = 3 * bw + 2 * gap;
        float left = c - total / 2f + i * (bw + gap);
        return new RectF(left, w * 0.535f, left + bw, w * 0.535f + w * 0.11f);
    }

    /// <summary>Com o aviso de 30 s ou um desligamento marcado, o painel ocupa também o lugar do botão de reiniciar no outro sistema.</summary>
    RectF PanelRect(float w) => new(w * 0.173f, w * 0.52f, w * 0.827f, w * 0.77f);

    /// <summary>"Reiniciar no Linux/Windows": pílula larga abaixo dos tempos; só aparece se o PC tem a rota (3.26+).</summary>
    RectF SwitchRect(float w) => new(w * 0.2f, w * 0.675f, w * 0.8f, w * 0.77f);

    bool SwitchShown => !Active && St.Boot.Known && St.Switching == null;

    static RectF Grow(RectF r, float d) => new(r.Left - d, r.Top - d, r.Right + d, r.Bottom + d);

    protected override void OnTap(float x, float y)
    {
        float w = Width, pad = w * 0.01f;
        for (int i = 0; i < Main.Length; i++)
            if (Grow(MainRect(i, w), pad).Contains(x, y)) { Press(Main[i]); return; }
        if (Active)
        {
            if (Grow(PanelRect(w), pad).Contains(x, y)) { Hud.Haptic(this, true); St.Power?.Invoke("cancel"); }
            return;
        }
        for (int i = 0; i < Timers.Length; i++)
            if (Grow(TimerRect(i, w), pad).Contains(x, y)) { Press(Timers[i]); return; }
        if (SwitchShown && Grow(SwitchRect(w), pad).Contains(x, y)) PressSwitch();
    }

    /// <summary>Confirmação em 2 toques (3 s): o primeiro arma, o segundo pede ao PC; o PC ainda avisa 30 s antes e dá para cancelar.</summary>
    void PressSwitch()
    {
        var b = St.Boot;
        if (!b.Available)
        {
            Hud.Haptic(this);
            St.Msg = b.Reason ?? "Não dá para reiniciar no outro sistema agora";
            St.MsgColor = Pal.Warn;
            St.MsgUntil = HudState.Now + 5000;
            Invalidate();
            PostDelayed(Invalidate, 5100);
            return;
        }
        if (St.ArmedNow("bootswitch")) { Hud.Haptic(this, true); St.Armed = null; St.Power?.Invoke("bootswitch"); }
        else { Hud.Haptic(this); St.Armed = "bootswitch"; St.ArmedUntil = HudState.Now + 3000; Invalidate(); PostDelayed(Invalidate, 3100); }
    }

    void Press(Btn b)
    {
        Hud.Haptic(this, !b.Confirm);
        if (b.Confirm)
        {
            if (St.ArmedNow(b.Id)) { St.Armed = null; St.Power?.Invoke(b.Id); }
            else { St.Armed = b.Id; St.ArmedUntil = HudState.Now + 3000; Invalidate(); PostDelayed(Invalidate, 3100); }
        }
        else St.Power?.Invoke(b.Id);
    }

    protected override void OnDraw(Canvas canvas)
    {
        float w = Width, c = w / 2f;
        canvas.DrawColor(Pal.Black);
        for (int i = 0; i < Main.Length; i++) Button(canvas, MainRect(i, w), Main[i], w, w * 0.056f);

        if (Active) Countdown(canvas, w, c);
        else
        {
            _key = null;
            Hud.Line(canvas, "Desligar PC em:", c, w * 0.515f, w * 0.045f, Pal.Sub, Pal.Body, w * 0.6f);
            for (int i = 0; i < Timers.Length; i++) Button(canvas, TimerRect(i, w), Timers[i], w, w * 0.056f);
            if (SwitchShown) SwitchButton(canvas, w);
        }
        Status(canvas, w, c);
    }

    void Button(Canvas canvas, RectF r, Btn b, float w, float size)
    {
        var col = ColorOf(b.Id);
        bool armed = St.ArmedNow(b.Id);
        float rad = r.Height() * 0.36f;
        P.SetStyle(Paint.Style.Fill);
        P.Color = armed ? col : Pal.Tint(col, 40);
        canvas.DrawRoundRect(r, rad, rad, P);
        if (!armed)
        {
            P.SetStyle(Paint.Style.Stroke);
            P.StrokeWidth = w * 0.006f;
            P.Color = Pal.Tint(col, 170);
            canvas.DrawRoundRect(r, rad, rad, P);
        }
        float maxW = r.Width() - w * 0.04f;
        if (armed && b.Confirm)
        {
            Hud.Line(canvas, "Confirmar", r.CenterX(), r.CenterY() - r.Height() * 0.02f, size, Pal.Black, Pal.Body, maxW, bold: true);
            Hud.Line(canvas, b.Label.ToLowerInvariant(), r.CenterX(), r.CenterY() + r.Height() * 0.3f, size * 0.7f, Pal.Black, Pal.Body, maxW);
        }
        else Hud.Line(canvas, b.Label, r.CenterX(), r.CenterY() + size * 0.34f, size, Pal.Text, Pal.Body, maxW, bold: true);
    }

    void SwitchButton(Canvas canvas, float w)
    {
        var b = St.Boot;
        var r = SwitchRect(w);
        bool armed = St.ArmedNow("bootswitch"), off = !b.Available;
        var col = off ? Pal.Sub : Pal.Accent;
        float rad = r.Height() / 2f;
        P.SetStyle(Paint.Style.Fill);
        P.Color = armed ? col : Pal.Tint(col, 34);
        canvas.DrawRoundRect(r, rad, rad, P);
        if (!armed)
        {
            P.SetStyle(Paint.Style.Stroke);
            P.StrokeWidth = w * 0.006f;
            P.Color = Pal.Tint(col, off ? 110 : 190);
            canvas.DrawRoundRect(r, rad, rad, P);
        }
        float size = w * 0.05f, maxW = r.Width() - w * 0.1f;
        // Seta de dois sentidos desenhada: dois traços com ponta, para a esquerda e para a direita.
        string text = armed ? "Toque de novo" : b.Button;
        float tw = Math.Min(Hud.Measure(text, size, Pal.Body), maxW - w * 0.06f), iw = w * 0.045f, gap = w * 0.014f;
        float x0 = r.CenterX() - (iw + gap + tw) / 2f;
        Swap(canvas, x0 + iw / 2f, r.CenterY(), iw, armed ? Pal.Black : col, w);
        Hud.Line(canvas, text, x0 + iw + gap + tw / 2f, r.CenterY() + size * 0.34f, size, armed ? Pal.Black : off ? Pal.Sub : Pal.Text, Pal.Body, tw + 2, bold: true);
    }

    /// <summary>Duas setas opostas (trocar de sistema).</summary>
    void Swap(Canvas canvas, float cx, float cy, float d, AColor col, float w)
    {
        P.SetStyle(Paint.Style.Stroke);
        P.StrokeCap = Paint.Cap.Round;
        P.StrokeJoin = Paint.Join.Round;
        P.StrokeWidth = w * 0.0085f;
        P.Color = col;
        float h = d * 0.5f, y = d * 0.2f, k = d * 0.2f;
        canvas.DrawLine(cx - h, cy - y, cx + h, cy - y, P);
        canvas.DrawLine(cx + h - k, cy - y - k, cx + h, cy - y, P);
        canvas.DrawLine(cx + h - k, cy - y + k, cx + h, cy - y, P);
        canvas.DrawLine(cx + h, cy + y, cx - h, cy + y, P);
        canvas.DrawLine(cx - h + k, cy + y - k, cx - h, cy + y, P);
        canvas.DrawLine(cx - h + k, cy + y + k, cx - h, cy + y, P);
    }

    /// <summary>Desligamento marcado: o painel mostra quanto falta (e enche conforme o tempo passa). Tocar cancela.</summary>
    void Countdown(Canvas canvas, float w, float c)
    {
        var s = St.S;
        string key = s.ShutdownKind + "|" + s.ShutdownAction;
        int? left = s.ShutdownLeft;
        if (key != _key) { _key = key; _total = left ?? 1; }
        else if (left is int l && l > _total) _total = l;
        bool urgent = s.ShutdownKind == "pending";
        var col = urgent ? Pal.Bad : Pal.Warn;
        var r = PanelRect(w);
        float rad = w * 0.07f;
        P.SetStyle(Paint.Style.Fill);
        P.Color = Pal.Tint(col, 34);
        canvas.DrawRoundRect(r, rad, rad, P);
        float frac = left is int lf ? Math.Clamp(lf / (float)Math.Max(1, _total), 0, 1) : 1;
        if (frac > 0.01f)
        {
            canvas.Save();
            _clip.Reset();
            _clip.AddRoundRect(r, rad, rad, Android.Graphics.Path.Direction.Cw!);
            canvas.ClipPath(_clip);
            P.Color = Pal.Tint(col, 70);
            canvas.DrawRect(r.Left, r.Top, r.Left + r.Width() * frac, r.Bottom, P);
            canvas.Restore();
        }
        P.SetStyle(Paint.Style.Stroke);
        P.StrokeWidth = w * 0.006f;
        P.Color = Pal.Tint(col, 190);
        canvas.DrawRoundRect(r, rad, rad, P);
        float maxW = r.Width() - w * 0.06f;
        string verb = s.ShutdownAction == "restart"
            ? St.Switching is { } sw ? $"Reinicia no {BootSwitch.Show(sw.Label)} em" : "Reinicia em"
            : "Desliga em";
        Hud.Line(canvas, verb, c, r.Top + w * 0.058f, w * 0.044f, Pal.Sub, Pal.Body, maxW);
        Hud.Line(canvas, left is int sec ? PcStore.Clock(sec) : "--", c, r.Top + w * 0.143f, w * 0.095f, Pal.Text, Pal.Num, maxW);
        Hud.Line(canvas, "Toque para cancelar", c, r.Bottom - w * 0.022f, w * 0.04f, col, Pal.Body, maxW);
    }

    /// <summary>Uma linha na base: o aviso do toque de confirmação, a resposta do último comando ou o estado do PC.</summary>
    void Status(Canvas canvas, float w, float c)
    {
        var s = St.S;
        var armed = Main.FirstOrDefault(b => St.ArmedNow(b.Id) && b.Confirm);
        string line; AColor col;
        if (armed != null) { line = "Toque de novo para " + armed.Ask; col = Pal.Warn; }
        else if (St.ArmedNow("bootswitch")) { line = "Toque de novo para " + St.Boot.Button.ToLowerInvariant(); col = Pal.Warn; }
        else if (St.FlashNow is { } flash) { line = flash; col = St.MsgColor; }
        else if (St.Waking && !s.Online) { line = $"Ligando {s.Name}…"; col = Pal.Accent; }
        else if (St.Switching is { } sw) { line = $"Reiniciando {s.Name} no {BootSwitch.Show(sw.Label)}…"; col = Pal.Accent; }
        else if (!s.Online) { line = s.Name + " · Offline"; col = Pal.Bad; }
        else { line = s.Name + " · Online"; col = Pal.Good; }
        Hud.Block(canvas, line, c, w * 0.848f, w * 0.046f, col, Pal.Body, w * 0.62f);
    }
}
