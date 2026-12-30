using System.Globalization;
using System.Text;

namespace ControleVentoinhasMobile.Services;

/// <summary>
/// Comandos de voz da Central ("Central, modo jogo"). O texto vem do reconhecimento de voz do Android
/// (botão do app, atalhos do ícone, botão da cortina, Modos e Rotinas)
/// e é entendido aqui mesmo, sem internet. Fechar programas e desligar sempre pedem confirmação.
/// </summary>
public static class VoiceCommands
{
    /// <summary>Resposta: o que falar/mostrar, se deu certo e a tela do app para abrir (rota do Shell).</summary>
    public sealed record Result(string Reply, bool Ok = true, string? Route = null);

    /// <summary>Pergunta de confirmação (título, texto, botão de ok). true = confirmou.</summary>
    public delegate Task<bool> Confirm(string title, string message, string ok);

    public static readonly (string Say, string Does)[] Examples =
    {
        ("jogar no PC", "perfil de jogo no PC e o painel de jogo no celular (\"modo jogo\" também vale)"),
        ("perfil silencioso", "troca para qualquer perfil pelo nome"),
        ("próximo perfil", "passa para o perfil seguinte"),
        ("como está o PC", "temperaturas, uso e perfil"),
        ("o que está pesando", "os programas que mais usam o PC"),
        ("fechar o Chrome", "fecha um programa (pede confirmação)"),
        ("forçar o Chrome", "encerra na hora (pede confirmação)"),
        ("pausar / retomar as ventoinhas", "devolve o controle à BIOS e volta"),
        ("gravar sessão / parar gravação", "datalog da sessão"),
        ("bloquear o PC", "bloqueia a tela do PC"),
        ("suspender, reiniciar ou desligar o PC", "com o aviso de 30 s no PC"),
        ("cancelar desligamento", "cancela o aviso"),
        ("ligar o PC", "Wake-on-LAN (PC no cabo)"),
        ("abrir processos", "abre uma tela do app"),
    };

    static readonly (string[] Words, string Route, string Name)[] Screens =
    {
        (new[] { "processo", "gerenciador", "tarefa" }, "//mais/processos", "Processos"),
        (new[] { "tela do pc", "ver a tela", "mostrar a tela", "print" }, "//mais/tela", "Tela do PC"),
        (new[] { "backup", "copia de seguranca" }, "//mais/backup", "Backup"),
        (new[] { "ventoinha", "fan", "cooler" }, "//ventoinhas", "Ventoinhas"),
        (new[] { "sensor", "temperatura" }, "//sensores", "Sensores"),
        (new[] { "energia", "consumo", "conta de luz" }, "//energia", "Energia"),
        (new[] { "grafico" }, "//mais/graficos", "Gráficos"),
        (new[] { "sessao", "sessoes" }, "//mais/sessoes", "Sessões"),
        (new[] { "gabinete" }, "//mais/gabinete", "Gabinete"),
        (new[] { "perfis" }, "//mais/perfis", "Perfis"),
        (new[] { "painel", "inicio" }, "//painel", "Painel"),
    };

    /// <summary>Minúsculas, sem acento, sem pontuação e sem o "Central" do começo.</summary>
    public static string Normalize(string text)
    {
        var sb = new StringBuilder();
        foreach (char c in text.ToLowerInvariant().Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
            sb.Append(char.IsLetterOrDigit(c) ? c : ' ');
        }
        var words = sb.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        while (words.Count > 0 && words[0] is "central" or "ok" or "ei" or "oi" or "hey" or "do" or "pc" or "por" or "favor") words.RemoveAt(0);
        return string.Join(' ', words);
    }

    static bool Has(string t, params string[] words) => words.Any(w => (" " + t + " ").Contains(" " + w, StringComparison.Ordinal));

    public static async Task<Result> RunAsync(string spoken, Confirm confirm)
    {
        string t = Normalize(spoken);
        if (t.Length == 0) return new("Não entendi. Diga, por exemplo: jogar no PC.", false);
        if (!ConnectionStore.HasPc) return new("O celular ainda não está pareado com um PC. Abra a Central do PC e pareie primeiro.", false);
        try
        {
            // Ligar o PC: o PC está desligado, então não passa pela conexão
            if (Has(t, "ligar o pc", "ligar pc", "ligue o pc", "liga o pc", "acordar", "acorda"))
                return await WakeAsync(confirm);

            if (Has(t, "jogar no pc", "pc gamer", "modo jogo", "modo game", "modo gamer", "vou jogar", "hora do jogo", "jogar"))
                return await GameModeAsync();
            if (Has(t, "proximo perfil", "trocar perfil", "troca perfil", "trocar de perfil", "outro perfil"))
            {
                var s = await LiveService.CallAnyAsync((a, ct) => a.NextProfileAsync(ct));
                return new($"Perfil {s.ActiveProfile} ligado.");
            }
            if (Has(t, "despausar", "retomar", "continuar", "voltar o controle", "volta o controle", "reativar"))
            {
                await LiveService.CallAnyAsync((a, ct) => a.SetPauseAsync(false, ct));
                return new("Controle das ventoinhas ligado de novo.");
            }
            if (Has(t, "pausar", "pausa", "pause", "devolver a bios", "pela bios"))
            {
                await LiveService.CallAnyAsync((a, ct) => a.SetPauseAsync(true, ct));
                return new("Controle pausado: as ventoinhas ficam com a BIOS. Diga retomar para voltar.");
            }
            if (Has(t, "pesando", "pesa", "consumindo", "usando mais", "travando", "lento", "lerdo", "o que esta aberto"))
                return await HeaviestAsync();
            if (Has(t, "forcar", "forca o", "forca a", "matar", "mata o", "mata a", "encerrar a forca"))
                return await CloseAsync(t, true, confirm);
            if (Has(t, "fechar", "feche", "fecha", "encerrar", "encerra", "sair do", "sair da"))
                return await CloseAsync(t, false, confirm);
            if (Has(t, "cancelar", "cancela", "nao desliga", "nao desligar"))
                return await PowerAsync("cancel", confirm);
            if (Has(t, "reiniciar", "reinicia", "reinicie", "reboot"))
                return await PowerAsync("restart", confirm);
            if (Has(t, "desligar", "desliga", "desligue", "apagar o pc"))
                return await PowerAsync("shutdown", confirm);
            if (Has(t, "suspender", "suspende", "dormir", "hibernar", "descansar"))
                return await PowerAsync("sleep", confirm);
            if (Has(t, "bloquear", "bloqueia", "bloqueie", "trancar", "tranca"))
                return await PowerAsync("lock", confirm);
            if (Has(t, "parar grava", "parar a grava", "para grava", "terminar grava", "encerrar sessao", "parar sessao"))
                return await RecordAsync(false);
            if (Has(t, "gravar", "grava", "comecar grava", "iniciar grava", "iniciar sessao", "comecar sessao"))
                return await RecordAsync(true);
            if (Has(t, "abrir", "abre", "mostrar", "mostra", "ver", "ir para", "vai para"))
                foreach (var (words, route, name) in Screens)
                    if (Has(t, words)) return new($"Abrindo {name}.", true, route);

            // "perfil silencioso", "silencioso", "modo desempenho"...
            var status = await LiveService.CallAnyAsync((a, ct) => a.GetStatusAsync(ct));
            foreach (var p in status.Profiles.OrderByDescending(p => p.Length))
                if (Has(t, Normalize(p)) && Normalize(p).Length > 0)
                {
                    var s = await LiveService.CallAnyAsync((a, ct) => a.SetProfileAsync(p, ct));
                    return new($"Perfil {s.ActiveProfile} ligado.");
                }
            if (Has(t, "como esta", "como ta", "status", "temperatura", "quente", "esquentando", "resumo", "tudo bem"))
                return new(Summary(status));
            return new($"Não entendi \"{spoken.Trim()}\". Tente: jogar no PC, como está o PC, ou fechar o Chrome.", false);
        }
        catch (ApiException e) when (e.Offline)
        {
            return new("O PC não respondeu. Ele está ligado e com a Central aberta? Para ligar, diga: ligar o PC.", false);
        }
        catch (Exception e)
        {
            return new("Não deu certo: " + e.Message, false);
        }
    }

    static string Summary(StatusDto s)
    {
        var parts = new List<string>();
        var cpu = s.CpuDisplay ?? s.Temps.FirstOrDefault(x => x.Id == "virtual:cpu" || x.Label.StartsWith("CPU", StringComparison.OrdinalIgnoreCase))?.Value;
        var gpu = s.Temps.FirstOrDefault(x => x.Id == "virtual:gpu" || x.Label.StartsWith("GPU", StringComparison.OrdinalIgnoreCase))?.Value;
        if (cpu is { } c) parts.Add($"processador a {c:0} graus");
        if (gpu is { } g) parts.Add($"placa de vídeo a {g:0} graus");
        if (s.Perf?.CpuLoad is { } cl) parts.Add($"uso do processador em {cl:0}%");
        if (s.Perf?.Fps is { } fps) parts.Add($"{fps:0} quadros por segundo");
        string text = parts.Count == 0 ? "PC conectado" : char.ToUpper(parts[0][0]) + parts[0][1..] + (parts.Count > 1 ? ", " + string.Join(", ", parts.Skip(1)) : "");
        text += $". Perfil {s.ActiveProfile}.";
        if (s.SafetyActive) text += " Atenção: a proteção de temperatura está ligada.";
        if (s.Paused) text += " O controle está pausado.";
        return text;
    }

    static async Task<Result> GameModeAsync()
    {
        string? profile = null;
        try
        {
            var p = await LiveService.CallAnyAsync((a, ct) => a.GetAsync<ProfilesDto>("/api/profiles", ct));
            profile = p.Auto?.Game ?? p.Profiles.Select(x => x.Name).FirstOrDefault(n => Normalize(n).Contains("jogo") || Normalize(n).Contains("game"));
            profile ??= p.Profiles.Select(x => x.Name).FirstOrDefault(n => n == "Desempenho");
        }
        catch (ApiException e) when (!e.Offline) { profile = "Desempenho"; }
        if (profile != null)
        {
            var s = await LiveService.CallAnyAsync((a, ct) => a.SetProfileAsync(profile, ct));
            return new($"Modo jogo: perfil {s.ActiveProfile} ligado. Bom jogo!", true, "//mais/jogo");
        }
        return new("Modo jogo aberto.", true, "//mais/jogo");
    }

    static async Task<Result> HeaviestAsync()
    {
        var d = await LiveService.CallAnyAsync((a, ct) => a.GetAsync<ProcessesDto>("/api/processes", ct));
        var top = d.Groups.Where(g => g.Kind != "system").OrderByDescending(g => g.Cpu).ThenByDescending(g => g.RamMb).Take(3).ToList();
        if (top.Count == 0) return new("Nenhum programa pesando agora.", true, "//mais/processos");
        static string Mem(float mb) => mb >= 1024 ? $"{(mb / 1024).ToString("0.0", new CultureInfo("pt-BR"))} giga" : $"{mb:0} mega";
        var items = top.Select(g => $"{g.Name}, {g.Cpu:0}% do processador e {Mem(g.RamMb)}");
        return new($"Processador em {d.Cpu:0}%. O que mais pesa: " + string.Join("; ", items) + ".", true, "//mais/processos");
    }

    /// <summary>Acha o programa pelo nome falado ("fechar o google chrome" → chrome).</summary>
    public static ProcessGroupDto? Match(string normalized, IEnumerable<ProcessGroupDto> groups)
    {
        var words = normalized.Split(' ').Where(w => w.Length > 1 && w is not ("fechar" or "feche" or "fecha" or "forcar" or "forca" or "matar"
            or "mata" or "encerrar" or "encerra" or "o" or "a" or "os" or "as" or "do" or "da" or "de" or "programa" or "app" or "aplicativo"
            or "jogo" or "sair" or "no" or "na" or "pc")).ToList();
        if (words.Count == 0) return null;
        ProcessGroupDto? best = null;
        int bestScore = 0;
        foreach (var g in groups)
        {
            string name = Normalize(g.Name), exe = Normalize(g.Exe), title = Normalize(g.Title ?? "");
            int score = 0;
            foreach (var w in words)
            {
                if ((" " + name + " ").Contains(" " + w + " ") || exe == w) score += 3;
                else if (name.Contains(w) || exe.Contains(w)) score += 2;
                else if (title.Contains(w)) score += 1;
            }
            if (score > bestScore || (score == bestScore && score > 0 && best != null && g.Kind == "app" && best.Kind != "app"))
            { best = g; bestScore = score; }
        }
        return bestScore >= 2 ? best : null;
    }

    static async Task<Result> CloseAsync(string t, bool force, Confirm confirm)
    {
        var d = await LiveService.CallAnyAsync((a, ct) => a.GetAsync<ProcessesDto>("/api/processes", ct));
        var g = Match(t, d.Groups);
        if (g == null) return new("Não achei esse programa aberto no PC.", false, "//mais/processos");
        if (!g.CanClose) return new($"{g.Name} não pode ser fechado pelo celular. {g.Protect}", false);
        string msg = force
            ? $"Encerra {g.Name} na hora. O que não foi salvo nele será perdido."
            : $"O PC vai pedir para {g.Name} fechar, como clicar no X.";
        if (!await confirm(force ? $"Forçar {g.Name}?" : $"Fechar {g.Name}?", msg, force ? "Forçar" : "Fechar"))
            return new("Tudo bem, não fechei.");
        var r = await LiveService.CallAnyAsync((a, ct) => ProcessActions.CloseAsync(a, g.Key, force, ct));
        return new(r.Message, r.Closed || !force);
    }

    static async Task<Result> PowerAsync(string action, Confirm confirm)
    {
        var (title, msg, ok, done) = action switch
        {
            "shutdown" => ("Desligar o PC?", "O PC mostra um aviso de 30 segundos antes de desligar.", "Desligar", "O PC vai desligar em 30 segundos. Diga cancelar para impedir."),
            "restart" => ("Reiniciar o PC?", "O PC mostra um aviso de 30 segundos antes de reiniciar.", "Reiniciar", "O PC vai reiniciar em 30 segundos. Diga cancelar para impedir."),
            "sleep" => ("Suspender o PC?", "O PC entra em suspensão agora.", "Suspender", "O PC está suspendendo."),
            "lock" => ("", "", "", "Tela do PC bloqueada."),
            _ => ("", "", "", "Desligamento cancelado."),
        };
        if (title.Length > 0 && !await confirm(title, msg, ok)) return new("Tudo bem, não fiz nada.");
        if (action is "restart" or "shutdown" && !await SecureConfirm.AskAsync(title, "Confirme com a digital"))
            return new("Sem a digital, não fiz nada.", false);
        await LiveService.CallAnyAsync((a, ct) => a.PostAsync<PowerDto>("/api/power", new { action }, ct));
        return new(done);
    }

    static async Task<Result> RecordAsync(bool on)
    {
        await LiveService.CallAnyAsync((a, ct) => a.PostAsync<SessionsDto>("/api/sessions/record", new { on }, ct));
        return new(on ? "Gravando a sessão." : "Gravação parada. O relatório está em Sessões.");
    }

    static async Task<Result> WakeAsync(Confirm confirm)
    {
        var pc = ConnectionStore.WakeTarget();
        if (pc?.Mac == null || !WakeOnLan.TryParseMac(pc.Mac, out _))
            return new("Ainda não sei o endereço da placa de rede. Abra Ligar e desligar o PC uma vez com o PC ligado.", false);
        if (!await confirm($"Ligar {ConnectionStore.Name}?", "O celular manda o sinal de Wake-on-LAN e espera o PC responder.", "Ligar"))
            return new("Tudo bem, não liguei.");
        await WakeOnLan.SendAsync(pc.Mac, pc.Broadcast);
        BootSwitch.BeginWake();
        return new("Sinal enviado. O PC deve ligar em alguns segundos; o app avisa qual sistema subiu.");
    }
}

/// <summary>Fechar um programa no PC (tela de processos e voz).</summary>
public static class ProcessActions
{
    public static Task<ProcessCloseDto> CloseAsync(ApiClient api, string key, bool force, CancellationToken ct = default) =>
        api.PostAsync<ProcessCloseDto>("/api/processes/close", new { key, force }, ct);
}
