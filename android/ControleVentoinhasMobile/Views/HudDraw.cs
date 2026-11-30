using ControleVentoinhas;

namespace ControleVentoinhasMobile.Views;

/// <summary>Desenho feito com o "pincel" da cena (<see cref="IHudCanvas"/>), o mesmo do gabinete.</summary>
public interface IHudDrawable
{
    /// <summary>Desenha em unidades de tela (dp), no mesmo espaço do RectF que o MAUI passa ao Draw.</summary>
    void DrawHud(IHudCanvas c, RectF r);
}

/// <summary>
/// Desenha direto no Canvas do Android, sem a camada do Microsoft.Maui.Graphics (como o Gabinete 3D).
/// O MAUI cria um caminho Java novo para cada linha, um StaticLayout para cada texto e um degradê novo a
/// cada chamada; com as views redesenhando no ritmo da tela (120 Hz) isso pesava. Aqui os pincéis são
/// reaproveitados entre quadros e entre views. Se o Canvas nativo não vier, usa o caminho do MAUI.
/// </summary>
public static class Hud
{
#if ANDROID
    // Um "pincel" só para todas as views: o Android desenha uma view por vez, na thread da tela
    static AndroidHudCanvas? _native;
#endif
    static MauiHudCanvas? _maui;

    /// <summary>
    /// Chamar no Draw de uma GraphicsView. ox/oy/k: deslocamento e escala opcionais (ex.: cena de largura
    /// fixa esticada na largura da view); o <paramref name="d"/> recebe o <paramref name="r"/> sem mudança.
    /// </summary>
    public static void Draw(ICanvas canvas, RectF r, IHudDrawable d, float ox = 0, float oy = 0, float k = 1)
    {
#if ANDROID
        // O MAUI guarda a densidade da tela só para ele (ScalingCanvas): o Canvas nativo chega em pixels
        if (canvas is ScalingCanvas sc && sc.ParentCanvas is Microsoft.Maui.Graphics.Platform.PlatformCanvas pc
            && pc.Canvas is Android.Graphics.Canvas nc)
        {
            long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            float dens = sc.GetScale();
            int save = nc.Save();
            try
            {
                nc.Scale(dens, dens);
                if (ox != 0 || oy != 0) nc.Translate(ox, oy);
                if (k != 1) nc.Scale(k, k);
                var hud = _native ??= new AndroidHudCanvas();
                hud.Begin(nc, dens * k);
                d.DrawHud(hud, r);
                hud.End();
            }
            finally
            {
                nc.RestoreToCount(save);
                FrameClock.AddDrawTicks(System.Diagnostics.Stopwatch.GetTimestamp() - t0);
            }
            return;
        }
#endif
        canvas.SaveState();
        if (ox != 0 || oy != 0) canvas.Translate(ox, oy);
        if (k != 1) canvas.Scale(k, k);
        var m = _maui ??= new MauiHudCanvas();
        m.Canvas = canvas;
        d.DrawHud(m, r);
        canvas.RestoreState();
    }

    public static Rgba ToRgba(this Color c) =>
        new((byte)(c.Red * 255 + 0.5f), (byte)(c.Green * 255 + 0.5f), (byte)(c.Blue * 255 + 0.5f), (byte)(c.Alpha * 255 + 0.5f));

    /// <summary>Cores do tema já convertidas (não converte a cada quadro).</summary>
    public static readonly Rgba Grid = Ui.HudGrid.ToRgba(), Corner = Ui.HudCorner.ToRgba(), HudBorder = Ui.HudBorder.ToRgba(),
        Surface2 = Ui.Surface2.ToRgba(), Back = Ui.Back.ToRgba(), SubText = Ui.SubText.ToRgba(), Text = Ui.Text.ToRgba(),
        Warn = Ui.Warn.ToRgba(), OnAccent = Ui.OnAccent.ToRgba();
}
