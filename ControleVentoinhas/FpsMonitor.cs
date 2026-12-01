using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Session;

namespace ControleVentoinhas;

/// <summary>
/// FPS do jogo pelo ETW do Windows (o mesmo caminho do PresentMon): conta os "Present" do DirectX 10/11/12
/// (DXGI) e do DirectX 9 de cada processo. Só fica ligado enquanto algum celular está no modo jogo.
/// Precisa de administrador (o programa já roda assim). OpenGL e Vulkan sem DXGI ficam sem FPS.
/// </summary>
public sealed class FpsMonitor : IDisposable
{
    static readonly Guid Dxgi = new("CA11C036-0102-4A2D-A6AD-F03CFED5D3C9");
    static readonly Guid D3D9 = new("783ACA0A-790E-4D7F-8451-AA850511C6B9");
    const string SessionName = "CentralDoPC-FPS";

    sealed class Frames
    {
        public readonly Queue<double> Times = new();   // ms, relógio do ETW
        // Para a linha do tempo: quadros e maior intervalo desde o último Take
        public int Count;
        public double MaxGap, Last = double.NaN;
        public long LastTick;
    }

    /// <summary>Quadros desde a última chamada, o maior intervalo entre dois deles e há quanto tempo veio o último.</summary>
    public readonly record struct FrameTake(int Frames, double MaxGapMs, long SinceLastMs);

    readonly ConcurrentDictionary<int, Frames> _byPid = new();
    readonly ConcurrentDictionary<int, string> _names = new();
    readonly object _lock = new();
    TraceEventSession? _session;
    Thread? _thread;
    int _users;
    double _lastEventMs;
    long _lastEventTick;
    System.Threading.Timer? _stopTimer;

    /// <summary>Por que não está medindo (null = funcionando ou desligado).</summary>
    public string? Error { get; private set; }
    public bool Running => _session != null;

    /// <summary>Alguém (um celular no modo jogo) quer FPS: liga se ainda não estiver ligado.</summary>
    public void Acquire()
    {
        lock (_lock)
        {
            _users++;
            _stopTimer?.Dispose(); _stopTimer = null;
            if (_session == null) Start();
        }
    }

    /// <summary>Não precisa mais: desliga 60 s depois do último sair (o celular pode reconectar logo).</summary>
    public void Release()
    {
        lock (_lock)
        {
            if (_users > 0) _users--;
            if (_users > 0 || _session == null) return;
            _stopTimer?.Dispose();
            _stopTimer = new System.Threading.Timer(_ => { lock (_lock) { if (_users == 0) Stop(); } }, null, 60_000, Timeout.Infinite);
        }
    }

    void Start()
    {
        try
        {
            var s = new TraceEventSession(SessionName) { StopOnDispose = true, BufferSizeMB = 8 };
            s.EnableProvider(Dxgi, TraceEventLevel.Informational, ulong.MaxValue);
            s.EnableProvider(D3D9, TraceEventLevel.Informational, ulong.MaxValue);
            // Eventos de providers do Windows: o parser "Dynamic" lê o manifesto registrado; os que ele não
            // conhecer chegam como "Unhandled". Um evento cai em um ou no outro, nunca nos dois.
            s.Source.Dynamic.All += OnEvent;
            s.Source.UnhandledEvents += OnEvent;
            _session = s;
            Error = null;
            _thread = new Thread(() =>
            {
                try { s.Source.Process(); }
                catch (Exception ex) { Error = ex.Message; }
            }) { IsBackground = true, Name = "FPS (ETW)" };
            _thread.Start();
        }
        catch (Exception ex)
        {
            Error = ex is UnauthorizedAccessException ? "precisa abrir como administrador" : ex.Message;
            try { _session?.Dispose(); } catch { }
            _session = null;
        }
    }

    void Stop()
    {
        var s = _session;
        _session = null;
        try { s?.Dispose(); } catch { }
        _thread = null;
        _byPid.Clear();
    }

    void OnEvent(TraceEvent e)
    {
        int id = (int)e.ID;
        bool present = (e.ProviderGuid == Dxgi && (id == 42 || id == 55)) || (e.ProviderGuid == D3D9 && id == 1);
        if (!present || e.ProcessID <= 0) return;
        double t = e.TimeStampRelativeMSec;
        var f = _byPid.GetOrAdd(e.ProcessID, _ => new Frames());
        lock (f)
        {
            if (!double.IsNaN(f.Last) && t - f.Last > f.MaxGap) f.MaxGap = t - f.Last;
            f.Last = t; f.Count++; f.LastTick = Environment.TickCount64;
            f.Times.Enqueue(t);
            while (f.Times.Count > 0 && t - f.Times.Peek() > 2000) f.Times.Dequeue();
            if (f.Times.Count > 2000) f.Times.Dequeue();
        }
        Volatile.Write(ref _lastEventMs, t);
        Volatile.Write(ref _lastEventTick, Environment.TickCount64);
    }

    /// <summary>
    /// FPS do programa em primeiro plano (ou do jogo que está sendo gravado). Média do último 1 s.
    /// null quando nada está desenhando ou o monitor está desligado.
    /// </summary>
    public (float Fps, float FrameMs, string App)? Read(int? fallbackPid)
    {
        if (_session == null) return null;
        // Sem nenhum "Present" há mais de 2,5 s: nada está desenhando (ou o jogo travou)
        if (Environment.TickCount64 - Volatile.Read(ref _lastEventTick) > 2500) return null;
        double now = Volatile.Read(ref _lastEventMs);
        foreach (var pid in new[] { ForegroundPid(), fallbackPid })
        {
            if (pid is not int p || p <= 0 || !_byPid.TryGetValue(p, out var f)) continue;
            double first = 0, last = 0; int n = 0;
            lock (f)
            {
                foreach (var t in f.Times)
                {
                    if (now - t > 1000) continue;
                    if (n == 0) first = t;
                    last = t; n++;
                }
            }
            if (n < 3 || last - first < 50) continue;
            double frame = (last - first) / (n - 1);
            return ((float)Math.Round(1000 / frame, 1), (float)Math.Round(frame, 2), NameOf(p));
        }
        PruneDead();
        return null;
    }

    /// <summary>Linha do tempo: quadros do jogo desde a última chamada (null = monitor desligado).</summary>
    public FrameTake? Take(int pid)
    {
        if (_session == null) return null;
        long now = Environment.TickCount64;
        if (!_byPid.TryGetValue(pid, out var f)) return new FrameTake(0, 0, long.MaxValue);
        lock (f)
        {
            var r = new FrameTake(f.Count, f.MaxGap, f.LastTick == 0 ? long.MaxValue : now - f.LastTick);
            f.Count = 0; f.MaxGap = 0;
            return r;
        }
    }

    void PruneDead()
    {
        if (_byPid.Count < 64) return;
        double now = Volatile.Read(ref _lastEventMs);
        foreach (var (pid, f) in _byPid)
        {
            bool old;
            lock (f) old = f.Times.Count == 0 || now - f.Times.Last() > 5000;
            if (old) { _byPid.TryRemove(pid, out _); _names.TryRemove(pid, out _); }
        }
    }

    string NameOf(int pid) => _names.GetOrAdd(pid, p =>
    {
        try { using var pr = Process.GetProcessById(p); return pr.ProcessName; } catch { return "jogo"; }
    });

    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);

    static int? ForegroundPid()
    {
        var h = GetForegroundWindow();
        if (h == IntPtr.Zero) return null;
        GetWindowThreadProcessId(h, out uint pid);
        return pid == 0 ? null : (int)pid;
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _stopTimer?.Dispose(); _stopTimer = null;
            _users = 0;
            Stop();
        }
    }
}
