using ControleVentoinhasMobile.Services;
using ControleVentoinhasMobile.Views;

namespace ControleVentoinhasMobile.Pages;

/// <summary>
/// Ventoinhas: modo de cada uma (Auto/Manual/Curva), velocidade manual e, no modo Curva,
/// o editor completo (fonte de temperatura, predefinições, limites, rampas, copiar para outras).
/// </summary>
public sealed class FansPage : LivePage
{
    readonly VerticalStackLayout _fans = new();
    readonly Dictionary<string, FanCard> _cards = new();
    readonly Dictionary<string, CurvePanel> _panels = new();
    readonly Label _profile = new() { FontFamily = Ui.FontBody, FontSize = 14, TextColor = Ui.SubText, Margin = new Thickness(0, 0, 0, 8) };

    public FansPage() : base("Ventoinhas")
    {
        Body.Add(_profile);
        Body.Add(_fans);
        Body.Add(Ui.Sub("Auto: a BIOS decide. Manual: velocidade fixa. Curva: segue a temperatura escolhida. Ventoinhas escondidas no PC não aparecem aqui.", 12));
    }

    protected override int PollSeconds => 4;

    /// <summary>Histórico dos últimos 10 min: cada ventoinha mostra a própria rotação e a temperatura que ela segue.</summary>
    protected override async Task PollAsync()
    {
        var h = await Call(a => a.GetAsync<HistoryDto>("/api/history?minutes=10&points=120"), quiet: true);
        if (h == null) return;
        foreach (var p in _panels.Values) p.ShowHistory(h);
    }

    string? _profileKey;

    protected override void Render(StatusDto s)
    {
        // Texto novo só quando o perfil (ou a pausa) muda: trocar a cada segundo refazia o layout da tela
        string key = s.ActiveProfile + (s.Paused ? "|p" : "|");
        if (key != _profileKey)
        {
            _profileKey = key;
            _profile.FormattedText = new FormattedString
            {
                Spans =
                {
                    new Span { Text = "Perfil ativo: " },
                    new Span { Text = s.ActiveProfile, TextColor = Ui.Text, FontFamily = Ui.FontHudBold },
                    new Span { Text = s.Paused ? " · controle pausado no PC" : " · as mudanças valem para ele" },
                }
            };
        }
        var old = _cards.Values.ToHashSet();
        SyncFans(_fans, _cards, s.Fans, withControls: true);
        foreach (var (id, card) in _cards)
        {
            if (old.Contains(card)) { if (_panels.TryGetValue(id, out var p)) p.Live(s); continue; }
            var panel = new CurvePanel(this, card);
            _panels[id] = panel;
            card.Extra.Content = panel.View;
            card.ModeShown += mode => panel.SetVisible(mode == FanModes.Curva);
            panel.SetVisible(card.Fan?.Mode == FanModes.Curva);
            panel.Live(s);
            _ = PollOnceAsync();
        }
        foreach (var id in _panels.Keys.Where(k => !_cards.ContainsKey(k)).ToList()) _panels.Remove(id);
    }

    // ---------------- Editor de curva ----------------

    sealed class CurvePanel
    {
        readonly FansPage _page;
        readonly FanCard _card;
        string Id => _card.FanId;
        /// <summary>Sempre visível: histórico da ventoinha. A parte da curva (_curve) entra só no modo Curva.</summary>
        public readonly VerticalStackLayout View = new() { Spacing = 8, Margin = new Thickness(0, 12, 0, 0) };
        readonly VerticalStackLayout _curve = new() { Spacing = 8 };
        readonly LineChart _rpmChart = new() { HeightRequest = 150, FixedMin = 0, Fill = true, LeftLabel = "-10 min" };
        readonly LineChart _tempChart = new() { HeightRequest = 130, AxisSuffix = "°", LeftLabel = "-10 min" };
        readonly Label _rpmTitle = Ui.Caption("Rotação · 10 min", Ui.Teal), _tempTitle = Ui.Caption("Temperatura · 10 min", Ui.Orange);
        readonly Label _histEmpty = Ui.Sub("O histórico aparece em alguns segundos…", 12);
        readonly VerticalStackLayout _history = new() { Spacing = 4 };
        readonly CurveEditor _editor = new();
        readonly Button _source, _preset, _copy, _more;
        readonly FlexLayout _chips = new() { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap };
        readonly Label _hint = Ui.Sub("Arraste os pontos · toque duplo adiciona · segure para apagar", 12);
        FanDetailDto? _detail;
        bool _loading, _saving, _dirty;
        DateTime _loadedAt;

        public CurvePanel(FansPage page, FanCard card)
        {
            _page = page;
            _card = card;
            _source = SmallButton("Processador (CPU) ▾");
            _source.HorizontalOptions = LayoutOptions.Fill;
            _preset = SmallButton("PREDEF. ▾");
            var top = new Grid { ColumnDefinitions = { new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto) }, ColumnSpacing = 8 };
            top.Add(new Label { Text = "Seguir", FontFamily = Ui.FontBody, FontSize = 16, TextColor = Ui.SubText, VerticalOptions = LayoutOptions.Center }, 0, 0);
            top.Add(_source, 1, 0);
            top.Add(_preset, 2, 0);

            _copy = Ui.Outline("Copiar para ▾");
            _more = Ui.Outline("⚙  Ajustes");
            var bottom = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Star) }, ColumnSpacing = 10 };
            bottom.Add(_more, 0, 0);
            bottom.Add(_copy, 1, 0);

            _curve.Add(top);
            _curve.Add(_editor);
            _curve.Add(_hint);
            _curve.Add(_chips);
            _curve.Add(bottom);
            _history.Add(_rpmTitle);
            _history.Add(_rpmChart);
            _history.Add(_tempTitle);
            _history.Add(_tempChart);
            _history.Add(_histEmpty);
            _rpmTitle.IsVisible = _rpmChart.IsVisible = _tempTitle.IsVisible = _tempChart.IsVisible = false;
            View.Add(_history);

            _editor.Edited += async () => { _dirty = true; await SaveAsync(); };
            _source.Clicked += async (_, _) => await PickSourceAsync();
            _preset.Clicked += async (_, _) => await PickPresetAsync();
            _copy.Clicked += async (_, _) => await CopyToAsync();
            _more.Clicked += async (_, _) => await MoreAsync();
        }

        static Button SmallButton(string text) => new()
        {
            Text = text, FontFamily = Ui.FontHud, FontSize = 15, BackgroundColor = Ui.Surface2, TextColor = Ui.Text,
            BorderColor = Ui.HudBorder, BorderWidth = 1, CornerRadius = 4, Padding = new Thickness(12, 4), HeightRequest = 44,
        };

        /// <summary>Curva só no modo Curva: fora dele o editor sai da tela (não deixa área vazia no cartão).</summary>
        public void SetVisible(bool on)
        {
            if (on && !View.Contains(_curve)) View.Insert(0, _curve);
            else if (!on && View.Contains(_curve)) View.Remove(_curve);
            if (on && (_detail == null || (DateTime.UtcNow - _loadedAt).TotalSeconds > 20)) _ = LoadAsync();
        }

        public void ShowHistory(HistoryDto h)
        {
            var rpm = h.Series.FirstOrDefault(s => s.Key == "rpm:" + Id)
                      ?? h.Series.FirstOrDefault(s => s.Group == "rpm" && s.Label.Contains(_card.Fan?.Name ?? "\0", StringComparison.OrdinalIgnoreCase));
            var color = _card.Fan != null ? FanRoles.ColorOf(_card.Fan) : Ui.Teal;
            if (color == Ui.Good) color = Ui.Teal;
            _rpmChart.SetData(rpm == null ? new() : new() { new ChartSeries { Key = rpm.Key, Label = rpm.Label, Unit = "RPM", Color = color, Values = rpm.Values } });

            // Temperatura que a curva segue (fonte escolhida) ou, sem curva, a da CPU e da GPU
            var temps = new List<ChartSeries>();
            string? src = _detail?.Settings.TempSource;
            foreach (var key in src != null ? new[] { src } : new[] { "t:virtual:cpu", "t:virtual:gpu" })
            {
                var t = h.Series.FirstOrDefault(s => s.Key == key || s.Key == "t:" + key);
                if (t != null) temps.Add(new ChartSeries { Key = t.Key, Label = t.Label, Unit = "°C", Color = temps.Count == 0 ? Ui.Orange : Ui.Accent, Values = t.Values });
            }
            if (temps.Count == 0)
                foreach (var t in h.Series.Where(s => s.Group == "temp").Take(2))
                    temps.Add(new ChartSeries { Key = t.Key, Label = t.Label, Unit = "°C", Color = temps.Count == 0 ? Ui.Orange : Ui.Accent, Values = t.Values });
            _tempChart.SetData(temps);

            _rpmTitle.IsVisible = _rpmChart.IsVisible = rpm != null;
            _tempTitle.IsVisible = _tempChart.IsVisible = temps.Count > 0;
            _histEmpty.IsVisible = rpm == null && temps.Count == 0;
            _histEmpty.Text = "Sem histórico desta ventoinha no PC ainda.";
        }

        /// <summary>A cada status: temperatura atual na curva.</summary>
        public void Live(StatusDto s)
        {
            var fan = s.Fans.FirstOrDefault(f => f.Id == Id);
            if (_detail != null)
            {
                float? temp = s.Temp(_detail.Settings.TempSource)?.Value, pct = fan?.Applied;
                var color = fan == null ? _editor.LineColor : FanRoles.ColorOf(fan) == Ui.Good ? Ui.Teal : FanRoles.ColorOf(fan);
                // Só redesenha a curva se a linha da temperatura (ou a cor) mudou
                if (temp == _editor.CurrentTemp && pct == _editor.CurrentPercent && color == _editor.LineColor) return;
                _editor.CurrentTemp = temp;
                _editor.CurrentPercent = pct;
                _editor.LineColor = color;
                _editor.Invalidate();
            }
        }

        async Task LoadAsync()
        {
            if (_loading) return;
            _loading = true;
            try
            {
                var d = await _page.Call(a => a.GetAsync<FanDetailDto>("/api/fans/" + ApiClient.Id(Id)));
                if (d != null) Show(d);
            }
            finally { _loading = false; }
        }

        void Show(FanDetailDto d)
        {
            _detail = d;
            _loadedAt = DateTime.UtcNow;
            if (!_dirty) _editor.SetPoints(d.Settings.Curve);
            var src = d.Sources.FirstOrDefault(x => x.Id == d.Settings.TempSource);
            _source.Text = (src?.Label ?? d.Settings.TempSource) + " ▾";
            BuildChips();
            if (LiveService.Instance.Status is { } s) Live(s);
        }

        void BuildChips()
        {
            if (_detail == null) return;
            var st = _detail.Settings;
            _chips.Clear();
            AddChip("Mín", $"{st.MinPercent:0}%", "Velocidade mínima (%)", st.MinPercent, 0, 100, v => st.MinPercent = v);
            AddChip("Máx", $"{st.MaxPercent:0}%", "Velocidade máxima (%)", st.MaxPercent, 0, 100, v => st.MaxPercent = v);
            AddChip("Subida", $"{st.RampUp:0.#}%/s", "Quanto acelera por segundo (%/s)", st.RampUp, 0.5f, 100, v => st.RampUp = v);
            AddChip("Descida", $"{st.RampDown:0.#}%/s", "Quanto desacelera por segundo (%/s)", st.RampDown, 0.5f, 100, v => st.RampDown = v);
            AddChip("Histerese", $"{st.Hysteresis:0}°", "Histerese (°C): só desacelera quando a temperatura cair isso", st.Hysteresis, 0, 15, v => st.Hysteresis = v);
            if (st.SmoothingSec > 0) AddChip("Suavizar", $"{st.SmoothingSec:0}s", "Suavização (segundos de média)", st.SmoothingSec, 0, 30, v => st.SmoothingSec = v);
            if (st.ZeroRpmBelow is { } z) AddChip("0 RPM", $"<{z:0}°", "Parar abaixo de (°C)", z, 25, 70, v => st.ZeroRpmBelow = v);
            if (st.ExtraCurves.Count > 0)
                _chips.Add(new Label { Text = $"+{st.ExtraCurves.Count} curva(s) extra (o PC usa a maior)", FontFamily = Ui.FontBody, FontSize = 12, TextColor = Ui.SubText, Margin = new Thickness(0, 4, 0, 0) });
        }

        void AddChip(string name, string value, string prompt, float current, float min, float max, Action<float> set)
        {
            var b = new Button
            {
                FontFamily = Ui.FontBody, FontSize = 15, BackgroundColor = Ui.Surface2, TextColor = Ui.Text, BorderColor = Ui.HudBorder,
                BorderWidth = 1, CornerRadius = 4, Padding = new Thickness(12, 4), HeightRequest = 42, Margin = new Thickness(0, 0, 8, 8),
                Text = $"{name} {value}",
            };
            b.Clicked += async (_, _) =>
            {
                var txt = await _page.DisplayPromptAsync(name, $"{prompt}\nDe {min:0.#} a {max:0.#}.", "OK", "Cancelar",
                    initialValue: current.ToString("0.#"), keyboard: Keyboard.Numeric);
                if (txt == null) return;
                if (!float.TryParse(txt.Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v)) return;
                set(Math.Clamp(v, min, max));
                _dirty = true;
                await SaveAsync();
            };
            _chips.Add(b);
        }

        async Task SaveAsync()
        {
            if (_detail == null || _saving) return;
            _saving = true;
            try
            {
                _detail.Settings.Curve = _editor.Points.Select(p => new CurvePointDto { Temp = p.Temp, Percent = p.Percent }).ToList();
                var st = _detail.Settings;
                if (st.MinPercent > st.MaxPercent) st.MinPercent = st.MaxPercent;
                var d = await _page.Call(a => a.PutAsync<FanDetailDto>($"/api/fans/{ApiClient.Id(Id)}/settings", st));
                _dirty = false;
                if (d != null) Show(d);
                else await LoadAsync(); // recusado: volta ao que está no PC
            }
            finally { _saving = false; }
        }

        async Task PickSourceAsync()
        {
            if (_detail == null) { await LoadAsync(); return; }
            var labels = _detail.Sources.Select(x => x.Label).ToArray();
            var pick = await _page.DisplayActionSheetAsync("A curva segue qual temperatura?", "Cancelar", null, labels);
            var src = _detail.Sources.FirstOrDefault(x => x.Label == pick);
            if (src == null) return;
            _detail.Settings.TempSource = src.Id;
            _dirty = true;
            await SaveAsync();
        }

        async Task PickPresetAsync()
        {
            if (_detail == null) return;
            var r = await _page.Call(a => a.GetAsync<PresetsDto>("/api/presets"));
            if (r == null || r.Presets.Count == 0) return;
            var pick = await _page.DisplayActionSheetAsync("Curva pronta", "Cancelar", null, r.Presets.Select(p => p.Name).ToArray());
            var preset = r.Presets.FirstOrDefault(p => p.Name == pick);
            if (preset == null) return;
            _editor.SetPoints(preset.Curve);
            _dirty = true;
            await SaveAsync();
        }

        async Task CopyToAsync()
        {
            if (_detail == null) return;
            var others = LiveService.Instance.Status?.Fans.Where(f => f.Id != Id).ToList() ?? new();
            if (others.Count == 0) { await Ui.Toast("Não há outra ventoinha para copiar."); return; }
            var options = others.Select(f => f.Name).Prepend("Todas as outras").ToArray();
            var pick = await _page.DisplayActionSheetAsync("Copiar esta curva para", "Cancelar", null, options);
            if (pick == null || pick == "Cancelar") return;
            var targets = pick == "Todas as outras" ? others : others.Where(f => f.Name == pick).ToList();
            int ok = 0;
            foreach (var f in targets)
            {
                var d = await _page.Call(a => a.GetAsync<FanDetailDto>("/api/fans/" + ApiClient.Id(f.Id)));
                if (d == null) continue;
                d.Settings.Curve = _editor.Points.Select(p => new CurvePointDto { Temp = p.Temp, Percent = p.Percent }).ToList();
                d.Settings.TempSource = _detail.Settings.TempSource;
                d.Settings.Mode = FanModes.Curva;
                if (await _page.Call(a => a.PutAsync<FanDetailDto>($"/api/fans/{ApiClient.Id(f.Id)}/settings", d.Settings)) != null) ok++;
            }
            if (ok > 0) await Ui.Toast(ok == 1 ? "Curva copiada." : $"Curva copiada para {ok} ventoinhas.");
            foreach (var p in _page._panels.Values) if (p != this) p._detail = null;
        }

        async Task MoreAsync()
        {
            if (_detail == null) return;
            var st = _detail.Settings;
            string zero = st.ZeroRpmBelow is { } z ? $"Parar abaixo de {z:0} °C (desligar)" : "Parar a ventoinha no frio (0 RPM)";
            var pick = await _page.DisplayActionSheetAsync(_detail.Name, "Cancelar", null,
                "Renomear", _detail.Visible ? "Esconder no PC e no celular" : "Mostrar de novo",
                $"Suavização ({st.SmoothingSec:0} s)", zero);
            switch (pick)
            {
                case "Renomear":
                    var name = await _page.DisplayPromptAsync("Nome da ventoinha", "Vazio volta ao nome automático.", "Salvar", "Cancelar", initialValue: _detail.Name);
                    if (name == null) return;
                    var d1 = await _page.Call(a => a.PostAsync<FanDetailDto>($"/api/fans/{ApiClient.Id(Id)}/info", new { name = name.Trim() }));
                    if (d1 != null) { Show(d1); await LiveService.Instance.RefreshAsync(); }
                    break;
                case { } s when s.StartsWith("Esconder") || s.StartsWith("Mostrar"):
                    var d2 = await _page.Call(a => a.PostAsync<FanDetailDto>($"/api/fans/{ApiClient.Id(Id)}/info", new { visible = !_detail.Visible }));
                    if (d2 != null) { Show(d2); await LiveService.Instance.RefreshAsync(); }
                    break;
                case { } s when s.StartsWith("Suaviza"):
                    var txt = await _page.DisplayPromptAsync("Suavização", "Média da temperatura em segundos (0 a 30). Evita sobe-e-desce.", "OK", "Cancelar", initialValue: st.SmoothingSec.ToString("0"), keyboard: Keyboard.Numeric);
                    if (txt != null && float.TryParse(txt, out var sm)) { st.SmoothingSec = Math.Clamp(sm, 0, 30); _dirty = true; await SaveAsync(); }
                    break;
                case { } s when s.StartsWith("Parar abaixo"):
                    st.ZeroRpmBelow = null; _dirty = true; await SaveAsync();
                    break;
                case { } s when s.StartsWith("Parar a ventoinha"):
                    var t = await _page.DisplayPromptAsync("0 RPM", "Parar a ventoinha abaixo de quantos °C? (25 a 70)", "OK", "Cancelar", initialValue: "40", keyboard: Keyboard.Numeric);
                    if (t != null && float.TryParse(t, out var zt)) { st.ZeroRpmBelow = Math.Clamp(zt, 25, 70); _dirty = true; await SaveAsync(); }
                    break;
            }
        }
    }
}
