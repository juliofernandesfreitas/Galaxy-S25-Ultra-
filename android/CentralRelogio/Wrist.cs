using Android.Content;
using Android.Hardware;

namespace CentralRelogio;

/// <summary>
/// Trava "só no pulso": comandos críticos (desligar, reiniciar, suspender, reiniciar no outro sistema e os timers de desligar)
/// só valem com o relógio no pulso. Usa o sensor de relógio fora do pulso do Android (TYPE_LOW_LATENCY_OFFBODY_DETECT), lido na
/// hora do comando. Sem o sensor, ou sem resposta em 1,2 s, o comando passa (o relógio não deixa de funcionar por causa da trava).
/// Chave "wrist_lock" (padrão ligada), alterada em Ajustes.
/// </summary>
static class Wrist
{
    public const string Pref = "wrist_lock";
    const int OffbodyType = 34; // Sensor.TYPE_LOW_LATENCY_OFFBODY_DETECT (API 26)

    public static bool Enabled(Context ctx) => PcStore.P(ctx).GetBoolean(Pref, true);

    /// <summary>Ações que a trava vale (as outras, como ligar, trocar de perfil e cancelar, passam sempre).</summary>
    public static bool Critical(string action) => action is "shutdown" or "restart" or "sleep" or "bootswitch" or "t15" or "t30" or "t60";

    /// <summary>true = pode (no pulso, trava desligada, ou sem como saber).</summary>
    public static async Task<bool> OnWristAsync(Context ctx)
    {
        if (!Enabled(ctx)) return true;
        SensorManager? sm = null;
        Sensor? sensor = null;
        try
        {
            sm = (SensorManager?)ctx.GetSystemService(Context.SensorService);
            sensor = sm?.GetDefaultSensor((SensorType)OffbodyType);
        }
        catch { }
        if (sm == null || sensor == null) return true;

        var tcs = new TaskCompletionSource<bool>();
        var l = new Listener(tcs);
        try
        {
            if (!sm.RegisterListener(l, sensor, SensorDelay.Normal)) return true;
            var done = await Task.WhenAny(tcs.Task, Task.Delay(1200));
            return done != tcs.Task || await tcs.Task;
        }
        catch { return true; }
        finally { try { sm.UnregisterListener(l); } catch { } }
    }

    sealed class Listener(TaskCompletionSource<bool> tcs) : Java.Lang.Object, ISensorEventListener
    {
        // O sensor avisa quando muda e, ao registrar, entrega o estado de agora: 1.0 = no pulso, 0.0 = fora.
        public void OnSensorChanged(SensorEvent? e) { if (e?.Values is { Count: > 0 } v) tcs.TrySetResult(v[0] >= 0.5f); }
        public void OnAccuracyChanged(Sensor? sensor, SensorStatus accuracy) { }
    }

    public const string Refused = "Coloque o relógio no pulso";
}
