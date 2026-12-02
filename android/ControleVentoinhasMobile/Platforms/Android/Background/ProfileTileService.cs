using Android.App;
using Android.Content;
using Android.Runtime;
using Android.Service.QuickSettings;
using ControleVentoinhasMobile.Services;

namespace ControleVentoinhasMobile.Background;

/// <summary>
/// Botão na cortina do Android: mostra o perfil e as temperaturas (CPU e GPU) e, a cada toque, vai ao próximo perfil (pula o da BIOS).
/// Ao abrir a cortina, busca um status novo do PC; com o app aberto, o status chega sozinho a cada 3 s (WidgetBridge).
/// </summary>
[Register("com.juliofreitas.controleventoinhas.ProfileTileService")]
public class ProfileTileService : TileService
{
    public override void OnStartListening()
    {
        base.OnStartListening();
        var (s, when) = WidgetBridge.Load();
        bool fresh = s != null && (DateTime.Now - when).TotalSeconds < 60;
        Show(s?.ActiveProfile, fresh, s, fresh);
        if (fresh || !ConnectionStore.HasPc) return;
        Task.Run(async () =>
        {
            try
            {
                var st = await LiveService.CallAnyAsync((api, ct) => api.GetStatusAsync(ct));
                WidgetBridge.Save(st);
                Show(st.ActiveProfile, true, st, true);
            }
            catch { Show(s?.ActiveProfile, false, s, false); }
        });
    }

    /// <summary>Pede ao Android para redesenhar o botão (chamado quando chega status novo).</summary>
    public static void Refresh(Context ctx)
    {
        try { RequestListeningState(ctx, new ComponentName(ctx, Java.Lang.Class.FromType(typeof(ProfileTileService)))); }
        catch { }
    }

    public override void OnClick()
    {
        base.OnClick();
        Show("Trocando…", true);
        Task.Run(async () =>
        {
            try
            {
                if (!ConnectionStore.HasPc) { Show("Sem PC", false); return; }
                var s = await LiveService.CallAnyAsync((api, ct) => api.NextProfileAsync(ct));
                WidgetBridge.Save(s);
                Show(s.ActiveProfile, true, s, true);
            }
            catch { Show("PC offline", false); }
        });
    }

    void Show(string? profile, bool active, StatusDto? s = null, bool live = false)
    {
        var t = QsTile;
        if (t == null) return;
        t.Label = string.IsNullOrEmpty(profile) ? "Perfil do PC" : profile;
        if (OperatingSystem.IsAndroidVersionAtLeast(29)) t.Subtitle = Temps(s, live);
        t.State = active ? TileState.Active : TileState.Inactive;
        t.UpdateTile();
    }

    /// <summary>"CPU 54° · GPU 48°" (com o PC ligado) ou "Central do PC".</summary>
    static string Temps(StatusDto? s, bool live)
    {
        if (s == null || !live) return "Central do PC";
        var cpu = s.Temp("virtual:cpu")?.Value;
        var gpu = s.Temp("virtual:gpu")?.Value;
        if (cpu == null && gpu == null) return "Central do PC";
        return string.Join(" · ", new[] { cpu is { } c ? $"CPU {c:0}°" : null, gpu is { } g ? $"GPU {g:0}°" : null }.Where(x => x != null));
    }
}
