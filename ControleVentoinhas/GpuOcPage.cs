using System.Text;

namespace ControleVentoinhas;

/// <summary>Aba "Overclock": a IA sugere um overclock da placa de vídeo para o cenário, e o programa testa e aplica.</summary>
public class GpuOcPage : Panel
{
    readonly AppConfig _cfg;
    readonly HardwareService _hw;
    readonly Action _save;
    readonly Action<List<CurvePoint>> _applyFanCurve;
    readonly IGpuTuner? _t;
    readonly string _why;
    readonly System.Windows.Forms.Timer _timer = new() { Interval = 1000 };
    GpuOcPrefs P => _cfg.GpuOc;

    readonly FlowLayoutPanel _stack;
    readonly FlowLayoutPanel _body;
    readonly Label _live = new() { AutoSize = true, ForeColor = Theme.Text, Margin = new Padding(0, 0, 0, 4) };
    readonly Label _applied = new() { AutoSize = true, ForeColor = Theme.SubText, Margin = new Padding(0, 0, 0, 8) };
    readonly NiceCombo _scenario = new() { Width = 320 };
    readonly Segmented _priority = new(GpuOcAdvisor.Priorities) { SelectedIndex = 1 };
    readonly Label _aiInfo = new() { AutoSize = true, ForeColor = Theme.SubText, Margin = new Padding(0, 0, 0, 8) };
    readonly NiceButton _ask = new("Pedir sugestão à IA", NiceButton.Kind.Primary, Icon2.Spark) { Height = 36 };
    readonly Label _askState = new() { AutoSize = true, ForeColor = Theme.SubText, Margin = new Padding(10, 10, 0, 0) };
    readonly Label _proposal = new() { AutoSize = true, ForeColor = Theme.Text, Margin = new Padding(0, 8, 0, 6), Visible = false };
    readonly CheckBox _useFan = new() { Text = "Usar também a curva sugerida para a ventoinha da placa de vídeo", AutoSize = true, ForeColor = Theme.Text, Visible = false, Margin = new Padding(0, 0, 0, 6) };
    readonly NiceButton _start = new("Testar e aplicar", NiceButton.Kind.Primary, Icon2.Play) { Height = 36, Visible = false };
    readonly Card _testCard = new() { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = new Padding(0, 0, 0, 14), Padding = new Padding(20, 14, 20, 14), Visible = false };
    readonly Label _testTitle = new() { AutoSize = true, Font = Ui.Hud(11.5f), ForeColor = Theme.Text, Margin = new Padding(0, 0, 0, 4) };
    readonly Label _testMsg = new() { AutoSize = true, ForeColor = Theme.Text, Margin = new Padding(0, 0, 0, 6) };
    readonly PercentBar _bar = new() { Width = 600, Margin = new Padding(0, 2, 0, 8) };
    readonly TextBox _log = new() { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Height = 120, Width = 700, BorderStyle = BorderStyle.None };
    readonly NiceButton _crash = new("O jogo travou", NiceButton.Kind.Danger) { Margin = new Padding(0, 0, 8, 0) };
    readonly NiceButton _stop = new("Parar teste", NiceButton.Kind.Secondary, Icon2.Pause) { Margin = new Padding(0, 0, 8, 0) };
    readonly FlowLayoutPanel _profiles = new() { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, BackColor = Theme.Surface, Margin = new Padding(0) };

    GpuOcTest? _test;
    GpuOcProposal? _prop;
    string _propKey = GpuOc.GeneralKey, _propName = "Uso geral";
    /// <summary>Overclock aplicado sozinho porque um jogo abriu (volta ao padrão quando fechar).</summary>
    string? _autoKey;
    bool _crashedThisRun;
    /// <summary>O ajuste aplicado agora foi este programa que fez (não mexe no que o Afterburner etc. aplicou).</summary>
    bool _ours;
    int _hotSecs;

    /// <summary>Aviso para a bandeja do Windows (título, texto).</summary>
    public event Action<string, string>? Notify;

    public bool Available => _t != null;

    public GpuOcPage(AppConfig cfg, HardwareService hw, Action save, Action<List<CurvePoint>> applyFanCurve)
    {
        _cfg = cfg; _hw = hw; _save = save; _applyFanCurve = applyFanCurve;
        P.EnsureDefaults();
        BackColor = Theme.Back;
        AutoScroll = true;
        Padding = new Padding(16, 14, 16, 18);
        _stack = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, BackColor = Theme.Back };
        Controls.Add(_stack);
        Resize += (_, _) => { Ui.CenterPadding(this); FitWidths(); };

        if (hw.Preview) _why = "Detecção desativada no teste.";
        else
        {
            string why = "";
            _t = StartupLog.Run("NVIDIA.NVML.NVAPI", () => GpuTuners.Detect(_hw.GpuTemp?.Hardware.Name, out why));
            _why = why;
            if (_t == null) StartupLog.Write("NVIDIA indisponível");
        }

        // ---- Aviso ----
        var warn = NewCard(Theme.Warn);
        var wf = Flow();
        wf.Controls.Add(Title("Antes de começar"));
        wf.Controls.Add(Para(
            "Overclock faz a placa de vídeo trabalhar acima do padrão de fábrica. Pode dar alguns % a mais de FPS, mas também pode travar o jogo ou o PC, " +
            "aumentar a temperatura e, em casos raros, reduzir a vida útil da placa. A garantia de alguns fabricantes não cobre problemas de overclock.\n\n" +
            "Como o programa protege você: não mexe em tensão; usa só o que o driver da placa permite; tem limites fixos que a IA não passa " +
            $"(núcleo até +{GpuOc.MaxCore} MHz, memória até +{GpuOc.MaxMem} MHz, energia até {GpuOc.MaxPowerPercent}%); sobe em passos pequenos testando cada um; " +
            "e volta ao padrão sozinho se o driver travar, a placa esquentar demais, o PC travar ou o programa fechar.", 760));
        var accept = new CheckBox { Text = "Entendi os riscos e quero usar o overclock (marque para liberar a aba)", Checked = P.RisksAccepted, AutoSize = true, ForeColor = Theme.Text, Font = Ui.Semi(9.5f), Margin = new Padding(0, 4, 0, 0) };
        accept.CheckedChanged += (_, _) => { P.RisksAccepted = accept.Checked; _save(); UpdateEnabled(); };
        wf.Controls.Add(accept);
        warn.Controls.Add(wf);
        _stack.Controls.Add(warn);

        _body = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, BackColor = Theme.Back, Margin = new Padding(0) };
        _stack.Controls.Add(_body);

        // ---- Placa ----
        var gpu = NewCard(_t == null ? Theme.Danger : Theme.Accent);
        var gf = Flow();
        gf.Controls.Add(Title(_t?.Name ?? (_hw.GpuTemp?.Hardware.Name ?? "Placa de vídeo")));
        if (_t == null)
        {
            gf.Controls.Add(Para(_why, 760));
        }
        else
        {
            var caps = new List<string>();
            if (_t.CanCore) caps.Add($"núcleo {_t.CoreRange.Min:+0;-0;0} a {_t.CoreRange.Max:+0;-0;0} MHz");
            if (_t.CanMem) caps.Add($"memória {_t.MemRange.Min:+0;-0;0} a {_t.MemRange.Max:+0;-0;0} MHz");
            if (_t.CanPower) caps.Add($"energia {_t.PowerRange.Min}% a {_t.PowerRange.Max}% (100% = {_t.DefaultPowerW:0} W)");
            gf.Controls.Add(new Label { Text = $"Driver {_t.Driver} · o driver permite: " + (caps.Count == 0 ? "nada" : string.Join(", ", caps)), AutoSize = true, MaximumSize = new Size(760, 0), ForeColor = Theme.SubText, Margin = new Padding(0, 0, 0, 8) });
            if (!string.IsNullOrEmpty(_why)) gf.Controls.Add(Para(_why, 760));
            if (!_t.Current.IsStock)
                gf.Controls.Add(Para($"A placa já está com um ajuste ({_t.Current}), provavelmente de outro programa (MSI Afterburner, GeForce Experience/NVIDIA App, EVGA Precision). Feche esse programa ou zere o ajuste nele antes de usar o overclock daqui, para os dois não brigarem.", 760));
            gf.Controls.Add(_live);
            gf.Controls.Add(_applied);
            var reset = new NiceButton("Voltar ao padrão de fábrica", NiceButton.Kind.Danger) { Height = 34 };
            reset.Click += (_, _) => { _test?.Stop(); ResetToStock("Você voltou a placa ao padrão."); };
            gf.Controls.Add(reset);
        }
        gpu.Controls.Add(gf);
        _body.Controls.Add(gpu);

        if (_t != null)
        {
            // ---- IA ----
            var ai = NewCard(null);
            var af = Flow();
            af.Controls.Add(Title("Sugestão da IA para o cenário"));
            af.Controls.Add(Para("Escolha o jogo e o que importa mais. A IA usa o que sabe sobre o seu modelo de placa, os datalogs gravados desse jogo e os testes que já foram feitos neste PC (o que passou e o que travou).", 760));
            var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false, BackColor = Theme.Surface, Margin = new Padding(0, 4, 0, 8) };
            row.Controls.Add(new Label { Text = "Cenário:", AutoSize = true, ForeColor = Theme.SubText, Margin = new Padding(0, 8, 8, 0) });
            _scenario.BackColor = Theme.Surface2; _scenario.ForeColor = Theme.Text; _scenario.Margin = new Padding(0, 4, 16, 0);
            row.Controls.Add(_scenario);
            row.Controls.Add(_priority);
            af.Controls.Add(row);
            af.Controls.Add(_aiInfo);
            var arow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, BackColor = Theme.Surface, Margin = new Padding(0) };
            arow.Controls.Add(_ask); arow.Controls.Add(_askState);
            af.Controls.Add(arow);
            _proposal.MaximumSize = new Size(760, 0);
            af.Controls.Add(_proposal);
            af.Controls.Add(_useFan);
            af.Controls.Add(_start);
            ai.Controls.Add(af);
            _body.Controls.Add(ai);

            // ---- Teste ----
            _testCard.Stripe = Theme.Accent;
            var tf = Flow();
            _testMsg.MaximumSize = new Size(760, 0);
            _log.BackColor = Theme.Surface2; _log.ForeColor = Theme.SubText; _log.Font = Ui.F(8.5f);
            var tb = new FlowLayoutPanel { AutoSize = true, WrapContents = false, BackColor = Theme.Surface, Margin = new Padding(0, 8, 0, 0) };
            tb.Controls.Add(_crash); tb.Controls.Add(_stop);
            tf.Controls.AddRange(new Control[] { _testTitle, _testMsg, _bar, _log, tb });
            _testCard.Controls.Add(tf);
            _body.Controls.Add(_testCard);

            // ---- Perfis ----
            var pc = NewCard(null);
            var pf = Flow();
            pf.Controls.Add(Title("Overclocks salvos"));
            var auto = new CheckBox { Text = "Aplicar sozinho o overclock estável quando o jogo abrir (e voltar ao padrão quando fechar)", Checked = P.AutoApplyGames, AutoSize = true, ForeColor = Theme.Text, Margin = new Padding(0, 0, 0, 8) };
            auto.CheckedChanged += (_, _) => { P.AutoApplyGames = auto.Checked; _save(); };
            pf.Controls.Add(auto);
            pf.Controls.Add(_profiles);
            pc.Controls.Add(pf);
            _body.Controls.Add(pc);

            _ask.Click += async (_, _) => await AskAi();
            _start.Click += (_, _) => StartTest();
            _crash.Click += (_, _) => _test?.UserReportsCrash();
            _stop.Click += (_, _) => _test?.Stop();
            _timer.Tick += (_, _) => OnTick();
            _timer.Start();
            VisibleChanged += (_, _) => { if (Visible) { FillScenarios(); ShowAiInfo(); OnTick(); } };
            ShowAiInfo();
            FillScenarios();
            RebuildProfiles();
        }
        Disposed += (_, _) => _timer.Dispose();
        UpdateEnabled();
    }

    // ---------------- Montagem ----------------

    static Card NewCard(Color? stripe) => new() { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = new Padding(0, 0, 0, 14), Padding = new Padding(20, 14, 20, 14), Stripe = stripe };
    static FlowLayoutPanel Flow() => new() { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, BackColor = Theme.Surface };
    static Label Title(string t) => new() { Text = t, AutoSize = true, Font = Ui.Hud(11.5f), ForeColor = Theme.Text, Margin = new Padding(0, 0, 0, 4) };
    static Label Para(string t, int w) => new() { Text = t, AutoSize = true, MaximumSize = new Size(w, 0), ForeColor = Theme.SubText, Margin = new Padding(0, 0, 0, 8) };

    void FitWidths()
    {
        int w = Math.Max(700, ClientSize.Width - Padding.Horizontal - 4);
        foreach (Control c in _stack.Controls) if (c is Card) c.MinimumSize = new Size(w, 0);
        foreach (Control c in _body.Controls) if (c is Card) c.MinimumSize = new Size(w, 0);
        _log.Width = Math.Min(900, w - 44);
        _bar.Width = Math.Min(700, w - 44);
        Ui.WidenParagraphs(this, w - 48);
    }

    void UpdateEnabled()
    {
        _body.Enabled = P.RisksAccepted;
        _ask.Enabled = P.RisksAccepted && _test == null;
        _start.Enabled = P.RisksAccepted && _test == null && _prop != null;
    }

    sealed record Scenario(string Key, string Name) { public override string ToString() => Name; }

    void FillScenarios()
    {
        var sel = (_scenario.SelectedItem as Scenario)?.Key;
        var items = new List<Scenario> { new(GpuOc.GeneralKey, "Uso geral (todos os jogos)") };
        foreach (var r in SessionStore.List(60).Where(r => r.Exe != "manual").GroupBy(r => r.Exe, StringComparer.OrdinalIgnoreCase))
            items.Add(new Scenario(r.Key, r.First().Name));
        foreach (var p in P.Profiles.Where(p => !items.Any(i => i.Key.Equals(p.Key, StringComparison.OrdinalIgnoreCase))))
            items.Add(new Scenario(p.Key, p.Name));
        _scenario.BeginUpdate();
        _scenario.Items.Clear();
        foreach (var i in items) _scenario.Items.Add(i);
        _scenario.SelectedIndex = Math.Max(0, items.FindIndex(i => i.Key == sel));
        _scenario.EndUpdate();
    }

    // ---------------- IA ----------------

    void ShowAiInfo()
    {
        var ai = AiSettings.From(_cfg);
        _aiInfo.Text = $"IA usada: {ai.Display}" + (ai.Missing is string m ? $". {m}" : " (troque em Configurações → Assistente de IA).");
        _aiInfo.ForeColor = ai.Missing != null ? Theme.Warn : Theme.SubText;
    }

    async Task AskAi()
    {
        if (_t == null) return;
        var ai = AiSettings.From(_cfg);
        if (ai.Missing is string miss) { _askState.ForeColor = Theme.Danger; _askState.Text = miss; return; }
        var sc = _scenario.SelectedItem as Scenario ?? new Scenario(GpuOc.GeneralKey, "Uso geral");
        string priority = GpuOcAdvisor.Priorities[Math.Clamp(_priority.SelectedIndex, 0, 2)];
        string scenarioText = sc.Key == GpuOc.GeneralKey ? "uso geral em jogos (vale para todos)" : $"o jogo {sc.Name} ({sc.Key}.exe)";
        string ctx = GpuOcAdvisor.BuildContext(_cfg, _hw, _t, sc.Key, scenarioText, priority);
        _ask.Enabled = false; _start.Visible = _useFan.Visible = false;
        _askState.ForeColor = Theme.SubText; _askState.Text = $"{ai.Display} está pensando… (20 a 60 segundos)";
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(3));
            var prop = await Task.Run(() => GpuOcAdvisor.AskAsync(ai, ctx, _t, cts.Token));
            _prop = prop; _propKey = sc.Key; _propName = sc.Key == GpuOc.GeneralKey ? "Uso geral" : sc.Name;
            ShowProposal(prop);
            _askState.Text = "Pronto. Revise e clique em Testar e aplicar.";
        }
        catch (Exception ex) { _askState.ForeColor = Theme.Danger; _askState.Text = AiClient.FriendlyError(ex, ai); }
        finally { UpdateEnabled(); }
    }

    void ShowProposal(GpuOcProposal p)
    {
        var sb = new StringBuilder();
        sb.AppendLine(p.Explanation.Trim());
        sb.AppendLine();
        sb.AppendLine($"Alvo: {p.Target}.");
        sb.AppendLine($"Teste: {GpuOc.Steps(StartFor(_propKey), p.Target).Count} passo(s) de {p.MinutesPerStep} min com o jogo rodando; para se passar de {p.MaxTemp:0} °C.");
        if (GpuOc.KnownFailure(P, _t!.Name, p.Target) is { } bad)
            sb.AppendLine($"Atenção: {bad.Settings} já falhou aqui em {bad.When:dd/MM}. O teste vai parar antes se acontecer de novo.");
        if (!string.IsNullOrWhiteSpace(p.Warnings)) { sb.AppendLine(); sb.AppendLine("Cuidado: " + p.Warnings.Trim()); }
        if (p.FanCurve != null) sb.AppendLine("Curva sugerida para a ventoinha da GPU: " + string.Join("  ", p.FanCurve.Select(c => $"{c.Temp:0}°→{c.Percent:0}%")));
        _proposal.Text = sb.ToString().TrimEnd();
        _proposal.Visible = true;
        _useFan.Visible = p.FanCurve != null && _hw.Fans.Any(f => f.IsGpu);
        _useFan.Checked = _useFan.Visible;
        _start.Visible = true;
    }

    GpuOcSettings StartFor(string key) =>
        P.Profiles.FirstOrDefault(x => x.Key == key && x.Gpu == _t?.Name)?.Stable is { } s && _prop != null &&
        s.CoreOffset <= _prop.Target.CoreOffset && s.MemOffset <= _prop.Target.MemOffset ? s : GpuOcSettings.Stock;

    // ---------------- Teste ----------------

    void StartTest()
    {
        if (_t == null || _prop == null || _test != null) return;
        if (MessageBox.Show(this,
                "Abra o jogo (ou um benchmark pesado) e deixe rodando enquanto o teste acontece. O programa só conta o tempo em que a placa estiver trabalhando de verdade.\n\n" +
                "Se aparecerem quadradinhos, piscadas, cores estranhas na imagem, ou se o jogo fechar sozinho, volte aqui e clique em \"O jogo travou\".\n\n" +
                "Se o PC travar de vez, reinicie: o programa volta tudo ao padrão quando abrir.\n\nComeçar agora?",
                "Teste de overclock", MessageBoxButtons.YesNo, MessageBoxIcon.Information) != DialogResult.Yes) return;

        if (_autoKey != null) { _t.Apply(GpuOcSettings.Stock); _autoKey = null; }
        var prof = P.Profiles.FirstOrDefault(x => x.Key == _propKey && x.Gpu == _t.Name);
        if (prof == null) { prof = new GpuOcProfile { Key = _propKey, Name = _propName, Gpu = _t.Name }; P.Profiles.Add(prof); }
        prof.Target = _prop.Target;
        prof.MaxTemp = _prop.MaxTemp;
        prof.MinutesPerStep = _prop.MinutesPerStep;
        prof.Explanation = _prop.Explanation;
        prof.Priority = GpuOcAdvisor.Priorities[Math.Clamp(_priority.SelectedIndex, 0, 2)];
        prof.Updated = DateTime.Now;
        if (_useFan.Visible && _useFan.Checked && _prop.FanCurve != null) _applyFanCurve(_prop.FanCurve);
        _save();

        _ours = true;
        _test = new GpuOcTest(_t, P, prof);
        _test.Changed += ShowTest;
        _test.Finished += t =>
        {
            Notify?.Invoke("Teste de overclock terminou", t.Message);
            _test = null;
            _save();
            UpdateEnabled();
            RebuildProfiles();
            ShowTest(t);
        };
        _testCard.Visible = true;
        _crash.Visible = _stop.Visible = true;
        UpdateEnabled();
        _test.Start();
        ShowTest();
    }

    void ShowTest() { if (_test != null) ShowTest(_test); }

    void ShowTest(GpuOcTest t)
    {
        bool done = t.State is GpuOcTest.Phase.Passed or GpuOcTest.Phase.Failed or GpuOcTest.Phase.Stopped;
        _testTitle.Text = done
            ? t.State == GpuOcTest.Phase.Passed ? "Teste concluído: estável" : t.State == GpuOcTest.Phase.Failed ? "Teste parou por segurança" : "Teste parado"
            : $"Testando passo {t.StepIndex + 1} de {t.StepCount}: {t.Testing}";
        _testCard.Stripe = done ? (t.State == GpuOcTest.Phase.Passed ? Theme.Good : Theme.Warn) : t.State == GpuOcTest.Phase.WaitingLoad ? Theme.Warn : Theme.Accent;
        _testMsg.Text = done ? t.Message : $"{t.Message}  ({t.LoadSeconds / 60}:{t.LoadSeconds % 60:00} de {t.StepSeconds / 60}:00 neste passo)";
        _bar.Value = t.Progress;
        string log = string.Join("\r\n", t.Log);
        if (_log.Text != log) { _log.Text = log; _log.SelectionStart = _log.TextLength; _log.ScrollToCaret(); }
        _crash.Visible = _stop.Visible = !done;
        _testCard.Invalidate();
    }

    void OnTick()
    {
        if (_t == null) return;
        var st = _t.Read();
        if (Visible)
        {
            string F(float? v, string u, string fmt = "0") => v is float f ? f.ToString(fmt) + " " + u : "–";
            _live.Text = $"Agora: {F(st.TempC, "°C")} · núcleo {F(st.CoreMHz, "MHz")} · memória {F(st.MemMHz, "MHz")} · {F(st.PowerW, "W")} · uso {F(st.UtilPct, "%")}" +
                         (st.PowerCapped ? " · limitada por energia" : "") + (st.ThermalCapped ? " · limitada por temperatura" : "");
            _applied.Text = "Ajuste aplicado: " + _t.Current + (_autoKey != null ? $" (automático: {P.Profiles.FirstOrDefault(p => p.Key == _autoKey)?.Name})" : "");
        }
        if (_test != null) { _test.Tick(st); return; }

        // Fora do teste: se o overclock estiver aplicado e algo der errado, volta ao padrão.
        if (!_ours || _t.Current.IsStock) { _hotSecs = 0; return; }
        if (st.Lost) { ResetToStock("A placa de vídeo parou de responder. Voltei ao padrão."); return; }
        if (st.TempC is >= GpuOc.MaxTestTemp + 2) { if (++_hotSecs >= 5) ResetToStock($"A placa chegou a {st.TempC:0} °C com overclock. Voltei ao padrão."); }
        else _hotSecs = 0;
    }

    // ---------------- Perfis salvos ----------------

    void RebuildProfiles()
    {
        if (_t == null) return;
        SuspendLayout();
        foreach (Control c in _profiles.Controls.Cast<Control>().ToList()) c.Dispose();
        _profiles.Controls.Clear();
        var list = P.Profiles.Where(p => p.Gpu == _t.Name).OrderByDescending(p => p.Updated).ToList();
        if (list.Count == 0) _profiles.Controls.Add(Para("Nenhum ainda. Peça uma sugestão à IA e faça o teste.", 760));
        foreach (var p in list)
        {
            var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false, BackColor = Theme.Surface, Margin = new Padding(0, 0, 0, 6) };
            var color = p.Suspect ? Theme.Danger : p.Stable == null ? Theme.SubText : p.Status.StartsWith("Estável") ? Theme.Good : Theme.Warn;
            var pill = new Pill { Text = p.Suspect ? "Travou: teste de novo" : p.Status, Color = color, Margin = new Padding(0, 4, 10, 0) };
            row.Controls.Add(pill);
            row.Controls.Add(new Label
            {
                AutoSize = true, ForeColor = Theme.Text, Margin = new Padding(0, 8, 12, 0),
                Text = $"{p.Name} · {p.Priority} · {(p.Stable is { } s ? s.ToString() : "sem valor estável")} · {p.Updated:dd/MM HH:mm}"
            });
            var apply = new NiceButton("Aplicar", NiceButton.Kind.Secondary) { Height = 30, Margin = new Padding(0, 2, 6, 0), Enabled = p.Stable is { IsStock: false } };
            apply.Click += (_, _) =>
            {
                if (_test != null || p.Stable == null) return;
                if (p.Suspect && MessageBox.Show(this, "O PC travou da última vez com este overclock. Aplicar mesmo assim?", "Overclock", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
                ApplyStable(p, auto: false);
            };
            var del = new NiceButton("", NiceButton.Kind.Ghost, Icon2.Trash) { Height = 30, Margin = new Padding(0, 2, 0, 0) };
            del.Click += (_, _) => { P.Profiles.Remove(p); _save(); RebuildProfiles(); };
            row.Controls.Add(apply); row.Controls.Add(del);
            _profiles.Controls.Add(row);
        }
        ResumeLayout();
    }

    /// <summary>Aplica o valor estável do perfil. Devolve o erro do driver (ou null).</summary>
    string? ApplyStable(GpuOcProfile p, bool auto)
    {
        if (_t == null || p.Stable == null) return "sem valor estável";
        var s = GpuOc.Clamp(p.Stable, _t);
        _ours = true;
        GpuOcGuard.Mark("aplicado", p.Key, s);
        var err = _t.Apply(s);
        if (err != null)
        {
            _t.Apply(GpuOcSettings.Stock);
            GpuOcGuard.Mark("padrao", "", GpuOcSettings.Stock);
            Notify?.Invoke("Overclock", "Não consegui aplicar: " + err);
            return err;
        }
        _autoKey = auto ? p.Key : null;
        if (auto) Notify?.Invoke("Overclock aplicado", $"{p.Name}: {s}. Volta ao padrão quando o jogo fechar.");
        return null;
    }

    void ResetToStock(string why)
    {
        if (_t == null) return;
        bool was = !_t.Current.IsStock;
        _t.Apply(GpuOcSettings.Stock);
        GpuOcGuard.Mark("padrao", "", GpuOcSettings.Stock);
        _autoKey = null;
        _ours = false;
        if (was) Notify?.Invoke("Overclock desligado", why);
    }

    // ---------------- Celular (thread da interface) ----------------

    public IGpuTuner? Tuner => _t;
    public string Why => _why;
    public GpuOcPrefs Prefs => P;
    public GpuOcTest? RunningTest => _test;
    /// <summary>Perfil aplicado sozinho porque um jogo abriu (null = nenhum).</summary>
    public string? AutoKey => _autoKey;

    /// <summary>Aplica um perfil salvo pelo celular. Devolve o motivo de não aplicar (ou null).</summary>
    public string? RemoteApply(string key)
    {
        if (_t == null) return string.IsNullOrEmpty(_why) ? "Esta placa de vídeo não permite overclock pelo programa." : _why;
        if (!P.RisksAccepted) return "Libere o overclock no PC primeiro (aba Overclock, \"Entendi os riscos\").";
        if (_test != null) return "Tem um teste de overclock rodando. Pare o teste antes.";
        var p = P.Profiles.FirstOrDefault(x => x.Gpu == _t.Name && x.Key.Equals(key, StringComparison.OrdinalIgnoreCase));
        if (p == null) return "Perfil de overclock não encontrado.";
        if (p.Stable is not { IsStock: false }) return "Esse perfil ainda não tem um ajuste estável.";
        if (p.Suspect) return "O PC travou da última vez com este ajuste. Para aplicar mesmo assim, use o PC (ele pede confirmação).";
        var err = ApplyStable(p, auto: false);
        return err == null ? null : "Não consegui aplicar: " + err;
    }

    /// <summary>Volta a placa ao padrão de fábrica (para o teste, se houver).</summary>
    public void RemoteReset()
    {
        _test?.Stop();
        ResetToStock("Você voltou a placa ao padrão pelo celular.");
    }

    /// <summary>Para o teste em andamento (fica o último passo que passou).</summary>
    public void RemoteStop() => _test?.Stop();

    // ---------------- Chamadas do MainForm ----------------

    /// <summary>Um jogo abriu (exe) ou fechou (null).</summary>
    public void OnGameChanged(string? exe)
    {
        if (_t == null || !P.RisksAccepted || _test != null) return;
        if (exe == null) { if (_autoKey != null && _ours) ResetToStock("O jogo fechou. Placa de volta ao padrão."); return; }
        if (!P.AutoApplyGames || _crashedThisRun) return;
        var p = P.Profiles.FirstOrDefault(x => x.Gpu == _t.Name && x.Key.Equals(exe, StringComparison.OrdinalIgnoreCase) && x.Stable is { IsStock: false } && !x.Suspect)
             ?? P.Profiles.FirstOrDefault(x => x.Gpu == _t.Name && x.Key == GpuOc.GeneralKey && x.Stable is { IsStock: false } && !x.Suspect);
        if (p != null && (_t.Current.IsStock || _ours)) ApplyStable(p, auto: true);
    }

    /// <summary>A segurança de temperatura do programa disparou: tira o overclock.</summary>
    public void OnSafety()
    {
        _test?.Stop();
        if (_t != null && _ours && !_t.Current.IsStock) ResetToStock("A temperatura passou do limite de segurança. Overclock desligado.");
    }

    /// <summary>
    /// Ao abrir o programa: se ficou marcado "testando" ou "aplicado", o PC (ou o programa) travou com overclock.
    /// Registra a falha, volta ao padrão e devolve uma mensagem para mostrar.
    /// </summary>
    public string? CheckLastRun()
    {
        var g = GpuOcGuard.Read();
        if (g == null || g.Phase == "padrao") return null;
        _crashedThisRun = true;
        _t?.Apply(GpuOcSettings.Stock);
        GpuOcGuard.Mark("padrao", "", GpuOcSettings.Stock);
        string gpu = _t?.Name ?? "";
        var prof = P.Profiles.FirstOrDefault(p => p.Key == g.Key && (gpu == "" || p.Gpu == gpu));
        string msg;
        if (g.Phase == "testando")
        {
            P.Attempts.Add(new GpuOcAttempt { When = g.When, Gpu = gpu, Key = g.Key, Settings = g.Settings, Ok = false, Reason = "o PC travou ou reiniciou durante o teste" });
            if (prof != null)
            {
                prof.Stable = g.LastGood is { IsStock: false } lg ? GpuOc.WithMargin(lg) : null;
                prof.Status = prof.Stable != null ? "Estável (abaixo do alvo)" : "Não estável: padrão";
                prof.Updated = DateTime.Now;
            }
            msg = $"Da última vez o PC travou (ou foi desligado) durante o teste de overclock ({g.Settings}). A placa voltou ao padrão de fábrica e esse valor foi marcado como instável, para a IA não sugerir de novo.";
        }
        else
        {
            P.Attempts.Add(new GpuOcAttempt { When = g.When, Gpu = gpu, Key = g.Key, Settings = g.Settings, Ok = false, Reason = "o PC travou ou desligou com o overclock aplicado (pode não ter sido o overclock)" });
            if (prof != null) prof.Suspect = true;
            msg = $"O programa não fechou normalmente da última vez, e o overclock ({g.Settings}) estava aplicado. Pode ter sido queda de energia ou outro problema, mas por segurança ele não vai ser aplicado sozinho até você testar de novo.";
        }
        P.EnsureDefaults();
        _save();
        RebuildProfiles();
        return msg;
    }

    /// <summary>Programa fechando ou Windows desligando: volta ao padrão.</summary>
    public void Shutdown()
    {
        _timer.Stop();
        if (_hw.Preview) return;
        try
        {
            if (_t != null && _ours && !_t.Current.IsStock) _t.Apply(GpuOcSettings.Stock);
            GpuOcGuard.Mark("padrao", "", GpuOcSettings.Stock);
        }
        catch { }
        _t?.Dispose();
    }
}
