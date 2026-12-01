using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace ControleVentoinhas;

/// <summary>
/// Foto da tela do PC para o celular (Windows). O programa já roda na sessão de quem está logado, então
/// é só copiar a tela. Jogo em tela cheia exclusiva pode sair preto (o Windows não deixa copiar).
/// A versão do Linux fica em linux/Servico/Plataforma/ScreenCapture.cs.
/// </summary>
public static class ScreenCapture
{
    public static bool Supported => true;
    public static string? Problem { get; private set; }

    public static List<ScreenInfo> Screens() =>
        Screen.AllScreens.Select((s, i) => new ScreenInfo(i, Name(s, i), s.Bounds.Width, s.Bounds.Height, s.Primary)).ToList();

    static string Name(Screen s, int i) => $"Monitor {i + 1}" + (s.Primary ? " (principal)" : "");

    /// <param name="screen">Índice do monitor (-1 = o principal).</param>
    /// <param name="maxWidth">Largura máxima da foto (a tela é reduzida, nunca aumentada).</param>
    public static ScreenShot? Capture(int screen, int maxWidth, int quality)
    {
        try
        {
            var all = Screen.AllScreens;
            var s = screen >= 0 && screen < all.Length ? all[screen] : Screen.PrimaryScreen ?? all[0];
            var r = s.Bounds;
            using var full = new Bitmap(r.Width, r.Height, PixelFormat.Format24bppRgb);
            using (var g = Graphics.FromImage(full))
            {
                g.CopyFromScreen(r.Location, Point.Empty, r.Size, CopyPixelOperation.SourceCopy);
                DrawCursor(g, r);
            }
            int w = Math.Min(maxWidth, r.Width);
            int h = Math.Max(1, (int)Math.Round(r.Height * (w / (double)r.Width)));
            Bitmap output = full;
            Bitmap? small = null;
            if (w < r.Width)
            {
                small = new Bitmap(w, h, PixelFormat.Format24bppRgb);
                using var g2 = Graphics.FromImage(small);
                g2.InterpolationMode = InterpolationMode.HighQualityBilinear;
                g2.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g2.CompositingQuality = CompositingQuality.HighSpeed;
                g2.DrawImage(full, new Rectangle(0, 0, w, h));
                output = small;
            }
            using (small)
            {
                using var ms = new MemoryStream();
                var jpeg = ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid);
                using var ep = new EncoderParameters(1);
                ep.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, (long)quality);
                output.Save(ms, jpeg, ep);
                Problem = null;
                return new ScreenShot(ms.ToArray(), "image/jpeg", r.Width, r.Height);
            }
        }
        catch (Exception ex)
        {
            // Tela bloqueada (Ctrl+Alt+Del, UAC) ou sessão desconectada: o Windows não entrega a imagem
            Problem = "O Windows não deixou copiar a tela agora (tela bloqueada ou aviso do administrador aberto). " + ex.Message;
            return null;
        }
    }

    static void DrawCursor(Graphics g, Rectangle screen)
    {
        try
        {
            var p = Cursor.Position;
            if (!screen.Contains(p)) return;
            var c = Cursors.Default;
            c.Draw(g, new Rectangle(p.X - screen.X, p.Y - screen.Y, c.Size.Width, c.Size.Height));
        }
        catch { }
    }
}
