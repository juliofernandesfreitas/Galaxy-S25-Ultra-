using Android.App;
using Android.Content;
using Android.Runtime;
using Android.Service.QuickSettings;
using ControleVentoinhasMobile.Services;

namespace ControleVentoinhasMobile.Background;

/// <summary>Botão na cortina do Android: toca para ir ao próximo perfil (pula o da BIOS).</summary>
[Register("com.juliofreitas.controleventoinhas.ProfileTileService")]
public class ProfileTileService : TileService
{
    public override void OnStartListening()
    {
        base.OnStartListening();
        var (s, _) = WidgetBridge.Load();
        Show(s?.ActiveProfile, s != null);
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
                var api = LiveService.Instance.Api ?? new ApiClient(ConnectionStore.Host, ConnectionStore.Port, await ConnectionStore.GetTokenAsync());
                var s = await api.NextProfileAsync();
                WidgetBridge.Save(s);
                Show(s.ActiveProfile, true);
            }
            catch { Show("PC offline", false); }
        });
    }

    void Show(string? profile, bool active)
    {
        var t = QsTile;
        if (t == null) return;
        t.Label = string.IsNullOrEmpty(profile) ? "Perfil do PC" : profile;
        if (OperatingSystem.IsAndroidVersionAtLeast(29)) t.Subtitle = "Central do PC";
        t.State = active ? TileState.Active : TileState.Inactive;
        t.UpdateTile();
    }
}
