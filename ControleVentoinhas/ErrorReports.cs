using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace ControleVentoinhas;

// =====================================================================================
//  Relatórios de erro automáticos (3.22). Erros do programa (Windows e Linux), do celular e do
//  relógio, e dados vazios ou impossíveis (DataHealth), viram um relatório:
//    1. limpo de dados pessoais (Privacy.Clean: IP, nome do PC, usuário, chaves, tokens);
//    2. guardado em relatorios-de-erro.json (sobrevive ao programa fechar por erro);
//    3. enviado como issue no GitHub do projeto (rótulo "erro-automatico"), com a chave do Júlio.
//  Uma tarefa agendada do Claude lê essas issues e abre a versão corrigida. Sem chave, o relatório
//  fica na fila e dá para mandar pelo navegador. O mesmo erro vira uma issue só: as repetições
//  entram como comentário (no máximo um por dia).
// =====================================================================================

public sealed class ErrorReportPrefs
{
    /// <summary>Mandar os relatórios sozinho para o GitHub (com a chave).</summary>
    public bool Enabled { get; set; } = true;
    /// <summary>Procurar dados vazios ou impossíveis (energia sem números, sensores que somem...).</summary>
    public bool WatchData { get; set; } = true;
    /// <summary>Chave do GitHub (só "Issues: leitura e escrita" neste repositório), protegida como as chaves da IA.</summary>
    public string? TokenProtected { get; set; }
}

public sealed class ErrorReport
{
    public string Id { get; set; } = "";
    /// <summary>Mesmo erro = mesma assinatura (tipo + onde aconteceu, sem números de linha).</summary>
    public string Signature { get; set; } = "";
    /// <summary>pc-windows, pc-linux, celular, relogio.</summary>
    public string Source { get; set; } = "";
    /// <summary>fechou (o programa fechou), erro, dados (dados vazios ou impossíveis), manual (Relatar problema).</summary>
    public string Kind { get; set; } = "";
    public string Title { get; set; } = "";
    /// <summary>Texto já limpo de dados pessoais (é o que vai para o GitHub).</summary>
    public string Detail { get; set; } = "";
    public string Version { get; set; } = "";
    public string Device { get; set; } = "";
    public DateTime At { get; set; }
    public DateTime LastAt { get; set; }
    public int Count { get; set; } = 1;
    /// <summary>fila, enviado, navegador (mandado pelo navegador), falhou, desligado.</summary>
    public string State { get; set; } = "fila";
    public int? Issue { get; set; }
    public string? IssueUrl { get; set; }
    public string? Error { get; set; }
    /// <summary>Repetições que ainda não viraram comentário na issue.</summary>
    public int Pending { get; set; }
    public DateTime? CommentedAt { get; set; }
}

public static class ErrorReports
{
    public const string Repo = "juliofernandesfreitas/Galaxy-S25-Ultra-";
    public const string Label = "erro-automatico";
    /// <summary>Página do GitHub para criar a chave (fine-grained, só este repositório, Issues leitura e escrita).</summary>
    public const string TokenHelpUrl = "https://github.com/settings/personal-access-tokens/new";
    const int MaxPerDay = 5, Keep = 60;
    static readonly string[] Sources = { "pc-windows", "pc-linux", "celular", "relogio" };
    static readonly string[] Kinds = { "fechou", "erro", "dados", "manual" };

    static readonly object Lock = new();
    static List<ErrorReport> _list = new();
    static AppConfig? _cfg;
    static Action? _save;
    static bool _started;
    static readonly SemaphoreSlim SendLock = new(1, 1);
    static HttpClient? _http;
    static readonly AutoResetEvent Wake = new(false);

    public static string FilePath => Path.Combine(AppConfig.Folder, "relatorios-de-erro.json");
    public static string ThisSource => OperatingSystem.IsWindows() ? "pc-windows" : "pc-linux";
    /// <summary>Algo mudou na lista (pode vir de outra thread).</summary>
    public static event Action? Changed;
    public static string? LastSendError { get; private set; }
    /// <summary>As opções mudaram pelo celular (thread da interface): a tela do PC recarrega as caixas.</summary>
    public static event Action? SettingsChanged;
    public static void NotifySettings() { SettingsChanged?.Invoke(); Changed?.Invoke(); }

    static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };

    /// <summary>Carrega a fila (inclusive o erro que fechou o programa da última vez) e começa a enviar.</summary>
    public static void Init(AppConfig cfg, Action save)
    {
        _cfg = cfg; _save = save;
        lock (Lock)
        {
            try
            {
                if (File.Exists(FilePath))
                    _list = JsonSerializer.Deserialize<List<ErrorReport>>(File.ReadAllText(FilePath), JsonOpts) ?? new();
            }
            catch { _list = new(); }
        }
        if (_started) return;
        _started = true;
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            if (e.ExceptionObject is Exception ex) Capture(ex, "Erro que fechou o programa", fatal: true);
        };
        TaskScheduler.UnobservedTaskException += (_, e) => Capture(e.Exception.Flatten().InnerException ?? e.Exception, "Tarefa em segundo plano");
        var t = new Thread(SendLoop) { IsBackground = true, Name = "Relatórios de erro", Priority = ThreadPriority.BelowNormal };
        t.Start();
    }

    public static ErrorReportPrefs Prefs => _cfg?.ErrorReports ?? new ErrorReportPrefs();
    public static bool HasToken => !string.IsNullOrEmpty(_cfg?.ErrorReports.TokenProtected);

    public static List<ErrorReport> Snapshot() { lock (Lock) return _list.OrderByDescending(r => r.LastAt).ToList(); }
    public static ErrorReport? Find(string id) { lock (Lock) return _list.FirstOrDefault(r => r.Id == id); }
    public static int SentToday { get { lock (Lock) return _list.Count(r => r.Issue != null && r.State == "enviado" && r.At.Date == DateTime.Today); } }

    // ------------------------------------------------------------------ entrada

    /// <summary>Erro do próprio programa. fatal = vai fechar (grava na hora; envia na próxima abertura).</summary>
    public static void Capture(Exception ex, string where, bool fatal = false)
    {
        try
        {
            if (Ignorable(ex)) return;
            string sig = Signature(ex);
            string title = $"{(fatal ? "Fechou" : "Erro")}: {ex.GetType().Name} em {where}";
            string detail = $"**Onde:** {where}\n**Mensagem:** {ex.Message}\n\n```\n{Trim(ex.ToString(), 6000)}\n```";
            Add(ThisSource, fatal ? "fechou" : "erro", title, detail, sig, AppVersion, Device);
        }
        catch { }
    }

    /// <summary>Dados vazios ou impossíveis (uma vez por chave e versão; as repetições só contam).</summary>
    public static void Problem(string key, string title, string detail)
    {
        if (!Prefs.WatchData) return;
        Add(ThisSource, "dados", "Dados: " + title, detail, Hash("dados|" + key), AppVersion, Device);
    }

    /// <summary>Acrescenta (ou soma, se a mesma assinatura e versão já está na lista). Devolve o relatório.</summary>
    public static ErrorReport Add(string source, string kind, string title, string detail, string? signature, string? version, string? device)
    {
        source = Sources.Contains(source) ? source : ThisSource;
        kind = Kinds.Contains(kind) ? kind : "erro";
        title = Trim(Privacy.Clean(Oneline(title), _cfg), 140);
        detail = Trim(Privacy.Clean(detail, _cfg), 12000);
        version = Trim(Oneline(version ?? ""), 30);
        device = Trim(Privacy.Clean(Oneline(device ?? ""), _cfg), 80);
        // Relato manual: cada um é único. Os outros: mesma assinatura e versão = mesmo relatório.
        string sig = kind == "manual" ? Hash("manual|" + DateTime.UtcNow.Ticks + title)
            : Clean(signature) is { Length: > 0 } s ? s : Hash(source + "|" + title);
        ErrorReport r;
        lock (Lock)
        {
            var same = kind == "manual" ? null : _list.FirstOrDefault(x => x.Signature == sig && x.Source == source && x.Version == version);
            if (same != null)
            {
                same.Count++; same.LastAt = DateTime.Now;
                if (same.Issue != null) same.Pending++;
                r = same;
            }
            else
            {
                r = new ErrorReport
                {
                    Id = Guid.NewGuid().ToString("N")[..12], Signature = sig, Source = source, Kind = kind, Title = title, Detail = detail,
                    Version = version, Device = device, At = DateTime.Now, LastAt = DateTime.Now,
                    State = Prefs.Enabled ? "fila" : "desligado",
                };
                _list.Add(r);
                // Guarda os mais novos (os enviados saem primeiro)
                while (_list.Count > Keep)
                    _list.Remove(_list.OrderBy(x => x.State == "fila" ? 1 : 0).ThenBy(x => x.LastAt).First());
            }
            SaveLocked();
        }
        Changed?.Invoke();
        Wake.Set();
        return r;
    }

    /// <summary>Tira da fila (não envia).</summary>
    public static void Remove(string id)
    {
        lock (Lock) { _list.RemoveAll(r => r.Id == id); SaveLocked(); }
        Changed?.Invoke();
    }

    public static void Clear()
    {
        lock (Lock) { _list.RemoveAll(r => r.State != "fila"); SaveLocked(); }
        Changed?.Invoke();
    }

    /// <summary>Marcou como enviado pelo navegador (sem chave).</summary>
    public static void MarkBrowser(string id)
    {
        lock (Lock) { if (_list.FirstOrDefault(r => r.Id == id) is { } r) r.State = "navegador"; SaveLocked(); }
        Changed?.Invoke();
    }

    /// <summary>Tenta de novo agora os que estão na fila ou falharam.</summary>
    public static void RetryNow()
    {
        lock (Lock) foreach (var r in _list.Where(r => r.State is "falhou" or "desligado")) { r.State = "fila"; r.Error = null; }
        Changed?.Invoke();
        Wake.Set();
    }

    // ------------------------------------------------------------------ chave

    public static void SetToken(string? token)
    {
        if (_cfg == null) return;
        token = token?.Trim();
        _cfg.ErrorReports.TokenProtected = string.IsNullOrEmpty(token) ? null : Protect(token);
        _save?.Invoke();
        LastSendError = null;
        if (!string.IsNullOrEmpty(token)) RetryNow();
        Changed?.Invoke();
    }

    static readonly byte[] Entropy = Encoding.UTF8.GetBytes("ControleVentoinhas.Erros");
#if WINDOWS
    static string Protect(string key) =>
        Convert.ToBase64String(System.Security.Cryptography.ProtectedData.Protect(Encoding.UTF8.GetBytes(key), Entropy, System.Security.Cryptography.DataProtectionScope.CurrentUser));
    static string? Unprotect(string v) =>
        Encoding.UTF8.GetString(System.Security.Cryptography.ProtectedData.Unprotect(Convert.FromBase64String(v), Entropy, System.Security.Cryptography.DataProtectionScope.CurrentUser));
#else
    // Linux: o config.json do serviço fica numa pasta que só o root lê (/var/lib/centraldopc).
    const string Plain = "linux:";
    static string Protect(string key) => Plain + Convert.ToBase64String(Encoding.UTF8.GetBytes(key));
    static string? Unprotect(string v) => v.StartsWith(Plain, StringComparison.Ordinal)
        ? Encoding.UTF8.GetString(Convert.FromBase64String(v[Plain.Length..])) : null;
#endif

    static string? Token()
    {
        try { return _cfg?.ErrorReports.TokenProtected is { Length: > 0 } v ? Unprotect(v) : null; }
        catch { return null; }
    }

    // ------------------------------------------------------------------ envio

    static void SendLoop()
    {
        Wake.WaitOne(TimeSpan.FromSeconds(20)); // deixa o programa abrir primeiro
        while (true)
        {
            try { SendPendingAsync().GetAwaiter().GetResult(); } catch { }
            Wake.WaitOne(TimeSpan.FromMinutes(5));
            Thread.Sleep(3000); // junta erros que chegam em rajada
        }
    }

    /// <summary>Envia a fila agora (com a chave). Devolve quantos foram.</summary>
    public static async Task<int> SendPendingAsync(CancellationToken ct = default)
    {
        if (!Prefs.Enabled || Token() is not { } token) return 0;
        if (!await SendLock.WaitAsync(0, ct)) return 0;
        int sent = 0;
        try
        {
            _http ??= NewHttp();
            List<ErrorReport> todo;
            lock (Lock) todo = _list.Where(r => r.State == "fila" || (r.Issue != null && r.Pending > 0 && (r.CommentedAt == null || DateTime.Now - r.CommentedAt > TimeSpan.FromDays(1)))).ToList();
            foreach (var r in todo)
            {
                try
                {
                    if (r.Issue is int n) { await CommentAsync(token, n, r, ct); continue; }
                    int today; lock (Lock) today = _list.Count(x => x.Issue != null && x.State == "enviado" && x.At.Date == DateTime.Today);
                    if (today >= MaxPerDay) { r.Error = $"Limite de {MaxPerDay} relatórios novos por dia: vai amanhã."; continue; }
                    // Mesmo erro já tem issue aberta (de outra versão ou de outro PC): vira comentário nela
                    var existing = await FindOpenIssueAsync(token, r.Signature, ct);
                    if (existing is { } ex)
                    {
                        lock (Lock) { r.Issue = ex.Number; r.IssueUrl = ex.Url; r.State = "enviado"; r.Pending = r.Count; r.Error = null; }
                        await CommentAsync(token, ex.Number, r, ct);
                    }
                    else
                    {
                        var (num, url) = await CreateIssueAsync(token, r, ct);
                        lock (Lock) { r.Issue = num; r.IssueUrl = url; r.State = "enviado"; r.Pending = 0; r.CommentedAt = DateTime.Now; r.Error = null; }
                    }
                    sent++;
                    LastSendError = null;
                }
                catch (HttpRequestException e) when (e.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden or System.Net.HttpStatusCode.NotFound)
                {
                    LastSendError = "O GitHub recusou a chave. Confira se ela é deste repositório e tem \"Issues: leitura e escrita\".";
                    lock (Lock) { r.State = "falhou"; r.Error = LastSendError; }
                    break;
                }
                catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
                {
                    LastSendError = "Sem internet ou o GitHub não respondeu. Tenta de novo sozinho.";
                    lock (Lock) r.Error = LastSendError;
                    break; // a fila continua e vai na próxima volta
                }
            }
        }
        finally
        {
            lock (Lock) SaveLocked();
            SendLock.Release();
            Changed?.Invoke();
        }
        return sent;
    }

    static HttpClient NewHttp()
    {
        var h = new HttpClient { BaseAddress = new Uri("https://api.github.com/"), Timeout = TimeSpan.FromSeconds(30) };
        h.DefaultRequestHeaders.UserAgent.ParseAdd("CentralDoPC-relatorios");
        h.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        h.DefaultRequestHeaders.Add("X-GitHub-Api-Version", "2022-11-28");
        return h;
    }

    static HttpRequestMessage Req(HttpMethod m, string path, string token, object? body = null)
    {
        var req = new HttpRequestMessage(m, path);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body != null) req.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        return req;
    }

    static async Task<JsonElement> SendJson(HttpRequestMessage req, CancellationToken ct)
    {
        using var resp = await _http!.SendAsync(req, ct);
        string text = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode) throw new HttpRequestException($"GitHub {(int)resp.StatusCode}", null, resp.StatusCode);
        using var doc = JsonDocument.Parse(string.IsNullOrEmpty(text) ? "{}" : text);
        return doc.RootElement.Clone();
    }

    static async Task<(int Number, string Url)?> FindOpenIssueAsync(string token, string sig, CancellationToken ct)
    {
        var arr = await SendJson(Req(HttpMethod.Get, $"repos/{Repo}/issues?labels={Label}&state=open&per_page=100", token), ct);
        foreach (var i in arr.EnumerateArray())
            if (i.TryGetProperty("body", out var b) && b.ValueKind == JsonValueKind.String && b.GetString()!.Contains($"assinatura: {sig}"))
                return (i.GetProperty("number").GetInt32(), i.GetProperty("html_url").GetString() ?? "");
        return null;
    }

    static async Task<(int, string)> CreateIssueAsync(string token, ErrorReport r, CancellationToken ct)
    {
        var res = await SendJson(Req(HttpMethod.Post, $"repos/{Repo}/issues", token, new
        {
            title = IssueTitle(r),
            body = IssueBody(r),
            labels = new[] { Label, r.Source },
        }), ct);
        return (res.GetProperty("number").GetInt32(), res.GetProperty("html_url").GetString() ?? "");
    }

    static async Task CommentAsync(string token, int number, ErrorReport r, CancellationToken ct)
    {
        int n; lock (Lock) n = r.Pending;
        if (n <= 0) return;
        await SendJson(Req(HttpMethod.Post, $"repos/{Repo}/issues/{number}/comments", token, new
        {
            body = $"Aconteceu de novo: {n} {(n == 1 ? "vez" : "vezes")} ({SourceName(r.Source)} {r.Version}, última às {r.LastAt:dd/MM HH:mm}).\n\n<!-- assinatura: {r.Signature} -->",
        }), ct);
        lock (Lock) { r.Pending = 0; r.CommentedAt = DateTime.Now; }
    }

    public static string IssueTitle(ErrorReport r) => Trim($"[{SourceName(r.Source)} {r.Version}] {r.Title}", 200);

    /// <summary>O texto completo da issue (é o que a tela "Ver o que vai" mostra).</summary>
    public static string IssueBody(ErrorReport r)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Relatório automático da Central do PC ({KindName(r.Kind)}).");
        sb.AppendLine();
        sb.AppendLine($"- **De onde:** {SourceName(r.Source)} {r.Version}" + (r.Device.Length > 0 ? $" · {r.Device}" : ""));
        sb.AppendLine($"- **Quando:** {r.At:dd/MM/yyyy HH:mm}" + (r.Count > 1 ? $" ({r.Count} vezes, a última às {r.LastAt:dd/MM HH:mm})" : ""));
        sb.AppendLine();
        sb.AppendLine(r.Detail);
        sb.AppendLine();
        sb.AppendLine("_IP, nome do PC, usuário, chaves e senhas foram apagados antes de enviar._");
        sb.AppendLine();
        sb.Append($"<!-- assinatura: {r.Signature} -->");
        return sb.ToString();
    }

    /// <summary>Endereço para abrir a issue pelo navegador (sem chave). O GitHub corta endereços muito grandes.</summary>
    public static string BrowserUrl(ErrorReport r)
    {
        string body = IssueBody(r);
        if (body.Length > 5500) body = body[..5500] + "\n…(cortado)\n\n" + $"<!-- assinatura: {r.Signature} -->";
        return $"https://github.com/{Repo}/issues/new?labels={Label},{r.Source}&title={Uri.EscapeDataString(IssueTitle(r))}&body={Uri.EscapeDataString(body)}";
    }

    public static string SourceName(string s) => s switch
    {
        "pc-windows" => "PC Windows", "pc-linux" => "PC Linux", "celular" => "Celular", "relogio" => "Relógio", _ => s,
    };
    public static string KindName(string k) => k switch
    {
        "fechou" => "fechou por erro", "dados" => "dados vazios ou estranhos", "manual" => "relatado pelo usuário", _ => "erro",
    };
    public static string StateName(ErrorReport r) => r.State switch
    {
        "enviado" => r.Issue is int n ? $"enviado (#{n})" : "enviado",
        "navegador" => "mandado pelo navegador",
        "falhou" => "falhou",
        "desligado" => "não enviado (envio desligado)",
        _ => HasToken ? "na fila" : "esperando a chave",
    };

    // ------------------------------------------------------------------ ajudantes

    public static string AppVersion => RemoteServer.Version;
    static string Device => (OperatingSystem.IsWindows() ? "Windows " : "Linux ") + Environment.OSVersion.Version + (Environment.Is64BitOperatingSystem ? " x64" : "");

    /// <summary>Erros que não são defeito do programa (desligando, sem rede, cancelado).</summary>
    static bool Ignorable(Exception ex) => ex is OperationCanceledException or ThreadAbortException or HttpRequestException or TimeoutException
        or System.Net.Sockets.SocketException or System.Net.WebSockets.WebSocketException
        || (ex is ObjectDisposedException && Environment.HasShutdownStarted);

    /// <summary>Tipo + os 4 primeiros pontos do nosso código na pilha (sem linhas: muda pouco entre versões).</summary>
    public static string Signature(Exception ex)
    {
        var inner = ex;
        while (inner is AggregateException or System.Reflection.TargetInvocationException && inner.InnerException != null)
            inner = inner.InnerException;
        var frames = (inner.StackTrace ?? "").Split('\n')
            .Select(l => l.Trim())
            .Where(l => l.StartsWith("at ControleVentoinhas", StringComparison.Ordinal) || l.StartsWith("at CentralDoPC", StringComparison.Ordinal))
            .Select(l => Regex.Replace(l, @"\s+in\s+.*$", ""))
            .Take(4);
        return Hash(inner.GetType().FullName + "|" + string.Join("|", frames));
    }

    public static string Hash(string s) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s)))[..12].ToLowerInvariant();
    static string? Clean(string? s) => s == null ? null : Regex.Replace(s, "[^a-zA-Z0-9]", "") is { Length: > 0 } c ? c[..Math.Min(32, c.Length)].ToLowerInvariant() : null;
    static string Oneline(string s) => Regex.Replace(s, @"\s+", " ").Trim();
    static string Trim(string s, int max) => s.Length <= max ? s : s[..max] + "…";

    static void SaveLocked()
    {
        try
        {
            Directory.CreateDirectory(AppConfig.Folder);
            string tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(_list, JsonOpts));
            File.Move(tmp, FilePath, true);
        }
        catch { }
    }
}

/// <summary>Apaga o que identifica o Júlio antes de qualquer coisa sair do PC (o repositório é público).</summary>
public static class Privacy
{
    static readonly (Regex Re, string To)[] Rules =
    {
        (new(@"(?i)\b(sk-ant-[\w\-]{8,}|AIza[\w\-]{20,}|gh[pousr]_\w{20,}|github_pat_\w{20,}|xox[abp]-[\w\-]{10,})"), "<chave>"),
        (new(@"(?i)\b(token|key|senha|password|secret|apikey|api_key|authorization|bearer|x-token)(\s*[:=]\s*|\s+)(""?)[^\s""&,;]{6,}"), "$1$2$3<apagado>"),
        (new(@"(?i)[\w.+\-]+@[\w\-]+\.[\w.\-]+"), "<email>"),
        (new(@"(?i)\b[\w\-]+(\.[\w\-]+)*\.ts\.net\b"), "<tailscale>"),
        (new(@"(?i)\b([0-9a-f]{2}[:-]){5}[0-9a-f]{2}\b"), "<mac>"),
        (new(@"(?i)(?<![\w:])([0-9a-f]{1,4}:){3,7}[0-9a-f]{1,4}(?![\w:])"), "<ip>"),
        (new(@"(?<![\w.=v])(\d{1,3}\.){3}\d{1,3}(?![\w.])"), "<ip>"),
        (new(@"(?i)\b(lat|lon|lng|latitude|longitude)=[-\d.]+"), "$1=<apagado>"),
        (new(@"(?i)([a-z]:\\(users|usuários|documents and settings)\\)[^\\/\r\n""]+"), "$1<usuario>"),
        (new(@"(/home/)[^/\s""]+"), "$1<usuario>"),
        (new(@"(/Users/)[^/\s""]+"), "$1<usuario>"),
        // Qualquer outra sequência longa de letras e números (chave, token, hash de pareamento)
        (new(@"(?<![\w/\\.])[A-Za-z0-9_\-+/]{40,}={0,2}(?![\w])"), "<apagado>"),
    };

    public static string Clean(string? text, AppConfig? cfg = null)
    {
        if (string.IsNullOrEmpty(text)) return "";
        string s = text;
        foreach (var (name, to) in Names(cfg))
            s = Regex.Replace(s, $@"(?i)(?<![\w]){Regex.Escape(name)}(?![\w])", to);
        foreach (var (re, to) in Rules) s = re.Replace(s, to);
        return s;
    }

    static IEnumerable<(string, string)> Names(AppConfig? cfg)
    {
        string? Safe(Func<string> f) { try { return f(); } catch { return null; } }
        var list = new List<(string, string)>();
        void AddName(string? n, string to) { if (!string.IsNullOrWhiteSpace(n) && n.Trim().Length >= 3) list.Add((n.Trim(), to)); }
        AddName(Safe(() => Environment.MachineName), "<pc>");
        AddName(Safe(() => System.Net.Dns.GetHostName()), "<pc>");
        AddName(Safe(() => Environment.UserName), "<usuario>");
        AddName(Safe(() => Environment.UserDomainName), "<pc>");
        if (cfg != null)
        {
            AddName(Safe(() => cfg.Clima.City), "<cidade>");
            foreach (var d in Safe(() => string.Join("\n", cfg.RemoteDevices.Select(d => d.Name))) is { } names ? names.Split('\n') : Array.Empty<string>())
                AddName(d, "<celular>");
        }
        return list.Where(n => n.Item1 is not ("root" or "user" or "admin" or "WORKGROUP")).OrderByDescending(n => n.Item1.Length);
    }
}

/// <summary>
/// Procura dados vazios ou impossíveis (o que aparece como "—" ou "NaN" nas telas) a cada 30 s.
/// Cada problema precisa durar alguns minutos seguidos para virar relatório (um por versão).
/// Chamado na thread da interface pelo RemoteServer.Publish (Windows e Linux).
/// </summary>
public sealed class DataHealth
{
    readonly DateTime _start = DateTime.Now;
    DateTime _next;
    readonly Dictionary<string, int> _bad = new();
    double _lastWh = -1;
    DateTime _lastDay;

    public void Check(HardwareSnapshot s, EnergyTracker? energy)
    {
        var now = DateTime.Now;
        if (now < _next || now - _start < TimeSpan.FromMinutes(3)) return;
        _next = now.AddSeconds(30);
        if (!ErrorReports.Prefs.WatchData) return;
        try { Run(s, energy, now); }
        catch (Exception ex) { ErrorReports.Capture(ex, "Conferência dos dados"); }
    }

    void Run(HardwareSnapshot s, EnergyTracker? energy, DateTime now)
    {
        string Snap() => Describe(s, energy);
        Flag("cpu-temp", s.Cpu is not float c || !float.IsFinite(c), 6,
            "temperatura do processador vazia", () => "A temperatura do processador está vazia há 3 minutos.\n\n" + Snap());
        Flag("temp-impossivel", s.Temps.Any(t => t.Value is float v && (!float.IsFinite(v) || v < -40 || (v > 200 && v < 254))), 6,
            "temperatura impossível", () => "Um sensor mostra uma temperatura impossível há 3 minutos.\n\n" + Snap());
        var board = s.Fans.Where(f => !f.IsGpu).ToList();
        Flag("rpm-todos", board.Count > 0 && board.All(f => f.Rpm is not float r || !float.IsFinite(r)), 6,
            "velocidade de todas as ventoinhas vazia", () => "Nenhuma ventoinha da placa-mãe mostra RPM há 3 minutos.\n\n" + Snap());
        if (energy == null) return;
        Flag("energia-sem-leitura", !energy.HasReading, 6,
            "aba Energia sem leitura", () => "A aba Energia não tem leitura de potência há 3 minutos depois de abrir.\n\n" + Snap());
        if (!energy.HasReading) return;
        var p = energy.Now;
        Flag("energia-watts", !float.IsFinite(p.Pc) || p.Pc <= 0 || p.Pc > 3000, 6,
            "aba Energia com potência vazia ou impossível", () => "A potência estimada do PC está vazia, zerada ou impossível há 3 minutos.\n\n" + Snap());
        var sum = energy.Summary();
        bool nan = !double.IsFinite(sum.TodayWh) || !double.IsFinite(sum.PeriodWh) || !double.IsFinite(sum.ForecastWh) || !double.IsFinite(sum.Last30Wh);
        Flag("energia-resumo", nan, 4, "aba Energia sem números", () => "O resumo da aba Energia (hoje, mês, previsão) tem números inválidos.\n\n" + Snap());
        // Lendo potência mas o "hoje" não sobe há 10 minutos
        bool stuck = now.Date == _lastDay && float.IsFinite(p.Pc) && p.Pc > 5 && _lastWh >= 0 && sum.TodayWh <= _lastWh;
        Flag("energia-parada", stuck, 20, "consumo de hoje parado", () => $"O PC está consumindo {p.Pc:0} W, mas o total de hoje não sobe há 10 minutos ({sum.TodayWh:0.0} Wh).\n\n" + Snap());
        if (!stuck) { _lastWh = sum.TodayWh; _lastDay = now.Date; }
    }

    void Flag(string key, bool bad, int times, string title, Func<string> detail)
    {
        if (!bad) { _bad[key] = 0; return; }
        int n = _bad.GetValueOrDefault(key) + 1;
        _bad[key] = n;
        if (n == times) ErrorReports.Problem(key, title, detail());
    }

    static string Describe(HardwareSnapshot s, EnergyTracker? energy)
    {
        var sb = new StringBuilder("**Leitura agora:**\n```\n");
        sb.AppendLine($"CPU {Fmt(s.Cpu)} °C · GPU {Fmt(s.Gpu)} °C · perfil {s.ActiveProfile}{(s.Paused ? " (pausado)" : "")}{(s.SafetyActive ? " (segurança)" : "")}");
        sb.AppendLine($"Carga CPU {Fmt(s.CpuLoad)}% · GPU {Fmt(s.GpuLoad)}% · CPU {Fmt(s.CpuW)} W · GPU {Fmt(s.GpuW)} W ({Fmt(s.GpuPowerPct)}% do limite)");
        foreach (var f in s.Fans) sb.AppendLine($"Ventoinha {f.Name}: {Fmt(f.Rpm)} RPM · {Fmt(f.Applied)}% · {f.Status}");
        foreach (var t in s.Temps.Take(30)) sb.AppendLine($"{t.Key} = {Fmt(t.Value)}");
        if (energy != null)
        {
            sb.AppendLine($"Energia: leitura={energy.HasReading} GPU={energy.HasGpu}");
            if (energy.HasReading)
            {
                var p = energy.Now;
                sb.AppendLine($"  CPU {p.Cpu:0.0} W ({p.CpuSrc}) · GPU {p.Gpu:0.0} W ({p.GpuSrc}) · resto {p.Rest:0.0} · perda {p.Loss:0.0} · PC {p.Pc:0.0} W");
                try
                {
                    var m = energy.Summary();
                    sb.AppendLine($"  hoje {m.TodayWh:0.0} Wh · período {m.PeriodWh:0.0} Wh · previsão {m.ForecastWh:0.0} Wh · 30 dias {m.Last30Wh:0.0} Wh ({m.TrackedDays30:0.0} dias)");
                }
                catch (Exception ex) { sb.AppendLine("  resumo falhou: " + ex.Message); }
            }
        }
        sb.Append("```");
        return sb.ToString();
    }

    static string Fmt(float? v) => v is float f ? (float.IsFinite(f) ? f.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) : f.ToString()) : "vazio";
}
