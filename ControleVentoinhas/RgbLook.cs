using System.Diagnostics;
using System.Globalization;

namespace ControleVentoinhas;

// =====================================================================================
//  Luzes RGB: o cálculo da cor de cada LED a cada instante. É o MESMO código nas luzes
//  de verdade (PC, pelo OpenRGB) e no desenho do gabinete (PC, Linux e celular), então
//  o painel mostra o que as ventoinhas mostram. Sem rosa e sem roxo nos efeitos.
// =====================================================================================

/// <summary>Efeito das luzes. Free = a Central do PC não mexe (fica o que a placa/OpenRGB já tinha).</summary>
public enum RgbEffect { Free, Off, Static, Breathing, Temperature, Wave }

/// <summary>Cor de LED (sem transparência).</summary>
public readonly record struct RgbColor(byte R, byte G, byte B)
{
    public static readonly RgbColor Black = new(0, 0, 0);
    public static readonly RgbColor Alert = new(255, 24, 24);

    public string Hex => $"#{R:X2}{G:X2}{B:X2}";
    public bool IsBlack => R == 0 && G == 0 && B == 0;

    public static RgbColor? Parse(string? hex)
    {
        var s = (hex ?? "").Trim().TrimStart('#');
        if (s.Length != 6 || !uint.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint v)) return null;
        return new RgbColor((byte)(v >> 16), (byte)(v >> 8), (byte)v);
    }

    public RgbColor Scale(float k)
    {
        k = Math.Clamp(k, 0f, 1f);
        return new((byte)(R * k + 0.5f), (byte)(G * k + 0.5f), (byte)(B * k + 0.5f));
    }

    public static RgbColor Mix(RgbColor a, RgbColor b, float t)
    {
        t = Math.Clamp(t, 0f, 1f);
        return new((byte)(a.R + (b.R - a.R) * t + 0.5f), (byte)(a.G + (b.G - a.G) * t + 0.5f), (byte)(a.B + (b.B - a.B) * t + 0.5f));
    }

    /// <summary>Cor pura de um matiz (0 = vermelho, 60 = amarelo, 120 = verde, 180 = ciano, 240 = azul).</summary>
    public static RgbColor FromHue(float hue)
    {
        float h = ((hue % 360f) + 360f) % 360f / 60f;
        float x = 1 - MathF.Abs(h % 2 - 1);
        var (r, g, b) = (int)h switch
        {
            0 => (1f, x, 0f), 1 => (x, 1f, 0f), 2 => (0f, 1f, x),
            3 => (0f, x, 1f), 4 => (x, 0f, 1f), _ => (1f, 0f, x),
        };
        return new((byte)(r * 255 + 0.5f), (byte)(g * 255 + 0.5f), (byte)(b * 255 + 0.5f));
    }

    /// <summary>Diferença perceptível entre duas cores (0 a 255).</summary>
    public static int Distance(RgbColor a, RgbColor b) =>
        Math.Max(Math.Abs(a.R - b.R), Math.Max(Math.Abs(a.G - b.G), Math.Abs(a.B - b.B)));
}

/// <summary>
/// O que as luzes mostram: efeito, cor, brilho (0 a 1), velocidade (0 a 1), temperatura do efeito Temperatura,
/// alerta (pisca em vermelho) e apagado (desligado ou horário da noite). <see cref="At"/> dá a cor de um LED
/// na posição <c>pos</c> (0 a 1 ao longo da fita) no instante <c>t</c> (segundos).
/// </summary>
public sealed record RgbLook(RgbEffect Effect, RgbColor Color, float Brightness = 1, float Speed = 0.5f,
    float? Temp = null, bool Alert = false, bool Dark = false)
{
    /// <summary>Cores do efeito Temperatura: azul frio, ciano, verde, amarelo, laranja e vermelho quente.</summary>
    static readonly (float T, RgbColor C)[] TempStops =
    {
        (35, new(0, 110, 255)), (45, new(0, 200, 230)), (55, new(0, 220, 90)),
        (65, new(254, 221, 0)), (75, new(255, 120, 0)), (85, new(255, 24, 24)),
    };

    /// <summary>Matiz máximo da Onda: vai do vermelho ao azul e volta (nunca passa pelo roxo).</summary>
    public const float WaveMaxHue = 220;

    /// <summary>Monta o efeito com o que o PC manda no status (celular e janela do Linux). null = efeito desconhecido.</summary>
    public static RgbLook? From(string? effect, string? color, float brightness, float speed, float? temp, bool alert, bool dark) =>
        RgbNames.Parse(effect) is RgbEffect e
            ? new RgbLook(e, RgbColor.Parse(color) ?? new RgbColor(0, 180, 255), Math.Clamp(brightness, 0, 1), Math.Clamp(speed, 0, 1), temp, alert, dark)
            : null;

    public static RgbColor TempColor(float? temp)
    {
        if (temp is not float v || !float.IsFinite(v)) return TempStops[2].C;
        if (v <= TempStops[0].T) return TempStops[0].C;
        for (int i = 1; i < TempStops.Length; i++)
            if (v <= TempStops[i].T)
            {
                var (t0, c0) = TempStops[i - 1];
                var (t1, c1) = TempStops[i];
                return RgbColor.Mix(c0, c1, (v - t0) / (t1 - t0));
            }
        return TempStops[^1].C;
    }

    /// <summary>Tempo de uma respiração (s): de 6 s (devagar) a 1,2 s (rápido).</summary>
    public float BreathPeriod => 6f - 4.8f * Math.Clamp(Speed, 0, 1);

    /// <summary>Todos os LEDs têm a mesma cor neste efeito (dá para usar o modo "Static" da placa).</summary>
    public bool Uniform => Alert || Dark || Effect is RgbEffect.Off or RgbEffect.Static or RgbEffect.Temperature;

    /// <summary>A cor muda sozinha com o tempo (precisa mandar quadros seguidos).</summary>
    public bool Animated => Alert || (!Dark && Effect is RgbEffect.Breathing or RgbEffect.Wave);

    public RgbColor At(float pos, double t)
    {
        if (Alert)
        {
            // Pisca em vermelho (0,7 s por piscada, com borda suave), visível mesmo com o brilho baixo
            float s = MathF.Sin((float)(t % 0.7 / 0.7) * MathF.Tau);
            float on = Smooth(-0.3f, 0.3f, s);
            return RgbColor.Alert.Scale((0.1f + 0.9f * on) * Math.Max(Brightness, 0.6f));
        }
        if (Dark) return RgbColor.Black;
        float b = Math.Clamp(Brightness, 0, 1);
        switch (Effect)
        {
            case RgbEffect.Off: return RgbColor.Black;
            case RgbEffect.Static: return Color.Scale(b);
            case RgbEffect.Temperature: return TempColor(Temp).Scale(b);
            case RgbEffect.Breathing:
            {
                float p = BreathPeriod;
                float k = 0.5f - 0.5f * MathF.Cos((float)(t % p / p) * MathF.Tau);
                return Color.Scale(b * (0.04f + 0.96f * k * k));
            }
            case RgbEffect.Wave:
            {
                double hz = 0.04 + 0.36 * Math.Clamp(Speed, 0, 1);
                double x = t * hz + pos * 0.8;
                float tri = (float)(1 - Math.Abs(2 * (x - Math.Floor(x)) - 1));   // 0 → 1 → 0
                return RgbColor.FromHue(tri * WaveMaxHue).Scale(b);
            }
            default: return Color.Scale(b);
        }
    }

    static float Smooth(float e0, float e1, float x)
    {
        float t = Math.Clamp((x - e0) / (e1 - e0), 0, 1);
        return t * t * (3 - 2 * t);
    }
}

/// <summary>Nomes na tela e cores prontas (as mesmas no PC, no Linux e no celular). Sem rosa e sem roxo.</summary>
public static class RgbNames
{
    public static readonly (RgbEffect Effect, string Name, string Hint)[] Effects =
    {
        (RgbEffect.Static, "Cor fixa", "Uma cor só, sempre acesa"),
        (RgbEffect.Breathing, "Respirando", "Acende e apaga devagar"),
        (RgbEffect.Temperature, "Temperatura", "Azul frio até vermelho quente"),
        (RgbEffect.Wave, "Onda", "Do vermelho ao azul, andando"),
        (RgbEffect.Off, "Apagado", "Todas as luzes desligadas"),
        (RgbEffect.Free, "Livre", "A Central não mexe nas luzes"),
    };

    public static readonly (string Name, string Hex)[] Presets =
    {
        ("Ciano", "#00B4FF"), ("Azul", "#0050FF"), ("Verde-água", "#00D2B4"), ("Verde Brasil", "#009739"),
        ("Verde", "#00E05A"), ("Amarelo Brasil", "#FEDD00"), ("Laranja", "#FF7A00"), ("Vermelho", "#FF1E1E"), ("Branco", "#FFFFFF"),
    };

    public static string Name(RgbEffect e) => Effects.FirstOrDefault(x => x.Effect == e).Name ?? e.ToString();

    public static RgbEffect? Parse(string? s) =>
        Enum.TryParse<RgbEffect>(s?.Trim(), true, out var e) && Enum.IsDefined(e) ? e : null;
}

/// <summary>
/// As luzes do gabinete no desenho (PC, Linux e celular). Com <see cref="Look"/> definido, o desenho usa as cores
/// das luzes de verdade; sem ele (null), as cores enfeitadas de sempre. Troca de cor/efeito passa suave (0,6 s).
/// Seguro para ler de qualquer linha (o desenho roda noutra linha no PC).
/// </summary>
public static class CaseLights
{
    static readonly Stopwatch Clock = Stopwatch.StartNew();
    sealed record State(RgbLook? Look, RgbLook? Prev, double ChangedAt);
    static volatile State _s = new(null, null, -10);

    /// <summary>Segundos desde que o programa abriu (o mesmo relógio para os LEDs e o desenho do PC).</summary>
    public static double Now => Clock.Elapsed.TotalSeconds;

    static double _offset;
    /// <summary>Relógio das luzes no PC (no PC é o próprio Now; no celular e na janela do Linux, acertado pelo status).</summary>
    public static double PcNow => Now + Volatile.Read(ref _offset);

    /// <summary>
    /// Relógio do PC (segundos) que veio no status: o celular e a janela do Linux acertam o passo da respiração e da onda
    /// com as luzes de verdade. Só corrige se escorregou mais de 0,15 s (senão a onda daria pulinhos a cada status).
    /// </summary>
    public static void SyncClock(double pcNow)
    {
        if (!double.IsFinite(pcNow)) return;
        double off = pcNow - Now;
        if (Math.Abs(off - Volatile.Read(ref _offset)) > 0.15) Volatile.Write(ref _offset, off);
    }

    public static RgbLook? Look
    {
        get => _s.Look;
        set
        {
            var s = _s;
            if (Equals(s.Look, value)) return;
            // Só a temperatura mudou um pouco: troca direto (a cor já anda devagar com a média da temperatura)
            if (s.Look is { } a && value is { } b && a with { Temp = b.Temp } == b && RgbColor.Distance(a.At(0, 0), b.At(0, 0)) < 24)
            {
                _s = s with { Look = value };
                return;
            }
            _s = new State(value, s.Look, Now);
        }
    }

    public static bool Active => _s.Look != null;

    /// <summary>Cor do LED na posição pos (0 a 1, dá a volta), ou null para usar as cores enfeitadas.</summary>
    public static RgbColor? At(float pos)
    {
        var s = _s;
        if (s.Look is not { } look) return null;
        double now = Now, t = PcNow;
        pos -= MathF.Floor(pos);
        var c = look.At(pos, t);
        double k = (now - s.ChangedAt) / 0.6;
        if (k >= 1 || s.Prev is not { } prev) return c;
        float e = (float)(k * k * (3 - 2 * k));
        return RgbColor.Mix(prev.At(pos, t), c, e);
    }
}
