using System.Diagnostics;

namespace ControleVentoinhas;

// Independente do tema, da configuração, do servidor e dos serviços de hardware.
internal sealed class RecoveryForm : Form
{
    readonly Label _status = new() { AutoSize = true, MaximumSize = new Size(610, 0), Margin = new Padding(0, 14, 0, 8) };
    readonly ComboBox _tests = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 440 };
    readonly FlowLayoutPanel _actions = new() { Dock = DockStyle.Fill, Padding = new Padding(22), AutoScroll = true };
    bool _testing;

    internal RecoveryForm()
    {
        Text = "Central do PC   •   Modo seguro";
        Font = new Font("Segoe UI", 10);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(699, 525);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Color.FromArgb(12, 21, 34);
        ForeColor = Color.WhiteSmoke;
        Controls.Add(_actions);
        void Line(Control c) { _actions.Controls.Add(c); _actions.SetFlowBreak(c, true); }
        void Title(string text) => Line(new Label { Text = text, AutoSize = true, Font = new Font(Font, FontStyle.Bold),
            ForeColor = Color.Turquoise, Margin = new Padding(0, 14, 0, 6) });
        Button ActionButton(string name, Action action)
        {
            var button = new Button { Text = name, FlatStyle = FlatStyle.Flat, AutoSize = true, Padding = new Padding(7, 3, 7, 3),
                BackColor = Color.FromArgb(27, 49, 72), Margin = new Padding(2, 3, 8, 3) };
            button.FlatAppearance.BorderColor = Color.SteelBlue;
            button.Click += (_, _) =>
            {
                try { action(); }
                catch (Exception ex) { Failure(ex); }
            };
            _actions.Controls.Add(button);
            return button;
        }
        Title("CENTRAL DO PC    /    RECUPERAÇÃO    " + AppInfo.Version);
        Line(new Label { AutoSize = true, MaximumSize = new Size(620, 0), Text =
            "O monitoramento está suspenso. Este modo não aplica perfis, ajustes de GPU nem comandos de ventoinhas." +
            (StartupLog.Failures == 0 ? "" : $"\nInterrupções consecutivas: {StartupLog.Failures}    •    Última etapa: {StartupLog.Previous}") });
        Title("Testar um módulo em processo separado");
        _tests.Items.AddRange(Recovery.Probes.Values.Cast<object>().ToArray());
        _tests.SelectedIndex = 0;
        _actions.Controls.Add(_tests);
        _actions.SetFlowBreak(ActionButton("Executar teste", Test), true);
        Line(_status);
        _status.Text = "Selecione uma verificação. Os testes de hardware são apenas de leitura.";
        ActionButton("Testador completo", () => Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "--testador") { UseShellExecute = false }));
        Title("Diagnóstico");
        ActionButton("Abrir registros", () => Process.Start(new ProcessStartInfo(StartupLog.Folder) { UseShellExecute = true })).Enabled = StartupLog.Available;
        ActionButton("Exportar ZIP", Export).Enabled = StartupLog.Available;
        _actions.SetFlowBreak(ActionButton("Minidumps locais", Recovery.ConfigureDumps), true);
        Title("Manutenção");
        ActionButton("Instalar / reparar / atualizar", () => { if (Recovery.Execute("--instalar")) Close(); });
        ActionButton("Reverter", () => { if (Recovery.Execute("--reverter")) Close(); }).Enabled = Installer.CanRollback;
        ActionButton("Desinstalar", () => { if (Recovery.Execute("--desinstalar")) Close(); }).Enabled = File.Exists(Installer.InstalledExe);
        FormClosing += (_, e) => { if (_testing && e.CloseReason == CloseReason.UserClosing) e.Cancel = true; };
        Shown += (_, _) => StartupLog.Write("Modo seguro Shown");
    }

    void Failure(Exception ex)
    {
        StartupLog.Error("manutencao", ex);
        _status.Text = "Falha (" + ex.GetType().Name + "). Consulte os registros. Para reparar, use o ZIP completo.";
    }

    async void Test()
    {
        if (_testing) return;
        _testing = true;
        _actions.Enabled = false;
        string id = Recovery.Probes.Keys.ElementAt(_tests.SelectedIndex);
        try
        {
            _status.Text = "Verificando… aguarde até 60 segundos.";
            using var child = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "--teste=" + id) { UseShellExecute = false })!;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            try { await child.WaitForExitAsync(timeout.Token); }
            catch (OperationCanceledException)
            {
                child.Kill();
                await child.WaitForExitAsync();
                StartupLog.Write($"TEMPO ESGOTADO teste.{id}");
                _status.Text = "Tempo esgotado. O processo de teste foi encerrado.";
                return;
            }
            StartupLog.Write($"RESULTADO teste.{id} codigo={child.ExitCode}");
            _status.Text = child.ExitCode switch
            {
                0 => "Concluído sem erro.",
                3 => "Recurso indisponível ou sem leitura válida.",
                _ => $"Falha no processo (0x{child.ExitCode:X8}). Abra os registros para consultar a última etapa."
            };
        }
        catch (Exception ex) { Failure(ex); }
        finally { _testing = false; if (!IsDisposed) _actions.Enabled = true; }
    }

    void Export()
    {
        using var dlg = new SaveFileDialog { Filter = "Diagnóstico ZIP|*.zip", FileName = $"CentralPC-{DateTime.Now:yyyyMMdd-HHmmss}.zip" };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        string temp = dlg.FileName + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try { StartupLog.Export(temp); File.Move(temp, dlg.FileName, true); }
        finally { if (File.Exists(temp)) File.Delete(temp); }
        _status.Text = "Relatório salvo. O ZIP contém apenas registros técnicos.";
    }
}
