using Android.App;
using Android.Content;
using Android.Graphics;
using Android.OS;
using Android.Text;
using Android.Views;
using Android.Widget;
using ControleVentoinhasMobile.Services;
using AColor = Android.Graphics.Color;
using AView = Android.Views.View;

namespace CentralRelogio;

/// <summary>
/// Central do PC no relógio (Galaxy Watch, Wear OS): temperaturas, perfis de ventoinha, ligar pela rede,
/// suspender e desligar o PC. Fala direto com o PC pelo Wi‑Fi (mesmo servidor e mesmo pareamento por código
/// do app do celular).
/// </summary>
[Activity(Label = "Central do PC", MainLauncher = true, Exported = true, LaunchMode = Android.Content.PM.LaunchMode.SingleTask)]
public class MainActivity : Activity
{
    static readonly AColor Back = Pal.Black, Text = Pal.Text, Sub = Pal.Sub, Accent = Pal.Cyan, Orange = Pal.Orange,
        Good = Pal.Green, Warn = Pal.Amber, Danger = Pal.Red, Card = Pal.Card;

    int _padX, _padY;
    ISharedPreferences _prefs = null!;
    LinearLayout _root = null!;
    ScrollView _scroll = null!;
    readonly Handler _ui = new(Looper.MainLooper!);
    bool _resumed, _busy;
    int _gen;
    long _confirmUntil;
    string? _confirmAction;

    // Tela principal
    DialView? _dial;
    CountdownView? _count;
    LinearLayout? _sdBox, _chipsBox;
    Button? _cancel, _plus, _monitor;
    bool _mainMode;
    List<string> _names = new();
    int _pi, _applyGen, _sdTotal;
    long _previewUntil;
    float _crown;
    string? _sdKey;
    bool Clean => _prefs.GetBoolean("clean", false);
    int ScreenW => Resources!.DisplayMetrics!.WidthPixels;

    string? Host => _prefs.GetString("host", null);
    int Port => _prefs.GetInt("port", Discovery.DefaultPort);
    string? Token => _prefs.GetString("token", null);

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        _prefs = PcStore.P(this);
        Window?.AddFlags(WindowManagerFlags.KeepScreenOn);
        _scroll = new ScrollView(this) { FillViewport = true, VerticalScrollBarEnabled = false, OverScrollMode = OverScrollMode.Never };
        _scroll.SetBackgroundColor(Back);
        _root = new LinearLayout(this) { Orientation = Orientation.Vertical };
        _root.SetGravity(GravityFlags.CenterHorizontal);
        // Tela redonda: margem maior nas laterais e em cima/embaixo
        int padX = (int)(Resources!.DisplayMetrics!.WidthPixels * 0.12), padY = (int)(Resources.DisplayMetrics.HeightPixels * 0.14);
        _root.SetPadding(padX, padY, padX, padY);
        _padX = padX; _padY = padY;
        _scroll.AddView(_root);
        SetContentView(_scroll);
        // O Wi‑Fi fica preso enquanto o app está aberto só no modo Wi‑Fi; nos outros, cada pedido direto pega e solta.
        if (PcStore.Mode(this) == "wifi") { _heldWifi = true; PcStore.UseWifi(this, _onWifi = () => _ui.Post(() => { if (_resumed && Ready) Poll(++_gen); })); }
        MonitorService.Channels(this);
        AskNotifications();
        if (!Ready) ShowPair(); else ShowMain();
    }

    protected override void OnResume()
    {
        base.OnResume();
        _resumed = true;
        if (Ready) { Poll(++_gen); Tick(++_tick); MonitorService.Sync(this); }
    }

    protected override void OnPause()
    {
        _resumed = false;
        _gen++;
        _tick++;
        base.OnPause();
    }

    Action? _onWifi;
    bool _heldWifi;
    bool Ready => PcStore.Paired(this);

    protected override void OnDestroy()
    {
        if (_heldWifi) PcStore.ReleaseWifi(_onWifi);
        base.OnDestroy();
    }

    /// <summary>Wear OS 4+ pede licença para mostrar notificações (os avisos do PC no pulso).</summary>
    void AskNotifications()
    {
        if (Build.VERSION.SdkInt >= BuildVersionCodes.Tiramisu &&
            CheckSelfPermission(Android.Manifest.Permission.PostNotifications) != Android.Content.PM.Permission.Granted)
            RequestPermissions(new[] { Android.Manifest.Permission.PostNotifications }, 7);
    }

    // ---------- Peças da tela ----------

    TextView Label(string text, float sp, AColor color, bool bold = false, GravityFlags g = GravityFlags.CenterHorizontal)
    {
        var t = new TextView(this) { Text = text, TextSize = sp, Gravity = g };
        t.SetTextColor(color);
        if (bold) t.SetTypeface(Typeface.DefaultBold, TypefaceStyle.Bold);
        var lp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent);
        if (_mainMode) { lp.LeftMargin = lp.RightMargin = (int)(ScreenW * 0.14f); lp.TopMargin = (int)(ScreenW * 0.015f); }
        _root.AddView(t, lp);
        return t;
    }

    Button MakeButton(string text, AColor color, Action onClick, bool filled = false)
    {
        var b = new Button(this) { Text = text, TextSize = 14 };
        b.SetAllCaps(false);
        b.SetTypeface(Pal.Body, TypefaceStyle.Normal);
        b.SetPadding(0, 0, 0, 0);
        b.SetTextColor(filled ? AColor.Black : color);
        var bg = new Android.Graphics.Drawables.GradientDrawable();
        bg.SetCornerRadius(40 * Resources!.DisplayMetrics!.Density);
        bg.SetColor(filled ? color : Card);
        bg.SetStroke((int)(1.5f * Resources.DisplayMetrics.Density), color);
        b.Background = bg;
        b.Click += (_, _) => { try { b.PerformHapticFeedback(FeedbackConstants.VirtualKey); } catch { } onClick(); };
        return b;
    }

    Button AddButton(string text, AColor color, Action onClick, bool filled = false, ViewGroup? parent = null)
    {
        var b = MakeButton(text, color, onClick, filled);
        // Largura fixa e centralizada: nos cantos do círculo uma faixa cheia seria cortada.
        int w = _mainMode ? (int)(ScreenW * 0.72f) : ViewGroup.LayoutParams.MatchParent;
        var lp = new LinearLayout.LayoutParams(w, (int)(44 * Resources!.DisplayMetrics!.Density)) { TopMargin = (int)(6 * Resources.DisplayMetrics.Density) };
        if (_mainMode) lp.Gravity = GravityFlags.CenterHorizontal;
        (parent ?? _root).AddView(b, lp);
        return b;
    }

    void Space(int dp) => _root.AddView(new AView(this), new LinearLayout.LayoutParams(1, (int)(dp * Resources!.DisplayMetrics!.Density)));

    void Clear()
    {
        _root.RemoveAllViews();
        _dial = null; _count = null; _sdBox = _chipsBox = null;
        _cancel = _plus = _monitor = null;
        _mainMode = false;
        _root.SetPadding(_padX, _padY, _padX, _padY);
        _scroll.ScrollTo(0, 0);
    }

    // ---------- Parear ----------

    void ShowPair()
    {
        Clear();
        Label("CENTRAL DO PC", 13, Accent, true);
        var info = Label("Procurando o PC na rede…", 13, Sub);
        Space(4);
        var list = new LinearLayout(this) { Orientation = Orientation.Vertical };
        _root.AddView(list);
        AddButton("Procurar de novo", Accent, ShowPair);
        AddButton("Usar pelo celular", Good, () => SetMode("auto"));
        int gen = ++_gen;
        Task.Run(async () =>
        {
            List<DiscoveredPc> pcs;
            try { pcs = await Discovery.FindAsync(TimeSpan.FromSeconds(4)); }
            catch { pcs = new(); }
            _ui.Post(() =>
            {
                if (gen != _gen) return;
                info.Text = pcs.Count == 0
                    ? "Nenhum PC achado. Ligue o Wi‑Fi do relógio na mesma rede do PC e abra a Central do PC no computador."
                    : "Toque no seu PC:";
                foreach (var pc in pcs)
                {
                    var p = pc;
                    AddButton(p.Name, Good, () => AskCode(p), parent: list);
                }
            });
        });
    }

    void AskCode(DiscoveredPc pc)
    {
        Clear();
        Label(pc.Name.ToUpperInvariant(), 13, Accent, true);
        Label("Digite o código de 6 números que aparece no PC (Central do PC > Configurações > Celular).", 12, Sub);
        var code = new EditText(this) { InputType = InputTypes.ClassNumber, Gravity = GravityFlags.Center, TextSize = 22, Hint = "000000" };
        code.SetTextColor(Text);
        code.SetHintTextColor(AColor.ParseColor("#334155"));
        code.SetFilters(new IInputFilter[] { new InputFilterLengthFilter(6) });
        _root.AddView(code, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent));
        var msg = Label("", 12, Danger);
        AddButton("Parear", Accent, async () =>
        {
            if (_busy) return;
            _busy = true;
            msg.SetTextColor(Sub);
            msg.Text = "Pareando…";
            try
            {
                var api = new ApiClient(pc.Host, pc.Port);
                var r = await Task.Run(() => api.PairAsync(code.Text ?? "", "Galaxy Watch"));
                _prefs.Edit()!.PutString("host", pc.Host)!.PutInt("port", pc.Port)!.PutString("token", r.Token)!
                    .PutString("name", string.IsNullOrEmpty(r.Name) ? pc.Name : r.Name)!.PutLong("notice_last", 0)!.Apply();
                ShowMain();
                Poll(++_gen);
                Tick(++_tick);
                MonitorService.Sync(this);
            }
            catch (Exception ex)
            {
                msg.SetTextColor(Danger);
                msg.Text = ex is ApiException ae && ae.Unauthorized ? "Código errado ou vencido. Veja o código novo no PC." : "Não deu: " + ex.Message;
            }
            finally { _busy = false; }
        }, filled: true);
        AddButton("Voltar", Sub, ShowPair);
    }

    // ---------- Tela principal ----------

    void ShowMain()
    {
        Clear();
        _mainMode = true;
        bool clean = Clean;
        // O mostrador ocupa a largura toda e toca nas bordas do círculo; o resto da lista tem margens.
        _root.SetPadding(0, 0, 0, (int)(ScreenW * 0.22f));
        _dial = new DialView(this) { Clean = clean };
        _dial.LongClickable = true;
        _dial.LongClick += (_, _) => { _prefs.Edit()!.PutBoolean("clean", !Clean)!.Apply(); Buzz(); ShowMain(); UpdateDial(); ShowShutdown(); };
        _root.AddView(_dial, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent));
        UpdateDial();
        if (clean) return;

        // Desligar: contagem em anel quando há desligamento marcado; senão, três atalhos de tempo.
        _sdBox = Box();
        int cw = (int)(ScreenW * 0.60f);
        _count = new CountdownView(this);
        _sdBox.AddView(_count, new LinearLayout.LayoutParams(cw, cw) { Gravity = GravityFlags.CenterHorizontal });
        _cancel = AddButton("Cancelar", Danger, () => Shutdown("cancel"), filled: true, parent: _sdBox);
        _plus = AddButton("Mais 15 min", Warn, () => Shutdown("plus15"), parent: _sdBox);
        _chipsBox = Box();
        var lab = new TextView(this) { Text = "Desligar o PC em", TextSize = 12, Gravity = GravityFlags.Center };
        lab.SetTextColor(Sub);
        lab.SetTypeface(Pal.Body, TypefaceStyle.Normal);
        _chipsBox.AddView(lab);
        var row = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        _chipsBox.AddView(row, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent) { Gravity = GravityFlags.CenterHorizontal });
        int chip = (int)(ScreenW * 0.72f / 3f);
        foreach (var (txt, what) in new[] { ("15 min", "t15"), ("30 min", "t30"), ("1 h", "t60") })
        {
            var b = MakeButton(txt, Warn, () => Shutdown(what));
            b.TextSize = 13;
            var lp = new LinearLayout.LayoutParams(chip, (int)(44 * Resources!.DisplayMetrics!.Density)) { TopMargin = (int)(6 * Resources.DisplayMetrics.Density) };
            lp.LeftMargin = lp.RightMargin = (int)(2 * Resources.DisplayMetrics.Density);
            row.AddView(b, lp);
        }
        ShowShutdown();

        Space(10);
        Label("Computador", 12, Sub);
        AddButton("Ligar o PC", Good, WakeUp);
        AddButton("Suspender", Accent, () => Confirm("sleep", "Toque de novo para suspender"));
        AddButton("Reiniciar", Warn, () => Confirm("restart", "Toque de novo para reiniciar"));
        AddButton("Desligar agora", Danger, () => Confirm("shutdown", "Toque de novo para desligar"));

        Space(12);
        Label("Tela", 12, Sub);
        AddButton("Modo clean", Accent, () => { _prefs.Edit()!.PutBoolean("clean", true)!.Apply(); Buzz(); ShowMain(); UpdateDial(); });
        Label("Só a temperatura da CPU. Toque longo no mostrador volta ao modo completo.", 11, Sub);

        Space(12);
        Label("Avisos no pulso", 12, Sub);
        _monitor = AddButton("", Accent, () =>
        {
            _prefs.Edit()!.PutBoolean(MonitorService.PrefOn, !MonitorService.Enabled(this))!.Apply();
            MonitorService.Sync(this);
            MonitorButton();
            Buzz();
        });
        MonitorButton();
        Label("Vibra com alerta e mostra os avisos do PC, mesmo com o app fechado. Gasta um pouco mais de bateria.", 11, Sub);

        Space(12);
        Label("Conexão", 12, Sub);
        string mode = PcStore.Mode(this);
        AddButton(mode switch { "phone" => "Só pelo celular", "wifi" => "Só pelo Wi‑Fi", _ => "Celular + Wi‑Fi" }, Accent, () =>
            SetMode(mode switch { "auto" => "phone", "phone" => "wifi", _ => "auto" }));
        Label(mode switch
        {
            "phone" => "Fala com o PC pelo celular (Bluetooth). Funciona onde o celular alcança o PC, até fora de casa.",
            "wifi" => "Fala direto com o PC pelo Wi‑Fi do relógio, sem o celular.",
            _ => PcStore.HasDirect(this) ? "Pelo celular; se ele estiver longe, vai direto pelo Wi‑Fi do relógio."
                                         : "Pelo celular. Pareie pelo Wi‑Fi também para usar quando o celular estiver longe.",
        }, 11, Sub);
        AddButton(PcStore.HasDirect(this) ? "Parear de novo pelo Wi‑Fi" : "Parear pelo Wi‑Fi", Sub, () =>
        {
            _prefs.Edit()!.Remove("token")!.Apply();
            ShowPair();
        });
    }

    LinearLayout Box()
    {
        var b = new LinearLayout(this) { Orientation = Orientation.Vertical };
        b.SetGravity(GravityFlags.CenterHorizontal);
        _root.AddView(b, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent) { TopMargin = (int)(ScreenW * 0.03f) });
        return b;
    }

    void SetMode(string mode)
    {
        _prefs.Edit()!.PutString("mode", mode)!.Apply();
        if (mode == "wifi" && !_heldWifi) { _heldWifi = true; PcStore.UseWifi(this, _onWifi = () => _ui.Post(() => { if (_resumed && Ready) Poll(++_gen); })); }
        else if (mode != "wifi" && _heldWifi) { _heldWifi = false; PcStore.ReleaseWifi(_onWifi); }
        PcStore.NotifyViews(this, force: true);
        MonitorService.Sync(this);
        Buzz();
        if (!Ready) { ShowPair(); return; }
        ShowMain();
        Poll(++_gen);
        Tick(++_tick);
    }

    void MonitorButton()
    {
        if (_monitor == null) return;
        bool on = MonitorService.Enabled(this);
        _monitor.Text = on ? "● Avisos ligados" : "Avisos desligados";
        _monitor.SetTextColor(on ? AColor.Black : Sub);
        var bg = (Android.Graphics.Drawables.GradientDrawable)_monitor.Background!;
        bg.SetColor(on ? Accent : Card);
        bg.SetStroke((int)(1.5f * Resources!.DisplayMetrics!.Density), on ? Accent : Sub);
    }

    IPcLink? Link => PcStore.Link(this);

    /// <summary>Lê o PC a cada 3 s enquanto o app está na tela.</summary>
    void Poll(int gen)
    {
        if (gen != _gen || !_resumed || Link is not { } link) return;
        Task.Run(async () =>
        {
            StatusDto? s = null;
            PowerDto? p = null;
            string? err = null;
            try
            {
                s = PcStore.As<StatusDto>(await link.GetAsync("/api/status"));
                // A placa de rede do PC (para ligar pela rede) muda pouco: lê de vez em quando.
                if (++_powerTick % 10 == 1) try { p = PcStore.As<PowerDto>(await link.GetAsync("/api/power")); } catch { }
            }
            catch (UnauthorizedLinkException ex) { err = "unauth"; _err = ex.Message; }
            catch (Exception) { err = "off"; }
            _ui.Post(() =>
            {
                if (gen != _gen) return;
                if (err == "unauth")
                {
                    if (link is DirectLink)
                    {
                        _prefs.Edit()!.Remove("token")!.Apply();
                        Toast.MakeText(this, _err, ToastLength.Long)?.Show();
                        ShowPair();
                        return;
                    }
                    Toast.MakeText(this, _err, ToastLength.Long)?.Show();
                }
                PcStore.Save(this, s);
                PcStore.NotifyViews(this);
                Render(s, p);
                _ui.PostDelayed(() => Poll(gen), 3000);
            });
        });
    }

    int _powerTick;
    string? _err;

    void Render(StatusDto? s, PowerDto? p)
    {
        if (p?.Mac is { Length: > 0 } mac)
            _prefs.Edit()!.PutString("mac", mac)!.PutString("bcast", p.Broadcast)!.Apply();
        if (s != null)
        {
            if (!string.IsNullOrEmpty(s.Name) && s.Name != _prefs.GetString("name", null)) _prefs.Edit()!.PutString("name", s.Name)!.Apply();
            _names = s.Profiles.ToList();
        }
        UpdateDial();
        ShowShutdown();
    }

    /// <summary>Desenha o mostrador a partir da última leitura guardada (e do perfil em foco na coroa).</summary>
    void UpdateDial()
    {
        if (_dial == null) return;
        var s = PcStore.Load(this);
        var d = _dial;
        d.Clean = Clean;
        d.Online = s.Online;
        d.Cpu = s.Cpu;
        d.Gpu = s.Gpu;
        d.Alert = s.Alert;
        bool preview = SystemClock.ElapsedRealtime() < _previewUntil && _pi >= 0 && _pi < _names.Count;
        d.Previewing = preview;
        d.Profile = preview ? _names[_pi] : s.Paused ? "Automático" : s.Profile;
        d.ProfileCount = _names.Count;
        d.ProfileIndex = preview ? _pi : Math.Max(0, _names.IndexOf(s.Profile));
        if (!s.Online) { d.StatusText = "PC fora da rede"; d.StatusColor = Pal.Red; }
        else if (s.Alert) { d.StatusText = "⚠ Alerta no PC"; d.StatusColor = Pal.Red; }
        else if (PcStore.ShutdownLine(s) is { } line) { d.StatusText = line; d.StatusColor = s.ShutdownKind == "pending" ? Pal.Red : Pal.Amber; }
        else if (s.Paused) { d.StatusText = "Ventoinhas no automático"; d.StatusColor = Pal.Amber; }
        else { d.StatusText = "Online"; d.StatusColor = Pal.Green; }
        d.Refresh();
    }

    /// <summary>Contagem do desligamento, contada aqui a cada segundo a partir da última leitura.</summary>
    void ShowShutdown()
    {
        if (_sdBox == null || _chipsBox == null || _count == null || _cancel == null || _plus == null) return;
        var s = PcStore.Load(this);
        bool active = s.Online && s.ShutdownKind != null && s.ShutdownKind != "schedule";
        _sdBox.Visibility = active ? ViewStates.Visible : ViewStates.Gone;
        _chipsBox.Visibility = active ? ViewStates.Gone : ViewStates.Visible;
        if (!active) { _sdKey = null; return; }
        string key = s.ShutdownKind + "|" + s.ShutdownAction;
        int? left = s.ShutdownLeft;
        if (key != _sdKey) { _sdKey = key; _sdTotal = left ?? 1; }
        else if (left is int l && l > _sdTotal) _sdTotal = l;
        _count.Remaining = left;
        _count.Total = _sdTotal;
        _count.Urgent = s.ShutdownKind == "pending";
        _count.Verb = s.ShutdownAction == "restart" ? "Reinicia em" : "Desliga em";
        _count.Caption = s.ShutdownKind switch { "pending" => "Aviso final", "timer" => "Timer", "download" => "Fim do download", _ => "" };
        _count.Invalidate();
        _cancel.Visibility = ViewStates.Visible;
        _plus.Visibility = s.ShutdownKind == "timer" ? ViewStates.Visible : ViewStates.Gone;
    }

    // ---------- Coroa giratória ----------

    /// <summary>
    /// A coroa troca o perfil de ventoinha enquanto o mostrador está na tela (ou no modo clean); mais para baixo na
    /// lista ela rola. Cada passo vibra; o PC só recebe o perfil depois de 0,65 s parado, para não mandar um por clique.
    /// </summary>
    public override bool DispatchGenericMotionEvent(MotionEvent? ev)
    {
        if (ev != null && ev.Action == MotionEventActions.Scroll && ev.IsFromSource(InputSourceType.RotaryEncoder) && _mainMode && _dial != null)
        {
            float v = -ev.GetAxisValue(Axis.Scroll);
            bool onDial = Clean || _scroll.ScrollY < _dial.Height * 0.55f;
            if (onDial && _names.Count > 1)
            {
                _crown += v;
                float step = Math.Max(24f, ViewConfiguration.Get(this)!.ScaledVerticalScrollFactor * 0.5f);
                int moves = (int)(_crown / step);
                if (moves != 0)
                {
                    _crown -= moves * step;
                    int cur = SystemClock.ElapsedRealtime() < _previewUntil ? _pi : Math.Max(0, _names.IndexOf(PcStore.Load(this).Profile));
                    _pi = ((cur + Math.Sign(moves)) % _names.Count + _names.Count) % _names.Count;
                    _previewUntil = SystemClock.ElapsedRealtime() + 4000;
                    try { _dial.PerformHapticFeedback(FeedbackConstants.ClockTick); } catch { }
                    UpdateDial();
                    int g = ++_applyGen;
                    _ui.PostDelayed(() => { if (g == _applyGen && _pi < _names.Count) SetProfile(_names[_pi]); }, 650);
                }
                return true;
            }
            if (!Clean) { _scroll.ScrollBy(0, (int)(v * 1.0f)); return true; }
        }
        return base.DispatchGenericMotionEvent(ev);
    }

    int _tick;

    void Tick(int gen)
    {
        if (gen != _tick || !_resumed) return;
        ShowShutdown();
        UpdateDial();
        _ui.PostDelayed(() => Tick(gen), 1000);
    }

    void Shutdown(string what)
    {
        Task.Run(async () =>
        {
            try
            {
                await PcStore.ShutdownAsync(this, what);
                string msg = what switch
                {
                    "cancel" => "Cancelado.",
                    "plus15" => "Mais 15 minutos.",
                    _ => $"O PC desliga em {what[1..]} min (dá para cancelar).",
                };
                _ui.Post(() => { Toast.MakeText(this, msg, ToastLength.Short)?.Show(); Buzz(); Poll(++_gen); });
            }
            catch (Exception ex) { _ui.Post(() => Toast.MakeText(this, "Não deu: " + ex.Message, ToastLength.Short)?.Show()); }
        });
    }

    void SetProfile(string name)
    {
        if (Link is not { } link) return;
        Task.Run(async () =>
        {
            try
            {
                var s = PcStore.As<StatusDto>(await link.PostAsync("/api/profile", new { name }));
                _ui.Post(() => { PcStore.Save(this, s); _previewUntil = 0; Render(s, null); Buzz(); PcStore.NotifyViews(this); });
            }
            catch (Exception ex) { _ui.Post(() => Toast.MakeText(this, "Não deu: " + ex.Message, ToastLength.Short)?.Show()); }
        });
    }

    /// <summary>Ações que não têm volta pedem um segundo toque em até 3 s.</summary>
    void Confirm(string action, string ask)
    {
        long now = SystemClock.ElapsedRealtime();
        if (_confirmAction == action && now < _confirmUntil)
        {
            _confirmAction = null;
            Power(action);
            return;
        }
        _confirmAction = action;
        _confirmUntil = now + 3000;
        Toast.MakeText(this, ask, ToastLength.Short)?.Show();
    }

    void Power(string action)
    {
        if (Link is not { } link) return;
        Task.Run(async () =>
        {
            try
            {
                await link.PostAsync("/api/power", new { action });
                string msg = action switch
                {
                    "shutdown" => "O PC desliga em 30 s (dá para cancelar).",
                    "restart" => "O PC reinicia em 30 s (dá para cancelar).",
                    "sleep" => "PC suspenso.",
                    "cancel" => "Cancelado.",
                    _ => "Feito.",
                };
                _ui.Post(() => { Toast.MakeText(this, msg, ToastLength.Long)?.Show(); Buzz(); Poll(++_gen); });
            }
            catch (Exception ex) { _ui.Post(() => Toast.MakeText(this, "Não deu: " + ex.Message, ToastLength.Short)?.Show()); }
        });
    }

    void WakeUp()
    {
        if (Link is not { } link) return;
        Task.Run(async () =>
        {
            try
            {
                await link.WakeAsync();
                _ui.Post(() => { Toast.MakeText(this, "Pedido enviado. O PC deve ligar em alguns segundos.", ToastLength.Long)?.Show(); Buzz(); });
            }
            catch (Exception ex) { _ui.Post(() => Toast.MakeText(this, "Não deu: " + ex.Message, ToastLength.Short)?.Show()); }
        });
    }

    void Buzz()
    {
        try { _root.PerformHapticFeedback(FeedbackConstants.Confirm); } catch { }
    }
}
