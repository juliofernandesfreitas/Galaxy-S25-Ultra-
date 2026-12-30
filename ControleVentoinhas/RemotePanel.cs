using QRCoder;

namespace ControleVentoinhas;

/// <summary>Seção "Celular" da página Configurações: liga o servidor e mostra o código de pareamento.</summary>
public class RemotePanel : FlowLayoutPanel
{
    readonly AppConfig _cfg;
    readonly RemoteServer _server;
    readonly Action _save;
    readonly CheckBox _enabled = new() { Text = "Permitir controlar pelo celular (mesma rede Wi‑Fi)", AutoSize = true };
    readonly NumericUpDown _port = new() { Minimum = 1024, Maximum = 65534, Width = 80 };
    readonly Label _status = new() { AutoSize = true, Margin = new Padding(0, 6, 0, 2) };
    readonly Label _code = new() { AutoSize = true, Font = new Font("Consolas", 22f, FontStyle.Bold), Margin = new Padding(0, 2, 12, 0) };
    readonly Label _devices = new() { AutoSize = true, Margin = new Padding(0, 9, 8, 0) };
    readonly FlowLayoutPanel _pairRow = Row(), _devRow = Row();
    /// <summary>Um aparelho por linha: nome, último acesso e "Desconectar" (3.25).</summary>
    readonly FlowLayoutPanel _devList = new() { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = new Padding(0, 0, 0, 2) };
    string _devKey = "";
    readonly PictureBox _qr = new() { Size = new Size(184, 184), SizeMode = PictureBoxSizeMode.Zoom, BackColor = Color.White, Margin = new Padding(0, 6, 16, 0) };
    readonly Label _qrHint = new()
    {
        AutoSize = true, MaximumSize = new Size(340, 0), Margin = new Padding(0, 12, 0, 0),
        Text = "Pareamento rápido: no app do celular toque em \"Ler QR code\" e aponte a câmera para este código. " +
               "Ele leva o endereço do PC e o código de pareamento, então não precisa digitar nada."
    };
    readonly FlowLayoutPanel _qrRow = Row();
    // Fora de casa (Tailscale)
    readonly CheckBox _away = new() { Text = "Também fora de casa, pelo Tailscale (dados móveis ou o Wi‑Fi de outro lugar)", AutoSize = true, Margin = new Padding(0, 12, 0, 0) };
    readonly Label _awayStatus = new() { AutoSize = true, MaximumSize = new Size(560, 0), Margin = new Padding(20, 2, 0, 2) };
    readonly Button _awayGet = Theme.FlatButton("Baixar o Tailscale");
    readonly System.Windows.Forms.Timer _awayTimer = new() { Interval = 4000 };
    string? _qrPayload;
    bool _busy, _awaySync;

    static FlowLayoutPanel Row() => new() { AutoSize = true, WrapContents = false, Margin = new Padding(0, 2, 0, 2) };

    public RemotePanel(AppConfig cfg, RemoteServer server, Action save)
    {
        _cfg = cfg; _server = server; _save = save;
        FlowDirection = FlowDirection.TopDown;
        WrapContents = false;
        AutoSize = true;
        Margin = new Padding(0, 4, 0, 4);

        _enabled.Checked = cfg.RemoteEnabled;
        _port.Value = cfg.RemotePort;

        var portRow = Row();
        portRow.Controls.Add(new Label { Text = "Porta:", AutoSize = true, Margin = new Padding(0, 7, 6, 0) });
        portRow.Controls.Add(_port);
        portRow.Controls.Add(new Label { Text = "(padrão 5577; a descoberta automática usa a seguinte)", AutoSize = true, ForeColor = Theme.SubText, Margin = new Padding(8, 7, 0, 0) });

        var newCode = Theme.FlatButton("Gerar outro código");
        _pairRow.Controls.Add(new Label { Text = "Código de pareamento:", AutoSize = true, Margin = new Padding(0, 13, 8, 0) });
        _pairRow.Controls.Add(_code);
        _pairRow.Controls.Add(newCode);
        newCode.Margin = new Padding(0, 8, 0, 0);

        _qrHint.ForeColor = Theme.SubText;
        _qrRow.Controls.Add(_qr);
        _qrRow.Controls.Add(_qrHint);
        _qr.Disposed += (_, _) => _qr.Image?.Dispose();

        var forget = Theme.FlatButton("Desconectar todos os celulares");
        _devRow.Controls.Add(_devices);
        _devRow.Controls.Add(forget);

        var hint = new Label
        {
            AutoSize = true, ForeColor = Theme.SubText, MaximumSize = new Size(440, 0), Margin = new Padding(0, 6, 0, 0),
            Text = "No app do celular, leia o QR code ou escolha este PC (ou digite o endereço acima) e digite o código. " +
                   "Cada código vale para um celular. O pareamento fica guardado: não precisa parear de novo ao religar o PC. " +
                   "Usa Windows e Linux no mesmo PC? Pareie uma vez em cada um e o app troca sozinho. " +
                   "Se não conectar, confira se a rede do Windows está marcada como Privada."
        };

        _away.Checked = cfg.RemoteAway;
        _awayGet.Margin = new Padding(20, 4, 0, 4);
        _awayGet.Click += (_, _) =>
        {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Tailnet.DownloadWindows) { UseShellExecute = true }); } catch { }
        };
        _away.CheckedChanged += (_, _) =>
        {
            if (_awaySync) return;
            _server.SetAway(_away.Checked);
            RefreshAway();
        };
        // O Tailscale liga e desliga por fora do programa: confere de tempos em tempos com a tela aberta
        _awayTimer.Tick += (_, _) => { if (Visible) { RefreshAway(); RefreshDevices(); } };
        _awayTimer.Start();
        Disposed += (_, _) => _awayTimer.Dispose();

        Controls.AddRange(new Control[] { _enabled, portRow, _status, _qrRow, _pairRow, _devRow, _devList, _away, _awayStatus, _awayGet, hint });

        _enabled.CheckedChanged += async (_, _) =>
        {
            _cfg.RemoteEnabled = _enabled.Checked; _save();
            bool local = _server.LocalClientOpen?.Invoke() == true;
            await Run(async () =>
            {
                if (_enabled.Checked) { _server.LoopbackOnly = false; if (_server.IsRunning) await _server.RestartAsync(); else await _server.StartAsync(); }
                else if (local) { _server.LoopbackOnly = true; await _server.RestartAsync(); }   // a janela nova segue ligada, só o celular sai
                else await _server.StopAsync();
            });
        };
        _port.ValueChanged += async (_, _) =>
        {
            _cfg.RemotePort = (int)_port.Value; _save();
            if (_server.IsRunning) await Run(_server.RestartAsync);
        };
        newCode.Click += (_, _) => _server.NewPairingCode();
        forget.Click += (_, _) =>
        {
            if (!_cfg.PairedDevices.Any()) return;
            if (MessageBox.Show(FindForm(), "Desconectar todos os celulares? Eles vão precisar do código de novo.",
                    "Central do PC", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                _server.ForgetAllDevices();
        };

        _server.StateChanged += RefreshState;
        Disposed += (_, _) => _server.StateChanged -= RefreshState;
        RefreshState();
    }

    async Task Run(Func<Task> action)
    {
        if (_busy) return;
        _busy = true;
        _enabled.Enabled = _port.Enabled = false;
        try { await action(); }
        finally { _busy = false; _enabled.Enabled = _port.Enabled = true; RefreshState(); }
    }

    void RefreshState()
    {
        if (IsDisposed) return;
        bool on = _server.IsRunning;
        if (on)
        {
            var ips = RemoteServer.LocalAddresses();
            string where = ips.Count == 0 ? $"porta {_server.Port}" : string.Join("  ·  ", ips.Select(ip => $"{ip}:{_server.Port}"));
            _status.Text = $"● Ligado em {where}" + (_server.ClientCount > 0 ? $"  ·  {_server.ClientCount} conectado(s) agora" : "");
            _status.ForeColor = Theme.Good;
        }
        else if (_server.LastError != null)
        {
            _status.Text = "● Não consegui ligar: " + _server.LastError;
            _status.ForeColor = Theme.Danger;
        }
        else
        {
            _status.Text = "● Desligado";
            _status.ForeColor = Theme.SubText;
        }
        _code.Text = _server.PairingCode;
        _pairRow.Visible = on;
        _qrRow.Visible = on;
        if (on) UpdateQr();
        RefreshAway();
        var paired = _cfg.PairedDevices.ToList();
        int n = paired.Count;
        _devices.Text = n switch
        {
            0 => "Nenhum celular pareado.",
            1 => $"1 celular pareado ({paired[0].Name}).",
            _ => $"{n} celulares pareados."
        };
        RefreshDevices();
    }

    /// <summary>Lista dos aparelhos (refeita só quando algo que aparece mudou, para não piscar).</summary>
    void RefreshDevices()
    {
        var devs = _cfg.PairedDevices.OrderByDescending(d => d.LastSeen ?? d.PairedAt).ToList();
        string key = string.Join("|", devs.Select(d => $"{d.Id}:{d.Name}:{RemoteServer.SeenText(d.LastSeen)}:{d.LastAway}:{_server.DeviceOnline(d.Id)}"));
        if (key == _devKey) return;
        _devKey = key;
        _devList.SuspendLayout();
        foreach (Control c in _devList.Controls.Cast<Control>().ToList()) c.Dispose();
        _devList.Controls.Clear();
        foreach (var d in devs)
        {
            var row = Row();
            row.Margin = new Padding(12, 0, 0, 0);
            bool online = _server.DeviceOnline(d.Id);
            row.Controls.Add(new Label
            {
                AutoSize = true, Margin = new Padding(0, 9, 8, 0), Font = new Font(Font, FontStyle.Bold),
                Text = (online ? "● " : "○ ") + d.Name,
                ForeColor = online ? Theme.Good : Theme.Text,
            });
            string seen = online ? "conectado agora" : "último acesso: " + RemoteServer.SeenText(d.LastSeen);
            if (d.LastAway) seen += " (fora de casa)";
            row.Controls.Add(new Label
            {
                AutoSize = true, Margin = new Padding(0, 9, 8, 0), ForeColor = Theme.SubText,
                Text = $"pareado em {d.PairedAt:dd/MM/yyyy}  ·  {seen}",
            });
            var off = Theme.FlatButton("Desconectar");
            off.Margin = new Padding(0, 4, 0, 0);
            string id = d.Id, name = d.Name;
            off.Click += (_, _) =>
            {
                if (MessageBox.Show(FindForm(), $"Desconectar \"{name}\"? Ele vai precisar do código de novo. Os outros continuam pareados.",
                        "Central do PC", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                    _server.ForgetDevice(id);
            };
            row.Controls.Add(off);
            _devList.Controls.Add(row);
        }
        _devList.ResumeLayout();
    }

    /// <summary>Linha "fora de casa": o que falta para o celular conectar pelos dados móveis.</summary>
    void RefreshAway()
    {
        if (IsDisposed) return;
        _awaySync = true;
        _away.Checked = _cfg.RemoteAway;
        _awaySync = false;
        var ts = Tailnet.State();
        var (text, level) = Tailnet.Describe(_cfg.RemoteAway, _server.IsRunning, ts);
        _awayStatus.Text = (level > 0 ? "● " : "") + text;
        _awayStatus.ForeColor = level switch { 1 => Theme.Good, 2 => Theme.Warn, _ => Theme.SubText };
        _awayGet.Visible = _cfg.RemoteAway && !ts.Installed;
    }

    /// <summary>
    /// QR code com tudo que o celular precisa para parear:
    /// cventoinhas://pair?hosts=192.168.0.15,10.0.0.5&port=5577&code=123456&name=MEU-PC&id=...&os=Windows
    /// (id: identidade deste sistema; com ela o celular reconhece o PC mesmo se o IP mudar)
    /// </summary>
    void UpdateQr()
    {
        var ips = RemoteServer.LocalAddresses();
        string payload = "cventoinhas://pair?hosts=" + Uri.EscapeDataString(string.Join(",", ips)) +
                         "&port=" + _server.Port +
                         "&code=" + Uri.EscapeDataString(_server.PairingCode) +
                         "&name=" + Uri.EscapeDataString(RemoteServer.PcName) +
                         "&id=" + Uri.EscapeDataString(_server.ServerId) +
                         "&os=" + RemoteServer.OsFamily;
        if (payload == _qrPayload) return;
        _qrPayload = payload;
        try
        {
            using var gen = new QRCodeGenerator();
            using var data = gen.CreateQrCode(payload, QRCodeGenerator.ECCLevel.M);
            byte[] png = new PngByteQRCode(data).GetGraphic(8);
            var old = _qr.Image;
            _qr.Image = Image.FromStream(new MemoryStream(png));
            old?.Dispose();
        }
        catch
        {
            _qr.Image = null;
        }
    }
}
