using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

namespace ControleVentoinhasMobile.Services;

public enum LinkState { Connecting, Online, Offline, Unauthorized }

/// <summary>
/// Mantém o status do PC atualizado: WebSocket (/ws) com envio a cada leitura;
/// se o WebSocket falhar, cai para consulta HTTP a cada 2 s e tenta o WebSocket de novo.
/// Comandos vão por HTTP para receber a resposta (e o erro) na hora.
/// </summary>
public sealed class LiveService
{
    public static LiveService Instance { get; } = new();

    public ApiClient? Api { get; private set; }
    public StatusDto? Status { get; private set; }
    public LinkState State { get; private set; } = LinkState.Connecting;
    public string? LastError { get; private set; }
    public DateTime LastUpdate { get; private set; }

    public event Action? Changed;

    CancellationTokenSource? _cts;
    bool _lastAlert;
    ClientWebSocket? _ws;
    bool _fast;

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
        SetState(LinkState.Connecting);
        _ = Task.Run(() => LoopAsync(ct));
    }

    public bool Running => _cts != null;

    public void Stop()
    {
        _cts?.Cancel();
        _cts = null;
    }

    async Task LoopAsync(CancellationToken ct)
    {
        var api = Api!;
        int wsFailures = 0;
        while (!ct.IsCancellationRequested)
        {
            // 1) WebSocket
            if (wsFailures < 3 || wsFailures % 5 == 0)
            {
                var result = await RunWebSocketAsync(api, ct);
                if (result == HttpStatusCode.Unauthorized) { SetState(LinkState.Unauthorized); return; }
                wsFailures = result == HttpStatusCode.OK ? 0 : wsFailures + 1;
                if (ct.IsCancellationRequested) return;
            }
            else wsFailures++;

            // 2) HTTP (plano B)
            try
            {
                Publish(await api.GetStatusAsync(ct));
            }
            catch (ApiException ex) when (ex.Unauthorized) { SetState(LinkState.Unauthorized); return; }
            catch (OperationCanceledException) { return; }
            catch (Exception ex)
            {
                LastError = ex.Message;
                SetState(LinkState.Offline);
            }
            try { await Task.Delay(2000, ct); } catch { return; }
        }
    }

    /// <returns>OK se recebeu dados antes de cair; Unauthorized se o token foi recusado; null em outras falhas.</returns>
    async Task<HttpStatusCode?> RunWebSocketAsync(ApiClient api, CancellationToken ct)
    {
        using var ws = new ClientWebSocket();
        ws.Options.CollectHttpResponseDetails = true;
        ws.Options.KeepAliveInterval = TimeSpan.FromSeconds(15);
        if (!string.IsNullOrEmpty(api.Token)) ws.Options.SetRequestHeader("X-Token", api.Token);
        bool gotData = false;
        try
        {
            using (var connectCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                connectCts.CancelAfter(TimeSpan.FromSeconds(6));
                await ws.ConnectAsync(api.WebSocketUri, connectCts.Token);
            }
            _ws = ws;
            if (RateMs != 1000) await SendRateAsync();
            var buffer = new byte[64 * 1024];
            using var ms = new MemoryStream();
            while (ws.State == WebSocketState.Open && !ct.IsCancellationRequested)
            {
                // Sem dados por 8 s = conexão morta
                using var recvCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                recvCts.CancelAfter(TimeSpan.FromSeconds(_bg ? 15 : 8));
                var r = await ws.ReceiveAsync(buffer, recvCts.Token);
                if (r.MessageType == WebSocketMessageType.Close) break;
                ms.Write(buffer, 0, r.Count);
                if (!r.EndOfMessage) continue;
                var text = Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length);
                ms.SetLength(0);
                if (HandleMessage(text)) gotData = true;
            }
        }
        catch (Exception) when (ws.HttpStatusCode == HttpStatusCode.Unauthorized)
        {
            return HttpStatusCode.Unauthorized;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            LastError = ex.Message;
        }
        catch { }
        _ws = null;
        try
        {
            if (ws.State == WebSocketState.Open)
                await ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);
        }
        catch { }
        return gotData ? HttpStatusCode.OK : null;
    }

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

    void SetState(LinkState st, bool force = false)
    {
        if (st != LinkState.Online) AlertMonitor.OnState(st);
        if (State == st && !force) return;
        State = st;
        MainThread.BeginInvokeOnMainThread(() => Changed?.Invoke());
        if (st == LinkState.Unauthorized)
            MainThread.BeginInvokeOnMainThread(() => App.ShowPairing("O PC não reconhece mais este celular. Pareie de novo."));
    }

    // ---------- Comandos ----------

    public Task SetProfileAsync(string name) => RunAsync(a => a.SetProfileAsync(name));
    public Task NextProfileAsync() => RunAsync(a => a.NextProfileAsync());
    public Task SetPauseAsync(bool paused) => RunAsync(a => a.SetPauseAsync(paused));
    public Task SetFanModeAsync(string id, string mode, float? percent) => RunAsync(a => a.SetFanModeAsync(id, mode, percent));

    async Task RunAsync(Func<ApiClient, Task<StatusDto>> call)
    {
        if (Api == null) throw new ApiException(null, "Nenhum PC conectado.");
        try { Publish(await call(Api)); }
        catch (ApiException ex) when (ex.Unauthorized) { SetState(LinkState.Unauthorized); throw; }
    }

    public async Task RefreshAsync()
    {
        if (Api == null) return;
        try { Publish(await Api.GetStatusAsync()); }
        catch (ApiException ex) when (ex.Unauthorized) { SetState(LinkState.Unauthorized); }
        catch (Exception ex) { LastError = ex.Message; SetState(LinkState.Offline, force: true); }
    }
}
