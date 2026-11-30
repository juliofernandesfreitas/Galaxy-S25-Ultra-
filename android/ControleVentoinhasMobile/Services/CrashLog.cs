namespace ControleVentoinhasMobile.Services;

/// <summary>
/// Se o app fechar por erro, guarda o motivo num arquivo. Na próxima abertura pergunta se quer enviar
/// o relatório (pelo compartilhar do Android: WhatsApp, e-mail…), para dar para corrigir o problema.
/// </summary>
public static class CrashLog
{
    static string FilePath => Path.Combine(FileSystem.AppDataDirectory, "ultimo-erro.txt");
    static bool _installed;

    public static void Install()
    {
        if (_installed) return;
        _installed = true;
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Write(e.ExceptionObject as Exception, "UnhandledException");
#if ANDROID
        Android.Runtime.AndroidEnvironment.UnhandledExceptionRaiser += (_, e) => Write(e.Exception, "Android");
#endif
    }

    static void Write(Exception? ex, string kind)
    {
        if (ex == null) return;
        try
        {
            string text = $"Central do PC (celular) {AppInfo.Current.VersionString} ({AppInfo.Current.BuildString})\n" +
                          $"{DeviceInfo.Current.Manufacturer} {DeviceInfo.Current.Model} · Android {DeviceInfo.Current.VersionString}\n" +
                          $"{DateTime.Now:dd/MM/yyyy HH:mm:ss} · {kind}\n\n{ex}";
            File.WriteAllText(FilePath, text);
        }
        catch { }
    }

    /// <summary>Chamar com a tela já aberta: oferece enviar o relatório do último fechamento por erro.</summary>
    public static async Task OfferAsync(Page page)
    {
        string text;
        try
        {
            if (!File.Exists(FilePath)) return;
            text = File.ReadAllText(FilePath);
            File.Delete(FilePath);
        }
        catch { return; }
        try
        {
            if (!await page.DisplayAlertAsync("O app fechou sozinho", "Da última vez o app fechou por um erro. Quer enviar o relatório para ele ser corrigido?", "Enviar relatório", "Agora não"))
                return;
            await Share.Default.RequestAsync(new ShareTextRequest { Title = "Relatório de erro · Central do PC", Subject = "Relatório de erro · Central do PC", Text = text });
        }
        catch { }
    }
}
