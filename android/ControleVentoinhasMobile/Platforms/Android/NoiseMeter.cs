using Android.Media;

namespace ControleVentoinhasMobile;

/// <summary>
/// Medidor de barulho pelo microfone do celular, com ponderação A (como os decibelímetros).
/// Usa a fonte VOICE_RECOGNITION (sem controle automático de volume; o Android pede que ela
/// dê ~2500 de RMS para 90 dB SPL), então dB ≈ dBFS + 112. O ajuste fino fica em <see cref="Offset"/>.
/// </summary>
public sealed class NoiseMeter : IDisposable
{
    const int Rate = 48000, N = 4096;
    public const float DefaultOffset = 112.3f;

    AudioRecord? _rec;
    Thread? _thread;
    volatile bool _run;
    double _power = -1;   // média exponencial (potência), ~1 s
    readonly object _lock = new();
    readonly List<double> _window = new();
    bool _collecting;

    /// <summary>Somado ao dBFS para virar dB (calibração do celular).</summary>
    public static float Offset
    {
        get => Preferences.Default.Get("noiseOffset", DefaultOffset);
        set => Preferences.Default.Set("noiseOffset", Math.Clamp(value, 80f, 140f));
    }

    /// <summary>Nível agora (dB A, média de ~1 s). null = ainda não mediu.</summary>
    public float? Level { get; private set; }
    /// <summary>Uma leitura nova (a cada ~85 ms).</summary>
    public event Action<float>? Updated;
    public string? Error { get; private set; }

    public static async Task<bool> AskPermissionAsync()
    {
        var st = await Permissions.CheckStatusAsync<Permissions.Microphone>();
        if (st != PermissionStatus.Granted) st = await Permissions.RequestAsync<Permissions.Microphone>();
        return st == PermissionStatus.Granted;
    }

    public bool Start()
    {
        if (_run) return true;
        try
        {
            int min = AudioRecord.GetMinBufferSize(Rate, ChannelIn.Mono, Encoding.Pcm16bit);
            _rec = new AudioRecord(AudioSource.VoiceRecognition, Rate, ChannelIn.Mono, Encoding.Pcm16bit, Math.Max(min, N * 4));
            if (_rec.State != State.Initialized) { Error = "Não consegui abrir o microfone."; _rec.Release(); _rec = null; return false; }
            _rec.StartRecording();
            _run = true;
            _power = -1;
            _thread = new Thread(Loop) { IsBackground = true, Name = "Medidor de barulho" };
            _thread.Start();
            return true;
        }
        catch (Exception ex) { Error = ex.Message; return false; }
    }

    public void Stop()
    {
        _run = false;
        _thread?.Join(400);
        _thread = null;
        try { _rec?.Stop(); } catch { }
        _rec?.Release();
        _rec = null;
    }

    /// <summary>Junta as leituras por um tempo e devolve a média em energia (dB).</summary>
    public async Task<float?> AverageAsync(TimeSpan time, CancellationToken ct)
    {
        lock (_lock) { _window.Clear(); _collecting = true; }
        try { await Task.Delay(time, ct); }
        finally { lock (_lock) _collecting = false; }
        lock (_lock)
        {
            if (_window.Count == 0) return null;
            return (float)(10 * Math.Log10(_window.Average()) + Offset);
        }
    }

    void Loop()
    {
        var buf = new short[N];
        var re = new double[N];
        var im = new double[N];
        var win = new double[N];
        for (int i = 0; i < N; i++) win[i] = 0.5 - 0.5 * Math.Cos(2 * Math.PI * i / (N - 1));
        var weight = new double[N / 2];
        for (int k = 1; k < N / 2; k++) weight[k] = AWeight(k * (double)Rate / N);
        int got = 0;
        while (_run)
        {
            int r = _rec?.Read(buf, got, N - got) ?? -1;
            if (r <= 0) { Thread.Sleep(20); continue; }
            got += r;
            if (got < N) continue;
            got = 0;
            double mean = 0;
            for (int i = 0; i < N; i++) mean += buf[i];
            mean /= N;
            for (int i = 0; i < N; i++) { re[i] = (buf[i] - mean) / 32768.0 * win[i]; im[i] = 0; }
            Fft(re, im);
            // Parseval: média do quadrado = soma |X|² / N², os dois lados do espectro; janela de Hann tira 0,375 da energia
            double sum = 0;
            for (int k = 1; k < N / 2; k++) sum += 2 * (re[k] * re[k] + im[k] * im[k]) * weight[k];
            double ms = sum / ((double)N * N) / 0.375;
            ms = Math.Max(ms, 1e-12);
            lock (_lock) if (_collecting) _window.Add(ms);
            double a = 85.0 / 1000;   // ~85 ms por leitura → média de ~1 s
            _power = _power < 0 ? ms : _power + (ms - _power) * (1 - Math.Exp(-a / 1.0));
            float db = (float)(10 * Math.Log10(_power) + Offset);
            Level = db;
            try { Updated?.Invoke(db); } catch { }
        }
    }

    /// <summary>Ganho (em potência) da curva A na frequência f (IEC 61672).</summary>
    static double AWeight(double f)
    {
        double f2 = f * f;
        double ra = 12194.0 * 12194.0 * f2 * f2 /
                    ((f2 + 20.6 * 20.6) * Math.Sqrt((f2 + 107.7 * 107.7) * (f2 + 737.9 * 737.9)) * (f2 + 12194.0 * 12194.0));
        double gain = ra * 1.2589;   // +2,0 dB: 1 kHz fica em 0 dB
        return gain * gain;
    }

    static void Fft(double[] re, double[] im)
    {
        int n = re.Length;
        for (int i = 1, j = 0; i < n; i++)
        {
            int bit = n >> 1;
            for (; (j & bit) != 0; bit >>= 1) j ^= bit;
            j ^= bit;
            if (i < j) { (re[i], re[j]) = (re[j], re[i]); (im[i], im[j]) = (im[j], im[i]); }
        }
        for (int len = 2; len <= n; len <<= 1)
        {
            double ang = -2 * Math.PI / len, wr = Math.Cos(ang), wi = Math.Sin(ang);
            for (int i = 0; i < n; i += len)
            {
                double cr = 1, ci = 0;
                for (int k = 0; k < len / 2; k++)
                {
                    int a = i + k, b = a + len / 2;
                    double tr = re[b] * cr - im[b] * ci, ti = re[b] * ci + im[b] * cr;
                    re[b] = re[a] - tr; im[b] = im[a] - ti;
                    re[a] += tr; im[a] += ti;
                    double nr = cr * wr - ci * wi; ci = cr * wi + ci * wr; cr = nr;
                }
            }
        }
    }

    public void Dispose() => Stop();
}
