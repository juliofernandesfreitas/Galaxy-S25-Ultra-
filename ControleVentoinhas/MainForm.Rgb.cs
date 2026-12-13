namespace ControleVentoinhas;

// Luzes RGB da placa-mãe (aba "RGB"): o serviço que conversa com o OpenRGB e a ligação com o celular.
public partial class MainForm
{
    RgbService? _rgb;
    RgbPage? _rgbPage;

    void BuildRgbPage()
    {
        _rgb = new RgbService(_hw, _cfg.Rgb);
        _rgb.StatusChanged += () =>
        {
            try { if (IsHandleCreated && !IsDisposed) BeginInvoke(() => { if (!IsDisposed && !Disposing && !_exiting) _rgbPage?.RefreshStatus(); }); } catch { }
        };
        _rgbPage = new RgbPage(_cfg, () => _rgb, RgbChanged);
        AddPage("RGB", _rgbPage);
    }

    /// <summary>As preferências das luzes mudaram (aqui ou pelo celular): manda para as luzes e salva.</summary>
    void RgbChanged()
    {
        _rgb?.Apply(_cfg.Rgb);
        _saver.Request();
    }

    /// <summary>Ao fechar: o efeito que anda para numa cor cheia e a conexão com o OpenRGB fecha.</summary>
    void StopRgb()
    {
        var r = _rgb;
        _rgb = null;
        try { r?.Dispose(); } catch { }
    }

    RgbService? IRemoteHost.Rgb => _rgb;

    void IRemoteHost.RgbChanged()
    {
        RgbChanged();
        _rgbPage?.RefreshAll();
    }
}
