namespace PoeTw.Core.Names;

// 以客戶端顯示的名稱查出官方物品。一個鍵可能對應多個不同物品（同名多物），全部回傳，由呼叫端判斷。
// 繁中客戶端兩種名稱都會出現：按住 Alt（快速鍵 Alt+F 就會按到），或開啟「物品名稱顯示英文」時是英文，
// 其餘文字仍是中文。所以中英文名稱都收，格式字串（精良的、等級…）也兩種都認。
public sealed class NameIndex
{
    private readonly Dictionary<string, NameEntry[]> byKey;
    private readonly ILookup<int, string> byLength;

    public NameData Data { get; }
    public bool Chinese { get; }
    public int Longest { get; }

    // 標籤前綴與後綴（精良的、穢生、（等級 N）…），來自官方格式字串。
    public IReadOnlyList<(string Id, string Key)> Prefixes { get; }
    public IReadOnlyList<string> LevelWords { get; }
    public IReadOnlyList<string> TierWords { get; }

    public NameIndex(NameData data, bool chinese)
    {
        Data = data;
        Chinese = chinese;
        bool[] languages = chinese ? [true, false] : [false];
        byKey = languages.SelectMany(zh => data.Items.Select(i => new NameEntry(i.English, zh ? i.Chinese : i.English, i.Class, false))
                .Concat(data.Uniques.Select(u => new NameEntry(u.English, zh ? u.Chinese : u.English, "", true))))
            .GroupBy(e => ZhText.Key(e.Shown))
            .Where(g => g.Key.Length >= 2)
            .ToDictionary(g => g.Key, g => g.DistinctBy(e => (e.English, e.Unique)).ToArray());
        byLength = byKey.Keys.ToLookup(k => k.Length);
        Longest = byKey.Keys.Max(k => k.Length);
        string Text(string id, bool zh) => zh ? data.Strings[id].Chinese : data.Strings[id].English;
        string[] Words(string id, string chineseWord, string word) =>
            [.. languages.Select(zh => ZhText.Key(data.Strings.ContainsKey(id) ? Text(id, zh).Replace("{0}", "") : zh ? chineseWord : word))];
        Prefixes = new[] { "QualityItem", "SynthesisedItem", "ExceptionalItem", "MutatedUniqueName", "UberInfectedMap", "InfectedMap", "ShapedMap" }
            .Where(data.Strings.ContainsKey)
            .SelectMany(id => languages.Select(zh => (id, ZhText.Key(Text(id, zh).Replace("{0}", "").Replace("{}", "")))))
            .Where(p => p.Item2.Length > 0)
            .OrderByDescending(p => p.Item2.Length)
            .ToArray();
        LevelWords = Words("GemOnGroundLevel", "等級", "level");
        TierWords = Words("ItemTierDisplay", "階級", "tier");
    }

    // 遊戲介面字串在這個語言的寫法；沒有這一條時為空字串。
    public string Word(string id) => Data.Strings.TryGetValue(id, out var s) ? (Chinese ? s.Chinese : s.English) : "";

    public IReadOnlyCollection<string> Keys => byKey.Keys;

    // 名稱本身分等級（未切割的寶石、奇術熔劑…）：沒有讀到等級時不知道是哪一個。
    public bool Levelled(string key) => LevelWords.Any(w => Enumerable.Range(1, 20).Any(n => byKey.ContainsKey(key + w + n)));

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
