using System.Globalization;
using System.Text.Json;

namespace ControleVentoinhas;

// =====================================================================================
//  Saúde do resfriamento (3.20), a parte que roda no PC (Windows e serviço do Linux).
//  Recebe cada leitura do hardware (thread da interface / laço do serviço) e cuida de:
//  desgaste das ventoinhas, teste de resfriamento "antes e depois", teto de barulho e
//  horas por mês. Contrato da API em docs/API-celular.md (seção "Saúde").
// =====================================================================================

/// <summary>Preferências da aba Saúde (config.json → "Saude").</summary>
public sealed class SaudePrefs
{
    public bool NoiseEnabled { get; set; }
    public float NoiseLimitDb { get; set; } = 38;
    public List<NoisePoint> NoisePoints { get; set; } = new();
    public DateTime? NoiseMeasuredAt { get; set; }
    public float NoiseReleaseTemp { get; set; } = 80;

    public void EnsureDefaults()
    {
        NoisePoints ??= new();
        NoisePoints.RemoveAll(p => p == null || !float.IsFinite(p.Pct) || !float.IsFinite(p.Db) || p.Pct < 0 || p.Pct > 100);
        NoisePoints.Sort((a, b) => a.Pct.CompareTo(b.Pct));
        NoiseLimitDb = float.IsFinite(NoiseLimitDb) ? Math.Clamp(NoiseLimitDb, 15, 90) : 38;
        NoiseReleaseTemp = float.IsFinite(NoiseReleaseTemp) ? Math.Clamp(NoiseReleaseTemp, 60, 95) : 80;
        if (NoisePoints.Count < 2) NoiseEnabled = false;
    }
}

/// <summary>Média da rotação de uma ventoinha num dia, num %.</summary>
public sealed class WearDay
{
    public string Fan { get; set; } = "";
    public string Date { get; set; } = "";
    public int Pct { get; set; }
    public double Sum { get; set; }
    public int N { get; set; }
}

public sealed class SaudeData
{
    public List<WearDay> Wear { get; set; } = new();
    public List<CoolingTestResult> Tests { get; set; } = new();
    public long NextId { get; set; } = 1;
    /// <summary>Último nível de desgaste avisado de cada ventoinha (para avisar uma vez só).</summary>
    public Dictionary<string, int> Warned { get; set; } = new();
}

/// <summary>Deixa todos os núcleos do processador ocupados (carga do teste de resfriamento).</summary>
public sealed class CpuStress : IDisposable
{
    volatile bool _stop;
    readonly List<Thread> _threads = new();

    public void Start()
    {
        _stop = false;
        for (int i = 0; i < Environment.ProcessorCount; i++)
        {
            var t = new Thread(Burn) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "Teste de resfriamento " + i };
            _threads.Add(t);
            t.Start(i);
        }
    }

    void Burn(object? seed)
    {
        // Conta de ponto flutuante sem parar (esquenta como um programa pesado, sem gastar memória)
        double a = 1.0001 + (int)seed! * 1e-6, b = 0.9999, c = 0;
        while (!_stop)
            for (int k = 0; k < 200_000; k++) { c += a * b; a = a * 1.0000001 % 3.0 + 1; b = Math.Sqrt(b + c % 7); }
        GC.KeepAlive(c);
    }

    public void Dispose()
    {
        _stop = true;
        foreach (var t in _threads) t.Join(500);
        _threads.Clear();
    }
}

/// <summary>A aba Saúde do lado do PC. Vive na thread da interface (Windows) ou no laço do serviço (Linux).</summary>
public sealed class CoolingHealth : IDisposable
{
    static readonly JsonSerializerOptions Opts = new() { WriteIndented = false };
    const int KeepDays = 200;
    const float StableSec = 20, StableBand = 1.5f;

    readonly AppConfig _cfg;
    readonly HardwareService _hw;
    readonly EnergyTracker? _energy;
    readonly Func<float?> _outdoor;
    readonly SaudeData _data;
    readonly object _fileLock = new();
    readonly Dictionary<string, (float Pct, DateTime Since)> _stable = new();
    readonly Dictionary<string, string> _fanNames = new();
    bool _dirty;
    DateTime _lastSave = DateTime.UtcNow, _lastWearCheck = DateTime.MinValue;

    // Teste em andamento
    Run? _run;
    sealed class Run
    {
        public required CoolingTestResult R;
        public DateTime Start;
        public readonly List<(double T, float Cpu, float? Gpu, float? Load, float? W, float? Clk)> S = new();
        public CpuStress? Stress;
        public double NextTrace;
        public string Phase = "repouso";
    }

    // Silêncio ao vivo
    float _trim;
    float? _liveDb;
    DateTime? _liveAt;
    DateTime _lastTrimStep = DateTime.MinValue, _lastDecay = DateTime.UtcNow;

    public static string FilePath => Path.Combine(AppConfig.Folder, "saude.json");
    public event Action<string, string>? Warn;
    /// <summary>Um teste terminou (título, texto).</summary>
    public event Action<string, string>? TestFinished;
    /// <summary>As preferências do Silêncio mudaram aqui (gravar a configuração).</summary>
    public event Action? PrefsChanged;

    public CoolingHealth(AppConfig cfg, HardwareService hw, EnergyTracker? energy, Func<float?> outdoor)
    {
        _cfg = cfg; _hw = hw; _energy = energy; _outdoor = outdoor;
        _data = Load() ?? new SaudeData();
        _data.Wear ??= new(); _data.Tests ??= new(); _data.Warned ??= new();
        _data.Wear.RemoveAll(w => w == null || string.IsNullOrEmpty(w.Fan));
        _data.Tests.RemoveAll(t => t == null);
        ApplyCap();
    }

    static SaudeData? Load()
    {
        try
        {
            if (!File.Exists(FilePath)) return null;
            return JsonSerializer.Deserialize<SaudeData>(File.ReadAllText(FilePath), Opts);
        }
        catch
        {
            try { File.Copy(FilePath, FilePath + ".bad", true); } catch { }
            return null;
        }
    }

    public void Save()
    {
        string json;
        lock (_data) json = JsonSerializer.Serialize(_data, Opts);
        lock (_fileLock)
        {
            try
            {
                Directory.CreateDirectory(AppConfig.Folder);
                string tmp = FilePath + ".tmp";
                File.WriteAllText(tmp, json);
                File.Move(tmp, FilePath, true);
                _dirty = false;
            }
            catch { }
        }
    }

    /// <summary>Uma leitura nova do hardware.</summary>
    public void OnSnapshot(HardwareSnapshot s)
    {
        try
        {
            SampleWear(s);
            StepTest(s);
            StepNoise();
            var now = DateTime.UtcNow;
            if (_dirty && (now - _lastSave).TotalMinutes >= 5) { _lastSave = now; Task.Run(Save); }
            if ((now - _lastWearCheck).TotalMinutes >= 30) { _lastWearCheck = now; CheckWear(); }
        }
        catch { /* a saúde nunca pode atrapalhar as ventoinhas */ }
    }

    // ================= Desgaste das ventoinhas =================

    void SampleWear(HardwareSnapshot s)
    {
        if (_hw.HoldPercent != null && _run == null) return;   // medindo barulho: muda de % a cada poucos segundos
        foreach (var f in s.Fans)
        {
            if (!f.Visible) continue;
            _fanNames[f.Id] = f.Name;
            float? pctN = f.ControlPercent ?? f.Applied;
            if (pctN is not float pct || !float.IsFinite(pct) || f.Rpm is not float rpm || rpm < 100 || f.Calibrating || f.ZeroRpm)
            {
                _stable.Remove(f.Id);
                continue;
            }
            if (!_stable.TryGetValue(f.Id, out var st) || Math.Abs(st.Pct - pct) > StableBand)
            {
                _stable[f.Id] = (pct, s.Time);
                continue;
            }
            if ((s.Time - st.Since).TotalSeconds < StableSec) continue;
            int bucket = (int)MathF.Round(pct / 5) * 5;
            if (Math.Abs(pct - bucket) > StableBand) continue;
            string date = s.Time.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            lock (_data)
            {
                var w = _data.Wear.FindLast(x => x.Fan == f.Id && x.Pct == bucket && x.Date == date);
                if (w == null)
                {
                    w = new WearDay { Fan = f.Id, Date = date, Pct = bucket };
                    _data.Wear.Add(w);
                    string cut = s.Time.AddDays(-KeepDays).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                    _data.Wear.RemoveAll(x => string.CompareOrdinal(x.Date, cut) < 0);
                }
                w.Sum += rpm; w.N++;
            }
            _dirty = true;
        }
    }

    /// <summary>Análise de cada ventoinha que tem leitura de rotação.</summary>
    public List<FanWearInfo> Wear()
    {
        var list = new List<FanWearInfo>();
        var snap = _hw.Latest;
        List<WearDay> all;
        lock (_data) all = _data.Wear.ToList();
        var ids = all.Select(w => w.Fan).Distinct().ToList();
        if (snap != null) foreach (var f in snap.Fans) if (f.Visible && f.Rpm != null && !ids.Contains(f.Id)) ids.Add(f.Id);
        foreach (var id in ids)
        {
            var reading = snap?.Fans.FirstOrDefault(f => f.Id == id);
            if (reading != null && !reading.Visible) continue;
            var info = new FanWearInfo
            {
                Id = id,
                Name = reading?.Name ?? _fanNames.GetValueOrDefault(id) ?? id,
                IsGpu = reading?.IsGpu ?? false,
            };
            // Compara no % que a ventoinha mais usou (em dias com pelo menos 30 leituras)
            var good = all.Where(w => w.Fan == id && w.N >= 30).ToList();
            var bucket = good.GroupBy(w => w.Pct).OrderByDescending(g => g.Count()).ThenByDescending(g => g.Sum(x => x.N)).FirstOrDefault();
            if (bucket != null) info.Percent = bucket.Key;
            var days = bucket?.OrderBy(w => w.Date, StringComparer.Ordinal)
                .Select(w => (DateTime.ParseExact(w.Date, "yyyy-MM-dd", CultureInfo.InvariantCulture), (float)(w.Sum / w.N), w.N)).ToList()
                ?? new();
            SaudeMath.AnalyzeWear(info, days);
            list.Add(info);
        }
        return list.OrderBy(f => f.IsGpu).ThenBy(f => f.Name, StringComparer.CurrentCulture).ToList();
    }

    void CheckWear()
    {
        foreach (var f in Wear())
        {
            int was = _data.Warned.GetValueOrDefault(f.Id);
            if (f.Level >= 1 && f.Level > was)
            {
                _data.Warned[f.Id] = f.Level;
                _dirty = true;
                Warn?.Invoke(f.Level == 2 ? $"{f.Name}: ventoinha gastando" : $"{f.Name}: rotação caindo", f.Text);
            }
            else if (f.Level == 0 && was > 0) { _data.Warned[f.Id] = 0; _dirty = true; }
        }
    }

    // ================= Teste de resfriamento =================

    public bool TestRunning => _run != null;

    /// <summary>Começa o teste. room = temperatura da sala digitada (°C). Devolve o erro, ou null.</summary>
    public string? StartTest(string? label, string? kind, float? room)
    {
        if (_run != null) return "Já tem um teste rodando.";
        var snap = _hw.Latest;
        if (snap == null || snap.Cpu is not float cpu) return "O processador não informa a temperatura: o teste não tem o que medir.";
        if (snap.SafetyActive) return "O PC está quente agora (segurança ligada). Espere esfriar.";
        if (cpu > _cfg.SafetyTemp - 20) return $"O processador está a {cpu:0} °C. Espere ele esfriar um pouco antes do teste.";
        if (_hw.Fans.Count == 0) return "Nenhuma ventoinha controlável: o teste precisa prender as ventoinhas num % fixo.";
        kind = kind is "antes" or "depois" ? kind : "outro";
        label = string.IsNullOrWhiteSpace(label) ? SaudeMath.KindName(kind) + " · " + DateTime.Now.ToString("dd/MM HH:mm") : label.Trim();
        if (label.Length > 60) label = label[..60];
        float? amb = room is float r && r is > 0 and < 50 ? r : null;
        string? src = amb != null ? "sala" : null;
        if (amb == null && _outdoor() is float o) { amb = o; src = "clima"; }
        var res = new CoolingTestResult
        {
            Id = 0, At = DateTime.Now, Label = label, Kind = kind, FanPercent = SaudeMath.TestFanPercent,
            Ambient = amb is float a ? MathF.Round(a, 1) : null, AmbientSource = src,
        };
        _run = new Run { R = res, Start = DateTime.UtcNow };
        _hw.Hold(SaudeMath.TestFanPercent, TimeSpan.FromSeconds(10), "Teste de resfriamento");
        return null;
    }

    public void CancelTest() => Finish("Teste cancelado.", false);

    public bool DeleteTest(long id)
    {
        bool ok;
        lock (_data) ok = _data.Tests.RemoveAll(t => t.Id == id) > 0;
        if (ok) { _dirty = true; Task.Run(Save); }
        return ok;
    }

    void StepTest(HardwareSnapshot s)
    {
        var run = _run;
        if (run == null) return;
        double t = (DateTime.UtcNow - run.Start).TotalSeconds;
        _hw.Hold(SaudeMath.TestFanPercent, TimeSpan.FromSeconds(10), "Teste de resfriamento");
        if (s.Cpu is float cpu)
        {
            run.S.Add((t, cpu, s.Gpu, s.CpuLoad, s.CpuW, s.CpuClockMhz));
            if (t >= run.NextTrace) { run.R.Trace.Add(MathF.Round(cpu, 1)); run.NextTrace += 5; }
            if (cpu >= _cfg.SafetyTemp - 3 || s.SafetyActive)
            {
                Finish($"Parou: o processador chegou a {cpu:0} °C, perto do limite de segurança. Isso já diz que o resfriamento precisa de atenção.", false);
                return;
            }
        }
        string phase = t < SaudeMath.IdleSec ? "repouso" : t < SaudeMath.IdleSec + SaudeMath.LoadSec ? "carga" : "esfriando";
        if (phase != run.Phase)
        {
            run.Phase = phase;
            if (phase == "carga") { run.Stress = new CpuStress(); run.Stress.Start(); }
            else if (phase == "esfriando") { run.Stress?.Dispose(); run.Stress = null; }
        }
        if (t >= SaudeMath.TotalSec) Finish(null, true);
    }

    void Finish(string? note, bool complete)
    {
        var run = _run;
        if (run == null) return;
        _run = null;
        run.Stress?.Dispose();
        _hw.Hold(null, TimeSpan.Zero, "");
        var r = run.R;
        var S = run.S;
        float? Avg(double from, double to, Func<(double T, float Cpu, float? Gpu, float? Load, float? W, float? Clk), float?> sel)
        {
            var v = S.Where(x => x.T >= from && x.T < to).Select(sel).Where(x => x is float f && float.IsFinite(f)).Select(x => x!.Value).ToList();
            return v.Count > 0 ? MathF.Round(v.Average(), 1) : null;
        }
        const double I = SaudeMath.IdleSec, L = SaudeMath.IdleSec + SaudeMath.LoadSec;
        r.IdleCpu = Avg(I - 60, I, x => x.Cpu);
        r.IdleGpu = Avg(I - 60, I, x => x.Gpu);
        r.IdleLoad = Avg(I - 60, I, x => x.Load);
        if (complete || S.Any(x => x.T >= L - 60))
        {
            r.LoadCpu = Avg(L - 120, L, x => x.Cpu);
            r.LoadGpu = Avg(L - 120, L, x => x.Gpu);
            r.CpuWatts = Avg(L - 120, L, x => x.W);
            r.CpuClock = Avg(L - 120, L, x => x.Clk);
        }
        var load = S.Where(x => x.T >= I && x.T < L).ToList();
        if (load.Count > 0) r.LoadCpuMax = MathF.Round(load.Max(x => x.Cpu), 1);
        if (complete)
        {
            float? end = Avg(L - 5, L, x => x.Cpu), after = Avg(L + 55, L + 65, x => x.Cpu);
            if (end is float e && after is float a) r.CoolDrop = MathF.Round(e - a, 1);
        }
        r.Complete = complete;
        if (note == null && r.IdleLoad is float il && il > 20) note = $"O PC estava em uso no repouso ({il:0}% do processador): o repouso pode ter ficado mais quente.";
        r.Note = note;
        if (!complete && (S.Count == 0 || S[^1].T < 60)) return;   // parou no primeiro minuto: não tem o que guardar
        lock (_data)
        {
            r.Id = _data.NextId++;
            _data.Tests.Add(r);
            if (_data.Tests.Count > 40) _data.Tests.RemoveAt(0);
        }
        _dirty = true;
        Task.Run(Save);
        string text = r.LoadCpu is float lc ? $"Processador: {r.IdleCpu:0} °C em repouso e {lc:0} °C em carga." : note ?? "";
        if (complete && Pair() is { } p && p.After.Id == r.Id) text = SaudeMath.Compare(p.Before, p.After).Text;
        TestFinished?.Invoke(complete ? "Teste de resfriamento pronto" : "Teste de resfriamento parou", text);
    }

    (CoolingTestResult Before, CoolingTestResult After)? Pair()
    {
        lock (_data) return SaudeMath.PickPair(_data.Tests.ToList());
    }

    // ================= Silêncio =================

    /// <summary>Muda o Silêncio (null = não muda). Devolve o erro, ou null.</summary>
    public string? SetNoise(bool? enabled, float? limit, List<NoisePoint>? points, float? release)
    {
        var p = _cfg.Saude;
        if (points != null)
        {
            var clean = points.Where(x => x != null && float.IsFinite(x.Pct) && float.IsFinite(x.Db) && x.Pct is >= 0 and <= 100 && x.Db is > 0 and < 140)
                .GroupBy(x => MathF.Round(x.Pct)).Select(g => new NoisePoint { Pct = g.Key, Db = MathF.Round(g.Average(x => x.Db), 1) })
                .OrderBy(x => x.Pct).ToList();
            if (clean.Count < 2) return "A medição precisa de pelo menos dois % diferentes.";
            p.NoisePoints = clean;
            p.NoiseMeasuredAt = DateTime.Now;
            _trim = 0;
        }
        if (limit is float l) p.NoiseLimitDb = Math.Clamp(l, 15, 90);
        if (release is float r) p.NoiseReleaseTemp = Math.Clamp(r, 60, 95);
        if (enabled is bool e)
        {
            if (e && p.NoisePoints.Count < 2) return "Meça o barulho com o celular primeiro.";
            p.NoiseEnabled = e;
            if (!e) _trim = 0;
        }
        if (limit != null) _trim = 0;
        ApplyCap();
        PrefsChanged?.Invoke();
        return null;
    }

    /// <summary>Barulho medido agora pelo celular (dB). Faz o ajuste fino do teto.</summary>
    public void Live(float db)
    {
        if (!float.IsFinite(db)) return;
        _liveDb = db; _liveAt = DateTime.Now;
        var p = _cfg.Saude;
        if (!p.NoiseEnabled || _hw.HoldPercent != null) return;
        var now = DateTime.UtcNow;
        if ((now - _lastTrimStep).TotalSeconds < 3) return;
        _lastTrimStep = now; _lastDecay = now;
        if (db > p.NoiseLimitDb + 1) _trim = Math.Max(-40, _trim - 2);
        else if (db < p.NoiseLimitDb - 2 && _trim < 15) _trim += 1;
        ApplyCap();
    }

    /// <summary>Prende as ventoinhas num % enquanto o celular mede (no máximo 20 s por vez; null = solta).</summary>
    public string? Hold(float? pct, float seconds)
    {
        if (_run != null) return "Tem um teste de resfriamento rodando.";
        _hw.Hold(pct, TimeSpan.FromSeconds(Math.Clamp(seconds, 1, 20)), "Medindo o barulho");
        return null;
    }

    void StepNoise()
    {
        // Sem o celular medindo há 5 minutos: o ajuste fino volta devagar para zero (1 ponto por minuto)
        if (_trim != 0 && (_liveAt == null || (DateTime.Now - _liveAt.Value).TotalMinutes >= 5) && (DateTime.UtcNow - _lastDecay).TotalSeconds >= 60)
        {
            _lastDecay = DateTime.UtcNow;
            _trim = _trim > 0 ? Math.Max(0, _trim - 1) : Math.Min(0, _trim + 1);
            ApplyCap();
        }
    }

    float? BaseCap() => _cfg.Saude is { NoiseEnabled: true, NoisePoints.Count: >= 2 } p ? SaudeMath.CapFor(p.NoisePoints, p.NoiseLimitDb) : null;

    void ApplyCap()
    {
        var p = _cfg.Saude;
        _hw.NoiseRelease = p.NoiseReleaseTemp;
        if (BaseCap() is float cap)
        {
            float lo = p.NoisePoints.Min(x => x.Pct);
            _hw.NoiseCap = Math.Clamp((cap >= 99.5f && _trim >= 0 ? 100 : cap) + _trim, lo, 100);
        }
        else _hw.NoiseCap = 100;
        _hw.RequestUpdate();
    }

    public NoiseInfo Noise()
    {
        var p = _cfg.Saude;
        var n = new NoiseInfo
        {
            Enabled = p.NoiseEnabled, LimitDb = p.NoiseLimitDb, Points = p.NoisePoints.ToList(), MeasuredAt = p.NoiseMeasuredAt,
            ReleaseTemp = p.NoiseReleaseTemp, Trim = _trim, LiveDb = _liveDb, LiveAt = _liveAt,
            Released = _hw.NoiseReleased, HoldPercent = _hw.HoldPercent,
            CapPercent = _hw.NoiseCap < 99.5f ? MathF.Round(_hw.NoiseCap) : null,
        };
        n.Text = n.Points.Count < 2 ? "Meça o barulho com o celular: ele sobe as ventoinhas aos poucos e ouve cada passo."
            : !n.Enabled ? "Limite desligado. As curvas funcionam normalmente."
            : n.CapPercent == null ? $"Até 100% as ventoinhas ficam abaixo de {n.LimitDb:0} dB: nada a segurar."
            : n.Released ? $"Quente demais (acima de {n.ReleaseTemp:0} °C): limite liberado até esfriar."
            : $"Curvas seguradas em até {n.CapPercent:0}% para ficar abaixo de {n.LimitDb:0} dB" + (Math.Abs(n.Trim) >= 1 ? $" (ajuste ao vivo {SaudeMath.Signed(n.Trim)}%)." : ".");
        return n;
    }

    // ================= Horas por mês =================

    public List<MonthUsage> Months(int count = 12)
    {
        var list = new List<MonthUsage>();
        if (_energy == null) return list;
        float tariff = _cfg.Energy.TariffKwh;
        var data = _energy.Data;
        void Add(IEnumerable<EnergyDay> days, string os, bool self)
        {
            foreach (var g in days.Where(d => d.Date.Length >= 7).GroupBy(d => d.Date[..7]))
            {
                double kwh = g.Sum(d => d.Wh) / 1000;
                list.Add(new MonthUsage
                {
                    Month = g.Key, Os = os, Self = self,
                    Hours = Math.Round(g.Sum(d => d.OnSec) / 3600, 2), Kwh = Math.Round(kwh, 3), Cost = Math.Round(kwh * tariff, 2),
                });
            }
        }
        Add(data.Days.ToList(), EnergyTracker.ThisOs, true);
        foreach (var o in data.Others.ToList()) Add(o.Days.ToList(), string.IsNullOrEmpty(o.Os) ? "Outro sistema" : o.Os, false);
        var months = list.Select(m => m.Month).Distinct().OrderByDescending(m => m, StringComparer.Ordinal).Take(count).ToHashSet();
        return list.Where(m => months.Contains(m.Month)).OrderBy(m => m.Month, StringComparer.Ordinal).ThenBy(m => !m.Self).ToList();
    }

    // ================= Tudo junto =================

    public SaudeInfo Info()
    {
        var info = new SaudeInfo
        {
            Fans = Wear(), Noise = Noise(), Months = Months(), TariffKwh = _cfg.Energy.TariffKwh, ThisOs = EnergyTracker.ThisOs,
        };
        lock (_data) info.Tests = _data.Tests.OrderByDescending(t => t.At).ToList();
        if (Pair() is { } p) info.Compare = SaudeMath.Compare(p.Before, p.After);
        if (_run is { } run)
        {
            double t = (DateTime.UtcNow - run.Start).TotalSeconds;
            info.Running = new CoolingTestRun
            {
                Label = run.R.Label, Kind = run.R.Kind, Phase = run.Phase, Elapsed = (int)t, Total = SaudeMath.TotalSec,
                Cpu = run.S.Count > 0 ? run.S[^1].Cpu : null, Trace = run.R.Trace.ToList(),
            };
        }
        return info;
    }

    public void Dispose()
    {
        if (_run != null) Finish("O programa fechou durante o teste.", false);
        Save();
    }
}
