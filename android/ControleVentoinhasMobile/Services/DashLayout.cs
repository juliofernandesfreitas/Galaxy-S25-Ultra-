namespace ControleVentoinhasMobile.Services;

/// <summary>Um item da tela Desempenho Plus: se está oculto e se aparece em cartão ou em texto.</summary>
public sealed class DashEntry
{
    public required string Id { get; init; }
    public bool Hidden { get; set; }
    public bool Card { get; set; }
}

/// <summary>
/// Ordem e formato dos itens da Desempenho Plus, como o usuário deixou. Guarda também os itens que não
/// apareceram agora (uma ventoinha parada, o outro sistema), para não perder a escolha.
/// </summary>
public sealed class DashLayout
{
    public List<DashEntry> Items { get; } = new();
    /// <summary>"Tudo em cartões" ou "tudo em texto": vale para itens que surgirem depois (null = de fábrica).</summary>
    public bool? AllCards { get; private set; }

    public DashEntry? Find(string id) => Items.FirstOrDefault(i => i.Id == id);

    bool DefaultCard(string id) => id == "chart" || (AllCards ?? id is "cpu" or "gpu");

    /// <summary>Acrescenta o que é novo, logo depois do vizinho que vinha antes dele.</summary>
    public void Sync(IReadOnlyList<string> present)
    {
        int at = 0;
        foreach (var id in present)
        {
            int i = Items.FindIndex(e => e.Id == id);
            if (i < 0) Items.Insert(i = at, new DashEntry { Id = id, Card = DefaultCard(id) });
            at = i + 1;
        }
    }

    /// <summary>Sobe (-1) ou desce (1) em relação aos itens que estão na tela.</summary>
    public bool Move(string id, int dir, IReadOnlyCollection<string> present)
    {
        int from = Items.FindIndex(e => e.Id == id);
        if (from < 0) return false;
        for (int to = from + dir; to >= 0 && to < Items.Count; to += dir)
        {
            if (!present.Contains(Items[to].Id)) continue;
            var e = Items[from];
            Items.RemoveAt(from);
            Items.Insert(to, e);
            return true;
        }
        return false;
    }

    public void SetAll(bool card)
    {
        AllCards = card;
        foreach (var e in Items) e.Card = DefaultCard(e.Id);
    }

    public string Serialize() => string.Join('\n',
        Items.Select(e => $"{e.Id}\t{(e.Card ? 'c' : 't')}{(e.Hidden ? "h" : "")}")
             .Prepend(AllCards is { } all ? $"*\t{(all ? 'c' : 't')}" : ""));

    public static DashLayout Parse(string? text)
    {
        var d = new DashLayout();
        foreach (var line in (text ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var p = line.Split('\t');
            if (p.Length != 2 || p[0].Length == 0 || p[1].Length == 0 || p[1][0] is not ('c' or 't')) continue;
            if (p[0] == "*") d.AllCards = p[1][0] == 'c';
            else if (d.Find(p[0]) == null) d.Items.Add(new DashEntry { Id = p[0], Card = p[1][0] == 'c', Hidden = p[1].Contains('h') });
        }
        return d;
    }
}
