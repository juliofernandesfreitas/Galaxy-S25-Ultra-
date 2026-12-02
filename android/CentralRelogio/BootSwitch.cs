using Android.Content;
using System.Text.Json;
using ControleVentoinhasMobile.Services;

namespace CentralRelogio;

/// <summary>O que o PC diz de "Reiniciar no outro sistema" (GET /api/bootswitch). Known = false: PC antigo, sem a rota.</summary>
sealed record BootInfo(bool Known, string Os, string Target, string Label, bool Available, string? Reason)
{
    public static readonly BootInfo None = new(false, "", "", "", false, null);

    /// <summary>Texto do botão: "Reiniciar no Linux" (PC em Windows) ou "Reiniciar no Windows" (PC em Debian).</summary>
    public string Button => "Reiniciar no " + (Target == "linux" ? "Linux" : Target == "windows" ? "Windows" : Label);
}

/// <summary>
/// Reiniciar no outro sistema (PC 3.26+): guarda a resposta de /api/bootswitch e o aviso "Reiniciando FREITAS04 no Debian 13…",
/// que vale até o PC voltar no sistema pedido (ou 5 min, se não voltar).
/// </summary>
static class BootSwitch
{
    const long WaitMs = 5 * 60_000;

    static long Now => Java.Lang.JavaSystem.CurrentTimeMillis();

    /// <summary>Nome para mostrar: o PC chama de "Debian"; para o Júlio é o Debian 13.</summary>
    public static string Show(string label) => label.Equals("Debian", StringComparison.OrdinalIgnoreCase) ? "Debian 13" : label;

    /// <summary>Nome do sistema pelo "os" do status: windows → Windows, linux → Debian 13.</summary>
    public static string OsName(string? os) => os switch { "windows" => "Windows", "linux" => "Debian 13", _ => "" };

    public static BootInfo Load(Context ctx)
    {
        var p = PcStore.P(ctx);
        if (!p.GetBoolean("bs_known", false)) return BootInfo.None;
        return new BootInfo(true, p.GetString("bs_os", "") ?? "", p.GetString("bs_target", "") ?? "", p.GetString("bs_label", "") ?? "",
            p.GetBoolean("bs_avail", false), p.GetString("bs_reason", null));
    }

    /// <summary>Guarda a resposta. dto == null = o PC não tem a rota (404) ou não respondeu: some o botão.</summary>
    public static void Save(Context ctx, BootSwitchDto? dto)
    {
        var e = PcStore.P(ctx).Edit()!;
        if (dto == null) e.PutBoolean("bs_known", false);
        else e.PutBoolean("bs_known", true).PutString("bs_os", dto.Os ?? "").PutString("bs_target", dto.Target ?? "")
            .PutString("bs_label", dto.TargetLabel ?? "").PutBoolean("bs_avail", dto.Available).PutString("bs_reason", dto.Reason);
        e.Apply();
    }

    /// <summary>Lê /api/bootswitch. 404 (servidor antigo) esconde o botão; falha de rede mantém o que já estava guardado.</summary>
    public static async Task RefreshAsync(Context ctx, IPcLink link)
    {
        try { Save(ctx, PcStore.As<BootSwitchDto>(await link.GetAsync("/api/bootswitch"))); PcStore.P(ctx).Edit()!.PutLong("bs_read", Now)!.Apply(); }
        catch (ApiException ex) when (ex.Status == System.Net.HttpStatusCode.NotFound) { Save(ctx, null); }
        catch (Exception) { }
    }

    /// <summary>Pede o reinício no outro sistema (o PC avisa 30 s antes) e marca o aviso até ele voltar.</summary>
    public static async Task RequestAsync(Context ctx, IPcLink link, BootInfo info)
    {
        if (!info.Known || !info.Available) throw new InvalidOperationException(info.Reason ?? "O PC não consegue reiniciar no outro sistema.");
        await link.PostAsync("/api/bootswitch", new { confirm = true });
        PcStore.P(ctx).Edit()!.PutString("bs_to", info.Target)!.PutString("bs_tolabel", info.Label)!.PutLong("bs_until", Now + WaitMs)!.PutLong("bs_at", Now)!
            .PutLong("sd_seen", Now)!.Apply(); // reiniciar de propósito não gera o alerta de "fora de alcance"
    }

    /// <summary>Sistema e nome do pedido em andamento (null = nenhum, ou já passou de 5 min).</summary>
    public static (string Target, string Label)? Pending(Context ctx)
    {
        var p = PcStore.P(ctx);
        if (p.GetLong("bs_until", 0) <= Now || p.GetString("bs_to", null) is not { Length: > 0 } t) return null;
        return (t, p.GetString("bs_tolabel", "") ?? "");
    }

    public static bool Active(Context ctx) => Pending(ctx) != null;

    /// <summary>
    /// O PC está de pé, ainda no sistema de antes, sem aviso de 30 s contando e já passou 1 min do pedido: o reinício foi cancelado
    /// (no PC ou em outro aparelho). Encerra o aviso e devolve true.
    /// </summary>
    public static bool CheckCanceled(Context ctx, StatusDto s)
    {
        if (Pending(ctx) is not { } pend || s.Os == null || s.Os.Equals(pend.Target, StringComparison.OrdinalIgnoreCase)) return false;
        if (s.Shutdown?.Kind == "pending" || Now - PcStore.P(ctx).GetLong("bs_at", 0) < 60_000) return false;
        End(ctx);
        return true;
    }

    // ---------- Ligar pelo Wake-on-LAN: espera até o PC responder e diz em qual sistema subiu ----------

    public static void WakeStart(Context ctx) => PcStore.P(ctx).Edit()!.PutLong("wk_until", Now + 4 * 60_000)!.Apply();

    public static bool Waking(Context ctx) => PcStore.P(ctx).GetLong("wk_until", 0) > Now;

    /// <summary>Chamado a cada leitura boa: se estava ligando o PC, encerra a espera e devolve o texto "FREITAS04 ligou no Debian 13".</summary>
    public static string? WakeArrived(Context ctx, string? name, string? os)
    {
        if (!Waking(ctx)) return null;
        PcStore.P(ctx).Edit()!.Remove("wk_until")!.Apply();
        string sys = OsName(os);
        return sys == "" ? $"{name} ligou" : $"{name} ligou no {sys}";
    }

    public static void End(Context ctx) => PcStore.P(ctx).Edit()!.Remove("bs_to")!.Remove("bs_tolabel")!.Remove("bs_until")!.Remove("bs_at")!.Apply();

    /// <summary>
    /// Chamado a cada leitura boa: se o PC já está no sistema pedido, o pedido acabou. Devolve o nome do sistema em que ele voltou
    /// (para o aviso "voltou no Debian 13"), ou null.
    /// </summary>
    public static string? ArrivedAt(Context ctx, string? os)
    {
        if (Pending(ctx) is not { } pend || os == null || !os.Equals(pend.Target, StringComparison.OrdinalIgnoreCase)) return null;
        End(ctx);
        return Show(pend.Label);
    }
}
