using Android.Content;
using Android.Graphics;
using Android.Views;
using AColor = Android.Graphics.Color;
using AView = Android.Views.View;

namespace CentralRelogio;

/// <summary>Cores do relógio: preto absoluto (AMOLED), texto claro, sem rosa nem roxo.</summary>
static class Pal
{
    public static readonly AColor Black = AColor.Black, Text = AColor.ParseColor("#F8FAFC"), Sub = AColor.ParseColor("#9FB0C3"),
        Track = AColor.ParseColor("#17222F"), Cyan = AColor.ParseColor("#22D3EE"), Orange = AColor.ParseColor("#FB923C"),
        Green = AColor.ParseColor("#34D399"), Amber = AColor.ParseColor("#FBBF24"), Red = AColor.ParseColor("#FF5C66"),
        Card = AColor.ParseColor("#0B131D");
    public static readonly Typeface Num = Typeface.Create("sans-serif-condensed", TypefaceStyle.Bold)!;
    public static readonly Typeface Body = Typeface.Create("sans-serif-medium", TypefaceStyle.Normal)!;
}

/// <summary>
/// Mostrador principal, quadrado e simétrico. Padrão: dois arcos espelhados (CPU na esquerda, GPU na direita)
/// com o número dentro de cada um, perfil em cima e situação embaixo. Clean: um anel só, o número da CPU grande
/// e uma linha de situação. Tudo medido em frações da largura, então serve para 40, 44 e 47 mm.
/// </summary>
sealed class DialView : AView
{
    const float Min = 30, Max = 95;
    readonly Paint _p = new(PaintFlags.AntiAlias);
    readonly RectF _r = new();
    float _cpuShown, _gpuShown;

    public float? Cpu, Gpu;
    public bool Online, Alert, Clean;
    public string Profile = "", StatusText = "Conectando…";
    public AColor StatusColor = Pal.Sub;
    /// <summary>Quantos perfis existem e qual está em foco (gira com a coroa). Pontos só aparecem se Count &gt; 1.</summary>
    public int ProfileCount, ProfileIndex;
    public bool Previewing;

    public DialView(Context ctx) : base(ctx) { }

    protected override void OnMeasure(int widthMeasureSpec, int heightMeasureSpec)
    {
        int w = MeasureSpec.GetSize(widthMeasureSpec);
        SetMeasuredDimension(w, w);
    }

    public void Refresh() => PostInvalidateOnAnimation();

    static float Frac(float? t) => t is float v ? Math.Clamp((v - Min) / (Max - Min), 0, 1) : 0;

    static AColor Heat(AColor baseColor, float? t) => t >= 85 ? Pal.Red : t >= 72 ? Pal.Amber : baseColor;

    protected override void OnDraw(Canvas canvas)
    {
        float w = Width, c = w / 2f;
        // Os arcos andam até o valor novo em poucos quadros, em vez de saltar a cada leitura.
        bool moving = false;
        _cpuShown = Ease(_cpuShown, Online ? Frac(Cpu) : 0, ref moving);
        _gpuShown = Ease(_gpuShown, Online ? Frac(Gpu) : 0, ref moving);

        canvas.DrawColor(Pal.Black);
        float stroke = w * 0.05f, rad = w * 0.455f;
        _r.Set(c - rad, c - rad, c + rad, c + rad);
        _p.SetStyle(Paint.Style.Stroke);
        _p.StrokeCap = Paint.Cap.Round;
        _p.StrokeWidth = stroke;

        if (Clean)
        {
            _p.Color = Pal.Track;
            canvas.DrawArc(_r, 135, 270, false, _p);
            if (_cpuShown > 0.005f)
            {
                _p.Color = Alert ? Pal.Red : Heat(Pal.Cyan, Cpu);
                canvas.DrawArc(_r, 135, 270 * _cpuShown, false, _p);
            }
            Text(canvas, Online && Cpu is float cv ? $"{cv:0}" : "--", c, c + w * 0.075f, w * 0.30f, Pal.Text, Pal.Num);
            Text(canvas, "°C CPU", c, c + w * 0.20f, w * 0.062f, Pal.Sub, Pal.Body);
            Text(canvas, Fit(StatusText, w * 0.50f, w * 0.058f), c, c + w * 0.315f, w * 0.058f, StatusColor, Pal.Body);
        }
        else
        {
            // Esquerda (CPU) e direita (GPU): o mesmo arco espelhado, enchendo de baixo para cima.
            _p.Color = Pal.Track;
            canvas.DrawArc(_r, 125, 110, false, _p);
            canvas.DrawArc(_r, 55, -110, false, _p);
            if (_cpuShown > 0.005f)
            {
                _p.Color = Alert ? Pal.Red : Heat(Pal.Cyan, Cpu);
                canvas.DrawArc(_r, 125, 110 * _cpuShown, false, _p);
            }
            if (_gpuShown > 0.005f)
            {
                _p.Color = Alert ? Pal.Red : Heat(Pal.Orange, Gpu);
                canvas.DrawArc(_r, 55, -110 * _gpuShown, false, _p);
            }

            // Perfil em cima, centralizado; pontos mostram a posição enquanto a coroa gira.
            string prof = Profile == "" ? "Sem perfil" : Profile;
            Text(canvas, Fit(prof, w * 0.50f, w * 0.085f), c, w * 0.235f, w * 0.085f, Previewing ? Pal.Amber : Pal.Green, Pal.Body, bold: true);
            if (ProfileCount > 1) Dots(canvas, c, w * 0.30f, w);

            // Números: um dentro de cada arco, no mesmo eixo vertical, com divisória fina no meio.
            float cx = w * 0.30f, cy = c + w * 0.055f;
            Text(canvas, Online && Cpu is float a ? $"{a:0}°" : "--", cx, cy, w * 0.185f, Alert ? Pal.Red : Pal.Text, Pal.Num);
            Text(canvas, Online && Gpu is float b ? $"{b:0}°" : "--", w - cx, cy, w * 0.185f, Alert ? Pal.Red : Pal.Text, Pal.Num);
            Text(canvas, "CPU", cx, cy + w * 0.085f, w * 0.058f, Pal.Cyan, Pal.Body);
            Text(canvas, "GPU", w - cx, cy + w * 0.085f, w * 0.058f, Pal.Orange, Pal.Body);
            _p.SetStyle(Paint.Style.Stroke);
            _p.StrokeWidth = w * 0.006f;
            _p.Color = Pal.Track;
            canvas.DrawLine(c, c - w * 0.09f, c, c + w * 0.11f, _p);

            Text(canvas, Fit(StatusText, w * 0.56f, w * 0.062f), c, w * 0.765f, w * 0.062f, StatusColor, Pal.Body);
            Chevron(canvas, c, w * 0.875f, w);
        }
        if (moving) PostInvalidateOnAnimation();
    }

    static float Ease(float cur, float target, ref bool moving)
    {
        float d = target - cur;
        if (Math.Abs(d) < 0.004f) return target;
        moving = true;
        return cur + d * 0.22f;
    }

    void Dots(Canvas canvas, float c, float y, float w)
    {
        int n = Math.Min(ProfileCount, 7);
        float gap = w * 0.034f, r = w * 0.009f, x0 = c - (n - 1) * gap / 2f;
        _p.SetStyle(Paint.Style.Fill);
        int sel = ProfileCount > 7 ? (int)Math.Round(ProfileIndex * (n - 1) / (float)(ProfileCount - 1)) : ProfileIndex;
        for (int i = 0; i < n; i++)
        {
            _p.Color = i == sel ? (Previewing ? Pal.Amber : Pal.Green) : Pal.Track;
            canvas.DrawCircle(x0 + i * gap, y, i == sel ? r * 1.5f : r, _p);
        }
    }

    void Chevron(Canvas canvas, float c, float y, float w)
    {
        _p.SetStyle(Paint.Style.Stroke);
        _p.StrokeWidth = w * 0.012f;
        _p.StrokeCap = Paint.Cap.Round;
        _p.Color = Pal.Sub;
        float s = w * 0.028f;
        canvas.DrawLine(c - s, y - s * 0.4f, c, y + s * 0.5f, _p);
        canvas.DrawLine(c, y + s * 0.5f, c + s, y - s * 0.4f, _p);
    }

    void Text(Canvas canvas, string s, float x, float baseline, float size, AColor color, Typeface face, bool bold = false)
    {
        _p.SetStyle(Paint.Style.Fill);
        _p.TextAlign = Paint.Align.Center;
        _p.TextSize = size;
        _p.SetTypeface(face);
        _p.FakeBoldText = bold;
        _p.Color = color;
        canvas.DrawText(s, x, baseline, _p);
        _p.FakeBoldText = false;
    }

    /// <summary>Corta o texto com reticências para nunca passar da largura que cabe no círculo.</summary>
    string Fit(string s, float maxW, float size)
    {
        _p.TextSize = size;
        _p.SetTypeface(Pal.Body);
        if (_p.MeasureText(s) <= maxW) return s;
        while (s.Length > 1 && _p.MeasureText(s + "…") > maxW) s = s[..^1];
        return s + "…";
    }
}

/// <summary>Contagem do desligamento: anel que se esvazia, tempo grande no centro. Vermelho no aviso de 30 s.</summary>
sealed class CountdownView : AView
{
    readonly Paint _p = new(PaintFlags.AntiAlias);
    readonly RectF _r = new();
    public int? Remaining;
    public int Total = 1;
    public bool Urgent;
    public string Verb = "Desliga em", Caption = "";

    public CountdownView(Context ctx) : base(ctx) { }

    protected override void OnMeasure(int widthMeasureSpec, int heightMeasureSpec)
    {
        int w = MeasureSpec.GetSize(widthMeasureSpec);
        SetMeasuredDimension(w, w);
    }

    protected override void OnDraw(Canvas canvas)
    {
        float w = Width, c = w / 2f, stroke = w * 0.075f, rad = w / 2f - stroke;
        _r.Set(c - rad, c - rad, c + rad, c + rad);
        var color = Urgent ? Pal.Red : Pal.Amber;
        _p.SetStyle(Paint.Style.Stroke);
        _p.StrokeCap = Paint.Cap.Round;
        _p.StrokeWidth = stroke;
        _p.Color = Pal.Track;
        canvas.DrawArc(_r, -90, 360, false, _p);
        float frac = Remaining is int l ? Math.Clamp(l / (float)Math.Max(1, Total), 0, 1) : 1;
        if (frac > 0.005f) { _p.Color = color; canvas.DrawArc(_r, -90, 360 * frac, false, _p); }
        _p.SetStyle(Paint.Style.Fill);
        _p.TextAlign = Paint.Align.Center;
        _p.SetTypeface(Pal.Body);
        _p.TextSize = w * 0.105f;
        _p.Color = Pal.Sub;
        canvas.DrawText(Verb, c, c - w * 0.15f, _p);
        _p.SetTypeface(Pal.Num);
        _p.TextSize = w * 0.27f;
        _p.Color = Pal.Text;
        canvas.DrawText(Remaining is int s ? PcStore.Clock(s) : "--", c, c + w * 0.13f, _p);
        if (Caption != "")
        {
            _p.SetTypeface(Pal.Body);
            _p.TextSize = w * 0.09f;
            _p.Color = color;
            canvas.DrawText(Caption, c, c + w * 0.30f, _p);
        }
    }
}
