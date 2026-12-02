namespace ControleVentoinhas;

// =====================================================================================
//  Linha do tempo: o desenho (o mesmo no Windows, na janela do Linux e, em parte, no celular).
//  TimelineDraw = peças soltas (símbolo, selo, gráfico do trecho, faixa do período).
//  TimelineScene = a aba inteira do PC: filtros, faixa, lista por dia e o painel do evento.
//  Coordenadas em pixels da tela (unidade da cena = 1 px).
// =====================================================================================

public static class TimelineDraw
{
    static float[] P(params float[] xy) => xy;

    /// <summary>Símbolo do tipo de evento dentro de um quadrado de lado s centrado em (cx, cy).</summary>
    public static void Glyph(IHudCanvas c, TimelineKinds.Glyph g, float cx, float cy, float s, Rgba col, Rgba bg)
    {
        float u = s / 16f, w = Math.Max(1.2f, 1.7f * u);
        float X(float v) => cx + (v - 8) * u;
        float Y(float v) => cy + (v - 8) * u;
        switch (g)
        {
            case TimelineKinds.Glyph.Thermo:
                c.StrokeRound(X(6), Y(1.5f), 4 * u, 10 * u, 2 * u, col, w);
                c.FillCircle(X(8), Y(12.5f), 3 * u, col);
                c.Line(X(8), Y(5), X(8), Y(11), col, w);
                break;
            case TimelineKinds.Glyph.Rise:
                c.StrokePolyline(P(X(1.5f), Y(13), X(6), Y(8.5f), X(9), Y(10.5f), X(14), Y(4)), col, w);
                c.FillPolygon(P(X(14.8f), Y(2.6f), X(15), Y(7.2f), X(10.8f), Y(4.4f)), col);
                break;
            case TimelineKinds.Glyph.Shield:
                c.FillPolygon(P(X(8), Y(1), X(14), Y(3.5f), X(13.2f), Y(9), X(8), Y(15), X(2.8f), Y(9), X(2), Y(3.5f)), col.Alpha(0.3f));
                c.Polyline(P(X(8), Y(1), X(14), Y(3.5f), X(13.2f), Y(9), X(8), Y(15), X(2.8f), Y(9), X(2), Y(3.5f)), col, w, true);
                c.StrokePolyline(P(X(5.2f), Y(8), X(7.3f), Y(10), X(10.8f), Y(5.8f)), col, w);
                break;
            case TimelineKinds.Glyph.Fan:
                for (int i = 0; i < 3; i++)
                {
                    double a = i * Math.PI * 2 / 3 - Math.PI / 2;
                    c.FillCircle(cx + (float)Math.Cos(a) * 4 * u, cy + (float)Math.Sin(a) * 4 * u, 2.8f * u, col);
                }
                c.FillCircle(cx, cy, 2.2f * u, bg);
                c.StrokeCircle(cx, cy, 7 * u, col, w * 0.8f);
                break;
            case TimelineKinds.Glyph.FpsDown:
                c.StrokePolyline(P(X(1.5f), Y(3.5f), X(5.5f), Y(7), X(8.5f), Y(5.5f), X(13.5f), Y(12)), col, w);
                c.FillPolygon(P(X(15), Y(14), X(10), Y(13.2f), X(14.2f), Y(9)), col);
                break;
            case TimelineKinds.Glyph.Stutter:
                c.StrokePolyline(P(X(1), Y(9), X(4), Y(9), X(5.5f), Y(3), X(7.5f), Y(13), X(9.5f), Y(6), X(11), Y(9), X(15), Y(9)), col, w);
                break;
            case TimelineKinds.Glyph.Freeze:
                for (int i = 0; i < 3; i++)
                {
                    double a = i * Math.PI / 3;
                    float dx = (float)Math.Cos(a) * 6.5f * u, dy = (float)Math.Sin(a) * 6.5f * u;
                    c.Line(cx - dx, cy - dy, cx + dx, cy + dy, col, w);
                }
                c.FillCircle(cx, cy, 1.6f * u, col);
                break;
            case TimelineKinds.Glyph.Crash:
                c.FillPolygon(P(X(9.5f), Y(0.8f), X(3), Y(9.2f), X(7.6f), Y(9.2f), X(6.2f), Y(15.2f), X(13), Y(6.6f), X(8.4f), Y(6.6f)), col);
                break;
            case TimelineKinds.Glyph.Hang:
                c.FillPolygon(P(X(3.5f), Y(1.5f), X(12.5f), Y(1.5f), X(8), Y(8)), col);
                c.FillPolygon(P(X(8), Y(8), X(12.5f), Y(14.5f), X(3.5f), Y(14.5f)), col.Alpha(0.45f));
                c.Line(X(2.5f), Y(1.5f), X(13.5f), Y(1.5f), col, w);
                c.Line(X(2.5f), Y(14.5f), X(13.5f), Y(14.5f), col, w);
                break;
            case TimelineKinds.Glyph.AppX:
                c.StrokeRound(X(1.5f), Y(2), 13 * u, 12 * u, 2.2f * u, col, w);
                c.Line(X(1.5f), Y(5), X(14.5f), Y(5), col, w * 0.8f);
                c.Line(X(5.8f), Y(7.5f), X(10.2f), Y(11.8f), col, w);
                c.Line(X(10.2f), Y(7.5f), X(5.8f), Y(11.8f), col, w);
                break;
            case TimelineKinds.Glyph.Chip:
                c.StrokeRound(X(3.5f), Y(3.5f), 9 * u, 9 * u, 1.5f * u, col, w);
                c.FillRound(X(6), Y(6), 4 * u, 4 * u, 0.8f * u, col);
                for (int i = 0; i < 3; i++)
                {
                    float o = 5.5f + i * 2.5f;
                    c.Line(X(o), Y(1), X(o), Y(3.5f), col, w * 0.7f); c.Line(X(o), Y(12.5f), X(o), Y(15), col, w * 0.7f);
                    c.Line(X(1), Y(o), X(3.5f), Y(o), col, w * 0.7f); c.Line(X(12.5f), Y(o), X(15), Y(o), col, w * 0.7f);
                }
                break;
            case TimelineKinds.Glyph.Warning:
                c.Polyline(P(X(8), Y(1.5f), X(15), Y(14), X(1), Y(14)), col, w, true);
                c.Line(X(8), Y(6), X(8), Y(9.8f), col, w);
                c.FillCircle(X(8), Y(12), 1.1f * u, col);
                break;
            case TimelineKinds.Glyph.Play:
                c.FillPolygon(P(X(4), Y(2), X(14), Y(8), X(4), Y(14)), col);
                break;
            case TimelineKinds.Glyph.Flag:
                c.Line(X(3.5f), Y(1.5f), X(3.5f), Y(15), col, w);
                c.FillPolygon(P(X(3.5f), Y(2), X(14), Y(2), X(11.5f), Y(5.5f), X(14), Y(9), X(3.5f), Y(9)), col);
                break;
            case TimelineKinds.Glyph.Sliders:
                for (int i = 0; i < 3; i++)
                {
                    float y = 3.5f + i * 4.5f, k = i == 1 ? 10.5f : i == 0 ? 5 : 8;
                    c.Line(X(1.5f), Y(y), X(14.5f), Y(y), col.Alpha(0.55f), w * 0.8f);
                    c.FillCircle(X(k), Y(y), 2 * u, col);
                }
                break;
            case TimelineKinds.Glyph.Moon:
                c.FillCircle(X(7.5f), Y(8.5f), 6.3f * u, col);
                c.FillCircle(X(10.5f), Y(5.8f), 5.2f * u, bg);
                break;
            case TimelineKinds.Glyph.Power:
            {
                var pts = new List<float>();
                for (int i = 0; i <= 16; i++)
                {
                    double a = (-60 + i * 300.0 / 16) * Math.PI / 180 - Math.PI / 2;
                    pts.Add(cx + (float)Math.Cos(a) * 6 * u); pts.Add(cy + 0.8f * u + (float)Math.Sin(a) * 6 * u);
                }
                c.StrokePolyline(pts.ToArray(), col, w);
                c.Line(X(8), Y(1), X(8), Y(7.5f), col, w);
                break;
            }
        }
    }

    /// <summary>Selo redondo do evento: círculo na cor do tipo com o símbolo dentro.</summary>
    public static void Badge(IHudCanvas c, string kind, float cx, float cy, float r, Rgba surface, bool glow = false)
    {
        var info = TimelineKinds.Of(kind);
        if (glow) c.FillGlow(cx, cy, r * 1.3f, r * 1.3f, info.Color.Alpha(0.5f), info.Color.Alpha(0));
        var fill = Rgba.Mix(surface, info.Color, 0.2f);
        c.FillCircle(cx, cy, r, fill);
        c.StrokeCircle(cx, cy, r, info.Color.Alpha(0.75f), Math.Max(1, r / 11));
        Glyph(c, info.Glyph, cx, cy, r * 1.08f, info.Color, fill);
    }

    /// <summary>Gráfico do trecho: temperatura do processador e da placa de vídeo (e FPS), com a faixa do evento.</summary>
    public static void Trace(IHudCanvas c, float x, float y, float w, float h, TimelineEvent e, ScenePalette p, float font = 11)
    {
        var t = e.Trace;
        var info = TimelineKinds.Of(e.Kind);
        c.FillRound(x, y, w, h, 8, p.Surface2);
        if (t == null || t.Cpu.Length < 2)
        {
            c.Text(e.Open ? "O gráfico aparece quando o evento terminar." : (DateTime.Now - e.End).TotalSeconds < 35 ? "O gráfico aparece 30 s depois do evento." : "Sem gráfico para este evento.", x, y, w, h, p.SubText, font, HudFont.Body, 0);
            return;
        }
        int n = t.Cpu.Length;
        float left = x + 34, right = x + w - (t.Fps != null ? 34 : 10), top = y + 22, bottom = y + h - 20;
        float min = float.MaxValue, max = float.MinValue;
        foreach (var arr in new[] { t.Cpu, t.Gpu })
            foreach (var v in arr) if (v is float f) { min = Math.Min(min, f); max = Math.Max(max, f); }
        if (min > max) { min = 30; max = 80; }
        float pad = Math.Max(3, (max - min) * 0.15f);
        min = MathF.Floor((min - pad) / 5) * 5; max = MathF.Ceiling((max + pad) / 5) * 5;
        if (max - min < 10) max = min + 10;
        float fpsMax = 0;
        if (t.Fps != null) foreach (var v in t.Fps) if (v is float f) fpsMax = Math.Max(fpsMax, f);
        fpsMax = fpsMax <= 0 ? 60 : MathF.Ceiling(fpsMax * 1.15f / 10) * 10;
        float Px(int i) => left + (right - left) * i / (n - 1);
        float Py(float v) => bottom - (bottom - top) * (v - min) / (max - min);

        // Faixa do evento
        float ex = Px(Math.Clamp(t.At, 0, n - 1)), ex2 = t.End is int en ? Px(Math.Clamp(en, 0, n - 1)) : ex;
        c.FillRect(ex - 1.5f, top - 6, Math.Max(3, ex2 - ex + 3), bottom - top + 6, info.Color.Alpha(0.16f));
        c.Line(ex, top - 6, ex, bottom, info.Color.Alpha(0.9f), 1.4f, new[] { 4f, 3f });

        // Grade
        for (int k = 0; k <= 2; k++)
        {
            float v = min + (max - min) * k / 2, yy = Py(v);
            c.Line(left, yy, right, yy, p.Border.Alpha(0.6f), 1);
            c.Text($"{v:0}°", x + 2, yy - 7, 28, 14, p.SubText, font - 1, HudFont.Mono, 1);
            if (t.Fps != null) c.Text($"{fpsMax * k / 2:0}", right + 4, yy - 7, 28, 14, p.Yellow.Alpha(0.8f), font - 1, HudFont.Mono, -1);
        }
        // Tempo: -45 s ... evento ... +30 s
        float secBefore = t.At * t.StepMs / 1000f, secAfter = (n - 1 - t.At) * t.StepMs / 1000f;
        c.Text($"−{secBefore:0} s", left, bottom + 3, 60, 14, p.SubText, font - 1, HudFont.Mono, -1);
        c.Text($"+{secAfter:0} s", right - 60, bottom + 3, 60, 14, p.SubText, font - 1, HudFont.Mono, 1);
        c.Text(TimelineText.Clock(e.At, true), ex - 40, bottom + 3, 80, 14, info.Color, font - 1, HudFont.MonoBold, 0);

        Series(c, t.Gpu, n, Px, Py, p.Lime);
        Series(c, t.Cpu, n, Px, Py, p.Sky);
        if (t.Fps != null) Series(c, t.Fps, n, Px, v => bottom - (bottom - top) * v / fpsMax, p.Yellow, 1.4f);

        // Legenda
        float lx = left;
        foreach (var (name, col, has) in new[] { ("Processador", p.Sky, t.Cpu.Any(v => v != null)), ("Placa de vídeo", p.Lime, t.Gpu.Any(v => v != null)), ("FPS", p.Yellow, t.Fps != null) })
        {
            if (!has) continue;
            c.FillRound(lx, y + 8, 10, 4, 2, col);
            c.Text(name, lx + 14, y + 2, 110, 16, p.SubText, font - 0.5f, HudFont.Body);
            lx += 22 + name.Length * (font - 0.5f) * 0.55f + 10;
        }
    }

    static void Series(IHudCanvas c, float?[] v, int n, Func<int, float> px, Func<float, float> py, Rgba col, float width = 2)
    {
        var seg = new List<float>(n * 2);
        void Flush() { if (seg.Count >= 4) c.StrokePolyline(seg.ToArray(), col, width); else if (seg.Count == 2) c.FillCircle(seg[0], seg[1], width, col); seg.Clear(); }
        for (int i = 0; i < n && i < v.Length; i++)
        {
            if (v[i] is float f) { seg.Add(px(i)); seg.Add(py(f)); }
            else Flush();
        }
        Flush();
    }

    /// <summary>Faixa do período: um risco por evento (altura pela gravidade), dias marcados embaixo.</summary>
    public static void Strip(IHudCanvas c, float x, float y, float w, float h, IReadOnlyList<TimelineEvent> evs, DateTime from, DateTime to,
        ScenePalette p, long selected, float font = 10)
    {
        c.FillRound(x, y, w, h, 8, p.Surface2);
        float top = y + 8, bottom = y + h - 18, span = (float)(to - from).TotalSeconds;
        if (span <= 0) return;
        float X(DateTime d) => x + 8 + (w - 16) * (float)((d - from).TotalSeconds / span);
        c.Line(x + 8, bottom, x + w - 8, bottom, p.Border, 1);
        // Marcas de tempo: horas (período de 1 dia) ou dias
        bool hours = span <= 86400 * 1.5f;
        var tick = hours ? new DateTime(from.Year, from.Month, from.Day, from.Hour, 0, 0).AddHours(1) : from.Date.AddDays(1);
        int every = hours ? 3 : span > 86400 * 10 ? 5 : 1;
        int count = 0;
        for (; tick < to; tick = hours ? tick.AddHours(1) : tick.AddDays(1))
        {
            float tx = X(tick);
            bool major = hours ? tick.Hour % every == 0 : count++ % every == 0;
            c.Line(tx, bottom, tx, bottom + (major ? 4 : 2), p.Border, 1);
            if (major) c.Text(hours ? tick.ToString("HH'h'") : tick.ToString("dd/MM"), tx - 22, bottom + 3, 44, 14, p.SubText, font, HudFont.Mono, 0);
        }
        // Jogos abertos: faixa de fundo
        DateTime? gameAt = null;
        for (int i = evs.Count - 1; i >= 0; i--)
        {
            var e = evs[i];
            if (e.Kind == TimelineKinds.GameStart) gameAt = e.At;
            else if (e.Kind == TimelineKinds.GameEnd)
            {
                var a = gameAt ?? e.At.AddSeconds(-(e.Seconds ?? 0));
                float gx = X(a < from ? from : a), gx2 = X(e.At > to ? to : e.At);
                if (gx2 > gx) c.FillRect(gx, top, gx2 - gx, bottom - top, p.Teal.Alpha(0.1f));
                gameAt = null;
            }
        }
        if (gameAt is DateTime ga) { float gx = X(ga < from ? from : ga); c.FillRect(gx, top, X(to) - gx, bottom - top, p.Teal.Alpha(0.1f)); }

        TimelineEvent? sel = null;
        foreach (var e in evs)
        {
            if (e.At < from || e.At > to) continue;
            if (e.Id == selected) { sel = e; continue; }
            var info = TimelineKinds.Of(e.Kind);
            float ex = X(e.At), hh = (bottom - top) * (e.Level >= 2 ? 1f : e.Level == 1 ? 0.68f : 0.38f);
            float ex2 = e.Seconds is float s && s > 0 ? Math.Max(ex + 2, X(e.End)) : ex + 2;
            c.FillRect(ex - 1, bottom - hh, ex2 - ex + 0.5f, hh, info.Color.Alpha(e.Level == 0 ? 0.55f : 0.9f));
        }
        if (sel != null)
        {
            var info = TimelineKinds.Of(sel.Kind);
            float ex = X(sel.At);
            c.Line(ex, top - 4, ex, bottom, p.Text, 2);
            c.FillPolygon(new[] { ex - 5, top - 7, ex + 5, top - 7, ex, top - 1 }, info.Color);
        }
    }
}

/// <summary>
/// A aba "Linha do tempo" do PC (Windows e Linux): filtros, faixa do período, lista por dia e o evento escolhido.
/// O dono passa os eventos (e o evento completo escolhido) e repassa mouse e roda; a cena avisa o que foi clicado.
/// </summary>
public sealed class TimelineScene
{
    public IReadOnlyList<TimelineEvent> Events { get; private set; } = Array.Empty<TimelineEvent>();
    /// <summary>O evento escolhido completo (com o trecho do gráfico e os programas); null = ainda carregando.</summary>
    public TimelineEvent? Detail { get; set; }
    public long Selected { get; private set; }
    public string Filter { get; private set; } = "all";
    public int Days { get; private set; } = 7;
    public bool Enabled { get; set; } = true;
    /// <summary>Linha de estado embaixo da faixa (ex.: "FPS medido no jogo" ou "FPS só no Windows").</summary>
    public string? Note { get; set; }
    public bool CanClear { get; set; } = true;
    public DateTime Now { get; set; } = DateTime.Now;

    /// <summary>Escolheu um evento (o dono busca o completo e põe em Detail).</summary>
    public event Action<long>? SelectionChanged;
    /// <summary>"toggle" (liga/desliga o registro) ou "clear" (já confirmado).</summary>
    public event Action<string>? Command;

    readonly List<(float X, float Y, float W, float H, string Act)> _hits = new();
    float _listScroll, _detailScroll, _listMax, _detailMax;
    float _listX, _listY, _listW, _listH, _detailX;
    float _mx = -1, _my = -1;
    DateTime _clearArmed;
    List<TimelineEvent> _shown = new();

    public void SetEvents(IReadOnlyList<TimelineEvent> evs)
    {
        Events = evs;
        Rebuild();
        if (Selected == 0 || !_shown.Any(e => e.Id == Selected))
        {
            var first = _shown.FirstOrDefault(e => e.Level > 0) ?? _shown.FirstOrDefault();
            if (first != null && Selected == 0) Select(first.Id);
        }
    }

    void Rebuild()
    {
        var from = Now.AddDays(-Days);
        _shown = Events.Where(e => e.At >= from && TimelineKinds.Matches(e, Filter)).OrderByDescending(e => e.At).ToList();
    }

    public void Select(long id, bool scrollTo = false)
    {
        if (id == Selected && Detail?.Id == id) return;
        Selected = id;
        Detail = Events.FirstOrDefault(e => e.Id == id);
        _detailScroll = 0;
        if (scrollTo)
        {
            if (Events.FirstOrDefault(e => e.Id == id) is { } ev && !_shown.Contains(ev))
            {
                Filter = "all";
                if (ev.At < Now.AddDays(-Days)) Days = 30;
                Rebuild();
            }
            _scrollToSel = true;
        }
        SelectionChanged?.Invoke(id);
    }
    bool _scrollToSel;

    // ---------------- Entrada ----------------

    public void Hover(float x, float y) { _mx = x; _my = y; }
    public void Leave() { _mx = _my = -1; }
    public bool IsLink(float x, float y) => Hit(x, y) != null;

    string? Hit(float x, float y)
    {
        for (int i = _hits.Count - 1; i >= 0; i--)
        {
            var h = _hits[i];
            if (x >= h.X && x <= h.X + h.W && y >= h.Y && y <= h.Y + h.H) return h.Act;
        }
        return null;
    }

    public void Wheel(float x, float y, float delta)
    {
        if (x >= _detailX) _detailScroll = Math.Clamp(_detailScroll - delta, 0, _detailMax);
        else _listScroll = Math.Clamp(_listScroll - delta, 0, _listMax);
    }

    public void Click(float x, float y)
    {
        var act = Hit(x, y);
        if (act == null) return;
        switch (act[0])
        {
            case 'f': Filter = act[2..]; _listScroll = 0; Rebuild(); break;
            case 'p': Days = int.Parse(act[2..]); _listScroll = 0; Rebuild(); break;
            case 'e': Select(long.Parse(act[2..])); break;
            case 's': Select(long.Parse(act[2..]), scrollTo: true); break;
            case 'c':
                if (act == "c:clear")
                {
                    if ((DateTime.Now - _clearArmed).TotalSeconds < 4) { _clearArmed = default; Command?.Invoke("clear"); }
                    else _clearArmed = DateTime.Now;
                }
                else Command?.Invoke(act[2..]);
                break;
        }
    }

    // ---------------- Desenho ----------------

    const float Pad = 16, Head = 172;

    public void Draw(IHudCanvas c, float w, float h, ScenePalette p)
    {
        _hits.Clear();
        Rebuild();
        c.FillRect(0, 0, w, h, p.Surface);
        bool wide = w >= 820;
        _listX = Pad; _listY = Head; _listW = wide ? Math.Max(360, (w - Pad * 3) * 0.47f) : w - Pad * 2; _listH = h - Head;
        _detailX = wide ? _listX + _listW + Pad : w + 1;
        DrawList(c, p);
        if (wide) DrawDetail(c, _detailX, Head, w - _detailX - Pad, h - Head - Pad, p);
        DrawHeader(c, w, p);
    }

    void Chip(IHudCanvas c, ref float x, float y, string text, string? count, bool on, Rgba accent, string act, ScenePalette p)
    {
        float tw = text.Length * 7.4f + (count != null ? count.Length * 7f + 10 : 0) + 24;
        bool hover = _mx >= x && _mx <= x + tw && _my >= y && _my <= y + 30;
        c.FillRound(x, y, tw, 30, 15, on ? Rgba.Mix(p.Surface2, accent, 0.25f) : hover ? Rgba.Mix(p.Surface2, p.Text, 0.06f) : p.Surface2);
        c.StrokeRound(x, y, tw, 30, 15, on ? accent : p.Border, on ? 1.6f : 1);
        c.Text(text, x + 12, y, tw - 24, 30, on ? p.Text : p.SubText, 12.5f, HudFont.Body);
        if (count != null) c.Text(count, x + 12, y, tw - 24, 30, on ? accent : p.SubText, 11.5f, HudFont.MonoBold, 1);
        _hits.Add((x, y, tw, 30, act));
        x += tw + 8;
    }

    void DrawHeader(IHudCanvas c, float w, ScenePalette p)
    {
        c.FillRect(0, 0, w, Head - 4, p.Surface);
        var from = Now.AddDays(-Days);
        var inPeriod = Events.Where(e => e.At >= from).ToList();
        float x = Pad;
        foreach (var (id, name) in TimelineKinds.Filters)
        {
            int n = inPeriod.Count(e => TimelineKinds.Matches(e, id));
            var accent = id switch
            {
                "problems" => p.Red, TimelineKinds.GroupTemp => p.Orange, TimelineKinds.GroupFps => p.Yellow,
                TimelineKinds.GroupErr => p.Red, TimelineKinds.GroupSys => p.Teal, _ => p.Sky,
            };
            Chip(c, ref x, 14, name, n.ToString(), Filter == id, accent, "f:" + id, p);
        }
        float px = w - Pad - 3 * 76;
        if (px > x + 8)
            foreach (var (d, name) in new[] { (1, "24 horas"), (7, "7 dias"), (30, "30 dias") })
                Chip(c, ref px, 14, name, null, Days == d, p.Sky, "p:" + d, p);
        else
        {
            // Janela estreita: o período vai numa linha só dele
        }

        TimelineDraw.Strip(c, Pad, 56, w - Pad * 2, 78, inPeriod, from, Now, p, Selected);
        // Clique na faixa escolhe o evento mais perto
        float sx = Pad + 8, sw = w - Pad * 2 - 16, span = (float)(Now - from).TotalSeconds;
        foreach (var e in inPeriod.Where(e => e.Level > 0 || e.Kind is TimelineKinds.GameStart or TimelineKinds.GameEnd).OrderBy(e => e.Level))
        {
            float ex = sx + sw * (float)((e.At - from).TotalSeconds / span);
            _hits.Add((ex - 4, 56, 8, 60, "s:" + e.Id));
        }

        // Estado e botões
        float y = 140;
        var dot = !Enabled ? p.SubText : p.Lime;
        c.FillCircle(Pad + 5, y + 12, 4, dot);
        string state = Enabled ? "Registrando" : "Registro pausado";
        if (Note != null) state += " · " + Note;
        c.Text(state, Pad + 16, y, w - Pad * 2 - 300, 24, p.SubText, 12, HudFont.Body);
        float bx = w - Pad;
        void Button(string text, string act, Rgba col)
        {
            float bw = text.Length * 7.2f + 26;
            bx -= bw;
            bool hover = _mx >= bx && _mx <= bx + bw && _my >= y && _my <= y + 26;
            c.FillRound(bx, y, bw, 26, 6, hover ? Rgba.Mix(p.Surface2, col, 0.18f) : p.Surface2);
            c.StrokeRound(bx, y, bw, 26, 6, col.Alpha(0.7f), 1);
            c.Text(text, bx, y, bw, 26, col, 12, HudFont.Body, 0);
            _hits.Add((bx, y, bw, 26, act));
            bx -= 8;
        }
        if (CanClear) Button((DateTime.Now - _clearArmed).TotalSeconds < 4 ? "Clique de novo para apagar" : "Apagar tudo", "c:clear", p.Red);
        Button(Enabled ? "Pausar registro" : "Voltar a registrar", "c:toggle", Enabled ? p.SubText : p.Lime);
        c.Line(Pad, Head - 5, w - Pad, Head - 5, p.Border.Alpha(0.6f), 1);
    }

    void DrawList(IHudCanvas c, ScenePalette p)
    {
        float x = _listX, w = _listW;
        if (_shown.Count == 0)
        {
            string msg = Events.Count == 0
                ? (Enabled ? "Nada de diferente por enquanto. Quedas de FPS, picos de temperatura e travamentos aparecem aqui assim que acontecerem."
                           : "O registro está pausado.")
                : "Nenhum evento deste tipo no período.";
            c.Text(msg, x + 20, _listY + 40, w - 40, 80, p.SubText, 13, HudFont.Body, 0, wrap: true);
            _listMax = 0;
            return;
        }
        // Altura total e posição do escolhido
        const float DayH = 34, RowH = 66;
        float total = 8; DateTime? day = null; float selY = -1;
        foreach (var e in _shown)
        {
            if (day != e.At.Date) { total += DayH; day = e.At.Date; }
            if (e.Id == Selected) selY = total;
            total += RowH;
        }
        _listMax = Math.Max(0, total - _listH + 12);
        if (_scrollToSel && selY >= 0) { _listScroll = Math.Clamp(selY - _listH / 3, 0, _listMax); _scrollToSel = false; }
        _listScroll = Math.Clamp(_listScroll, 0, _listMax);

        float y = _listY + 8 - _listScroll;
        day = null;
        float bottomLimit = _listY + _listH;
        for (int i = 0; i < _shown.Count && y < bottomLimit; i++)
        {
            var e = _shown[i];
            if (day != e.At.Date)
            {
                day = e.At.Date;
                if (y + DayH > _listY - 40)
                {
                    int n = _shown.Count(o => o.At.Date == day), bad = _shown.Count(o => o.At.Date == day && o.Level > 0);
                    c.Text(TimelineText.Day(e.At, Now).ToUpperInvariant(), x + 4, y + 8, 220, 22, p.Text, 12, HudFont.Title);
                    c.Text(bad > 0 ? $"{n} eventos · {bad} problemas" : $"{n} eventos", x + w - 220, y + 8, 216, 22, p.SubText, 11.5f, HudFont.Body, 1);
                }
                y += DayH;
            }
            if (y + RowH > _listY - 40) Row(c, e, x, y, w, RowH - 6, p);
            y += RowH;
        }
        // Barra de rolagem
        if (_listMax > 0)
        {
            float trackH = _listH - 16, barH = Math.Max(30, trackH * _listH / total), barY = _listY + 8 + (trackH - barH) * _listScroll / _listMax;
            c.FillRound(x + w + 4, barY, 4, barH, 2, p.Border);
        }
    }

    void Row(IHudCanvas c, TimelineEvent e, float x, float y, float w, float h, ScenePalette p)
    {
        var info = TimelineKinds.Of(e.Kind);
        bool sel = e.Id == Selected, hover = _mx >= x && _mx <= x + w && _my >= y && _my <= y + h && _my >= _listY;
        c.FillRound(x, y, w, h, 10, sel ? Rgba.Mix(p.Surface2, info.Color, 0.12f) : hover ? Rgba.Mix(p.Surface2, p.Text, 0.04f) : p.Surface2);
        if (sel) c.StrokeRound(x, y, w, h, 10, info.Color.Alpha(0.8f), 1.5f);
        c.FillRound(x + 4, y + 10, 3, h - 20, 1.5f, TimelineKinds.LevelColor(e.Level).Alpha(e.Level == 0 ? 0.5f : 1));
        TimelineDraw.Badge(c, e.Kind, x + 32, y + h / 2, 16, p.Surface2, glow: e.Open);
        float tx = x + 58, tw = w - 58 - 92;
        c.Text(e.Title, tx, y + 8, tw, 22, p.Text, 13.5f, HudFont.Body);
        string sub = TimelineText.Sub(e);
        c.Text(sub.Length > 0 ? sub : e.Detail ?? info.Name, tx, y + 31, tw, 20, e.Open ? info.Color : p.SubText, 11.5f, HudFont.Body);
        c.Text(TimelineText.Clock(e.At, true), x + w - 92, y + 8, 80, 22, p.SubText, 12, HudFont.Mono, 1);
        if (e.Open)
        {
            c.FillRound(x + w - 92, y + 33, 80, 18, 9, info.Color.Alpha(0.2f));
            c.Text("AGORA", x + w - 92, y + 33, 80, 18, info.Color, 10.5f, HudFont.MonoBold, 0);
        }
        else if (e.Level > 0) c.Text(TimelineKinds.LevelName(e.Level), x + w - 92, y + 31, 80, 20, TimelineKinds.LevelColor(e.Level), 11, HudFont.Body, 1);
        if (y + h > _listY) _hits.Add((x, Math.Max(y, _listY), w, y + h - Math.Max(y, _listY), "e:" + e.Id));
    }

    void DrawDetail(IHudCanvas c, float x, float y0, float w, float hMax, ScenePalette p)
    {
        c.FillRound(x, y0 + 8, w, hMax - 8, 12, p.Surface2);
        var e = Detail ?? Events.FirstOrDefault(o => o.Id == Selected);
        if (e == null)
        {
            c.Text("Escolha um evento na lista para ver o que estava acontecendo no PC.", x + 24, y0 + 40, w - 48, 60, p.SubText, 13, HudFont.Body, 0, wrap: true);
            _detailMax = 0;
            return;
        }
        var info = TimelineKinds.Of(e.Kind);
        float pad = 20, cx = x + pad, cw = w - pad * 2;
        float y = y0 + 8 + pad - _detailScroll;
        float start = y;

        TimelineDraw.Badge(c, e.Kind, cx + 24, y + 24, 24, p.Surface2, glow: true);
        float pillX = cx + 62;
        void Pill(string t, Rgba col)
        {
            float pw = t.Length * 6.6f + 18;
            c.FillRound(pillX, y + 2, pw, 20, 10, col.Alpha(0.18f));
            c.Text(t, pillX, y + 2, pw, 20, col, 10.5f, HudFont.MonoBold, 0);
            pillX += pw + 6;
        }
        Pill(info.Name.ToUpperInvariant(), info.Color);
        Pill(TimelineKinds.LevelName(e.Level).ToUpperInvariant(), TimelineKinds.LevelColor(e.Level));
        if (e.Open) Pill("ACONTECENDO AGORA", info.Color);
        c.Text(TimelineText.When(e.At, Now) + (e.Seconds is float s && s >= 0.05f && !e.Open ? " · durou " + TimelineText.Dur(s) : ""),
            cx + 62, y + 26, cw - 62, 22, p.SubText, 12, HudFont.Mono);
        y += 58;
        c.Text(e.Title, cx, y, cw, 28, p.Text, 18, HudFont.Title);
        y += 32;
        string who = !string.IsNullOrEmpty(e.Game) ? "Jogo: " + e.Game : !string.IsNullOrEmpty(e.App) ? "Programa: " + e.App : "";
        if (e.Count > 1) who += (who.Length > 0 ? " · " : "") + $"aconteceu {e.Count} vezes";
        if (who.Length > 0) { c.Text(who, cx, y, cw, 20, info.Color, 12.5f, HudFont.Body); y += 24; }
        if (!string.IsNullOrEmpty(e.Detail))
        {
            int lines = Math.Clamp((int)Math.Ceiling(e.Detail!.Length * 7.0 / cw) + 1, 1, 6);
            c.Text(e.Detail!, cx, y, cw, lines * 18, p.SubText, 12.5f, HudFont.Body, -1, wrap: true);
            y += lines * 18 + 8;
        }

        // Leituras naquele instante
        if (e.State is { } st)
        {
            var tiles = new List<(string, string, Rgba)>();
            if (st.Cpu != null) tiles.Add(("PROCESSADOR", TimelineText.Num(st.Cpu, " °C"), p.Sky));
            if (st.Gpu != null) tiles.Add(("PLACA DE VÍDEO", TimelineText.Num(st.Gpu, " °C"), p.Lime));
            if (st.CpuLoad != null) tiles.Add(("USO DO PROC.", TimelineText.Num(st.CpuLoad, "%"), p.Sky));
            if (st.GpuLoad != null) tiles.Add(("USO DA PLACA", TimelineText.Num(st.GpuLoad, "%"), p.Lime));
            if (st.Ram != null) tiles.Add(("MEMÓRIA", TimelineText.Num(st.Ram, "%"), p.Blue));
            if (st.Fps != null) tiles.Add(("FPS", TimelineText.Num(st.Fps, ""), p.Yellow));
            if (st.Watts != null) tiles.Add(("CONSUMO", TimelineText.Num(st.Watts, " W"), p.Orange));
            if (tiles.Count > 0)
            {
                Section(c, "NAQUELE MOMENTO", cx, ref y, cw, p);
                int cols = cw > 520 ? 4 : 3;
                float tw = (cw - (cols - 1) * 8) / cols;
                for (int i = 0; i < tiles.Count; i++)
                {
                    float tx = cx + i % cols * (tw + 8), ty = y + i / cols * 58;
                    var (label, value, col) = tiles[i];
                    c.FillRound(tx, ty, tw, 50, 8, p.Surface);
                    c.FillRound(tx, ty + 10, 3, 30, 1.5f, col);
                    c.Text(label, tx + 12, ty + 6, tw - 16, 16, p.SubText, 10, HudFont.Mono);
                    c.Text(value, tx + 12, ty + 22, tw - 16, 24, p.Text, 17, HudFont.MonoBold);
                }
                y += (tiles.Count + cols - 1) / cols * 58 + 6;
                if (!string.IsNullOrEmpty(st.Profile)) { c.Text("Perfil das ventoinhas: " + st.Profile, cx, y, cw, 18, p.SubText, 12, HudFont.Body); y += 26; }
            }
        }

        // Gráfico do trecho
        if (e.Kind is not (TimelineKinds.Crash or TimelineKinds.Sleep or TimelineKinds.Boot or TimelineKinds.GameStart or TimelineKinds.GameEnd or TimelineKinds.Remote))
        {
            Section(c, "TEMPERATURA EM VOLTA DO EVENTO", cx, ref y, cw, p);
            TimelineDraw.Trace(c, cx, y, cw, 160, e, p);
            y += 172;
        }

        // Programas
        if (e.Procs is { Count: > 0 } procs)
        {
            Section(c, e.Kind == TimelineKinds.Crash ? "O QUE ESTAVA RODANDO (ÚLTIMA LEITURA)" : "PROGRAMAS QUE MAIS USAVAM O PC", cx, ref y, cw, p);
            float maxCpu = Math.Max(5, procs.Max(q => q.Cpu));
            foreach (var q in procs.Take(8))
            {
                c.Text(q.Name + (q.Count > 1 ? $" ({q.Count})" : ""), cx, y, cw * 0.48f, 22, p.Text, 12.5f, HudFont.Body);
                float bx = cx + cw * 0.5f, bw = cw * 0.28f;
                c.FillRound(bx, y + 8, bw, 6, 3, p.Surface);
                c.FillRound(bx, y + 8, Math.Max(3, bw * q.Cpu / maxCpu), 6, 3, q.Cpu >= 50 ? p.Orange : p.Sky);
                c.Text($"{q.Cpu:0.#}%", bx + bw + 6, y, 52, 22, p.Text, 12, HudFont.Mono, -1);
                c.Text(TimelineText.Mem(q.Mem), cx + cw - 70, y, 70, 22, p.SubText, 11.5f, HudFont.Mono, 1);
                y += 26;
            }
            c.Text("% do processador inteiro · memória em uso", cx, y, cw, 16, p.SubText.Alpha(0.8f), 10.5f, HudFont.Body);
            y += 24;
        }

        if (e.Windows is { Count: > 0 } wins)
        {
            Section(c, "JANELAS ABERTAS", cx, ref y, cw, p);
            float wx = cx;
            foreach (var name in wins)
            {
                float ww = Math.Min(cw, name.Length * 6.8f + 20);
                if (wx + ww > cx + cw) { wx = cx; y += 30; }
                c.FillRound(wx, y, ww, 24, 12, p.Surface);
                c.Text(name, wx + 10, y, ww - 20, 24, p.SubText, 11.5f, HudFont.Body);
                wx += ww + 6;
            }
            y += 34;
        }
        _detailMax = Math.Max(0, y - start - (hMax - pad * 2));
        _detailScroll = Math.Clamp(_detailScroll, 0, _detailMax);
    }

    static void Section(IHudCanvas c, string title, float x, ref float y, float w, ScenePalette p)
    {
        c.Text(title, x, y, w, 18, p.SubText, 10.5f, HudFont.MonoBold);
        c.Line(x + title.Length * 7f + 10, y + 9, x + w, y + 9, p.Border.Alpha(0.6f), 1);
        y += 26;
    }
}
