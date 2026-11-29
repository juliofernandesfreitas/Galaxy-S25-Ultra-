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
    bool _busy;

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

        var forget = Theme.FlatButton("Desconectar todos os celulares");
        _devRow.Controls.Add(_devices);
        _devRow.Controls.Add(forget);

        var hint = new Label
        {
            AutoSize = true, ForeColor = Theme.SubText, MaximumSize = new Size(560, 0), Margin = new Padding(0, 6, 0, 0),
            Text = "No app do celular, escolha este PC (ou digite o endereço acima) e digite o código. " +
                   "Cada código vale para um celular. Se não conectar, confira se a rede do Windows está marcada como Privada."
        };

        Controls.AddRange(new Control[] { _enabled, portRow, _status, _pairRow, _devRow, hint });

        _enabled.CheckedChanged += async (_, _) =>
        {
            _cfg.RemoteEnabled = _enabled.Checked; _save();
            await Run(() => _enabled.Checked ? _server.StartAsync() : _server.StopAsync());
        };
        _port.ValueChanged += async (_, _) =>
        {
            _cfg.RemotePort = (int)_port.Value; _save();
            if (_server.IsRunning) await Run(_server.RestartAsync);
        };
        newCode.Click += (_, _) => _server.NewPairingCode();
        forget.Click += (_, _) =>
        {
            if (_cfg.RemoteDevices.Count == 0) return;
            if (MessageBox.Show(FindForm(), "Desconectar todos os celulares? Eles vão precisar do código de novo.",
                    "Controle de Ventoinhas", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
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
        int n = _cfg.RemoteDevices.Count;
        _devices.Text = n switch
        {
            0 => "Nenhum celular pareado.",
            1 => $"1 celular pareado ({_cfg.RemoteDevices[0].Name}).",
            _ => $"{n} celulares pareados."
        };
    }
}
