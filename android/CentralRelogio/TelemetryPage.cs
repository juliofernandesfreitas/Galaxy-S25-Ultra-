using Android.Content;
using Android.Graphics;
using Android.Views;
using AColor = Android.Graphics.Color;

namespace CentralRelogio;

/// <summary>
/// Tela 1, telemetria: sem anéis, só o que importa e bem alinhado ao eixo do mostrador. Em cima, a pílula do perfil
/// com os pontos da posição dele; no centro, CPU e GPU lado a lado, separadas por um fio, cada uma com uma barrinha
/// de temperatura; embaixo, Online/Offline discreto. Toque na pílula (ou a coroa) passa para o próximo perfil;
/// toque longo troca entre completo e clean (só a pílula e os dois números, maiores).
/// </summary>
sealed class TelemetryPage(Context ctx, HudState st) : RoundPage(ctx, st)
{
    const float Min = 30, Max = 95;
    float _cpuF, _gpuF, _d, _sx, _sy;
    bool _open;
    readonly Context _ctx = ctx;

    static float Frac(float? t) => t is float v ? Math.Clamp((v - Min) / (Max - Min), 0, 1) : 0;

    protected override void OnTap(float x, float y)
    {
        if (_open)
        {
            // Gaveta aberta: tocar dentro dela não faz nada; tocar fora recolhe.
            if (y > Width * 0.27f) { _open = false; Hud.Haptic(this); Invalidate(); }
            return;
        }
        // A faixa de cima inteira (a pílula e a volta dela) troca o perfil; o resto do mostrador não faz nada sem querer.
        if (y < Width * 0.32f) { Hud.Haptic(this); St.StepProfile?.Invoke(1); }
    }

    /// <summary>Deslizar para baixo abre a gaveta de conexão; para cima recolhe. Só gestos bem verticais (o pager cuida dos laterais).</summary>
    public override bool OnTouchEvent(MotionEvent? e)
    {
        if (e != null)
        {
            if (e.Action == MotionEventActions.Down) { _sx = e.GetX(); _sy = e.GetY(); }
            else if (e.Action == MotionEventActions.Up)
            {
                float dx = e.GetX() - _sx, dy = e.GetY() - _sy;
                if (Math.Abs(dy) > Width * 0.09f && Math.Abs(dy) > Math.Abs(dx) * 1.3f && (dy > 0) != _open)
                { _open = dy > 0; Hud.Haptic(this); Invalidate(); }
            }
        }
        return base.OnTouchEvent(e);
    }

    protected override void OnLongPress() => St.ToggleClean?.Invoke();

    protected override void OnDraw(Canvas canvas)
    {
        float w = Width, c = w / 2f;
        var s = St.S;
        bool on = s.Online, clean = St.Clean;
        canvas.DrawColor(Pal.Black);

        bool moving = false;
        _cpuF = Ease(_cpuF, on ? Frac(s.Cpu) : 0, ref moving);
        _gpuF = Ease(_gpuF, on ? Frac(s.Gpu) : 0, ref moving);

        Selector(canvas, w, c, clean);

        // Duas colunas iguais, uma de cada lado do eixo, na mesma altura.
        float size = clean ? w * 0.265f : w * 0.205f, dx = clean ? w * 0.225f : w * 0.215f;
        float baseline = c + (clean ? w * 0.105f : w * 0.07f);
        float maxNum = clean ? w * 0.40f : w * 0.31f;
        string a = on && s.Cpu is float cv ? $"{cv:0}°" : "--", b = on && s.Gpu is float gv ? $"{gv:0}°" : "--";
        var cpuCol = s.Alert ? Pal.Bad : Pal.Heat(Pal.Primary, s.CpuRaw);
        var gpuCol = s.Alert ? Pal.Bad : Pal.Heat(Pal.Secondary, s.Gpu);
        Hud.Line(canvas, a, c - dx, baseline, size, on ? Pal.Text : Pal.Sub, Pal.Num, maxNum);
        Hud.Line(canvas, b, c + dx, baseline, size, on ? Pal.Text : Pal.Sub, Pal.Num, maxNum);
        float lab = w * 0.05f, labY = baseline - size * 0.82f;
        Hud.Line(canvas, "CPU", c - dx, labY, lab, Pal.Primary, Pal.Body, maxNum, bold: true);
        Hud.Line(canvas, "GPU", c + dx, labY, lab, Pal.Secondary, Pal.Body, maxNum, bold: true);

        P.SetStyle(Paint.Style.Stroke);
        P.StrokeCap = Paint.Cap.Round;
        P.StrokeWidth = w * 0.005f;
        P.Color = Pal.Line;
        canvas.DrawLine(c, labY - lab * 0.6f, c, baseline + w * 0.02f, P);

        if (!clean)
        {
            Bar(canvas, c - dx, baseline + w * 0.075f, w * 0.20f, w * 0.014f, _cpuF, cpuCol);
            Bar(canvas, c + dx, baseline + w * 0.075f, w * 0.20f, w * 0.014f, _gpuF, gpuCol);

            // Estado da conexão: ponto + palavra, sempre na mesma linha, com aviso em vez de texto cortado.
            string? flash = St.FlashNow;
            string stat; AColor col;
            if (flash != null) { stat = flash; col = St.MsgColor; }
            else if (!s.Online) { stat = "Offline"; col = Pal.Bad; }
            else if (s.Alert) { stat = "Alerta no PC"; col = Pal.Bad; }
            else if (PcStore.ShutdownLine(s) is { } line) { stat = line; col = Pal.Warn; }
            else { stat = "Online"; col = Pal.Good; }
            float fs = w * 0.054f, maxW = w * 0.42f, y = w * 0.83f;
            float tw = Math.Min(Hud.Measure(stat, fs, Pal.Body), maxW);
            float total = tw + w * 0.04f, left = c - total / 2f;
            P.SetStyle(Paint.Style.Fill);
            P.Color = col;
            canvas.DrawCircle(left + w * 0.011f, y - fs * 0.33f, w * 0.0115f, P);
            Hud.Line(canvas, stat, left + w * 0.04f + tw / 2f, y, fs, col, Pal.Body, maxW);
        }
        _d = Ease(_d, _open ? 1 : 0, ref moving);
        if (_d > 0.01f) Drawer(canvas, w, c);
        if (moving) PostInvalidateOnAnimation();
    }

    /// <summary>
    /// Gaveta de conexão: desce do topo por cima da pílula do perfil, com o contorno na cor de destaque do tema.
    /// Mostra o canal (BT • Celular, Wi‑Fi Local, Tailscale ou Offline), um ponto de estado e há quantos segundos veio a leitura.
    /// </summary>
    void Drawer(Canvas canvas, float w, float c)
    {
        var s = St.S;
        string label = PcStore.ChannelLabel(_ctx, s);
        long age = s.OkAt > 0 ? Math.Max(0, Java.Lang.JavaSystem.CurrentTimeMillis() - s.OkAt) / 1000 : -1;
        AColor state = label == "Offline" || age < 0 ? Pal.Bad : age <= 10 ? Pal.Good : age <= 60 ? Pal.Warn : Pal.Bad;
        string when = age < 0 ? "Sem leitura ainda" : age < 60 ? $"Leitura há {age} s" : $"Leitura há {age / 60} min";
        float hw = w * 0.24f, top = w * 0.05f, h = w * 0.22f, off = -(1 - _d) * (top + h + w * 0.02f), r = h * 0.4f;
        float l = c - hw, t = top + off, rt = c + hw, b = t + h;
        P.SetStyle(Paint.Style.Fill);
        P.Color = Pal.Black;
        canvas.DrawRoundRect(l, t, rt, b, r, r, P);
        P.Color = Pal.Tint(Pal.Accent, 26);
        canvas.DrawRoundRect(l, t, rt, b, r, r, P);
        P.SetStyle(Paint.Style.Stroke);
        P.StrokeWidth = w * 0.007f;
        P.Color = Pal.Tint(Pal.Accent, 200);
        canvas.DrawRoundRect(l, t, rt, b, r, r, P);
        float fs = w * 0.06f, maxW = hw * 2 - w * 0.12f;
        float tw = Math.Min(Hud.Measure(label, fs, Pal.Body), maxW);
        float left = c - (tw + w * 0.045f) / 2f, y1 = t + h * 0.46f;
        P.SetStyle(Paint.Style.Fill);
        P.Color = state;
        canvas.DrawCircle(left + w * 0.013f, y1 - fs * 0.33f, w * 0.0135f, P);
        Hud.Line(canvas, label, left + w * 0.045f + tw / 2f, y1, fs, Pal.Text, Pal.Body, maxW, bold: true);
        Hud.Line(canvas, when, c, t + h * 0.8f, w * 0.046f, Pal.Sub, Pal.Body, maxW);
    }

    /// <summary>Barrinha de temperatura (30 a 95 °C) centrada em cx, com ponta redonda.</summary>
    void Bar(Canvas canvas, float cx, float y, float width, float th, float frac, AColor col)
    {
        P.SetStyle(Paint.Style.Stroke);
        P.StrokeCap = Paint.Cap.Round;
        P.StrokeWidth = th;
        P.Color = Pal.Track;
        float x0 = cx - width / 2f + th / 2f, x1 = cx + width / 2f - th / 2f;
        canvas.DrawLine(x0, y, x1, y, P);
        if (frac > 0.01f) { P.Color = col; canvas.DrawLine(x0, y, x0 + (x1 - x0) * frac, y, P); }
    }

    /// <summary>Perfil em cima, numa pílula. Em foco (coroa girando) fica âmbar. Os pontos mostram a posição entre os perfis.</summary>
    void Selector(Canvas canvas, float w, float c, bool clean)
    {
        string name = St.ShownName;
        bool prev = St.Previewing;
        var col = prev ? Pal.Warn : Pal.Accent;
        float size = w * 0.07f, maxW = w * (clean ? 0.46f : 0.40f);
        float tw = Math.Min(Hud.Measure(name, size, Pal.Body), maxW);
        float h = w * 0.108f, cy = clean ? w * 0.19f : w * 0.17f, half = tw / 2f + w * 0.05f;
        P.SetStyle(Paint.Style.Fill);
        P.Color = Pal.Tint(col, prev ? 46 : 28);
        canvas.DrawRoundRect(c - half, cy - h / 2f, c + half, cy + h / 2f, h / 2f, h / 2f, P);
        P.SetStyle(Paint.Style.Stroke);
        P.StrokeWidth = w * 0.007f;
        P.Color = Pal.Tint(col, prev ? 255 : 150);
        canvas.DrawRoundRect(c - half, cy - h / 2f, c + half, cy + h / 2f, h / 2f, h / 2f, P);
        Hud.Line(canvas, name, c, cy + size * 0.34f, size, prev ? col : Pal.Text, Pal.Body, maxW, bold: true);
        int n = St.Names.Count;
        if (!clean && n > 1)
        {
            float gap = w * 0.036f, x0 = c - (n - 1) * gap / 2f, y = cy + h / 2f + w * 0.034f;
            P.SetStyle(Paint.Style.Fill);
            for (int i = 0; i < n; i++)
            {
                bool cur = i == St.Shown;
                P.Color = cur ? col : Pal.Line;
                canvas.DrawCircle(x0 + i * gap, y, cur ? w * 0.011f : w * 0.007f, P);
            }
        }
    }
}
