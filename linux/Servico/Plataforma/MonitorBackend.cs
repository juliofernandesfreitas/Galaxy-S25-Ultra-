using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;

namespace ControleVentoinhas;

/// <summary>
/// Monitor por DDC/CI no Linux (3.30): usa o programa `ddcutil` (pacote ddcutil) pelo barramento I2C de cada monitor.
/// O serviço roda como root, então tem acesso a /dev/i2c-*; o módulo i2c-dev é carregado aqui se faltar.
/// Variável só de teste: CENTRALDOPC_DDCUTIL (caminho de um ddcutil falso).
/// </summary>
public static class MonitorBackend
{
    public const string Name = "ddcutil";
    public static bool ScreenPowerSupported => false;

    static bool _triedModprobe;

    static string Tool => Environment.GetEnvironmentVariable("CENTRALDOPC_DDCUTIL") is { Length: > 0 } t ? t : "ddcutil";

    /// <summary>Roda o ddcutil em inglês (os leitores esperam o texto em inglês). Lança Win32Exception se o programa não existe.</summary>
    static (int Exit, string Out, string Err) Run(int timeoutMs, params string[] args)
    {
        var psi = new ProcessStartInfo(Tool) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        psi.Environment["LC_ALL"] = "C";
        psi.Environment["LANG"] = "C";
        using var p = Process.Start(psi) ?? throw new Win32Exception("não deu para iniciar o ddcutil");
        var err = p.StandardError.ReadToEndAsync();
        var outp = p.StandardOutput.ReadToEndAsync();
        if (!p.WaitForExit(timeoutMs))
        {
            try { p.Kill(true); } catch { }
            return (-3, "", "o ddcutil demorou mais de " + timeoutMs / 1000 + " s");
        }
        p.WaitForExit();
        return (p.ExitCode, outp.Result, err.Result);
    }

    static string FirstLine(string a, string b) =>
        (a + "\n" + b).Split('\n').Select(s => s.Trim()).FirstOrDefault(s => s.Length > 0) ?? "";

    static bool NoBus(string text) => text.Contains("No /dev/i2c", StringComparison.OrdinalIgnoreCase) || text.Contains("requires module i2c-dev", StringComparison.OrdinalIgnoreCase);

    public static MonitorScanResult Scan()
    {
        try
        {
            var (code, outp, err) = Run(40_000, "detect");
            if (NoBus(outp + err) && !_triedModprobe)
            {
                _triedModprobe = true;
                try { using var m = Process.Start(new ProcessStartInfo("modprobe", "-q i2c-dev") { UseShellExecute = false, CreateNoWindow = true }); m?.WaitForExit(5000); } catch { }
                (code, outp, err) = Run(40_000, "detect");
            }
            if (NoBus(outp + err))
                return new(MonitorScanStatus.NoBus, "O módulo i2c-dev não está carregado. Rode: sudo modprobe i2c-dev (para valer sempre: echo i2c-dev | sudo tee /etc/modules-load.d/i2c-dev.conf).", [], []);
            var (good, invalid) = MonitorModel.ParseDdcutilDetect(outp);
            if (good.Count == 0 && invalid.Count == 0 && code != 0)
                return new(MonitorScanStatus.Error, "O ddcutil não achou monitores: " + FirstLine(err, outp), [], []);
            return new(MonitorScanStatus.Ok, null, good, invalid);
        }
        catch (Win32Exception)
        {
            return new(MonitorScanStatus.Missing, "O ddcutil não está instalado. Instale com: sudo apt install ddcutil", [], []);
        }
    }

    static string Bus(string key) => int.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out int n) ? n.ToString(CultureInfo.InvariantCulture)
        : throw new ArgumentException("monitor inválido");

    public static Dictionary<int, VcpReading> Get(string key, int[] codes, out string? error)
    {
        var args = new List<string> { "--bus", Bus(key), "getvcp" };
        args.AddRange(codes.Select(c => c.ToString("x2", CultureInfo.InvariantCulture)));
        var (code, outp, err) = Run(15_000, args.ToArray());
        var r = MonitorModel.ParseDdcutilGetvcp(outp);
        error = r.Count > 0 ? null : FirstLine(err, outp) is { Length: > 0 } l ? l : "o monitor não respondeu";
        return r;
    }

    public static bool Set(string key, int code, int value, out string? error)
    {
        var (exit, outp, err) = Run(15_000, "--bus", Bus(key), "setvcp", code.ToString("x2", CultureInfo.InvariantCulture), value.ToString(CultureInfo.InvariantCulture), "--noverify");
        error = exit == 0 ? null : FirstLine(err, outp);
        return exit == 0;
    }

    /// <summary>O que o monitor diz aceitar (null se não respondeu: comum, a leitura das capacidades é a parte mais instável do DDC/CI).</summary>
    public static Dictionary<int, List<int>>? Caps(string key)
    {
        var (exit, outp, _) = Run(40_000, "--bus", Bus(key), "capabilities");
        if (exit != 0) return null;
        var r = MonitorModel.ParseDdcutilCapabilities(outp);
        return r.Count > 0 ? r : null;
    }

    /// <summary>Apagar a tela do computador (não do monitor) só existe no Windows; no Linux o serviço não tem sessão gráfica.</summary>
    public static string? ScreenPower(bool on) => "Apagar só a tela só funciona no Windows. Use a energia do monitor (power).";
}
