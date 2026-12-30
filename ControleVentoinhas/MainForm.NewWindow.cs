using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace ControleVentoinhas;

// Janela nova (Avalonia, desenhada pela placa de vídeo), em teste: abre com --janela-nova.
// Este programa continua cuidando de tudo; a janela é um processo filho que fala com ele pela API local.
public sealed partial class MainForm
{
    Process? _newWindow;
    DateTime _watchUntil;
    bool Watching => DateTime.UtcNow < _watchUntil;

    public bool Identify(string fanId)
    {
        var fan = _hw.Fans.FirstOrDefault(f => f.Id == fanId);
        if (fan == null) return false;
        _hw.Identify(fan);
        return true;
    }

    public string? Calibrate(string fanId, bool cancel)
    {
        var fan = _hw.Fans.FirstOrDefault(f => f.Id == fanId);
        if (fan == null) return "Ventoinha não encontrada.";
        if (cancel) { _hw.CancelCalibration(fan); return null; }
        return _hw.StartCalibration(fan) ? null : "Esta ventoinha não informa a rotação (RPM), então não dá para calibrar.";
    }

    public void SetDatalog(bool? autoRecord, bool? detect, List<string>? apps, int? keep)
    {
        var d = _cfg.Datalog;
        if (autoRecord is bool a) d.AutoRecord = a;
        if (detect is bool de) d.DetectGames = de;
        if (apps != null) d.Apps = apps;
        if (keep is int k) d.Keep = Math.Clamp(k, 5, 500);
        _sessions.PrefsChanged();
        _saver.Request();
    }

    public void SetCase(CaseSetup? setup, int? layers, int? view, int? airStyle = null, bool? showNames = null, bool? showFanSpeeds = null)
    {
        if (setup != null) _cfg.Case = setup;
        if (layers is int l) _cfg.CaseLayers = l;
        if (view is int v) { _cfg.ChassisView = v; _chassis.View = Math.Clamp(v, 0, ChassisScene.ViewNames.Length - 1); }
        if (airStyle is int st) _cfg.CaseAirStyle = st;
        if (showNames is bool n) _cfg.CaseShowNames = n;
        if (showFanSpeeds is bool f) _cfg.CaseShowFanSpeeds = f;
        _saver.Request();
    }

    public void WatchSensors()
    {
        _watchUntil = DateTime.UtcNow.AddSeconds(30);
        _hw.ReadAllSensors = true;
        // Passados os 30 s sem a janela pedir de novo, volta a leitura seletiva (se nada mais exigir todos os sensores)
        _ = Task.Delay(31_000).ContinueWith(_ =>
        {
            try
            {
                if (IsDisposed) return;
                BeginInvoke(() => { if (!Watching) _hw.ReadAllSensors = _sessions.Current != null || _pages["Sensores"].page.Visible; });
            }
            catch { }
        });
    }

    void OpenTester()
    {
        try { Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "--testador") { UseShellExecute = false }); }
        catch (Exception ex) { MessageBox.Show(this, "O testador não abriu: " + ex.Message, Text); }
    }

    async void OpenNewWindow()
    {
        if (_newWindowBusy) return;
        _newWindowBusy = true;
        string exe;
        try
        {
            // Ao lado do programa (zip de teste) ou o pacote da mesma versão, baixado do Release
            exe = await NewWindowPack.EnsureAsync(t => { try { BeginInvoke(() => { if (_updState != null && !_updState.IsDisposed) _updState.Text = t; }); } catch { } });
        }
        catch (Exception ex) { _newWindowBusy = false; WarnNewWindow("A janela nova não abriu: " + ex.Message); return; }
        try
        {
            if (NewWindowOpen()) { _newWindowBusy = false; return; }
            string token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            RemoteServer.LocalTokenHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
            // Celular desligado: o servidor só atende o próprio PC
            _remote.LoopbackOnly = !_cfg.RemoteEnabled;
            _remote.LocalClientOpen = NewWindowOpen;
            await _remote.StartAsync();
            if (!_remote.IsRunning) { WarnNewWindow("A janela nova não abriu: " + _remote.LastError); return; }
            var start = new ProcessStartInfo(exe) { UseShellExecute = false };
            start.Environment["CENTRALDOPC_JANELA"] = $"{_remote.Port}:{token}";
            _newWindow = Process.Start(start);
        }
        catch (Exception ex) { WarnNewWindow("A janela nova não abriu: " + ex.Message); }
        finally { _newWindowBusy = false; }
    }

    bool _newWindowBusy;

    /// <summary>Processos da janela nova: acha pelo caminho, porque "Reabrir agora" (troca de tema) troca o processo por outro.</summary>
    static List<Process> NewWindowProcesses()
    {
        var list = new List<Process>();
        foreach (var p in Process.GetProcessesByName("centraldopc"))
        {
            try { if (NewWindowPack.Paths().Any(x => string.Equals(p.MainModule?.FileName, x, StringComparison.OrdinalIgnoreCase))) { list.Add(p); continue; } } catch { }
            p.Dispose();
        }
        return list;
    }

    bool NewWindowOpen()
    {
        if (_newWindow is { HasExited: false }) return true;
        var l = NewWindowProcesses();
        bool any = l.Count > 0;
        foreach (var p in l) p.Dispose();
        return any;
    }

    void CloseNewWindow()
    {
        try { if (_newWindow is { HasExited: false }) _newWindow.Kill(); } catch { }
        foreach (var p in NewWindowProcesses()) { try { p.Kill(); } catch { } p.Dispose(); }
    }

    void WarnNewWindow(string text) => MessageBox.Show(this, text, "Central do PC", MessageBoxButtons.OK, MessageBoxIcon.Warning);
}
