namespace ControleVentoinhas;

// Perfil por jogo (3.25): cada jogo pode ter o próprio perfil de ventoinhas. Cartão em Configurações.
// A troca em si fica em WantedAutoProfile (MainForm.Phone.cs), igual no Linux (ServiceHost.cs).
public partial class MainForm
{
    Action? _gamesReload;

    const string GeneralGame = "(perfil geral de jogo)";
    const string NoSwitch = "(não trocar)";

    void BuildGameProfilesSection(TableLayoutPanel t, Action<TableLayoutPanel, string, Control, string?> rowOf, Func<string, bool, CheckBox> check)
    {
        var a = _cfg.AutoProfile;
        var on = check("Trocar o perfil sozinho (jogo aberto e horário da noite)", a.Enabled);
        var general = new NiceCombo { Width = 220 };
        var list = new FlowLayoutPanel
        {
            AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, BackColor = Theme.Surface, Margin = new Padding(0, 4, 0, 4),
        };
        var hint = new Label
        {
            AutoSize = true, MaximumSize = new Size(520, 0), ForeColor = Theme.SubText, Margin = new Padding(0, 2, 0, 6),
            Text = "Os jogos aparecem aqui depois de abrir uma vez com a Central do PC ligada. Quando o jogo fecha, volta o perfil de antes. " +
                   "Se você trocar o perfil na mão no meio do jogo, a Central respeita a sua escolha.",
        };
        rowOf(t, "Troca automática", on, null);
        rowOf(t, "Perfil geral de jogo", general, "para os jogos sem perfil próprio");
        var head = new Label { Text = "PERFIL DE CADA JOGO", AutoSize = true, Font = Ui.Hud(9.5f), ForeColor = Theme.SubText, Margin = new Padding(0, 10, 0, 2) };
        t.Controls.Add(head); t.SetColumnSpan(head, 2);
        t.Controls.Add(list); t.SetColumnSpan(list, 2);
        t.Controls.Add(hint); t.SetColumnSpan(hint, 2);

        bool loading = false;
        void Changed()
        {
            _saver.Request();
            EvaluateAutoProfile();
        }

        void Load()
        {
            loading = true;
            try
            {
                var p = _cfg.AutoProfile;
                on.Checked = p.Enabled;
                general.BeginUpdate();
                general.Items.Clear();
                general.Items.Add(NoSwitch);
                foreach (var pr in _cfg.Profiles) general.Items.Add(pr.Name);
                general.SelectedItem = p.Game != null && _cfg.Profiles.Any(x => x.Name == p.Game) ? p.Game : NoSwitch;
                general.EndUpdate();

                list.SuspendLayout();
                foreach (Control c in list.Controls.Cast<Control>().ToList()) c.Dispose();
                list.Controls.Clear();
                // Os que têm perfil próprio primeiro, depois os vistos há pouco
                var games = p.Games.Select(g => (g.Exe, g.Name))
                    .Concat(p.Seen.Select(g => (g.Exe, g.Name)))
                    .DistinctBy(g => g.Exe, StringComparer.OrdinalIgnoreCase).ToList();
                if (games.Count == 0)
                    list.Controls.Add(new Label { AutoSize = true, ForeColor = Theme.SubText, Text = "Nenhum jogo ainda. Abra um jogo e ele aparece aqui.", Margin = new Padding(0, 4, 0, 4) });
                foreach (var (exe, name) in games)
                {
                    var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false, BackColor = Theme.Surface, Margin = new Padding(0, 1, 0, 1) };
                    bool running = _sessions.Game?.Exe.Equals(exe, StringComparison.OrdinalIgnoreCase) == true;
                    row.Controls.Add(new Label
                    {
                        AutoSize = false, Width = 260, Height = 26, TextAlign = ContentAlignment.MiddleLeft, UseMnemonic = false, AutoEllipsis = true,
                        Text = (running ? "▶ " : "") + name, ForeColor = running ? Theme.Good : Theme.Text, Margin = new Padding(0, 2, 8, 0),
                    });
                    var combo = new NiceCombo { Width = 220, Margin = new Padding(0, 2, 8, 0) };
                    combo.Items.Add(GeneralGame);
                    foreach (var pr in _cfg.Profiles) combo.Items.Add(pr.Name);
                    combo.SelectedItem = p.For(exe)?.Profile is string gp && _cfg.Profiles.Any(x => x.Name == gp) ? gp : GeneralGame;
                    string gExe = exe, gName = name;
                    combo.SelectedIndexChanged += (_, _) =>
                    {
                        if (loading) return;
                        var pp = _cfg.AutoProfile;
                        pp.Games.RemoveAll(x => x.Exe.Equals(gExe, StringComparison.OrdinalIgnoreCase));
                        if (combo.SelectedItem is string sel && sel != GeneralGame)
                        {
                            pp.Games.Add(new GameProfile { Exe = gExe, Name = gName, Profile = sel });
                            if (!pp.Enabled) { pp.Enabled = true; loading = true; on.Checked = true; loading = false; }
                        }
                        Changed();
                    };
                    row.Controls.Add(combo);
                    row.Controls.Add(new Label { AutoSize = true, ForeColor = Theme.SubText, Text = gExe + (OperatingSystem.IsWindows() ? ".exe" : ""), Margin = new Padding(0, 8, 0, 0) });
                    list.Controls.Add(row);
                }
                list.ResumeLayout();
            }
            finally { loading = false; }
        }

        on.CheckedChanged += (_, _) => { if (loading) return; _cfg.AutoProfile.Enabled = on.Checked; Changed(); };
        general.SelectedIndexChanged += (_, _) =>
        {
            if (loading) return;
            _cfg.AutoProfile.Game = general.SelectedItem is string s && s != NoSwitch ? s : null;
            Changed();
        };

        // Recarrega quando um jogo abre/fecha, quando o celular muda a troca automática e quando os perfis mudam
        _gamesReload = () => { if (!t.IsDisposed) Load(); };
        _sessions.GameChanged += GamesReloadSoon;
        t.Disposed += (_, _) => _sessions.GameChanged -= GamesReloadSoon;
        Load();
    }

    void GamesReloadSoon()
    {
        if (IsDisposed) return;
        if (InvokeRequired) BeginInvoke(() => _gamesReload?.Invoke());
        else _gamesReload?.Invoke();
    }
}
