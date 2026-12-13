using System.Net;
using System.Net.Sockets;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Anthropic;
using Anthropic.Models.Beta;
using Anthropic.Models.Beta.Messages;

namespace ControleVentoinhas;

/// <summary>Qual IA o assistente usa.</summary>
public enum AiProvider { Gemini, Claude, Local }

/// <summary>
/// Cópia das opções de IA tirada na thread da interface, para usar com segurança dentro de Task.Run.
/// </summary>
public sealed record AiSettings(AiProvider Provider, string? Key, string Model, string LocalUrl)
{
    public static AiSettings From(AppConfig cfg) => cfg.AiProvider switch
    {
        AiProvider.Claude => new(AiProvider.Claude, AiKeyStore.Load(cfg, AiProvider.Claude), AiClient.ClaudeModel, cfg.OllamaUrl),
        AiProvider.Local => new(AiProvider.Local, null, string.IsNullOrWhiteSpace(cfg.OllamaModel) ? AiClient.DefaultLocalModel : cfg.OllamaModel.Trim(), cfg.OllamaUrl),
        _ => new(AiProvider.Gemini, AiKeyStore.Load(cfg, AiProvider.Gemini), string.IsNullOrWhiteSpace(cfg.GeminiModel) ? AiClient.DefaultGeminiModel : cfg.GeminiModel.Trim(), cfg.OllamaUrl),
    };

    /// <summary>null se dá para usar; senão, o que falta configurar.</summary>
    public string? Missing => Provider switch
    {
        AiProvider.Local => null,
        AiProvider.Claude when string.IsNullOrEmpty(Key) => "Coloque a chave da Anthropic em Configurações → Assistente de IA.",
        AiProvider.Gemini when string.IsNullOrEmpty(Key) => "Coloque a chave do Gemini (Google AI Studio, é grátis) em Configurações → Assistente de IA.",
        _ => null
    };

    public string Display => Provider switch
    {
        AiProvider.Claude => "Claude (Anthropic)",
        AiProvider.Local => $"IA local · {Model}",
        _ => $"Gemini · {Model}"
    };
}

/// <summary>Erro HTTP de um provedor que não tem SDK aqui (Gemini, Ollama).</summary>
public sealed class AiHttpException(HttpStatusCode status, string body) : Exception($"HTTP {(int)status}: {body}")
{
    public HttpStatusCode Status { get; } = status;
    public string Body { get; } = body;
}

/// <summary>
/// Um só ponto para falar com a IA, qualquer que seja o provedor. Use <see cref="AskJsonAsync"/> quando
/// precisa de uma resposta num formato fixo (JSON Schema) e <see cref="AskTextAsync"/> para texto livre.
/// </summary>
public static class AiClient
{
    public const string ClaudeModel = "claude-opus-5-5";
    /// <summary>Apelido que o Google mantém apontando para o Flash mais novo (não "some" quando um modelo é aposentado).</summary>
    public const string DefaultGeminiModel = "gemini-flash-lite-latest";
    public const string DefaultLocalModel = "llama3.2:3b";
    public const string DefaultLocalUrl = "http://localhost:11434";

    static readonly HttpClient Http = new(new SocketsHttpHandler
    {
        ConnectTimeout = TimeSpan.FromSeconds(25),
        ConnectCallback = ConnectPreferIPv4Async,
    })
    { Timeout = TimeSpan.FromMinutes(5) };

    /// <summary>Erro ao abrir a conexão (antes de enviar o pedido): internet, firewall, antivírus, DNS.</summary>
    public sealed class ConnectException(string host, Exception? inner) : HttpRequestException($"Não consegui conectar a {host}", inner)
    {
        public string Host { get; } = host;
    }

    /// <summary>
    /// Conecta tentando IPv4 primeiro e com 8 s por endereço. Em redes com IPv6 quebrado o padrão do .NET
    /// pode ficar ~20 s parado em cada endereço IPv6 antes de tentar o IPv4.
    /// </summary>
    static async ValueTask<Stream> ConnectPreferIPv4Async(SocketsHttpConnectionContext ctx, CancellationToken ct)
    {
        var host = ctx.DnsEndPoint.Host;
        IPAddress[] addrs;
        try { addrs = await Dns.GetHostAddressesAsync(host, ct); }
        catch (Exception e) when (e is not OperationCanceledException) { throw new ConnectException(host, e); }
        Exception? last = null;
        foreach (var a in addrs.OrderBy(a => a.AddressFamily == AddressFamily.InterNetwork ? 0 : 1))
        {
            var s = new Socket(a.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(8));
            try
            {
                await s.ConnectAsync(new IPEndPoint(a, ctx.DnsEndPoint.Port), cts.Token);
                return new NetworkStream(s, ownsSocket: true);
            }
            catch (Exception e)
            {
                s.Dispose();
                ct.ThrowIfCancellationRequested();
                last = e;
            }
        }
        throw new ConnectException(host, last);
    }

    /// <summary>Guarda os detalhes do último erro da IA (ajuda a descobrir o problema pelo print/arquivo).</summary>
    public static void LogError(Exception ex, AiSettings? s)
    {
        try
        {
            File.AppendAllText(Path.Combine(AppConfig.Folder, "ia-erros.txt"),
                $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {s?.Display}: {ex.GetType().Name}: {ex.Message}" +
                (ex.InnerException != null ? $" | {ex.InnerException.GetType().Name}: {ex.InnerException.Message}" : "") + Environment.NewLine);
        }
        catch { }
    }

    public static Task<string> AskJsonAsync(AiSettings s, string system, string user, Dictionary<string, JsonElement> schema, CancellationToken ct) => s.Provider switch
    {
        AiProvider.Claude => ClaudeAsync(s, system, user, schema, ct),
        AiProvider.Local => OllamaAsync(s, system, user, schema, ct),
        _ => GeminiAsync(s, system, user, schema, ct),
    };

    public static Task<string> AskTextAsync(AiSettings s, string system, string user, CancellationToken ct) => s.Provider switch
    {
        AiProvider.Claude => ClaudeAsync(s, system, user, null, ct),
        AiProvider.Local => OllamaAsync(s, system, user, null, ct),
        _ => GeminiAsync(s, system, user, null, ct),
    };

    // ---------------- Claude (SDK oficial da Anthropic) ----------------

    static async Task<string> ClaudeAsync(AiSettings s, string system, string user, Dictionary<string, JsonElement>? schema, CancellationToken ct)
    {
        AnthropicClient client = new() { ApiKey = s.Key! };
        var resp = await client.Beta.Messages.Create(new MessageCreateParams
        {
            Model = ClaudeModel,
            MaxTokens = 16000,
            Betas = ["server-side-fallback-2026-07-01"],
            Fallbacks = new Default(),
            System = system,
            OutputConfig = schema == null
                ? new BetaOutputConfig { Effort = Effort.Medium }
                : new BetaOutputConfig { Effort = Effort.Medium, Format = new BetaJsonOutputFormat { Schema = schema } },
            Messages = [new BetaUserMessageParam { Content = user }],
        }, ct);
        if (resp.StopReason == "refusal") throw new InvalidOperationException("A IA recusou o pedido. Tente descrever de outro jeito.");
        return NotEmpty(string.Concat(resp.Content.Select(b => b.Value).OfType<BetaTextBlock>().Select(t => t.Text)));
    }

    // ---------------- Gemini (API REST do Google AI Studio) ----------------

    const string GeminiBase = "https://generativelanguage.googleapis.com/v1beta/";

    /// <summary>Modelo que funcionou da última vez quando o configurado não existia mais.</summary>
    static string? _geminiFallbackModel;

    static async Task<string> GeminiAsync(AiSettings s, string system, string user, Dictionary<string, JsonElement>? schema, CancellationToken ct)
    {
        try { return await GeminiOnceAsync(s.Model, s, system, user, schema, ct); }
        catch (AiHttpException e) when (e.Status == HttpStatusCode.NotFound)
        {
            // Modelo aposentado ou nome errado: pergunta ao Google quais existem e usa um Flash.
            var model = _geminiFallbackModel ?? await PickGeminiModelAsync(s.Key!, ct);
            if (model == null) throw;
            var text = await GeminiOnceAsync(model, s, system, user, schema, ct);
            _geminiFallbackModel = model;
            return text;
        }
    }

    static async Task<string?> PickGeminiModelAsync(string key, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, GeminiBase + "models?pageSize=200");
        req.Headers.Add("x-goog-api-key", key);
        using var resp = await Http.SendAsync(req, ct);
        string text = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode) throw new AiHttpException(resp.StatusCode, text);
        var names = (JsonNode.Parse(text)?["models"]?.AsArray() ?? new JsonArray())
            .Where(m => m?["supportedGenerationMethods"]?.AsArray().Any(x => x?.GetValue<string>() == "generateContent") == true)
            .Select(m => m!["name"]!.GetValue<string>().Replace("models/", ""))
            .ToList();
        return names.FirstOrDefault(n => n == "gemini-flash-lite-latest")
            ?? names.FirstOrDefault(n => n == "gemini-flash-latest")
            ?? names.Where(n => n.Contains("flash") && !n.Contains("lite") && !n.Contains("image") && !n.Contains("tts") && !n.Contains("live") && !n.Contains("exp") && !n.Contains("preview"))
                    .OrderByDescending(n => n, StringComparer.Ordinal).FirstOrDefault()
            ?? names.FirstOrDefault(n => n.Contains("flash"));
    }

    static async Task<string> GeminiOnceAsync(string model, AiSettings s, string system, string user, Dictionary<string, JsonElement>? schema, CancellationToken ct)
    {
        string url = $"{GeminiBase}models/{Uri.EscapeDataString(model)}:generateContent";
        JsonObject Body(bool withSchema)
        {
            var gen = new JsonObject();
            if (schema != null)
            {
                gen["responseMimeType"] = "application/json";
                if (withSchema) gen["responseJsonSchema"] = JsonSerializer.SerializeToNode(schema);
            }
            string sys = schema != null && !withSchema
                ? system + "\n\nResponda só com um JSON que siga exatamente este JSON Schema:\n" + JsonSerializer.Serialize(schema)
                : system;
            return new JsonObject
            {
                ["systemInstruction"] = new JsonObject { ["parts"] = new JsonArray(new JsonObject { ["text"] = sys }) },
                ["contents"] = new JsonArray(new JsonObject { ["role"] = "user", ["parts"] = new JsonArray(new JsonObject { ["text"] = user }) }),
                ["generationConfig"] = gen,
            };
        }

        async Task<JsonNode> Send(JsonObject body)
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(body) };
            req.Headers.Add("x-goog-api-key", s.Key);
            using var resp = await Http.SendAsync(req, ct);
            string text = await resp.Content.ReadAsStringAsync(ct);
            if (!resp.IsSuccessStatusCode) throw new AiHttpException(resp.StatusCode, text);
            return JsonNode.Parse(text)!;
        }

        JsonNode node;
        try { node = await Send(Body(withSchema: true)); }
        catch (AiHttpException e) when (schema != null && e.Status == HttpStatusCode.BadRequest && !IsKeyError(e))
        {
            // Modelo que não aceita responseJsonSchema: manda o schema no texto.
            node = await Send(Body(withSchema: false));
        }

        var cand = node["candidates"]?[0];
        if (cand == null)
        {
            var block = node["promptFeedback"]?["blockReason"]?.GetValue<string>();
            throw new InvalidOperationException(block != null ? "O Gemini bloqueou o pedido. Tente descrever de outro jeito." : "O Gemini não respondeu nada.");
        }
        var parts = cand["content"]?["parts"]?.AsArray();
        string result = parts == null ? "" : string.Concat(parts.Select(p => p?["thought"]?.GetValue<bool>() == true ? "" : p?["text"]?.GetValue<string>() ?? ""));
        return NotEmpty(StripFence(result));
    }

    static bool IsKeyError(AiHttpException e) => e.Body.Contains("API_KEY_INVALID") || e.Body.Contains("API key not valid");

    // ---------------- IA local (Ollama) ----------------

    static async Task<string> OllamaAsync(AiSettings s, string system, string user, Dictionary<string, JsonElement>? schema, CancellationToken ct)
    {
        string baseUrl = string.IsNullOrWhiteSpace(s.LocalUrl) ? DefaultLocalUrl : s.LocalUrl.Trim().TrimEnd('/');
        var body = new JsonObject
        {
            ["model"] = s.Model,
            ["stream"] = false,
            ["messages"] = new JsonArray(
                new JsonObject { ["role"] = "system", ["content"] = system },
                new JsonObject { ["role"] = "user", ["content"] = user }),
        };
        if (schema != null) body["format"] = JsonSerializer.SerializeToNode(schema);
        using var resp = await Http.PostAsync(baseUrl + "/api/chat", JsonContent.Create(body), ct);
        string text = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode) throw new AiHttpException(resp.StatusCode, text);
        var content = JsonNode.Parse(text)?["message"]?["content"]?.GetValue<string>() ?? "";
        return NotEmpty(StripFence(content));
    }

    // ---------------- Ajudantes ----------------

    static string NotEmpty(string s)
    {
        s = s.Trim();
        if (s.Length == 0) throw new InvalidOperationException("A IA não respondeu nada.");
        return s;
    }

    /// <summary>Tira ```json ... ``` que alguns modelos colocam em volta da resposta.</summary>
    static string StripFence(string s)
    {
        s = s.Trim();
        if (!s.StartsWith("```")) return s;
        int nl = s.IndexOf('\n');
        if (nl > 0) s = s[(nl + 1)..];
        if (s.EndsWith("```")) s = s[..^3];
        return s.Trim();
    }

    /// <summary>Tira o "error.message" do JSON de erro do Google/Ollama.</summary>
    static string ApiMessage(string body)
    {
        try
        {
            var n = JsonNode.Parse(body);
            var m = n?["error"]?["message"]?.GetValue<string>() ?? n?["error"]?.GetValue<string>();
            if (!string.IsNullOrWhiteSpace(m)) return m.Length > 200 ? m[..200] + "…" : m;
        }
        catch { }
        return body.Length > 200 ? body[..200] + "…" : body;
    }

    /// <summary>Mensagem curta em português para mostrar ao usuário.</summary>
    public static string FriendlyError(Exception ex, AiSettings? s = null)
    {
        if (ex is AggregateException ag && ag.InnerException != null) ex = ag.InnerException;
        return ex switch
        {
            Anthropic.Exceptions.AnthropicUnauthorizedException => "Chave da Anthropic inválida.",
            Anthropic.Exceptions.AnthropicRateLimitException => "Muitos pedidos agora. Tente de novo em 1 minuto.",
            AiHttpException h when IsKeyError(h) || h.Status is HttpStatusCode.Unauthorized => "Chave do Gemini inválida. Copie de novo em aistudio.google.com/apikey, cole e clique em Salvar chave.",
            AiHttpException { Status: HttpStatusCode.TooManyRequests } => "Limite de uso atingido (no plano grátis do Gemini, espere 1 minuto ou até amanhã).",
            AiHttpException { Status: HttpStatusCode.NotFound } when s?.Provider == AiProvider.Local => $"O modelo \"{s.Model}\" não está instalado. No Prompt de Comando: ollama pull {s.Model}",
            AiHttpException { Status: HttpStatusCode.NotFound } => $"Modelo \"{s?.Model}\" não encontrado. Apague o campo Modelo para usar o padrão.",
            AiHttpException h => $"O {(s?.Provider == AiProvider.Local ? "Ollama" : "Gemini")} recusou o pedido ({(int)h.Status}): {ApiMessage(h.Body)}",
            HttpRequestException when s?.Provider == AiProvider.Local => "Não achei o Ollama. Instale em ollama.com e deixe-o aberto.",
            ConnectException c => $"Não consegui conectar a {c.Host}. Confira a internet e se o firewall ou o antivírus não está bloqueando o Central do PC.",
            OperationCanceledException when s?.Provider == AiProvider.Gemini => "O Google conectou mas demorou demais para responder. Tente de novo em 1 minuto; se continuar, troque o Modelo para gemini-flash-lite-latest.",
            OperationCanceledException => "Demorou demais. Tente de novo.",
            HttpRequestException h => "Falha de conexão: " + (h.InnerException?.Message ?? h.Message),
            JsonException => "A IA respondeu num formato inválido. Tente de novo.",
            _ => "Erro: " + ex.Message
        };
    }
}
