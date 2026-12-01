using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace ControleVentoinhas;

// =====================================================================================
//  Rotas do diagnóstico com um toque e do assistente de montagem (3.21): o celular e a
//  janela do Linux pedem, o PC faz (o mesmo resultado que aparece na janela do Windows).
//  Contrato em docs/API-celular.md.
// =====================================================================================

public sealed partial class RemoteServer
{
    void MapDiagnosticoApi(WebApplication app)
    {
        app.MapGet("/api/diagnostico", () => Api(async () => Ok(await OnUi(() => PcDiagnostics.Shared.State(_cfg)))));
        app.MapPost("/api/diagnostico", () => Api(async () => Accepted(await OnUi(() =>
        {
            StartDiagnostics();
            return PcDiagnostics.Shared.State(_cfg);
        }))));
        app.MapGet("/api/montagem", () => Api(async () => Ok(MountJob.Shared.State)));
        app.MapPost("/api/montagem", () => Api(async () => Accepted(await OnUi(() =>
        {
            if (!MountJob.Shared.Start(MountAdvisor.FromLive(_cfg, _hw, _host.History)))
                throw Conflict("A simulação ainda está rodando.");
            return MountJob.Shared.State;
        }))));
    }

    /// <summary>Começa o diagnóstico com as leituras de agora (linha da interface).</summary>
    void StartDiagnostics()
    {
        var inp = PcDiagnostics.Collect(_cfg, _hw, _host.History, _host.Energy.HasReading ? _host.Energy : null, Timeline,
            SystemInfo.RamLoad(), SystemInfo.TotalRamGb());
        if (!PcDiagnostics.Shared.Start(inp)) throw Conflict("O diagnóstico ainda está rodando.");
    }
}

/// <summary>Assistente de montagem rodando em segundo plano (um só por processo: a janela e o celular veem o mesmo).</summary>
public sealed class MountJob
{
    public static readonly MountJob Shared = new();
    readonly object _lock = new();
    MountState _state = new();
    public event Action? Changed;

    public MountState State { get { lock (_lock) return new MountState { Busy = _state.Busy, Progress = _state.Progress, Error = _state.Error, Report = _state.Report }; } }

    public bool Start(MountAdvisor.Input inp)
    {
        lock (_lock)
        {
            if (_state.Busy) return false;
            _state = new MountState { Busy = true, Progress = 0, Report = _state.Report };
        }
        Changed?.Invoke();
        _ = Task.Run(() =>
        {
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(4));
                float last = 0;
                var rep = MountAdvisor.Run(inp, p =>
                {
                    lock (_lock) _state.Progress = p;
                    if (p - last >= 0.05f || p >= 1) { last = p; Changed?.Invoke(); }
                }, cts.Token);
                lock (_lock) _state.Report = rep;
            }
            catch (Exception ex)
            {
                lock (_lock) _state.Error = ex is OperationCanceledException ? "A simulação demorou demais." : "A simulação falhou: " + ex.Message;
            }
            finally
            {
                lock (_lock) { _state.Busy = false; _state.Progress = 1; }
                Changed?.Invoke();
            }
        });
        return true;
    }
}
