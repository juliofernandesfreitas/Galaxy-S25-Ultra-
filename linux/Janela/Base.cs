using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using ControleVentoinhasMobile.Services;

namespace CentralDoPC.Janela;

/// <summary>Uma aba da janela.</summary>
public abstract class Pagina : UserControl
{
    public abstract string Nome { get; }
    /// <summary>A aba foi aberta (carregar os dados).</summary>
    public virtual void Mostrada() { }
    public virtual void Escondida() { }
    /// <summary>Leitura nova do serviço (só chega com a aba aberta).</summary>
    public virtual void Leitura(StatusDto s) { }

    protected static ApiClient? Api => Conexao.Atual.Api;

    /// <summary>Conteúdo com rolagem vertical e margem padrão.</summary>
    protected static ScrollViewer Rolagem(Control c) => new()
    {
        Content = new Border { Padding = new Thickness(18, 14, 18, 18), Child = c },
        HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
        VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
    };
}

/// <summary>Chamadas ao serviço com o erro mostrado num aviso (em vez de quebrar a janela).</summary>
public static class Acao
{
    public static async Task<bool> Rodar(Func<ApiClient, Task> f, string erro = "Não deu certo")
    {
        var api = Conexao.Atual.Api;
        if (api == null) return false;
        try { await f(api); return true; }
        catch (Exception e) { Falhou(erro, e); return false; }
    }

    public static async Task<T?> Pegar<T>(Func<ApiClient, Task<T>> f, string erro = "Não consegui ler do serviço", bool silencioso = false) where T : class
    {
        var api = Conexao.Atual.Api;
        if (api == null) return null;
        try { return await f(api); }
        catch (Exception e) { if (!silencioso) Falhou(erro, e); return null; }
    }

    public static async Task<JsonElement?> Json(Func<ApiClient, Task<JsonElement>> f, string erro = "Não consegui ler do serviço", bool silencioso = false)
    {
        var api = Conexao.Atual.Api;
        if (api == null) return null;
        try { return await f(api); }
        catch (Exception e) { if (!silencioso) Falhou(erro, e); return null; }
    }

    static void Falhou(string titulo, Exception e)
    {
        string msg = e switch
        {
            ApiException { Status: null } => "O serviço não respondeu. Ele está rodando?",
            ApiException a => a.Message,
            TaskCanceledException => "O serviço demorou para responder.",
            HttpRequestException => "O serviço não respondeu. Ele está rodando?",
            _ => e.Message,
        };
        JanelaPrincipal.Atual?.Aviso(titulo, msg, true);
    }
}

/// <summary>Leitura simples de campos do JSON (as rotas locais devolvem objetos soltos).</summary>
public static class J
{
    public static string? S(this JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    public static bool B(this JsonElement e, string name, bool def = false) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : def;
    public static double? N(this JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;
    public static JsonElement? O(this JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind is JsonValueKind.Object or JsonValueKind.Array ? v : null;
    public static IEnumerable<JsonElement> A(this JsonElement e, string name) => e.O(name) is { ValueKind: JsonValueKind.Array } a ? a.EnumerateArray() : Enumerable.Empty<JsonElement>();
    public static IEnumerable<string> Strs(this JsonElement e, string name) => e.A(name).Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!);
}

/// <summary>Item da barra de abas de baixo: ícone num quadradinho colorido e o nome.</summary>
public sealed class ItemDock : Decorator
{
    readonly Color _tint;
    readonly Icone _icon;
    readonly TextBlock _label;
    bool _sel, _hover;
    public string Nome { get; }
    public event Action? Clicado;

    public ItemDock(string nome, Icone.Tipo icone, Color tint)
    {
        Nome = nome; _tint = tint;
        _icon = new Icone(icone, Hud.Mix(tint, Hud.Text, .1)) { Width = 17, Height = 17, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        _label = Hud.T(nome, 11, Hud.SubText, FontWeight.Medium);
        _label.HorizontalAlignment = HorizontalAlignment.Center;
        var box = new Border
        {
            Width = 32, Height = 32, CornerRadius = new CornerRadius(9), Child = _icon, HorizontalAlignment = HorizontalAlignment.Center,
            Background = Hud.B(Hud.Alpha(tint, .12)), BorderBrush = Hud.B(Hud.Alpha(tint, .45)), BorderThickness = new Thickness(1),
        };
        Child = new StackPanel { Spacing = 5, Children = { box, _label }, VerticalAlignment = VerticalAlignment.Center };
        MinWidth = 74; Height = 66; Padding = new Thickness(8, 6);
        Cursor = new Cursor(StandardCursorType.Hand);
    }

    public bool Selecionado
    {
        get => _sel;
        set
        {
            _sel = value;
            _label.Foreground = Hud.B(value ? Hud.Text : Hud.SubText);
            _label.FontWeight = value ? FontWeight.SemiBold : FontWeight.Medium;
            InvalidateVisual();
        }
    }

    protected override void OnPointerEntered(PointerEventArgs e) { base.OnPointerEntered(e); _hover = true; InvalidateVisual(); }
    protected override void OnPointerExited(PointerEventArgs e) { base.OnPointerExited(e); _hover = false; InvalidateVisual(); }
    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (e.InitialPressMouseButton == MouseButton.Left) Clicado?.Invoke();
    }

    public override void Render(DrawingContext g)
    {
        var r = new Rect(0.5, 0.5, Bounds.Width - 1, Bounds.Height - 1);
        g.FillRectangle(Brushes.Transparent, r);
        if (_sel)
        {
            g.DrawRectangle(Hud.B(Hud.Alpha(_tint, .13)), new Pen(Hud.B(Hud.Alpha(_tint, .65)), 1), r, 11, 11);
            g.DrawLine(new Pen(Hud.B(_tint), 2.5, lineCap: PenLineCap.Round), new Point(r.Center.X - 12, r.Bottom - 1.5), new Point(r.Center.X + 12, r.Bottom - 1.5));
        }
        else if (_hover) g.DrawRectangle(Hud.B(Hud.Alpha(Hud.Hover, .8)), null, r, 11, 11);
    }
}

/// <summary>Aviso que aparece no canto (temperatura alta, desligamento agendado, erro de uma ação).</summary>
public sealed class Toast : Cartao
{
    public Toast(string titulo, string texto, bool urgente, Action? clique, Action fechar)
    {
        var c = urgente ? Hud.Danger : Hud.Accent;
        Stripe = c; Glow = c; Width = 360; Padding = new Thickness(14, 11, 10, 12);
        var close = new Button
        {
            Content = new Icone(Icone.Tipo.Fechar, Hud.SubText) { Width = 11, Height = 11 }, Padding = new Thickness(5), Background = Brushes.Transparent,
            BorderThickness = new Thickness(0), VerticalAlignment = VerticalAlignment.Top, Cursor = new Cursor(StandardCursorType.Hand),
        };
        close.Click += (_, e) => { e.Handled = true; fechar(); };
        var head = new DockPanel();
        DockPanel.SetDock(close, Dock.Right);
        head.Children.Add(close);
        head.Children.Add(Hud.Row(8, new Icone(urgente ? Icone.Tipo.Alerta : Icone.Tipo.Check, c) { Width = 15, Height = 15 }, Hud.T(titulo, 13.5, Hud.Text, FontWeight.SemiBold)));
        var body = Hud.Col(4, head);
        if (!string.IsNullOrWhiteSpace(texto)) body.Children.Add(Hud.Sub(texto, 12));
        Child = body;
        if (clique != null)
        {
            Cursor = new Cursor(StandardCursorType.Hand);
            PointerReleased += (_, _) => { clique(); fechar(); };
        }
    }
}

/// <summary>Janelinhas de pergunta e confirmação no estilo da janela.</summary>
public static class Dialogo
{
    static Window Base(string titulo, Control conteudo, double largura = 440) => new()
    {
        Title = titulo, Width = largura, SizeToContent = SizeToContent.Height, CanResize = false, ShowInTaskbar = false,
        WindowStartupLocation = WindowStartupLocation.CenterOwner, Background = Hud.B(Hud.Surface),
        Content = new Border { Padding = new Thickness(20, 18), Child = conteudo },
    };

    static StackPanel Botoes(params Button[] bs)
    {
        var row = Hud.Row(8, bs);
        row.HorizontalAlignment = HorizontalAlignment.Right;
        row.Margin = new Thickness(0, 14, 0, 0);
        return row;
    }

    public static async Task<string?> Pergunta(Window? dono, string titulo, string texto, string inicial = "", string ok = "OK", int max = 40)
    {
        if (dono == null) return null;
        var box = new TextBox { Text = inicial, MaxLength = max };
        var bOk = Hud.Btn(ok, Icone.Tipo.Check, primary: true);
        var bCancel = Hud.Btn("Cancelar");
        var w = Base(titulo, Hud.Col(10, Hud.Head(titulo, 16), Hud.Sub(texto, 12.5), box, Botoes(bCancel, bOk)));
        string? result = null;
        bOk.Click += (_, _) => { result = box.Text?.Trim(); w.Close(); };
        bCancel.Click += (_, _) => w.Close();
        box.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { result = box.Text?.Trim(); w.Close(); }
            else if (e.Key == Key.Escape) w.Close();
        };
        w.Opened += (_, _) => { box.Focus(); box.SelectAll(); };
        await w.ShowDialog(dono);
        return string.IsNullOrWhiteSpace(result) ? null : result;
    }

    public static async Task<bool> Confirmar(Window? dono, string titulo, string texto, string sim = "Sim", bool perigo = false)
    {
        if (dono == null) return false;
        var bOk = Hud.Btn(sim, perigo ? Icone.Tipo.Lixo : Icone.Tipo.Check, perigo ? Hud.Danger : null, primary: true);
        if (perigo) bOk.Classes.Add("perigo");
        var bCancel = Hud.Btn("Cancelar");
        var w = Base(titulo, Hud.Col(10, Hud.Head(titulo, 16), Hud.Sub(texto, 12.5), Botoes(bCancel, bOk)));
        bool result = false;
        bOk.Click += (_, _) => { result = true; w.Close(); };
        bCancel.Click += (_, _) => w.Close();
        w.KeyDown += (_, e) => { if (e.Key == Key.Escape) w.Close(); };
        await w.ShowDialog(dono);
        return result;
    }

    public static async Task Aviso(Window? dono, string titulo, string texto)
    {
        if (dono == null) return;
        var bOk = Hud.Btn("OK", Icone.Tipo.Check, primary: true);
        var w = Base(titulo, Hud.Col(10, Hud.Head(titulo, 16), Hud.Sub(texto, 12.5), Botoes(bOk)));
        bOk.Click += (_, _) => w.Close();
        await w.ShowDialog(dono);
    }
}

/// <summary>Título de seção com bolinha e um selo à direita ("CONTROLE MANUAL // PWM" ... "CLIQUE OU ARRASTE").</summary>
public sealed class TituloHud : DockPanel
{
    readonly TextBlock _badge;
    readonly Border _badgeBox;

    public TituloHud(string titulo, Color cor, string? selo = null)
    {
        _badge = Hud.T(selo ?? "", 9.5, Hud.Mix(cor, Hud.Text, .15), FontWeight.SemiBold, Hud.Mono);
        _badgeBox = new Border
        {
            Child = _badge, Padding = new Thickness(7, 2), CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1),
            Background = Hud.B(Hud.Alpha(cor, .1)), BorderBrush = Hud.B(Hud.Alpha(cor, .55)), IsVisible = selo != null, VerticalAlignment = VerticalAlignment.Center,
        };
        SetDock(_badgeBox, Dock.Right);
        Children.Add(_badgeBox);
        var dot = new Border { Width = 6, Height = 6, CornerRadius = new CornerRadius(3), Background = Hud.B(cor), VerticalAlignment = VerticalAlignment.Center,
            BoxShadow = new BoxShadows(new BoxShadow { Blur = 6, Color = Hud.Alpha(cor, .8) }) };
        Children.Add(Hud.Row(8, dot, Hud.Head(titulo, 12.5)));
        Margin = new Thickness(0, 6, 0, 6);
    }

    public string Selo { set { _badge.Text = value; _badgeBox.IsVisible = value.Length > 0; } }
}
