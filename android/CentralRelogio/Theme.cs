using Android.Content;
using Android.Graphics;
using Android.OS;
using AColor = Android.Graphics.Color;

namespace CentralRelogio;

/// <summary>Um tema de cores: Primary = CPU, Secondary = GPU, Accent = perfil e destaques.</summary>
sealed record RelogioTheme(string Id, string Name, AColor Primary, AColor Secondary, AColor Accent);

/// <summary>
/// Cores do relógio: preto absoluto (#000000, AMOLED), texto claro e um tema de três cores. Sem rosa nem roxo.
/// O tema fica salvo e vale no app, no bloco e na complicação.
/// </summary>
static class Pal
{
    public static readonly AColor Black = AColor.ParseColor("#000000"), Text = AColor.ParseColor("#F8FAFC"),
        Sub = AColor.ParseColor("#9FB0C3"), Track = AColor.ParseColor("#15202C"), Line = AColor.ParseColor("#233245"),
        Bad = AColor.ParseColor("#FF5C66"), Good = AColor.ParseColor("#34D399"), Warn = AColor.ParseColor("#FBBF24");

    public static readonly RelogioTheme[] Themes =
    {
        new("padrao", "Padrão", AColor.ParseColor("#22D3EE"), AColor.ParseColor("#FBBF24"), AColor.ParseColor("#34D399")),
        new("cruzeiro", "Cruzeiro", AColor.ParseColor("#3D7BFF"), AColor.ParseColor("#F1F5FF"), AColor.ParseColor("#8DB6FF")),
        new("selecao", "Seleção Brasileira", AColor.ParseColor("#19C25B"), AColor.ParseColor("#FEDD00"), AColor.ParseColor("#5B9BFF")),
        // Relatividade: desvio para o azul (CPU) e para o vermelho (GPU), com o destaque em branco.
        new("relatividade", "Relatividade", AColor.ParseColor("#60A5FA"), AColor.ParseColor("#FB923C"), AColor.ParseColor("#F8FAFC")),
        // Grafite: prata e aço azulado, quase monocromático, para quem quer o mostrador mais sóbrio.
        new("grafite", "Grafite", AColor.ParseColor("#E6EBF1"), AColor.ParseColor("#7FA3C7"), AColor.ParseColor("#CBD5E1")),
    };

    public static RelogioTheme Cur = Themes[0];
    public static AColor Primary => Cur.Primary;
    public static AColor Secondary => Cur.Secondary;
    public static AColor Accent => Cur.Accent;

    public static readonly Typeface Num = Typeface.Create("sans-serif-condensed", TypefaceStyle.Bold)!;
    public static readonly Typeface Body = Typeface.Create("sans-serif-medium", TypefaceStyle.Normal)!;

    public static void Load(Context ctx)
    {
        string id = PcStore.P(ctx).GetString("theme", "padrao") ?? "padrao";
        Cur = Themes.FirstOrDefault(t => t.Id == id) ?? Themes[0];
    }

    public static void Next(Context ctx)
    {
        int i = Array.IndexOf(Themes, Cur);
        Cur = Themes[(i + 1) % Themes.Length];
        PcStore.P(ctx).Edit()!.PutString("theme", Cur.Id)!.Apply();
    }

    public static AColor Tint(AColor c, int alpha) => AColor.Argb(alpha, c.R, c.G, c.B);

    /// <summary>Quente demais: troca a cor do anel por vermelho.</summary>
    public static AColor Heat(AColor c, float? t) => t >= 85 ? Bad : c;
}

/// <summary>Texto que sempre cabe: reduz a letra (ou quebra em duas linhas) em vez de cortar com reticências.</summary>
static class Hud
{
    static readonly Paint P = new(PaintFlags.AntiAlias);

    static void Set(float size, AColor col, Typeface face, bool bold = false)
    {
        P.SetStyle(Paint.Style.Fill);
        P.TextAlign = Paint.Align.Center;
        P.SetTypeface(face);
        P.FakeBoldText = bold;
        P.TextSize = size;
        P.Color = col;
    }

    public static float Measure(string s, float size, Typeface face) { Set(size, AColor.White, face); return P.MeasureText(s); }

    /// <summary>Uma linha, centrada em cx, com a base em baseline. Se passar de maxW, a letra diminui. Devolve a largura usada.</summary>
    public static float Line(Canvas c, string s, float cx, float baseline, float size, AColor col, Typeface face, float maxW = 0, bool bold = false)
    {
        Set(size, col, face, bold);
        float wd = P.MeasureText(s);
        if (maxW > 0 && wd > maxW) { P.TextSize = size * maxW / wd; wd = maxW; }
        c.DrawText(s, cx, baseline, P);
        P.FakeBoldText = false;
        return wd;
    }

    /// <summary>Texto centrado em cy; com mais de uma palavra e sem caber, quebra em duas linhas.</summary>
    public static void Block(Canvas c, string s, float cx, float cy, float size, AColor col, Typeface face, float maxW, bool bold = false)
    {
        Set(size, col, face, bold);
        if (P.MeasureText(s) <= maxW || !s.Contains(' ')) { Line(c, s, cx, cy + size * 0.35f, size, col, face, maxW, bold); return; }
        int mid = s.Length / 2, best = -1;
        for (int i = 0; i < s.Length; i++)
            if (s[i] == ' ' && (best < 0 || Math.Abs(i - mid) < Math.Abs(best - mid))) best = i;
        string a = s[..best], b = s[(best + 1)..];
        float sz = size * 0.92f;
        Line(c, a, cx, cy - sz * 0.12f, sz, col, face, maxW, bold);
        Line(c, b, cx, cy + sz * 0.98f, sz, col, face, maxW, bold);
    }

    public static void Haptic(Android.Views.View v, bool strong = false)
    {
        try
        {
            v.PerformHapticFeedback(strong && Build.VERSION.SdkInt >= BuildVersionCodes.R ? Android.Views.FeedbackConstants.Confirm : Android.Views.FeedbackConstants.ClockTick);
        }
        catch { }
    }
}

/// <summary>O que as três telas mostram e como avisam o app: uma só fonte da verdade.</summary>
sealed class HudState
{
    public PcStore.Snapshot S = new();
    public List<string> Names = new() { "BIOS (auto)" };
    public int Focus;
    public long PreviewUntil;
    public bool Clean, Alerts, HasDirect, Paired = true;
    public string Mode = "auto";
    /// <summary>Duração do perfil escolhido na aba Perfis: 0 = permanente, senão minutos.</summary>
    public int Duration;
    /// <summary>Perfil a que o relógio volta e quando (ms desde 1970); null/0 = sem volta marcada.</summary>
    public string? TimerPrev;
    public long TimerAt;
    /// <summary>Reiniciar no outro sistema: o que o PC disse e o pedido em andamento (sistema e nome), se houver.</summary>
    public BootInfo Boot = BootInfo.None;
    public (string Target, string Label)? Switching;
    /// <summary>Ligando o PC pelo Wake-on-LAN (espera ele responder); sem aviso de 30 s; trava do pulso.</summary>
    public bool Waking, SkipTimer, WristLock = true;
    public string? Armed;
    public long ArmedUntil;
    public string? Msg;
    public AColor MsgColor = Pal.Good;
    public long MsgUntil;

    public static long Now => SystemClock.ElapsedRealtime();
    public bool Previewing => Now < PreviewUntil && Focus >= 0 && Focus < Names.Count;
    public int Current => S.Paused ? 0 : Math.Max(0, Names.IndexOf(S.Profile));
    public int Shown => Previewing ? Focus : Current;
    public string ShownName => Names[Math.Clamp(Shown, 0, Names.Count - 1)];
    public bool ArmedNow(string a) => Armed == a && Now < ArmedUntil;
    public string? FlashNow => Now < MsgUntil ? Msg : null;

    // As telas pedem; o app executa.
    public Action<int>? StepProfile;
    public Action<string>? Power;
    public Action? ToggleClean;
    public Action<string>? Setting;
    public Action? Test;
    public Action<int>? PickProfile, PickDuration;
    public Action? KeepProfile;
}
