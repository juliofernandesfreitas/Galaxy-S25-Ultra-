using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;

namespace ControleVentoinhasMobile.Services;

/// <summary>Por que o PC não respondeu (None = respondeu, com erro).</summary>
public enum NetFailure { None, Timeout, Refused, Unreachable, Other }

public sealed class ApiException(HttpStatusCode? status, string message) : Exception(message)
{
    public HttpStatusCode? Status { get; } = status;
    public bool Unauthorized => Status == HttpStatusCode.Unauthorized;
    /// <summary>Identidade do sistema que respondeu (cabeçalho X-CV-Id, programa 3.10+). No 401 mostra se é o outro sistema do PC.</summary>
    public string? ServerId { get; init; }
    public string? ServerOs { get; init; }
    public string? ServerPcId { get; init; }
    /// <summary>Falha de rede: o PC não respondeu nada.</summary>
    public NetFailure Failure { get; init; }
    public bool Offline => Failure != NetFailure.None;
}

/// <summary>Cliente HTTP da API do PC.</summary>
public sealed class ApiClient
{
    // Respostas em gzip (programa 3.17+): as consultas das telas gastam bem menos dados móveis fora de casa
    static readonly HttpClient Http = new(new HttpClientHandler { AutomaticDecompression = DecompressionMethods.GZip })
    { Timeout = TimeSpan.FromSeconds(6) };

    public string Host { get; }
    public int Port { get; }
    public string? Token { get; set; }

    public ApiClient(string host, int port, string? token = null)
    {
        Host = host; Port = port; Token = token;
    }

    /// <summary>Identidade do sistema que aceitou o token na última resposta (cabeçalho X-CV-Id; null em PC antigo).</summary>
    public string? ServerId { get; private set; }
    public string? ServerOs { get; private set; }
    /// <summary>Identidade do PC físico (cabeçalho X-CV-Pc, programa 3.27+).</summary>
    public string? ServerPcId { get; private set; }

    /// <summary>O PC aceitou o token por outro caminho (WebSocket): guarda quem ele é.</summary>
    public void Accepted(string? id, string? os)
    {
        if (id == null) return;
        ServerId = id;
        ServerOs = os;
    }

    public string BaseUrl => $"http://{FormatHost(Host)}:{Port}";
    public Uri WebSocketUri => new($"ws://{FormatHost(Host)}:{Port}/ws?token={Uri.EscapeDataString(Token ?? "")}");

    static string FormatHost(string h) => h.Contains(':') && !h.StartsWith('[') ? $"[{h}]" : h;

    public Task<PcInfo> GetInfoAsync(CancellationToken ct = default) =>
        SendAsync<PcInfo>(HttpMethod.Get, "/api/info", null, ct);

    public Task<PairResult> PairAsync(string code, string device, CancellationToken ct = default) =>
        SendAsync<PairResult>(HttpMethod.Post, "/api/pair", new { code, device }, ct);

    public Task<StatusDto> GetStatusAsync(CancellationToken ct = default) =>
        SendAsync<StatusDto>(HttpMethod.Get, "/api/status", null, ct);

    public Task<StatusDto> SetProfileAsync(string name, CancellationToken ct = default) =>
        SendAsync<StatusDto>(HttpMethod.Post, "/api/profile", new { name }, ct);

    /// <summary>Próximo perfil (pula o da BIOS). Em servidor antigo, calcula aqui e usa /api/profile.</summary>
    public async Task<StatusDto> NextProfileAsync(CancellationToken ct = default)
    {
        try { return await SendAsync<StatusDto>(HttpMethod.Post, "/api/profile/next", new { }, ct); }
        catch (ApiException ex) when (ex.Status is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed)
        {
            var s = await GetStatusAsync(ct);
            var list = s.Profiles.Where(p => !p.StartsWith("BIOS", StringComparison.OrdinalIgnoreCase)).ToList();
            if (list.Count == 0) return s;
            int i = list.IndexOf(s.ActiveProfile);
            return await SetProfileAsync(list[(i + 1) % list.Count], ct);
        }
    }

    public Task<StatusDto> SetPauseAsync(bool paused, CancellationToken ct = default) =>
        SendAsync<StatusDto>(HttpMethod.Post, "/api/pause", new { paused }, ct);

    public Task<StatusDto> SetFanModeAsync(string id, string mode, float? manualPercent, CancellationToken ct = default) =>
        SendAsync<StatusDto>(HttpMethod.Post, $"/api/fans/{Uri.EscapeDataString(id)}/mode",
            new { mode, manualPercent = manualPercent is { } p ? MathF.Round(Math.Clamp(p, 0, 100)) : (float?)null }, ct);

    // ---------- Rotas genéricas (tudo do PC, v3.5) ----------

    public static string Id(string id) => Uri.EscapeDataString(id);
    public Task<T> GetAsync<T>(string path, CancellationToken ct = default) => SendAsync<T>(HttpMethod.Get, path, null, ct);
    public Task<T> PostAsync<T>(string path, object? body = null, CancellationToken ct = default) => SendAsync<T>(HttpMethod.Post, path, body ?? new { }, ct);
    public Task<T> PutAsync<T>(string path, object body, CancellationToken ct = default) => SendAsync<T>(HttpMethod.Put, path, body, ct);
    /// <summary>Para rotas que respondem 202/204 sem corpo.</summary>
    public Task PostAsync(string path, object? body = null, CancellationToken ct = default) => SendAsync<Empty>(HttpMethod.Post, path, body ?? new { }, ct);
    public Task DeleteAsync(string path, CancellationToken ct = default) => SendAsync<Empty>(HttpMethod.Delete, path, null, ct);
    public Task<T> DeleteAsync<T>(string path, CancellationToken ct = default) => SendAsync<T>(HttpMethod.Delete, path, null, ct);

    /// <summary>Baixa um arquivo (PDF/CSV da sessão).</summary>
    public async Task<byte[]> GetBytesAsync(string path, CancellationToken ct = default)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, BaseUrl + path);
        if (!string.IsNullOrEmpty(Token)) req.Headers.Add("X-Token", Token);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(60));
        HttpResponseMessage res;
        try { res = await Big.SendAsync(req, cts.Token); }
        catch (Exception) when (!ct.IsCancellationRequested)
        { throw new ApiException(null, "Não foi possível baixar o arquivo do PC."); }
        using (res)
        {
            if (!res.IsSuccessStatusCode)
                throw new ApiException(res.StatusCode, ErrorMessage(res.StatusCode, await res.Content.ReadAsStringAsync(ct)));
            return await res.Content.ReadAsByteArrayAsync(ct);
        }
    }

    /// <summary>Baixa direto para um arquivo, informando o progresso (0 a 1).</summary>
    public async Task DownloadToFileAsync(string path, string file, long expected, Action<double>? progress, CancellationToken ct = default)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, BaseUrl + path);
        if (!string.IsNullOrEmpty(Token)) req.Headers.Add("X-Token", Token);
        HttpResponseMessage res;
        try { res = await Big.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct); }
        catch (Exception) when (!ct.IsCancellationRequested)
        { throw new ApiException(null, "Não foi possível baixar do PC. Estão no mesmo Wi-Fi?"); }
        using (res)
        {
            if (!res.IsSuccessStatusCode)
                throw new ApiException(res.StatusCode, ErrorMessage(res.StatusCode, await res.Content.ReadAsStringAsync(ct)));
            await SaveAsync(res, file, expected, progress, ct);
        }
    }

    /// <summary>Grava a resposta num arquivo, informando o progresso (0 a 1). Usado também para baixar do GitHub.</summary>
    public static async Task SaveAsync(HttpResponseMessage res, string file, long expected, Action<double>? progress, CancellationToken ct)
    {
        long total = res.Content.Headers.ContentLength ?? expected;
        await using var src = await res.Content.ReadAsStreamAsync(ct);
        await using var dst = File.Create(file);
        var buf = new byte[81920];
        long done = 0;
        int n;
        var last = DateTime.MinValue;
        while ((n = await src.ReadAsync(buf, ct)) > 0)
        {
            await dst.WriteAsync(buf.AsMemory(0, n), ct);
            done += n;
            if (total > 0 && (DateTime.UtcNow - last).TotalMilliseconds > 150)
            {
                last = DateTime.UtcNow;
                progress?.Invoke(Math.Min(1, done / (double)total));
            }
        }
        progress?.Invoke(1);
    }

    static readonly HttpClient Big = new() { Timeout = Timeout.InfiniteTimeSpan };

    public sealed class Empty { }

    async Task<T> SendAsync<T>(HttpMethod method, string path, object? body, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(method, BaseUrl + path);
        if (!string.IsNullOrEmpty(Token)) req.Headers.Add("X-Token", Token);
        if (body != null) req.Content = JsonContent.Create(body, options: Json.Options);

        HttpResponseMessage res;
        try { res = await Http.SendAsync(req, ct); }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        { throw new ApiException(null, NetMessage(NetFailure.Timeout)) { Failure = NetFailure.Timeout }; }
        catch (HttpRequestException ex)
        {
            var f = Classify(ex);
            throw new ApiException(null, NetMessage(f)) { Failure = f };
        }

        using (res)
        {
            string? id = Header(res, "X-CV-Id"), os = Header(res, "X-CV-Os"), pcId = Header(res, "X-CV-Pc");
            string text = await res.Content.ReadAsStringAsync(ct);
            if (!res.IsSuccessStatusCode)
                throw new ApiException(res.StatusCode, ErrorMessage(res.StatusCode, text)) { ServerId = id, ServerOs = os, ServerPcId = pcId };
            // Só vale como "dono do token" se a rota exigiu o token (info e pareamento são abertas)
            if (id != null && !string.IsNullOrEmpty(Token) && path is not ("/api/info" or "/api/pair"))
            {
                ServerId = id;
                ServerOs = os;
                if (pcId != null) ServerPcId = pcId;
            }
            if (typeof(T) == typeof(Empty)) return (T)(object)new Empty();
            try
            {
                return JsonSerializer.Deserialize<T>(text, Json.Options)
                       ?? throw new ApiException(res.StatusCode, "Resposta vazia do PC.");
            }
            catch (JsonException)
            {
                throw new ApiException(res.StatusCode, "Resposta inesperada. Isto é o Controle de Ventoinhas?");
            }
        }
    }

    static string? Header(HttpResponseMessage res, string name) =>
        res.Headers.TryGetValues(name, out var v) && v.FirstOrDefault() is { Length: > 0 and <= 64 } s ? s : null;

    /// <summary>
    /// Tipo da falha de rede. No Android o HttpClient é o do Java (ConnectException com "ECONNREFUSED",
    /// "EHOSTUNREACH"...) e o WebSocket usa sockets do .NET (SocketException): olha os dois.
    /// </summary>
    public static NetFailure Classify(Exception? ex)
    {
        for (var e = ex; e != null; e = e.InnerException)
        {
            if (e is SocketException se)
                switch (se.SocketErrorCode)
                {
                    case SocketError.ConnectionRefused: return NetFailure.Refused;
                    case SocketError.TimedOut: return NetFailure.Timeout;
                    case SocketError.HostUnreachable or SocketError.NetworkUnreachable or SocketError.HostDown
                        or SocketError.NetworkDown or SocketError.AddressNotAvailable: return NetFailure.Unreachable;
                }
            if (e is TimeoutException or TaskCanceledException) return NetFailure.Timeout;
            string m = e.Message ?? "";
            string t = e.GetType().Name;
            if (m.Contains("ECONNREFUSED", StringComparison.Ordinal) || m.Contains("refused", StringComparison.OrdinalIgnoreCase)) return NetFailure.Refused;
            if (m.Contains("EHOSTUNREACH", StringComparison.Ordinal) || m.Contains("ENETUNREACH", StringComparison.Ordinal)
                || m.Contains("No route to host", StringComparison.OrdinalIgnoreCase) || m.Contains("unreachable", StringComparison.OrdinalIgnoreCase)
                || t.Contains("NoRouteToHost", StringComparison.Ordinal)) return NetFailure.Unreachable;
            if (m.Contains("ETIMEDOUT", StringComparison.Ordinal) || m.Contains("timed out", StringComparison.OrdinalIgnoreCase)
                || m.Contains("timeout", StringComparison.OrdinalIgnoreCase) || t.Contains("Timeout", StringComparison.Ordinal)) return NetFailure.Timeout;
        }
        return NetFailure.Other;
    }

    /// <summary>Texto para a tela, sem o erro técnico em inglês.</summary>
    public static string NetMessage(NetFailure f) => f switch
    {
        NetFailure.Timeout => "O PC não respondeu a tempo (desligado, reiniciando ou fora do Wi‑Fi).",
        NetFailure.Refused => "O PC está na rede, mas a Central do PC não atendeu (programa fechado, ainda abrindo, ou \"Permitir controlar pelo celular\" desligado).",
        NetFailure.Unreachable => "O PC não está na rede agora (desligado, reiniciando ou em outro Wi‑Fi).",
        _ => "Não foi possível conectar ao PC. Confira se o programa está aberto e se o celular está no mesmo Wi‑Fi.",
    };

    static string ErrorMessage(HttpStatusCode code, string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("error", out var e) && e.GetString() is { Length: > 0 } msg)
                return msg;
        }
        catch { }
        return code switch
        {
            HttpStatusCode.Unauthorized => "Este celular não está pareado com o PC.",
            HttpStatusCode.TooManyRequests => "Muitas tentativas. Espere um minuto.",
            HttpStatusCode.NotFound => "Não encontrado no PC.",
            _ => $"Erro {(int)code} do PC."
        };
    }
}
