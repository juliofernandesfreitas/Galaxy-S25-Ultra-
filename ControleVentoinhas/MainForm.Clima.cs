namespace ControleVentoinhas;

// Clima lá fora: etiqueta no cartão de Telemetria (aba Ventoinhas) e cartão em Configurações.
// A busca e o reforço das curvas ficam no ClimaService (igual no Linux).
public partial class MainForm
{
    Action? _climaReload;
    Label? _climaState;

    void BuildClimaSection(TableLayoutPanel t, Action<TableLayoutPanel, string, Control, string?> rowOf,
        Func<int, int, float, NumericUpDown> num, Func<string, bool, CheckBox> check)
    {
        var p = _cfg.Clima;
        var on = check($"Mostrar a temperatura de {p.City}", p.Enabled);
        var adjust = check("Subir as curvas das ventoinhas nos dias quentes", p.AdjustCurves);
        var threshold = num((int)ClimaService.MinThreshold, (int)ClimaService.MaxThreshold, p.Threshold);
        var boost = num(0, (int)ClimaService.MaxBoostLimit, p.MaxBoost);
        var refresh = new NiceButton("Atualizar agora", NiceButton.Kind.Secondary);
        _climaState = new Label { AutoSize = true, MaximumSize = new Size(470, 0), ForeColor = Theme.SubText, Margin = new Padding(0, 6, 0, 4) };

        rowOf(t, "Clima", on, null);
        rowOf(t, "Dias quentes", adjust, null);
        rowOf(t, "Começar a subir acima de", threshold, "°C lá fora");
        rowOf(t, "Subir no máximo", boost, $"% (chega ao máximo {ClimaService.Span:0} °C acima)");
        rowOf(t, "Agora", _climaState, null);
        var hint = new Label
        {
            AutoSize = true, MaximumSize = new Size(470, 0), ForeColor = Theme.SubText, Margin = new Padding(0, 2, 0, 6),
            Text = "Só vale para as ventoinhas no modo Curva. O máximo de cada ventoinha e a segurança continuam valendo.",
        };
        t.Controls.Add(hint); t.SetColumnSpan(hint, 2);
        t.Controls.Add(refresh); t.SetColumnSpan(refresh, 2);

        void Enable()
        {
            adjust.Enabled = _cfg.Clima.Enabled;
            threshold.Enabled = boost.Enabled = _cfg.Clima.Enabled && _cfg.Clima.AdjustCurves;
            refresh.Enabled = _cfg.Clima.Enabled;
        }
        void Changed()
        {
            if (_remoteSync) return;
            _cfg.Clima.Enabled = on.Checked;
            _cfg.Clima.AdjustCurves = adjust.Checked;
            _cfg.Clima.Threshold = (float)threshold.Value;
            _cfg.Clima.MaxBoost = (float)boost.Value;
            _clima.PrefsChanged();
            _saver.Request();
            Enable();
            ShowClima();
        }
        on.CheckedChanged += (_, _) => Changed();
        adjust.CheckedChanged += (_, _) => Changed();
        threshold.ValueChanged += (_, _) => Changed();
        boost.ValueChanged += (_, _) => Changed();
        refresh.Click += (_, _) => { _clima.RefreshNow(); _climaState.Text = "Buscando o clima…"; };

        // O celular mudou: põe os valores novos nos campos sem disparar Changed (_remoteSync ligado)
        _climaReload = () =>
        {
            var c = _cfg.Clima;
            on.Checked = c.Enabled; adjust.Checked = c.AdjustCurves;
            threshold.Value = (decimal)Math.Clamp(c.Threshold, (float)threshold.Minimum, (float)threshold.Maximum);
            boost.Value = (decimal)Math.Clamp(c.MaxBoost, (float)boost.Minimum, (float)boost.Maximum);
            Enable();
        };
        Enable();
    }

    /// <summary>Atualiza a etiqueta da Telemetria e o texto do cartão (thread da interface).</summary>
    void ShowClima()
    {
        var c = _cfg.Clima;
        var r = _clima.Last;
        float b = _clima.Boost;
        string badge; Color color;
        if (!c.Enabled || r == null) { badge = "LHM · PAWNIO"; color = Theme.Accent; }
        else
        {
            badge = $"LÁ FORA {r.Temp:0}°" + (b > 0 ? $" · CURVAS +{b:0}%" : "");
            color = b > 0 ? Theme.Orange : _clima.Hot ? Theme.Yellow : Theme.Sky;
        }
        if (_telTitle.BadgeColor != color) { _telTitle.BadgeColor = color; _telTitle.Invalidate(); }
        _telTitle.Set(_telTitle.Sub, badge);

        if (_climaState == null) return;
        string text;
        if (!c.Enabled) text = "Desligado.";
        else if (r == null) text = _clima.Error ?? "Buscando o clima…";
        else
        {
            text = $"{r.Temp:0.#} °C, {r.Description.ToLowerInvariant()}";
            if (r.Apparent is float a) text += $", sensação {a:0} °C";
            if (r.Humidity is float h) text += $", umidade {h:0}%";
            if (r.TodayMax is float mx) text += $". Máxima de hoje {mx:0} °C";
            text += ".\n" + (b > 0 ? $"Curvas {b:0}% mais altas agora." : c.AdjustCurves ? $"Curvas normais (sobem acima de {c.Threshold:0} °C)." : "Curvas normais (reforço desligado).");
            text += $" Atualizado às {r.When:HH:mm}.";
            if (_clima.Error != null) text += "\n" + _clima.Error;
        }
        _climaState.Text = text;
    }
}
