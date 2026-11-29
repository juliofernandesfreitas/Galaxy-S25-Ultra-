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
