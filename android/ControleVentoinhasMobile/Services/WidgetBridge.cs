using System.Text.Json;

namespace ControleVentoinhasMobile.Services;

/// <summary>Último status conhecido, guardado para o widget da tela inicial.</summary>
public static partial class WidgetBridge
{
    const string KSnapshot = "widget_snapshot", KTime = "widget_time";
    static DateTime _lastPush;

    public static void Save(StatusDto s)
    {
        Preferences.Set(KSnapshot, JsonSerializer.Serialize(s, Json.Options));
        Preferences.Set(KTime, DateTime.Now.Ticks);
    }

    public static (StatusDto? Status, DateTime When) Load()
    {
        try
        {
            var json = Preferences.Get(KSnapshot, (string?)null);
            var s = json == null ? null : JsonSerializer.Deserialize<StatusDto>(json, Json.Options);
            return (s, new DateTime(Preferences.Get(KTime, 0L)));
        }
        catch { return (null, default); }
    }

    /// <summary>Chamado a cada status recebido pelo app aberto: atualiza o widget no máximo a cada 3 s.</summary>
    public static void OnStatus(StatusDto s)
    {
        if ((DateTime.UtcNow - _lastPush).TotalSeconds < 3) return;
        _lastPush = DateTime.UtcNow;
        try
        {
            Save(s);
            RefreshWidgets();
        }
        catch { }
    }

    static partial void RefreshWidgets();
}
