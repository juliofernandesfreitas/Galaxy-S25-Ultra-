using System.Collections.Concurrent;
using System.Diagnostics;

namespace ControleVentoinhas;

// =====================================================================================
//  RGB da placa-mãe (ASUS Aura e o que estiver nos conectores RGB/ARGB), pelo OpenRGB.
//  Uma linha própria conversa com o servidor SDK do OpenRGB e acende os LEDs com o efeito
//  escolhido; o desenho do gabinete usa a mesma conta (CaseLights), então o painel do PC
//  e do celular mostra o que as luzes mostram. Windows e Linux (mesmo código).
// =====================================================================================

/// <summary>Preferências das luzes RGB (salvas no config.json).</summary>
public class RgbPrefs
{
    /// <summary>Integração ligada (conecta no OpenRGB).</summary>
    public bool Enabled { get; set; }
    public RgbEffect Effect { get; set; } = RgbEffect.Static;
    /// <summary>"#RRGGBB"</summary>
    public string Color { get; set; } = "#00B4FF";
    /// <summary>0 a 100 %.</summary>
    public int Brightness { get; set; } = 100;
    /// <summary>0 a 100 % (Respirando e Onda).</summary>
    public int Speed { get; set; } = 50;
    /// <summary>Temperatura que o efeito Temperatura segue (virtual:cpu, virtual:gpu, virtual:max ou um sensor).</summary>
    public string TempSource { get; set; } = TempIds.Max;
    /// <summary>Pisca em vermelho enquanto houver aviso de temperatura (vale até com o efeito Livre).</summary>
    public bool AlertFlash { get; set; } = true;
    /// <summary>Apaga as luzes no horário da noite.</summary>
    public bool NightOff { get; set; }
    public string NightFrom { get; set; } = "23:00";
    public string NightTo { get; set; } = "07:00";
    /// <summary>As luzes do gabinete no desenho (PC e celular) seguem as cores de verdade.</summary>
    public bool CaseMirror { get; set; } = true;
    public string Host { get; set; } = "127.0.0.1";
    public int Port { get; set; } = OpenRgbClient.DefaultPort;
    /// <summary>Abre o OpenRGB (com o servidor) sozinho se ele estiver fechado.</summary>
    public bool StartOpenRgb { get; set; } = true;
    /// <summary>Caminho do OpenRGB escolhido pelo usuário (null = procurar nos lugares de sempre).</summary>
    public string? OpenRgbPath { get; set; }
    /// <summary>Aparelhos (nome|local no OpenRGB) que a Central do PC não mexe.</summary>
    public List<string> Excluded { get; set; } = new();

    public void EnsureDefaults()
    {
        Excluded ??= new();
        if (RgbColor.Parse(Color) == null) Color = "#00B4FF";
        Brightness = Math.Clamp(Brightness, 0, 100);
        Speed = Math.Clamp(Speed, 0, 100);
        if (string.IsNullOrWhiteSpace(TempSource)) TempSource = TempIds.Max;
        if (!PowerPrefs.TryTime(NightFrom, out _)) NightFrom = "23:00";
        if (!PowerPrefs.TryTime(NightTo, out _)) NightTo = "07:00";
        if (string.IsNullOrWhiteSpace(Host)) Host = "127.0.0.1";
        Port = Port is > 0 and < 65536 ? Port : OpenRgbClient.DefaultPort;
        if (!Enum.IsDefined(Effect)) Effect = RgbEffect.Static;
    }

    public RgbPrefs Clone()
    {
        var c = (RgbPrefs)MemberwiseClone();
        c.Excluded = new List<string>(Excluded ?? new());
        return c;
    }

    /// <summary>Agora está no horário de apagar?</summary>
    public bool NightNow(DateTime now)
    {
        if (!NightOff || !PowerPrefs.TryTime(NightFrom, out var a) || !PowerPrefs.TryTime(NightTo, out var b) || a == b) return false;
        var t = now.TimeOfDay;
        return a < b ? t >= a && t < b : t >= a || t < b;
    }
}

public sealed record RgbZoneInfo(int Index, string Name, int Leds, int Min, int Max);
public sealed record RgbDeviceInfo(string Key, string Name, string Type, bool Included, int Leds, string Mode, IReadOnlyList<RgbZoneInfo> Zones);

/// <summary>Situação da integração. State: off, starting, missing, noServer, searching, connected, error.</summary>
public sealed record RgbStatus(string State, string Message, IReadOnlyList<RgbDeviceInfo> Devices, bool Controlling = false,
    uint Protocol = 0, float? Temp = null, bool AlertNow = false, bool NightNow = false, string? Live = null,
    bool ArmouryRunning = false, string? OpenRgbPath = null)
{
    public static readonly RgbStatus Off = new("off", "Integração com o RGB desligada.", Array.Empty<RgbDeviceInfo>());
    public bool Connected => State == "connected";
}

public sealed class RgbService : IDisposable
{
    public const string ClientName = "Central do PC";
    /// <summary>LEDs que um conector ARGB vazio (0 LEDs no OpenRGB) recebe ao ligar o controle.</summary>
    public const int DefaultArgbLeds = 60;

    readonly HardwareService _hw;
    readonly Thread _thread;
    readonly AutoResetEvent _wake = new(false);
    readonly ConcurrentQueue<(Func<string?> Run, TaskCompletionSource<string?> Done)> _cmds = new();
    volatile RgbPrefs _p;
    volatile RgbStatus _status = RgbStatus.Off;
    volatile RgbLook? _caseLook;
    volatile bool _stop;

    // Só a linha das luzes mexe nisto
    OpenRgbClient? _c;
    List<OrgbDevice> _devs = new();
    bool _controlling;
    RgbLook? _lastLook;
    readonly Dictionary<string, Original> _orig = new();
    readonly Dictionary<string, Sent> _sent = new();
    float? _temp;
    double _tempAt, _reloadAt, _nextTry, _armouryAt;
    bool _armoury;
    Process? _launched;
    double _launchedAt = -1000;
    int _fails;
    RgbColor[] _buf = Array.Empty<RgbColor>();

    sealed class Original { public int Mode; public RgbColor[] ModeColors = Array.Empty<RgbColor>(); public RgbColor[] Leds = Array.Empty<RgbColor>(); }
    sealed class Sent { public int Mode = -1; public RgbColor Color; public double At = -100; public RgbColor[]? Leds; }

    /// <summary>A situação mudou (ligou, achou aparelhos, caiu). Chega pela linha das luzes.</summary>
    public event Action? StatusChanged;

    public RgbService(HardwareService hw, RgbPrefs prefs)
    {
        _hw = hw;
        _p = prefs.Clone();
        _thread = new Thread(Loop) { IsBackground = true, Name = "Luzes RGB", Priority = ThreadPriority.BelowNormal };
        _thread.Start();
    }

    public RgbStatus Status => _status;
    /// <summary>O que o desenho do gabinete mostra (null = cores enfeitadas de sempre).</summary>
    public RgbLook? CaseLook => _caseLook;

    /// <summary>Novas preferências (feitas na interface ou pelo celular).</summary>
    public void Apply(RgbPrefs prefs)
    {
        _p = prefs.Clone();
        _wake.Set();
    }

    /// <summary>Muda quantos LEDs tem um conector (o OpenRGB guarda). Devolve o erro, ou null.</summary>
    public Task<string?> ResizeZone(string deviceKey, int zone, int leds) => Command(() =>
    {
        var d = _devs.FirstOrDefault(x => x.Key == deviceKey);
        if (d == null) return "Esse aparelho não está mais no OpenRGB.";
        if (zone < 0 || zone >= d.Zones.Length) return "Essa parte do aparelho não existe.";
        var z = d.Zones[zone];
        if (!z.Resizable) return $"\"{z.Name}\" tem um número fixo de LEDs.";
        leds = Math.Clamp(leds, z.LedsMin, z.LedsMax);
        _c!.ResizeZone(d, zone, leds);
        Reload();
        return null;
    });

    /// <summary>Desconecta e procura o OpenRGB de novo agora.</summary>
    public Task<string?> Reconnect() => Command(() => { Drop(restore: false); _nextTry = 0; _fails = 0; return null; }, needsClient: false);

    Task<string?> Command(Func<string?> f, bool needsClient = true)
    {
        var done = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _cmds.Enqueue((() => needsClient && _c == null ? "O OpenRGB não está conectado." : f(), done));
        _wake.Set();
        return done.Task;
    }

    public void Dispose()
    {
        _stop = true;
        _wake.Set();
        _thread.Join(3000);
    }

    // =================== Linha das luzes ===================

    static double Now => CaseLights.Now;

    void Loop()
    {
        while (!_stop)
        {
            int sleep;
            try { sleep = Step(_p); }
            catch (Exception e)
            {
                Drop(restore: false);
                _nextTry = Now + 3;
                SetStatus(new RgbStatus("error", "A conexão com o OpenRGB caiu: " + e.Message + " Tentando de novo…", Array.Empty<RgbDeviceInfo>()));
                sleep = 1000;
            }
            _wake.WaitOne(sleep);
        }
        try { Freeze(); } catch { }
        Drop(restore: false);
        while (_cmds.TryDequeue(out var c)) c.Done.TrySetResult("O programa está fechando.");
    }

    int Step(RgbPrefs p)
    {
        while (_cmds.TryDequeue(out var cmd))
        {
            try { cmd.Done.TrySetResult(cmd.Run()); }
            catch (Exception e) { cmd.Done.TrySetResult("Não deu certo: " + e.Message); if (e is IOException) throw; }
        }

        if (!p.Enabled)
        {
            if (_c != null) { try { Restore(); } catch { } Drop(restore: false); }
            Publish(null);
            SetStatus(RgbStatus.Off);
            return 1000;
        }

        if (OperatingSystem.IsWindows() && Now >= _armouryAt)
        {
            _armouryAt = Now + 30;
            _armoury = ArmouryCrate.LightingRunning();
        }

        if (_c == null)
        {
            Publish(null);
            if (Now < _nextTry) return 250;
            if (!TryConnect(p)) return 500;
        }
        var c = _c!;
        c.Poll();
        if (c.ListChanged) Reload();

        var snap = _hw.Latest;
        var look = Compute(p, snap);
        bool control = look.Effect != RgbEffect.Free || look.Alert;

        if (!control)
        {
            if (_controlling) Restore();
            if (Now - _reloadAt > 3) Reload();   // acompanha o que outro programa mudar
            Publish(p.CaseMirror ? Mirror() : null);
            SetConnected(p, look);
            return 150;
        }

        if (!_controlling) TakeControl(p);
        // Aparelho tirado da lista agora: devolve como estava
        foreach (var d in _devs)
            if (p.Excluded.Contains(d.Key) && _orig.ContainsKey(d.Key)) RestoreOne(d);

        double t = Now;
        foreach (var d in _devs)
            if (!p.Excluded.Contains(d.Key)) Paint(d, look, t);
        _lastLook = look;
        Publish(p.CaseMirror ? look : null);
        SetConnected(p, look);
        return look.Animated ? 33 : look.Effect == RgbEffect.Temperature ? 100 : 250;
    }

    RgbLook Compute(RgbPrefs p, HardwareSnapshot? snap)
    {
        // Média da temperatura (~2,5 s): a cor anda devagar, sem pular com os picos do Ryzen
        float? raw = snap?.ReadTemp(p.TempSource);
        double now = Now;
        if (raw is float r && float.IsFinite(r))
        {
            float k = _temp == null ? 1 : (float)Math.Clamp((now - _tempAt) / 2.5, 0, 1);
            _temp = _temp is float prev ? prev + (r - prev) * k : r;
        }
        _tempAt = now;
        bool alert = p.AlertFlash && snap != null && (snap.SafetyActive || snap.AlertsActive.Count > 0);
        return new RgbLook(p.Effect, RgbColor.Parse(p.Color) ?? new RgbColor(0, 180, 255), p.Brightness / 100f, p.Speed / 100f,
            p.Effect == RgbEffect.Temperature && _temp is float tv ? MathF.Round(tv, 1) : null, alert, p.NightNow(DateTime.Now));
    }

    bool TryConnect(RgbPrefs p)
    {
        try
        {
            _c = OpenRgbClient.Connect(p.Host, p.Port, ClientName);
            _fails = 0;
            _controlling = false;
            _orig.Clear(); _sent.Clear();
            Reload();
            return true;
        }
        catch (Exception e)
        {
            _c = null;
            _fails++;
            _nextTry = Now + Math.Min(5, 1 + _fails);
            bool local = OpenRgbLauncher.IsLocal(p.Host);
            bool ours = _launched is { HasExited: false };
            if (local && !ours && OpenRgbLauncher.IsRunning())
            {
                SetStatus(Fail("noServer", "O OpenRGB está aberto, mas sem o servidor SDK. No OpenRGB, abra a aba \"SDK Server\" e clique em \"Start Server\" " +
                    "(ou feche o OpenRGB: a Central do PC abre ele do jeito certo)."));
                return false;
            }
            if (local && p.StartOpenRgb)
            {
                if (ours)
                {
                    SetStatus(Fail("starting", Now - _launchedAt < 40
                        ? "Abrindo o OpenRGB… (na primeira vez ele demora uns segundos procurando os aparelhos)"
                        : $"O OpenRGB abriu, mas o servidor dele ainda não respondeu na porta {p.Port}…"));
                    return false;
                }
                if (OpenRgbLauncher.Find(p.OpenRgbPath) is not string exe)
                {
                    SetStatus(Fail("missing", OperatingSystem.IsWindows()
                        ? "Não achei o OpenRGB neste PC. Baixe em openrgb.org, descompacte e mostre onde ficou o OpenRGB.exe (ou deixe em Arquivos de Programas\\OpenRGB)."
                        : "Não achei o OpenRGB neste PC. Instale o pacote openrgb (ou o AppImage do site openrgb.org) e mostre onde ele ficou."));
                    return false;
                }
                if (Now - _launchedAt > 20)
                {
                    string? err = OpenRgbLauncher.Launch(exe, p.Port, out _launched);
                    _launchedAt = Now;
                    _nextTry = Now + 3;
                    SetStatus(Fail(err == null ? "starting" : "error", err ?? "Abrindo o OpenRGB…", exe));
                    return false;
                }
            }
            SetStatus(Fail("searching", $"Procurando o OpenRGB{(local ? "" : $" em {p.Host}:{p.Port}")}… ({e.Message})"));
            return false;
        }
    }

    RgbStatus Fail(string state, string msg, string? path = null) =>
        new(state, msg, Array.Empty<RgbDeviceInfo>(), ArmouryRunning: _armoury, OpenRgbPath: path ?? OpenRgbLauncher.Find(_p.OpenRgbPath));

    /// <summary>Lê de novo a lista de aparelhos (e guarda como cada um estava, se a Central já estiver controlando).</summary>
    void Reload()
    {
        if (_c == null) return;
        _devs = _c.Controllers();
        _reloadAt = Now;
        var keys = _devs.Select(d => d.Key).ToHashSet();
        foreach (var k in _sent.Keys.Where(k => !keys.Contains(k)).ToList()) _sent.Remove(k);
        if (_controlling)
            foreach (var d in _devs.ToList())
                if (!_p.Excluded.Contains(d.Key) && !_orig.ContainsKey(d.Key)) Prepare(d);
    }

    void TakeControl(RgbPrefs p)
    {
        _controlling = true;
        _sent.Clear();
        foreach (var d in _devs.ToList())
            if (!p.Excluded.Contains(d.Key)) Prepare(d);
    }

    /// <summary>Guarda como o aparelho estava e dá LEDs aos conectores ARGB vazios (senão nada acende neles).</summary>
    void Prepare(OrgbDevice d)
    {
        _orig[d.Key] = new Original
        {
            Mode = d.ActiveMode,
            ModeColors = d.Active?.Colors.ToArray() ?? Array.Empty<RgbColor>(),
            Leds = d.Colors.ToArray(),
        };
        bool resized = false;
        foreach (var z in d.Zones)
            if (z.Resizable && z.LedsCount == 0 && z.LedsMax > 0)
            {
                _c!.ResizeZone(d, z.Index, Math.Min(DefaultArgbLeds, z.LedsMax));
                resized = true;
            }
        if (resized)
        {
            var fresh = _c!.Controller(d.Index);
            int i = _devs.IndexOf(d);
            if (i >= 0) _devs[i] = fresh;
        }
    }

    void Paint(OrgbDevice d, RgbLook look, double t)
    {
        var c = _c!;
        if (!_sent.TryGetValue(d.Key, out var s)) _sent[d.Key] = s = new Sent();
        // Uma cor parada: o modo "Static"/"Off" da própria placa (pouca conversa no USB). O que anda vai quadro a quadro.
        if (look.Uniform && (!look.Animated || d.Direct == null))
        {
            var col = look.At(0, t);
            if (col.IsBlack && d.Off is { } off)
            {
                if (s.Mode != off.Index || t - s.At > 10) { c.UpdateMode(d, off); s.Mode = off.Index; s.At = t; s.Leds = null; }
                return;
            }
            if (d.Static is { } st)
            {
                bool changed = s.Mode != st.Index || RgbColor.Distance(s.Color, col) >= 2;
                if ((changed && t - s.At >= 0.09) || t - s.At > 5)
                {
                    c.UpdateMode(d, st, new[] { col });
                    s.Mode = st.Index; s.Color = col; s.At = t; s.Leds = null;
                }
                return;
            }
        }
        if (d.Direct is { } dm && d.LedCount > 0)
        {
            if (s.Mode != dm.Index) { c.UpdateMode(d, dm); s.Mode = dm.Index; s.Leds = null; }
            if (_buf.Length != d.LedCount) _buf = new RgbColor[d.LedCount];
            int n = d.LedCount;
            for (int i = 0; i < n; i++) _buf[i] = look.At(n <= 1 ? 0 : i / (float)(n - 1), t);
            if (s.Leds == null || s.Leds.Length != n || !s.Leds.AsSpan().SequenceEqual(_buf) || t - s.At > 2)
            {
                c.UpdateLeds(d, _buf);
                s.Leds = (RgbColor[])_buf.Clone();
                s.At = t;
            }
            return;
        }
        // Sem cor por LED: o modo de uma cor só que tiver (ex.: "Static"), no máximo 10 vezes por segundo
        if ((d.Static ?? d.Modes.FirstOrDefault(m => m.OneColor)) is { } one)
        {
            var col = look.At(0.5f, t);
            if (((s.Mode != one.Index || RgbColor.Distance(s.Color, col) >= 2) && t - s.At >= 0.1) || t - s.At > 5)
            {
                c.UpdateMode(d, one, new[] { col });
                s.Mode = one.Index; s.Color = col; s.At = t;
            }
        }
    }

    /// <summary>Volta todos os aparelhos ao modo de antes (efeito Livre ou integração desligada).</summary>
    void Restore()
    {
        foreach (var d in _devs.ToList())
            if (_orig.ContainsKey(d.Key)) RestoreOne(d);
        _orig.Clear();
        _sent.Clear();
        _controlling = false;
        _lastLook = null;
    }

    void RestoreOne(OrgbDevice d)
    {
        if (!_orig.Remove(d.Key, out var o) || _c == null) return;
        _sent.Remove(d.Key);
        if (o.Mode < 0 || o.Mode >= d.Modes.Length) return;
        var m = d.Modes[o.Mode];
        if (m.PerLed && o.Leds.Length == d.LedCount && d.LedCount > 0)
        {
            _c.UpdateMode(d, m);
            _c.UpdateLeds(d, o.Leds);
        }
        else _c.UpdateMode(d, m, o.ModeColors.Length == m.Colors.Length ? o.ModeColors : null);
    }

    /// <summary>Ao fechar: um efeito que anda (respirando, onda) para numa cor cheia, não num quadro qualquer.</summary>
    void Freeze()
    {
        if (_c == null || !_controlling || _lastLook is not { Animated: true } look || look.Alert) return;
        var still = look with { Effect = RgbEffect.Static };
        foreach (var d in _devs)
            if (!_p.Excluded.Contains(d.Key)) Paint(d, still, Now + 100);
    }

    void Drop(bool restore)
    {
        if (restore && _c != null) { try { Restore(); } catch { } }
        try { _c?.Dispose(); } catch { }
        _c = null;
        _devs = new();
        _controlling = false;
        _orig.Clear();
        _sent.Clear();
    }

    /// <summary>Com o efeito Livre: o desenho mostra a cor que a placa já tem (se der para saber).</summary>
    RgbLook? Mirror()
    {
        var d = _devs.Where(x => !_p.Excluded.Contains(x.Key)).OrderBy(x => x.Type == 0 ? 0 : 1).FirstOrDefault();
        if (d?.Active is not { } m) return null;
        if (m.Is("Off")) return new RgbLook(RgbEffect.Off, RgbColor.Black);
        if (m.OneColor && m.Colors.Length > 0)
            return new RgbLook(m.Is("Breathing") ? RgbEffect.Breathing : RgbEffect.Static, m.Colors[0]);
        if (m.PerLed && d.Colors.Length > 0)
        {
            int r = 0, g = 0, b = 0, n = 0;
            foreach (var c in d.Colors) if (!c.IsBlack) { r += c.R; g += c.G; b += c.B; n++; }
            return n == 0 ? new RgbLook(RgbEffect.Off, RgbColor.Black) : new RgbLook(RgbEffect.Static, new RgbColor((byte)(r / n), (byte)(g / n), (byte)(b / n)));
        }
        return null;   // efeito próprio da placa (arco-íris etc.): o desenho fica com as cores de sempre
    }

    void Publish(RgbLook? look)
    {
        _caseLook = look;
        CaseLights.Look = look;
    }

    void SetConnected(RgbPrefs p, RgbLook look)
    {
        var devs = _devs.Select(d => new RgbDeviceInfo(d.Key, d.Name, OrgbDevice.TypeName(d.Type), !p.Excluded.Contains(d.Key), d.LedCount,
            d.Active?.Name ?? "", d.Zones.Select(z => new RgbZoneInfo(z.Index, z.Name, z.LedsCount, z.LedsMin, z.LedsMax)).ToList())).ToList();
        int used = devs.Count(d => d.Included);
        string msg = devs.Count == 0
            ? "Conectado ao OpenRGB, mas ele não achou nenhum aparelho. Feche a Armoury Crate (ela segura a placa) e reinicie o OpenRGB."
            : look.Effect == RgbEffect.Free && !look.Alert
                ? $"Conectado ao OpenRGB · {devs.Count} aparelho(s) · efeito Livre (a Central não mexe nas luzes)"
                : $"Conectado ao OpenRGB · controlando {used} de {devs.Count} aparelho(s)";
        var live = look.Effect == RgbEffect.Free && !look.Alert ? _caseLook?.At(0, Now) : look.At(0, Now);
        SetStatus(new RgbStatus("connected", msg, devs, _controlling, _c?.Protocol ?? 0,
            look.Effect == RgbEffect.Temperature ? look.Temp : null, look.Alert, look.Dark, live?.Hex, _armoury, OpenRgbLauncher.Find(p.OpenRgbPath)));
    }

    void SetStatus(RgbStatus s)
    {
        var old = _status;
        _status = s;
        // Avisa a interface só quando algo que ela mostra mudou (a cor ao vivo e a temperatura mudam toda hora)
        if (old.State != s.State || old.Message != s.Message || old.Controlling != s.Controlling || old.AlertNow != s.AlertNow
            || old.NightNow != s.NightNow || old.ArmouryRunning != s.ArmouryRunning || !old.Devices.SequenceEqual(s.Devices, DeviceEq.I))
            try { StatusChanged?.Invoke(); } catch { }
    }

    sealed class DeviceEq : IEqualityComparer<RgbDeviceInfo>
    {
        public static readonly DeviceEq I = new();
        public bool Equals(RgbDeviceInfo? a, RgbDeviceInfo? b) =>
            a != null && b != null && a.Key == b.Key && a.Included == b.Included && a.Leds == b.Leds && a.Mode == b.Mode && a.Zones.SequenceEqual(b.Zones);
        public int GetHashCode(RgbDeviceInfo d) => d.Key.GetHashCode();
    }
}

/// <summary>Acha e abre o OpenRGB com o servidor SDK ligado.</summary>
public static class OpenRgbLauncher
{
    public static bool IsLocal(string host) =>
        host is "127.0.0.1" or "localhost" or "::1" || string.IsNullOrWhiteSpace(host);

    public static bool IsRunning()
    {
        try { return Process.GetProcessesByName("OpenRGB").Length > 0 || Process.GetProcessesByName("openrgb").Length > 0; }
        catch { return false; }
    }

    /// <summary>Caminho do OpenRGB: o escolhido, ou o primeiro que existir nos lugares de sempre.</summary>
    public static string? Find(string? chosen)
    {
        if (!string.IsNullOrWhiteSpace(chosen) && File.Exists(chosen)) return chosen;
        foreach (var p in Candidates())
            if (File.Exists(p)) return p;
        return null;
    }

    static IEnumerable<string> Candidates()
    {
        if (OperatingSystem.IsWindows())
        {
            foreach (var root in new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                         Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs") })
            {
                if (string.IsNullOrEmpty(root)) continue;
                yield return Path.Combine(root, "OpenRGB", "OpenRGB.exe");
            }
            // O zip do site descompactado em Downloads ou na Área de Trabalho ("OpenRGB Windows 64-bit\OpenRGB.exe")
            foreach (var root in new[] { Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"), Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                         Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles) })
            {
                string[] dirs;
                try { dirs = Directory.Exists(root) ? Directory.GetDirectories(root, "OpenRGB*") : Array.Empty<string>(); }
                catch { continue; }
                foreach (var dir in dirs)
                {
                    yield return Path.Combine(dir, "OpenRGB.exe");
                    yield return Path.Combine(dir, "OpenRGB Windows 64-bit", "OpenRGB.exe");
                }
            }
        }
        else
        {
            yield return "/usr/bin/openrgb";
            yield return "/usr/local/bin/openrgb";
            yield return "/var/lib/flatpak/exports/bin/org.openrgb.OpenRGB";
        }
    }

    /// <summary>Abre o OpenRGB com o servidor (no Windows minimizado perto do relógio; no Linux sem janela). Devolve o erro, ou null.</summary>
    public static string? Launch(string exe, int port, out Process? proc)
    {
        proc = null;
        try
        {
            var psi = new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe) ?? "" };
            psi.ArgumentList.Add("--server");
            if (port != OpenRgbClient.DefaultPort) { psi.ArgumentList.Add("--server-port"); psi.ArgumentList.Add(port.ToString()); }
            if (OperatingSystem.IsWindows()) psi.ArgumentList.Add("--startminimized");
            else { psi.RedirectStandardOutput = true; psi.RedirectStandardError = true; }
            proc = Process.Start(psi);
            if (proc != null && !OperatingSystem.IsWindows())
            {
                // Não deixa a saída do OpenRGB encher o cano (ele escreve bastante na detecção)
                proc.OutputDataReceived += (_, _) => { };
                proc.ErrorDataReceived += (_, _) => { };
                proc.BeginOutputReadLine();
                proc.BeginErrorReadLine();
            }
            return proc == null ? "Não consegui abrir o OpenRGB." : null;
        }
        catch (Exception e) { return "Não consegui abrir o OpenRGB: " + e.Message; }
    }
}

/// <summary>Serviço de luzes da Armoury Crate ("LightingService"), que briga com o OpenRGB pela placa (só Windows).</summary>
public static class ArmouryCrate
{
    public const string Service = "LightingService";

    public static bool LightingRunning()
    {
        if (!OperatingSystem.IsWindows()) return false;
        var (ok, output) = Sc("query " + Service);
        return ok && output.Contains("RUNNING", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Para o serviço e deixa ele manual (não volta sozinho com o Windows). Devolve o erro, ou null.</summary>
    public static string? StopLighting()
    {
        if (!OperatingSystem.IsWindows()) return "Isso só existe no Windows.";
        Sc($"config {Service} start= demand");
        var (ok, output) = Sc("stop " + Service);
        if (ok || !LightingRunning()) return null;
        return "Não consegui parar o serviço de luzes da Armoury Crate: " + output.Trim();
    }

    static (bool ok, string output) Sc(string args)
    {
        try
        {
            var psi = new ProcessStartInfo("sc.exe", args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            using var p = Process.Start(psi)!;
            string o = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
            p.WaitForExit(5000);
            return (p.ExitCode == 0, o);
        }
        catch (Exception e) { return (false, e.Message); }
    }
}
