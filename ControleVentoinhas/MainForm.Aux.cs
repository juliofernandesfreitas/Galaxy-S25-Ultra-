namespace ControleVentoinhas;

// Entradas "Auxiliar" (AUXTIN) sem nada ligado: ficam paradas num valor sem sentido.
// Nos primeiros 3 minutos o programa observa; as que não mudaram nada são escondidas uma vez
// (só se o usuário nunca mexeu nelas). Dá para mostrar de novo na aba Sensores.
public partial class MainForm
{
    readonly Dictionary<string, (float Min, float Max)> _auxSeen = new();
    DateTime _auxSince = DateTime.Now;
    bool _auxDone;

    void CheckAuxSensors()
    {
        if (_auxDone) return;
        foreach (var t in _hw.Temps)
        {
            if (t.Sensor == null || !t.DefaultLabel.Contains("AUXTIN") || t.Sensor.Value is not float v || float.IsNaN(v)) continue;
            _auxSeen[t.Id] = _auxSeen.TryGetValue(t.Id, out var mm) ? (Math.Min(mm.Min, v), Math.Max(mm.Max, v)) : (v, v);
        }
        if ((DateTime.Now - _auxSince).TotalMinutes < 3) return;
        _auxDone = true;
        bool changed = false;
        foreach (var (id, mm) in _auxSeen)
            if (mm.Max - mm.Min < 0.5f && !_cfg.Sensors.ContainsKey(id))
            {
                _cfg.Sensors[id] = new SensorPrefs { Hidden = true };
                changed = true;
            }
        if (!changed) return;
        OnSensorsChanged();
        _sensors?.ReloadFromConfig();
        _saver.Request();
    }
}
