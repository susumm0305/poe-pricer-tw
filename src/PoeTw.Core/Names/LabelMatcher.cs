using System.Text.RegularExpressions;
using PoeTw.Core.Ocr;

namespace PoeTw.Core.Names;

// 標籤認不出來或不能採用的原因；診斷報告照這個分類。
public enum Doubt
{
    None,
    NotAnItem, // 不是任何官方物品名稱（一般文字、稀有裝備的隨機名稱）
    Unclear, // 辨識不可靠：有另一個名稱也說得通，或數量讀不清楚
    SameName, // 同一個中文名稱對應多個不同物品
}

// 標籤的內容。Level／Tier：標籤上寫的寶石等級、階級；Prefixes：精良的、穢生等前綴的代碼。
public sealed record LabelItem(NameEntry Name, int Count = 1, int? Level = null, int? Tier = null, IReadOnlyList<string>? Prefixes = null)
{
    public bool Has(string prefix) => Prefixes?.Contains(prefix) == true;
}

// From／To：這個物品的文字在整行中的位置（0..1）。Margin：與次佳名稱的對數機率差，越大越確定。
public sealed record LabelMatch(LabelItem? Item, Doubt Doubt, double Margin, double From = 0, double To = 1, string? Rival = null);

// 辨識出的一行文字 → 官方物品。
//   1. 完全相符或只差少數字的官方名稱都是候選。
//   2. 用辨識模型的機率計算「這張圖就是該名稱」的可能性，最可能的名稱必須明顯勝過次佳者。
//   3. 做不到就回報原因，不猜。
public sealed partial class LabelMatcher
{
    private readonly NameIndex index;

    public LabelMatcher(NameIndex index) => this.index = index;

    // 最佳名稱至少要比次佳名稱可能 e^3 ≈ 20 倍。
    public const double NeededMargin = 3;
    // 每改一個字，機率最多可以比模型自己讀出的文字低 e^7；再低就是別的東西。
    private const double PlausiblePerEdit = 7;
    // 數量的每個數字至少要有的機率。
    private const float DigitProbability = .7f;

    public NameIndex Index => index;

    [GeneratedRegex(@"^(\d{1,5})\s*[xX×]\s*(?=\D)")]
    private static partial Regex CountBefore();

    [GeneratedRegex(@"\s*[xX×]\s*(\d{1,5})$")]
    private static partial Regex CountAfter();

    [GeneratedRegex(@"\s*\(?\s*(\p{L}+)\s*(\d{1,2})\s*\)+$")]
    private static partial Regex Bracket();

    public IReadOnlyList<LabelMatch> Match(LineRead read)
    {
        var whole = One(read, read.Text, 0, 1);
        if (whole.Item is not null || whole.Doubt is Doubt.SameName or Doubt.Unclear)
            return [whole];
        // 水平緊貼的標籤會被偵測成同一行：整行能剛好切成數個已知名稱時逐一回報。
        return Split(read) is { Count: > 1 } parts ? parts : [whole];
    }

    private LabelMatch One(LineRead read, string raw, double from, double to)
    {
        // 逐字半形化，保持與原文字相同的索引（數量數字的機率要能對回去）。
        var text = string.Concat(raw.Select(c => ZhText.Width(c.ToString()) is [var one] ? one : c)).Trim();
        int count = 1;
        // 名稱本身含數字或括號（未切割的技能寶石（等級 19））：先看整段是不是名稱。
        if (index.Exact(ZhText.Key(text)) is { Length: > 0 } exact)
            return Decide(read, text, "", text, "", exact[0], 1, null, null, [], from, to);

        string before = "", after = "";
        if (CountBefore().Match(text) is { Success: true } b)
        {
            count = int.Parse(b.Groups[1].Value);
            before = b.Value;
            text = text[b.Length..];
        }
        else if (CountAfter().Match(text) is { Success: true } a)
        {
            count = int.Parse(a.Groups[1].Value);
            after = a.Value;
            text = text[..^a.Length];
        }
        if (count < 1 || (before + after).Length > 0 && Digits(read, before.Length > 0, count) < DigitProbability)
            return new(null, Doubt.Unclear, 0, from, to);
        if (index.Exact(ZhText.Key(text)) is { Length: > 0 } counted)
            return Decide(read, raw, before, text, after, counted[0], count, null, null, [], from, to);

        int? level = null, tier = null;
        if (Bracket().Match(text) is { Success: true } m)
        {
            var word = ZhText.Key(m.Groups[1].Value);
            int value = int.Parse(m.Groups[2].Value);
            bool isLevel = index.LevelWords.Any(word.EndsWith), isTier = index.TierWords.Any(word.EndsWith);
            if (isLevel || isTier)
            {
                level = isLevel ? value : null;
                tier = isLevel ? null : value;
                after = m.Value + after;
                text = text[..^m.Length];
            }
        }
        var prefixes = new List<string>();
        for (bool again = true; again;)
        {
            again = false;
            var key = ZhText.Key(text);
            if (index.Exact(key).Length > 0)
                break;
            foreach (var (id, prefix) in index.Prefixes)
                if (key.Length > prefix.Length + 1 && key.StartsWith(prefix, StringComparison.Ordinal))
                {
                    int cut = Cut(text, prefix.Length);
                    before += text[..cut];
                    text = text[cut..];
                    prefixes.Add(id);
                    again = true;
                    break;
                }
        }
        return Decide(read, raw, before, text, after, null, count, level, tier, prefixes, from, to);
    }

    // 文字中第 n 個有效字元之後的位置（略過標點、空白）。
    private static int Cut(string text, int n)
    {
        for (int i = 0; i < text.Length; i++)
            if (ZhText.Key(text[i].ToString()).Length > 0 && --n == 0)
                return i + 1;
        return text.Length;
    }

    // 數量各位數字中最低的機率。
    private static float Digits(LineRead read, bool front, int count)
    {
        int n = count.ToString().Length;
        var digits = (front ? read.Chars : read.Chars.Reverse()).Where(c => char.IsDigit(ZhText.Width(c.Char.ToString())[0])).Take(n).ToArray();
        return digits.Length < n ? 0 : digits.Min(d => d.Probability);
    }

    private LabelMatch Decide(LineRead read, string raw, string before, string name, string after, NameEntry? exact, int count, int? level, int? tier, List<string> prefixes, double from, double to)
    {
        var key = ZhText.Key(name);
        if (key.Length < 2)
            return new(null, Doubt.NotAnItem, 0, from, to);
        // 兩三個字的名稱差一個字就是別的東西，但仍列為競爭者，用機率判斷。
        int edits = ZhText.Chinese(name) ? key.Length <= 3 ? 1 : key.Length <= 9 ? 2 : 3 : Math.Max(1, key.Length / 6);
        var near = index.Near(key, edits);
        if (near.Count == 0)
            return new(null, Doubt.NotAnItem, 0, from, to);

        bool part = from > 0 || to < 1;
        double greedy = read.LogProbability(raw);
        var scored = near.Take(24)
            .Select(n => (n.Key, n.Distance, Log: n.Distance == 0 && !part ? Math.Max(greedy, read.LogProbability(before + index.Exact(n.Key)[0].Shown + after)) : read.LogProbability(before + index.Exact(n.Key)[0].Shown + after)))
            .OrderByDescending(n => n.Log)
            .ToArray();
        var best = scored[0];
        double margin = scored.Length > 1 ? best.Log - scored[1].Log : double.PositiveInfinity;
        // 完全沒有相符的字典名稱時，容許的差距隨改動字數增加，且短名稱不接受改字。
        if (best.Distance > 0)
        {
            bool plausible = best.Log >= greedy - PlausiblePerEdit * best.Distance && best.Distance <= Math.Max(1, key.Length / 4) && key.Length >= 3;
            if (!plausible)
                return new(null, Doubt.NotAnItem, margin, from, to, index.Exact(best.Key)[0].Shown);
        }
        var rival = scored.Length > 1 ? index.Exact(scored[1].Key)[0].Shown : null;
        if (margin < NeededMargin)
            return new(null, Doubt.Unclear, margin, from, to, rival);
        var entries = index.Exact(best.Key);
        if (entries.Select(e => e.English).Distinct().Count() > 1)
            return new(null, Doubt.SameName, margin, from, to, string.Join(" / ", entries.Select(e => e.English)));
        // 「未切割的技能寶石（等級 20）」這類等級屬於名稱的物品：等級已被當成後綴拿掉，要換回含等級的那一個。
        if (level is { } n && index.LevelWords.SelectMany(w => index.Exact(best.Key + w + n)).ToArray() is [var whole])
            return new(new LabelItem(whole, count, null, tier, prefixes), Doubt.None, margin, from, to, rival);
        return new(new LabelItem(entries[0], count, level, tier, prefixes), Doubt.None, margin, from, to, rival);
    }

    // 把整行切成連續的已知名稱（可帶數量）；只接受完全相符，且切法必須唯一。
    private List<LabelMatch>? Split(LineRead read)
    {
        var chars = read.Chars.Select(c => (Char: ZhText.Width(c.Char.ToString()) is [var one] ? one : c.Char, c.At, c.Probability)).Where(c => c.Char != ' ').ToArray();
        int n = chars.Length;
        // 英文名稱不這樣切：隨機的稀有名稱很容易剛好由幾個短名稱拼成。
        if (n is < 4 or > 60 || !ZhText.Chinese(read.Text))
            return null;
        // 兩個數字隔得比一個中文字還遠，就是兩個標籤：「餘波 x2」緊鄰「2705 金幣」，不是 22705 個。
        var steps = chars.Zip(chars.Skip(1)).Where(c => c.First.Char > 0x2E80 && c.Second.Char > 0x2E80).Select(c => c.Second.At - c.First.At).Order().ToArray();
        double em = steps.Length > 0 ? steps[steps.Length / 2] : double.MaxValue;
        bool Apart(int from, int to)
        {
            for (int i = from; i + 1 < to; i++)
                if (char.IsAsciiDigit(chars[i].Char) && char.IsAsciiDigit(chars[i + 1].Char) && chars[i + 1].At - chars[i].At > em * .95)
                    return true;
            return false;
        }
        // ways[i]：前 i 個字的最少段數、該段數的切法數、最後一段的起點。
        var ways = new (int Parts, int Ways, int From)[n + 1];
        Array.Fill(ways, (int.MaxValue, 0, 0));
        ways[0] = (0, 1, 0);
        for (int end = 2; end <= n; end++)
            for (int start = Math.Max(0, end - index.Longest - 8); start <= end - 2; start++)
            {
                if (ways[start].Ways == 0 || Apart(start, end) || Piece(chars.AsSpan(start, end - start)) is null)
                    continue;
                int parts = ways[start].Parts + 1;
                if (parts < ways[end].Parts)
                    ways[end] = (parts, ways[start].Ways, start);
                else if (parts == ways[end].Parts)
                    ways[end].Ways += ways[start].Ways;
            }
        if (ways[n].Ways != 1 || ways[n].Parts < 2)
            return null;
        var found = new List<LabelMatch>();
        for (int end = n; end > 0; end = ways[end].From)
        {
            int start = ways[end].From;
            double left = start == 0 ? 0 : (chars[start - 1].At + chars[start].At) / 2, right = end == n ? 1 : (chars[end - 1].At + chars[end].At) / 2;
            var piece = Piece(chars.AsSpan(start, end - start))!.Value;
            var entries = index.Exact(piece.Key);
            float weakest = 1;
            for (int i = start; i < end; i++)
                weakest = Math.Min(weakest, chars[i].Probability);
            found.Insert(0, entries.Select(e => e.English).Distinct().Count() > 1 ? new(null, Doubt.SameName, 0, left, right)
                : weakest < DigitProbability ? new(null, Doubt.Unclear, 0, left, right)
                : new(new LabelItem(entries[0], piece.Count), Doubt.None, -Math.Log(1 - Math.Min(.9999, weakest)), left, right));
        }
        return found;
    }

    private (string Key, int Count)? Piece(ReadOnlySpan<(char Char, double At, float Probability)> chars)
    {
        Span<char> buffer = stackalloc char[chars.Length];
        for (int i = 0; i < chars.Length; i++)
            buffer[i] = chars[i].Char;
        var text = new string(buffer);
        int count = 1;
        if (index.Exact(ZhText.Key(text)).Length == 0)
        {
            if (CountBefore().Match(text) is { Success: true } b)
                (count, text) = (int.Parse(b.Groups[1].Value), text[b.Length..]);
            else if (CountAfter().Match(text) is { Success: true } a)
                (count, text) = (int.Parse(a.Groups[1].Value), text[..^a.Length]);
        }
        var key = ZhText.Key(text);
        // 標點歸屬前一段；純標點開頭的切法不算。
        return count > 0 && text.Length > 0 && ZhText.Key(text[0].ToString()).Length > 0 && index.Exact(key).Length > 0 ? (key, count) : null;
    }
}
