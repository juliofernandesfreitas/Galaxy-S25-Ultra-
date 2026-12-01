using System.Globalization;

namespace ControleVentoinhas;

// =====================================================================================
//  Desenho da aba Saúde (comum ao Windows, à janela do Linux e ao celular), com o pincel
//  IHudCanvas. Os gráficos pequenos (desgaste, teste, barulho, meses) ficam em SaudeDraw;
//  a página inteira do PC fica em SaudeScene.
// =====================================================================================

public static class SaudeDraw
{
    static readonly CultureInfo Br = CultureInfo.GetCultureInfo("pt-BR");

    public static Rgba LevelColor(int level, ScenePalette p) => level switch { 2 => p.Red, 1 => p.Yellow, 0 => p.Teal, _ => p.Slate };
    public static string LevelName(int level) => level switch { 2 => "TROCAR LOGO", 1 => "ATENÇÃO", 0 => "BOA", _ => "APRENDENDO" };
    public static Rgba OsColor(string os, ScenePalette p) => os == "Windows" ? p.Sky : os == "Linux" ? p.Orange : p.Teal;

    /// <summary>Rotação de cada dia (no mesmo %), com a do começo tracejada.</summary>
    public static void WearChart(IHudCanvas c, float x, float y, float w, float h, FanWearInfo f, ScenePalette p)
    {
        c.FillRound(x, y, w, h, 8, p.Surface);
        var pts = f.Points;
        if (pts.Count < 2)
        {
            c.Text(pts.Count == 0 ? "sem medidas ainda" : "1 dia medido", x, y, w, h, p.SubText, 11, HudFont.Body, 0);
            return;
        }
        float lo = pts.Min(q => q.Rpm), hi = pts.Max(q => q.Rpm);
        if (f.BaseRpm is float b) { lo = Math.Min(lo, b); hi = Math.Max(hi, b); }
        float span = Math.Max(hi - lo, Math.Max(40, hi * 0.06f));
        float mid = (hi + lo) / 2; lo = mid - span * 0.6f; hi = mid + span * 0.6f;
        var d0 = DateTime.ParseExact(pts[0].Date, "yyyy-MM-dd", CultureInfo.InvariantCulture);
        var d1 = DateTime.ParseExact(pts[^1].Date, "yyyy-MM-dd", CultureInfo.InvariantCulture);
        float days = Math.Max(1, (float)(d1 - d0).TotalDays);
        float px(string d) => x + 8 + (w - 16) * (float)((DateTime.ParseExact(d, "yyyy-MM-dd", CultureInfo.InvariantCulture) - d0).TotalDays / days);
        float py(float v) => y + h - 6 - (h - 12) * (v - lo) / (hi - lo);
        var col = LevelColor(f.Level, p);
        if (f.BaseRpm is float br) c.Line(x + 6, py(br), x + w - 6, py(br), p.SubText.Alpha(0.6f), 1, new[] { 4f, 4f });
        var xy = new float[pts.Count * 2];
        for (int i = 0; i < pts.Count; i++) { xy[i * 2] = px(pts[i].Date); xy[i * 2 + 1] = py(pts[i].Rpm); }
        var fill = new float[xy.Length + 4];
        Array.Copy(xy, fill, xy.Length);
        fill[^4] = xy[^2]; fill[^3] = y + h - 2; fill[^2] = xy[0]; fill[^1] = y + h - 2;
        c.FillPolygonLinear(fill, x, y, col.Alpha(0.28f), x, y + h, col.Alpha(0.02f));
        c.StrokePolyline(xy, col, 2);
        c.FillCircle(xy[^2], xy[^1], 3, col);
    }

    /// <summary>Temperatura do processador no teste (a cada 5 s), com as fases. other = o teste de antes, para comparar.</summary>
    public static void TestTrace(IHudCanvas c, float x, float y, float w, float h, IReadOnlyList<float> trace, IReadOnlyList<float>? other, ScenePalette p, float font = 10.5f)
    {
        c.FillRound(x, y, w, h, 8, p.Surface);
        int total = SaudeMath.TotalSec / 5 + 1;
        float lx = x + 30, lw = w - 38, ty = y + 18, th = h - 34;
        // Fases
        float fx(float sec) => lx + lw * sec / SaudeMath.TotalSec;
        c.FillRect(fx(SaudeMath.IdleSec), ty, fx(SaudeMath.IdleSec + SaudeMath.LoadSec) - fx(SaudeMath.IdleSec), th, p.Orange.Alpha(0.07f));
        c.Text("repouso", fx(0), y + 2, fx(SaudeMath.IdleSec) - fx(0), 14, p.SubText, font, HudFont.Body, 0);
        c.Text("carga no processador", fx(SaudeMath.IdleSec), y + 2, fx(SaudeMath.IdleSec + SaudeMath.LoadSec) - fx(SaudeMath.IdleSec), 14, p.Orange, font, HudFont.Body, 0);
        c.Text("esfriar", fx(SaudeMath.IdleSec + SaudeMath.LoadSec), y + 2, fx(SaudeMath.TotalSec) - fx(SaudeMath.IdleSec + SaudeMath.LoadSec), 14, p.SubText, font, HudFont.Body, 0);
        var all = trace.Concat(other ?? Array.Empty<float>()).ToList();
        if (all.Count == 0)
        {
            c.Text("o gráfico aparece quando o teste começar", x, ty, w, th, p.SubText, font + 0.5f, HudFont.Body, 0);
            return;
        }
        float lo = MathF.Floor(all.Min() / 5) * 5 - 2, hi = MathF.Ceiling(all.Max() / 5) * 5 + 2;
        if (hi - lo < 20) hi = lo + 20;
        float py(float v) => ty + th - th * (v - lo) / (hi - lo);
        for (int k = 0; k <= 2; k++)
        {
            float v = lo + (hi - lo) * k / 2, yy = py(v);
            c.Line(lx, yy, lx + lw, yy, p.Border.Alpha(0.5f), 1);
            c.Text($"{v:0}°", x + 2, yy - 8, 26, 16, p.SubText, font - 0.5f, HudFont.Mono, 1);
        }
        void Series(IReadOnlyList<float> s, Rgba col, float width)
        {
            if (s.Count == 0) return;
            var xy = new float[Math.Min(s.Count, total) * 2];
            for (int i = 0; i < xy.Length / 2; i++) { xy[i * 2] = fx(i * 5); xy[i * 2 + 1] = py(s[i]); }
            if (xy.Length >= 4) c.StrokePolyline(xy, col, width); else c.FillCircle(xy[0], xy[1], width, col);
        }
        if (other != null) Series(other, p.SubText.Alpha(0.8f), 1.6f);
        Series(trace, p.Teal, 2.2f);
    }

    /// <summary>Barulho medido em cada %, a linha do limite e o teto que o PC usa.</summary>
    public static void NoiseChart(IHudCanvas c, float x, float y, float w, float h, NoiseInfo n, ScenePalette p, float? live = null, float font = 10.5f)
    {
        c.FillRound(x, y, w, h, 8, p.Surface);
        float lx = x + 34, lw = w - 44, ty = y + 10, th = h - 30;
        if (lw < 10) return;
        var pts = n.Points.OrderBy(q => q.Pct).ToList();
        float lo = 20, hi = 60;
        var ys = pts.Select(q => q.Db).Append(n.LimitDb).ToList();
        if (live is float lv) ys.Add(lv);
        lo = MathF.Floor((ys.Min() - 3) / 5) * 5; hi = MathF.Ceiling((ys.Max() + 3) / 5) * 5;
        if (hi - lo < 15) hi = lo + 15;
        float px(float pct) => lx + lw * pct / 100;
        float py(float db) => ty + th - th * (db - lo) / (hi - lo);
        for (int k = 0; k <= 2; k++)
        {
            float v = lo + (hi - lo) * k / 2, yy = py(v);
            c.Line(lx, yy, lx + lw, yy, p.Border.Alpha(0.5f), 1);
            c.Text($"{v:0}", x + 2, yy - 8, 28, 16, p.SubText, font - 0.5f, HudFont.Mono, 1);
        }
        c.Text("0%", px(0), ty + th + 2, 40, 16, p.SubText, font - 0.5f, HudFont.Mono, -1);
        c.Text("50%", px(50) - 20, ty + th + 2, 40, 16, p.SubText, font - 0.5f, HudFont.Mono, 0);
        c.Text("100%", px(100) - 44, ty + th + 2, 44, 16, p.SubText, font - 0.5f, HudFont.Mono, 1);
        c.Text("dB", x + 2, ty + th + 2, 28, 16, p.SubText, font - 0.5f, HudFont.Mono, 1);
        // Faixa acima do limite
        float ly = py(n.LimitDb);
        c.FillRect(lx, ty, lw, Math.Max(0, ly - ty), p.Red.Alpha(0.06f));
        c.Line(lx, ly, lx + lw, ly, p.Red.Alpha(0.85f), 1.4f, new[] { 6f, 4f });
        c.Text($"limite {n.LimitDb:0} dB", lx + 4, ly - 17, 120, 16, p.Red, font, HudFont.MonoBold);
        if (pts.Count >= 2)
        {
            var xy = new float[pts.Count * 2];
            for (int i = 0; i < pts.Count; i++) { xy[i * 2] = px(pts[i].Pct); xy[i * 2 + 1] = py(pts[i].Db); }
            c.StrokePolyline(xy, p.Sky, 2.2f);
            for (int i = 0; i < pts.Count; i++) c.FillCircle(xy[i * 2], xy[i * 2 + 1], 3.2f, pts[i].Db > n.LimitDb ? p.Red : p.Sky);
        }
        else c.Text("ainda não medido", lx, ty, lw, th, p.SubText, font + 0.5f, HudFont.Body, 0);
        if (n.Enabled && n.CapPercent is float cap)
        {
            float cx = px(cap);
            c.Line(cx, ty, cx, ty + th, (n.Released ? p.Orange : p.Teal).Alpha(0.9f), 2);
            c.Text($"teto {cap:0}%", Math.Min(cx + 4, lx + lw - 70), ty + th - 18, 70, 16, n.Released ? p.Orange : p.Teal, font, HudFont.MonoBold);
        }
        if (n.HoldPercent is float hp) c.Line(px(hp), ty, px(hp), ty + th, p.Yellow, 1.5f, new[] { 3f, 3f });
        if (live is float l2)
        {
            float yy = py(l2);
            c.FillCircle(lx + lw - 6, yy, 5, l2 > n.LimitDb ? p.Red : p.Teal);
            c.Text($"{l2:0} dB agora", lx + lw - 120, yy - 20, 110, 16, l2 > n.LimitDb ? p.Red : p.Teal, font, HudFont.MonoBold, 1);
        }
    }

    /// <summary>Horas ligadas por mês, uma barra por sistema, com o custo em cima.</summary>
    public static void MonthBars(IHudCanvas c, float x, float y, float w, float h, IReadOnlyList<MonthUsage> months, ScenePalette p, int maxMonths = 6, float font = 10.5f)
    {
        c.FillRound(x, y, w, h, 8, p.Surface);
        var keys = months.Select(m => m.Month).Distinct().OrderBy(m => m, StringComparer.Ordinal).ToList();
        if (keys.Count > maxMonths) keys = keys.Skip(keys.Count - maxMonths).ToList();
        if (keys.Count == 0)
        {
            c.Text("O tempo ligado aparece aqui a partir do primeiro dia medido.", x + 10, y, w - 20, h, p.SubText, font + 0.5f, HudFont.Body, 0, wrap: true);
            return;
        }
        var oss = months.Where(m => keys.Contains(m.Month)).OrderBy(m => !m.Self).Select(m => m.Os).Distinct().ToList();
        float maxH = (float)Math.Max(1, months.Where(m => keys.Contains(m.Month)).Max(m => m.Hours));
        float top = y + 30, bottom = y + h - 44, bh = bottom - top;
        // Legenda: cor de cada sistema
        float lgx = x + 12;
        foreach (var os in months.OrderBy(m => !m.Self).Select(m => m.Os).Distinct())
        {
            c.FillRound(lgx, y + h - 17, 10, 10, 3, OsColor(os, p));
            c.Text(os, lgx + 14, y + h - 22, 90, 20, p.SubText, font, HudFont.Body);
            lgx += 24 + os.Length * 7.5f + 10;
        }
        c.Text("horas ligadas · custo do mês em cima", x, y + h - 22, w - 10, 20, p.SubText.Alpha(0.8f), font - 0.5f, HudFont.Body, 1);
        float gw = (w - 16) / keys.Count, bw = Math.Min(28, (gw - 14) / Math.Max(1, oss.Count));
        for (int i = 0; i < keys.Count; i++)
        {
            float gx = x + 8 + gw * i, startX = gx + (gw - bw * oss.Count - 4 * (oss.Count - 1)) / 2;
            double cost = 0;
            for (int k = 0; k < oss.Count; k++)
            {
                var m = months.FirstOrDefault(q => q.Month == keys[i] && q.Os == oss[k]);
                float hh = m == null ? 0 : bh * (float)(m.Hours / maxH);
                float bx = startX + k * (bw + 4);
                var col = OsColor(oss[k], p);
                c.FillRound(bx, bottom - bh, bw, bh, 4, col.Alpha(0.07f));
                if (hh > 0.5f) c.FillPolygonLinear(new[] { bx, bottom - hh, bx + bw, bottom - hh, bx + bw, bottom, bx, bottom }, bx, bottom - hh, col, bx, bottom, col.Alpha(0.45f));
                if (m != null)
                {
                    cost += m.Cost;
                    if (hh > 18 && bw >= 20) c.Text($"{m.Hours:0}", bx - 4, bottom - hh + 2, bw + 8, 14, p.Surface, font - 1, HudFont.MonoBold, 0);
                }
            }
            c.Text(SaudeMath.MonthShort(keys[i]), gx, bottom + 3, gw, 16, p.SubText, font, HudFont.Mono, 0);
            c.Text(SaudeMath.Money(cost), gx, y + 8, gw, 16, p.Text, font, HudFont.MonoBold, 0);
        }
    }

    public static string Num(float? v, string unit, string fmt = "0.#") => v is float f ? f.ToString(fmt, Br) + unit : "—";
}

/// <summary>A aba "Saúde" do PC (Windows e Linux): ventoinhas, antes e depois, silêncio e horas por mês.</summary>
public sealed class SaudeScene
{
    public SaudeInfo? Info { get; set; }
    /// <summary>Temperatura da sala para o próximo teste (null = usa o clima lá fora, se tiver).</summary>
    public float? Room { get; set; }
    /// <summary>Linha de erro/aviso (ex.: "Já tem um teste rodando").</summary>
    public string? Message { get; set; }
    /// <summary>"test:antes|depois|outro", "test:cancel", "test:del:ID", "noise:toggle", "noise:limit:N".</summary>
    public event Action<string>? Command;

    readonly List<(float X, float Y, float W, float H, string Act)> _hits = new();
    float _scroll, _max, _mx = -1, _my = -1;
    string? _armed; DateTime _armedAt;

    public void Hover(float x, float y) { _mx = x; _my = y; }
    public void Leave() { _mx = _my = -1; }
    public bool IsLink(float x, float y) => Hit(x, y) != null;
    public void Wheel(float x, float y, float delta) => _scroll = Math.Clamp(_scroll - delta, 0, _max);

    string? Hit(float x, float y)
    {
        for (int i = _hits.Count - 1; i >= 0; i--)
        {
            var h = _hits[i];
            if (x >= h.X && x <= h.X + h.W && y >= h.Y && y <= h.Y + h.H) return h.Act;
        }
        return null;
    }

    public void Click(float x, float y)
    {
        var act = Hit(x, y);
        if (act == null) return;
        if (act.StartsWith("room:"))
        {
            var v = act[5..];
            Room = v == "auto" ? null : Math.Clamp((Room ?? 25) + (v == "+" ? 1 : -1), 10, 40);
            return;
        }
        if (act.StartsWith("test:del:") || act == "test:cancel")
        {
            // Apagar e cancelar pedem dois cliques
            if (_armed == act && (DateTime.Now - _armedAt).TotalSeconds < 4) { _armed = null; Command?.Invoke(act); }
            else { _armed = act; _armedAt = DateTime.Now; }
            return;
        }
        Command?.Invoke(act);
    }

    bool Armed(string act) => _armed == act && (DateTime.Now - _armedAt).TotalSeconds < 4;

    const float Pad = 16;

    public void Draw(IHudCanvas c, float w, float h, ScenePalette p)
    {
        _hits.Clear();
        c.FillRect(0, 0, w, h, p.Surface);
        var info = Info;
        if (info == null)
        {
            c.Text("Carregando…", 0, 0, w, h, p.SubText, 14, HudFont.Body, 0);
            return;
        }
        bool wide = w >= 980;
        float colW = wide ? (w - Pad * 3) / 2 : w - Pad * 2;
        float y0 = Pad - _scroll;
        float yl = y0, yr = y0;
        float xl = Pad, xr = wide ? Pad * 2 + colW : Pad;
        yl = FansCard(c, xl, yl, colW, info, p) + 14;
        yl = MonthsCard(c, xl, yl, colW, info, p) + 14;
        if (!wide) yr = yl;
        yr = TestCard(c, xr, yr, colW, info, p) + 14;
        yr = NoiseCard(c, xr, yr, colW, info, p) + 14;
        float bottom = Math.Max(yl, yr) + _scroll;
        _max = Math.Max(0, bottom - h + Pad);
        _scroll = Math.Clamp(_scroll, 0, _max);
        if (_max > 0)
        {
            float bar = Math.Max(30, h * h / bottom), by = (h - bar) * _scroll / _max;
            c.FillRound(w - 6, by, 4, bar, 2, p.Border);
        }
    }

    float Card(IHudCanvas c, float x, float y, float w, float h, string title, string sub, Rgba accent, ScenePalette p)
    {
        c.FillRound(x, y, w, h, 12, p.Surface2);
        c.StrokeRound(x, y, w, h, 12, p.Border.Alpha(0.7f), 1);
        c.FillRound(x + 14, y + 16, 4, 18, 2, accent);
        c.Text(title, x + 26, y + 12, w - 40, 26, p.Text, 16, HudFont.Title);
        c.Text(sub, x + 26, y + 36, w - 40, 18, p.SubText, 11.5f, HudFont.Body);
        return y + 62;
    }

    void Button(IHudCanvas c, ref float bx, float y, string text, string act, Rgba col, bool filled = false, bool right = false)
    {
        float bw = text.Length * 7.1f + 26;
        if (right) bx -= bw;
        bool hover = _mx >= bx && _mx <= bx + bw && _my >= y && _my <= y + 28;
        c.FillRound(bx, y, bw, 28, 7, filled ? Rgba.Mix(p_Surface2, col, hover ? 0.42f : 0.3f) : hover ? Rgba.Mix(p_Surface2, col, 0.16f) : p_Surface2);
        c.StrokeRound(bx, y, bw, 28, 7, col.Alpha(0.8f), 1);
        c.Text(text, bx, y, bw, 28, filled ? p_Text : col, 12, HudFont.Body, 0);
        _hits.Add((bx, y, bw, 28, act));
        if (right) bx -= 8; else bx += bw + 8;
    }
    Rgba p_Surface2, p_Text;

    void Pill(IHudCanvas c, float x, float y, string t, Rgba col, int align = -1)
    {
        float pw = t.Length * 6.6f + 18;
        if (align == 1) x -= pw;
        c.FillRound(x, y, pw, 20, 10, col.Alpha(0.18f));
        c.Text(t, x, y, pw, 20, col, 10.5f, HudFont.MonoBold, 0);
    }

    // ---------------- Ventoinhas ----------------

    float FansCard(IHudCanvas c, float x, float y, float w, SaudeInfo info, ScenePalette p)
    {
        p_Surface2 = p.Surface2; p_Text = p.Text;
        var fans = info.Fans;
        float rowH = 92, h = 62 + Math.Max(1, fans.Count) * rowH + 30;
        float cy = Card(c, x, y, w, h, "Desgaste das ventoinhas", "A rotação no mesmo % comparada com as primeiras semanas", p.Sky, p);
        if (fans.Count == 0)
        {
            c.Text("Nenhuma ventoinha com leitura de rotação.", x + 26, cy, w - 52, rowH - 10, p.SubText, 13, HudFont.Body);
            cy += rowH;
        }
        foreach (var f in fans)
        {
            var col = SaudeDraw.LevelColor(f.Level, p);
            c.FillRound(x + 16, cy, w - 32, rowH - 10, 10, p.Surface);
            c.FillRound(x + 20, cy + 12, 3, rowH - 34, 1.5f, col);
            c.Text(f.Name, x + 32, cy + 6, w * 0.45f, 22, p.Text, 13.5f, HudFont.Body);
            Pill(c, x + 32 + Math.Min(w * 0.45f, f.Name.Length * 7.6f + 8), cy + 7, SaudeDraw.LevelName(f.Level), col);
            c.Text(f.Text, x + 32, cy + 30, w - 64 - 170, 46, p.SubText, 11.5f, HudFont.Body, -1, wrap: true);
            float chX = x + w - 16 - 170;
            SaudeDraw.WearChart(c, chX, cy + 8, 160, rowH - 26, f, p);
            if (f.NowRpm is float now) c.Text($"{now:0} RPM" + (f.Percent is int pc ? $" · {pc}%" : ""), chX, cy + rowH - 30, 156, 16, p.SubText, 10, HudFont.Mono, 1);
            cy += rowH;
        }
        c.Text("Mede sozinho quando a ventoinha fica parada num % por 20 s. Primeiro resultado depois de 2 semanas.", x + 26, cy, w - 52, 22, p.SubText.Alpha(0.85f), 11, HudFont.Body);
        return y + h;
    }

    // ---------------- Horas por mês ----------------

    float MonthsCard(IHudCanvas c, float x, float y, float w, SaudeInfo info, ScenePalette p)
    {
        float h = 62 + 190 + 96;
        float cy = Card(c, x, y, w, h, "Horas ligadas por mês", $"Tempo e custo de cada sistema · tarifa de agora {SaudeMath.Money(info.TariffKwh)}/kWh", p.Teal, p);
        SaudeDraw.MonthBars(c, x + 16, cy, w - 32, 180, info.Months, p, w > 560 ? 6 : 4);
        cy += 192;
        var oss = info.Months.OrderBy(m => !m.Self).Select(m => m.Os).Distinct().ToList();
        if (oss.Count == 0) oss.Add(info.ThisOs);
        string cur = DateTime.Now.ToString("yyyy-MM", CultureInfo.InvariantCulture);
        float tw = (w - 32 - 8 * (oss.Count - 1)) / oss.Count;
        for (int i = 0; i < oss.Count; i++)
        {
            var m = info.Months.FirstOrDefault(q => q.Month == cur && q.Os == oss[i]);
            float tx = x + 16 + i * (tw + 8);
            var col = SaudeDraw.OsColor(oss[i], p);
            c.FillRound(tx, cy, tw, 80, 10, p.Surface);
            c.FillRound(tx, cy + 12, 3, 56, 1.5f, col);
            c.Text(oss[i].ToUpperInvariant() + " · ESTE MÊS", tx + 12, cy + 6, tw - 16, 16, p.SubText, 10, HudFont.Mono);
            c.Text(m == null ? "—" : SaudeMath.Hours(m.Hours), tx + 12, cy + 22, tw - 16, 30, p.Text, 21, HudFont.MonoBold);
            c.Text(m == null ? "ainda sem dados" : $"{m.Kwh:0.0} kWh · {SaudeMath.Money(m.Cost)}".Replace('.', ','), tx + 12, cy + 52, tw - 16, 18, col, 11.5f, HudFont.Mono);
        }
        return y + h;
    }

    // ---------------- Antes e depois ----------------

    float TestCard(IHudCanvas c, float x, float y, float w, SaudeInfo info, ScenePalette p)
    {
        p_Surface2 = p.Surface2; p_Text = p.Text;
        var run = info.Running;
        var cmp = info.Compare;
        var tests = info.Tests;
        int listN = Math.Min(tests.Count, 5);
        float h = 62 + 44 + (cmp != null ? 92 : 0) + 170 + 30 + listN * 34 + (listN > 0 ? 30 : 0) + (Message != null ? 24 : 0) + 8;
        float cy = Card(c, x, y, w, h, "Antes e depois", "Teste igual sempre: 2 min parado, 6 min com o processador em 100%, 2 min esfriando, ventoinhas fixas em 60%", p.Orange, p);
        float bx = x + 26;
        if (run != null)
        {
            float frac = Math.Clamp(run.Elapsed / (float)Math.Max(1, run.Total), 0, 1);
            c.Text($"{run.Label} · {SaudeMath.PhaseName(run.Phase)}", bx, cy, w * 0.55f, 26, p.Text, 13.5f, HudFont.Body);
            int left = Math.Max(0, run.Total - run.Elapsed);
            c.Text($"{left / 60}:{left % 60:00} restantes" + (run.Cpu is float cpu ? $" · {cpu:0} °C" : ""), bx, cy, w - 52 - 130, 26, p.Orange, 12.5f, HudFont.MonoBold, 1);
            float rb = x + w - 26;
            Button(c, ref rb, cy - 1, Armed("test:cancel") ? "Clique de novo" : "Cancelar", "test:cancel", p.Red, right: true);
            c.FillRound(bx, cy + 32, w - 52, 6, 3, p.Surface);
            c.FillRound(bx, cy + 32, Math.Max(6, (w - 52) * frac), 6, 3, p.Orange);
        }
        else
        {
            Button(c, ref bx, cy, "Testar: antes", "test:antes", p.Orange, filled: true);
            Button(c, ref bx, cy, "Testar: depois", "test:depois", p.Teal, filled: true);
            // Sala
            float rx = x + w - 26;
            string room = Room is float r ? $"{r:0} °C" : "clima";
            Button(c, ref rx, cy, "+", "room:+", p.SubText, right: true);
            float lw = 64; rx -= lw;
            c.FillRound(rx, cy, lw, 28, 7, p.Surface);
            c.Text(room, rx, cy, lw, 28, p.Text, 12.5f, HudFont.MonoBold, 0);
            _hits.Add((rx, cy, lw, 28, "room:auto"));
            rx -= 8;
            Button(c, ref rx, cy, "−", "room:-", p.SubText, right: true);
            c.Text("Sala:", rx - 46, cy, 44, 28, p.SubText, 12, HudFont.Body, 1);
        }
        cy += 44;
        if (Message != null) { c.Text(Message, x + 26, cy, w - 52, 20, p.Red, 12, HudFont.Body); cy += 24; }

        if (cmp != null)
        {
            c.FillRound(x + 16, cy, w - 32, 82, 10, p.Surface);
            var g = cmp.LoadGain ?? 0;
            var col = Math.Abs(g) < 1 ? p.SubText : g > 0 ? p.Lime : p.Red;
            string big = cmp.LoadGain is float lg ? (lg > 0 ? "−" : lg < 0 ? "+" : "") + Math.Abs(lg).ToString("0.0", CultureInfo.GetCultureInfo("pt-BR")) + " °C" : "—";
            c.Text(big, x + 30, cy + 8, 150, 40, col, 28, HudFont.MonoBold);
            c.Text(g > 0 ? "mais frio em carga" : g < 0 ? "mais quente em carga" : "em carga", x + 30, cy + 50, 150, 18, p.SubText, 11, HudFont.Body);
            c.Text($"{cmp.BeforeLabel}  →  {cmp.AfterLabel}", x + 190, cy + 8, w - 220, 18, p.SubText, 11, HudFont.Mono);
            c.Text(cmp.Text, x + 190, cy + 26, w - 220, 36, p.Text, 12, HudFont.Body, -1, wrap: true);
            string extra = string.Join(" · ", new[]
            {
                cmp.IdleGain is float ig ? $"repouso {(ig >= 0 ? "−" : "+")}{Math.Abs(ig):0.#} °C" : null,
                cmp.GpuGain is float gg ? $"placa de vídeo {(gg >= 0 ? "−" : "+")}{Math.Abs(gg):0.#} °C" : null,
                cmp.CoolGain is float cg ? $"esfria {(cg >= 0 ? "+" : "−")}{Math.Abs(cg):0.#} °C/min" : null,
            }.Where(s => s != null));
            c.Text(extra, x + 190, cy + 60, w - 220, 18, p.SubText, 11, HudFont.Mono);
            cy += 92;
        }

        // Gráfico: o teste rodando, ou o último comparado com o de antes
        IReadOnlyList<float> trace = run?.Trace ?? tests.FirstOrDefault(t => cmp != null && t.Id == cmp.AfterId)?.Trace ?? tests.FirstOrDefault()?.Trace ?? new List<float>();
        IReadOnlyList<float>? other = run == null && cmp != null ? tests.FirstOrDefault(t => t.Id == cmp.BeforeId)?.Trace : null;
        SaudeDraw.TestTrace(c, x + 16, cy, w - 32, 160, trace, other, p);
        cy += 170;
        c.Text(other != null ? "Processador: linha clara = antes, linha verde-água = depois" : "Temperatura do processador durante o teste",
            x + 26, cy, w - 52, 20, p.SubText, 11, HudFont.Body);
        cy += 30;

        if (listN > 0)
        {
            c.Text("TESTES", x + 26, cy, 80, 18, p.SubText, 10.5f, HudFont.MonoBold);
            c.Text("repouso · carga · máx", x + w - 26 - 300, cy, 200, 18, p.SubText, 10.5f, HudFont.Mono, 1);
            cy += 24;
            foreach (var t in tests.Take(listN))
            {
                var kc = t.Kind == "antes" ? p.Orange : t.Kind == "depois" ? p.Teal : p.Sky;
                c.FillCircle(x + 30, cy + 14, 4, kc);
                c.Text(t.Label, x + 42, cy + 2, w * 0.36f, 24, p.Text, 12.5f, HudFont.Body);
                c.Text(t.At.ToString("dd/MM HH:mm") + (t.Complete ? "" : " · incompleto"), x + 42 + w * 0.36f, cy + 2, 150, 24, t.Complete ? p.SubText : p.Yellow, 11, HudFont.Mono);
                c.Text($"{SaudeDraw.Num(t.IdleCpu, "°", "0")} · {SaudeDraw.Num(t.LoadCpu, "°", "0")} · {SaudeDraw.Num(t.LoadCpuMax, "°", "0")}", x + w - 26 - 300, cy + 2, 200, 24, p.Text, 12, HudFont.Mono, 1);
                float db = x + w - 26;
                Button(c, ref db, cy, Armed("test:del:" + t.Id) ? "De novo" : "Apagar", "test:del:" + t.Id, p.SubText, right: true);
                cy += 34;
            }
        }
        return y + h;
    }

    // ---------------- Silêncio ----------------

    float NoiseCard(IHudCanvas c, float x, float y, float w, SaudeInfo info, ScenePalette p)
    {
        p_Surface2 = p.Surface2; p_Text = p.Text;
        var n = info.Noise;
        float h = 62 + 44 + 40 + 200 + 40;
        float cy = Card(c, x, y, w, h, "Silêncio", "O microfone do celular mede o barulho e as curvas ficam abaixo do limite", p.Lime, p);
        float bx = x + 26;
        bool canOn = n.Points.Count >= 2;
        Button(c, ref bx, cy, n.Enabled ? "Desligar limite" : "Ligar limite", canOn ? "noise:toggle" : "noise:none", n.Enabled ? p.SubText : canOn ? p.Lime : p.Slate, filled: !n.Enabled && canOn);
        float rx = x + w - 26;
        Button(c, ref rx, cy, "+", $"noise:limit:{n.LimitDb + 1:0}", p.SubText, right: true);
        float lw = 74; rx -= lw;
        c.FillRound(rx, cy, lw, 28, 7, p.Surface);
        c.Text($"{n.LimitDb:0} dB", rx, cy, lw, 28, p.Text, 12.5f, HudFont.MonoBold, 0);
        rx -= 8;
        Button(c, ref rx, cy, "−", $"noise:limit:{n.LimitDb - 1:0}", p.SubText, right: true);
        c.Text("Limite:", rx - 58, cy, 56, 28, p.SubText, 12, HudFont.Body, 1);
        cy += 44;
        var stateCol = !n.Enabled ? p.SubText : n.Released ? p.Orange : p.Lime;
        c.FillCircle(x + 31, cy + 10, 4, stateCol);
        c.Text(n.Text, x + 42, cy, w - 68, 34, p.Text, 12, HudFont.Body, -1, wrap: true);
        cy += 40;
        float? live = n.LiveAt is DateTime la && (DateTime.Now - la).TotalSeconds < 15 ? n.LiveDb : null;
        SaudeDraw.NoiseChart(c, x + 16, cy, w - 32, 190, n, p, live);
        cy += 200;
        string how = n.MeasuredAt is DateTime m ? $"Medido em {m:dd/MM HH:mm}. " : "";
        c.Text(how + "Para medir: no celular, Menu › Saúde › Silêncio, com o celular onde você fica sentado.", x + 26, cy, w - 52, 34, p.SubText, 11, HudFont.Body, -1, wrap: true);
        return y + h;
    }
}
