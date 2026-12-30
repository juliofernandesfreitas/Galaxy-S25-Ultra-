using Android.Content;
using Android.Net;
using Android.OS;
using ControleVentoinhasMobile.Services;

namespace CentralRelogio;

/// <summary>
/// O que o app, o bloco (Tile), a complicação e o monitor em segundo plano dividem: o PC pareado, a última
/// leitura guardada (para mostrar algo na hora, mesmo sem rede) e o Wi‑Fi do próprio relógio.
/// </summary>
static class PcStore
{
    public const string Prefs = "relogio";

    public static ISharedPreferences P(Context ctx) => ctx.GetSharedPreferences(Prefs, FileCreationMode.Private)!;

    /// <summary>auto (celular, com o Wi‑Fi de reserva), phone (só celular) ou wifi (só Wi‑Fi do relógio).</summary>
    public static string Mode(Context ctx) => P(ctx).GetString("mode", "auto") ?? "auto";

    public static bool HasDirect(Context ctx) => P(ctx).GetString("token", null) != null;

    /// <summary>Pelo celular não precisa parear o relógio (usa o pareamento do celular); só o modo Wi‑Fi precisa.</summary>
    public static bool Paired(Context ctx) => Mode(ctx) != "wifi" || HasDirect(ctx);

    public static IPcLink? Link(Context ctx)
    {
        var p = P(ctx);
        WatchBluetooth(ctx);
        var directs = Directs(ctx);
        return Mode(ctx) switch
        {
            "wifi" => directs.Count == 0 ? null : directs.Count == 1 ? directs[0] : new AutoLink(null, directs),
            "phone" => PhoneLink.Shared(ctx),
            _ => new AutoLink(PhoneLink.Shared(ctx), directs),
        };
    }

    public static T As<T>(System.Text.Json.JsonElement e) => System.Text.Json.JsonSerializer.Deserialize<T>(e, Json.Options)!;

    // ---------- Última leitura ----------

    public sealed class Snapshot
    {
        public bool Online;
        /// <summary>CPU como na tela do PC (escolha e ajuste do PC 3.31+; sem eles, o Tctl). <see cref="CpuRaw"/> é o Tctl puro, para limites e cores de alerta.</summary>
        public float? Cpu, CpuRaw, Gpu;
        public string Profile = "", Name = "PC";
        /// <summary>Sistema do PC em execução: "windows" ou "linux" ("" = servidor antigo ou nunca lido).</summary>
        public string Os = "";
        /// <summary>Rotação do exaustor traseiro (RPM) e o nome dele; null = sem leitura.</summary>
        public float? Fan;
        public string FanName = "";
        public bool Alert, Paused;
        /// <summary>Por onde veio a última leitura: bt (celular), wifi (Wi‑Fi do relógio) ou tailscale.</summary>
        public string Channel = "";
        /// <summary>Quando chegou a última leitura válida (ms desde 1970, 0 = nunca).</summary>
        public long OkAt;
        /// <summary>Quando foi lida (ms desde 1970).</summary>
        public long At;
        /// <summary>Desligamento marcado: tipo (pending, timer, schedule, download), texto e quando acaba (ms desde 1970, 0 = sem hora).</summary>
        public string? ShutdownKind, ShutdownText, ShutdownAction;
        public long ShutdownUntil;

        public long AgeMs => Math.Max(0, Java.Lang.JavaSystem.CurrentTimeMillis() - At);
        /// <summary>Segundos que faltam para o desligamento (null = sem hora certa ou sem desligamento).</summary>
        public int? ShutdownLeft => ShutdownKind != null && ShutdownUntil > 0
            ? (int)Math.Max(0, (ShutdownUntil - Java.Lang.JavaSystem.CurrentTimeMillis()) / 1000) : null;
    }

    /// <summary>Canal da última resposta que chegou (as ligações marcam aqui): bt, wifi ou tailscale.</summary>
    public static volatile string Channel = "";

    /// <summary>Todos os caminhos do relógio até o PC, na ordem de preferência (celular, Wi‑Fi local, Tailscale), para o teste da última aba.</summary>
    public static List<IPcLink> Paths(Context ctx)
    {
        var l = new List<IPcLink> { PhoneLink.Shared(ctx) };
        l.AddRange(Directs(ctx));
        return l;
    }

    /// <summary>
    /// Caminhos diretos até o PC: o endereço pareado (Wi‑Fi local ou Tailscale) e o Tailscale do sistema em uso. Windows e Debian do
    /// mesmo PC são dois nós do Tailscale, cada um com o seu 100.x (e o seu token), então o relógio guarda um por sistema
    /// (host_ts_ID, tok_ID) e, com o PC no outro sistema, tenta também o endereço dele.
    /// </summary>
    public static List<IPcLink> Directs(Context ctx)
    {
        var l = new List<IPcLink>();
        var p = P(ctx);
        string? host = p.GetString("host", null), token = p.GetString("token", null), cur = p.GetString("pc_id", null);
        if (host == null || token == null) return l;
        int port = p.GetInt("port", Discovery.DefaultPort);
        var seen = new HashSet<string> { host };
        l.Add(new DirectLink(ctx, host, port, token, cur));
        string? ts = (cur != null ? p.GetString("host_ts_" + cur, null) : null) ?? p.GetString("host_ts", null);
        if (!string.IsNullOrEmpty(ts) && seen.Add(ts)) l.Add(new DirectLink(ctx, ts, port, token, cur));
        foreach (var kv in p.All!)
        {
            if (!kv.Key.StartsWith("host_ts_") || kv.Value?.ToString() is not { Length: > 0 } ip) continue;
            string id = kv.Key["host_ts_".Length..];
            if (id == cur || p.GetString("tok_" + id, null) is not { Length: > 0 } tok || !seen.Add(ip)) continue;
            l.Add(new DirectLink(ctx, ip, port, tok, id));
        }
        return l;
    }

    /// <summary>Amarra o app a uma rede (null = rede padrão do sistema).</summary>
    public static void BindTo(Context ctx, Network? net)
    {
        try { ((ConnectivityManager?)ctx.ApplicationContext!.GetSystemService(Context.ConnectivityService))?.BindProcessToNetwork(net); } catch { }
    }

    /// <summary>A rede Wi‑Fi a que o app está preso agora (null = nenhuma).</summary>
    public static volatile Network? WifiNet;

    /// <summary>O celular está ao alcance do Bluetooth (nó "nearby" da Data Layer)? Atualizado a cada busca do nó.</summary>
    public static volatile bool PhoneNearby = true;

    /// <summary>O Bluetooth do relógio está ligado? Sem adaptador legível, considera ligado.</summary>
    public static bool BtOn()
    {
        try { return Android.Bluetooth.BluetoothAdapter.DefaultAdapter?.IsEnabled ?? true; } catch { return true; }
    }

    /// <summary>"bt" só com o Bluetooth ligado E o celular por perto; senão a Data Layer fala pela nuvem do Google ("cloud").</summary>
    public static string PhoneKind() => PhoneNearby && BtOn() ? "bt" : "cloud";

    static bool _btWatch;

    /// <summary>Escuta ligar/desligar do Bluetooth: quando liga, os caminhos do celular são testados de novo na hora.</summary>
    static void WatchBluetooth(Context ctx)
    {
        lock (typeof(PcStore))
        {
            if (_btWatch) return;
            _btWatch = true;
        }
        try
        {
            var app = ctx.ApplicationContext!;
            var f = new IntentFilter(Android.Bluetooth.BluetoothAdapter.ActionStateChanged);
            if (Build.VERSION.SdkInt >= BuildVersionCodes.Tiramisu) app.RegisterReceiver(new BtReceiver(), f, ReceiverFlags.NotExported);
            else app.RegisterReceiver(new BtReceiver(), f);
        }
        catch { }
    }

    sealed class BtReceiver : BroadcastReceiver
    {
        public override void OnReceive(Context? context, Intent? intent)
        {
            int st = intent?.GetIntExtra(Android.Bluetooth.BluetoothAdapter.ExtraState, -1) ?? -1;
            if (st == (int)Android.Bluetooth.State.On) { PathHealth.Reset("bt", "cloud"); PhoneNearby = true; }
        }
    }

    /// <summary>Wi‑Fi do relógio ou Tailscale, conforme o endereço do PC (100.64.0.0/10 e *.ts.net são Tailscale).</summary>
    public static string DirectKind(string host)
    {
        if (host.EndsWith(".ts.net", StringComparison.OrdinalIgnoreCase)) return "tailscale";
        var p = host.Split('.');
        return p.Length == 4 && p[0] == "100" && int.TryParse(p[1], out int b) && b >= 64 && b <= 127 ? "tailscale" : "wifi";
    }

    /// <summary>Texto da gaveta da tela 1: BT • Celular, Wi‑Fi Local, Tailscale ou Offline.</summary>
    public static string ChannelLabel(Context ctx, Snapshot s)
    {
        // Offline só depois de mais de 10 s sem nenhuma leitura válida por nenhum caminho.
        if (s.OkAt == 0 || Java.Lang.JavaSystem.CurrentTimeMillis() - s.OkAt > 10_000) return "Offline";
        string c = s.Channel != "" ? s.Channel : Mode(ctx) == "wifi" ? "wifi" : "bt";
        return c switch { "wifi" => "Wi‑Fi Local", "tailscale" => "Tailscale", "cloud" => "Nuvem • Celular", _ => "BT • Celular" };
    }

    public static Snapshot Load(Context ctx)
    {
        var p = P(ctx);
        return new Snapshot
        {
            Online = p.GetBoolean("s_on", false),
            Cpu = p.Contains("s_cpu") ? p.GetFloat("s_cpu", 0) : null,
            CpuRaw = p.Contains("s_cpu_raw") ? p.GetFloat("s_cpu_raw", 0) : p.Contains("s_cpu") ? p.GetFloat("s_cpu", 0) : null,
            Gpu = p.Contains("s_gpu") ? p.GetFloat("s_gpu", 0) : null,
            Profile = p.GetString("s_prof", "") ?? "",
            Name = p.GetString("name", "PC") ?? "PC",
            Os = p.GetString("s_os", "") ?? "",
            Fan = p.Contains("s_fan") ? p.GetFloat("s_fan", 0) : null,
            FanName = p.GetString("s_fan_name", "") ?? "",
            Alert = p.GetBoolean("s_alert", false),
            Paused = p.GetBoolean("s_paused", false),
            Channel = p.GetString("s_chan", "") ?? "",
            OkAt = p.GetLong("s_okat", 0),
            At = p.GetLong("s_at", 0),
            ShutdownKind = p.GetString("s_sd_kind", null),
            ShutdownText = p.GetString("s_sd_text", null),
            ShutdownAction = p.GetString("s_sd_action", null),
            ShutdownUntil = p.GetLong("s_sd_until", 0),
        };
    }

    /// <summary>Guarda a leitura. s == null = PC fora da rede.</summary>
    public static Snapshot Save(Context ctx, StatusDto? s)
    {
        var e = P(ctx).Edit()!;
        long now = Java.Lang.JavaSystem.CurrentTimeMillis();
        e.PutLong("s_at", now);
        e.PutBoolean("s_on", s != null);
        if (s != null)
        {
            Put(e, "s_cpu", s.CpuDisplay);                      // o que a tela do PC mostra (cpuShown com o ajuste)
            Put(e, "s_cpu_raw", s.Temp("virtual:cpu")?.Value);  // Tctl puro: limites de 85 °C
            Put(e, "s_gpu", s.Temp("virtual:gpu")?.Value);
            e.PutString("s_prof", s.ActiveProfile);
            if (!string.IsNullOrEmpty(s.Os)) e.PutString("s_os", s.Os);
            var fan = RearFan(s);
            Put(e, "s_fan", fan?.Rpm);
            e.PutString("s_fan_name", fan?.Name ?? "");
            e.PutString("s_profs", string.Join("\u001f", s.Profiles));
            e.PutBoolean("s_alert", s.SafetyActive || s.Fans.Any(f => f.Alert));
            e.PutBoolean("s_paused", s.Paused);
            if (Channel != "") e.PutString("s_chan", Channel);
            e.PutLong("s_okat", now);
            if (!string.IsNullOrEmpty(s.Name)) e.PutString("name", s.Name);
            if (s.Shutdown is { } sd)
            {
                e.PutLong("sd_seen", now);
                e.PutString("s_sd_kind", sd.Kind);
                e.PutString("s_sd_text", sd.Text);
                e.PutString("s_sd_action", sd.Action);
                e.PutLong("s_sd_until", sd.SecondsLeft is int left ? now + left * 1000L : 0);
            }
            else e.Remove("s_sd_kind")!.Remove("s_sd_text")!.Remove("s_sd_action")!.Remove("s_sd_until");
        }
        else e.Remove("s_sd_kind")!.Remove("s_sd_text")!.Remove("s_sd_action")!.Remove("s_sd_until");
        e.Commit();
        return Load(ctx);
    }

    /// <summary>O exaustor traseiro: o ventilador de exaustão com "tras"/"rear" no nome; senão o primeiro de exaustão com leitura.</summary>
    internal static FanDto? RearFan(StatusDto s)
    {
        var fans = s.Fans.Where(f => f.Rpm != null && !f.IsGpu).ToList();
        bool Exh(FanDto f) => f.Role == "exhaust" || f.Name.Contains("exaust", StringComparison.OrdinalIgnoreCase) || f.Name.Contains("rear", StringComparison.OrdinalIgnoreCase);
        return fans.FirstOrDefault(f => Exh(f) && (f.Name.Contains("tras", StringComparison.OrdinalIgnoreCase) || f.Name.Contains("rear", StringComparison.OrdinalIgnoreCase)))
            ?? fans.FirstOrDefault(Exh) ?? fans.FirstOrDefault();
    }

    static void Put(ISharedPreferencesEditor e, string key, float? v)
    {
        if (v is float f) e.PutFloat(key, f); else e.Remove(key);
    }

    /// <summary>Lê o PC uma vez (com tempo curto), guarda e avisa o bloco e a complicação.</summary>
    public static async Task<(StatusDto? Status, bool Unauthorized)> RefreshAsync(Context ctx, int timeoutMs = 6000)
    {
        if (Link(ctx) is not { } link) return (null, false);
        StatusDto? s = null;
        bool unauth = false;
        try
        {
            var t = link.GetAsync("/api/status");
            if (await Task.WhenAny(t, Task.Delay(timeoutMs + 10000)) == t) s = As<StatusDto>(await t);
        }
        catch (UnauthorizedLinkException) { unauth = true; }
        catch { }
        if (!unauth)
        {
            Save(ctx, s);
            NotifyViews(ctx);
        }
        return (s, unauth);
    }

    static string? _lastViewKey;
    static long _lastViewAt, _lastTileAt;
    static bool _tilePending;
    const long TileMinGapMs = 1500, TileLiveGapMs = 400;

    /// <summary>Bloco à vista na tela: leitura a cada 1,5 s, redesenho quase sem espera e Wi‑Fi direto se o celular passar de 2 s.</summary>
    public static volatile bool TileLive;

    /// <summary>
    /// Avisa o bloco e a complicação de que há leitura nova. O bloco é redesenhado a cada leitura (no mínimo 1,5 s
    /// entre um pedido e outro, para não saturar o renderizador do relógio; se vier outra leitura no intervalo,
    /// um único pedido fica agendado para o fim dele, então a última leitura nunca se perde). A complicação só
    /// quando algo que ela mostra mudou (ou a cada 5 min). force = redesenhar já (depois de um toque no bloco).
    /// </summary>
    public static void NotifyViews(Context ctx, bool force = false)
    {
        var s = Load(ctx);
        string key = $"{Paired(ctx)}|{s.Online}|{s.Cpu:0}|{s.Gpu:0}|{s.Profile}|{s.Alert}|{s.Paused}|{s.ShutdownKind}|{s.ShutdownUntil / 60_000}|{s.Os}|{s.Fan / 50:0}";
        long now = Java.Lang.JavaSystem.CurrentTimeMillis();
        if (force || key != _lastViewKey || now - _lastViewAt >= 300_000)
        {
            _lastViewKey = key;
            _lastViewAt = now;
            try { PcComplicationBase.RequestAll(ctx); } catch { }
            try { PcPowerTileService.RequestUpdate(ctx); } catch { }
        }
        RequestTile(ctx, force);
    }

    static void RequestTile(Context ctx, bool force)
    {
        long wait;
        lock (typeof(PcStore))
        {
            long now = Java.Lang.JavaSystem.CurrentTimeMillis();
            wait = force ? 0 : (TileLive ? TileLiveGapMs : TileMinGapMs) - (now - _lastTileAt);
            if (wait <= 0) _lastTileAt = now;
            else if (_tilePending) return;
            else _tilePending = true;
        }
        if (wait <= 0) { try { PcTileService.RequestUpdate(ctx); } catch { } return; }
        var app = ctx.ApplicationContext ?? ctx;
        new Handler(Looper.MainLooper!).PostDelayed(() =>
        {
            lock (typeof(PcStore)) { _tilePending = false; _lastTileAt = Java.Lang.JavaSystem.CurrentTimeMillis(); }
            try { PcTileService.RequestUpdate(app); } catch { }
        }, wait);
    }

    /// <summary>Texto curto do desligamento: "Desliga em 12:30", "Desliga às 23:00", "Desliga ao fim do download".</summary>
    public static string? ShutdownLine(Snapshot s)
    {
        if (s.ShutdownKind == null) return null;
        string verb = s.ShutdownKind == "pending" && s.ShutdownAction == "restart" ? "Reinicia" : "Desliga";
        if (s.ShutdownLeft is int left) return $"{verb} em {Clock(left)}";
        return string.IsNullOrEmpty(s.ShutdownText) ? verb + " em breve" : s.ShutdownText;
    }

    /// <summary>
    /// Desligar com contagem: t15, t30, t60 (timer), plus15 (mais 15 min) ou cancel (cancela o aviso de 30 s,
    /// o timer ou o "desligar ao fim do download"). O horário de todo dia (schedule) só muda no PC ou no celular.
    /// </summary>
    public static async Task ShutdownAsync(Context ctx, string what)
    {
        if (Link(ctx) is not { } link) throw new InvalidOperationException("Relógio não pareado");
        var sd = Load(ctx);
        string path = "/api/power/schedule";
        object body;
        switch (what)
        {
            case "t15": body = new { timerMinutes = 15 }; break;
            case "t30": body = new { timerMinutes = 30 }; break;
            case "t60": body = new { timerMinutes = 60 }; break;
            case "plus15":
                int left = sd.ShutdownKind == "timer" && sd.ShutdownLeft is int l ? (l + 59) / 60 : 0;
                body = new { timerMinutes = Math.Clamp(left + 15, 1, 1440) };
                break;
            case "cancel":
                if (sd.ShutdownKind == "pending") { path = "/api/power"; body = new { action = "cancel" }; }
                else if (sd.ShutdownKind == "download") body = new { afterIdleNetwork = false };
                else body = new { timerMinutes = (int?)null };
                break;
            default: return;
        }
        await link.PostAsync(path, body);
    }

    // ---------- Perfil por tempo (aba Perfis) ----------

    /// <summary>Marca a volta ao perfil de antes depois de `minutes`. Se já havia uma volta marcada, mantém o perfil original.</summary>
    public static void SetProfileTimer(Context ctx, string prevName, string newName, int minutes)
    {
        var p = P(ctx);
        string prev = p.GetString("pt_prev", null) ?? prevName;
        if (prev == newName) { ClearProfileTimer(ctx); return; }
        p.Edit()!.PutString("pt_prev", prev)!.PutLong("pt_at", Java.Lang.JavaSystem.CurrentTimeMillis() + minutes * 60_000L)!.Apply();
    }

    public static void ClearProfileTimer(Context ctx) => P(ctx).Edit()!.Remove("pt_prev")!.Remove("pt_at")!.Apply();

    static int _reverting;

    /// <summary>Se a hora de voltar ao perfil de antes chegou, volta (BIOS (auto) = pausa o controle do programa). Chamado a cada leitura.</summary>
    public static async Task RevertProfileIfDueAsync(Context ctx)
    {
        var p = P(ctx);
        long at = p.GetLong("pt_at", 0);
        string? prev = p.GetString("pt_prev", null);
        if (at == 0 || prev == null || Java.Lang.JavaSystem.CurrentTimeMillis() < at) return;
        if (Interlocked.Exchange(ref _reverting, 1) == 1) return;
        try
        {
            if (Link(ctx) is not { } link) return;
            if (prev.StartsWith("BIOS", StringComparison.OrdinalIgnoreCase)) await link.PostAsync("/api/pause", new { paused = true });
            else
            {
                if (Load(ctx).Paused) await link.PostAsync("/api/pause", new { paused = false });
                await link.PostAsync("/api/profile", new { name = prev });
            }
            ClearProfileTimer(ctx);
            await RefreshAsync(ctx, 5000);
            NotifyViews(ctx, force: true);
        }
        catch { }
        finally { Interlocked.Exchange(ref _reverting, 0); }
    }

    /// <summary>Próximo perfil de ventoinha (pula o da BIOS), como a coroa e o bloco pedem.</summary>
    /// <summary>Perfis do PC como o relógio lista: BIOS (auto) primeiro e depois os outros (guardados na última leitura).</summary>
    public static List<string> ProfileNames(Context ctx)
    {
        var raw = P(ctx).GetString("s_profs", "") ?? "";
        var l = new List<string> { "BIOS (auto)" };
        l.AddRange(raw.Split('\u001f', StringSplitOptions.RemoveEmptyEntries).Where(n => !n.StartsWith("BIOS", StringComparison.OrdinalIgnoreCase)));
        return l;
    }

    /// <summary>Ativa um perfil (BIOS (auto) = pausa o controle do programa). Devolve o status novo.</summary>
    public static async Task<StatusDto> ApplyProfileAsync(Context ctx, string name)
    {
        if (Link(ctx) is not { } link) throw new InvalidOperationException("Relógio não pareado");
        if (name.StartsWith("BIOS", StringComparison.OrdinalIgnoreCase)) return As<StatusDto>(await link.PostAsync("/api/pause", new { paused = true }));
        if (Load(ctx).Paused) await link.PostAsync("/api/pause", new { paused = false });
        return As<StatusDto>(await link.PostAsync("/api/profile", new { name }));
    }

    /// <summary>Perfil anterior (dir -1) ou próximo (dir +1) da lista do relógio; devolve o nome escolhido.</summary>
    public static async Task<string> StepProfileAsync(Context ctx, int dir)
    {
        var names = ProfileNames(ctx);
        var s = Load(ctx);
        int cur = s.Paused ? 0 : Math.Max(0, names.IndexOf(s.Profile));
        string next = names[((cur + dir) % names.Count + names.Count) % names.Count];
        Save(ctx, await ApplyProfileAsync(ctx, next));
        return next;
    }

    /// <summary>"Executar ações de energia sem o aviso de 30 s" (PC 3.27+): lido do PC e guardado.</summary>
    public static bool SkipTimer(Context ctx) => P(ctx).GetBoolean("skip_timer", false);

    public static async Task SetSkipTimerAsync(Context ctx, bool on)
    {
        if (Link(ctx) is not { } link) throw new InvalidOperationException("Relógio não pareado");
        await link.PostAsync("/api/power/schedule", new { skipTimer = on });
        P(ctx).Edit()!.PutBoolean("skip_timer", on)!.Apply();
    }

    public static async Task NextProfileAsync(Context ctx)
    {
        if (Link(ctx) is not { } link) throw new InvalidOperationException("Relógio não pareado");
        await link.PostAsync("/api/profile/next", new { });
    }

    public static string Clock(int sec) => sec >= 3600 ? $"{sec / 3600}h{sec % 3600 / 60:00}" : $"{sec / 60}:{sec % 60:00}";

    // ---------- Wi‑Fi do relógio ----------

    static ConnectivityManager? _cm;
    static NetCallback? _net;
    static int _users;
    static Action? _onWifi;
    static TaskCompletionSource<bool> _wifiUp = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Pega o Wi‑Fi e espera ele ficar pronto (até maxMs). Chame ReleaseWifi() depois.</summary>
    public static async Task<bool> WifiReadyAsync(Context ctx, int maxMs = 3000)
    {
        UseWifi(ctx);
        var t = _wifiUp.Task;
        return await Task.WhenAny(t, Task.Delay(maxMs)) == t;
    }

    /// <summary>
    /// O relógio normalmente sai para a internet pelo celular (Bluetooth), que não alcança o PC na rede de casa
    /// nem manda o pacote de ligar. Pede o Wi‑Fi do próprio relógio e prende o app nele enquanto alguém usa.
    /// </summary>
    public static void UseWifi(Context ctx, Action? onAvailable = null)
    {
        lock (typeof(PcStore))
        {
            if (onAvailable != null) _onWifi = onAvailable;
            if (_users++ > 0) return;
            try
            {
                _cm = (ConnectivityManager?)ctx.ApplicationContext!.GetSystemService(Context.ConnectivityService);
                if (_cm == null) return;
                _net = new NetCallback();
                var req = new NetworkRequest.Builder().AddTransportType(TransportType.Wifi)!.Build();
                _cm.RequestNetwork(req!, _net);
            }
            catch { }
        }
    }

    public static void ReleaseWifi(Action? onAvailable = null)
    {
        lock (typeof(PcStore))
        {
            if (onAvailable != null && _onWifi == onAvailable) _onWifi = null;
            if (_users == 0 || --_users > 0) return;
            try
            {
                if (_cm != null && _net != null) { _cm.UnregisterNetworkCallback(_net); _cm.BindProcessToNetwork(null); }
            }
            catch { }
            _net = null;
            WifiNet = null;
            if (_wifiUp.Task.IsCompleted) _wifiUp = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }

    // ---------- Rede móvel do relógio (eSIM) para o Tailscale ----------

    static ConnectivityManager.NetworkCallback? _cell;
    static long _cellAt;
    static TaskCompletionSource<bool> _cellUp = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>
    /// Fora de casa o relógio só sai pela rede móvel se alguém pedir: pede o 4G/LTE (sem prender o app nele, para o
    /// Tailscale continuar no caminho) e o mantém por 15 s depois do último uso, para as leituras seguidas não ligarem
    /// e desligarem o rádio. Espera até maxMs; sem rede móvel, segue com a rede que houver.
    /// </summary>
    public static async Task<bool> CellularReadyAsync(Context ctx, int maxMs = 2500)
    {
        Task<bool> up;
        lock (typeof(PcStore))
        {
            _cellAt = Java.Lang.JavaSystem.CurrentTimeMillis();
            up = _cellUp.Task;
            if (_cell == null)
            {
                try
                {
                    var cm = (ConnectivityManager?)ctx.ApplicationContext!.GetSystemService(Context.ConnectivityService);
                    if (cm == null) return false;
                    _cell = new CellCallback();
                    var req = new NetworkRequest.Builder().AddTransportType(TransportType.Cellular)!.AddCapability(NetCapability.Internet)!.Build();
                    cm.RequestNetwork(req!, _cell);
                    _ = Task.Run(async () =>
                    {
                        while (Java.Lang.JavaSystem.CurrentTimeMillis() - _cellAt < 15_000) await Task.Delay(3000);
                        lock (typeof(PcStore))
                        {
                            try { cm.UnregisterNetworkCallback(_cell); } catch { }
                            _cell = null;
                            if (_cellUp.Task.IsCompleted) _cellUp = new(TaskCreationOptions.RunContinuationsAsynchronously);
                        }
                    });
                }
                catch { _cell = null; return false; }
            }
        }
        return await Task.WhenAny(up, Task.Delay(maxMs)) == up;
    }

    sealed class CellCallback : ConnectivityManager.NetworkCallback
    {
        public override void OnAvailable(Network network) => _cellUp.TrySetResult(true);
        public override void OnLost(Network network) { if (_cellUp.Task.IsCompleted) _cellUp = new(TaskCreationOptions.RunContinuationsAsynchronously); }
    }

    sealed class NetCallback : ConnectivityManager.NetworkCallback
    {
        public override void OnAvailable(Network network)
        {
            try { _cm?.BindProcessToNetwork(network); WifiNet = network; } catch { }
            _wifiUp.TrySetResult(true);
            _onWifi?.Invoke();
        }

        public override void OnLost(Network network)
        {
            if (_wifiUp.Task.IsCompleted) _wifiUp = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }
}
