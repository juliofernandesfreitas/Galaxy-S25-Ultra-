namespace ControleVentoinhas;

// =====================================================================================
//  Controle do monitor por DDC/CI (3.30): junta o MonitorBackend (Windows: dxva2.dll, Linux: ddcutil)
//  com as regras de segurança. As rotas ficam em RemoteApiMonitors.cs. Contrato em docs/API-celular.md.
// =====================================================================================

public enum MonitorScanStatus { Ok, Missing, NoBus, Error }

/// <summary>O que o MonitorBackend achou. `Message` explica o problema quando não é Ok (ou quando não achou nenhum).</summary>
public sealed record MonitorScanResult(MonitorScanStatus Status, string? Message, List<RawMonitor> Monitors, List<string> Invalid);

/// <summary>Erro de pedido ao monitor: vira {"error":"..."} com o código (400, 404, 409).</summary>
public sealed class MonitorException(int code, string message) : Exception(message)
{
    public int Code { get; } = code;
}

public sealed class MonitorEntry
{
    public required string Id { get; init; }
    public required RawMonitor Raw { get; init; }
    public string Name => MonitorModel.DisplayName(Raw);
    /// <summary>Recurso → valores aceitos, como o monitor informou; null se não informou (comum no Linux).</summary>
    public Dictionary<int, List<int>>? Caps { get; init; }
    /// <summary>Modo de imagem (0xDC) e recursos do fabricante que se tenta ler e mudar.</summary>
    public int[] ExtraCodes => MonitorModel.ExtraCodes(Caps);
    /// <summary>Última leitura: guarda o máximo dos recursos contínuos e quais o monitor tem. Só mexe com a trava do MonitorHub.</summary>
    internal Dictionary<int, VcpReading> Last = new();
    internal bool Probed;
}

public sealed class MonitorView
{
    public required MonitorEntry Entry { get; init; }
    public bool Ok { get; set; }
    public string? Error { get; set; }
    public Dictionary<int, VcpReading> Values { get; set; } = new();
    public List<(int Value, string Name)> InputOptions { get; set; } = [];
    public bool InputOptionsKnown { get; set; }
    /// <summary>Modo de imagem (0xDC) e recursos do fabricante que o monitor respondeu: código → leitura e valores aceitos (vazio se não informou).</summary>
    public List<(int Code, VcpReading Reading, List<int> Options)> Extras { get; set; } = [];
    /// <summary>O monitor ainda não confirmou a mudança (entrada e energia demoram segundos para valer).</summary>
    public bool Settling { get; set; }
}

public sealed class MonitorScan
{
    public bool Supported { get; init; }
    public string Backend { get; init; } = MonitorBackend.Name;
    public string? Reason { get; init; }
    public List<MonitorEntry> Monitors { get; init; } = [];
    /// <summary>Monitores que o sistema vê mas que não responderam ao DDC/CI.</summary>
    public List<string> Invalid { get; init; } = [];
    public DateTime At { get; init; } = DateTime.Now;
}

public sealed class MonitorChange
{
    public int? Brightness, Contrast, Volume;   // 0 a 100
    public int? Input;                          // código MCCS
    public string? Power;                       // "on" ou "off"
    /// <summary>Modo de imagem (0xDC) e recursos do fabricante: código → valor bruto.</summary>
    public Dictionary<int, int> Extras = new();
    public bool Confirm, Force;
    public bool HasChange => Brightness != null || Contrast != null || Volume != null || Input != null || Power != null || Extras.Count > 0;
}

public static class MonitorHub
{
    /// <summary>Uma conversa por vez com os monitores (o DDC/CI não aguenta pedidos ao mesmo tempo).</summary>
    static readonly object Gate = new();
    static readonly object ScanLock = new();
    static Task<MonitorScan>? _scan;
    static long _scanAt;
    const long ScanTtlMs = 10 * 60_000;

    /// <summary>Procura os monitores (e o que cada um aceita). Cache de 10 min; `fresh` procura de novo. Roda programa: devagar no Linux.</summary>
    public static Task<MonitorScan> ScanAsync(bool fresh)
    {
        lock (ScanLock)
        {
            if (!fresh && _scan != null && (!_scan.IsCompleted || Environment.TickCount64 - _scanAt < ScanTtlMs)) return _scan;
            _scan = Task.Run(DoScan);
            _scanAt = Environment.TickCount64;
            return _scan;
        }
    }

    static Task<List<MonitorView>>? _readAll;
    static MonitorScan? _readAllFor;
    static long _readAllAt;

    /// <summary>
    /// Lê todos os monitores da procura. Leitura em andamento (ou terminada há menos de 10 s) é reaproveitada: se a primeira chamada
    /// estourou o prazo do celular, a próxima pega o resultado em vez de recomeçar. Mudar algo no monitor descarta o resultado.
    /// </summary>
    public static Task<List<MonitorView>> ReadAllAsync(MonitorScan scan)
    {
        lock (ScanLock)
        {
            if (_readAll != null && ReferenceEquals(_readAllFor, scan) && (!_readAll.IsCompleted || Environment.TickCount64 - _readAllAt < 10_000)) return _readAll;
            _readAllFor = scan;
            var t = _readAll = Task.Run(() => scan.Monitors.Select(Read).ToList());
            _ = t.ContinueWith(x => { lock (ScanLock) { if (ReferenceEquals(_readAll, x)) _readAllAt = Environment.TickCount64; } }, TaskScheduler.Default);
            _readAllAt = long.MaxValue / 2;   // em andamento: só conta o tempo depois de terminar
            return t;
        }
    }

    static void ForgetReadAll() { lock (ScanLock) { _readAll = null; } }

    static MonitorScan DoScan()
    {
        lock (Gate)
        {
            MonitorScanResult r;
            try { r = MonitorBackend.Scan(); }
            catch (Exception ex) { r = new MonitorScanResult(MonitorScanStatus.Error, "Não consegui procurar os monitores: " + ex.Message, [], []); }
            if (r.Status != MonitorScanStatus.Ok)
                return new MonitorScan { Supported = false, Reason = r.Message };
            var used = new HashSet<string>();
            var list = new List<MonitorEntry>();
            foreach (var raw in r.Monitors)
            {
                Dictionary<int, List<int>>? caps = null;
                try { caps = MonitorBackend.Caps(raw.Key); } catch { }
                if (caps is { Count: 0 }) caps = null;
                list.Add(new MonitorEntry { Id = MonitorModel.MakeId(raw, used), Raw = raw, Caps = caps });
            }
            string? reason = list.Count > 0 ? null : r.Message ?? NoMonitorReason(r.Invalid);
            return new MonitorScan { Supported = list.Count > 0, Reason = reason, Monitors = list, Invalid = r.Invalid };
        }
    }

    static string NoMonitorReason(List<string> invalid) => invalid.Count > 0
        ? $"{string.Join(", ", invalid)} não respondeu ao DDC/CI. Ligue \"DDC/CI\" no menu do monitor e use cabo DisplayPort ou HDMI direto, sem adaptador."
        : "Nenhum monitor com DDC/CI foi encontrado.";

    static void Lock(Action a)
    {
        if (!Monitor.TryEnter(Gate, 8000)) throw new MonitorException(409, "O monitor ainda está respondendo ao comando anterior. Tente de novo.");
        try { a(); } finally { Monitor.Exit(Gate); }
    }

    /// <summary>Lê o estado agora (brilho, contraste, volume, entrada, energia). Não lança: monitor mudo vira Ok=false com o motivo.</summary>
    public static MonitorView Read(MonitorEntry e)
    {
        MonitorView v = null!;
        Lock(() => v = ReadLocked(e));
        return v;
    }

    static MonitorView ReadLocked(MonitorEntry e)
    {
        string? err = null;
        Dictionary<int, VcpReading> values;
        try { values = MonitorBackend.Get(e.Raw.Key, [.. Vcp.All, .. e.ExtraCodes], out err); }
        catch (Exception ex) { values = new(); err = ex.Message; }
        e.Probed = true;
        if (values.Count > 0) e.Last = new Dictionary<int, VcpReading>(values);
        var v = new MonitorView { Entry = e, Values = values, Ok = values.Count > 0 };
        if (!v.Ok) v.Error = err ?? "O monitor não respondeu ao DDC/CI. Ligue \"DDC/CI\" no menu do monitor.";
        FillInputs(v);
        FillExtras(v);
        return v;
    }

    static void FillExtras(MonitorView v)
    {
        var e = v.Entry;
        foreach (int code in e.ExtraCodes)
            if (v.Values.TryGetValue(code, out var r))
                v.Extras.Add((code, r, e.Caps != null && e.Caps.TryGetValue(code, out var o) ? o : []));
    }

    static void FillInputs(MonitorView v)
    {
        var e = v.Entry;
        var opts = new List<(int, string)>();
        if (e.Caps != null && e.Caps.TryGetValue(Vcp.Input, out var vals) && vals.Count > 0)
        {
            foreach (int x in vals) opts.Add((x, MonitorModel.InputName(x)));
            v.InputOptionsKnown = true;
        }
        if (v.Values.TryGetValue(Vcp.Input, out var cur) && !opts.Any(o => o.Item1 == cur.Current)) opts.Add((cur.Current, MonitorModel.InputName(cur.Current)));
        v.InputOptions = opts;
    }

    /// <summary>
    /// Muda o que veio em `c` e devolve o estado depois. Regras: tudo é validado antes de mexer em qualquer coisa;
    /// trocar de entrada e desligar a tela pedem `confirm`; entrada que o monitor não listou pede `force`.
    /// </summary>
    public static MonitorView Apply(MonitorEntry e, MonitorChange c)
    {
        MonitorView result = null!;
        ForgetReadAll();
        Lock(() =>
        {
            ReadLocked(e);   // estado de agora (o monitor pode ter mudado pelos botões); se não responder, vale a última leitura
            var last = e.Last;
            if (last.Count == 0) throw new MonitorException(409, "O monitor não respondeu ao DDC/CI. Ligue \"DDC/CI\" no menu do monitor.");

            var sets = new List<(int Code, int Value)>();
            void Cont(int code, int? pct, string label)
            {
                if (pct is not int p) return;
                if (!last.TryGetValue(code, out var cur) || cur.Max <= 0) throw new MonitorException(409, $"Este monitor não deixa mudar {label} pelo DDC/CI.");
                sets.Add((code, MonitorModel.FromPercent(p, cur.Max)));
            }
            Cont(Vcp.Brightness, c.Brightness, "o brilho");
            Cont(Vcp.Contrast, c.Contrast, "o contraste");
            Cont(Vcp.Volume, c.Volume, "o volume");

            int? wantInput = null;
            if (c.Input is int inp)
            {
                if (!last.TryGetValue(Vcp.Input, out var curIn)) throw new MonitorException(409, "Este monitor não deixa trocar a entrada pelo DDC/CI.");
                if (inp != curIn.Current)
                {
                    if (!c.Confirm) throw new MonitorException(400, "Trocar a entrada pode deixar a tela sem sinal. Mande {\"confirm\": true}.");
                    var probe = new MonitorView { Entry = e, Values = new Dictionary<int, VcpReading>(last) };
                    FillInputs(probe);
                    if (probe.InputOptionsKnown && !probe.InputOptions.Any(o => o.Value == inp) && !c.Force)
                        throw new MonitorException(409, $"Este monitor não aceita essa entrada. Aceita: {string.Join(", ", probe.InputOptions.Select(o => o.Name))}.");
                    if (!probe.InputOptionsKnown && !c.Force)
                        throw new MonitorException(409, "Este monitor não informou quais entradas aceita. Mande \"force\": true para tentar mesmo assim.");
                    wantInput = inp;
                    sets.Add((Vcp.Input, inp));
                }
            }

            int? wantPower = null;
            if (c.Power != null)
            {
                if (!last.ContainsKey(Vcp.Power)) throw new MonitorException(409, "Este monitor não deixa ligar nem desligar pelo DDC/CI.");
                switch (c.Power.ToLowerInvariant())
                {
                    case "on": wantPower = 1; break;
                    case "off":
                        if (!c.Confirm) throw new MonitorException(400, "Desligar a tela pelo monitor pode exigir apertar o botão dele para voltar. Mande {\"confirm\": true}.");
                        wantPower = 4; break;
                    default: throw new MonitorException(400, "\"power\" precisa ser \"on\" ou \"off\".");
                }
                sets.Add((Vcp.Power, wantPower.Value));
            }
            foreach (var (code, value) in c.Extras)
            {
                bool vendor = code is >= Vcp.VendorFirst and <= Vcp.VendorLast;
                if (code != Vcp.DisplayMode && !vendor) throw new MonitorException(400, $"O recurso 0x{code:X2} não é um modo de imagem nem um ajuste do fabricante.");
                if (!last.TryGetValue(code, out var cur)) throw new MonitorException(409, $"Este monitor não respondeu ao recurso 0x{code:X2}; não dá para mudar.");
                if (vendor && !c.Confirm) throw new MonitorException(400, $"O recurso 0x{code:X2} é do fabricante e a Central não sabe o que ele faz de verdade. Mande {{\"confirm\": true}}.");
                if (value < 0 || value > 0xFFFF || (cur.Max > 0 && value > cur.Max)) throw new MonitorException(400, $"Valor {value} fora do que o recurso 0x{code:X2} aceita{(cur.Max > 0 ? " (0 a " + cur.Max + ")" : "")}.");
                if (e.Caps != null && e.Caps.TryGetValue(code, out var allowed) && allowed.Count > 0 && !allowed.Contains(value) && !c.Force)
                    throw new MonitorException(409, $"Este monitor não listou o valor {value} para o recurso 0x{code:X2}. Aceita: {string.Join(", ", allowed.Select(x => x.ToString(System.Globalization.CultureInfo.InvariantCulture)))}. Mande \"force\": true para tentar mesmo assim.");
                sets.Add((code, value));
            }
            if (sets.Count == 0) throw new MonitorException(400, "Nada para mudar: mande brightness, contrast, volume, input, power, mode ou extras.");

            foreach (var (code, value) in sets)
            {
                bool ok;
                string? err;
                try { ok = MonitorBackend.Set(e.Raw.Key, code, value, out err); }
                catch (Exception ex) { ok = false; err = ex.Message; }
                if (!ok) throw new MonitorException(409, "O monitor recusou o comando" + (string.IsNullOrWhiteSpace(err) ? "." : ": " + err));
            }

            bool slow = wantInput != null || wantPower != null;
            if (slow) Thread.Sleep(1500);   // trocar de entrada e ligar/desligar levam segundos
            var v = ReadLocked(e);
            if (slow)
            {
                if (!v.Ok && wantPower == 4)
                {
                    // Monitor desligado não responde: devolve o último estado, com a energia que mandamos
                    v.Values = new Dictionary<int, VcpReading>(last) { [Vcp.Power] = new VcpReading(4, 0) };
                    v.Ok = true; v.Error = null; v.Settling = true;
                    FillInputs(v);
                }
                else if (!v.Ok) { v.Settling = true; }
                else
                {
                    if (wantInput is int wi && v.Values.TryGetValue(Vcp.Input, out var ni) && ni.Current != wi) v.Settling = true;
                    if (wantPower is int wp && v.Values.TryGetValue(Vcp.Power, out var np) && np.Current != wp) v.Settling = true;
                }
            }
            result = v;
        });
        ForgetReadAll();
        return result;
    }
}
