namespace ControleVentoinhas;

// Reiniciar no outro sistema (3.26): cartão em Configurações (Windows). O botão pede confirmação, e o PC avisa
// 30 s antes (dá para cancelar). Só no fim o BootNext é armado (BootSwitch.Prepare), com o BitLocker suspenso por 1 reinício.
public partial class MainForm
{
    const string AutoEntry = "Automático (achar sozinho)";

    void BuildBootSwitchSection(TableLayoutPanel t, Action<TableLayoutPanel, string, Control, string?> rowOf, Func<string, bool, CheckBox> check)
    {
        // 3.27: sem o aviso de 30 s (vale para Desligar, Reiniciar e Reiniciar no outro sistema pedidos pelo PC, celular ou relógio)
        var skip = check("Desligar e reiniciar na hora, sem o aviso de 30 s", _cfg.Power.SkipTimer);
        skip.CheckedChanged += (_, _) => { _cfg.Power.SkipTimer = skip.Checked; _saver.Request(); };
        var skipHint = new Label
        {
            AutoSize = true, MaximumSize = new Size(520, 0), ForeColor = Theme.SubText, Margin = new Padding(0, 2, 0, 6),
            Text = "Desligar, Reiniciar e Reiniciar no outro sistema rodam 2 s depois da confirmação do aparelho. O desligamento agendado, o timer e o fim do download continuam avisando.",
        };
        rowOf(t, "Sem aviso de 30 s", skip, null);
        t.Controls.Add(skipHint); t.SetColumnSpan(skipHint, 2);

        var status = new Label { AutoSize = true, MaximumSize = new Size(520, 0), ForeColor = Theme.SubText, Margin = new Padding(0, 6, 0, 4), Text = "Procurando as entradas do firmware…" };
        var combo = new NiceCombo { Width = 300 };
        var go = new NiceButton("Reiniciar no Linux", NiceButton.Kind.Danger) { Enabled = false, Width = 220 };
        var again = new NiceButton("Procurar de novo", NiceButton.Kind.Secondary);
        var hint = new Label
        {
            AutoSize = true, MaximumSize = new Size(520, 0), ForeColor = Theme.SubText, Margin = new Padding(0, 2, 0, 6),
            Text = "Vale só para a próxima inicialização: a ordem de boot do firmware não muda. Se o BitLocker estiver ligado em C:, " +
                   "ele é suspenso por 1 reinício para o Windows não pedir a chave de recuperação quando você voltar. " +
                   "O celular e o relógio também mostram esse botão. Antes de reiniciar aparece o aviso de 30 s, que dá para cancelar.",
        };
        rowOf(t, "Entrada do outro sistema", combo, null);
        t.Controls.Add(status); t.SetColumnSpan(status, 2);
        var buttons = new FlowLayoutPanel { AutoSize = true, WrapContents = false, BackColor = Theme.Surface, Margin = new Padding(0, 2, 0, 2) };
        buttons.Controls.Add(go); buttons.Controls.Add(again);
        t.Controls.Add(buttons); t.SetColumnSpan(buttons, 2);
        t.Controls.Add(hint); t.SetColumnSpan(hint, 2);

        BootState? state = null;
        bool loading = false;
        async void Load()
        {
            string? chosen = _cfg.BootSwitch.Entry;
            status.Text = "Procurando as entradas do firmware…";
            go.Enabled = again.Enabled = false;
            BootState st;
            try { st = await Task.Run(() => BootSwitch.Read(chosen)); }
            catch (Exception ex) { st = BootSwitch.Build("windows", new(), chosen, null, ex.Message); }
            if (IsDisposed) return;
            state = st;
            loading = true;
            combo.Items.Clear();
            combo.Items.Add(AutoEntry);
            foreach (var e in st.Entries) combo.Items.Add($"{e.Name}  {e.Id}");
            combo.SelectedIndex = !st.Auto && st.Entry != null ? Math.Max(0, st.Entries.FindIndex(e => e.Id == st.Entry.Id) + 1) : 0;
            loading = false;
            go.Text = "Reiniciar no " + st.TargetLabel;
            go.Enabled = st.Available;
            again.Enabled = true;
            string bl = st.BitLocker switch { "on" => " BitLocker ligado em C: (será suspenso por 1 reinício).", "off" => " BitLocker desligado em C:.", _ => "" };
            status.ForeColor = st.Available ? Theme.Good : Theme.Warn;
            status.Text = st.Available
                ? $"● Pronto: reinicia em \"{st.Entry!.Name}\" ({(st.Auto ? "achei sozinho" : "escolhida por você")})." + bl
                : "● " + st.Reason;
        }
        combo.SelectedIndexChanged += (_, _) =>
        {
            if (loading || state == null) return;
            _cfg.BootSwitch.Entry = combo.SelectedIndex <= 0 ? null : state.Entries[combo.SelectedIndex - 1].Id;
            _saver.Request();
            Load();
        };
        again.Click += (_, _) => Load();
        go.Click += (_, _) =>
        {
            if (state is not { Available: true, Entry: { } entry }) return;
            if (_power == null) return;
            if (_power.PendingAction != null) { MessageBox.Show(this, "Já tem um reinício ou desligamento contando. Cancele antes.", Text, MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
            if (MessageBox.Show(this, $"Reiniciar o PC agora no {state.TargetLabel}? Salve o que estiver aberto. " + (_cfg.Power.SkipTimer ? "Reinicia em 2 s, sem o aviso." : "Aparece um aviso de 30 s que dá para cancelar."),
                    "Reiniciar no " + state.TargetLabel, MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
            _power.RestartInto(entry, state.TargetLabel, $"Reiniciar no {state.TargetLabel}. Pedido neste PC.");
        };
        if (_hw.Preview) return;
        HandleCreated += (_, _) => Load();
        if (IsHandleCreated) Load();
    }
}
