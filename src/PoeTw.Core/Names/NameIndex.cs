namespace PoeTw.Core.Names;

// 以客戶端語言顯示的名稱查出官方物品。一個鍵可能對應多個不同物品（同名多物），全部回傳，由呼叫端判斷。
public sealed class NameIndex
{
    private readonly Dictionary<string, NameEntry[]> byKey;
    private readonly ILookup<int, string> byLength;

    public NameData Data { get; }
    public bool Chinese { get; }
    public int Longest { get; }

    // 標籤前綴與後綴（精良的、穢生、（等級 N）…），來自官方格式字串。
    public IReadOnlyList<(string Id, string Key)> Prefixes { get; }
    public string LevelWord { get; }
    public string TierWord { get; }

    public NameIndex(NameData data, bool chinese)
    {
        Data = data;
        Chinese = chinese;
        byKey = data.Items.Select(i => new NameEntry(i.English, chinese ? i.Chinese : i.English, i.Class, false))
            .Concat(data.Uniques.Select(u => new NameEntry(u.English, chinese ? u.Chinese : u.English, "", true)))
            .GroupBy(e => ZhText.Key(e.Shown))
            .Where(g => g.Key.Length >= 2)
            .ToDictionary(g => g.Key, g => g.DistinctBy(e => (e.English, e.Unique)).ToArray());
        byLength = byKey.Keys.ToLookup(k => k.Length);
        Longest = byKey.Keys.Max(k => k.Length);
        string Text(string id, string fallback) => data.Strings.TryGetValue(id, out var s) ? (chinese ? s.Chinese : s.English) : fallback;
        string Word(string id, string fallback) => new(ZhText.Key(Text(id, fallback).Replace("{0}", "")));
        Prefixes = new[] { "QualityItem", "SynthesisedItem", "ExceptionalItem", "MutatedUniqueName", "UberInfectedMap", "InfectedMap", "ShapedMap" }
            .Where(data.Strings.ContainsKey)
            .Select(id => (id, ZhText.Key(Text(id, "").Replace("{0}", "").Replace("{}", ""))))
            .Where(p => p.Item2.Length > 0)
            .OrderByDescending(p => p.Item2.Length)
            .ToArray();
        LevelWord = Word("GemOnGroundLevel", chinese ? "等級" : "level");
        TierWord = Word("ItemTierDisplay", chinese ? "階級" : "tier");
    }

    // 遊戲介面字串在這個語言的寫法；沒有這一條時為空字串。
    public string Word(string id) => Data.Strings.TryGetValue(id, out var s) ? (Chinese ? s.Chinese : s.English) : "";

    public IReadOnlyCollection<string> Keys => byKey.Keys;

    public NameEntry[] Exact(string key) => byKey.GetValueOrDefault(key, []);

    // 編輯距離在容許範圍內的鍵（含完全相符），依距離排序。
    public IReadOnlyList<(string Key, int Distance)> Near(string key, int edits)
    {
        var found = new List<(string, int)>();
        for (int length = Math.Max(2, key.Length - edits); length <= key.Length + edits; length++)
            foreach (var other in byLength[length])
                if (Common(key, other) >= Math.Max(key.Length, length) - edits && ZhText.Distance(key, other) is var d && d <= edits)
                    found.Add((other, d));
        found.Sort((a, b) => a.Item2 != b.Item2 ? a.Item2.CompareTo(b.Item2) : string.CompareOrdinal(a.Item1, b.Item1));
        return found;
    }

    // 兩字串共有的字數（便宜的預先過濾）。
    private static int Common(string a, string b)
    {
        int n = 0;
        foreach (var c in a)
            if (b.Contains(c))
                n++;
        return n;
    }
}
