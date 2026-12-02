using System.Text.Json;

namespace ControleVentoinhasMobile.Services;

public sealed class AlertItem
{
    public int Level { get; set; }          // 0 informação, 1 atenção, 2 problema
    public string Title { get; set; } = "";
    public string Detail { get; set; } = "";
    public DateTime At { get; set; }
}

/// <summary>
/// Alertas no celular: olha cada status que chega (com o app aberto ou pelo serviço em segundo plano)
/// e avisa por notificação: temperatura alta, ventoinha parada, disco com problema, PC sumiu e fim da sessão.
/// </summary>
public static partial class AlertMonitor
{
    const string KHistory = "al_hist", KNoticeLast = "notice_last";
    static readonly object Gate = new();
    static bool _hot;
    static float _hotMax;
    static DateTime _hotSince;
    static readonly HashSet<string> StoppedFans = new();
    static string? _recording;
    static DateTime? _offlineSince;
    static bool _offlineNotified;

    public static event Action? Changed;

    public static List<AlertItem> History()
    {
        try { return JsonSerializer.Deserialize<List<AlertItem>>(Preferences.Get(KHistory, "[]"), Json.Options) ?? new(); }
        catch { return new(); }
    }

    public static void Clear()
    {
        Preferences.Set(KHistory, "[]");
        Changed?.Invoke();
    }

    public static void OnStatus(StatusDto s)
    {
        lock (Gate)
        {
            _offlineSince = null;
            _offlineNotified = false;

            // Temperatura (CPU ou GPU)
            float limit = ConnectionStore.AlertTemp;
            var cpu = s.Temp("virtual:cpu")?.Value;
            var gpu = s.Temp("virtual:gpu")?.Value;
            float? max = cpu is { } c && (gpu == null || c >= gpu) ? c : gpu;
            string who = max == cpu ? "CPU" : "GPU";
            if (max is { } t)
            {
                if (!_hot && t >= limit)
                {
                    _hot = true; _hotMax = t; _hotSince = DateTime.Now;
                    string game = s.Perf?.FpsApp is { Length: > 0 } g ? $" · {g}" : s.Recording?.Name is { } r ? $" · {r}" : "";
                    Add(2, $"{who} chegou a {t:0} °C", $"Acima do limite de {limit:0} °C{game}", "temp");
                }
                else if (_hot)
                {
                    _hotMax = Math.Max(_hotMax, t);
                    if (t < limit - 5)
                    {
                        _hot = false;
                        UpdateLast("temp", $"máxima {_hotMax:0} °C · voltou ao normal em {(DateTime.Now - _hotSince).TotalSeconds:0} s");
                    }
                }
            }

            // Ventoinha parada (o PC marca alert na ventoinha)
            foreach (var f in s.Fans)
            {
                if (f.Alert && StoppedFans.Add(f.Id) && ConnectionStore.AlertFanStop)
                    Add(1, $"{f.Name} parou", string.IsNullOrEmpty(f.Status) ? "A ventoinha marcou 0 RPM em uso" : f.Status, "fan");
                else if (!f.Alert) StoppedFans.Remove(f.Id);
            }

            // Disco (avisa uma vez por mudança de saúde)
            foreach (var d in s.Disks)
            {
                bool bad = d.Alert || d.Health is "Atenção" or "Crítica";
                string key = "al_disk_" + d.Id;
                string last = Preferences.Get(key, "Boa");
                if (bad && last != d.Health && ConnectionStore.AlertDisk)
                    Add(d.Health == "Crítica" ? 2 : 1, $"{d.Name}: saúde {d.Health}", d.LifePercent is { } l ? $"Vida útil {l:0}%. Faça backup dos arquivos importantes." : "Veja os detalhes em Discos.", "disk");
                string now = bad ? d.Health : "Boa";
                if (now != last) Preferences.Set(key, now);
            }

            // Avisos do PC: download terminou, render pronto, jogo atualizado (cada um uma vez só)
            if (s.Notices is { Count: > 0 } notices)
            {
                long last = Preferences.Get(KNoticeLast, 0L), newest = last;
                foreach (var n in notices.OrderBy(n => n.Id))
                {
                    if (n.Id <= last) continue;
                    newest = Math.Max(newest, n.Id);
                    if (n.AgeSec > 15 * 60) continue;
                    if (n.Kind == "paired")
                    {
                        // Segurança: outro aparelho foi pareado com o PC (o próprio pareamento deste celular não avisa)
                        if (ConnectionStore.AlertPaired && !n.Text.StartsWith(ConnectionStore.DeviceName + " às", StringComparison.Ordinal))
                            Add(1, n.Title, n.Text + ". Se não foi você, desconecte o aparelho no PC (Configurações › Celular).", "pair");
                    }
                    else Add(0, n.Title, n.Text, "pc");
                }
                if (newest != last) Preferences.Set(KNoticeLast, newest);
            }

            GameStep(s);
            if (BootSwitch.OnStatus(s) is { } up)
                Add(0, up, "O PC já está respondendo e o app reconectou sozinho.", "pc");

            // Fim da sessão gravada
            string? rec = s.Recording?.Name;
            if (_recording != null && rec == null && ConnectionStore.AlertSessionEnd) _ = SessionEndedAsync(_recording);
            _recording = rec;
        }
    }

    public static void OnState(LinkState st)
    {
        if (st != LinkState.Offline) return;
        lock (Gate) _offlineSince ??= DateTime.Now;
        Tick();
    }

    /// <summary>Chamado também pelo serviço em segundo plano a cada poucos segundos.</summary>
    public static void Tick()
    {
        lock (Gate)
        {
            GameStep(null);
            if (_offlineSince is { } since && !_offlineNotified && (DateTime.Now - since).TotalSeconds > 60 && ConnectionStore.AlertOffline)
            {
                _offlineNotified = true;
                Add(1, $"{ConnectionStore.Name} desconectou", "O PC não responde há 1 minuto (travou, desligou ou saiu da rede).", "off");
            }
        }
    }

    // ---- Jogo terminado: resumo quando o jogo fecha (mesmo sem gravar sessão) ----
    const int GameGapSec = 20, GameMinMinutes = 3;
    static string? _game;
    static DateTime _gameStart, _gameSeen, _gameSample;
    static float _gameCpu, _gameGpu;
    static double _gameFpsSum, _gameWh;
    static int _gameFpsN;
    static bool _gameRecorded;

    /// <summary>
    /// Acompanha o jogo aberto (o app com FPS no PC). Fechou e não voltou em 20 s: manda o resumo
    /// (tempo, temperatura máxima, FPS médio e energia). Jogo com sessão gravada fica com o aviso da sessão.
    /// s = null: só confere o tempo (serviço em segundo plano, PC sem responder).
    /// </summary>
    static void GameStep(StatusDto? s)
    {
        var now = DateTime.Now;
        string? g = s?.Perf?.FpsApp is { Length: > 0 } a ? a : null;
        // Outro app na frente (alt-tab) por menos de 20 s não encerra o jogo
        if (_game != null && (now - _gameSeen).TotalSeconds > GameGapSec) GameEnd();
        if (s == null || g == null || (_game != null && g != _game)) return;
        if (_game == null)
        {
            _game = g; _gameStart = _gameSeen = _gameSample = now;
            _gameCpu = _gameGpu = 0; _gameFpsSum = _gameWh = 0; _gameFpsN = 0; _gameRecorded = false;
        }
        double dt = Math.Min((now - _gameSample).TotalSeconds, 10);
        _gameSample = _gameSeen = now;
        if (s.Temp("virtual:cpu")?.Value is { } c) _gameCpu = Math.Max(_gameCpu, c);
        if (s.Temp("virtual:gpu")?.Value is { } gp) _gameGpu = Math.Max(_gameGpu, gp);
        if (s.Perf?.Fps is { } f && f > 0) { _gameFpsSum += f; _gameFpsN++; }
        if (s.Perf?.PcPowerW is { } w) _gameWh += w * dt / 3600;
        if (s.Recording != null) _gameRecorded = true;
    }

    static void GameEnd()
    {
        string name = _game!;
        _game = null;
        var dur = _gameSeen - _gameStart;
        if (dur.TotalMinutes < GameMinMinutes || !ConnectionStore.AlertGameEnd) return;
        if (_gameRecorded && ConnectionStore.AlertSessionEnd) return; // o aviso da sessão já traz o resumo
        var pt = new System.Globalization.CultureInfo("pt-BR");
        string time = dur.TotalHours >= 1 ? $"{(int)dur.TotalHours} h {dur.Minutes:00} min" : $"{(int)dur.TotalMinutes} min";
        string detail = string.Join(" · ", new[]
        {
            time,
            _gameCpu > 0 ? $"CPU máx {_gameCpu:0}°" : null,
            _gameGpu > 0 ? $"GPU máx {_gameGpu:0}°" : null,
            _gameFpsN > 0 ? $"{_gameFpsSum / _gameFpsN:0} FPS médio" : null,
            _gameWh > 1 ? (_gameWh / 1000).ToString("0.00", pt) + " kWh" : null,
        }.Where(x => x != null));
        Add(0, $"Jogo fechado: {name}", detail, "ses");
    }

    static async Task SessionEndedAsync(string name)
    {
        try
        {
            await Task.Delay(4000); // o PC termina de gravar o resumo
            var api = LiveService.Instance.Api;
            var list = api == null ? null : await api.GetAsync<SessionsDto>("/api/sessions");
            var ses = list?.Sessions.FirstOrDefault();
            string detail = ses == null ? name : string.Join(" · ", new[]
            {
                ses.Duration,
                ses.Stats.FirstOrDefault(x => x.Label.Contains("CPU"))?.Max is { } m ? $"CPU máx {m:0}°" : null,
                ses.Cost is { } c ? "R$ " + c.ToString("0.00", new System.Globalization.CultureInfo("pt-BR")) : null,
            }.Where(x => x != null));
            Add(0, $"Sessão terminou: {ses?.Name ?? name}", detail, "ses");
        }
        catch { Add(0, $"Sessão terminou: {name}", "Veja o resumo em Sessões.", "ses"); }
    }

    /// <summary>Aviso de outras partes do app (fila de comandos, ligar o PC).</summary>
    public static void Notify(int level, string title, string detail, string kind = "pc") => Add(level, title, detail, kind);

    static void Add(int level, string title, string detail, string kind)
    {
        var a = new AlertItem { Level = level, Title = title, Detail = detail, At = DateTime.Now };
        var list = History();
        list.Insert(0, a);
        if (list.Count > 30) list.RemoveRange(30, list.Count - 30);
        Preferences.Set(KHistory, JsonSerializer.Serialize(list, Json.Options));
        Preferences.Set("al_last_kind", kind);
        try { Post(a, kind); } catch { }
        MainThread.BeginInvokeOnMainThread(() => Changed?.Invoke());
    }

    static void UpdateLast(string kind, string detail)
    {
        var list = History();
        if (list.Count == 0 || Preferences.Get("al_last_kind", "") != kind) return;
        list[0].Detail = $"{list[0].Detail} · {detail}";
        Preferences.Set(KHistory, JsonSerializer.Serialize(list, Json.Options));
        MainThread.BeginInvokeOnMainThread(() => Changed?.Invoke());
    }

    /// <summary>Mostra a notificação (Android).</summary>
    static partial void Post(AlertItem a, string kind);
}

/// <summary>Últimos 5 minutos de uso (CPU/GPU/RAM/FPS), guardados pelo celular para a tela Desempenho.</summary>
public static class PerfHistory
{
    public const int Max = 300;
    static readonly object Gate = new();
    static readonly List<(DateTime At, float? Cpu, float? Gpu, float? Ram, float? Fps)> Items = new();

    public static void Add(StatusDto s)
    {
        if (s.Perf is not { } p) return;
        lock (Gate)
        {
            if (Items.Count > 0 && (DateTime.Now - Items[^1].At).TotalMilliseconds < 900) return;
            Items.Add((DateTime.Now, p.CpuLoad, p.GpuLoad, p.RamLoad, p.Fps));
            if (Items.Count > Max) Items.RemoveRange(0, Items.Count - Max);
        }
    }

    public static List<(DateTime At, float? Cpu, float? Gpu, float? Ram, float? Fps)> Snapshot()
    {
        lock (Gate) return Items.ToList();
    }
}
