using System.Diagnostics;
using System.IO.Compression;
using System.Text;

namespace ControleVentoinhas;

/// <summary>
/// Testador (--testador): roda todas as verificações automáticas (cada uma num processo próprio, para uma queda não
/// derrubar o resto), pergunta o que só a pessoa consegue ver e grava um relatório .zip em Documentos.
/// Nada aqui controla ventoinhas, clock, monitor ou energia.
/// </summary>
internal sealed class TestadorForm : Form
{
    static readonly string[] Manual =
    [
        "Ventoinhas: \"Identificar\" acelerou cada ventoinha certa?",
        "Ventoinhas: trocar de perfil mudou a rotação como esperado?",
        "Janela atual: a troca de abas está fluida?",
        "Janela nova (placa de vídeo): abriu e a troca de abas está fluida?",
        "Janela nova: o Gabinete 3D gira e anima sem engasgar?",
        "Sensores e Gráficos mostram valores que fazem sentido?",
        "Celular: pareou e mostra as temperaturas ao vivo?",
        "Celular: a CPU do celular é igual à do PC?",
        "Celular: brilho e contraste do monitor mudaram de verdade?",
        "Celular: modo de imagem e ajustes da LG mudaram? (anote o código e o nome)",
        "Celular: notificação de alerta chegou?",
        "Desligar com contagem: apareceu e deu para cancelar?",
        "Reiniciar no outro sistema funcionou? (pule se não quiser reiniciar)",
        "RGB: as cores mudaram?",
        "Sessões: o relatório em PDF abriu?",
        "Ícone da bandeja e iniciar com o Windows funcionam?",
        "Atualização automática: instalou sozinha a última versão?",
    ];

    readonly ListView _auto = new() { View = View.Details, FullRowSelect = true, Dock = DockStyle.Fill };
    readonly DataGridView _manual = new() { Dock = DockStyle.Fill, AllowUserToAddRows = false, AllowUserToDeleteRows = false, RowHeadersVisible = false, AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCells };
    readonly Label _status = new() { AutoSize = true, Margin = new Padding(12, 10, 0, 0) };
    readonly Button _run = new() { Text = "Rodar todos os testes", AutoSize = true };
    readonly Button _save = new() { Text = "Salvar relatório", AutoSize = true };
    readonly Button _open = new() { Text = "Abrir pasta", AutoSize = true };
    readonly Dictionary<string, (string Result, string Detail, string Log)> _results = new();
    readonly (string Id, string Label)[] _tests;
    bool _running;

    static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "CentralDoPC-Testes");

    internal TestadorForm()
    {
        Text = "Central do PC   •   Testador " + AppInfo.Version;
        Font = new Font("Segoe UI", 10);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(900, 640);
        MinimumSize = new Size(720, 480);
        StartPosition = FormStartPosition.CenterScreen;

        _tests = [.. Recovery.Probes.Select(p => (p.Key, p.Value)), .. Testes.Extra];
        _auto.Columns.Add("Teste", 420);
        _auto.Columns.Add("Resultado", 380);
        foreach (var (id, label) in _tests) _auto.Items.Add(new ListViewItem([label, "esperando"]) { Name = id });
        _auto.DoubleClick += (_, _) =>
        {
            if (_auto.SelectedItems.Count > 0 && _results.TryGetValue(_auto.SelectedItems[0].Name, out var r))
                MessageBox.Show(r.Detail.Length == 0 ? r.Result : r.Result + "\n\n" + r.Detail, _auto.SelectedItems[0].Text);
        };

        _manual.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Confira você", ReadOnly = true, FillWeight = 55, DefaultCellStyle = new DataGridViewCellStyle { WrapMode = DataGridViewTriState.True } });
        var answer = new DataGridViewComboBoxColumn { HeaderText = "Resposta", FillWeight = 12, FlatStyle = FlatStyle.Flat };
        answer.Items.AddRange("Não testei", "Sim", "Não");
        _manual.Columns.Add(answer);
        _manual.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Observação (escreva o que viu)", FillWeight = 33 });
        _manual.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        _manual.EditMode = DataGridViewEditMode.EditOnEnter;
        foreach (var q in Manual) _manual.Rows.Add(q, "Não testei", "");

        var tabs = new TabControl { Dock = DockStyle.Fill };
        var p1 = new TabPage("Testes automáticos (duplo clique mostra o detalhe)"); p1.Controls.Add(_auto);
        var p2 = new TabPage("Testes que você confere"); p2.Controls.Add(_manual);
        tabs.TabPages.AddRange([p1, p2]);
        var bar = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(8) };
        bar.Controls.AddRange([_run, _save, _open, _status]);
        Controls.Add(tabs);
        Controls.Add(bar);

        _status.Text = "Os testes automáticos só leem. Deixe a Central aberta para testar o servidor do celular.";
        _run.Click += async (_, _) => await RunAll();
        _save.Click += (_, _) => Save(true);
        _open.Click += (_, _) => { Directory.CreateDirectory(Folder); Process.Start(new ProcessStartInfo(Folder) { UseShellExecute = true }); };
        FormClosing += (_, e) => { if (_running && e.CloseReason == CloseReason.UserClosing) e.Cancel = true; };
    }

    async Task RunAll()
    {
        if (_running) return;
        _running = true;
        _run.Enabled = _save.Enabled = false;
        try
        {
            for (int i = 0; i < _tests.Length; i++)
            {
                var (id, label) = _tests[i];
                var row = _auto.Items[i];
                row.SubItems[1].Text = "rodando…";
                row.EnsureVisible();
                _status.Text = $"Teste {i + 1} de {_tests.Length}: {label}";
                var (result, detail, log) = await RunOne(id);
                _results[id] = (result, detail, log);
                row.SubItems[1].Text = result;
                row.ForeColor = result.StartsWith("OK") ? Color.DarkGreen : result.StartsWith("Indisponível") ? Color.DarkGoldenrod : Color.Firebrick;
            }
            Save(false);
        }
        finally
        {
            _running = false;
            if (!IsDisposed) _run.Enabled = _save.Enabled = true;
        }
    }

    static async Task<(string, string, string)> RunOne(string id)
    {
        string logs = Path.Combine(Path.GetTempPath(), "CentralDoPC-registros-" + Guid.NewGuid().ToString("N"));
        string file = Path.Combine(Path.GetTempPath(), "CentralDoPC-detalhe-" + Guid.NewGuid().ToString("N") + ".txt");
        try
        {
            var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false };
            start.ArgumentList.Add("--teste=" + id);
            start.ArgumentList.Add("--detalhe=" + file);
            start.ArgumentList.Add("--registros=" + logs);
            using var child = Process.Start(start)!;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
            try { await child.WaitForExitAsync(timeout.Token); }
            catch (OperationCanceledException)
            {
                try { child.Kill(true); child.WaitForExit(3000); } catch { }
                return ("Falhou: passou de 90 segundos", ReadDetail(file), ReadLogs(logs));
            }
            string result = child.ExitCode switch { 0 => "OK", 3 => "Indisponível ou sem leitura válida", _ => $"Falhou (0x{child.ExitCode:X8})" };
            return (result, ReadDetail(file), ReadLogs(logs));
        }
        catch (Exception ex) { return ("Falhou: " + ex.GetType().Name, "", ReadLogs(logs)); }
        finally
        {
            try { File.Delete(file); } catch { }
            try { Directory.Delete(logs, true); } catch { }
        }
    }

    static string ReadLogs(string folder)
    {
        try
        {
            return Directory.Exists(folder)
                ? string.Concat(Directory.GetFiles(folder, "inicio-*.log").Order().Select(File.ReadAllText))
                : "";
        }
        catch { return ""; }
    }

    static string ReadDetail(string file)
    {
        try { return File.Exists(file) ? File.ReadAllText(file).Trim() : ""; }
        catch { return ""; }
    }

    string Report()
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Testador da Central do PC {AppInfo.Version} — {DateTime.Now:dd/MM/yyyy HH:mm}");
        sb.AppendLine($"Windows {Environment.OSVersion.Version}");
        sb.AppendLine().AppendLine("== Testes automáticos ==");
        foreach (var (id, label) in _tests)
        {
            var r = _results.TryGetValue(id, out var x) ? x : ("não rodado", "", "");
            sb.AppendLine($"{label}: {r.Item1}");
            foreach (var line in r.Item2.Split('\n', StringSplitOptions.RemoveEmptyEntries)) sb.AppendLine("    " + line.TrimEnd());
        }
        sb.AppendLine().AppendLine("== Conferidos por você ==");
        foreach (DataGridViewRow row in _manual.Rows)
        {
            sb.AppendLine($"[{row.Cells[1].Value}] {row.Cells[0].Value}");
            if (row.Cells[2].Value?.ToString() is { Length: > 0 } note) sb.AppendLine("    observação: " + note);
        }
        return sb.ToString();
    }

    void Save(bool announce)
    {
        try
        {
            _manual.EndEdit();
            Directory.CreateDirectory(Folder);
            string zip = Path.Combine(Folder, $"Teste-{DateTime.Now:yyyyMMdd-HHmmss}.zip");
            if (File.Exists(zip)) File.Delete(zip);
            if (StartupLog.Available) StartupLog.Export(zip);
            using (var z = ZipFile.Open(zip, File.Exists(zip) ? ZipArchiveMode.Update : ZipArchiveMode.Create))
            {
                using (var w = new StreamWriter(z.CreateEntry("relatorio.txt").Open(), new UTF8Encoding(true)))
                    w.Write(Report());
                foreach (var (id, r) in _results)
                {
                    if (r.Log.Length == 0) continue;
                    using var log = new StreamWriter(z.CreateEntry($"testes/{id}.log").Open());
                    log.Write(r.Log);
                }
            }
            _status.Text = "Relatório salvo em " + zip;
            if (announce) MessageBox.Show(this, "Relatório salvo:\n" + zip + "\n\nMande este arquivo para quem cuida do programa.", Text);
        }
        catch (Exception ex) { _status.Text = "Não consegui salvar o relatório: " + ex.Message; }
    }
}
