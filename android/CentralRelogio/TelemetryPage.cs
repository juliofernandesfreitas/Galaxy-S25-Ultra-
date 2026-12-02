using Android.Content;
using Android.Graphics;
using AColor = Android.Graphics.Color;

namespace CentralRelogio;

/// <summary>
/// Tela 1, telemetria: dois anéis concêntricos (CPU por fora, GPU por dentro) abertos embaixo, os dois números
/// grandes no centro, o seletor de perfil no topo e o estado da conexão na abertura de baixo.
/// Toque no seletor passa para o próximo perfil; a coroa também. Toque longo troca entre completo e clean.
/// </summary>
sealed class TelemetryPage(Context ctx, HudState st) : RoundPage(ctx, st)
{
    const float Min = 30, Max = 95, Start = 135, Sweep = 270;
    float _cpuF, _gpuF;
    readonly RectF _r = new();

    static float Frac(float? t) => t is float v ? Math.Clamp((v - Min) / (Max - Min), 0, 1) : 0;

    protected override void OnTap(float x, float y)
    {
        // Só a faixa de cima (o seletor) responde ao toque; o resto do mostrador não faz nada sem querer.
        if (y < Width * 0.34f) { Hud.Haptic(this); St.StepProfile?.Invoke(1); }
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

        var cpuCol = s.Alert ? Pal.Bad : Pal.Heat(Pal.Primary, s.Cpu);
        var gpuCol = s.Alert ? Pal.Bad : Pal.Heat(Pal.Secondary, s.Gpu);

        if (!clean)
        {
            Ring(canvas, c, w * 0.455f, w * 0.040f, _cpuF, cpuCol);
            Ring(canvas, c, w * 0.385f, w * 0.040f, _gpuF, gpuCol);
        }

        // Dois números iguais, um de cada lado do eixo, na mesma linha de base.
        float size = clean ? w * 0.235f : w * 0.175f, dx = clean ? w * 0.215f : w * 0.155f;
        float baseline = clean ? c + w * 0.08f : c + w * 0.075f;
        string a = on && s.Cpu is float cv ? $"{cv:0}°" : "--", b = on && s.Gpu is float gv ? $"{gv:0}°" : "--";
        float maxNum = clean ? w * 0.38f : w * 0.27f;
        Hud.Line(canvas, a, c - dx, baseline, size, s.Alert ? Pal.Bad : Pal.Text, Pal.Num, maxNum);
        Hud.Line(canvas, b, c + dx, baseline, size, s.Alert ? Pal.Bad : Pal.Text, Pal.Num, maxNum);
        float lab = size * 0.34f;
        Hud.Line(canvas, "CPU", c - dx, baseline + size * 0.42f, lab, Pal.Primary, Pal.Body, maxNum);
        Hud.Line(canvas, "GPU", c + dx, baseline + size * 0.42f, lab, Pal.Secondary, Pal.Body, maxNum);
        P.SetStyle(Paint.Style.Stroke);
        P.StrokeCap = Paint.Cap.Round;
        P.StrokeWidth = w * 0.006f;
        P.Color = Pal.Line;
        canvas.DrawLine(c, baseline - size * 0.75f, c, baseline + size * 0.5f, P);

        Selector(canvas, w, c, clean);

        if (!clean)
        {
            // Estado da conexão na abertura dos anéis: ponto + palavra, com aviso em vez de texto cortado.
            string? flash = St.FlashNow;
            string stat; AColor col;
            if (flash != null) { stat = flash; col = St.MsgColor; }
            else if (!s.Online) { stat = "Offline"; col = Pal.Bad; }
            else if (s.Alert) { stat = "Alerta no PC"; col = Pal.Bad; }
            else if (PcStore.ShutdownLine(s) is { } line) { stat = line; col = Pal.Warn; }
            else { stat = "Online"; col = Pal.Good; }
            float fs = w * 0.056f, maxW = w * 0.40f;
            float tw = Math.Min(Hud.Measure(stat, fs, Pal.Body), maxW);
            float total = tw + w * 0.04f, left = c - total / 2f;
            P.SetStyle(Paint.Style.Fill);
            P.Color = col;
            canvas.DrawCircle(left + w * 0.011f, w * 0.862f - fs * 0.33f, w * 0.0115f, P);
            Hud.Line(canvas, stat, left + w * 0.04f + tw / 2f, w * 0.862f, fs, col, Pal.Body, maxW);
        }
        if (moving) PostInvalidateOnAnimation();
    }

    void Ring(Canvas canvas, float c, float r, float stroke, float frac, AColor col)
    {
        _r.Set(c - r, c - r, c + r, c + r);
        P.SetStyle(Paint.Style.Stroke);
        P.StrokeCap = Paint.Cap.Round;
        P.StrokeWidth = stroke;
        P.Color = Pal.Track;
        canvas.DrawArc(_r, Start, Sweep, false, P);
        if (frac > 0.005f) { P.Color = col; canvas.DrawArc(_r, Start, Sweep * frac, false, P); }
    }

    /// <summary>Perfil em cima, numa cápsula fina. Em foco (coroa girando) fica âmbar e mostra pontos da posição.</summary>
    void Selector(Canvas canvas, float w, float c, bool clean)
    {
        string name = St.ShownName;
        bool prev = St.Previewing;
        var col = prev ? Pal.Warn : Pal.Accent;
        float size = w * 0.066f, maxW = w * (clean ? 0.52f : 0.36f);
        float tw = Math.Min(Hud.Measure(name, size, Pal.Body), maxW);
        float h = w * 0.092f, cy = clean ? w * 0.17f : w * 0.205f, half = tw / 2f + w * 0.04f;
        P.SetStyle(Paint.Style.Stroke);
        P.StrokeWidth = w * 0.007f;
        P.Color = prev ? col : Pal.Line;
        canvas.DrawRoundRect(c - half, cy - h / 2f, c + half, cy + h / 2f, h / 2f, h / 2f, P);
        Hud.Line(canvas, name, c, cy + size * 0.34f, size, col, Pal.Body, maxW, bold: true);
        int n = St.Names.Count;
        if (prev && n > 1)
        {
            float gap = w * 0.034f, x0 = c - (n - 1) * gap / 2f, y = cy + h / 2f + w * 0.03f;
            P.SetStyle(Paint.Style.Fill);
            for (int i = 0; i < n; i++)
            {
                P.Color = i == St.Focus ? Pal.Warn : Pal.Line;
                canvas.DrawCircle(x0 + i * gap, y, i == St.Focus ? w * 0.012f : w * 0.008f, P);
            }
        }
    }
}
