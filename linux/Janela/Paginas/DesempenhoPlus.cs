using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using ControleVentoinhasMobile.Services;

namespace CentralDoPC.Janela;

/// <summary>
/// Aba Desempenho Plus: tudo o que o serviço lê, na ordem que o usuário quiser. Cada item pode ser oculto e
/// aparecer em cartão ou em texto (botão Editar). Mesma ideia da tela do celular (<see cref="DashLayout"/>).
/// </summary>
public sealed class PaginaDesempenhoPlus : Pagina
{
    public override string Nome => "Desempenho Plus";

    static readonly CultureInfo Br = new("pt-BR");
    static string Arquivo => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.Create), "centraldopc", "desempenho-plus.txt");

    sealed record Item(string Id, string Name, string Value, string Unit, string Detail, double? Bar, Color Color);

    readonly DashLayout _layout = Ler();
    readonly StackPanel _host = Hud.Col(12);
    readonly Button _editar = Hud.Btn("Editar", Icone.Tipo.Editar);
    readonly Dictionary<string, Action<Item>> _update = new();
    // Uso de CPU, GPU e RAM dos últimos 5 minutos (uma leitura a cada 2 s, mesmo com a aba fechada)
    readonly List<(DateTime At, float? Cpu, float? Gpu, float? Ram)> _hist = new();
    GraficoLinhas? _grafico;
    string _chave = "";
    bool _editando;

    public PaginaDesempenhoPlus()
    {
        var head = new DockPanel();
        DockPanel.SetDock(_editar, Dock.Right);
        head.Children.Add(_editar);
        head.Children.Add(Hud.CardTitle("Desempenho Plus", "Tudo o que o PC informa, na ordem que você quiser", Hud.Teal));
        _editar.Click += (_, _) =>
        {
            _editando = !_editando;
            ((TextBlock)((StackPanel)_editar.Content!).Children[1]).Text = _editando ? "Concluir" : "Editar";
            Redesenhar();
        };
        Content = Rolagem(Hud.Col(14, new Cartao(head, Hud.Teal) { Padding = new Thickness(16, 10) }, _host));
        Conexao.Atual.StatusChanged += Guardar;
    }

    static DashLayout Ler()
    {
        try { return DashLayout.Parse(File.ReadAllText(Arquivo)); }
        catch (Exception) { return DashLayout.Parse(null); }
    }

    void Mudou()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Arquivo)!);
            File.WriteAllText(Arquivo, _layout.Serialize());
        }
        catch (Exception e) { JanelaPrincipal.Atual?.Aviso("Não consegui guardar a arrumação", e.Message, true); }
        Redesenhar();
    }

    void Redesenhar()
    {
        if (Conexao.Atual.Status is { } s) Leitura(s);
    }

    void Guardar()
    {
        if (Conexao.Atual.Status?.Perf is not { } p) return;
        var agora = DateTime.UtcNow;
        if (_hist.Count > 0 && (agora - _hist[^1].At).TotalSeconds < 1.9) return;
        _hist.Add((agora, p.CpuLoad, p.GpuLoad, p.RamLoad));
        _hist.RemoveAll(x => (agora - x.At).TotalSeconds > 300);   // cinco minutos pelo relógio, qualquer que seja o intervalo dos sensores
    }

    public override void Leitura(StatusDto s)
    {
        var itens = Coletar(s).DistinctBy(i => i.Id).ToDictionary(i => i.Id);
        var presentes = itens.Keys.ToList();
        _layout.Sync(presentes);
        // Só refaz a tela quando muda a lista ou a escolha; a cada leitura, apenas os números
        var chave = $"{_editando}|{_layout.Serialize()}|{string.Join('|', presentes)}";
        if (chave != _chave)
        {
            _chave = chave;
            _host.Children.Clear();
            _update.Clear();
            _grafico = null;
            var lista = _layout.Items.Where(e => itens.ContainsKey(e.Id)).ToList();
            if (_editando) MontarEdicao(lista, itens, presentes);
            else MontarPainel(lista.Where(e => !e.Hidden).ToList());
        }
        foreach (var (id, set) in _update) set(itens[id]);
        DesenharGrafico();
    }

    // ---------- Painel ----------

    void MontarPainel(List<DashEntry> lista)
    {
        if (lista.Count == 0)
        {
            _host.Children.Add(new Cartao(Hud.Sub("Tudo está oculto. Clique em Editar para trazer de volta.")));
            return;
        }
        WrapPanel? cartoes = null;
        StackPanel? linhas = null;
        foreach (var e in lista)
        {
            if (e.Id == "chart")
            {
                cartoes = null;
                linhas = null;
                _grafico = new GraficoLinhas { Unit = "%", Height = 240, FixedMin = 0, FixedMax = 100 };
                _host.Children.Add(new Cartao(Hud.Col(8, Hud.CardTitle("Últimos 5 minutos", "Azul: CPU · laranja: GPU · claro: RAM", Hud.Blue), _grafico), Hud.Blue));
            }
            else if (e.Card)
            {
                linhas = null;
                if (cartoes == null) _host.Children.Add(cartoes = new WrapPanel { Margin = new Thickness(-5) });
                cartoes.Children.Add(Bloco(e.Id));
            }
            else
            {
                cartoes = null;
                if (linhas == null) _host.Children.Add(new Cartao(linhas = Hud.Col(2)) { MaxWidth = 900, HorizontalAlignment = HorizontalAlignment.Stretch });
                linhas.Children.Add(Linha(e.Id));
            }
        }
    }

    Control Bloco(string id)
    {
        var nome = Hud.Head("", 13);
        var valor = Hud.Num("", 34);
        var unidade = Hud.T("", 13, Hud.SubText, font: Hud.Mono);
        unidade.VerticalAlignment = VerticalAlignment.Bottom;
        unidade.Margin = new Thickness(0, 0, 0, 6);
        var barra = new BarraPct();
        var detalhe = Hud.Sub("", 12);
        var cartao = new Cartao(Hud.Col(6, nome, Hud.Row(6, valor, unidade), barra, detalhe)) { Width = 270, Margin = new Thickness(5) };
        _update[id] = i =>
        {
            nome.Text = i.Name.ToUpperInvariant();
            nome.Foreground = Hud.B(i.Color);
            valor.Text = i.Value;
            valor.FontSize = i.Value.Length > 8 ? 20 : 34;
            unidade.Text = i.Unit;
            barra.IsVisible = i.Bar != null;
            barra.Color = i.Color;
            barra.Set(i.Bar * 100);
            detalhe.Text = i.Detail;
        };
        return cartao;
    }

    Control Linha(string id)
    {
        var nome = Hud.T("", 13.5);
        var detalhe = Hud.T("", 11.5, Hud.SubText, font: Hud.Mono);
        detalhe.Margin = new Thickness(14, 0);
        var valor = Hud.Num("", 13.5);
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions("260,*,Auto"), Margin = new Thickness(0, 4) };
        Grid.SetColumn(detalhe, 1);
        Grid.SetColumn(valor, 2);
        g.Children.Add(nome);
        g.Children.Add(detalhe);
        g.Children.Add(valor);
        _update[id] = i =>
        {
            nome.Text = i.Name;
            nome.Foreground = Hud.B(i.Color);
            detalhe.Text = i.Detail;
            valor.Text = $"{i.Value} {i.Unit}".TrimEnd();
        };
        return g;
    }

    void DesenharGrafico()
    {
        if (_grafico == null) return;
        _grafico.StepSec = 2;
        _grafico.Series.Clear();
        void Serie(string key, string label, Color cor, IEnumerable<float?> v) =>
            _grafico.Series.Add(new Serie { Key = key, Label = label, Unit = "%", Color = cor, Values = v.ToArray(), Visible = true });
        // Grade fixa de 2 s pelos horários das leituras: com o sensor em 3 s a linha do tempo continua certa
        var fim = _hist.Count > 0 ? _hist[^1].At : DateTime.UtcNow;
        int n = _hist.Count == 0 ? 0 : Math.Clamp((int)((fim - _hist[0].At).TotalSeconds / 2) + 1, 1, 150);
        var grade = new (DateTime At, float? Cpu, float? Gpu, float? Ram)?[n];
        int j = 0;
        for (int k = 0; k < n; k++)
        {
            var t = fim.AddSeconds(-2 * (n - 1 - k));
            while (j + 1 < _hist.Count && _hist[j + 1].At <= t) j++;
            if (_hist[j].At <= t && (t - _hist[j].At).TotalSeconds <= 4.5) grade[k] = _hist[j];
        }
        Serie("cpu", "CPU", Hud.Cpu, grade.Select(x => x?.Cpu));
        Serie("gpu", "GPU", Hud.Gpu, grade.Select(x => x?.Gpu));
        Serie("ram", "RAM", Hud.Slate, grade.Select(x => x?.Ram));
        _grafico.Refresh();
    }

    // ---------- Editar ----------

    void MontarEdicao(List<DashEntry> lista, Dictionary<string, Item> itens, List<string> presentes)
    {
        _host.Children.Add(Hud.Row(10, Botao("Tudo em cartões", () => _layout.SetAll(true)), Botao("Tudo em texto", () => _layout.SetAll(false))));
        var col = Hud.Col(6);
        foreach (var e in lista)
        {
            var nome = Hud.T(e.Hidden ? itens[e.Id].Name + " (oculto)" : itens[e.Id].Name, 13.5, e.Hidden ? Hud.SubText : Hud.Text, FontWeight.SemiBold);
            nome.VerticalAlignment = VerticalAlignment.Center;
            var botoes = Hud.Row(8, Botao("▲", () => _layout.Move(e.Id, -1, presentes)), Botao("▼", () => _layout.Move(e.Id, 1, presentes)));
            var formato = Botao(e.Card ? "Cartão" : "Texto", () => e.Card = !e.Card);
            formato.MinWidth = 80;
            formato.Opacity = e.Id == "chart" ? 0 : 1;
            formato.IsEnabled = e.Id != "chart";
            botoes.Children.Add(formato);
            var oculta = Botao(e.Hidden ? "Mostrar" : "Ocultar", () => e.Hidden = !e.Hidden);
            oculta.MinWidth = 84;
            botoes.Children.Add(oculta);
            var g = new DockPanel();
            DockPanel.SetDock(botoes, Dock.Right);
            g.Children.Add(botoes);
            g.Children.Add(nome);
            col.Children.Add(g);
        }
        _host.Children.Add(new Cartao(col));
    }

    Button Botao(string texto, Action acao)
    {
        var b = Hud.Btn(texto);
        b.Click += (_, _) => { acao(); Mudou(); };
        return b;
    }

    // ---------- Dados ----------

    static IEnumerable<Item> Coletar(StatusDto s)
    {
        var p = s.Perf;
        yield return Chip("cpu", "CPU", p?.CpuLoad, s.CpuDisplay, p?.CpuClockMhz, p?.CpuPowerW, Hud.Cpu);
        yield return Chip("gpu", "GPU", p?.GpuLoad, s.Temp("virtual:gpu")?.Value, p?.GpuClockMhz, p?.GpuPowerW, Hud.Gpu);

        float? totalGb = Gigas(s.Hardware?.Ram);
        yield return new("ram", "RAM", Num(p?.RamLoad), "%",
            p?.RamLoad is { } r && totalGb is { } t ? $"{(r / 100f * t).ToString("0.0", Br)} de {t:0} GB" : s.Hardware?.Ram ?? "",
            p?.RamLoad / 100.0, Hud.Blue);

        float? usada = p?.GpuMemUsedMb, total = p?.GpuMemTotalMb;
        yield return new("vram", "VRAM", usada is { } u ? Gb(u) : "--", "GB",
            Juntar(total is { } tt ? $"de {Gb(tt)} GB" : null, p?.GpuMemClockMhz is { } m ? $"memória {m:0} MHz" : null),
            usada is { } a && total is { } c && c > 0 ? a / c : null, Hud.Gpu);

        // FPS não existe no Linux
        if (s.Os != "linux")
            yield return new("fps", "FPS", Num(p?.Fps), "",
                p?.Fps != null ? Juntar(p.FpsApp, p.FrameTimeMs is { } ft ? $"{ft.ToString("0.0", Br)} ms" : null) : "Sem jogo aberto", null, Hud.Warn);

        yield return new("pcw", "Consumo do PC", Num(p?.PcPowerW), "W", "", null, Hud.Yellow);

        foreach (var x in s.Temps)
            yield return new("temp:" + x.Id, "Temp. " + x.Label, Num(x.Value), "°C", "", x.Value / 100.0, Hud.Heat(x.Value));

        foreach (var f in s.Fans)
            yield return new("fan:" + f.Id, f.Name, Num(f.Rpm), "RPM",
                Juntar(f.Applied is { } ap ? $"{ap:0}%" : null, f.Status), f.Applied / 100.0, f.Alert ? Hud.Danger : Hud.Teal);

        foreach (var d in s.Disks)
            yield return new("disk:" + d.Id, d.Name, Num(d.Temp), "°C",
                Juntar(d.LifePercent is { } vida ? $"vida {vida:0}%" : null, d.Health, d.Reason), d.LifePercent / 100.0, d.Alert ? Hud.Danger : Hud.Blue);

        yield return new("profile", "Perfil", s.Paused ? "BIOS" : s.ActiveProfile is { Length: > 0 } pr ? pr : "--", "", "", null, Hud.Accent);

        yield return new("uptime", "PC ligado há", s.UptimeSec is { } up ? Tempo(up) : "--", "", "", null, Hud.Slate);

        yield return new("chart", "Gráfico dos últimos 5 minutos", "", "", "", null, Hud.Accent);
    }

    static Item Chip(string id, string nome, float? carga, float? temp, float? mhz, float? watts, Color cor) =>
        new(id, nome, Num(carga), "%",
            Juntar(temp is { } t ? $"{t:0} °C" : null, mhz is { } m ? $"{m.ToString("#,0", Br)} MHz" : null, watts is { } w ? $"{w:0} W" : null),
            carga / 100.0, cor);

    static string Num(float? v) => v is { } x ? x.ToString("0") : "--";
    static string Gb(float mb) => (mb / 1024f).ToString("0.0", Br);
    static string Juntar(params string?[] partes) => string.Join(" · ", partes.Where(x => !string.IsNullOrEmpty(x)));
    static string Tempo(long seg) => seg >= 86400 ? $"{seg / 86400} d {seg % 86400 / 3600} h" : seg >= 3600 ? $"{seg / 3600} h {seg % 3600 / 60} min" : $"{seg / 60} min";

    static float? Gigas(string? texto)
    {
        if (string.IsNullOrEmpty(texto)) return null;
        var digitos = new string(texto.TakeWhile(c => char.IsDigit(c) || c == '.' || c == ',').ToArray()).Replace(',', '.');
        return float.TryParse(digitos, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && v > 0 ? v : null;
    }
}
