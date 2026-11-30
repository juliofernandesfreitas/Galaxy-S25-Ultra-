using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Threading;

namespace CentralDoPC.Janela;

/// <summary>
/// Cores e fontes do tema CyberHUD (as mesmas do programa do Windows) e atalhos para montar a tela.
/// Nunca rosa nem roxo.
/// </summary>
public static class Hud
{
    public static bool Dark { get; set; } = true;

    static Color C(byte r, byte g, byte b) => Color.FromRgb(r, g, b);
    static Color D(Color dark, Color light) => Dark ? dark : light;

    public static Color Back => D(C(5, 8, 15), C(244, 246, 250));
    public static Color Bar => D(C(8, 12, 21), Colors.White);
    public static Color Surface => D(C(10, 15, 26), Colors.White);
    public static Color Surface2 => D(C(7, 11, 20), C(240, 242, 247));
    public static Color Hover => D(C(19, 30, 46), C(229, 233, 241));
    public static Color Elevated => D(C(14, 22, 36), C(232, 238, 247));
    public static Color Border => D(C(27, 41, 58), C(227, 231, 239));
    public static Color Text => D(C(241, 245, 249), C(23, 26, 33));
    public static Color SubText => D(C(148, 163, 184), C(102, 112, 133));
    public static Color Grid => D(C(22, 32, 46), C(234, 237, 243));
    public static Color Accent => D(C(56, 189, 248), C(2, 132, 199));
    public static Color Accent2 => D(C(59, 130, 246), C(37, 99, 235));
    public static Color HudGrid => D(C(12, 20, 32), C(232, 237, 245));
    public static Color HudBorder => D(C(25, 52, 72), C(200, 214, 230));
    public static Color HudCorner => D(C(200, 225, 240), C(90, 120, 150));
    public static Color Warn => C(245, 158, 11);
    public static Color Danger => D(C(239, 68, 68), C(220, 38, 38));
    public static Color Good => D(C(16, 185, 129), C(22, 163, 100));

    public static Color Blue => D(C(96, 165, 250), C(37, 99, 235));
    public static Color Teal => D(C(45, 212, 191), C(13, 148, 136));
    public static Color Orange => D(C(251, 146, 60), C(234, 88, 12));
    public static Color Sky => D(C(56, 189, 248), C(2, 132, 199));
    public static Color Lime => D(C(16, 185, 129), C(5, 150, 105));
    public static Color Yellow => D(C(245, 158, 11), C(202, 138, 4));
    public static Color Red => D(C(239, 68, 68), C(220, 38, 38));
    public static Color Slate => D(C(148, 163, 184), C(100, 116, 139));

    /// <summary>Cores do Brasil nas chaves da aba Sensores (pedido do Júlio).</summary>
    public static readonly Color BrasilAmarelo = Color.Parse("#FEDD00");
    public static readonly Color BrasilVerde = Color.Parse("#009739");

    public static Color Cpu => Sky;
    public static Color Gpu => Lime;
    public static Color Board => Yellow;
    public static Color Drive => Blue;
    public static Color ModeAuto => Teal;
    public static Color ModeManual => Orange;
    public static Color ModeCurve => Blue;

    public static Color FanColor(int i) => (i % 6) switch { 0 => Lime, 1 => Sky, 2 => Orange, 3 => Yellow, 4 => Blue, _ => Teal };

    public static readonly Color[] Series =
    {
        C(56, 189, 248), C(132, 204, 22), C(16, 185, 129), C(245, 158, 11), C(251, 146, 60), C(45, 212, 191),
        C(96, 165, 250), C(148, 163, 184), C(250, 204, 21),
    };

    public static Color Mix(Color a, Color b, double t)
    {
        t = Math.Clamp(t, 0, 1);
        return Color.FromArgb((byte)(a.A + (b.A - a.A) * t), (byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));
    }

    public static Color Alpha(Color c, double a) => Color.FromArgb((byte)Math.Clamp(a * 255, 0, 255), c.R, c.G, c.B);

    /// <summary>Verde → amarelo → laranja → vermelho (0 a 1).</summary>
    public static Color Ramp(double t)
    {
        t = Math.Clamp(t, 0, 1);
        return t < .4 ? Mix(Good, Yellow, t / .4) : t < .7 ? Mix(Yellow, Orange, (t - .4) / .3) : Mix(Orange, Red, (t - .7) / .3);
    }

    /// <summary>Cor contínua pela temperatura (35 °C verde, 85 °C vermelho).</summary>
    public static Color Heat(float? t) => t is float v ? Ramp((v - 35) / 50.0) : SubText;

    // ---------- Pincéis (guardados: o tema não muda com a janela aberta) ----------

    static readonly Dictionary<uint, ISolidColorBrush> Brushes = new();
    public static ISolidColorBrush B(Color c)
    {
        uint k = c.ToUInt32();
        if (!Brushes.TryGetValue(k, out var b)) Brushes[k] = b = new ImmutableSolidColorBrush(c);
        return b;
    }

    // ---------- Fontes ----------

    /// <summary>Títulos e números grandes (estilo painel).</summary>
    public static readonly FontFamily Title = new("avares://centraldopc/Fontes#Rajdhani");
    /// <summary>Números e etiquetas técnicas.</summary>
    public static readonly FontFamily Mono = new("avares://centraldopc/Fontes#JetBrains Mono");
    public static readonly FontFamily Body = new("fonts:Inter#Inter");

    // ---------- Atalhos de tela ----------

    public static TextBlock T(string text, double size = 13, Color? color = null, FontWeight weight = FontWeight.Normal, FontFamily? font = null, bool wrap = false) => new()
    {
        Text = text, FontSize = size, Foreground = B(color ?? Text), FontWeight = weight, FontFamily = font ?? Body,
        TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap, TextTrimming = wrap ? TextTrimming.None : TextTrimming.CharacterEllipsis,
        VerticalAlignment = VerticalAlignment.Center,
    };

    public static TextBlock Sub(string text, double size = 12, bool wrap = true) => T(text, size, SubText, wrap: wrap);
    public static TextBlock Head(string text, double size = 15, Color? color = null) => T(text.ToUpperInvariant(), size, color, FontWeight.Bold, Title);
    public static TextBlock Num(string text, double size = 22, Color? color = null) => T(text, size, color, FontWeight.Bold, Mono);

    /// <summary>Etiqueta pequena colorida (ex.: "Fan #1", "Manual").</summary>
    public static Border Chip(string text, Color c, bool mono = true, double size = 10.5) => new()
    {
        Background = B(Alpha(c, .13)), BorderBrush = B(Alpha(c, .55)), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(5),
        Padding = new Thickness(7, 2), VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left,
        Child = T(text, size, Mix(c, Text, Dark ? .15 : 0), FontWeight.SemiBold, mono ? Mono : Body),
    };

    /// <summary>Título de cartão: bolinha acesa + texto em maiúsculas + linha de subtítulo opcional.</summary>
    public static Control CardTitle(string title, string? sub = null, Color? dot = null)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        row.Children.Add(new Border { Width = 7, Height = 7, CornerRadius = new CornerRadius(4), Background = B(dot ?? Good), VerticalAlignment = VerticalAlignment.Center,
            BoxShadow = new BoxShadows(new BoxShadow { Blur = 8, Color = Alpha(dot ?? Good, .8) }) });
        row.Children.Add(Head(title, 14.5));
        if (sub == null) return row;
        var st = new StackPanel { Spacing = 1 };
        st.Children.Add(row);
        st.Children.Add(T(sub, 10.5, SubText, font: Mono));
        return st;
    }

    public static Button Btn(string text, Icone.Tipo icon = Icone.Tipo.Nenhum, Color? accent = null, bool primary = false)
    {
        var c = accent ?? Accent;
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7 };
        if (icon != Icone.Tipo.Nenhum) content.Children.Add(new Icone(icon, primary ? Colors.White : Mix(c, Text, .25)) { Width = 14, Height = 14 });
        content.Children.Add(T(text, 12.5, primary ? Colors.White : Text, FontWeight.SemiBold));
        var b = new Button
        {
            Content = content, Padding = new Thickness(12, 7), CornerRadius = new CornerRadius(8),
            Background = B(primary ? c : Surface2), BorderBrush = B(primary ? Mix(c, Colors.White, .2) : HudBorder), BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center, Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand),
        };
        b.Classes.Add(primary ? "primario" : "hud");
        return b;
    }

    /// <summary>Botão só com ícone (com dica ao passar o mouse).</summary>
    public static Button IconBtn(Icone.Tipo icon, string tip, Color? c = null)
    {
        var b = new Button
        {
            Content = new Icone(icon, c ?? SubText) { Width = 15, Height = 15 }, Padding = new Thickness(7), CornerRadius = new CornerRadius(7),
            Background = B(Surface2), BorderBrush = B(HudBorder), BorderThickness = new Thickness(1),
            Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand),
        };
        b.Classes.Add("hud");
        ToolTip.SetTip(b, tip);
        return b;
    }

    /// <summary>Chave liga/desliga com a cor pedida (ex.: amarelo Brasil).</summary>
    public static ToggleSwitch Toggle(bool on, Color? color = null)
    {
        var c = color ?? Accent;
        var t = new ToggleSwitch { IsChecked = on, OnContent = null, OffContent = null, MinWidth = 0, VerticalAlignment = VerticalAlignment.Center };
        t.Resources["ToggleSwitchFillOn"] = B(c);
        t.Resources["ToggleSwitchFillOnPointerOver"] = B(Mix(c, Colors.White, .12));
        t.Resources["ToggleSwitchFillOnPressed"] = B(Mix(c, Colors.Black, .12));
        t.Resources["ToggleSwitchStrokeOn"] = B(c);
        t.Resources["ToggleSwitchKnobFillOn"] = B(c.R * 0.299 + c.G * 0.587 + c.B * 0.114 > 160 ? Color.FromRgb(20, 24, 32) : Colors.White);
        t.Resources["ToggleSwitchKnobFillOnPointerOver"] = t.Resources["ToggleSwitchKnobFillOn"];
        t.Resources["ToggleSwitchFillOff"] = B(Surface2);
        t.Resources["ToggleSwitchStrokeOff"] = B(HudBorder);
        return t;
    }

    public static StackPanel Row(double spacing = 8, params Control[] items)
    {
        var s = new StackPanel { Orientation = Orientation.Horizontal, Spacing = spacing, VerticalAlignment = VerticalAlignment.Center };
        foreach (var i in items) s.Children.Add(i);
        return s;
    }

    public static StackPanel Col(double spacing = 8, params Control[] items)
    {
        var s = new StackPanel { Spacing = spacing };
        foreach (var i in items) s.Children.Add(i);
        return s;
    }

    /// <summary>Linha "rótulo ............ controle" das configurações.</summary>
    public static Grid Field(string label, Control control, string? help = null)
    {
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(0, 2) };
        var left = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
        left.Children.Add(T(label, 13, Text, FontWeight.Medium));
        if (help != null) left.Children.Add(Sub(help, 11.5));
        g.Children.Add(left);
        control.VerticalAlignment = VerticalAlignment.Center;
        Avalonia.Controls.Grid.SetColumn(control, 1);
        g.Children.Add(control);
        return g;
    }

    public static ComboBox Combo(IEnumerable<string> items, int selected = 0, double width = 180)
    {
        var c = new ComboBox { ItemsSource = items.ToList(), SelectedIndex = selected, Width = width, VerticalAlignment = VerticalAlignment.Center };
        return c;
    }

    /// <summary>Ícone à esquerda e o conteúdo ocupando o resto (o texto quebra a linha).</summary>
    public static Grid ComIcone(Control icon, Control content, double gap = 10)
    {
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        icon.Margin = new Thickness(0, 1, gap, 0);
        icon.VerticalAlignment = VerticalAlignment.Top;
        g.Children.Add(icon);
        Avalonia.Controls.Grid.SetColumn(content, 1);
        g.Children.Add(content);
        return g;
    }

    public static Border Separator() => new() { Height = 1, Background = B(HudBorder), Margin = new Thickness(0, 6) };

    // ---------- Mensagens rápidas ----------

    /// <summary>Abre um arquivo ou endereço com o programa padrão do Linux.</summary>
    public static void Open(string pathOrUrl)
    {
        try { Process.Start(new ProcessStartInfo("xdg-open", pathOrUrl) { UseShellExecute = false }); } catch { }
    }

    public static string F(float? v, string fmt = "0", string none = "—") => v is float f && float.IsFinite(f) ? f.ToString(fmt) : none;
}

/// <summary>Relógio único das animações (60 quadros/s) que para sozinho quando nada se mexe.</summary>
public static class Anim
{
    static readonly Stopwatch Clock = Stopwatch.StartNew();
    static readonly List<Func<double, bool>> Items = new();
    static DispatcherTimer? _timer;
    static double _last;

    public static double Now => Clock.Elapsed.TotalSeconds;

    public static void Run(Func<double, bool> step)
    {
        if (Items.Contains(step)) return;
        Items.Add(step);
        if (_timer == null)
        {
            _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(16), DispatcherPriority.Render, (_, _) => Tick());
            _last = Now;
        }
        if (!_timer.IsEnabled) { _last = Now; _timer.Start(); }
    }

    static void Tick()
    {
        double now = Now, dt = Math.Clamp(now - _last, 0.001, 0.1);
        _last = now;
        for (int i = Items.Count - 1; i >= 0; i--)
        {
            bool keep;
            try { keep = Items[i](dt); } catch { keep = false; }
            if (!keep) Items.RemoveAt(i);
        }
        if (Items.Count == 0) _timer?.Stop();
    }
}

/// <summary>Valor que desliza até o alvo (leitura nova) em vez de pular.</summary>
public sealed class Smooth
{
    public double Current { get; private set; }
    public double? Target { get; private set; }
    public double Tau = 0.22, Eps = 0.05;

    /// <summary>Define o alvo. Devolve true se precisa animar.</summary>
    public bool Set(double? v)
    {
        if (v is not double t || !double.IsFinite(t)) { Target = null; return false; }
        if (Target == null) { Target = t; Current = t; return false; }
        Target = t;
        return Math.Abs(Current - t) > Eps;
    }

    public bool Step(double dt)
    {
        if (Target is not double t) return false;
        Current += (t - Current) * (1 - Math.Exp(-dt / Tau));
        if (Math.Abs(Current - t) <= Eps) { Current = t; return false; }
        return true;
    }
}
