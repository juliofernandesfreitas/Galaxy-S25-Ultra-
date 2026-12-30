using System.Text;

namespace ControleVentoinhas;

/// <summary>
/// Testes do testador (além dos do Modo seguro). Todos só LEEM: nenhum mexe em ventoinha, clock, monitor ou energia.
/// O detalhe vai para o relatório (arquivo local); nunca códigos de pareamento, chaves ou endereços.
/// </summary>
static class Testes
{
    /// <summary>Texto do teste em andamento (cada teste roda num processo próprio).</summary>
    public static readonly StringBuilder Detail = new();
    static void Line(string s) => Detail.AppendLine(s);

    public static readonly (string Id, string Label)[] Extra =
    [
        ("sensores", "Temperaturas e ventoinhas lidas agora"),
        ("monitor", "Monitor por DDC/CI (brilho, modos e códigos da LG)"),
        ("internet", "GitHub e versão mais nova"),
        ("servidor", "Servidor do celular (se a Central estiver aberta)"),
        ("tailscale", "Tailscale (acesso de fora)"),
        ("inicio", "Iniciar com o Windows e antes do login"),
        ("reinicio", "Reiniciar no outro sistema e BitLocker"),
        ("instalacao", "Instalação, atualização e janela nova"),
    ];

    public static bool Run(string id)
    {
        switch (id)
        {
            case "sensores": return Sensors();
            case "monitor": return Monitors();
            case "internet": return Internet().GetAwaiter().GetResult();
            case "servidor": return Server().GetAwaiter().GetResult();
            case "tailscale":
                var t = TailscaleDiag.Check(true);
                // Só os campos de estado: o resumo e os avisos do Tailscale trazem o endereço 100.x e o nome do PC.
                Line($"instalado={t.Installed} serviço={t.DaemonRunning} conectado={t.Authenticated} estado={t.State} versão={t.Version}");
                Line($"avisos do Tailscale: {t.Health.Count} (o texto aparece no próprio Tailscale)");
                return t.Ok;
            case "inicio":
                Line("Iniciar com o Windows: " + (Autostart.IsEnabled() ? "ligado" : "desligado"));
                Line("Antes do login: " + (PreLogin.IsEnabled() ? "ligado" : "desligado"));
                return true;
            case "reinicio":
                var b = BootSwitch.Read(null);
                Line($"sistema atual={b.Os} outro={b.TargetLabel} disponível={b.Available} {b.Reason}");
                foreach (var e in b.Entries) Line("entrada: " + e);
                Line("BitLocker: " + BootSwitch.BitLockerState());
                return b.Available;
            case "instalacao":
                Line($"Esta cópia: {AppInfo.Version}  instalada: {Installer.InstalledVersion()?.ToString() ?? "não"}  rodando instalada: {Installer.IsInstalled}");
                Line("Atualização baixada esperando: " + (Installer.Pending()?.ToString() ?? "nenhuma"));
                Line("Pode reverter para a anterior: " + Installer.CanRollback);
                Line("Janela nova pronta: " + (NewWindowPack.Existing() != null ? "sim" : "ainda não baixada"));
                return Installer.IsInstalled;
            default: return false;
        }
    }

    static bool Sensors()
    {
        var cfg = new AppConfig();
        cfg.EnsureDefaults();
        // A leitura sem controle exige uma pasta de configuração separada (como no teste "integrado").
        string isolated = Directory.CreateTempSubdirectory("CentralPC-teste-").FullName;
        string? previous = AppConfig.FolderOverride;
        AppConfig.FolderOverride = isolated;
        try { return ReadSensors(cfg); }
        finally
        {
            try { Directory.Delete(isolated, true); } catch { }
            AppConfig.FolderOverride = previous;
        }
    }

    static bool ReadSensors(AppConfig cfg)
    {
        using var hw = HardwareService.ReadOnlyPreview(cfg);
        var s = hw.Latest;
        Line($"placa-mãe: {hw.BoardName}");
        Line($"CPU {s.Cpu:0.#} °C ({s.CpuShownName} na tela: {s.CpuDisplay:0.#})  GPU {s.Gpu:0.#} °C");
        foreach (var t in hw.Temps)
            Line($"temperatura · {t.Label}: {(s.Temps.TryGetValue(t.Id, out var v) && v is float f ? f.ToString("0.#") + " °C" : "sem leitura")}");
        foreach (var f in s.Fans)
            Line($"ventoinha · {f.Name}{(f.IsGpu ? " (GPU)" : "")}: {(f.Rpm is float r ? r.ToString("0") + " RPM" : "sem RPM")}  {f.Status}");
        return s.Cpu != null && s.Fans.Length > 0;
    }

    static bool Monitors()
    {
        var scan = MonitorHub.ScanAsync(true).GetAwaiter().GetResult();
        if (!scan.Supported) Line("sem suporte: " + scan.Reason);
        foreach (var name in scan.Invalid) Line("não respondeu ao DDC/CI: " + name);
        bool answered = false;
        foreach (var e in scan.Monitors)
        {
            var v = MonitorHub.Read(e);
            answered |= v.Ok;
            Line($"monitor: {e.Name}  ok={v.Ok} {v.Error}");
            foreach (var (code, r) in v.Values.OrderBy(x => x.Key)) Line($"  código 0x{code:X2}: valor {r.Current} (máx {r.Max})");
            if (e.Caps != null)
                foreach (var (code, list) in e.Caps.OrderBy(x => x.Key))
                    Line($"  o monitor diz aceitar 0x{code:X2}: {(list.Count == 0 ? "qualquer valor" : string.Join(", ", list))}");
        }
        // No Windows o monitor entra na lista mesmo com o DDC/CI desligado: só vale se alguma leitura voltou.
        return answered;
    }

    static async Task<bool> Internet()
    {
        using var h = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(20) };
        h.DefaultRequestHeaders.UserAgent.ParseAdd("CentralDoPC");
        using var r = await h.GetAsync($"https://github.com/{Installer.Repo}/releases/latest");
        string tag = r.Headers.Location?.ToString().Split('/').LastOrDefault() ?? "";
        Line($"resposta {(int)r.StatusCode}; versão publicada: {tag}; esta: {AppInfo.Version}");
        return tag.StartsWith('v');
    }

    static async Task<bool> Server()
    {
        var cfg = File.Exists(AppConfig.FilePath) ? Program.LoadConfig() : new AppConfig();
        cfg.EnsureDefaults();
        Line($"celular ligado nas configurações: {cfg.RemoteEnabled}  aparelhos pareados: {cfg.PairedDevices.Count()}");
        using var h = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
        try
        {
            using var r = await h.GetAsync($"http://127.0.0.1:{cfg.RemotePort}/api/info");
            Line($"servidor local respondeu {(int)r.StatusCode}");
            return r.IsSuccessStatusCode;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            Line("o servidor não respondeu: a Central está aberta e o celular ligado nas Configurações?");
            return false;
        }
    }
}
