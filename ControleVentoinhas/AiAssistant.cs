using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Anthropic;
using Anthropic.Models.Beta;
using Anthropic.Models.Beta.Messages;

namespace ControleVentoinhas;

/// <summary>Guarda a chave da API protegida com a conta do Windows (DPAPI), nunca em texto puro.</summary>
public static class AiKeyStore
{
    static readonly byte[] Entropy = Encoding.UTF8.GetBytes("ControleVentoinhas.AI");

    public static bool Has(AppConfig cfg) => !string.IsNullOrEmpty(cfg.AiKeyProtected);

    public static void Save(AppConfig cfg, string key) =>
        cfg.AiKeyProtected = Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(key), Entropy, DataProtectionScope.CurrentUser));

    public static void Clear(AppConfig cfg) => cfg.AiKeyProtected = null;

    public static string? Load(AppConfig cfg)
    {
        try
        {
            if (string.IsNullOrEmpty(cfg.AiKeyProtected)) return Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY");
            return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(cfg.AiKeyProtected), Entropy, DataProtectionScope.CurrentUser));
        }
        catch { return null; }
    }
}

/// <summary>Monta o pedido para o Claude e transforma a resposta num perfil validado.</summary>
public static class AiProfileBuilder
{
    const string Model = "claude-opus-5-5";

    const string SystemPrompt = """
        Você configura ventoinhas de um PC Windows através de um programa de controle de ventoinhas.
        O usuário diz o que vai fazer no PC (jogar, trabalhar, renderizar, dormir com o PC ligado...) e o quanto quer de silêncio ou de temperatura baixa.
        Você recebe o hardware: as ventoinhas (com calibração, quando existe), as temperaturas disponíveis e o histórico recente.
        Monte um perfil para essa atividade.

        Como o programa funciona:
        - Cada ventoinha tem um modo: Auto (a BIOS controla), Manual (% fixo) ou Curva.
        - No modo Curva, a ventoinha segue uma ou mais temperaturas, cada uma com sua curva (pontos temperatura °C → velocidade %). Vale a curva que pedir mais velocidade.
          A primeira curva da lista é a principal. Use no máximo 3 curvas por ventoinha.
        - smoothing_sec faz uma média da temperatura (tira os picos rápidos do Ryzen). 2 a 5 s é bom para jogos; 0 desliga.
        - ramp_up / ramp_down: quanto a velocidade pode subir/descer por segundo (%). hysteresis: quantos °C a temperatura precisa cair antes de desacelerar.
        - min_percent / max_percent limitam a velocidade nos modos Manual e Curva.
        - zero_rpm_below: para a ventoinha (0 RPM) quando todas as temperaturas seguidas estiverem abaixo desse valor. Use 0 para desligar.
        - Existe uma segurança fixa que põe tudo em 100% se a CPU ou a GPU passar do limite informado. Você não pode mudá-la.

        Regras:
        - Use só os fan_id e temp_source que aparecem nos dados. Inclua todas as ventoinhas listadas, na mesma ordem.
        - Nunca use zero_rpm_below na ventoinha do processador, em bombas (pump/AIO) nem na placa de vídeo. Só em ventoinhas de gabinete, e só se a atividade for leve.
        - Se a ventoinha tiver calibração, não deixe min_percent abaixo de StopPercent + 5 (a não ser com zero_rpm_below), para ela não parar sem querer.
        - Para jogos, as ventoinhas do gabinete devem seguir também a GPU (e a CPU), porque a placa de vídeo esquenta o gabinete.
        - Para temperaturas mais baixas, suba as curvas mais cedo; para silêncio, mantenha baixo até temperaturas mais altas, mas sempre chegando a 100% antes do limite de segurança.
        - Cada curva tem de 2 a 8 pontos, temperaturas entre 20 e 100 °C em ordem crescente, velocidades de 0 a 100.
        - Ventoinhas sem sensor de rotação ou desconhecidas: prefira Curva seguindo a maior entre CPU e GPU.
        - explanation: 2 a 4 frases em português do Brasil, simples, dizendo o que o perfil faz e por quê. reason de cada ventoinha: 1 frase curta em português.
        """;

    static Dictionary<string, JsonElement> Schema()
    {
        object point = new { type = "object", additionalProperties = false, required = new[] { "temp", "percent" },
            properties = new { temp = new { type = "number" }, percent = new { type = "number" } } };
        object curve = new { type = "object", additionalProperties = false, required = new[] { "temp_source", "points" },
            properties = new { temp_source = new { type = "string" }, points = new { type = "array", items = point } } };
        object fan = new
        {
            type = "object", additionalProperties = false,
            required = new[] { "fan_id", "mode", "manual_percent", "curves", "smoothing_sec", "min_percent", "max_percent", "ramp_up", "ramp_down", "hysteresis", "zero_rpm_below", "reason" },
            properties = new
            {
                fan_id = new { type = "string" },
                mode = new { type = "string", @enum = new[] { "Auto", "Manual", "Curva" } },
                manual_percent = new { type = "number" },
                curves = new { type = "array", items = curve },
                smoothing_sec = new { type = "number" },
                min_percent = new { type = "number" },
                max_percent = new { type = "number" },
                ramp_up = new { type = "number" },
                ramp_down = new { type = "number" },
                hysteresis = new { type = "number" },
                zero_rpm_below = new { type = "number" },
                reason = new { type = "string" },
            }
        };
        var root = new
        {
            type = "object", additionalProperties = false, required = new[] { "explanation", "fans" },
            properties = new { explanation = new { type = "string" }, fans = new { type = "array", items = fan } }
        };
        var el = JsonSerializer.SerializeToElement(root);
        return el.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.Clone());
    }

    /// <summary>Resumo do PC para a IA (nada de dados pessoais: só hardware, temperaturas e ajustes).</summary>
    public static string BuildContext(AppConfig cfg, HardwareService hw, History history, string activity, string priority)
    {
        var snap = hw.Latest;
        var sb = new StringBuilder();
        sb.AppendLine($"Atividade: {activity}");
        sb.AppendLine($"Prioridade: {priority}");
        sb.AppendLine($"Placa-mãe: {hw.BoardName}");
        sb.AppendLine($"Limite de segurança (tudo em 100%): {cfg.SafetyTemp:0} °C na CPU ou GPU");
        sb.AppendLine();
        sb.AppendLine("Temperaturas disponíveis (temp_source | nome | agora | média e máxima nos últimos minutos):");
        int n = Math.Min(history.Count, 600);
        string Stats(string key)
        {
            var v = history.Last(key, n).Where(x => !float.IsNaN(x)).ToArray();
            return v.Length == 0 ? "sem histórico" : $"média {v.Average():0} °C, máx. {v.Max():0} °C";
        }
        foreach (var t in hw.Temps)
        {
            string now = snap.ReadTemp(t.Id) is float f && !float.IsNaN(f) ? $"{f:0} °C" : "?";
            string hist = t.Id == TempIds.Cpu ? Stats("cpu") : t.Id == TempIds.Gpu ? Stats("gpu") : t.Sensor != null ? Stats("t:" + t.Id) : "";
            sb.AppendLine($"- {t.Id} | {t.Label.TrimStart('★', ' ')} | {now} | {hist}");
        }
        sb.AppendLine();
        sb.AppendLine("Ventoinhas:");
        foreach (var f in hw.Fans)
        {
            var r = snap.Fans[f.Index];
            var c = f.Info.Calibration;
            string cal = c == null ? "sem calibração" : $"calibrada: máx. {c.MaxRpm:0} RPM, StopPercent {c.StopPercent:0}%, StartPercent {c.StartPercent:0}%";
            var st = cfg.Settings(f.Id);
            sb.AppendLine($"- fan_id {f.Id} | nome \"{f.Info.Name}\" | {(f.IsGpu ? "placa de vídeo" : "placa-mãe")} | {(f.Info.Visible ? "visível" : "oculta (provavelmente sem nada ligado)")} | " +
                          $"rotação agora {(r.Rpm is float rpm ? $"{rpm:0} RPM" : "sem sensor")} | {cal} | hoje: modo {st.Mode}, segue {st.TempSource}");
        }
        return sb.ToString();
    }

    public sealed record FanProposal(string FanId, string Name, FanSettings Settings, string Reason);
    public sealed record Proposal(string Explanation, List<FanProposal> Fans);

    public static async Task<Proposal> AskAsync(string apiKey, string context, IEnumerable<FanChannel> fans, HardwareService hw, CancellationToken ct)
    {
        AnthropicClient client = new() { ApiKey = apiKey };
        var resp = await client.Beta.Messages.Create(new MessageCreateParams
        {
            Model = Model,
            MaxTokens = 16000,
            Betas = ["server-side-fallback-2026-07-01"],
            Fallbacks = new Default(),
            System = SystemPrompt,
            OutputConfig = new BetaOutputConfig
            {
                Effort = Effort.Medium,
                Format = new BetaJsonOutputFormat { Schema = Schema() },
            },
            Messages = [new BetaUserMessageParam { Content = context }],
        }, ct);

        if (resp.StopReason == "refusal")
            throw new InvalidOperationException("A IA recusou o pedido. Tente descrever a atividade de outro jeito.");
        string json = string.Concat(resp.Content.Select(b => b.Value).OfType<BetaTextBlock>().Select(t => t.Text));
        if (string.IsNullOrWhiteSpace(json)) throw new InvalidOperationException("A IA não devolveu um perfil.");
        return Parse(json, fans, hw);
    }

    /// <summary>Pergunta livre (resposta em texto). Usado na análise de sessões gravadas.</summary>
    public static async Task<string> AskTextAsync(string apiKey, string system, string user, CancellationToken ct)
    {
        AnthropicClient client = new() { ApiKey = apiKey };
        var resp = await client.Beta.Messages.Create(new MessageCreateParams
        {
            Model = Model,
            MaxTokens = 8000,
            Betas = ["server-side-fallback-2026-07-01"],
            Fallbacks = new Default(),
            System = system,
            OutputConfig = new BetaOutputConfig { Effort = Effort.Medium },
            Messages = [new BetaUserMessageParam { Content = user }],
        }, ct);
        if (resp.StopReason == "refusal") throw new InvalidOperationException("A IA recusou o pedido.");
        string text = string.Concat(resp.Content.Select(b => b.Value).OfType<BetaTextBlock>().Select(t => t.Text)).Trim();
        if (text.Length == 0) throw new InvalidOperationException("A IA não respondeu nada.");
        return text;
    }

    public static string FriendlyError(Exception ex) => ex switch
    {
        Anthropic.Exceptions.AnthropicUnauthorizedException => "Chave da API inválida.",
        Anthropic.Exceptions.AnthropicRateLimitException => "Muitos pedidos agora. Tente de novo em 1 minuto.",
        OperationCanceledException => "Demorou demais. Tente de novo.",
        HttpRequestException => "Sem conexão com a internet.",
        _ => "Erro: " + ex.Message
    };

    static readonly string[] NoZero = { "cpu", "processador", "pump", "bomba", "aio" };

    /// <summary>Lê a resposta e corrige tudo que estiver fora dos limites (não confia cegamente na IA).</summary>
    public static Proposal Parse(string json, IEnumerable<FanChannel> fans, HardwareService hw)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        string explanation = root.GetProperty("explanation").GetString() ?? "";
        var byId = root.GetProperty("fans").EnumerateArray().ToDictionary(e => e.GetProperty("fan_id").GetString() ?? "", e => e.Clone());
        var list = new List<FanProposal>();
        foreach (var f in fans)
        {
            var s = AppConfig.DefaultFor("Equilibrado", f.IsGpu);
            string reason = "Mantida no padrão equilibrado.";
            if (byId.TryGetValue(f.Id, out var e))
            {
                float Num(string name, float def, float lo, float hi) =>
                    e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? Math.Clamp(v.GetSingle(), lo, hi) : def;
                s.Mode = (e.GetProperty("mode").GetString()) switch { "Manual" => FanMode.Manual, "Curva" => FanMode.Curva, _ => FanMode.Auto };
                s.ManualPercent = Num("manual_percent", 50, 0, 100);
                s.SmoothingSec = Num("smoothing_sec", 3, 0, 30);
                s.MinPercent = Num("min_percent", 0, 0, 100);
                s.MaxPercent = Math.Max(s.MinPercent, Num("max_percent", 100, 20, 100));
                s.RampUp = Num("ramp_up", 8, 0.5f, 100);
                s.RampDown = Num("ramp_down", 2, 0.5f, 100);
                s.Hysteresis = Num("hysteresis", 2, 0, 15);
                float z = Num("zero_rpm_below", 0, 0, 70);
                bool zeroAllowed = !f.IsGpu && !NoZero.Any(k => f.Info.Name.Contains(k, StringComparison.OrdinalIgnoreCase));
                s.ZeroRpmBelow = z >= 25 && zeroAllowed ? z : null;
                reason = e.TryGetProperty("reason", out var r) ? r.GetString() ?? "" : "";

                var curves = new List<SourceCurve>();
                foreach (var c in e.GetProperty("curves").EnumerateArray())
                {
                    string src = c.GetProperty("temp_source").GetString() ?? "";
                    if (hw.FindTemp(src) == null || curves.Any(x => x.TempSource == src)) continue;
                    var pts = c.GetProperty("points").EnumerateArray()
                        .Select(p => new CurvePoint(Math.Clamp(p.GetProperty("temp").GetSingle(), 20, 100), Math.Clamp(p.GetProperty("percent").GetSingle(), 0, 100)))
                        .OrderBy(p => p.Temp).ToList();
                    // Remove temperaturas repetidas e garante que a curva sobe até pelo menos 70%.
                    pts = pts.Where((p, i) => i == 0 || p.Temp - pts[i - 1].Temp >= 1).Take(8).ToList();
                    if (pts.Count < 2) continue;
                    if (pts[^1].Percent < 70) pts[^1].Percent = 70;
                    curves.Add(new SourceCurve { TempSource = src, Curve = pts });
                    if (curves.Count == 3) break;
                }
                if (curves.Count > 0)
                {
                    s.TempSource = curves[0].TempSource;
                    s.Curve = curves[0].Curve;
                    s.ExtraCurves = curves.Skip(1).ToList();
                }
                else if (s.Mode == FanMode.Curva) s.TempSource = f.IsGpu ? TempIds.Gpu : TempIds.Max;

                var cal = f.Info.Calibration;
                if (cal != null && s.ZeroRpmBelow == null && cal.StopPercent > 0)
                    s.MinPercent = Math.Max(s.MinPercent, Math.Min(cal.StopPercent + 5, 60));
                if (s.Mode == FanMode.Manual && cal != null && cal.StopPercent > 0)
                    s.ManualPercent = Math.Max(s.ManualPercent, cal.StopPercent + 5);
            }
            list.Add(new FanProposal(f.Id, f.Info.Name, s, reason));
        }
        return new Proposal(explanation, list);
    }
}

/// <summary>Janela do assistente: o usuário descreve a atividade e a IA cria um perfil.</summary>
public class AiAssistantForm : Form
{
    readonly AppConfig _cfg;
    readonly HardwareService _hw;
    readonly History _history;
    readonly Action _saveCfg;
    readonly TextBox _activity = new() { Multiline = true, Height = 70, ScrollBars = ScrollBars.Vertical };
    readonly TextBox _name = new() { Width = 260 };
    readonly TextBox _key = new() { Width = 360, UseSystemPasswordChar = true, PlaceholderText = "sk-ant-…" };
    readonly Segmented _priority = new("Mais silencioso", "Equilibrado", "Mais frio") { SelectedIndex = 2 };
    readonly NiceButton _go = new("Gerar perfil", NiceButton.Kind.Primary, Icon2.Spark) { Height = 36 };
    readonly NiceButton _apply = new("Criar e ativar perfil", NiceButton.Kind.Primary) { Height = 36, Enabled = false };
    readonly NiceButton _cancel = new("Fechar") { Height = 36, DialogResult = DialogResult.Cancel };
    readonly Label _state = new() { AutoSize = true };
    readonly TextBox _preview = new() { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Height = 220, BorderStyle = BorderStyle.None };
    CancellationTokenSource? _cts;
    AiProfileBuilder.Proposal? _proposal;

    public Profile? Result { get; private set; }

    public AiAssistantForm(AppConfig cfg, HardwareService hw, History history, Action saveCfg)
    {
        _cfg = cfg; _hw = hw; _history = history; _saveCfg = saveCfg;
        Text = "Assistente de IA";
        Font = Ui.F(9.5f);
        BackColor = Theme.Back; ForeColor = Theme.Text;
        FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent; ShowInTaskbar = false;
        ClientSize = new Size(640, 640);
        CancelButton = _cancel;

        var card = new Card { Dock = DockStyle.Fill, Padding = new Padding(22, 18, 22, 16) };
        var outer = new Panel { Dock = DockStyle.Fill, Padding = new Padding(16), BackColor = Theme.Back };
        outer.Controls.Add(card);
        Controls.Add(outer);

        var f = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, BackColor = Theme.Surface, AutoScroll = true };
        card.Controls.Add(f);
        int w = 560;
        Label H(string t) => new() { Text = t, AutoSize = true, Font = Ui.Semi(10f), ForeColor = Theme.Text, Margin = new Padding(0, 10, 0, 4) };
        Label Sub(string t) => new() { Text = t, AutoSize = true, MaximumSize = new Size(w, 0), ForeColor = Theme.SubText, Margin = new Padding(0, 0, 0, 4) };
        foreach (var tb in new[] { _activity, _name, _key, _preview }) { tb.BackColor = Theme.Surface2; tb.ForeColor = Theme.Text; if (tb.BorderStyle != BorderStyle.None) tb.BorderStyle = BorderStyle.FixedSingle; }
        _activity.Width = w; _preview.Width = w;
        _state.ForeColor = Theme.SubText;

        var title = new Label { Text = "O que você vai fazer no PC?", AutoSize = true, Font = Ui.Semi(14f), ForeColor = Theme.Text, Margin = new Padding(0, 0, 0, 2) };
        f.Controls.Add(title);
        f.Controls.Add(Sub("Descreva com suas palavras. A IA olha suas ventoinhas, as temperaturas dos últimos minutos e a calibração, e monta um perfil novo. Você revisa antes de ativar."));
        f.Controls.Add(_activity);
        var examples = new FlowLayoutPanel { AutoSize = true, MaximumSize = new Size(w, 0), BackColor = Theme.Surface, Margin = new Padding(0, 4, 0, 0) };
        foreach (var (label, text, name) in new[]
        {
            ("Jogar", "Vou jogar jogos pesados por algumas horas e quero as temperaturas mais baixas possíveis.", "Jogos"),
            ("Trabalhar", "Vou trabalhar com navegador e planilhas e quero o PC bem silencioso.", "Trabalho"),
            ("Renderizar", "Vou renderizar vídeo, a CPU vai ficar em 100% por muito tempo.", "Renderização"),
            ("Noite", "Vou deixar o PC ligado à noite baixando arquivos, quero o mínimo de barulho.", "Noite"),
        })
        {
            var b = new NiceButton(label) { Height = 28, Radius = 14, Font = Ui.F(8.5f), Margin = new Padding(0, 0, 6, 0) };
            b.Click += (_, _) => { _activity.Text = text; if (string.IsNullOrWhiteSpace(_name.Text) || _name.Tag is true) { _name.Text = "IA · " + name; _name.Tag = true; } };
            examples.Controls.Add(b);
        }
        f.Controls.Add(examples);
        f.Controls.Add(H("Prioridade"));
        f.Controls.Add(_priority);
        f.Controls.Add(H("Nome do perfil"));
        _name.Text = "IA · Jogos"; _name.Tag = true;
        _name.TextChanged += (_, _) => _name.Tag = false;
        f.Controls.Add(_name);

        if (!AiKeyStore.Has(_cfg) && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY")))
        {
            f.Controls.Add(H("Chave da API da Anthropic"));
            f.Controls.Add(Sub("Crie em console.anthropic.com → API Keys. Fica guardada protegida com sua conta do Windows. Cada uso custa alguns centavos de dólar."));
            f.Controls.Add(_key);
        }

        var actions = new FlowLayoutPanel { AutoSize = true, BackColor = Theme.Surface, Margin = new Padding(0, 14, 0, 4) };
        actions.Controls.AddRange(new Control[] { _go, _state });
        _state.Margin = new Padding(10, 10, 0, 0);
        f.Controls.Add(actions);
        f.Controls.Add(_preview);
        var bottom = new FlowLayoutPanel { AutoSize = true, BackColor = Theme.Surface, Margin = new Padding(0, 10, 0, 0) };
        bottom.Controls.AddRange(new Control[] { _apply, _cancel });
        f.Controls.Add(bottom);
        _preview.Visible = false;

        _go.Click += async (_, _) => await Generate();
        _apply.Click += (_, _) => Apply();
        FormClosing += (_, _) => _cts?.Cancel();
    }

    async Task Generate()
    {
        if (string.IsNullOrWhiteSpace(_activity.Text)) { _state.Text = "Escreva o que você vai fazer."; return; }
        if (!string.IsNullOrWhiteSpace(_key.Text)) { AiKeyStore.Save(_cfg, _key.Text.Trim()); _saveCfg(); }
        var key = AiKeyStore.Load(_cfg);
        if (string.IsNullOrEmpty(key)) { _state.Text = "Coloque a chave da API para continuar."; return; }

        string priority = _priority.SelectedIndex switch { 0 => "silêncio acima de tudo", 2 => "temperaturas baixas acima de tudo (barulho é aceitável)", _ => "equilíbrio entre silêncio e temperatura" };
        string context = AiProfileBuilder.BuildContext(_cfg, _hw, _history, _activity.Text.Trim(), priority);
        _go.Enabled = _apply.Enabled = false;
        _state.ForeColor = Theme.SubText;
        _state.Text = "Pensando… (costuma levar de 10 a 40 segundos)";
        _cts = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        try
        {
            _proposal = await Task.Run(() => AiProfileBuilder.AskAsync(key, context, _hw.Fans, _hw, _cts.Token));
            ShowPreview(_proposal);
            _state.Text = "Pronto. Revise e ative.";
            _apply.Enabled = true;
        }
        catch (Exception ex)
        {
            _state.ForeColor = Theme.Danger;
            _state.Text = AiProfileBuilder.FriendlyError(ex);
        }
        finally { _go.Enabled = true; }
    }

    void ShowPreview(AiProfileBuilder.Proposal p)
    {
        var sb = new StringBuilder();
        sb.AppendLine(p.Explanation);
        sb.AppendLine();
        foreach (var f in p.Fans)
        {
            var s = f.Settings;
            string mode = s.Mode switch
            {
                FanMode.Manual => $"Manual {s.ManualPercent:0}%",
                FanMode.Curva => "Curva seguindo " + string.Join(" + ", s.AllCurves().Select(c => _hw.TempLabel(c.TempSource).TrimStart('★', ' '))),
                _ => "Automático (BIOS)"
            };
            sb.AppendLine($"• {f.Name}: {mode}");
            if (s.Mode == FanMode.Curva)
                sb.AppendLine($"    {string.Join("  ", s.Curve.Select(pt => $"{pt.Temp:0}°→{pt.Percent:0}%"))}" +
                              (s.SmoothingSec > 0 ? $"  · suaviza {s.SmoothingSec:0} s" : "") + (s.ZeroRpmBelow is float z ? $"  · para abaixo de {z:0} °C" : ""));
            if (!string.IsNullOrWhiteSpace(f.Reason)) sb.AppendLine($"    {f.Reason}");
        }
        _preview.Text = sb.ToString().Replace("\n", "\r\n").Replace("\r\r\n", "\r\n");
        _preview.Visible = true;
    }

    void Apply()
    {
        if (_proposal == null) return;
        string name = string.IsNullOrWhiteSpace(_name.Text) ? "IA" : _name.Text.Trim();
        var prof = new Profile { Name = name };
        foreach (var f in _proposal.Fans) prof.Fans[f.FanId] = f.Settings;
        Result = prof;
        DialogResult = DialogResult.OK;
        Close();
    }
}
