using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

namespace ControleVentoinhasMobile.Services;

public enum LinkState { Connecting, Online, Offline, Unauthorized }

/// <summary>
/// Mantém o status do PC atualizado: WebSocket (/ws) com envio a cada leitura; se o WebSocket não abrir com o PC
/// respondendo, cai para consulta HTTP a cada 2 s e tenta o WebSocket de novo.
/// Se o PC não responder, procura sozinho na rede: o mesmo PC num IP novo, ou o outro sistema dele (Windows e
/// Linux no mesmo PC têm pareamentos separados) e troca sem pedir o código. Entre as tentativas espera
/// 1, 2, 3, 5, 8 e depois 10 s (em segundo plano até 30 s), e tenta na hora quando o Wi‑Fi volta.
/// Comandos vão por HTTP para receber a resposta (e o erro) na hora.
/// </summary>
public sealed class LiveService
{
    public static LiveService Instance { get; } = new();

    public ApiClient? Api { get; private set; }
    public StatusDto? Status { get; private set; }
    public LinkState State { get; private set; } = LinkState.Connecting;
    /// <summary>Por que não está conectado (texto para a tela, sem erro técnico).</summary>
    public string? LastError { get; private set; }
    public DateTime LastUpdate { get; private set; }
    /// <summary>Procurando o PC na rede agora.</summary>
    public bool Searching { get; private set; }
    /// <summary>PC que respondeu na rede mas que este celular ainda não pareou (ex.: o outro sistema do PC num IP diferente).</summary>
    public FoundPc? Unpaired { get; private set; }
    /// <summary>Com quem parear quando o PC recusou este celular (pode ser o outro sistema do PC no mesmo endereço).</summary>
    public (string Host, int Port, string Name)? PairTarget { get; private set; }

    public event Action? Changed;
    /// <summary>Trocou sozinho de PC ou de sistema (texto curto para avisar).</summary>
    public event Action<string>? Switched;

    CancellationTokenSource? _cts;
    bool _lastAlert;
    ClientWebSocket? _ws;
    bool _fast;
    volatile TaskCompletionSource? _wake;

    LiveService()
    {
        // Wi‑Fi voltou (ou mudou): tenta na hora, sem esperar a próxima rodada
        try { Connectivity.Current.ConnectivityChanged += (_, _) => RetryNow(); } catch { }
#if ANDROID
        LanNetwork.Changed += RetryNow;
#endif
    }

    /// <summary>Modo jogo: pede ao PC atualizações a cada 0,25 s (se o PC ler nesse ritmo).</summary>
    public bool FastUpdates
    {
        get => _fast;
        set
        {
            if (_fast == value) return;
            _fast = value;
            _ = SendRateAsync();
        }
    }

    bool _bg;

    /// <summary>
    /// App em segundo plano só com os alertas: 1 leitura a cada 5 s basta (o rádio Wi‑Fi dorme entre
    /// elas e a bateria agradece). Volta a 1 por segundo ao abrir o app.
    /// </summary>
    public bool Background
    {
        get => _bg;
        set
        {
            if (_bg == value) return;
            _bg = value;
            _ = SendRateAsync();
            if (!value) RetryNow();
        }
    }

    int RateMs => _fast ? 250 : _bg ? 5000 : 1000;

    async Task SendRateAsync()
    {
        var ws = _ws;
        if (ws?.State != WebSocketState.Open) return;
        try
        {
            var msg = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { type = "setRate", ms = RateMs }));
            await ws.SendAsync(msg, WebSocketMessageType.Text, true, CancellationToken.None);
        }
        catch { }
    }

    public async Task StartAsync()
    {
        Stop();
        if (!ConnectionStore.HasPc) return;
        // Abre na hora: mostra as últimas leituras salvas (as mesmas do widget) enquanto conecta
        if (Status == null)
        {
            var (saved, when) = WidgetBridge.Load();
            if (saved != null && (DateTime.Now - when).TotalHours < 12)
            {
                Status = saved;
                LastUpdate = when;
                MainThread.BeginInvokeOnMainThread(() => Changed?.Invoke());
            }
        }
        Api = new ApiClient(ConnectionStore.Host, ConnectionStore.Port, await ConnectionStore.GetTokenAsync());
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        Unpaired = null;
        PairTarget = null;
        SetState(LinkState.Connecting);
        _ = Task.Run(() => LoopAsync(ct));
    }

    public bool Running => _cts != null;

    public void Stop()
    {
        _cts?.Cancel();
        _cts = null;
        RetryNow();
    }

    /// <summary>Tenta de novo agora (botão "Tentar agora", Wi‑Fi voltou, app voltou para a tela).</summary>
    public void RetryNow() => _wake?.TrySetResult();

    enum WsEnd { GotData, Unauthorized, Offline, Failed }

    async Task LoopAsync(CancellationToken ct)
    {
        int wsFailures = 0;   // o PC respondeu, mas o WebSocket não abriu: plano B por HTTP
        int offline = 0;      // rodadas seguidas sem resposta do PC
        while (!ct.IsCancellationRequested)
        {
            var api = Api!;
            bool reached = false;

            // 1) WebSocket (o normal: o PC manda cada leitura)
            if (wsFailures < 3 || wsFailures % 5 == 0)
            {
                var (end, id, os) = await RunWebSocketAsync(api, ct);
                if (ct.IsCancellationRequested) return;
                switch (end)
                {
                    case WsEnd.Unauthorized:
                        if (await OnRefusedAsync(api, id, os, ct)) { wsFailures = 0; offline = 0; continue; }
                        return;
                    case WsEnd.GotData:
                        // Funcionou e caiu (PC reiniciando, Wi‑Fi oscilou): reconecta logo
                        wsFailures = 0; offline = 0;
                        await WaitAsync(TimeSpan.FromMilliseconds(400), ct);
                        continue;
                    case WsEnd.Failed:
                        wsFailures++; reached = true;
                        break;
                }
            }
            else { wsFailures++; reached = true; }

            // 2) HTTP (plano B, quando o WebSocket não abre mas o PC responde)
            if (reached)
            {
                try
                {
                    var s = await api.GetStatusAsync(ct);
                    Publish(s);
                    await OnConnectedAsync(api, api.ServerId, api.ServerOs);
                    offline = 0;
                    await WaitAsync(TimeSpan.FromSeconds(2), ct);
                    continue;
                }
                catch (ApiException ex) when (ex.Unauthorized)
                {
                    if (await OnRefusedAsync(api, ex.ServerId, ex.ServerOs, ct)) { wsFailures = 0; offline = 0; continue; }
                    return;
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
                catch (ApiException ex) { LastError = ex.Message; }
                catch (Exception ex) { LastError = ApiClient.NetMessage(ApiClient.Classify(ex)); }
            }

            // 3) O PC não respondeu: procura o mesmo PC em outro IP, ou o outro sistema dele (Windows/Linux)
            offline++;
            if (!PhoneOnLan())
                LastError = "O celular não está no Wi‑Fi. Conecte no Wi‑Fi de casa (o mesmo do PC) e o app reconecta sozinho.";
            SetState(LinkState.Offline, force: true);
            if (PhoneOnLan() && await TryFindAsync(ct)) { wsFailures = 0; offline = 0; continue; }
            if (ct.IsCancellationRequested) return;
            await WaitAsync(Backoff(offline), ct);
        }
    }

    TimeSpan Backoff(int n) => _bg
        ? TimeSpan.FromSeconds(Math.Min(30, 5 * n))
        : TimeSpan.FromSeconds(n switch { <= 1 => 1, 2 => 2, 3 => 3, 4 => 5, 5 => 8, _ => 10 });

    async Task WaitAsync(TimeSpan delay, CancellationToken ct)
    {
        var wake = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _wake = wake;
        try { await Task.WhenAny(Task.Delay(delay, ct), wake.Task); }
        catch { }
        finally { if (_wake == wake) _wake = null; }
    }

    static bool PhoneOnLan()
    {
        try
        {
            var p = Connectivity.Current.ConnectionProfiles;
            return p.Contains(ConnectionProfile.WiFi) || p.Contains(ConnectionProfile.Ethernet)
                   // Sem saber (alguns aparelhos não informam): deixa tentar
                   || Connectivity.Current.NetworkAccess == NetworkAccess.Unknown;
        }
        catch { return true; }
    }

    /// <returns>Como terminou e quem respondeu (identidade e sistema, cabeçalhos X-CV-Id/X-CV-Os).</returns>
    async Task<(WsEnd End, string? Id, string? Os)> RunWebSocketAsync(ApiClient api, CancellationToken ct)
    {
        using var ws = new ClientWebSocket();
        ws.Options.CollectHttpResponseDetails = true;
        ws.Options.KeepAliveInterval = TimeSpan.FromSeconds(15);
        if (!string.IsNullOrEmpty(api.Token)) ws.Options.SetRequestHeader("X-Token", api.Token);
        bool gotData = false;
        string? id = null, os = null;
        var end = WsEnd.Failed;
        try
        {
            using (var connectCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                connectCts.CancelAfter(TimeSpan.FromSeconds(6));
                await ws.ConnectAsync(api.WebSocketUri, connectCts.Token);
            }
            (id, os) = ServerOf(ws);
            api.Accepted(id, os);
            _ws = ws;
            if (RateMs != 1000) await SendRateAsync();
            var buffer = new byte[64 * 1024];
            using var ms = new MemoryStream();
            while (ws.State == WebSocketState.Open && !ct.IsCancellationRequested)
            {
                // Sem dados por 3 leituras do PC (no mínimo 8 s) = conexão morta
                using var recvCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                int every = Math.Max(RateMs, Status?.IntervalMs ?? 1000);
                recvCts.CancelAfter(TimeSpan.FromMilliseconds(Math.Max(_bg ? 15000 : 8000, 3 * every + 2000)));
                var r = await ws.ReceiveAsync(buffer, recvCts.Token);
                if (r.MessageType == WebSocketMessageType.Close) break;
                ms.Write(buffer, 0, r.Count);
                if (!r.EndOfMessage) continue;
                var text = Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length);
                ms.SetLength(0);
                if (HandleMessage(text) && !gotData)
                {
                    gotData = true;
                    await OnConnectedAsync(api, id, os);
                }
            }
        }
        catch (Exception) when (ws.HttpStatusCode == HttpStatusCode.Unauthorized)
        {
            (id, os) = ServerOf(ws);
            end = WsEnd.Unauthorized;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && !gotData)
        {
            // Nenhuma resposta HTTP = o PC não atendeu (desligado, outro IP, outro Wi‑Fi)
            if (ws.HttpStatusCode == 0)
            {
                end = WsEnd.Offline;
                LastError = ApiClient.NetMessage(ApiClient.Classify(ex));
            }
        }
        catch { }
        _ws = null;
        try
        {
            if (ws.State == WebSocketState.Open)
                await ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);
        }
        catch { }
        return (gotData ? WsEnd.GotData : end, id, os);
    }

    static (string? Id, string? Os) ServerOf(ClientWebSocket ws)
    {
        try
        {
            if (ws.HttpResponseHeaders is not { } h) return (null, null);
            string? Get(string name) => h.FirstOrDefault(kv => string.Equals(kv.Key, name, StringComparison.OrdinalIgnoreCase))
                .Value?.FirstOrDefault() is { Length: > 0 and <= 64 } v ? v : null;
            return (Get("X-CV-Id"), Get("X-CV-Os"));
        }
        catch { return (null, null); }
    }

    // ---------- Achar o PC / trocar de sistema ----------

    /// <summary>Conectou e o PC aceitou o token: guarda a identidade dele (pareamento antigo passa a valer por ela).</summary>
    async Task OnConnectedAsync(ApiClient api, string? id, string? os)
    {
        Unpaired = null;
        PairTarget = null;
        if (id == null) return;
        try
        {
            if (ConnectionStore.CurrentId == null && api.Host == ConnectionStore.Host && api.Port == ConnectionStore.Port)
                await ConnectionStore.AttachIdAsync(api.Host, api.Port, id, os, api.Token);
            await TidyLegacyAsync(api, id);
        }
        catch { }
        // Windows + Linux no mesmo PC: leva o gasto de energia de um sistema para o outro (no máximo a cada 5 min)
        _ = Task.Run(() => EnergySync.RunAsync(api, id));
    }

    /// <summary>
    /// Sobrou um pareamento antigo (sem identidade) neste endereço: se este mesmo sistema aceita o token dele,
    /// é repetido e sai da lista; se recusa, deve ser do outro sistema do PC e fica guardado para ele.
    /// </summary>
    async Task TidyLegacyAsync(ApiClient api, string id)
    {
        var legacy = ConnectionStore.SavedPcs().FirstOrDefault(p => p.Id == null && p.Host == api.Host && p.Port == api.Port && !ConnectionStore.IsCurrent(p));
        if (legacy == null) return;
        var token = await ConnectionStore.TokenForAsync(legacy);
        if (token == null) { ConnectionStore.Remove(legacy); return; }
        var probe = new ApiClient(api.Host, api.Port, token);
        try
        {
            await probe.GetStatusAsync();
            if (probe.ServerId == id) ConnectionStore.Remove(legacy);
        }
        catch { }
    }

    /// <summary>O PC recusou o token. Se for o outro sistema do PC (ou outro PC) já pareado, troca sozinho.</summary>
    async Task<bool> OnRefusedAsync(ApiClient api, string? serverId, string? serverOs, CancellationToken ct)
    {
        PcInfo? info = null;
        try { info = await api.GetInfoAsync(ct); } catch { }
        serverId ??= info?.Id;
        serverOs ??= info?.Os;
        string? curId = ConnectionStore.CurrentId;
        if (serverId != null && serverId != curId)
        {
            // O outro sistema (ou outro PC) neste endereço, já pareado: usa o pareamento dele
            if (ConnectionStore.FindById(serverId) is { } other && await TryUseAsync(other, api.Host, api.Port, info, ct)) return true;
            // Pareamento antigo (sem identidade) deste endereço que não é o atual: pode ser dele
            foreach (var legacy in ConnectionStore.SavedPcs().Where(p => p.Id == null && !ConnectionStore.IsCurrent(p) && p.Host == api.Host && p.Port == api.Port))
                if (await TryUseAsync(legacy, api.Host, api.Port, info, ct)) return true;
        }
        if (ct.IsCancellationRequested) return false;

        string name = info?.Name is { Length: > 0 } n ? n : ConnectionStore.Name;
        string who = serverOs is { Length: > 0 } o ? $"{name} ({o})" : name;
        LastError = serverId != null && curId != null && serverId != curId
            ? $"Agora quem responde neste endereço é {who}, que ainda não conhece este celular. Pareie uma vez com ele: depois o app troca sozinho entre os sistemas, sem pedir o código."
            : serverId != null && curId == null
                ? $"{who} não reconhece este celular. Se você usa Windows e Linux no mesmo PC, pareie uma vez em cada sistema: depois o app troca sozinho entre eles."
                : "O PC não reconhece mais este celular (o pareamento foi apagado no PC). Pareie de novo com o código ou o QR code.";
        PairTarget = (api.Host, api.Port, name);
        SetState(LinkState.Unauthorized);
        return false;
    }

    /// <summary>Procura os PCs pareados na rede (2,5 s) e passa a usar o primeiro que aceitar o token.</summary>
    async Task<bool> TryFindAsync(CancellationToken ct)
    {
        var paired = ConnectionStore.Paired();
        if (paired.Count == 0) return false;
        Searching = true;
        Raise();
        try
        {
            var found = await PcFinder.FindAsync(paired, TimeSpan.FromSeconds(2.5), ConnectionStore.CurrentKey, true, ct);
            FoundPc? refused = null;
            foreach (var f in found)
            {
                if (ct.IsCancellationRequested) return false;
                if (f.Paired == null || ConnectionStore.FindByKey(f.Paired.Key) is not { } pc) continue;
                if (await TryUseAsync(pc, f.Host, f.Port, f.Info, ct)) return true;
                if (f.Guess) refused ??= f;   // pareamento antigo recusado: é um sistema ainda sem pareamento
            }
            Unpaired = found.FirstOrDefault(f => f.Paired == null) ?? refused;
            if (Unpaired is { } u)
                LastError = $"{ConnectionStore.Title} não responde. Achei {u.Info.Name}{(u.Info.Os is { } os ? $" ({os})" : "")} na rede, ainda sem pareamento com este celular.";
            return false;
        }
        catch { return false; }
        finally
        {
            Searching = false;
            Raise();
        }
    }

    /// <summary>Testa o token deste pareamento em host:port e, se o PC aceitar, passa a usá-lo.</summary>
    async Task<bool> TryUseAsync(SavedPc pc, string host, int port, PcInfo? info, CancellationToken ct)
    {
        var token = await ConnectionStore.TokenForAsync(pc);
        if (token == null) return false;
        var api = new ApiClient(host, port, token);
        StatusDto s;
        try { s = await api.GetStatusAsync(ct); }
        catch { return false; }

        bool other = !ConnectionStore.IsCurrent(pc);
        string? id = api.ServerId ?? (pc.Id == null ? null : info?.Id);
        string? os = api.ServerOs ?? info?.Os ?? pc.Os;
        if (pc.Id == null && id != null)
        {
            // Pareamento antigo aceito: passa a valer pela identidade
            await ConnectionStore.AttachIdAsync(pc.Host, pc.Port, id, os, token);
            pc = ConnectionStore.FindById(id) ?? pc;
        }
        if (s.Name.Length > 0) pc.Name = s.Name;
        if (os != null) pc.Os = os;
        await ConnectionStore.SwitchToAsync(pc, host, port);
        Api = api;
        Unpaired = null;
        PairTarget = null;
        Publish(s);
        if (other) Switched?.Invoke($"Conectado a {pc.Title}");
        return true;
    }

    // ---------- Mensagens do PC ----------

    bool HandleMessage(string text)
    {
        try
        {
            using var doc = JsonDocument.Parse(text);
            var root = doc.RootElement;
            string? type = root.TryGetProperty("type", out var t) ? t.GetString() : null;
            if (type == "status" && root.TryGetProperty("data", out var data))
            {
                var s = data.Deserialize<StatusDto>(Json.Options);
                if (s != null) { Publish(s); return true; }
            }
            else if (type == "error" && root.TryGetProperty("message", out var m))
            {
                LastError = m.GetString();
            }
        }
        catch { }
        return false;
    }

    DateTime _seenSaved;

    void Publish(StatusDto s)
    {
        Status = s;
        LastUpdate = DateTime.Now;
        LastError = null;
        bool alert = s.SafetyActive || s.Fans.Any(f => f.Alert);
        if (alert && !_lastAlert && ConnectionStore.VibrateOnAlert)
            MainThread.BeginInvokeOnMainThread(() =>
            {
                try { Vibration.Default.Vibrate(TimeSpan.FromMilliseconds(600)); } catch { }
            });
        _lastAlert = alert;
        if ((DateTime.Now - _seenSaved).TotalMinutes > 5)
        {
            _seenSaved = DateTime.Now;
            try { ConnectionStore.UpdateCurrent(pc => { pc.LastSeen = DateTime.Now; if (s.Name.Length > 0) pc.Name = s.Name; }); } catch { }
        }
        SetState(LinkState.Online, force: true);
        // Luzes do gabinete no desenho: as mesmas cores (e o mesmo passo) das luzes RGB do PC
        var rgb = s.Rgb;
        ControleVentoinhas.CaseLights.Look = rgb == null ? null
            : ControleVentoinhas.RgbLook.From(rgb.Effect, rgb.Color, rgb.Brightness, rgb.Speed, rgb.Temp, rgb.Alert, rgb.Dark);
        if (rgb?.Clock is double clock) ControleVentoinhas.CaseLights.SyncClock(clock);
        WidgetBridge.OnStatus(s);
        ProfileShortcuts.OnStatus(s);
        PerfHistory.Add(s);
        try { AlertMonitor.OnStatus(s); } catch { }
    }

    void Raise() => MainThread.BeginInvokeOnMainThread(() => Changed?.Invoke());

    void SetState(LinkState st, bool force = false)
    {
        if (st != LinkState.Online) AlertMonitor.OnState(st);
        if (State == st && !force) return;
        State = st;
        Raise();
        if (st == LinkState.Unauthorized)
        {
            string reason = LastError ?? "O PC não reconhece mais este celular. Pareie de novo.";
            MainThread.BeginInvokeOnMainThread(() => App.ShowPairing(reason));
        }
    }

    // ---------- Comandos ----------

    public Task SetProfileAsync(string name) => RunAsync(a => a.SetProfileAsync(name));
    public Task NextProfileAsync() => RunAsync(a => a.NextProfileAsync());
    public Task SetPauseAsync(bool paused) => RunAsync(a => a.SetPauseAsync(paused));
    public Task SetFanModeAsync(string id, string mode, float? percent) => RunAsync(a => a.SetFanModeAsync(id, mode, percent));

    async Task RunAsync(Func<ApiClient, Task<StatusDto>> call)
    {
        if (Api is not { } api) throw new ApiException(null, "Nenhum PC conectado.");
        try { Publish(await call(api)); }
        catch (ApiException ex) when (ex.Unauthorized)
        {
            // O PC trocou de sistema neste endereço: usa o pareamento do outro e repete o comando
            if (await OnRefusedAsync(api, ex.ServerId, ex.ServerOs, CancellationToken.None) && Api is { } now && now != api)
            {
                RetryNow();
                Publish(await call(now));
                return;
            }
            throw;
        }
    }

    public async Task RefreshAsync()
    {
        if (Api is not { } api) return;
        try { Publish(await api.GetStatusAsync()); }
        catch (ApiException ex) when (ex.Unauthorized)
        {
            if (await OnRefusedAsync(api, ex.ServerId, ex.ServerOs, CancellationToken.None)) RetryNow();
        }
        catch (ApiException ex) { LastError = ex.Message; SetState(LinkState.Offline, force: true); RetryNow(); }
        catch (Exception ex) { LastError = ApiClient.NetMessage(ApiClient.Classify(ex)); SetState(LinkState.Offline, force: true); RetryNow(); }
    }

    /// <summary>
    /// Para o widget e o atalho rápido (às vezes com o app fechado): chama o PC atual e, se ele não atender ou se for
    /// o outro sistema do PC no mesmo endereço, troca para o pareamento que estiver ligado e tenta mais uma vez.
    /// Tudo em até ~9 s (o Android dá 10 s para o widget).
    /// </summary>
    public static async Task<T> CallAnyAsync<T>(Func<ApiClient, CancellationToken, Task<T>> call)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(9));
        var live = Instance;
        // Com o app aberto usa a mesma conexão; fechado, o PC guardado como atual (o Api antigo pode ser de outro PC)
        var api = live.Running && live.Api is { } running ? running
            : new ApiClient(ConnectionStore.Host, ConnectionStore.Port, await ConnectionStore.GetTokenAsync());
        try { return await call(api, cts.Token); }
        catch (ApiException ex) when (ex.Unauthorized && ex.ServerId is { } id && id != ConnectionStore.CurrentId
                                      && ConnectionStore.FindById(id) is { } other)
        {
            var token = await ConnectionStore.TokenForAsync(other);
            if (token == null) throw;
            var result = await call(new ApiClient(api.Host, api.Port, token), cts.Token);
            await ConnectionStore.SwitchToAsync(other, api.Host, api.Port);
            live.RetryNow();
            return result;
        }
        catch (ApiException ex) when (ex.Offline && !live.Running)
        {
            var found = await PcFinder.FindAsync(ConnectionStore.Paired(), TimeSpan.FromSeconds(2), ConnectionStore.CurrentKey, true, cts.Token);
            foreach (var f in found.Where(f => f.Paired != null && !f.Guess))
            {
                if (ConnectionStore.FindByKey(f.Paired!.Key) is not { } pc || await ConnectionStore.TokenForAsync(pc) is not { } token) continue;
                try
                {
                    var result = await call(new ApiClient(f.Host, f.Port, token), cts.Token);
                    await ConnectionStore.SwitchToAsync(pc, f.Host, f.Port);
                    return result;
                }
                catch (ApiException e2) when (e2.Unauthorized) { }
            }
            throw;
        }
    }
}
