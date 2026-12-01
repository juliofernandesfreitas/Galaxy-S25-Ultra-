using ControleVentoinhas;
using ControleVentoinhasMobile.Services;
using ControleVentoinhasMobile.Views;

namespace ControleVentoinhasMobile.Pages;

/// <summary>
/// Saúde do resfriamento: silêncio (barulho medido pelo microfone), antes e depois de uma limpeza,
/// desgaste das ventoinhas e horas ligadas por mês com o custo de cada sistema.
/// </summary>
public sealed class SaudePage : LivePage
{
    internal static SaudeInfo? Last;
    readonly Label _noiseText = Ui.Sub("", 14);
    readonly HudBox _noiseChart;
    readonly Label _testTitle = Ui.Bold("", 18), _testSub = Ui.Sub("", 14), _cmpBig = new() { FontFamily = Ui.FontMonoBold, FontSize = 34 }, _cmpText = Ui.Sub("", 14);
    readonly ProgressBar _testBar = Ui.Meter(Ui.Orange);
    readonly HudBox _trace;
    readonly HorizontalStackLayout _testButtons = new() { Spacing = 8 };
    readonly Button _before, _after, _cancel, _roomBtn;
    readonly VerticalStackLayout _testList = new() { Spacing = 2 };
    readonly VerticalStackLayout _fans = new() { Spacing = 10 };
    readonly HudBox _months;
    readonly VerticalStackLayout _monthList = new() { Spacing = 0 };
    readonly Label _tariff = Ui.Sub("", 13);
    float? _room;
    string _fansKey = "", _testsKey = "", _monthsKey = "";

    public SaudePage() : base("Saúde", "Menu")
    {
        Body.Add(Ui.Sub("Barulho, antes e depois de uma limpeza, desgaste das ventoinhas e o tempo ligado de cada sistema.", 14));

        // ----- Silêncio -----
        Body.Add(Ui.Section("Silêncio", Ui.Good));
        _noiseChart = new HudBox((c, r) => { if (Last != null) SaudeDraw.NoiseChart(c, r.X, r.Y, r.Width, r.Height, Last.Noise, HudBox.Palette(), font: 11); }, 0, 170);
        var openNoise = Solid("Medir com o microfone", Ui.Good);
        openNoise.Clicked += async (_, _) => { try { await Shell.Current.GoToAsync("silencio"); } catch { } };
        Body.Add(Ui.Card(new VerticalStackLayout { Spacing = 10, Children = { _noiseText, _noiseChart, openNoise } }, 14, Ui.Good));

        // ----- Antes e depois -----
        Body.Add(Ui.Section("Antes e depois", Ui.Orange));
        _before = Solid("Antes", Ui.Orange);
        _after = Solid("Depois", Ui.Teal);
        _cancel = Ui.Outline("Cancelar teste");
        _cancel.TextColor = Ui.Danger;
        _roomBtn = PickButton("Sala: clima", Ui.Slate);
        _before.Clicked += async (_, _) => await StartAsync("antes");
        _after.Clicked += async (_, _) => await StartAsync("depois");
        _cancel.Clicked += async (_, _) =>
        {
            if (!await DisplayAlert("Cancelar o teste?", "O que já foi medido fica guardado como incompleto.", "Cancelar teste", "Continuar")) return;
            Show(await Call(a => a.DeleteAsync<SaudeInfo>("/api/saude/teste")));
        };
        _roomBtn.Clicked += async (_, _) =>
        {
            var opts = new List<string> { "Usar o clima lá fora" };
            for (int t = 16; t <= 34; t++) opts.Add($"{t} °C");
            var pick = await DisplayActionSheet("Temperatura da sala agora", "Cancelar", null, opts.ToArray());
            if (pick == null || pick == "Cancelar") return;
            _room = pick.StartsWith("Usar") ? null : float.Parse(pick.Split(' ')[0]);
            _roomBtn.Text = (_room is float r ? $"Sala: {r:0} °C" : "Sala: clima").ToUpperInvariant() + "  ▾";
        };
        var grid = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Star) }, ColumnSpacing = 8 };
        grid.Add(_before, 0, 0); grid.Add(_after, 1, 0);
        _testButtons.Children.Add(_roomBtn);
        _trace = new HudBox((c, r) =>
        {
            var d = Last;
            if (d == null) return;
            var (trace, other) = Traces(d);
            SaudeDraw.TestTrace(c, r.X, r.Y, r.Width, r.Height, trace, other, HudBox.Palette(), 11);
        }, 0, 150);
        Body.Add(Ui.Card(new VerticalStackLayout
        {
            Spacing = 8,
            Children =
            {
                Ui.Sub("Teste igual sempre (10 min): 2 min parado, 6 min com o processador em 100% e 2 min esfriando, com as ventoinhas fixas em 60%. Faça um antes de limpar ou trocar a pasta e outro depois.", 13),
                _testTitle, _testSub, _testBar, _cmpBig, _cmpText, _trace, grid, _testButtons, _cancel, _testList,
            },
        }, 14, Ui.Orange));

        // ----- Ventoinhas -----
        Body.Add(Ui.Section("Desgaste das ventoinhas", Ui.Accent));
        Body.Add(Ui.Sub("A rotação no mesmo % comparada com as primeiras semanas. Quando cai, a ventoinha está gastando (eixo seco, poeira).", 13));
        _fans.Margin = new Thickness(0, 10, 0, 0);
        Body.Add(_fans);

        // ----- Meses -----
        Body.Add(Ui.Section("Horas ligadas por mês", Ui.Teal));
        _months = new HudBox((c, r) => { if (Last != null) SaudeDraw.MonthBars(c, r.X, r.Y, r.Width, r.Height, Last.Months, HudBox.Palette(), 5, 11); }, 0, 190);
        Body.Add(Ui.Card(new VerticalStackLayout { Spacing = 8, Children = { _months, _monthList, _tariff } }, 14, Ui.Teal));
        if (Last != null) Show(Last);
    }

    protected override int PollSeconds => 2;

    int _slow;
    protected override async Task PollAsync()
    {
        // Teste rodando: a cada 2 s; parado: a cada 6 s
        if (Last != null && Last.Running == null && _slow++ % 3 != 0) return;
        Show(await Call(a => a.GetAsync<SaudeInfo>("/api/saude"), quiet: true));
    }

    async Task StartAsync(string kind)
    {
        string label = kind == "antes" ? "Antes" : "Depois";
        var what = await DisplayPromptAsync($"Teste: {label.ToLowerInvariant()}", "Nome do teste (opcional)", "Começar", "Cancelar",
            placeholder: kind == "antes" ? "Antes da limpeza" : "Depois da limpeza", maxLength: 60);
        if (what == null) return;
        Show(await Call(a => a.PostAsync<SaudeInfo>("/api/saude/teste", new { kind, label = string.IsNullOrWhiteSpace(what) ? (kind == "antes" ? "Antes da limpeza" : "Depois da limpeza") : what, room = _room })));
    }

    static (IReadOnlyList<float> Trace, IReadOnlyList<float>? Other) Traces(SaudeInfo d)
    {
        if (d.Running != null) return (d.Running.Trace, null);
        var cmp = d.Compare;
        var after = d.Tests.FirstOrDefault(t => cmp != null && t.Id == cmp.AfterId) ?? d.Tests.FirstOrDefault();
        var before = cmp != null ? d.Tests.FirstOrDefault(t => t.Id == cmp.BeforeId) : null;
        return (after?.Trace ?? new List<float>(), before?.Trace);
    }

    void Show(SaudeInfo? d)
    {
        if (d == null) return;
        Last = d;
        var n = d.Noise;
        _noiseText.Text = n.Text;
        _noiseText.TextColor = n.Enabled ? (n.Released ? Ui.Orange : Ui.Good) : Ui.SubText;
        _noiseChart.Invalidate();

        // Teste
        var run = d.Running;
        _testBar.IsVisible = _cancel.IsVisible = run != null;
        _before.IsVisible = _after.IsVisible = _testButtons.IsVisible = run == null;
        if (run != null)
        {
            int left = Math.Max(0, run.Total - run.Elapsed);
            _testTitle.Text = $"{run.Label} · {SaudeMath.PhaseName(run.Phase)}";
            _testSub.Text = $"Faltam {left / 60}:{left % 60:00}" + (run.Cpu is float cpu ? $" · processador a {cpu:0} °C" : "") + ". Deixe o PC parado.";
            _testBar.SetSmooth(run.Elapsed / (double)Math.Max(1, run.Total));
        }
        else
        {
            _testTitle.Text = d.Tests.Count == 0 ? "Nenhum teste ainda" : "Último teste: " + d.Tests[0].Label;
            _testSub.Text = d.Tests.Count == 0 ? "Toque em ANTES para o primeiro." : $"{d.Tests[0].At:dd/MM HH:mm} · repouso {SaudeDraw.Num(d.Tests[0].IdleCpu, " °C", "0")} · carga {SaudeDraw.Num(d.Tests[0].LoadCpu, " °C", "0")}" + (d.Tests[0].Note is string note ? "\n" + note : "");
        }
        var cmp = d.Compare;
        _cmpBig.IsVisible = _cmpText.IsVisible = cmp != null && run == null;
        if (cmp != null)
        {
            float g = cmp.LoadGain ?? 0;
            _cmpBig.Text = cmp.LoadGain is float lg ? (lg > 0 ? "−" : lg < 0 ? "+" : "") + Math.Abs(lg).ToString("0.0") + " °C" : "—";
            _cmpBig.TextColor = Math.Abs(g) < 1 ? Ui.SubText : g > 0 ? Ui.Good : Ui.Danger;
            _cmpText.Text = $"{cmp.BeforeLabel} → {cmp.AfterLabel}\n{cmp.Text}";
        }
        _trace.Invalidate();
        string tk = string.Join(",", d.Tests.Select(t => t.Id));
        if (tk != _testsKey)
        {
            _testsKey = tk;
            _testList.Clear();
            foreach (var t in d.Tests.Take(6))
            {
                var row = KeyValue($"{t.Label} · {t.At:dd/MM}", $"{SaudeDraw.Num(t.IdleCpu, "°", "0")} / {SaudeDraw.Num(t.LoadCpu, "°", "0")}" + (t.Complete ? "" : " ⚠"),
                    t.Kind == "antes" ? Ui.Orange : t.Kind == "depois" ? Ui.Teal : Ui.Text);
                long id = t.Id;
                row.GestureRecognizers.Add(new TapGestureRecognizer
                {
                    Command = new Command(async () =>
                    {
                        if (!await DisplayAlert("Apagar este teste?", t.Label, "Apagar", "Cancelar")) return;
                        Show(await Call(a => a.DeleteAsync<SaudeInfo>($"/api/saude/teste/{id}")));
                    })
                });
                _testList.Add(row);
            }
            if (d.Tests.Count > 0) _testList.Add(Ui.Sub("repouso / carga do processador · toque para apagar", 12));
        }

        // Ventoinhas
        string fk = string.Join("|", d.Fans.Select(f => $"{f.Id}:{f.Level}:{f.Days}:{f.NowRpm}:{f.Text}"));
        if (fk != _fansKey)
        {
            _fansKey = fk;
            _fans.Clear();
            if (d.Fans.Count == 0) _fans.Add(Ui.Card(Ui.Sub("Nenhuma ventoinha com leitura de rotação.")));
            foreach (var f in d.Fans)
            {
                var col = HudBox.Col(SaudeDraw.LevelColor(f.Level, HudBox.Palette()));
                var head = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto) } };
                head.Add(Ui.Bold(f.Name, 17), 0, 0);
                head.Add(Badge(SaudeDraw.LevelName(f.Level), col), 1, 0);
                var fan = f;
                var chart = new HudBox((c, r) => SaudeDraw.WearChart(c, r.X, r.Y, r.Width, r.Height, fan, HudBox.Palette()), 0, 70);
                var nums = Ui.Sub((f.NowRpm is float now ? $"{now:0} RPM" : "") + (f.Percent is int pc ? $" em {pc}%" : "") + (f.BaseRpm is float b ? $" · começo {b:0} RPM" : "") + (f.PerMonthPct is float pm ? $" · {SaudeMath.Signed(pm)}%/mês" : ""), 12);
                _fans.Add(Ui.Card(new VerticalStackLayout { Spacing = 6, Children = { head, Ui.Sub(f.Text, 14), chart, nums } }, 14, col));
            }
        }

        // Meses
        _months.Invalidate();
        string mk = string.Join("|", d.Months.Select(m => $"{m.Month}{m.Os}{m.Hours:0.0}"));
        if (mk != _monthsKey)
        {
            _monthsKey = mk;
            _monthList.Clear();
            foreach (var g in d.Months.GroupBy(m => m.Month).OrderByDescending(g => g.Key).Take(6))
                foreach (var m in g)
                    _monthList.Add(KeyValue($"{SaudeMath.MonthShort(m.Month)} · {m.Os}", $"{SaudeMath.Hours(m.Hours)} · {SaudeMath.Money(m.Cost)}", HudBox.Col(SaudeDraw.OsColor(m.Os, HudBox.Palette()))));
            if (d.Months.Count == 0) _monthList.Add(Ui.Sub("Ainda sem dias medidos.", 14));
        }
        _tariff.Text = $"Custo pela tarifa de agora ({SaudeMath.Money(d.TariffKwh)}/kWh). Windows e Linux somam pelo celular, como na aba Energia.";
    }
}
