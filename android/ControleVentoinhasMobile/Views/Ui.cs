using System.Runtime.CompilerServices;
using Microsoft.Maui.Controls.Shapes;

namespace ControleVentoinhasMobile.Views;

/// <summary>
/// Paleta e peças visuais no estilo CyberHUD da Central do PC:
/// fundo azul-noite quadriculado, cartões com cantoneiras claras, títulos em caixa alta
/// espaçados e números em fonte de painel. Sem rosa nem roxo.
/// </summary>
public static class Ui
{
    // Mesmos valores do Theme.cs (modo escuro) da Central do PC
    /// <summary>
    /// Preto puro (AMOLED): na tela do S25 pixel preto fica apagado (economiza bateria) e as cores do HUD
    /// ganham mais contraste. Lido ao abrir o app (a troca vale na próxima abertura).
    /// </summary>
    public static readonly bool Amoled = Preferences.Default.Get("amoled", true);
    public static readonly Color Back = Color.FromArgb(Amoled ? "#000000" : "#05080F");
    public static readonly Color Bar = Color.FromArgb(Amoled ? "#000000" : "#080C15");
    public static readonly Color Surface = Color.FromArgb(Amoled ? "#05080D" : "#0A0F1A");
    public static readonly Color Surface2 = Color.FromArgb(Amoled ? "#020305" : "#070B14");
    public static readonly Color Elevated = Color.FromArgb(Amoled ? "#0A111C" : "#0E1624");
    public static readonly Color Border = Color.FromArgb("#1B293A");
    public static readonly Color HudBorder = Color.FromArgb("#193448");
    public static readonly Color HudGrid = Color.FromArgb("#0C1420");
    public static readonly Color HudCorner = Color.FromArgb("#C8E1F0");
    public static readonly Color Text = Color.FromArgb("#F1F5F9");
    public static readonly Color SubText = Color.FromArgb("#94A3B8");
    public static readonly Color Accent = Color.FromArgb("#38BDF8");
    public static readonly Color Accent2 = Color.FromArgb("#3B82F6");
    public static readonly Color OnAccent = Color.FromArgb("#04121C");
    public static readonly Color Warn = Color.FromArgb("#F59E0B");
    public static readonly Color Danger = Color.FromArgb("#F85A64");
    public static readonly Color Good = Color.FromArgb("#10B981");

    /// <summary>Cor de cada componente (igual ao PC).</summary>
    public static readonly Color Orange = Color.FromArgb("#FB923C");
    public static readonly Color Teal = Color.FromArgb("#2DD4BF");
    public static readonly Color Yellow = Color.FromArgb("#FACC15");
    public static readonly Color Blue = Color.FromArgb("#60A5FA");
    public static readonly Color Slate = Color.FromArgb("#94A3B8");

    public static readonly Color Cpu = Accent;
    public static readonly Color Gpu = Orange;
    public static readonly Color Power = Yellow;
    public static readonly Color Fps = Warn;
    public static readonly Color Ram = Blue;

    /// <summary>Cores das linhas dos gráficos (mesma ordem do PC, sem rosa/roxo).</summary>
    public static readonly Color[] Series =
    {
        Accent, Orange, Teal, Blue, Yellow, Good, Warn, Slate, Color.FromArgb("#84CC16"), Danger
    };

    public const string FontBody = "Body", FontHud = "Hud", FontHudBold = "HudBold", FontMono = "Mono", FontMonoBold = "MonoBold";

    public static Color Heat(float? t) => t switch
    {
        null => SubText,
        < 60 => Good,
        < 75 => Warn,
        _ => Danger
    };

    public static Color LoadColor(float? p) => p switch
    {
        null => SubText,
        < 70 => Accent,
        < 90 => Warn,
        _ => Danger
    };

    public static string Temp(float? t) => t is { } v ? $"{v:0}" : "--";
    public static string Num(float? v, string fmt = "0") => v is { } x ? x.ToString(fmt) : "--";

    /// <summary>Cartão HUD: borda fina azulada com cantoneiras claras nos quatro cantos.</summary>
    public static View Card(View content, double padding = 14, Color? accent = null)
    {
        var border = new Border
        {
            BackgroundColor = Surface,
            Stroke = HudBorder,
            StrokeThickness = 1,
            StrokeShape = new RoundRectangle { CornerRadius = 4 },
            Padding = padding,
            Content = content
        };
        var corners = new GraphicsView
        {
            Drawable = new CornersDrawable(accent ?? HudCorner),
            InputTransparent = true,
            BackgroundColor = Colors.Transparent,
        };
        return new Grid { Children = { border, corners } };
    }

    /// <summary>Título de seção: "▍ PERFIL" em caixa alta, espaçado, com traço de destaque.</summary>
    public static View Section(string text, Color? color = null)
    {
        var c = color ?? Accent;
        return new HorizontalStackLayout
        {
            Spacing = 8,
            Margin = new Thickness(0, 16, 0, 8),
            Children =
            {
                new BoxView { WidthRequest = 3, HeightRequest = 14, Color = c, VerticalOptions = LayoutOptions.Center },
                new Label
                {
                    Text = text.ToUpperInvariant(), TextColor = SubText, FontFamily = FontHud, FontSize = 14,
                    CharacterSpacing = 2.2, VerticalOptions = LayoutOptions.Center
                },
            }
        };
    }

    /// <summary>Rótulo pequeno de painel ("CPU · TEMP").</summary>
    public static Label Caption(string text, Color? color = null) => new()
    {
        Text = text.ToUpperInvariant(), TextColor = color ?? SubText, FontFamily = FontHud, FontSize = 13, CharacterSpacing = 1.6
    };

    public static Label Sub(string text = "", double size = 14) => new() { Text = text, TextColor = SubText, FontSize = size, FontFamily = FontBody };

    public static Label Bold(string text = "", double size = 16) => new() { Text = text, FontFamily = FontHudBold, FontSize = size };

    /// <summary>Número grande de painel com unidade menor ("58 °C").</summary>
    public static FormattedString Big(string value, string unit, Color color, double size = 40) => new()
    {
        Spans =
        {
            new Span { Text = value, FontSize = size, FontFamily = FontMonoBold, TextColor = color },
            new Span { Text = unit, FontSize = Math.Max(13, size * 0.4), FontFamily = FontHud, TextColor = color.WithAlpha(0.8f) },
        }
    };

    sealed record BigKey(string Value, string Unit, Color Color, double Size);
    static readonly ConditionalWeakTable<Label, BigKey> BigKeys = new();

    /// <summary>
    /// Como <see cref="Big"/>, mas só troca o texto do rótulo quando algo mudou. Cada troca faz o Android
    /// medir a tela de novo; com o mesmo número a cada segundo isso era trabalho à toa (e travadinhas).
    /// </summary>
    public static void SetBig(Label label, string value, string unit, Color color, double size = 40)
    {
        var key = new BigKey(value, unit, color, size);
        if (BigKeys.TryGetValue(label, out var old) && old == key) return;
        BigKeys.AddOrUpdate(label, key);
        label.FormattedText = Big(value, unit, color, size);
    }

    public static Button Chip(string text, bool on)
    {
        var b = new Button
        {
            Text = text.ToUpperInvariant(),
            FontSize = 14,
            CharacterSpacing = 1,
            CornerRadius = 4,
            Padding = new Thickness(14, 6),
            MinimumHeightRequest = 40,
            Margin = new Thickness(0, 0, 8, 8),
            BorderWidth = 1,
        };
        StyleChip(b, on);
        return b;
    }

    public static void StyleChip(Button b, bool on)
    {
        b.BackgroundColor = on ? Accent : Surface;
        b.TextColor = on ? OnAccent : Text;
        b.BorderColor = on ? Accent : HudBorder;
        b.FontFamily = on ? FontHudBold : FontHud;
    }

    /// <summary>Botão grande de perfil (troca rápida). Fica aceso quando é o perfil ativo.</summary>
    public static Button ProfileTile(string text)
    {
        var b = new Button
        {
            Text = text.ToUpperInvariant(),
            FontSize = 17,
            CharacterSpacing = 1.4,
            CornerRadius = 4,
            Padding = new Thickness(8, 4),
            HeightRequest = 64,
            BorderWidth = 1.5,
            LineBreakMode = LineBreakMode.WordWrap,
        };
        StyleTile(b, false);
        return b;
    }

    public static void StyleTile(Button b, bool on)
    {
        b.BackgroundColor = on ? Accent : Elevated;
        b.TextColor = on ? OnAccent : Text;
        b.BorderColor = on ? Accent : HudBorder;
        b.FontFamily = on ? FontHudBold : FontHud;
    }

    public static Button Outline(string text) => new()
    {
        Text = text.ToUpperInvariant(),
        CharacterSpacing = 1.2,
        BackgroundColor = Surface,
        TextColor = Text,
        BorderColor = HudBorder,
        BorderWidth = 1,
        CornerRadius = 4,
        MinimumHeightRequest = 50,
        FontFamily = FontHud,
        FontSize = 15,
    };

    public static View Banner(string text) => new Border
    {
        BackgroundColor = Danger.WithAlpha(0.16f),
        Stroke = Danger,
        StrokeThickness = 1.5,
        StrokeShape = new RoundRectangle { CornerRadius = 4 },
        Padding = new Thickness(14, 10),
        Margin = new Thickness(0, 4, 0, 8),
        Content = new Label { Text = text, TextColor = Danger, FontFamily = FontHudBold, FontSize = 15 }
    };

    /// <summary>Barra fina horizontal (uso %, velocidade).</summary>
    public static ProgressBar Meter(Color color) => new()
    {
        ProgressColor = color, BackgroundColor = Surface2, HeightRequest = 5, Margin = new Thickness(0, 6, 0, 0)
    };

    /// <summary>Fundo quadriculado de painel, atrás do conteúdo da página.</summary>
    public static View WithGrid(View content) => new Grid
    {
        BackgroundColor = Back,
        Children =
        {
            new GraphicsView { Drawable = new GridDrawable(), InputTransparent = true },
            content
        }
    };

    public static Page? CurrentPage =>
        Application.Current?.Windows.FirstOrDefault()?.Page is { } p
            ? (p as Shell)?.CurrentPage ?? (p as NavigationPage)?.CurrentPage ?? p
            : null;

    public static Task Toast(string message) =>
        CurrentPage?.DisplayAlertAsync("Central do PC", message, "OK") ?? Task.CompletedTask;

    /// <summary>Aviso curto que some sozinho (não trava a tela como o <see cref="Toast"/>).</summary>
    public static void Snack(string message) => MainThread.BeginInvokeOnMainThread(() =>
    {
#if ANDROID
        try { Android.Widget.Toast.MakeText(Android.App.Application.Context, message, Android.Widget.ToastLength.Short)?.Show(); }
        catch { }
#endif
    });
}

/// <summary>Cantoneiras em "L" nos quatro cantos de um cartão (traço de 2, ponta quadrada).</summary>
sealed class CornersDrawable(Color color) : IDrawable, IHudDrawable
{
    readonly ControleVentoinhas.Rgba _c = color.ToRgba();

    public void Draw(ICanvas canvas, RectF r) => Hud.Draw(canvas, r, this);

    public void DrawHud(ControleVentoinhas.IHudCanvas c, RectF r)
    {
        // Retângulos cheios no lugar das linhas: os mesmos pixels, sem criar um caminho por linha
        const float len = 12, a = len + 2;
        float l = r.Left, t = r.Top, rt = r.Right, b = r.Bottom;
        c.FillRect(l, t, a, 2, _c); c.FillRect(l, t, 2, a, _c);
        c.FillRect(rt - a, t, a, 2, _c); c.FillRect(rt - 2, t, 2, a, _c);
        c.FillRect(l, b - 2, a, 2, _c); c.FillRect(l, b - a, 2, a, _c);
        c.FillRect(rt - a, b - 2, a, 2, _c); c.FillRect(rt - 2, b - a, 2, a, _c);
    }
}

/// <summary>Quadriculado de fundo (linhas a cada 28 px).</summary>
sealed class GridDrawable : IDrawable, IHudDrawable
{
    float[] _segs = Array.Empty<float>();
    RectF _for;

    public void Draw(ICanvas canvas, RectF r) => Hud.Draw(canvas, r, this);

    public void DrawHud(ControleVentoinhas.IHudCanvas c, RectF r)
    {
        // Todas as linhas numa chamada só
        if (_for != r)
        {
            _for = r;
            int nx = r.Width > 0 ? (int)MathF.Ceiling(r.Width / 28) : 0, ny = r.Height > 0 ? (int)MathF.Ceiling(r.Height / 28) : 0;
            _segs = new float[(nx + ny) * 4];
            int i = 0;
            for (float x = 0; x < r.Width && i + 3 < _segs.Length; x += 28) { _segs[i++] = x; _segs[i++] = 0; _segs[i++] = x; _segs[i++] = r.Height; }
            for (float y = 0; y < r.Height && i + 3 < _segs.Length; y += 28) { _segs[i++] = 0; _segs[i++] = y; _segs[i++] = r.Width; _segs[i++] = y; }
            if (i < _segs.Length) Array.Resize(ref _segs, i);
        }
        c.Lines(_segs, Hud.Grid, 1);
    }
}

/// <summary>Medidor em arco (270°) com valor no meio. Usado no modo jogo.</summary>
public sealed class ArcGauge : Grid
{
    readonly ArcDrawable _arc = new();
    readonly GraphicsView _view;
    readonly Label _value = new() { FontFamily = Ui.FontMonoBold, HorizontalTextAlignment = TextAlignment.Center };
    readonly Label _unit = new() { FontFamily = Ui.FontHud, TextColor = Ui.SubText, HorizontalTextAlignment = TextAlignment.Center };
    readonly Label _label = new() { FontFamily = Ui.FontHudBold, TextColor = Ui.Text, HorizontalTextAlignment = TextAlignment.Center, CharacterSpacing = 1.5 };

    readonly VerticalStackLayout _texts;
    readonly SmoothValue _fraction;

    public ArcGauge(double size)
    {
        _view = new GraphicsView { Drawable = _arc, BackgroundColor = Colors.Transparent, InputTransparent = true };
        // O arco desliza até o valor novo no ritmo da tela, em vez de pular a cada leitura
        _fraction = new SmoothValue(f => { _arc.Fraction = f; _view.Invalidate(); }, 0.15f, 0.0006f, _view);
        _texts = new VerticalStackLayout { VerticalOptions = LayoutOptions.Center, Spacing = -2, Children = { _value, _unit, _label } };
        Children.Add(_view);
        Children.Add(_texts);
        Resize(size);
    }

    public void Resize(double size)
    {
        WidthRequest = HeightRequest = size;
        _value.FontSize = size * 0.22;
        _unit.FontSize = size * 0.095;
        _label.FontSize = size * 0.095;
        _texts.Margin = new Thickness(0, size * 0.06, 0, 0);
        _view.Invalidate();
    }

    public void Set(float? value, float max, string text, string unit, string label, Color color)
    {
        _value.Text = text; _value.TextColor = color;
        _unit.Text = unit; _label.Text = label.ToUpperInvariant();
        float frac = value is { } v ? Math.Clamp(v / max, 0, 1) : 0;
        if (_arc.Color != color) { _arc.Color = color; _view.Invalidate(); }
        _fraction.Set(frac);
    }

    /// <summary>Arco desenhado como faixa cheia (pontas retas), direto no Canvas do Android.</summary>
    sealed class ArcDrawable : IDrawable, IHudDrawable
    {
        public float Fraction;
        public Color Color = Ui.Accent;
        float[] _ring = new float[8];
        readonly float[] _ticks = new float[11 * 4];

        public void Draw(ICanvas canvas, RectF r) => Hud.Draw(canvas, r, this);

        public void DrawHud(ControleVentoinhas.IHudCanvas c, RectF r)
        {
            float size = Math.Min(r.Width, r.Height);
            float stroke = Math.Max(6, size * 0.07f);
            float cx = r.Center.X, cy = r.Center.Y;
            float rad = size / 2 - stroke - 6;
            if (rad <= 1) return;

            // Fundo: 270°, de 225° (embaixo à esquerda) até -45° (embaixo à direita), passando por cima
            Ring(c, cx, cy, rad, stroke, 225, -45, Hud.Surface2);

            // Marcas a cada 27° (a ponta redonda do traço fica dentro do comprimento de antes)
            float r1 = rad + stroke / 2 + 2 + 0.75f, r2 = rad + stroke / 2 + 2 + 5 - 0.75f;
            for (int i = 0; i <= 10; i++)
            {
                double a = (225 - 27 * i) * Math.PI / 180;
                float co = (float)Math.Cos(a), si = (float)Math.Sin(a);
                _ticks[i * 4] = cx + r1 * co; _ticks[i * 4 + 1] = cy - r1 * si;
                _ticks[i * 4 + 2] = cx + r2 * co; _ticks[i * 4 + 3] = cy - r2 * si;
            }
            c.Lines(_ticks, Hud.HudBorder, 1.5f);

            if (Fraction > 0.001f) Ring(c, cx, cy, rad, stroke, 225, 225 - 270 * Math.Min(1, Fraction), Color.ToRgba());
        }

        /// <summary>Faixa do arco de a0 até a1 (graus, sentido anti-horário positivo, y para cima).</summary>
        void Ring(ControleVentoinhas.IHudCanvas c, float cx, float cy, float rad, float stroke, float a0, float a1, ControleVentoinhas.Rgba color)
        {
            int n = Math.Max(2, (int)MathF.Ceiling(Math.Abs(a1 - a0) / 4f));
            int need = (n + 1) * 4;
            if (_ring.Length < need) _ring = new float[need];
            float ro = rad + stroke / 2, ri = rad - stroke / 2;
            for (int i = 0; i <= n; i++)
            {
                double a = (a0 + (a1 - a0) * i / n) * Math.PI / 180;
                float co = (float)Math.Cos(a), si = (float)Math.Sin(a);
                // Borda de fora na ida, borda de dentro na volta
                _ring[i * 2] = cx + ro * co; _ring[i * 2 + 1] = cy - ro * si;
                int j = (2 * n + 1 - i) * 2;
                _ring[j] = cx + ri * co; _ring[j + 1] = cy - ri * si;
            }
            c.FillPoly(_ring.AsSpan(0, need), color);
        }
    }
}
