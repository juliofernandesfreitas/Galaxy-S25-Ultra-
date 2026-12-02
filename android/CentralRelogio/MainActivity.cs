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
/// Central do PC no relógio (Galaxy Watch 7, tela redonda AMOLED). Três telas radiais lado a lado: telemetria
/// (anéis de CPU e GPU), energia (Ligar, Suspender, Reiniciar, Desligar e timers) e ajustes rápidos. A conexão
/// (celular por Bluetooth, com Wi‑Fi de reserva) fica em PcLink.cs; aqui só se lê o PC e se manda comandos.
/// </summary>
[Activity(Label = "Central do PC", MainLauncher = true, Exported = true, Theme = "@style/RelogioTheme",
    LaunchMode = Android.Content.PM.LaunchMode.SingleTask)]
public class MainActivity : Activity
{
    ISharedPreferences _prefs = null!;
    readonly Handler _ui = new(Looper.MainLooper!);
    readonly HudState _st = new();
    PagerLayout? _pager;
    PerfisPage? _perfis;
    readonly List<AView> _pages = new();
    ScrollView? _scroll;
    LinearLayout? _col;
    bool _resumed, _busy, _heldWifi;
    int _gen, _tick, _applyGen, _powerTick;
    float _crown;
    string? _err, _bootOs;
    Action? _onWifi;

    bool Ready => PcStore.Paired(this);
    IPcLink? Link => PcStore.Link(this);

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        ErrorReport.Install(this);
        _prefs = PcStore.P(this);
        Pal.Load(this);
        Window?.AddFlags(WindowManagerFlags.KeepScreenOn);
        // O Wi‑Fi fica preso enquanto o app está aberto só no modo Wi‑Fi; nos outros, cada pedido direto pega e solta.
        if (PcStore.Mode(this) == "wifi") HoldWifi();
        MonitorService.Channels(this);
        AskNotifications();
        _st.StepProfile = StepProfile;
        _st.Power = Power;
        _st.ToggleClean = ToggleClean;
        _st.Setting = Setting;
        _st.Test = RunTest;
        _st.PickProfile = idx => { _st.Focus = idx; _st.PreviewUntil = HudState.Now + 4000; Redraw(); ApplyProfile(idx, timed: true); };
        _st.PickDuration = d => { _prefs.Edit()!.PutInt("dur", d)!.Apply(); SyncState(); Redraw(); };
        _st.KeepProfile = () => { PcStore.ClearProfileTimer(this); SyncState(); Flash("Fica neste perfil", Pal.Good, 2500); };
        if (!Ready) ShowPair(); else ShowMain();
    }

    void HoldWifi()
    {
        if (_heldWifi) return;
        _heldWifi = true;
        PcStore.UseWifi(this, _onWifi = () => _ui.Post(() => { if (_resumed && Ready) Poll(++_gen); }));
    }

    void DropWifi()
    {
        if (!_heldWifi) return;
        _heldWifi = false;
        PcStore.ReleaseWifi(_onWifi);
    }

    protected override void OnResume()
    {
        base.OnResume();
        _resumed = true;
        _pager?.RequestFocus();
        if (Ready && _pager != null) { Poll(++_gen); Tick(++_tick); MonitorService.Sync(this); }
        GoFromIntent();
    }

    protected override void OnNewIntent(Intent? intent)
    {
        base.OnNewIntent(intent);
        Intent = intent;
        GoFromIntent();
    }

    /// <summary>Quem abre o app pode pedir uma tela (extra "go"): a atividade em andamento do mostrador abre na Energia, onde dá para cancelar.</summary>
    void GoFromIntent()
    {
        int g = Intent?.GetIntExtra("go", -1) ?? -1;
        if (g < 0 || _pager == null || g >= _pager.Count) return;
        Intent?.RemoveExtra("go");
        _pager.GoTo(g, false);
    }

    protected override void OnPause()
    {
        _resumed = false;
        _gen++;
        _tick++;
        base.OnPause();
    }

    protected override void OnDestroy()
    {
        DropWifi();
        base.OnDestroy();
    }

    /// <summary>Wear OS 4+ pede licença para mostrar notificações (os avisos do PC no pulso).</summary>
    void AskNotifications()
    {
        if (Build.VERSION.SdkInt >= BuildVersionCodes.Tiramisu &&
            CheckSelfPermission(Android.Manifest.Permission.PostNotifications) != Android.Content.PM.Permission.Granted)
            RequestPermissions(new[] { Android.Manifest.Permission.PostNotifications }, 7);
    }

    // ---------- As três telas ----------

    void ShowMain()
    {
        _scroll = null; _col = null;
        _pages.Clear();
        var root = new FrameLayout(this);
        root.SetBackgroundColor(Pal.Black);
        _pager = new PagerLayout(this) { Dismiss = Finish };
        var pages = new RoundPage[] { new TelemetryPage(this, _st), _perfis = new PerfisPage(this, _st), new PowerPage(this, _st), new SettingsPage(this, _st), new DiagPage(this, _st) };
        foreach (var p in pages) { _pager.Add(p); _pages.Add(p); }
        root.AddView(_pager, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));
        // Foco ativo no pager: o giro da coroa sempre tem para onde ir.
        _pager.Focusable = true;
        _pager.FocusableInTouchMode = true;
        var dots = new DotsView(this, _pager, _st);
        _pages.Add(dots);
        root.AddView(dots, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));
        _pager.Moved = () => dots.Invalidate();
        SetContentView(root);
        _pager.RequestFocus();
        SyncState();
        Redraw();
        if (_resumed) { Poll(++_gen); Tick(++_tick); }
    }

    /// <summary>Copia o que está salvo (leitura do PC e ajustes) para o estado que as telas desenham.</summary>
    void SyncState()
    {
        _st.S = PcStore.Load(this);
        _st.Clean = _prefs.GetBoolean("clean", false);
        _st.Alerts = MonitorService.Enabled(this);
        _st.Mode = PcStore.Mode(this);
        _st.Duration = _prefs.GetInt("dur", 0);
        _st.TimerPrev = _prefs.GetString("pt_prev", null);
        _st.TimerAt = _prefs.GetLong("pt_at", 0);
        _st.HasDirect = PcStore.HasDirect(this);
        _st.Boot = BootSwitch.Load(this);
        _st.Switching = BootSwitch.Pending(this);
        _st.Waking = BootSwitch.Waking(this);
        _st.SkipTimer = PcStore.SkipTimer(this);
        _st.WristLock = Wrist.Enabled(this);
    }

    void Redraw() { foreach (var p in _pages) p.Invalidate(); }

    void Flash(string msg, AColor col, int ms = 3500)
    {
        _st.Msg = msg; _st.MsgColor = col; _st.MsgUntil = HudState.Now + ms;
        Redraw();
        _ui.PostDelayed(Redraw, ms + 100);
    }

    void Buzz(bool strong = true) { if (_pager != null) Hud.Haptic(_pager, strong); }

    // ---------- Leitura do PC ----------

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
                if (++_powerTick % 10 == 1)
                {
                    try { p = PcStore.As<PowerDto>(await link.GetAsync("/api/power")); } catch { }
                    // Endereço do PC no Tailscale (3.17+): vira o terceiro caminho, depois do Bluetooth e do Wi‑Fi local.
                    try
                    {
                        var rm = await link.GetAsync("/api/remote");
                        if (rm.TryGetProperty("tailscale", out var ts) && ts.TryGetProperty("ip", out var ipv) && ipv.GetString() is { Length: > 0 } ip)
                        {
                            // Cada sistema do PC (Windows, Debian) é um nó do Tailscale com o seu 100.x: guarda um por identidade.
                            string? sid = null;
                            try { sid = PcStore.As<PcInfo>(await link.GetAsync("/api/info")).Id; } catch { }
                            var ed = _prefs.Edit()!;
                            string? cur = _prefs.GetString("pc_id", null);
                            if (!string.IsNullOrEmpty(sid)) ed.PutString("host_ts_" + sid, ip);
                            if (string.IsNullOrEmpty(sid) || cur == null || sid == cur) ed.PutString("host_ts", ip);
                            ed.Apply();
                        }
                    }
                    catch { }
                }
            }
            catch (UnauthorizedLinkException ex) { err = "unauth"; _err = ex.Message; }
            catch (Exception) { err = "off"; }
            // Reiniciar no outro sistema: lê a rota de vez em quando e na hora em que o PC muda de sistema.
            if (s != null && (_powerTick % 10 == 1 || !string.Equals(s.Os, _bootOs, StringComparison.Ordinal)))
            {
                _bootOs = s.Os;
                await BootSwitch.RefreshAsync(this, link);
            }
            _ui.Post(() =>
            {
                if (gen != _gen) return;
                if (err == "unauth")
                {
                    if (PcStore.Mode(this) == "wifi")
                    {
                        _prefs.Edit()!.Remove("token")!.Apply();
                        Toast.MakeText(this, _err, ToastLength.Long)?.Show();
                        ShowPair();
                        return;
                    }
                    Flash("Pareie de novo no celular", Pal.Bad, 6000);
                }
                if (p?.Schedule is { } sch) _prefs.Edit()!.PutBoolean("skip_timer", sch.SkipTimer)!.Apply();
                if (p?.Mac is { Length: > 0 } mac)
                    _prefs.Edit()!.PutString("mac", mac)!.PutString("bcast", p.Broadcast)!.Apply();
                PcStore.Save(this, s);
                PcStore.NotifyViews(this);
                _ = PcStore.RevertProfileIfDueAsync(this);
                if (s != null)
                {
                    if (BootSwitch.WakeArrived(this, s.Name, s.Os) is { } woke) { Flash(woke, Pal.Good, 6000); Buzz(); }
                    if (BootSwitch.ArrivedAt(this, s.Os) is { } where) { Flash($"{s.Name} voltou no {where}", Pal.Good, 6000); Buzz(); }
                    else if (BootSwitch.CheckCanceled(this, s)) Flash("Reinício cancelado", Pal.Warn, 4000);
                }
                if (s != null)
                {
                    if (!string.IsNullOrEmpty(s.Name)) _prefs.Edit()!.PutString("name", s.Name)!.Apply();
                    _st.Names = new List<string> { "BIOS (auto)" }.Concat(s.Profiles.Where(n => !n.StartsWith("BIOS", StringComparison.OrdinalIgnoreCase))).ToList();
                }
                SyncState();
                Redraw();
                _ui.PostDelayed(() => Poll(gen), 3000);
            });
        });
    }

    /// <summary>Uma vez por segundo: a contagem do desligamento anda sozinha entre uma leitura e outra.</summary>
    void Tick(int gen)
    {
        if (gen != _tick || !_resumed) return;
        _st.S = PcStore.Load(this);
        Redraw();
        _ui.PostDelayed(() => Tick(gen), 1000);
    }

    // ---------- Perfil: toque e coroa ----------

    void StepProfile(int dir)
    {
        int n = _st.Names.Count;
        if (n < 2) return;
        _st.Focus = ((_st.Shown + dir) % n + n) % n;
        _st.PreviewUntil = HudState.Now + 4000;
        Redraw();
        int g = ++_applyGen;
        // O PC só recebe o perfil depois de 0,65 s parado, para não mandar um por clique da coroa.
        _ui.PostDelayed(() => { if (g == _applyGen) ApplyProfile(_st.Focus); }, 650);
        _ui.PostDelayed(Redraw, 4100);
    }

    void ApplyProfile(int idx, bool timed = false)
    {
        if (Link is not { } link || idx < 0 || idx >= _st.Names.Count) return;
        string name = _st.Names[idx];
        bool wasPaused = _st.S.Paused;
        string prevName = _st.Names[Math.Clamp(_st.Current, 0, _st.Names.Count - 1)];
        Task.Run(async () =>
        {
            try
            {
                StatusDto s;
                if (idx == 0) s = PcStore.As<StatusDto>(await link.PostAsync("/api/pause", new { paused = true }));
                else
                {
                    if (wasPaused) await link.PostAsync("/api/pause", new { paused = false });
                    s = PcStore.As<StatusDto>(await link.PostAsync("/api/profile", new { name }));
                }
                _ui.Post(() =>
                {
                    PcStore.Save(this, s);
                    _st.PreviewUntil = 0;
                    // Pela aba Perfis com duração: volta ao perfil de antes quando o tempo acabar. Qualquer outra troca é permanente.
                    if (timed && _st.Duration > 0) PcStore.SetProfileTimer(this, prevName, name, _st.Duration);
                    else PcStore.ClearProfileTimer(this);
                    SyncState();
                    Flash(timed && _st.Duration > 0 ? $"{name} por {_st.Duration} min" : name, Pal.Good, 2500);
                    Buzz();
                    PcStore.NotifyViews(this, force: true);
                });
            }
            catch (Exception ex) { _ui.Post(() => { _st.PreviewUntil = 0; Flash("Não deu: " + Short(ex.Message), Pal.Bad, 5000); }); }
        });
    }

    static string Short(string s) => s.Length > 40 ? s[..40] : s;

    /// <summary>
    /// A coroa (e o aro de toque do Galaxy Watch 7) troca o perfil na primeira tela (e no modo clean, em qualquer uma).
    /// Cada passo vibra. Nas outras telas ela não faz nada, para um giro sem querer não mudar nada.
    /// O evento é pego aqui, na Activity, antes de qualquer view: nenhuma página pode "comer" o giro.
    /// O valor do eixo é somado em unidades de giro (horário = positivo); um passo a cada 0,6 unidade, no máximo
    /// um a cada 90 ms, para um giro rápido não pular vários perfis de uma vez.
    /// </summary>
    long _crownAt, _crownMoveAt;

    public override bool DispatchGenericMotionEvent(MotionEvent? ev)
    {
        if (ev != null && ev.Action == MotionEventActions.Scroll && _pager != null && ev.GetAxisValue(Axis.Scroll) != 0f)
        {
            if (_pager.Index == 1 && _perfis != null)
            {
                // Aba Perfis: a coroa rola a lista (horário = para baixo).
                _perfis.CrownScroll(-ev.GetAxisValue(Axis.Scroll));
            }
            else if (_pager.Index == 0 || _st.Clean)
            {
                float v = -ev.GetAxisValue(Axis.Scroll); // o eixo vem negativo no sentido horário
                long now = SystemClock.ElapsedRealtime();
                if (now - _crownAt > 400 || Math.Sign(v) != Math.Sign(_crown)) _crown = 0;
                _crownAt = now;
                _crown += v;
                if (Math.Abs(_crown) >= 0.6f && now - _crownMoveAt >= 90)
                {
                    int dir = _crown > 0 ? 1 : -1;
                    _crown = 0;
                    _crownMoveAt = now;
                    StepProfile(dir);
                    try { _pager.PerformHapticFeedback(Build.VERSION.SdkInt >= (BuildVersionCodes)34 ? (FeedbackConstants)18 : FeedbackConstants.ClockTick); } catch { }
                }
            }
            return true;
        }
        return base.DispatchGenericMotionEvent(ev);
    }

    // ---------- Energia ----------

    void Power(string action)
    {
        if (Link is not { } link) { Flash("Sem conexão", Pal.Bad); return; }
        Task.Run(async () =>
        {
            try
            {
                // Comando crítico só com o relógio no pulso (chave "Só no pulso", em Ajustes).
                if (Wrist.Critical(action) && !await Wrist.OnWristAsync(this)) { _ui.Post(() => Flash(Wrist.Refused, Pal.Warn, 4000)); return; }
                string msg;
                switch (action)
                {
                    case "wake": await link.WakeAsync(); BootSwitch.WakeStart(this); msg = $"Ligando {_st.S.Name}…"; break;
                    case "t15" or "t30" or "t60": await PcStore.ShutdownAsync(this, action); msg = $"Desliga em {(action == "t60" ? "1 h" : action[1..] + " min")}"; break;
                    case "cancel": await PcStore.ShutdownAsync(this, "cancel"); BootSwitch.End(this); msg = "Cancelado"; break;
                    case "bootswitch":
                        var info = BootSwitch.Load(this);
                        await BootSwitch.RequestAsync(this, link, info);
                        msg = $"Reiniciando {_st.S.Name} no {BootSwitch.Show(info.Label)}…";
                        break;
                    default:
                        await link.PostAsync("/api/power", new { action });
                        _prefs.Edit()!.PutLong("sd_seen", Java.Lang.JavaSystem.CurrentTimeMillis())!.Apply(); // desligar de propósito não gera o alerta de "fora de alcance"
                        bool now = PcStore.SkipTimer(this); // sem o aviso de 30 s: o PC age em 2 s
                        msg = action switch { "shutdown" => now ? "Desligando…" : "Desliga em 30 s", "restart" => now ? "Reiniciando…" : "Reinicia em 30 s", _ => "PC suspenso" };
                        break;
                }
                _ui.Post(() => { SyncState(); Flash(msg, Pal.Good, action == "bootswitch" ? 6000 : 3500); Buzz(); Poll(++_gen); MonitorService.Nudge(); });
            }
            catch (Exception ex) { _ui.Post(() => Flash("Não deu: " + Short(ex.Message), Pal.Bad, 5000)); }
        });
    }

    // ---------- Teste de rede (última aba) ----------

    bool _testing;

    /// <summary>"Testar agora": tenta cada caminho (celular, Wi‑Fi local, Tailscale) com uma consulta simples e deixa o resultado no diagnóstico.</summary>
    void RunTest()
    {
        if (_testing) return;
        _testing = true;
        Flash("Testando…", Pal.Sub, 30000);
        Task.Run(async () =>
        {
            if (Diag.DirectReason(this) is { } why)
            {
                // Sem pareamento direto nada é tentado: o Diagnóstico mostra o motivo em vez de "·".
                Diag.Fail("wifi", "Wi‑Fi", why);
                Diag.Fail("tailscale", "Tailscale", why);
            }
            foreach (var l in PcStore.Paths(this))
            {
                try
                {
                    var t = l.GetAsync("/api/info");
                    if (await Task.WhenAny(t, Task.Delay(12000)) != t) Diag.Fail(l.Kind, l.Name, "Timeout: sem resposta em 12 s");
                    else await t;
                }
                catch { } // cada ligação já anotou o erro exato no Diag
                _ui.Post(Redraw);
            }
            // Algum caminho falhou: manda o resultado ao celular (o relatório leva o estado de cada caminho).
            if (PcStore.Paths(this).Any(l => Diag.Get(l.Kind) is { Ok: false }))
                ErrorReport.Add("teste", "Teste de conexão com falha", "Resultado de \"Testar agora\" no Diagnóstico.\nÚltimo erro: " + (Diag.LastError ?? "nenhum"));
            _ui.Post(() => { _testing = false; _st.MsgUntil = 0; Flash("Teste concluído", Pal.Good, 2500); });
        });
    }

    // ---------- Ajustes ----------

    void ToggleClean()
    {
        _prefs.Edit()!.PutBoolean("clean", !_prefs.GetBoolean("clean", false))!.Apply();
        SyncState();
        Redraw();
    }

    void Setting(string id)
    {
        switch (id)
        {
            case "conn":
                SetMode(PcStore.Mode(this) switch { "auto" => "phone", "phone" => "wifi", _ => "auto" });
                return;
            case "avisos":
                _prefs.Edit()!.PutBoolean(MonitorService.PrefOn, !MonitorService.Enabled(this))!.Apply();
                MonitorService.Sync(this);
                break;
            case "clean":
                ToggleClean();
                return;
            case "tema":
                Pal.Next(this);
                PcStore.NotifyViews(this, force: true);
                break;
            case "wrist":
                _prefs.Edit()!.PutBoolean(Wrist.Pref, !Wrist.Enabled(this))!.Apply();
                break;
            case "skip":
                bool want = !PcStore.SkipTimer(this);
                Flash(want ? "Sem aviso de 30 s…" : "Aviso de 30 s volta…", Pal.Sub, 4000);
                Task.Run(async () =>
                {
                    try { await PcStore.SetSkipTimerAsync(this, want); _ui.Post(() => { SyncState(); Flash(want ? "Ações sem aviso de 30 s" : "Aviso de 30 s ligado", want ? Pal.Warn : Pal.Good, 3500); Buzz(); }); }
                    catch (Exception ex) { _ui.Post(() => Flash("Não deu: " + Short(ex.Message), Pal.Bad, 5000)); }
                });
                return;
            case "parear":
                _prefs.Edit()!.Remove("token")!.Apply();
                ShowPair();
                return;
        }
        SyncState();
        Redraw();
    }

    void SetMode(string mode)
    {
        _prefs.Edit()!.PutString("mode", mode)!.Apply();
        if (mode == "wifi") HoldWifi(); else DropWifi();
        PcStore.NotifyViews(this, force: true);
        MonitorService.Sync(this);
        if (!Ready) { ShowPair(); return; }
        SyncState();
        Redraw();
        Poll(++_gen);
    }

    // ---------- Parear pelo Wi‑Fi do relógio (só quando o modo é Wi‑Fi) ----------

    int Dp(float v) => (int)(v * Resources!.DisplayMetrics!.Density);
    int ScreenW => Resources!.DisplayMetrics!.WidthPixels;

    void PairScreen()
    {
        _pager = null;
        _pages.Clear();
        _scroll = new ScrollView(this) { FillViewport = true, VerticalScrollBarEnabled = false, OverScrollMode = OverScrollMode.Never };
        _scroll.SetBackgroundColor(Pal.Black);
        _col = new LinearLayout(this) { Orientation = Orientation.Vertical };
        _col.SetGravity(GravityFlags.CenterHorizontal);
        // Tela redonda: bastante margem em cima e embaixo, e uma coluna estreita no meio.
        _col.SetPadding(0, (int)(ScreenW * 0.2f), 0, (int)(ScreenW * 0.24f));
        _scroll.AddView(_col);
        SetContentView(_scroll);
    }

    TextView Note(string text, float sp, AColor color, bool bold = false)
    {
        var t = new TextView(this) { Text = text, TextSize = sp, Gravity = GravityFlags.Center };
        t.SetTextColor(color);
        t.SetTypeface(bold ? Pal.Num : Pal.Body, TypefaceStyle.Normal);
        var lp = new LinearLayout.LayoutParams((int)(ScreenW * 0.68f), ViewGroup.LayoutParams.WrapContent) { TopMargin = Dp(4) };
        lp.Gravity = GravityFlags.CenterHorizontal;
        _col!.AddView(t, lp);
        return t;
    }

    Button Choice(string text, AColor color, Action onClick, ViewGroup? parent = null)
    {
        var b = new Button(this) { Text = text, TextSize = 14 };
        b.SetAllCaps(false);
        b.SetTypeface(Pal.Body, TypefaceStyle.Normal);
        b.SetPadding(0, 0, 0, 0);
        b.SetTextColor(color);
        var bg = new Android.Graphics.Drawables.GradientDrawable();
        bg.SetCornerRadius(Dp(40));
        bg.SetColor(Pal.Black);
        bg.SetStroke(Dp(1.5f), color);
        b.Background = bg;
        b.Click += (_, _) => { Buzz(false); onClick(); };
        var lp = new LinearLayout.LayoutParams((int)(ScreenW * 0.6f), Dp(46)) { TopMargin = Dp(8) };
        lp.Gravity = GravityFlags.CenterHorizontal;
        (parent ?? _col!).AddView(b, lp);
        return b;
    }

    void ShowPair()
    {
        PairScreen();
        Note("Parear o relógio", 16, Pal.Accent, true);
        var info = Note("Procurando o PC na rede…", 13, Pal.Sub);
        var list = new LinearLayout(this) { Orientation = Orientation.Vertical };
        list.SetGravity(GravityFlags.CenterHorizontal);
        _col!.AddView(list, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent));
        Choice("Procurar de novo", Pal.Accent, ShowPair);
        Choice("Pelo Tailscale", Pal.Warn, AskTailscale);
        Choice("Usar pelo celular", Pal.Good, () => { SetMode("auto"); if (Ready) ShowMain(); });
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
                    Choice(p.Name, Pal.Good, () => AskCode(p), list);
                }
            });
        });
    }

    /// <summary>Fora de casa (4G do relógio): pareia pelo endereço do PC no Tailscale (100.x.x.x), sem precisar do Wi‑Fi de casa.</summary>
    void AskTailscale()
    {
        PairScreen();
        Note("Pelo Tailscale", 16, Pal.Warn, true);
        Note("Digite o endereço do PC no Tailscale (100.x.x.x). O \"fora de casa\" precisa estar ligado no PC.", 12, Pal.Sub);
        var ip = new EditText(this) { InputType = InputTypes.ClassNumber | InputTypes.NumberFlagDecimal, Gravity = GravityFlags.Center, TextSize = 20, Hint = "100.x.x.x" };
        ip.SetTextColor(Pal.Text);
        ip.SetHintTextColor(Pal.Line);
        ip.Text = _prefs.GetString("host_ts", "");
        _col!.AddView(ip, new LinearLayout.LayoutParams((int)(ScreenW * 0.6f), ViewGroup.LayoutParams.WrapContent) { Gravity = GravityFlags.CenterHorizontal });
        var msg = Note("", 12, Pal.Bad);
        Choice("Seguir", Pal.Warn, () =>
        {
            string host = (ip.Text ?? "").Trim();
            if (PcStore.DirectKind(host) != "tailscale") { msg.Text = "Use o endereço 100.x.x.x do Tailscale."; return; }
            int saved = _prefs.GetInt("port", Discovery.DefaultPort);
            AskCode(new DiscoveredPc { Name = "PC (Tailscale)", Host = host, Port = saved > 0 ? saved : Discovery.DefaultPort });
        });
        Choice("Voltar", Pal.Sub, ShowPair);
    }

    void AskCode(DiscoveredPc pc)
    {
        PairScreen();
        Note(pc.Name, 16, Pal.Accent, true);
        Note("Digite o código de 6 números que aparece no PC (Central do PC > Configurações > Celular).", 12, Pal.Sub);
        var code = new EditText(this) { InputType = InputTypes.ClassNumber, Gravity = GravityFlags.Center, TextSize = 24, Hint = "000000" };
        code.SetTextColor(Pal.Text);
        code.SetHintTextColor(Pal.Line);
        code.SetFilters(new IInputFilter[] { new InputFilterLengthFilter(6) });
        _col!.AddView(code, new LinearLayout.LayoutParams((int)(ScreenW * 0.5f), ViewGroup.LayoutParams.WrapContent) { Gravity = GravityFlags.CenterHorizontal });
        var msg = Note("", 12, Pal.Bad);
        Choice("Parear", Pal.Accent, async () =>
        {
            if (_busy) return;
            _busy = true;
            msg.SetTextColor(Pal.Sub);
            msg.Text = "Pareando…";
            try
            {
                bool ts = PcStore.DirectKind(pc.Host) == "tailscale";
                string typed = code.Text ?? "";
                // Pelo Tailscale o pedido tem de passar pelo túnel (rede móvel + VPN), como as leituras; se a porta guardada não
                // responde, tenta a padrão.
                async Task<PairResult> Pair(int port)
                {
                    var a = new ApiClient(pc.Host, port);
                    return ts ? await DirectLink.OnTailscale(this, _ => Task.Run(() => a.PairAsync(typed, "Galaxy Watch")))
                              : await Task.Run(() => a.PairAsync(typed, "Galaxy Watch"));
                }
                PairResult r;
                try { r = await Pair(pc.Port); }
                catch (ApiException ex) when (ts && !ex.Unauthorized && pc.Port != Discovery.DefaultPort) { pc.Port = Discovery.DefaultPort; r = await Pair(pc.Port); }
                _prefs.Edit()!.PutString("host", pc.Host)!.PutInt("port", pc.Port)!.PutString("token", r.Token)!
                    .PutString("name", string.IsNullOrEmpty(r.Name) ? pc.Name : r.Name)!.PutLong("notice_last", 0)!.Apply();
                // Um token por sistema do PC (Windows e Debian têm pareamentos separados): o direto troca sozinho entre eles.
                if (!string.IsNullOrEmpty(r.Id)) _prefs.Edit()!.PutString("pc_id", r.Id)!.PutString("tok_" + r.Id, r.Token)!.Apply();
                else _prefs.Edit()!.Remove("pc_id")!.Apply();
                // Guarda o endereço do PC no Tailscale: o que acabou de parear, ou o que o PC informa em /api/remote.
                if (PcStore.DirectKind(pc.Host) == "tailscale") _prefs.Edit()!.PutString("host_ts", pc.Host)!.Apply();
                else
                {
                    try
                    {
                        var rm = await Task.Run(() => new ApiClient(pc.Host, pc.Port, r.Token).GetAsync<System.Text.Json.JsonElement>("/api/remote"));
                        if (rm.TryGetProperty("tailscale", out var tsj) && tsj.TryGetProperty("ip", out var ipv) && ipv.GetString() is { Length: > 0 } tip)
                            _prefs.Edit()!.PutString("host_ts", tip)!.Apply();
                    }
                    catch { }
                }
                ShowMain();
                MonitorService.Sync(this);
            }
            catch (Exception ex)
            {
                msg.SetTextColor(Pal.Bad);
                msg.Text = ex is ApiException { Unauthorized: true } ? "Código errado ou vencido. Veja o código novo no PC." : "Não deu: " + ex.Message;
            }
            finally { _busy = false; }
        });
        Choice("Voltar", Pal.Sub, ShowPair);
    }
}
