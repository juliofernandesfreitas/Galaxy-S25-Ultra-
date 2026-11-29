using System.Globalization;
using System.Text;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace ControleVentoinhas;

// =====================================================================================
//  Relatório da sessão em PDF (visual CyberHUD): resumo, gráficos de temperatura,
//  rotação e consumo, tabela com média e máximo, análise automática e a da IA.
//  Lê o datalog.csv de volta, então funciona também com sessões antigas.
// =====================================================================================

/// <summary>Dados fixos para montar o PDF fora da thread da interface.</summary>
public sealed record PdfInfo(string Version, float Tariff, string TariffNote, string Cpu, string Gpu, string Board, float SafetyTemp)
{
    public static PdfInfo From(AppConfig cfg, HardwareService hw)
    {
        var p = cfg.Energy;
        var st = TariffTable.Find(p.State);
        string note = st != null
            ? $"{st.Uf}, {st.Company}, bandeira {(TariffTable.FlagName(p.EffectiveFlag) ?? "verde").ToLowerInvariant()}"
            : "tarifa digitada";
        return new PdfInfo(
            typeof(PdfInfo).Assembly.GetName().Version?.ToString(3) ?? "",
            p.TariffKwh, note,
            hw.CpuTemp?.Hardware.Name ?? "", hw.GpuTemp?.Hardware.Name ?? "", hw.BoardName ?? "",
            cfg.SafetyTemp);
    }
}

/// <summary>O datalog.csv lido de volta: uma lista de valores por coluna (NaN onde ficou vazio).</summary>
public sealed class DatalogTable
{
    public readonly List<string> Headers = new();
    public readonly List<float[]> Columns = new();
    public float[] Secs = Array.Empty<float>();
    public int Rows;

    public int Find(string header) => Headers.FindIndex(h => h.Equals(header, StringComparison.OrdinalIgnoreCase));

    /// <summary>Colunas que terminam com o sufixo (ex.: " (RPM)"), sem as que não têm nenhum valor.</summary>
    public IEnumerable<(string Name, float[] Values)> WithSuffix(string suffix)
    {
        for (int i = 0; i < Headers.Count; i++)
            if (Headers[i].EndsWith(suffix, StringComparison.Ordinal) && Columns[i].Any(v => !float.IsNaN(v)))
                yield return (Headers[i][..^suffix.Length].Trim(), Columns[i]);
    }

    public static DatalogTable? Load(string path, int maxRows = 200_000)
    {
        if (!File.Exists(path)) return null;
        var t = new DatalogTable();
        var rows = new List<string[]>();
        using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        using (var rd = new StreamReader(fs, Encoding.UTF8, true))
        {
            var head = rd.ReadLine();
            if (head == null) return null;
            t.Headers.AddRange(Split(head));
            string? line;
            while ((line = rd.ReadLine()) != null && rows.Count < maxRows)
                if (line.Length > 0) rows.Add(Split(line));
        }
        t.Rows = rows.Count;
        for (int c = 0; c < t.Headers.Count; c++)
        {
            var col = new float[rows.Count];
            for (int r = 0; r < rows.Count; r++)
                col[r] = c < rows[r].Length ? Num(rows[r][c]) : float.NaN;
            t.Columns.Add(col);
        }
        int si = t.Find("Segundos");
        t.Secs = si >= 0 ? t.Columns[si] : Enumerable.Range(0, rows.Count).Select(i => (float)i).ToArray();
        return t;
    }

    static float Num(string s)
    {
        if (string.IsNullOrWhiteSpace(s)) return float.NaN;
        return float.TryParse(s.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : float.NaN;
    }

    /// <summary>Separa por ";" respeitando aspas (como o Excel grava).</summary>
    static string[] Split(string line)
    {
        var list = new List<string>();
        var sb = new StringBuilder();
        bool q = false;
        for (int i = 0; i < line.Length; i++)
        {
            char ch = line[i];
            if (q)
            {
                if (ch == '"' && i + 1 < line.Length && line[i + 1] == '"') { sb.Append('"'); i++; }
                else if (ch == '"') q = false;
                else sb.Append(ch);
            }
            else if (ch == '"') q = true;
            else if (ch == ';') { list.Add(sb.ToString()); sb.Clear(); }
            else sb.Append(ch);
        }
        list.Add(sb.ToString());
        return list.ToArray();
    }
}

public static class SessionPdf
{
    // Cores do tema escuro (sem rosa nem roxo)
    const string Back = "#05080F", Surface = "#0A0F1A", Surface2 = "#070B14", Border = "#193448", GridC = "#16202E";
    const string TextC = "#F1F5F9", Sub = "#94A3B8";
    const string Sky = "#38BDF8", Blue = "#60A5FA", Teal = "#2DD4BF", Lime = "#10B981", Orange = "#FB923C", Yellow = "#F59E0B", Red = "#F85A64";
    const string Good = "#10B981", Warn = "#F59E0B", Danger = "#F04F5E";
    static readonly string[] SeriesColors = { Sky, Lime, Orange, Yellow, Blue, Teal };
    static readonly string[] FanColors = { Lime, Sky, Orange, Yellow, Blue, Teal };
    static readonly string[] HudFont = { "Bahnschrift", "Segoe UI Semibold", "Segoe UI", "Lato" };
    static readonly string[] BodyFont = { "Segoe UI", "Lato" };
    static readonly string[] MonoFont = { "Cascadia Mono", "Consolas", "Lato" };
    static readonly CultureInfo Br = CultureInfo.GetCultureInfo("pt-BR");
    static readonly SemaphoreSlim Gate = new(1, 1);
    static bool _init;

    public static string PathFor(SessionReport r) => Path.Combine(r.Dir, "relatorio.pdf");

    /// <summary>O PDF existe e é mais novo que o relatório (a análise da IA, por exemplo, muda o relatório).</summary>
    public static bool IsFresh(SessionReport r)
    {
        try
        {
            string pdf = PathFor(r), json = Path.Combine(r.Dir, "relatorio.json");
            return File.Exists(pdf) && (!File.Exists(json) || File.GetLastWriteTimeUtc(pdf) >= File.GetLastWriteTimeUtc(json));
        }
        catch { return false; }
    }

    static void Init()
    {
        if (_init) return;
        QuestPDF.Settings.License = LicenseType.Community;
        QuestPDF.Settings.ThrowOnMissingFontFamilies = false;
        QuestPDF.Settings.ThrowOnMissingTextGlyphs = false;
        _init = true;
    }

    /// <summary>Gera o PDF em segundo plano. Devolve o caminho (ou lança o erro, para quem clicou ver).</summary>
    public static Task<string> GenerateAsync(SessionReport r, PdfInfo info) => Task.Run(() => Generate(r, info));

    /// <summary>Gera sem esperar e sem avisar se falhar (ao terminar a sessão).</summary>
    public static void GenerateQuietly(SessionReport r, PdfInfo info) =>
        Task.Run(() => { try { Generate(r, info); } catch { } });

    public static string Generate(SessionReport r, PdfInfo info)
    {
        Gate.Wait();
        try
        {
            Init();
            var log = DatalogTable.Load(r.CsvPath);
            string path = PathFor(r), tmp = path + ".tmp";
            Build(r, info, log).GeneratePdf(tmp);
            File.Move(tmp, path, true);
            return path;
        }
        finally { Gate.Release(); }
    }

    // ------------------------------------------------------------------ documento

    public static IDocument Build(SessionReport r, PdfInfo info, DatalogTable? log)
    {
        Init();
        int worst = r.Findings.Count == 0 ? 0 : r.Findings.Max(f => f.Level);
        string status = worst == 2 ? "PROBLEMA ENCONTRADO" : worst == 1 ? $"{r.Problems} PONTO(S) DE ATENÇÃO" : "TUDO CERTO";
        string statusColor = worst == 2 ? Danger : worst == 1 ? Warn : Good;

        return Document.Create(doc =>
        {
            doc.Page(page =>
            {
                page.Size(PageSizes.A4);
                page.Margin(26);
                page.PageColor(Back);
                page.DefaultTextStyle(x => x.FontSize(9.5f).FontColor(TextC).FontFamily(BodyFont));

                page.Header().Column(h =>
                {
                    h.Item().Row(row =>
                    {
                        row.RelativeItem().Column(c =>
                        {
                            c.Item().Text(t => t.Span("CENTRAL DO PC  ·  RELATÓRIO DA SESSÃO").FontFamily(MonoFont).FontSize(7.5f).FontColor(Sky).LetterSpacing(0.12f).Bold());
                            c.Item().PaddingTop(2).Text(t => t.Span(r.Name).FontFamily(HudFont).FontSize(21).Bold());
                            c.Item().Text(t => t.Span($"{r.Start:dd/MM/yyyy HH:mm}  ·  {r.Duration}  ·  perfil {r.Profile}").FontColor(Sub).FontSize(9));
                        });
                        row.AutoItem().AlignMiddle().Border(1).BorderColor(statusColor).Background(Mix(Back, statusColor, .16f)).CornerRadius(10)
                            .PaddingVertical(5).PaddingHorizontal(12)
                            .Text(t => t.Span(status).FontFamily(HudFont).FontSize(9).Bold().FontColor(statusColor).LetterSpacing(0.06f));
                    });
                    h.Item().PaddingTop(8).Height(2).Row(line =>
                    {
                        line.RelativeItem(3).Background(Sky);
                        line.RelativeItem(2).Background(Teal);
                        line.RelativeItem(1).Background(Lime);
                        line.RelativeItem(6).Background(Border);
                    });
                });

                page.Content().PaddingTop(12).Column(col =>
                {
                    col.Spacing(10);
                    col.Item().Element(c => Tiles(c, r, info));

                    if (log != null && log.Rows >= 2)
                    {
                        var temps = TempSeries(log);
                        if (temps.Count > 0)
                        {
                            var marks = new List<(float, string, string)> { (info.SafetyTemp, $"segurança {info.SafetyTemp:0} °C", Danger) };
                            if (info.SafetyTemp > 82) marks.Add((80, "ideal em jogo até 80 °C", Warn));
                            col.Item().Element(c => ChartCard(c, "Temperaturas", "°C ao longo da sessão · linhas tracejadas: limites", log.Secs, temps, " °C", 30, 20, marks));
                        }
                        var rpm = log.WithSuffix(" (RPM)").Where(x => x.Values.Any(v => v >= 1)).Take(6)
                            .Select((x, i) => (x.Name, FanColors[i % FanColors.Length], x.Values)).ToList();
                        if (rpm.Count > 0)
                            col.Item().Element(c => ChartCard(c, "Rotação das ventoinhas", "RPM · ventoinhas paradas ou sem nada ligado ficam de fora", log.Secs, rpm, " RPM", 0, 400, new()));
                        var pw = PowerSeries(log);
                        if (pw.Count > 0)
                            col.Item().Element(c => ChartCard(c, "Consumo de energia", "W · estimativa (só processador e placa de vídeo vêm de sensores)", log.Secs, pw, " W", 0, 40, new()));
                    }
                    else
                        col.Item().Element(c => Card(c, Sub, x => x.Text("O datalog desta sessão não foi encontrado, então o relatório não tem gráficos.").FontColor(Sub)));

                    if (r.Stats.Count > 0) col.Item().EnsureSpace(150).Element(c => StatsTable(c, r));
                    col.Item().EnsureSpace(120).Element(c => Findings(c, r));
                    if (!string.IsNullOrWhiteSpace(r.AiText))
                        col.Item().Element(c => Card(c, Teal, x => x.Column(a =>
                        {
                            a.Item().Element(t => CardTitle(t, "Análise da IA", "o que o assistente recomendou para esta sessão", Teal));
                            a.Item().PaddingTop(6).Text(r.AiText!.Trim()).LineHeight(1.35f);
                        })));
                    col.Item().Element(c => Notes(c, r, info));
                });

                page.Footer().PaddingTop(6).Row(f =>
                {
                    f.RelativeItem().Text(t => t.Span($"Central do PC {info.Version}  ·  gerado em {DateTime.Now:dd/MM/yyyy HH:mm}  ·  {Hardware(info)}")
                        .FontFamily(MonoFont).FontSize(6.5f).FontColor(Sub));
                    f.AutoItem().Text(t =>
                    {
                        t.DefaultTextStyle(s => s.FontFamily(MonoFont).FontSize(6.5f).FontColor(Sub));
                        t.Span("PÁGINA "); t.CurrentPageNumber(); t.Span(" DE "); t.TotalPages();
                    });
                });
            });
        }).WithMetadata(new DocumentMetadata
        {
            Title = $"Sessão {r.Name} {r.Start:dd/MM/yyyy HH:mm}",
            Author = "Central do PC",
            Creator = "Central do PC " + info.Version,
            Subject = "Relatório de temperaturas, ventoinhas e energia",
        });
    }

    static string Hardware(PdfInfo i)
    {
        var parts = new[] { Short(i.Cpu), Short(i.Gpu), i.Board }.Where(s => !string.IsNullOrWhiteSpace(s));
        return string.Join(" · ", parts);
    }

    static string Short(string s)
    {
        foreach (var p in new[] { "AMD ", "NVIDIA GeForce ", "NVIDIA ", "Intel(R) Core(TM) " })
            if (s.StartsWith(p, StringComparison.OrdinalIgnoreCase)) return s[p.Length..];
        return s;
    }

    // ------------------------------------------------------------------ blocos

    static void Card(IContainer c, string accent, Action<IContainer> content)
    {
        c.Background(Surface).Border(0.8f).BorderColor(Border).CornerRadius(6).Column(col =>
        {
            col.Item().Height(2).Background(accent);
            col.Item().Padding(10).Element(content);
        });
    }

    static void CardTitle(IContainer c, string title, string sub, string dot)
    {
        c.Row(r =>
        {
            r.AutoItem().PaddingTop(3).Width(7).Height(7).CornerRadius(3.5f).Background(dot);
            r.ConstantItem(7);
            r.RelativeItem().Column(t =>
            {
                t.Item().Text(x => x.Span(title.ToUpperInvariant()).FontFamily(HudFont).FontSize(10.5f).Bold().LetterSpacing(0.05f));
                if (sub != "") t.Item().Text(x => x.Span(sub).FontSize(7.5f).FontColor(Sub));
            });
        });
    }

    static string HeatColor(float t) => t >= 85 ? Danger : t >= 75 ? Warn : t >= 60 ? Yellow : Lime;

    static void Tiles(IContainer c, SessionReport r, PdfInfo info)
    {
        var tiles = new List<(string Label, string Value, string Detail, string Color)>();
        foreach (var s in r.Stats.Where(s => s.Unit == "°C").Take(2))
            tiles.Add(($"{s.Label} MÁXIMA", $"{s.Max:0} °C", $"média {s.Avg:0} °C", HeatColor(s.Max)));
        var hot = r.Stats.Where(s => s.Unit == "°C" && s.Label != "CPU" && s.Label != "GPU").OrderByDescending(s => s.Max).FirstOrDefault();
        if (hot != null) tiles.Add(("MAIS QUENTE", $"{hot.Max:0} °C", Trim(hot.Label, 30), HeatColor(hot.Max)));
        if (r.EnergyWh is float wh && wh > 0)
        {
            tiles.Add(("ENERGIA NA TOMADA", Kwh(wh), $"≈ {Money(wh / 1000 * info.Tariff)} ({Money(info.Tariff)}/kWh)", Yellow));
            if (r.AvgW is float aw) tiles.Add(("CONSUMO MÉDIO", $"{aw:0} W", r.PeakW is float pk ? $"pico {pk:0} W" : "estimativa", Orange));
        }
        else
            tiles.Add(("DURAÇÃO", r.Duration, $"início {r.Start:HH:mm}", Sky));

        c.Row(row =>
        {
            row.Spacing(8);
            foreach (var t in tiles)
                row.RelativeItem().Background(Surface).Border(0.8f).BorderColor(Border).CornerRadius(6).Column(col =>
                {
                    col.Item().Height(2).Background(t.Color);
                    col.Item().PaddingHorizontal(9).PaddingVertical(7).Column(x =>
                    {
                        x.Item().Text(s => s.Span(t.Label).FontFamily(MonoFont).FontSize(6.5f).FontColor(Sub).LetterSpacing(0.08f).Bold());
                        x.Item().Text(s => s.Span(t.Value).FontFamily(HudFont).FontSize(17).Bold().FontColor(t.Color));
                        x.Item().Text(s => s.Span(t.Detail).FontSize(7.5f).FontColor(Sub));
                    });
                });
        });
    }

    static void ChartCard(IContainer c, string title, string sub, float[] secs, List<(string Name, string Color, float[] Values)> series,
        string unit, float minRange, float pad, List<(float Value, string Label, string Color)> marks)
    {
        c.ShowEntire().Element(e => Card(e, series[0].Color, x => x.Column(col =>
        {
            col.Item().Element(t => CardTitle(t, title, sub, series[0].Color));
            col.Item().PaddingTop(4).Text(t =>
            {
                for (int i = 0; i < series.Count; i++)
                {
                    var s = series[i];
                    var v = s.Values.Where(f => !float.IsNaN(f)).DefaultIfEmpty(0);
                    if (i > 0) t.Span("     ");
                    t.Span("● ").FontColor(s.Color).FontSize(8);
                    t.Span($"{Trim(s.Name, 26)} ").FontSize(7.5f);
                    t.Span($"máx {v.Max():0}").FontFamily(MonoFont).FontSize(7).FontColor(s.Color);
                }
            });
            col.Item().PaddingTop(5).Svg(Chart(secs, series, unit, minRange, pad, marks));
        })));
    }

    static void StatsTable(IContainer c, SessionReport r)
    {
        Card(c, Sky, x => x.Column(col =>
        {
            col.Item().Element(t => CardTitle(t, "Temperaturas e ventoinhas", "média e máximo de cada sensor importante durante a sessão", Sky));
            col.Item().PaddingTop(6).Table(t =>
            {
                t.ColumnsDefinition(d => { d.RelativeColumn(3); d.ConstantColumn(70); d.ConstantColumn(70); d.RelativeColumn(2.4f); });
                t.Header(h =>
                {
                    foreach (var name in new[] { "SENSOR", "MÉDIA", "MÁXIMO", "" })
                        h.Cell().BorderBottom(0.8f).BorderColor(Border).PaddingBottom(3)
                            .Text(s => s.Span(name).FontFamily(MonoFont).FontSize(6.5f).FontColor(Sub).Bold().LetterSpacing(0.08f));
                });
                float maxRpm = r.Stats.Where(s => s.Unit == "RPM").Select(s => s.Max).DefaultIfEmpty(1).Max();
                int i = 0;
                foreach (var s in r.Stats)
                {
                    string bg = i++ % 2 == 0 ? Surface : Mix(Surface, Surface2, .6f);
                    bool temp = s.Unit == "°C";
                    string color = temp ? HeatColor(s.Max) : s.Unit == "RPM" ? Lime : Sky;
                    float frac = temp ? Math.Clamp((s.Max - 20) / 80f, 0.02f, 1) : s.Unit == "RPM" ? Math.Clamp(s.Max / Math.Max(1, maxRpm), 0.02f, 1) : Math.Clamp(s.Max / 100f, 0.02f, 1);
                    t.Cell().Background(bg).PaddingVertical(3).PaddingLeft(4).Text(Trim(s.Label, 48)).FontSize(8.5f);
                    t.Cell().Background(bg).PaddingVertical(3).Text(x2 => x2.Span($"{s.Avg:0} {s.Unit}").FontFamily(MonoFont).FontSize(8).FontColor(Sub));
                    t.Cell().Background(bg).PaddingVertical(3).Text(x2 => x2.Span($"{s.Max:0} {s.Unit}").FontFamily(MonoFont).FontSize(8).Bold().FontColor(color));
                    t.Cell().Background(bg).Height(19).PaddingVertical(7).PaddingRight(6).Row(bar =>
                    {
                        bar.RelativeItem(Math.Max(0.02f, frac)).Background(color).CornerRadius(1.5f);
                        if (frac < 1) bar.RelativeItem(1 - frac).Background(GridC).CornerRadius(1.5f);
                    });
                }
            });
        }));
    }

    static void Findings(IContainer c, SessionReport r)
    {
        int worst = r.Findings.Count == 0 ? 0 : r.Findings.Max(f => f.Level);
        Card(c, worst == 2 ? Danger : worst == 1 ? Warn : Good, x => x.Column(col =>
        {
            col.Item().Element(t => CardTitle(t, "Análise automática", "o que a Central do PC encontrou e o que fazer", worst == 2 ? Danger : worst == 1 ? Warn : Good));
            foreach (var f in r.Findings)
            {
                string color = f.Level == 2 ? Danger : f.Level == 1 ? Warn : Good;
                string tag = f.Level == 2 ? "PROBLEMA" : f.Level == 1 ? "ATENÇÃO" : "OK";
                col.Item().PaddingTop(7).ShowEntire().Row(row =>
                {
                    row.ConstantItem(58).Column(pill => pill.Item().PaddingTop(1).Border(0.8f).BorderColor(color).Background(Mix(Surface, color, .14f)).CornerRadius(6)
                        .PaddingVertical(2).Text(s => { s.AlignCenter(); s.Span(tag).FontFamily(MonoFont).FontSize(6.5f).Bold().FontColor(color); }));
                    row.ConstantItem(10);
                    row.RelativeItem().Column(t =>
                    {
                        t.Item().Text(s => s.Span(f.Title).Bold().FontColor(color).FontSize(9.5f));
                        t.Item().PaddingTop(1).Text(f.Detail).FontColor(Sub).FontSize(8.5f).LineHeight(1.3f);
                    });
                });
            }
        }));
    }

    static void Notes(IContainer c, SessionReport r, PdfInfo info)
    {
        c.PaddingTop(2).Column(col =>
        {
            col.Item().Text(t =>
            {
                t.DefaultTextStyle(s => s.FontSize(7).FontColor(Sub).LineHeight(1.3f));
                t.Span("Como ler: ").Bold();
                t.Span("as temperaturas e as rotações são as leituras reais dos sensores, gravadas a cada leitura da Central do PC (o arquivo datalog.csv da mesma pasta tem todos os números e abre no Excel). ");
                if (r.EnergyWh != null)
                    t.Span($"A energia é uma estimativa: os watts do processador e da placa de vídeo vêm dos sensores; placa-mãe, memória, SSD, ventoinhas e as perdas da fonte são estimados. O valor em reais usa {Money(info.Tariff)} por kWh ({info.TariffNote}).");
            });
        });
    }

    // ------------------------------------------------------------------ séries

    static List<(string, string, float[])> TempSeries(DatalogTable log)
    {
        var list = new List<(string, string, float[])>();
        foreach (var name in new[] { "CPU", "GPU" })
        {
            int i = log.Find(name + " (°C)");
            if (i >= 0 && log.Columns[i].Any(v => !float.IsNaN(v))) list.Add((name, name == "GPU" ? Lime : Sky, log.Columns[i]));
        }
        // Mais até 3 sensores: os que mais esquentaram (sem repetir CPU/GPU com outro nome)
        var cpu = list.FirstOrDefault(x => x.Item1 == "CPU").Item3;
        var others = log.WithSuffix(" (°C)")
            .Where(x => x.Name != "CPU" && x.Name != "GPU" && !SameAs(x.Values, cpu))
            .Select(x => (x.Name, x.Values, Max: x.Values.Where(v => !float.IsNaN(v)).DefaultIfEmpty(0).Max()))
            .OrderByDescending(x => x.Max).Take(3).ToList();
        string[] colors = { Orange, Yellow, Blue };
        for (int i = 0; i < others.Count; i++) list.Add((others[i].Name, colors[i], others[i].Values));
        return list;
    }

    /// <summary>A mesma curva da CPU com outro nome (Tctl/Tdie, por exemplo).</summary>
    static bool SameAs(float[] a, float[]? b)
    {
        if (b == null || a.Length != b.Length || a.Length == 0) return false;
        int same = 0, n = 0;
        for (int i = 0; i < a.Length; i++)
        {
            if (float.IsNaN(a[i]) || float.IsNaN(b[i])) continue;
            n++; if (Math.Abs(a[i] - b[i]) < 0.6f) same++;
        }
        return n > 0 && same >= n * 0.95;
    }

    static List<(string, string, float[])> PowerSeries(DatalogTable log)
    {
        var list = new List<(string, string, float[])>();
        void Add(string header, string name, string color)
        {
            int i = log.Find(header);
            if (i >= 0 && log.Columns[i].Any(v => !float.IsNaN(v) && v > 0)) list.Add((name, color, log.Columns[i]));
        }
        Add("PC na tomada (W, estimativa)", "PC na tomada", Yellow);
        Add("CPU (W)", "Processador", Sky);
        Add("GPU (W)", "Placa de vídeo", Lime);
        return list;
    }

    // ------------------------------------------------------------------ gráfico (SVG)

    const float W = 1000, H = 236, L = 56, R = 14, T = 12, B = 30;

    /// <summary>Gráfico de linhas em SVG: grade, eixos com minutos e valores, linhas de limite tracejadas.</summary>
    public static string Chart(float[] secs, List<(string Name, string Color, float[] Values)> series, string unit, float minRange, float pad,
        List<(float Value, string Label, string Color)> marks)
    {
        int n = secs.Length;
        float total = n > 0 ? Math.Max(1, secs[^1] - secs[0]) : 1, t0 = n > 0 ? secs[0] : 0;
        // Reduz para no máximo ~600 pontos (média de cada trecho)
        int bucket = Math.Max(1, (int)Math.Ceiling(n / 600.0));
        var xs = new List<float>();
        for (int i = 0; i < n; i += bucket) xs.Add(secs[Math.Min(n - 1, i + bucket / 2)] - t0);
        var ys = series.Select(s =>
        {
            var arr = new float[xs.Count];
            for (int b = 0, i = 0; i < n; i += bucket, b++)
            {
                double sum = 0; int cnt = 0;
                for (int j = i; j < Math.Min(n, i + bucket); j++) if (j < s.Values.Length && !float.IsNaN(s.Values[j])) { sum += s.Values[j]; cnt++; }
                arr[b] = cnt > 0 ? (float)(sum / cnt) : float.NaN;
            }
            return arr;
        }).ToList();

        var all = ys.SelectMany(a => a).Where(v => !float.IsNaN(v)).ToList();
        float lo = all.Count > 0 ? all.Min() : 0, hi = all.Count > 0 ? all.Max() : 1;
        foreach (var m in marks) if (m.Value <= hi + Math.Max(10, (hi - lo) * .5f)) hi = Math.Max(hi, m.Value);
        lo -= pad; hi += pad * .5f;
        if (unit != " °C" || lo < 0) lo = Math.Max(0, lo);
        if (hi - lo < minRange) hi = lo + minRange;
        float step = Nice((hi - lo) / 5);
        lo = (float)Math.Floor(lo / step) * step;
        hi = (float)Math.Ceiling(hi / step) * step;
        if (hi <= lo) hi = lo + step;

        float pw = W - L - R, ph = H - T - B;
        float X(float s) => L + s / total * pw;
        float Y(float v) => T + (1 - (v - lo) / (hi - lo)) * ph;
        string F(float v) => v.ToString("0.#", CultureInfo.InvariantCulture);

        var sb = new StringBuilder();
        sb.Append($"<svg xmlns='http://www.w3.org/2000/svg' width='{W}' height='{H}' viewBox='0 0 {W} {H}'>");
        sb.Append($"<rect x='0' y='0' width='{W}' height='{H}' fill='{Surface2}' rx='6'/>");
        // Grade horizontal e valores
        for (float v = lo; v <= hi + step / 2; v += step)
        {
            float y = Y(v);
            sb.Append($"<line x1='{F(L)}' y1='{F(y)}' x2='{F(W - R)}' y2='{F(y)}' stroke='{GridC}' stroke-width='1'/>");
            sb.Append($"<text x='{F(L - 8)}' y='{F(y + 5)}' font-family='Segoe UI, Lato, Arial' font-size='14' fill='{Sub}' text-anchor='end'>{v.ToString("0", Br)}</text>");
        }
        // Tempo (minutos) embaixo
        float[] steps = { 30, 60, 120, 300, 600, 900, 1800, 3600, 7200 };
        float ts = steps.FirstOrDefault(s => total / s <= 8, 7200);
        for (float s = 0; s <= total + 0.1f; s += ts)
        {
            float x = X(s);
            sb.Append($"<line x1='{F(x)}' y1='{F(T)}' x2='{F(x)}' y2='{F(H - B)}' stroke='{GridC}' stroke-width='1'/>");
            string lab = s < 60 ? $"{s:0} s" : s >= 3600 ? $"{(int)(s / 3600)}h{(int)(s % 3600 / 60):00}" : $"{s / 60:0} min";
            sb.Append($"<text x='{F(x)}' y='{F(H - 8)}' font-family='Segoe UI, Lato, Arial' font-size='14' fill='{Sub}' text-anchor='{(s == 0 ? "start" : "middle")}'>{lab}</text>");
        }
        // Linhas de limite
        for (int mi = 0; mi < marks.Count; mi++)
        {
            var m = marks[mi];
            if (m.Value < lo || m.Value > hi) continue;
            float y = Y(m.Value);
            bool right = mi % 2 == 0;   // rótulos alternando de lado para não encavalar
            sb.Append($"<line x1='{F(L)}' y1='{F(y)}' x2='{F(W - R)}' y2='{F(y)}' stroke='{m.Color}' stroke-width='1.6' stroke-dasharray='9 6' opacity='0.9'/>");
            sb.Append($"<text x='{F(right ? W - R - 6 : L + 8)}' y='{F(right ? y - 6 : y + 16)}' font-family='Segoe UI, Lato, Arial' font-size='13' fill='{m.Color}' text-anchor='{(right ? "end" : "start")}'>{Esc(m.Label)}</text>");
        }
        // Área suave embaixo da primeira linha + as linhas
        for (int si = ys.Count - 1; si >= 0; si--)
        {
            var arr = ys[si];
            string color = series[si].Color;
            foreach (var seg in Segments(arr))
            {
                var pts = string.Join(" ", seg.Select(i => $"{F(X(xs[i]))},{F(Y(arr[i]))}"));
                if (si == 0 && seg.Count > 1)
                    sb.Append($"<polygon points='{F(X(xs[seg[0]]))},{F(Y(lo))} {pts} {F(X(xs[seg[^1]]))},{F(Y(lo))}' fill='{color}' fill-opacity='0.10' stroke='none'/>");
                if (seg.Count == 1)
                    sb.Append($"<circle cx='{F(X(xs[seg[0]]))}' cy='{F(Y(arr[seg[0]]))}' r='2' fill='{color}'/>");
                else
                    sb.Append($"<polyline points='{pts}' fill='none' stroke='{color}' stroke-width='{(si == 0 ? 2.6 : 2.0).ToString(CultureInfo.InvariantCulture)}' stroke-linejoin='round' stroke-linecap='round'/>");
            }
        }
        sb.Append($"<rect x='{F(L)}' y='{F(T)}' width='{F(pw)}' height='{F(ph)}' fill='none' stroke='{Border}' stroke-width='1'/>");
        sb.Append("</svg>");
        return sb.ToString();
    }

    static IEnumerable<List<int>> Segments(float[] a)
    {
        var cur = new List<int>();
        for (int i = 0; i < a.Length; i++)
        {
            if (float.IsNaN(a[i])) { if (cur.Count > 0) { yield return cur; cur = new List<int>(); } }
            else cur.Add(i);
        }
        if (cur.Count > 0) yield return cur;
    }

    static float Nice(float raw)
    {
        if (raw <= 0 || float.IsNaN(raw)) return 1;
        double e = Math.Pow(10, Math.Floor(Math.Log10(raw)));
        double f = raw / e;
        double nice = f <= 1 ? 1 : f <= 2 ? 2 : f <= 2.5 ? 2.5 : f <= 5 ? 5 : 10;
        return (float)(nice * e);
    }

    // ------------------------------------------------------------------ utilidades

    static string Esc(string s) => s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("'", "&apos;");
    static string Trim(string s, int max) => s.Length <= max ? s : s[..(max - 1)].TrimEnd() + "…";
    static string Money(double v) => "R$ " + v.ToString("0.00", Br);
    static string Kwh(double wh) => (wh / 1000).ToString(wh >= 10000 ? "0.0" : "0.00", Br) + " kWh";

    static string Mix(string a, string b, float t)
    {
        static (int r, int g, int b) P(string h) => (Convert.ToInt32(h.Substring(1, 2), 16), Convert.ToInt32(h.Substring(3, 2), 16), Convert.ToInt32(h.Substring(5, 2), 16));
        var x = P(a); var y = P(b);
        int M(int p, int q) => (int)Math.Round(p + (q - p) * t);
        return $"#{M(x.r, y.r):X2}{M(x.g, y.g):X2}{M(x.b, y.b):X2}";
    }
}
