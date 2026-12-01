using ControleVentoinhas;
using ControleVentoinhasMobile.Services;
using ControleVentoinhasMobile.Views;

namespace ControleVentoinhasMobile.Pages;

/// <summary>
/// Silêncio: o microfone do celular mede o barulho do PC. "Medir as ventoinhas" sobe todas aos poucos
/// e ouve cada passo; com o limite ligado, o PC segura as curvas no maior % que fica abaixo dele.
/// Com "Ajustar ao vivo", o celular manda o barulho de agora e o PC corrige o teto na hora.
/// </summary>
public sealed class SilencioPage : LivePage
{
    static readonly float[] Steps = { 25, 35, 50, 65, 80, 100 };
    const string LivePref = "noiseLive";

    readonly NoiseMeter _meter = new();
    readonly Label _db = new() { FontFamily = Ui.FontMonoBold, FontSize = 64, TextColor = Ui.Text, HorizontalTextAlignment = TextAlignment.Center };
    readonly Label _dbSub = Ui.Sub("", 14);
    readonly HudBox _gauge;
    readonly SmoothValue _needle;
    float _needleDb = float.NaN;
    readonly Label _state = Ui.Sub("", 14);
    readonly HudBox _chart;
    readonly Button _sweep, _toggle, _minus, _plus;
    readonly Label _limit = new() { FontFamily = Ui.FontMonoBold, FontSize = 22, TextColor = Ui.Text, VerticalOptions = LayoutOptions.Center, HorizontalTextAlignment = TextAlignment.Center, WidthRequest = 90 };
    readonly Switch _live = NewSwitch(Preferences.Default.Get(LivePref, false), Ui.Good);
    readonly Label _offset = Ui.Sub("", 13);
    readonly Label _progress = Ui.Sub("", 14);
    CancellationTokenSource? _sweepCts;
    DateTime _lastLabel, _lastSend;
    bool _sending;

    NoiseInfo Noise => SaudePage.Last?.Noise ?? new NoiseInfo();

    public SilencioPage() : base("Silêncio", "Saúde")
    {
        Body.Add(Ui.Sub("Deixe o celular onde você fica sentado, longe da boca e do teclado.", 14));
        _gauge = new HudBox((c, r) => DrawGauge(c, r), 0, 58);
        _needle = new SmoothValue(v => { _needleDb = v; _gauge.Invalidate(); }, 0.18f, 0.01f, _gauge);
        Body.Add(Ui.Card(new VerticalStackLayout { Spacing = 4, Children = { Ui.Caption("Barulho agora"), _db, _dbSub, _gauge } }, 14, Ui.Good));

        // ----- Medição das ventoinhas -----
        Body.Add(Ui.Section("Barulho de cada %", Ui.Accent));
        _chart = new HudBox((c, r) => SaudeDraw.NoiseChart(c, r.X, r.Y, r.Width, r.Height, Noise, HudBox.Palette(), _meter.Level, 11), 0, 190);
        _sweep = Solid("Medir as ventoinhas", Ui.Accent);
        _sweep.Clicked += async (_, _) => { if (_sweepCts != null) _sweepCts.Cancel(); else await SweepAsync(); };
        Body.Add(Ui.Card(new VerticalStackLayout
        {
            Spacing = 8,
            Children =
            {
                Ui.Sub($"O PC sobe todas as ventoinhas juntas ({string.Join(", ", Steps.Select(s => s + "%"))}) e o celular ouve cada passo. Leva uns 45 segundos; fique em silêncio.", 13),
                _chart, _progress, _sweep,
            },
        }, 14, Ui.Accent));

        // ----- Limite -----
        Body.Add(Ui.Section("Limite", Ui.Good));
        _minus = Ui.Outline("−"); _plus = Ui.Outline("+");
        _minus.WidthRequest = _plus.WidthRequest = 64;
        _minus.Clicked += async (_, _) => await SetAsync(new { limitDb = Noise.LimitDb - 1 });
        _plus.Clicked += async (_, _) => await SetAsync(new { limitDb = Noise.LimitDb + 1 });
        _toggle = Solid("Ligar o limite", Ui.Good);
        _toggle.Clicked += async (_, _) => await SetAsync(new { enabled = !Noise.Enabled });
        _live.Toggled += (_, e) => Preferences.Default.Set(LivePref, e.Value);
        var lim = new HorizontalStackLayout { Spacing = 8, HorizontalOptions = LayoutOptions.Center, Children = { _minus, _limit, _plus } };
        Body.Add(Ui.Card(new VerticalStackLayout
        {
            Spacing = 8,
            Children =
            {
                lim, _state, _toggle, Line(),
                RowOf("Ajustar ao vivo", "Com esta tela aberta, o celular manda o barulho de agora e o PC corrige o teto na hora", _live),
                Ui.Sub("O limite só vale no modo Curva. Acima de 80 °C (processador ou placa de vídeo) ele é liberado até esfriar, e a segurança continua mandando em 100%.", 12),
            },
        }, 14, Ui.Good));

        // ----- Calibrar -----
        Body.Add(Ui.Section("Calibrar o microfone", Ui.Slate));
        var cm = Ui.Outline("−1 dB"); var cp = Ui.Outline("+1 dB"); var cr = Ui.Outline("Padrão");
        cm.Clicked += (_, _) => { NoiseMeter.Offset -= 1; ShowOffset(); };
        cp.Clicked += (_, _) => { NoiseMeter.Offset += 1; ShowOffset(); };
        cr.Clicked += (_, _) => { NoiseMeter.Offset = NoiseMeter.DefaultOffset; ShowOffset(); };
        var cg = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Star), new(GridLength.Star) }, ColumnSpacing = 8 };
        cg.Add(cm, 0, 0); cg.Add(cr, 1, 0); cg.Add(cp, 2, 0);
        Body.Add(Ui.Card(new VerticalStackLayout
        {
            Spacing = 8,
            Children = { Ui.Sub("O valor é aproximado (dB A). Se tiver um decibelímetro, ajuste até os dois mostrarem o mesmo. O limite usa sempre este celular, então o importante é medir sempre com ele.", 13), _offset, cg },
        }, 14, Ui.Slate));
        ShowOffset();
        ShowNoise();
        _meter.Updated += OnLevel;
    }

    void ShowOffset() => _offset.Text = $"Ajuste: {NoiseMeter.Offset - NoiseMeter.DefaultOffset:+0;−0;0} dB";

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        if (!await NoiseMeter.AskPermissionAsync())
        {
            _dbSub.Text = "Sem permissão do microfone. Libere em Configurações do Android › Apps › Central do PC › Permissões.";
            return;
        }
        if (!_meter.Start()) _dbSub.Text = _meter.Error ?? "Não consegui abrir o microfone.";
        else _dbSub.Text = "dB A · média de 1 segundo";
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        _sweepCts?.Cancel();
        _meter.Stop();
    }

    protected override int PollSeconds => 3;

    protected override async Task PollAsync()
    {
        var r = await Call(a => a.GetAsync<SaudeInfo>("/api/saude"), quiet: true);
        if (r != null) { SaudePage.Last = r; ShowNoise(); }
    }

    void OnLevel(float db)
    {
        var now = DateTime.UtcNow;
        bool label = (now - _lastLabel).TotalMilliseconds >= 250;
        if (label) _lastLabel = now;
        bool send = _live.IsToggled && _sweepCts == null && Noise.Enabled && !_sending && (now - _lastSend).TotalSeconds >= 2;
        if (send) _lastSend = now;
        MainThread.BeginInvokeOnMainThread(() =>
        {
            _needle.Set(db);
            if (label)
            {
                _db.Text = $"{db:0}";
                _db.TextColor = Noise.Points.Count >= 2 && db > Noise.LimitDb ? Ui.Danger : Ui.Text;
                _chart.Invalidate();
            }
        });
        if (send) _ = SendLiveAsync(db);
    }

    async Task SendLiveAsync(float db)
    {
        _sending = true;
        try
        {
            var n = await Call(a => a.PostAsync<NoiseInfo>("/api/saude/ruido/ao-vivo", new { db = MathF.Round(db, 1) }), quiet: true);
            if (n != null && SaudePage.Last != null) { SaudePage.Last.Noise = n; MainThread.BeginInvokeOnMainThread(ShowNoise); }
        }
        finally { _sending = false; }
    }

    async Task SetAsync(object body)
    {
        var r = await Call(a => a.PostAsync<SaudeInfo>("/api/saude/ruido", body));
        if (r != null) { SaudePage.Last = r; ShowNoise(); }
    }

    void ShowNoise()
    {
        var n = Noise;
        _limit.Text = $"{n.LimitDb:0} dB";
        _state.Text = n.Text;
        _state.TextColor = n.Enabled ? (n.Released ? Ui.Orange : Ui.Good) : Ui.SubText;
        _toggle.Text = (n.Enabled ? "Desligar o limite" : "Ligar o limite").ToUpperInvariant();
        _toggle.BackgroundColor = n.Enabled ? Ui.Slate : Ui.Good;
        _toggle.IsEnabled = n.Points.Count >= 2;
        if (_sweepCts == null) _progress.Text = n.MeasuredAt is DateTime m ? $"Medido em {m:dd/MM HH:mm}." : "Ainda não medido.";
        _chart.Invalidate();
        _gauge.Invalidate();
    }

    async Task SweepAsync()
    {
        if (_meter.Level == null) { await Ui.Toast("O microfone ainda não está medindo."); return; }
        var cts = _sweepCts = new CancellationTokenSource();
        _sweep.Text = "PARAR";
        var pts = new List<NoisePoint>();
        try
        {
            for (int i = 0; i < Steps.Length; i++)
            {
                float pct = Steps[i];
                _progress.Text = $"Passo {i + 1} de {Steps.Length}: ventoinhas em {pct:0}%, esperando girar…";
                if (await Call(a => a.PostAsync<NoiseInfo>("/api/saude/ruido/segurar", new { percent = pct, seconds = 12 })) == null) return;
                await Task.Delay(4000, cts.Token);
                _progress.Text = $"Passo {i + 1} de {Steps.Length}: ouvindo {pct:0}%…";
                var db = await _meter.AverageAsync(TimeSpan.FromSeconds(3), cts.Token);
                if (db is float d) pts.Add(new NoisePoint { Pct = pct, Db = MathF.Round(d, 1) });
            }
            // Limite fora da faixa medida: sugere 3 dB acima do mais baixo
            var n = Noise;
            float min = pts.Min(p => p.Db), max = pts.Max(p => p.Db);
            object body = n.LimitDb < min || n.LimitDb > max ? new { points = pts, limitDb = MathF.Round(min + 3) } : new { points = pts };
            var r = await Call(a => a.PostAsync<SaudeInfo>("/api/saude/ruido", body));
            if (r != null) { SaudePage.Last = r; ShowNoise(); }
            _progress.Text = $"Pronto: de {min:0} dB ({Steps[0]:0}%) a {max:0} dB (100%).";
        }
        catch (OperationCanceledException) { _progress.Text = "Medição parada."; }
        finally
        {
            _ = Call(a => a.PostAsync<NoiseInfo>("/api/saude/ruido/segurar", new { percent = (float?)null }));
            _sweepCts = null;
            _sweep.Text = "MEDIR AS VENTOINHAS";
        }
    }

    void DrawGauge(IHudCanvas c, RectF r)
    {
        var p = HudBox.Palette();
        float lo = 20, hi = 70;
        float x = r.X + 4, w = r.Width - 8, y = r.Y + 18, h = 12;
        float px(float db) => x + w * Math.Clamp((db - lo) / (hi - lo), 0, 1);
        c.FillRound(x, y, w, h, 6, p.Surface2);
        var n = Noise;
        float lim = n.Points.Count >= 2 ? n.LimitDb : 45;
        c.FillPolygonLinear(new[] { x, y, px(lim), y, px(lim), y + h, x, y + h }, x, y, p.Teal.Alpha(0.5f), px(lim), y, p.Yellow.Alpha(0.5f));
        c.FillRound(px(lim), y, x + w - px(lim), h, 6, p.Red.Alpha(0.35f));
        c.Line(px(lim), y - 6, px(lim), y + h + 6, p.Red, 2);
        foreach (int t in new[] { 20, 30, 40, 50, 60, 70 })
            c.Text(t.ToString(), Math.Clamp(px(t) - 14, x, x + w - 28), y + h + 4, 28, 14, p.SubText, 10, HudFont.Mono, t == 20 ? -1 : t == 70 ? 1 : 0);
        if (!float.IsNaN(_needleDb))
        {
            float nx = px(_needleDb);
            c.FillCircle(nx, y + h / 2, 9, (_needleDb > lim ? p.Red : p.Teal).Alpha(0.3f));
            c.FillCircle(nx, y + h / 2, 6, _needleDb > lim ? p.Red : p.Teal);
        }
    }
}
