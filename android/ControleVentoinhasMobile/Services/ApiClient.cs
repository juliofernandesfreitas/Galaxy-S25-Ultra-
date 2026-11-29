using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace ControleVentoinhasMobile.Services;

public sealed class ApiException(HttpStatusCode? status, string message) : Exception(message)
{
    public HttpStatusCode? Status { get; } = status;
    public bool Unauthorized => Status == HttpStatusCode.Unauthorized;
}

/// <summary>Cliente HTTP da API do PC.</summary>
public sealed class ApiClient
{
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(6) };

    public string Host { get; }
    public int Port { get; }
    public string? Token { get; set; }

    public ApiClient(string host, int port, string? token = null)
    {
        Host = host; Port = port; Token = token;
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
        { throw new ApiException(null, "O PC não respondeu a tempo."); }
        catch (HttpRequestException)
        { throw new ApiException(null, "Não foi possível conectar ao PC. Verifique se o programa está aberto e se estão no mesmo Wi‑Fi."); }

        using (res)
        {
            string text = await res.Content.ReadAsStringAsync(ct);
            if (!res.IsSuccessStatusCode)
                throw new ApiException(res.StatusCode, ErrorMessage(res.StatusCode, text));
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
