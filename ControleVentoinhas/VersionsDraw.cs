namespace ControleVentoinhas;

// =====================================================================================
//  Histórico de versões: o desenho, o mesmo no Windows (GDI+), na janela do Linux (Skia) e no celular
//  (Canvas do Android). Coordenadas em pixels da tela (no celular, em dp).
//  PC: a cena desenha o cabeçalho com as abas (Programa do PC, Aplicativo, Relógio) e rola a lista com a roda.
//  Celular: Header = false; a página põe as abas e a cena desenha a lista inteira dentro de um ScrollView.
// =====================================================================================

public sealed class VersionsScene
{
    // Cores fixas (sem rosa nem roxo). No tema claro escurecem um pouco para ler no fundo branco.
    static readonly Rgba Green = new(34, 197, 94), Sky = new(56, 189, 248), Orange = new(251, 146, 60);
    static readonly Rgba TealC = new(45, 212, 191), YellowC = new(250, 204, 21), BlueC = new(96, 165, 250);

    public VersionHistory? History { get; private set; }
    public string ProductId { get; private set; } = "pc";
    /// <summary>Versão instalada de cada produto ("pc", "app", "relogio"), para marcar na lista.</summary>
    public IReadOnlyDictionary<string, string> Installed => _installed;
    readonly Dictionary<string, string> _installed = new();

    public void SetInstalled(string id, string version) { _installed[id] = version; _layout = null; }
    /// <summary>PC: cabeçalho com título e abas. Celular: false (a página tem as abas).</summary>
    public bool Header { get; set; } = true;
    /// <summary>Frase pequena no cabeçalho (ex.: de onde veio a lista).</summary>
    public string? Note { get; set; }
    public float Scroll { get; private set; }
    public event Action<string>? ProductChanged;

    readonly List<(float X, float Y, float W, float H, string Id)> _tabs = new();
    float _maxScroll, _viewH, _listTop;
    int _hoverTab = -1;

    public void SetHistory(VersionHistory h)
    {
        History = h;
        if (h.Find(ProductId) == null && h.Products.Count > 0) ProductId = h.Products[0].Id;
        _layout = null;
    }

    public void SetProduct(string id)
    {
        if (id == ProductId) return;
        ProductId = id; Scroll = 0; _layout = null;
        ProductChanged?.Invoke(id);
    }

    public static Rgba ProductColor(string id) => id switch { "app" => YellowC, "relogio" => BlueC, _ => TealC };

    static Rgba Tone(Rgba c, ScenePalette p) => p.Dark ? c : Rgba.Mix(c, new Rgba(0, 0, 0), 0.32f);

    // ---------------- Montagem (quebra de linhas medida no próprio pincel) ----------------

    sealed record Item(string Tag, Rgba Color, List<string> Lines);
    sealed record Card(VersionEntry V, float Y, float H, List<string> TitleLines, List<Item> Items, bool Installed, bool Newer);
    sealed record Layout(float W, bool Compact, string Product, float Height, List<Card> Cards);
    Layout? _layout;

    bool CompactFor(float w) => w < 560;

    // Medidas da lista
    const float Gap = 14;
    float Pad(bool compact) => compact ? 14 : 18;
    float TagW(bool compact) => compact ? 72 : 92;
    float BodySize(bool compact) => compact ? 14.5f : 14f;
    float LineH(bool compact) => BodySize(compact) * 1.42f;
    float TitleSize(bool compact) => compact ? 18 : 18;

    (float x, float w, float railX) Columns(float w, bool compact)
    {
        if (compact) return (22, w - 22, 8);
        float maxW = 1100, cw = Math.Min(w - 48, maxW), x0 = (w - cw) / 2;
        // Número da versão à esquerda (90 px), trilho, cartão
        return (x0 + 124, cw - 124, x0 + 106);
    }

    Layout Build(IHudCanvas c, float w)
    {
        bool compact = CompactFor(w);
        var cards = new List<Card>();
        var prod = History?.Find(ProductId);
        float y = 0;
        if (prod != null)
        {
            var (_, cw, _) = Columns(w, compact);
            float pad = Pad(compact), textW = cw - pad * 2 - TagW(compact) - 10, titleW = cw - pad * 2 - (compact ? 0 : 120);
            Installed.TryGetValue(prod.Id, out var inst);
            foreach (var v in prod.Versions)
            {
                var titleLines = Wrap(c, v.Title, TitleSize(compact), HudFont.Title, titleW);
                var items = new List<Item>();
                foreach (var s in v.Added) items.Add(new("NOVO", Green, Wrap(c, s, BodySize(compact), HudFont.Body, textW)));
                foreach (var s in v.Changed) items.Add(new("MUDOU", Sky, Wrap(c, s, BodySize(compact), HudFont.Body, textW)));
                foreach (var s in v.Fixed) items.Add(new("CORRIGIDO", Orange, Wrap(c, s, BodySize(compact), HudFont.Body, textW)));
                bool installed = inst != null && VersionHistory.Same(inst, v.Version);
                bool newer = inst != null && VersionHistory.Compare(v.Version, inst) > 0;
                float h = pad + (compact ? 26 : 0) + titleLines.Count * (TitleSize(compact) * 1.3f) + 6;
                foreach (var it in items) h += Math.Max(22, it.Lines.Count * LineH(compact)) + 8;
                h += pad - 8;
                cards.Add(new Card(v, y, h, titleLines, items, installed, newer));
                y += h + Gap;
            }
        }
        return new Layout(w, compact, ProductId, Math.Max(0, y - Gap), cards);
    }

    /// <summary>Quebra o texto nas palavras para caber em <paramref name="w"/>.</summary>
    public static List<string> Wrap(IHudCanvas c, string s, float size, HudFont font, float w)
    {
        var lines = new List<string>();
        if (string.IsNullOrEmpty(s)) { lines.Add(""); return lines; }
        var words = s.Split(' ');
        string cur = "";
        foreach (var word in words)
        {
            var test = cur.Length == 0 ? word : cur + " " + word;
            if (cur.Length > 0 && c.MeasureText(test, size, font) > w) { lines.Add(cur); cur = word; }
            else cur = test;
        }
        if (cur.Length > 0) lines.Add(cur);
        return lines;
    }

    Layout Ensure(IHudCanvas c, float w)
    {
        if (_layout == null || Math.Abs(_layout.W - w) > 0.5f || _layout.Product != ProductId) _layout = Build(c, w);
        return _layout;
    }

    /// <summary>Altura da lista inteira (celular: o tamanho da view dentro do ScrollView).</summary>
    public float ContentHeight(IHudCanvas measurer, float w) => Ensure(measurer, w).Height + 4;

    // ---------------- Desenho ----------------

    public void Draw(IHudCanvas c, float w, float h, ScenePalette p)
    {
        var L = Ensure(c, w);
        _viewH = h;
        float headH = Header ? HeaderHeight(w) : 0;
        _listTop = headH + (Header ? 18 : 0);
        _maxScroll = Header ? Math.Max(0, L.Height + 30 - (h - _listTop)) : 0;
        Scroll = Math.Clamp(Scroll, 0, _maxScroll);

        if (Header) c.FillRect(0, 0, w, h, p.Surface);
        DrawList(c, L, w, h, p, _listTop - Scroll);
        if (Header)
        {
            DrawHeader(c, w, headH, p);
            DrawScrollBar(c, w, h, p, L);
        }
    }

    float HeaderHeight(float w) => CompactFor(w) ? 196 : 170;

    void DrawList(IHudCanvas c, Layout L, float w, float h, ScenePalette p, float top)
    {
        bool compact = L.Compact;
        var (cx, cw, railX) = Columns(w, compact);
        var prodColor = Tone(ProductColor(ProductId), p);
        if (L.Cards.Count == 0)
        {
            c.Text("Sem versões para mostrar.", cx, top + 10, cw, 30, p.SubText, 14, HudFont.Body);
            return;
        }
        // Trilho: do primeiro ao último ponto
        float r0 = top + L.Cards[0].Y + 26, r1 = top + L.Cards[^1].Y + 26;
        float vis0 = Header ? _listTop - 10 : -1e6f, vis1 = Header ? h + 10 : 1e9f;
        c.Line(railX, Math.Max(r0, vis0), railX, Math.Min(r1, vis1), prodColor.Alpha(0.35f), 2);

        float pad = Pad(compact), ts = TitleSize(compact), bs = BodySize(compact), lh = LineH(compact), tagW = TagW(compact);
        foreach (var card in L.Cards)
        {
            float y = top + card.Y;
            if (y > vis1 || y + card.H < vis0) continue;
            var v = card.V;
            bool hot = card.Installed;

            // Ponto no trilho
            float dy = y + 26;
            if (hot) { c.FillCircle(railX, dy, 9, Green.Alpha(0.25f)); c.FillCircle(railX, dy, 5.5f, Tone(Green, p)); }
            else { c.FillCircle(railX, dy, 6, p.Surface); c.StrokeCircle(railX, dy, 5, card.Newer ? Tone(YellowC, p) : prodColor, 2); }

            // Número da versão à esquerda (PC)
            if (!compact)
            {
                c.Text(v.Version, cx - 124 - 6, y + 10, 102, 22, hot ? Tone(Green, p) : prodColor, 17, HudFont.MonoBold, 1);
                c.Text(VersionHistory.DateText(v.Date), cx - 124 - 6, y + 32, 102, 18, p.SubText, 11.5f, HudFont.Mono, 1);
            }

            // Cartão
            var edge = hot ? Tone(Green, p) : card.Newer ? Tone(YellowC, p) : p.Border;
            c.FillRound(cx, y, cw, card.H, 6, p.Surface2);
            c.StrokeRound(cx, y, cw, card.H, 6, hot ? edge : edge.Alpha(p.Dark ? 0.9f : 0.6f), hot ? 1.6f : 1);
            c.FillRect(cx, y + 8, 3, card.H - 16, hot ? Tone(Green, p) : prodColor);
            // Cantoneiras HUD
            var corner = (hot ? Tone(Green, p) : prodColor).Alpha(0.9f);
            c.Line(cx + cw - 14, y, cx + cw, y, corner, 1.6f); c.Line(cx + cw, y, cx + cw, y + 14, corner, 1.6f);

            float ty = y + pad;
            if (compact)
            {
                // Linha de cima: versão, data e selo
                float vw = c.MeasureText(v.Version, 15, HudFont.MonoBold);
                c.Text(v.Version, cx + pad, ty, vw + 2, 20, hot ? Tone(Green, p) : prodColor, 15, HudFont.MonoBold);
                c.Text(VersionHistory.DateText(v.Date), cx + pad + vw + 12, ty, 120, 20, p.SubText, 12, HudFont.Mono);
                if (hot) Badge(c, "INSTALADA", cx + cw - pad, ty + 1, Green, p, filled: true);
                else if (card.Newer) Badge(c, "MAIS NOVA", cx + cw - pad, ty + 1, YellowC, p, filled: false);
                ty += 26;
            }
            foreach (var line in card.TitleLines)
            {
                c.Text(line, cx + pad, ty, cw - pad * 2, ts * 1.3f, p.Text, ts, HudFont.Title);
                ty += ts * 1.3f;
            }
            if (!compact)
            {
                if (hot) Badge(c, "INSTALADA", cx + cw - pad, y + pad + 2, Green, p, filled: true);
                else if (card.Newer) Badge(c, "MAIS NOVA", cx + cw - pad, y + pad + 2, YellowC, p, filled: false);
            }
            ty += 6;
            foreach (var it in card.Items)
            {
                var col = Tone(it.Color, p);
                c.FillRound(cx + pad, ty + 1, tagW, 20, 3, col.Alpha(p.Dark ? 0.16f : 0.12f));
                c.StrokeRound(cx + pad, ty + 1, tagW, 20, 3, col.Alpha(0.55f), 1);
                c.Text(it.Tag, cx + pad, ty + 1, tagW, 20, col, 10.5f, HudFont.MonoBold, 0);
                float lx = cx + pad + tagW + 10, ly = ty + 1 + 10 - lh / 2;
                foreach (var line in it.Lines)
                {
                    c.Text(line, lx, ly, cw - (lx - cx) - pad, lh, p.Text.Alpha(0.92f), bs, HudFont.Body);
                    ly += lh;
                }
                ty += Math.Max(22, it.Lines.Count * lh) + 8;
            }
        }
    }

    static void Badge(IHudCanvas c, string s, float right, float y, Rgba color, ScenePalette p, bool filled)
    {
        float w = c.MeasureText(s, 10.5f, HudFont.MonoBold) + 16;
        var col = Tone(color, p);
        if (filled) c.FillRound(right - w, y, w, 20, 3, col);
        else c.StrokeRound(right - w, y, w, 20, 3, col, 1.2f);
        c.Text(s, right - w, y, w, 20, filled ? new Rgba(4, 18, 12) : col, 10.5f, HudFont.MonoBold, 0);
    }

    void DrawHeader(IHudCanvas c, float w, float hh, ScenePalette p)
    {
        bool compact = CompactFor(w);
        float maxW = 1100, cw = Math.Min(w - 48, maxW), x0 = (w - cw) / 2;
        c.FillRect(0, 0, w, hh, p.Surface);
        c.Line(0, hh, w, hh, p.Border, 1);

        var prodColor = Tone(ProductColor(ProductId), p);
        c.Text("HISTÓRICO DE VERSÕES", x0, 16, cw, 32, p.Text, 24, HudFont.Title);
        if (Note != null) c.Text(Note, x0, 20, cw, 24, p.SubText, 12, HudFont.Mono, 1);
        c.Text("Tudo o que entrou, mudou e foi corrigido em cada versão do programa, do aplicativo e do relógio.", x0, 50, cw, 22, p.SubText, 14, HudFont.Body);

        // Abas
        _tabs.Clear();
        float tx = x0, ty = 84;
        if (History != null)
        {
            int i = 0;
            foreach (var prod in History.Products)
            {
                var col = Tone(ProductColor(prod.Id), p);
                string label = prod.Name.ToUpperInvariant(), count = prod.Versions.Count.ToString();
                float tw = c.MeasureText(label, 15, HudFont.Title) + c.MeasureText(count, 12, HudFont.MonoBold) + 44;
                bool sel = prod.Id == ProductId, hover = i == _hoverTab;
                c.FillRound(tx, ty, tw, 38, 5, sel ? col.Alpha(0.16f) : hover ? p.Border.Alpha(0.5f) : p.Surface2);
                c.StrokeRound(tx, ty, tw, 38, 5, sel ? col : p.Border, sel ? 1.6f : 1);
                float lw = c.MeasureText(label, 15, HudFont.Title);
                c.Text(label, tx + 14, ty, lw + 4, 38, sel ? col : p.Text, 15, HudFont.Title);
                c.Text(count, tx + 14 + lw + 10, ty, tw - lw - 24, 38, sel ? col : p.SubText, 12, HudFont.MonoBold);
                if (sel) c.FillRect(tx + 10, ty + 36, tw - 20, 2, col);
                _tabs.Add((tx, ty, tw, 38, prod.Id));
                tx += tw + 10; i++;
            }
        }

        // Resumo e legenda
        float sy = compact ? 160 : 134;
        var prodNow = History?.Find(ProductId);
        if (prodNow != null)
        {
            Installed.TryGetValue(ProductId, out var inst);
            var first = prodNow.Versions.Count > 0 ? prodNow.Versions[^1].Date : default;
            string resumo = (inst != null ? $"Instalada: {inst}  ·  " : "") + $"{prodNow.Versions.Count} versões" + (first != default ? $"  ·  desde {VersionHistory.DateText(first)}" : "");
            c.FillCircle(x0 + 5, sy + 11, 4, prodColor);
            c.Text(resumo, x0 + 16, sy, cw * 0.6f, 22, p.Text, 13, HudFont.Mono);
        }
        float lx = x0 + cw;
        foreach (var (tag, col) in new[] { ("CORRIGIDO", Orange), ("MUDOU", Sky), ("NOVO", Green) })
        {
            float bw = c.MeasureText(tag, 10.5f, HudFont.MonoBold) + 16;
            lx -= bw;
            var cc = Tone(col, p);
            c.FillRound(lx, sy + 1, bw, 20, 3, cc.Alpha(p.Dark ? 0.16f : 0.12f));
            c.StrokeRound(lx, sy + 1, bw, 20, 3, cc.Alpha(0.55f), 1);
            c.Text(tag, lx, sy + 1, bw, 20, cc, 10.5f, HudFont.MonoBold, 0);
            lx -= 8;
        }
    }

    void DrawScrollBar(IHudCanvas c, float w, float h, ScenePalette p, Layout L)
    {
        if (_maxScroll <= 0) return;
        float trackY = _listTop, trackH = h - _listTop - 8;
        float frac = trackH / (L.Height + 30);
        float thumbH = Math.Max(30, trackH * Math.Min(1, frac));
        float thumbY = trackY + (trackH - thumbH) * (Scroll / _maxScroll);
        c.FillRound(w - 8, trackY, 4, trackH, 2, p.Border.Alpha(0.35f));
        c.FillRound(w - 8, thumbY, 4, thumbH, 2, Tone(ProductColor(ProductId), p).Alpha(0.8f));
    }

    // ---------------- Mouse ----------------

    public void Wheel(float delta) => Scroll = Math.Clamp(Scroll - delta, 0, _maxScroll);
    public void ScrollBy(float dy) => Scroll = Math.Clamp(Scroll + dy, 0, _maxScroll);
    public void ScrollPage(int dir) => ScrollBy(dir * Math.Max(100, _viewH - _listTop - 60));
    public void ScrollHome(bool end) => Scroll = end ? _maxScroll : 0;

    int TabAt(float x, float y)
    {
        for (int i = 0; i < _tabs.Count; i++)
        {
            var t = _tabs[i];
            if (x >= t.X && x <= t.X + t.W && y >= t.Y && y <= t.Y + t.H) return i;
        }
        return -1;
    }

    public bool IsLink(float x, float y) => TabAt(x, y) >= 0;
    public void Hover(float x, float y) => _hoverTab = TabAt(x, y);
    public void Leave() => _hoverTab = -1;

    public void Click(float x, float y)
    {
        int i = TabAt(x, y);
        if (i >= 0) SetProduct(_tabs[i].Id);
    }

    /// <summary>Teclas 1, 2, 3 trocam de aba (PC).</summary>
    public void SelectIndex(int i)
    {
        if (History != null && i >= 0 && i < History.Products.Count) SetProduct(History.Products[i].Id);
    }
}
