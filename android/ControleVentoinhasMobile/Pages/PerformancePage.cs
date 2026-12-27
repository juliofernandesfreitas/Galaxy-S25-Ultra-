using System.Globalization;
using ControleVentoinhasMobile.Services;
using ControleVentoinhasMobile.Views;

namespace ControleVentoinhasMobile.Pages;

/// <summary>Desempenho: uso de CPU, GPU, RAM e FPS ao vivo, e o gráfico dos últimos 5 minutos.</summary>
public sealed class PerformancePage : LivePage
{
    static readonly CultureInfo Br = new("pt-BR");
    readonly Gauge _cpu = new("Processador", Ui.Cpu), _gpu = new("Placa de vídeo", Ui.Gpu), _ram = new("Memória RAM", Ui.Ram), _fps = new("FPS", Ui.Fps, "");
    readonly GpuCard _vram = new();
    readonly ChartCard _chart = new("Últimos 5 minutos", 170);
    readonly Label _empty = Ui.Sub("O PC ainda não mandou as leituras de uso. Elas precisam do programa do PC 3.5 ou mais novo.", 14);
    DateTime _chartAt;

    public PerformancePage() : base("Desempenho", "Menu")
    {
        var grid = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Star) }, RowDefinitions = { new(GridLength.Auto), new(GridLength.Auto) }, ColumnSpacing = 10, RowSpacing = 10 };
        grid.Add(_cpu.View, 0, 0);
        grid.Add(_gpu.View, 1, 0);
        grid.Add(_ram.View, 0, 1);
        grid.Add(_fps.View, 1, 1);
        Body.Add(grid);
        Body.Add(_empty);
        Body.Add(Ui.Section("Placa de vídeo"));
        Body.Add(_vram.View);
        Body.Add(Ui.Section("Gráfico"));
        Body.Add(_chart);
        Body.Add(Ui.Sub("O celular guarda os últimos 5 minutos enquanto o app está aberto (ou com os alertas ligados).", 12));
    }

    protected override void Render(StatusDto s)
    {
        var p = s.Perf;
        _empty.IsVisible = p == null;
        _cpu.Set(p?.CpuLoad, Join(Mhz(p?.CpuClockMhz), Watts(p?.CpuPowerW)));
        _gpu.Set(p?.GpuLoad, Join(Mhz(p?.GpuClockMhz), Watts(p?.GpuPowerW)));
        _vram.Set(s.Temp("virtual:gpu")?.Value, p, s.Hardware?.Gpu);
        float? totalGb = ParseGb(s.Hardware?.Ram);
        _ram.Set(p?.RamLoad, p?.RamLoad is { } r && totalGb is { } t ? $"{(r / 100f * t).ToString("0.0", Br)} de {t:0} GB" : s.Hardware?.Ram ?? "");
        _fps.Set(p?.Fps, p?.Fps == null ? "Sem jogo aberto" : Join(p.FpsApp, p.FrameTimeMs is { } ft ? $"{ft.ToString("0.0", Br)} ms" : null), max: 165);

        if ((DateTime.UtcNow - _chartAt).TotalSeconds < 2) return;
        _chartAt = DateTime.UtcNow;
        var h = PerfHistory.Snapshot();
        var series = new List<ChartSeries>
        {
            new() { Key = "cpu", Label = "Uso da CPU", Unit = "%", Color = Ui.Cpu, Values = h.Select(x => x.Cpu).ToList() },
            new() { Key = "gpu", Label = "Uso da GPU", Unit = "%", Color = Ui.Gpu, Values = h.Select(x => x.Gpu).ToList() },
            new() { Key = "ram", Label = "RAM", Unit = "%", Color = Ui.Ram, Values = h.Select(x => x.Ram).ToList() },
        };
        _chart.Chart.FixedMin = 0;
        _chart.Chart.FixedMax = 100;
        _chart.Chart.LeftLabel = h.Count > 1 ? $"há {Math.Max(1, (int)Math.Round((DateTime.Now - h[0].At).TotalMinutes))} min" : "";
        _chart.SetData(series, "%");
    }

    static string? Mhz(float? v) => v is { } x ? $"{x.ToString("#,0", Br)} MHz" : null;
    static string? Watts(float? v) => v is { } x ? $"{x:0} W" : null;
    static string Join(params string?[] parts) => string.Join(" · ", parts.Where(x => !string.IsNullOrEmpty(x)));

    static float? ParseGb(string? text)
    {
        if (string.IsNullOrEmpty(text)) return null;
        var digits = new string(text.TakeWhile(c => char.IsDigit(c) || c == '.' || c == ',').ToArray()).Replace(',', '.');
        return float.TryParse(digits, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && v > 0 ? v : null;
    }

    /// <summary>VRAM em uso (com barra), temperatura e clocks da placa de vídeo.</summary>
    sealed class GpuCard
    {
        public View View { get; }
        readonly Label _name = Ui.Sub("", 12);
        readonly Label _used = new() { LineBreakMode = LineBreakMode.NoWrap };
        readonly ProgressBar _bar = Ui.Meter(Ui.Gpu);
        readonly Label _temp = new(), _mem = new(), _core = new();

        public GpuCard()
        {
            _bar.Margin = new Thickness(0, 4, 0, 10);
            var row = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Star), new(GridLength.Star) }, ColumnSpacing = 8 };
            row.Add(Cell("Temperatura", _temp), 0, 0);
            row.Add(Cell("Memória", _mem), 1, 0);
            row.Add(Cell("Núcleo", _core), 2, 0);
            View = Ui.Card(new VerticalStackLayout { Children = { Ui.Caption("VRAM em uso", Ui.Gpu), _used, _bar, row, _name } }, 14, Ui.Gpu);
        }

        static View Cell(string title, Label value) => new VerticalStackLayout { Children = { Ui.Caption(title, Ui.SubText), value } };

        public void Set(float? temp, PerfDto? p, string? name)
        {
            float? used = p?.GpuMemUsedMb, total = p?.GpuMemTotalMb;
            Ui.SetBig(_used, used is { } u ? Gb(u) : "--", total is { } t ? $" de {Gb(t)} GB" : " GB", Ui.Text, 36);
            _bar.SetSmooth(used is { } a && total is { } b && b > 0 ? Math.Clamp(a / b, 0, 1) : 0);
            Ui.SetBig(_temp, temp is { } c ? c.ToString("0") : "--", " °C", temp is null ? Ui.Text : Ui.Heat(temp), 22);
            Ui.SetBig(_mem, p?.GpuMemClockMhz is { } m ? m.ToString("0") : "--", " MHz", Ui.Text, 22);
            Ui.SetBig(_core, p?.GpuClockMhz is { } n ? n.ToString("0") : "--", " MHz", Ui.Text, 22);
            _name.Text = used == null && p != null ? "A VRAM precisa do programa do PC 3.29 ou mais novo (ou a placa não informa)." : name ?? "";
        }

        static string Gb(float mb) => (mb / 1024f).ToString("0.0", Br);
    }

    /// <summary>Cartão com o número grande, a barra e uma linha de detalhe.</summary>
    sealed class Gauge
    {
        public View View { get; }
        readonly Label _value = new() { LineBreakMode = LineBreakMode.NoWrap };
        readonly Label _sub = new() { FontFamily = Ui.FontBody, FontSize = 13, TextColor = Ui.SubText, MaxLines = 1, LineBreakMode = LineBreakMode.TailTruncation };
        readonly ProgressBar _bar;
        readonly Color _color;
        readonly string _unit;

        public Gauge(string title, Color color, string unit = "%")
        {
            _color = color;
            _unit = unit;
            _bar = Ui.Meter(color);
            _bar.Margin = new Thickness(0, 4, 0, 6);
            View = Ui.Card(new VerticalStackLayout { Children = { Ui.Caption(title, color), _value, _bar, _sub } }, 14, color);
            Set(null, "");
        }

        public void Set(float? v, string sub, float max = 100)
        {
            Ui.SetBig(_value, v is { } x ? x.ToString("0") : "--", _unit == "" ? "" : " " + _unit, Ui.Text, 36);
            _bar.SetSmooth(v is { } y ? Math.Clamp(y / max, 0, 1) : 0);
            _sub.Text = sub;
        }
    }
}
