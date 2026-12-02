using Android.Content;
using Android.Graphics;
using AColor = Android.Graphics.Color;

namespace CentralRelogio;

/// <summary>
/// Tela 3, ajustes rápidos: quatro blocos (Conexão, Avisos, Exibição, Tema) em grade 2×2 e um botão para parear
/// pelo Wi‑Fi. Cada toque troca o valor na hora; nada de listas rolando.
/// </summary>
sealed class SettingsPage(Context ctx, HudState st) : RoundPage(ctx, st)
{
    readonly RectF _t = new();

    record Tile(string Id, string Title);
    static readonly Tile[] Tiles = { new("conn", "Conexão"), new("avisos", "Avisos no pulso"), new("clean", "Exibição"), new("tema", "Tema") };

    RectF TileRect(int i, float w)
    {
        float c = w / 2f, tw = w * 0.385f, th = w * 0.25f, gap = w * 0.022f;
        int col = i % 2, row = i / 2;
        float left = col == 0 ? c - gap / 2 - tw : c + gap / 2, top = row == 0 ? c - gap / 2 - th - w * 0.02f : c + gap / 2 - w * 0.02f;
        return new RectF(left, top, left + tw, top + th);
    }

    RectF PairRect(float w) { float c = w / 2f; return new RectF(c - w * 0.19f, w * 0.775f, c + w * 0.19f, w * 0.775f + w * 0.085f); }

    protected override void OnTap(float x, float y)
    {
        float w = Width;
        for (int i = 0; i < Tiles.Length; i++)
            if (TileRect(i, w).Contains(x, y)) { Hud.Haptic(this); St.Setting?.Invoke(Tiles[i].Id); return; }
        if (PairRect(w).Contains(x, y)) { Hud.Haptic(this); St.Setting?.Invoke("parear"); }
    }

    (string Value, AColor Color) ValueOf(string id) => id switch
    {
        "conn" => (St.Mode switch { "phone" => "Só celular", "wifi" => "Só Wi‑Fi", _ => "Celular + Wi‑Fi" }, Pal.Accent),
        "avisos" => (St.Alerts ? "Ligados" : "Desligados", St.Alerts ? Pal.Good : Pal.Sub),
        "clean" => (St.Clean ? "Clean" : "Completo", Pal.Accent),
        _ => (Pal.Cur.Name, Pal.Primary),
    };

    protected override void OnDraw(Canvas canvas)
    {
        float w = Width, c = w / 2f;
        canvas.DrawColor(Pal.Black);
        Hud.Line(canvas, "Ajustes", c, w * 0.145f, w * 0.052f, Pal.Sub, Pal.Body, w * 0.3f);
        for (int i = 0; i < Tiles.Length; i++)
        {
            var r = TileRect(i, w);
            var (value, col) = ValueOf(Tiles[i].Id);
            P.SetStyle(Paint.Style.Fill);
            P.Color = Pal.Tint(col, 26);
            canvas.DrawRoundRect(r, w * 0.07f, w * 0.07f, P);
            P.SetStyle(Paint.Style.Stroke);
            P.StrokeWidth = w * 0.006f;
            P.Color = Pal.Tint(col, 150);
            canvas.DrawRoundRect(r, w * 0.07f, w * 0.07f, P);
            float cx = r.CenterX(), maxW = r.Width() - w * 0.04f;
            Hud.Line(canvas, Tiles[i].Title, cx, r.Top + w * 0.062f, w * 0.042f, Pal.Sub, Pal.Body, maxW);
            Hud.Block(canvas, value, cx, r.Top + w * 0.145f, w * 0.058f, col, Pal.Body, maxW, bold: true);
            if (Tiles[i].Id == "tema")
            {
                // Três bolinhas com as cores do tema atual
                P.SetStyle(Paint.Style.Fill);
                float y = r.Bottom - w * 0.03f;
                foreach (var (dx, cc) in new[] { (-1, Pal.Primary), (0, Pal.Secondary), (1, Pal.Accent) })
                { P.Color = cc; canvas.DrawCircle(cx + dx * w * 0.032f, y, w * 0.011f, P); }
            }
        }
        var pr = PairRect(w);
        bool need = St.Mode == "wifi" && !St.HasDirect;
        var pc = need ? Pal.Warn : Pal.Sub;
        P.SetStyle(Paint.Style.Stroke);
        P.StrokeWidth = w * 0.006f;
        P.Color = need ? pc : Pal.Line;
        canvas.DrawRoundRect(pr, pr.Height() / 2f, pr.Height() / 2f, P);
        Hud.Line(canvas, St.HasDirect ? "Reparear Wi‑Fi" : "Parear Wi‑Fi", pr.CenterX(), pr.CenterY() + w * 0.017f, w * 0.044f, pc, Pal.Body, pr.Width() - w * 0.04f);
    }
}
