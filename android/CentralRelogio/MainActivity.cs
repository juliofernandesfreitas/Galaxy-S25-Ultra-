using Android.App;
using Android.Content;
using Android.Graphics;
using Android.Net;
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
    static readonly AColor Back = AColor.Black, Text = AColor.ParseColor("#F1F5F9"), Sub = AColor.ParseColor("#94A3B8"),
        Accent = AColor.ParseColor("#38BDF8"), Orange = AColor.ParseColor("#FB923C"), Good = AColor.ParseColor("#10B981"),
        Warn = AColor.ParseColor("#F59E0B"), Danger = AColor.ParseColor("#F85A64"), Card = AColor.ParseColor("#0A111C");

    ISharedPreferences _prefs = null!;
    LinearLayout _root = null!;
    ScrollView _scroll = null!;
    readonly Handler _ui = new(Looper.MainLooper!);
    ConnectivityManager? _cm;
    NetCallback? _net;
    bool _resumed, _busy;
    int _gen;
    long _confirmUntil;
    string? _confirmAction;

    // Tela principal
    TextView? _status, _temps;
    LinearLayout? _profiles;
    Button? _cancel;
    string _profilesKey = "";

    string? Host => _prefs.GetString("host", null);
    int Port => _prefs.GetInt("port", Discovery.DefaultPort);
    string? Token => _prefs.GetString("token", null);

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        _prefs = GetSharedPreferences("relogio", FileCreationMode.Private)!;
        Window?.AddFlags(WindowManagerFlags.KeepScreenOn);
        _scroll = new ScrollView(this) { FillViewport = true, VerticalScrollBarEnabled = true };
        _scroll.SetBackgroundColor(Back);
        _root = new LinearLayout(this) { Orientation = Orientation.Vertical };
        _root.SetGravity(GravityFlags.CenterHorizontal);
        // Tela redonda: margem maior nas laterais e em cima/embaixo
        int padX = (int)(Resources!.DisplayMetrics!.WidthPixels * 0.12), padY = (int)(Resources.DisplayMetrics.HeightPixels * 0.14);
        _root.SetPadding(padX, padY, padX, padY);
        _scroll.AddView(_root);
        SetContentView(_scroll);
        UseWifi();
        if (Token == null) ShowPair(); else ShowMain();
    }

    protected override void OnResume()
    {
        base.OnResume();
        _resumed = true;
        if (Token != null) Poll(++_gen);
    }

    protected override void OnPause()
    {
        _resumed = false;
        _gen++;
        base.OnPause();
    }

    protected override void OnDestroy()
    {
        try
        {
            if (_cm != null && _net != null) { _cm.UnregisterNetworkCallback(_net); _cm.BindProcessToNetwork(null); }
        }
        catch { }
        base.OnDestroy();
    }

    /// <summary>
    /// O relógio normalmente sai para a internet pelo celular (Bluetooth), que não alcança o PC na rede de casa
    /// nem manda o pacote de ligar. Pede o Wi‑Fi do próprio relógio e prende o app nele.
    /// </summary>
    void UseWifi()
    {
        try
        {
            _cm = (ConnectivityManager?)GetSystemService(ConnectivityService);
            if (_cm == null) return;
            _net = new NetCallback(this);
            var req = new NetworkRequest.Builder().AddTransportType(TransportType.Wifi)!.Build();
            _cm.RequestNetwork(req!, _net);
        }
        catch { }
    }

    sealed class NetCallback(MainActivity a) : ConnectivityManager.NetworkCallback
    {
        public override void OnAvailable(Network network)
        {
            try { a._cm?.BindProcessToNetwork(network); } catch { }
            a._ui.Post(() => { if (a._resumed && a.Token != null) a.Poll(++a._gen); });
        }
    }

    // ---------- Peças da tela ----------

    TextView Label(string text, float sp, AColor color, bool bold = false, GravityFlags g = GravityFlags.CenterHorizontal)
    {
        var t = new TextView(this) { Text = text, TextSize = sp, Gravity = g };
        t.SetTextColor(color);
        if (bold) t.SetTypeface(Typeface.DefaultBold, TypefaceStyle.Bold);
        _root.AddView(t, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent));
        return t;
    }

    Button MakeButton(string text, AColor color, Action onClick, bool filled = false)
    {
        var b = new Button(this) { Text = text, TextSize = 14 };
        b.SetAllCaps(false);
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
        var lp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, (int)(44 * Resources!.DisplayMetrics!.Density)) { TopMargin = (int)(6 * Resources.DisplayMetrics.Density) };
        (parent ?? _root).AddView(b, lp);
        return b;
    }

    void Space(int dp) => _root.AddView(new AView(this), new LinearLayout.LayoutParams(1, (int)(dp * Resources!.DisplayMetrics!.Density)));

    void Clear()
    {
        _root.RemoveAllViews();
        _status = _temps = null;
        _profiles = null;
        _cancel = null;
        _profilesKey = "";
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
                    .PutString("name", string.IsNullOrEmpty(r.Name) ? pc.Name : r.Name)!.Apply();
                ShowMain();
                Poll(++_gen);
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
        Label((_prefs.GetString("name", "PC") ?? "PC").ToUpperInvariant(), 13, Accent, true);
        _status = Label("Conectando…", 12, Sub);
        _temps = Label("CPU --°  GPU --°", 22, Text, true);
        Space(4);
        Label("PERFIL", 11, Sub, true);
        _profiles = new LinearLayout(this) { Orientation = Orientation.Vertical };
        _root.AddView(_profiles);
        Space(8);
        Label("COMPUTADOR", 11, Sub, true);
        AddButton("Ligar o PC", Good, WakeUp);
        _cancel = AddButton("Cancelar desligamento", Warn, () => Power("cancel"), filled: true);
        _cancel.Visibility = ViewStates.Gone;
        AddButton("Suspender", Accent, () => Confirm("sleep", "Toque de novo para suspender"));
        AddButton("Reiniciar", Warn, () => Confirm("restart", "Toque de novo para reiniciar"));
        AddButton("Desligar", Danger, () => Confirm("shutdown", "Toque de novo para desligar"));
        Space(10);
        AddButton("Trocar de PC", Sub, () =>
        {
            _prefs.Edit()!.Remove("token")!.Apply();
            ShowPair();
        });
    }

    ApiClient? Api => Host is { } h && Token is { } t ? new ApiClient(h, Port, t) : null;

    /// <summary>Lê o PC a cada 3 s enquanto o app está na tela.</summary>
    void Poll(int gen)
    {
        if (gen != _gen || !_resumed || Api is not { } api) return;
        Task.Run(async () =>
        {
            StatusDto? s = null;
            PowerDto? p = null;
            string? err = null;
            try
            {
                s = await api.GetStatusAsync();
                try { p = await api.GetAsync<PowerDto>("/api/power"); } catch { }
            }
            catch (ApiException ex) when (ex.Unauthorized) { err = "unauth"; }
            catch (Exception) { err = "off"; }
            _ui.Post(() =>
            {
                if (gen != _gen) return;
                if (err == "unauth")
                {
                    _prefs.Edit()!.Remove("token")!.Apply();
                    Toast.MakeText(this, "O PC não reconhece mais o relógio. Pareie de novo.", ToastLength.Long)?.Show();
                    ShowPair();
                    return;
                }
                Render(s, p);
                _ui.PostDelayed(() => Poll(gen), 3000);
            });
        });
    }

    void Render(StatusDto? s, PowerDto? p)
    {
        if (_status == null || _temps == null || _profiles == null) return;
        if (p?.Mac is { Length: > 0 } mac)
            _prefs.Edit()!.PutString("mac", mac)!.PutString("bcast", p.Broadcast)!.Apply();
        if (s == null)
        {
            _status.Text = "PC desligado ou fora da rede";
            _status.SetTextColor(Danger);
            _temps.Text = "CPU --°  GPU --°";
            return;
        }
        if (!string.IsNullOrEmpty(s.Name) && s.Name != _prefs.GetString("name", null)) _prefs.Edit()!.PutString("name", s.Name)!.Apply();
        bool alert = s.SafetyActive || s.Fans.Any(f => f.Alert);
        _status.Text = alert ? "⚠ Alerta no PC" : s.Paused ? "Ventoinhas no automático da placa" : "Online";
        _status.SetTextColor(alert ? Danger : s.Paused ? Warn : Good);
        float? cpu = s.Temp("virtual:cpu")?.Value, gpu = s.Temp("virtual:gpu")?.Value;
        var sb = new SpannableStringBuilder();
        Append(sb, cpu is { } c ? $"CPU {c:0}°" : "CPU --°", Accent);
        sb.Append("  ");
        Append(sb, gpu is { } g ? $"GPU {g:0}°" : "GPU --°", Orange);
        _temps.TextFormatted = sb;

        if (_cancel != null) _cancel.Visibility = p?.Pending != null ? ViewStates.Visible : ViewStates.Gone;

        string key = string.Join("|", s.Profiles) + "#" + s.ActiveProfile + "#" + s.Paused;
        if (key == _profilesKey) return;
        _profilesKey = key;
        _profiles.RemoveAllViews();
        foreach (var name in s.Profiles)
        {
            var n = name;
            bool on = !s.Paused && n == s.ActiveProfile;
            AddButton(on ? "● " + n : n, Accent, () => SetProfile(n), filled: on, parent: _profiles);
        }
        if (s.Profiles.Count == 0)
        {
            var t = new TextView(this) { Text = "Sem perfis no PC", TextSize = 12, Gravity = GravityFlags.Center };
            t.SetTextColor(Sub);
            _profiles.AddView(t);
        }
    }

    static void Append(SpannableStringBuilder sb, string text, AColor color)
    {
        int start = sb.Length();
        sb.Append(text);
        sb.SetSpan(new Android.Text.Style.ForegroundColorSpan(color), start, sb.Length(), SpanTypes.ExclusiveExclusive);
    }

    void SetProfile(string name)
    {
        if (Api is not { } api) return;
        Task.Run(async () =>
        {
            try
            {
                var s = await api.SetProfileAsync(name);
                _ui.Post(() => { Render(s, null); Buzz(); });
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
        if (Api is not { } api) return;
        Task.Run(async () =>
        {
            try
            {
                await api.PostAsync("/api/power", new { action });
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
        var mac = _prefs.GetString("mac", null);
        if (!WakeOnLan.TryParseMac(mac, out _))
        {
            Toast.MakeText(this, "Ainda não sei a placa de rede do PC. Abra o relógio uma vez com o PC ligado.", ToastLength.Long)?.Show();
            return;
        }
        Task.Run(async () =>
        {
            try
            {
                await WakeOnLan.SendAsync(mac!, _prefs.GetString("bcast", null));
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
