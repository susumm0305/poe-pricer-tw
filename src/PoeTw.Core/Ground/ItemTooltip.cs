using System.Globalization;
using System.Text.RegularExpressions;
using OpenCvSharp;
using PoeTw.Core.Market;
using PoeTw.Core.Names;

namespace PoeTw.Core.Ground;

// 滑鼠指著的物品：從同一張畫面的文字行中找出物品說明視窗，讀出名稱、堆疊數、寶石等級與品質。
// 說明視窗的判斷依據是物品名稱下方、同一中線上出現遊戲固定的標題字（堆疊數量、需求、等級…）；
// 地面標籤不會有這些字，因此兩者不會混淆。
public sealed partial record ItemTooltip(GroundText Title, int Count, int? GemLevel, int GemQuality, bool Corrupted, bool Unidentified)
{
    public const int Farthest = 16; // 標題字最遠在名稱下方幾個行高內
    private const int Longest = 60; // 整個說明視窗最長幾個行高；內容之間的空白不超過 Break 個行高
    private const int Break = 4;

    public static ItemTooltip? Find(IReadOnlyList<GroundText> texts, NameIndex names, Point? pointer)
    {
        if (pointer is not { } at)
            return null;
        string[] anchors = new[] { "ItemDisplayStackSize", "ItemRequirementsLabel", "ItemPopupRequirements", "Level", "GraphicsTabQualitySuffix", "ItemDisplayStringItemLevel", "ItemDisplayStringRarity", "ItemDisplayStringClass", "ItemPopupUnidentified" }
            .Where(names.Data.Strings.ContainsKey)
            .Select(id => ZhText.Key(names.Word(id)))
            .Where(k => k.Length > 0).Distinct().ToArray();
        var titles = new List<(GroundText Title, GroundText[] Body)>();
        foreach (var title in texts.Where(t => t.Item is not null))
        {
            // 緊接在另一行名稱下方的是底材行：上一行是傳奇或稀有物品的名稱，讀不出來時也不能拿底材當答案。
            if (GroundRules.Equipment(title.Item!.Name.Class) && !title.Item.Name.Unique
                && texts.Any(t => t.Box.Y < title.Box.Y && title.Box.Y - t.Box.Bottom < t.Box.Height * .6 && Math.Abs(Middle(t.Box) - Middle(title.Box)) < t.Box.Height * 1.2))
                continue;
            // 逐行往下連續才算同一個說明視窗。
            var body = Whole(title, texts, 2);
            if (body.Any(t => t.Box.Y - title.Box.Bottom < title.Box.Height * Farthest && anchors.Any(a => ZhText.Key(t.Text).StartsWith(a, StringComparison.Ordinal))))
                titles.Add((title, body));
        }
        // 剛好在說明視窗上方的地面標籤，底下也接著同一批文字：真正的名稱是最靠近內容的那一行。
        var found = titles.Where(t => !titles.Any(o => o.Title.Box.Y > t.Title.Box.Y && t.Body.Contains(o.Title)))
            .OrderBy(t => Math.Abs(Middle(t.Title.Box) - at.X) + Math.Abs(t.Title.Box.Y - at.Y) * .5).FirstOrDefault();
        return found.Title is { } best ? Of(best, Whole(best, texts, Break), names) : null;
    }

    // 名稱以下的整個說明視窗：「已汙染」在最下面，長說明會離名稱很遠。
    private static GroundText[] Whole(GroundText title, IReadOnlyList<GroundText> texts, double gap)
    {
        var lines = new List<GroundText>();
        int bottom = title.Box.Bottom, height = title.Box.Height;
        foreach (var t in texts.Where(t => t.Box.Y > title.Box.Y && t.Box.Y - title.Box.Bottom < height * Longest && Math.Abs(Middle(t.Box) - Middle(title.Box)) < height * 2.5).OrderBy(t => t.Box.Y))
        {
            if (t.Box.Y - bottom > height * gap)
                break;
            lines.Add(t);
            bottom = Math.Max(bottom, t.Box.Bottom);
        }
        return [.. lines];
    }

    private static double Middle(Rect r) => r.X + r.Width / 2.0;

    private static ItemTooltip Of(GroundText title, GroundText[] body, NameIndex names)
    {
        int count = title.Item!.Count, quality = 0;
        int? level = title.Item.Level;
        bool corrupted = false, unidentified = false;
        string stack = ZhText.Key(names.Word("ItemDisplayStackSize")), levelWord = ZhText.Key(names.Word("Level")), qualityWord = ZhText.Key(names.Word("GraphicsTabQualitySuffix")),
            corruptedWord = ZhText.Key(names.Word("ItemPopupCorrupted")), unidentifiedWord = ZhText.Key(names.Word("ItemPopupUnidentified"));
        foreach (var line in body)
        {
            string key = ZhText.Key(line.Text), text = ZhText.Width(line.Text);
            if (stack.Length > 0 && key.StartsWith(stack, StringComparison.Ordinal) && StackCount().Match(text) is { Success: true } s)
                count = Number(s.Groups[1].Value) ?? count;
            else if (levelWord.Length > 0 && level is null && key.StartsWith(levelWord, StringComparison.Ordinal) && FirstNumber().Match(text) is { Success: true } l)
                level = Number(l.Value);
            else if (qualityWord.Length > 0 && key.StartsWith(qualityWord, StringComparison.Ordinal) && FirstNumber().Match(text) is { Success: true } q)
                quality = Number(q.Value) ?? 0;
            corrupted |= key == corruptedWord;
            unidentified |= key == unidentifiedWord;
        }
        return new(title, Math.Max(1, count), level, quality, corrupted, unidentified);
    }

    private static int? Number(string digits) => int.TryParse(digits.Replace(",", ""), NumberStyles.None, CultureInfo.InvariantCulture, out int n) ? n : null;

    [GeneratedRegex(@"([\d,]+)\s*/")] private static partial Regex StackCount();
    [GeneratedRegex(@"\d+")] private static partial Regex FirstNumber();
}

// 說明視窗的價格。High 大於 Low：變體不同、價格差異大，兩端都列出，不挑一個當答案。
public sealed record TooltipPrice(ItemTooltip Item, Quote? Quote, NoPrice Reason, decimal Low = 0, decimal LowDivine = 0, decimal High = 0, decimal HighDivine = 0, Quote? SixLink = null, bool AtLeast = false)
{
    public bool Shown => Reason == NoPrice.None;

    public static TooltipPrice Of(ItemTooltip item, MarketBook? book)
    {
        var name = item.Title.Item!.Name;
        if (book is null)
            return new(item, null, NoPrice.NoQuote);
        if (item.Unidentified)
            return new(item, null, NoPrice.Hidden);
        if (name.Unique)
        {
            // 穢生傳奇在市場上是另外的物品，價格常差百倍；其他前綴沒有對應的價格。
            var prefixes = item.Title.Item.Prefixes ?? [];
            if (prefixes.Any(p => p != "MutatedUniqueName"))
                return new(item, null, NoPrice.Hidden);
            string english = (prefixes.Count > 0 ? "Foulborn " : "") + name.English;
            var all = book.Unique(english).Where(q => (item.Title.Base is null || string.Equals(q.Base, item.Title.Base, StringComparison.OrdinalIgnoreCase))).ToArray();
            // 汙染的傳奇價格另列；沒有時不拿未汙染的價格代替。
            var same = all.Where(q => q.Corrupted == item.Corrupted).ToArray();
            var rows = same.Length > 0 ? same : item.Corrupted ? [] : all;
            // 說明視窗的文字沒有連結數：以沒有連結的價格為準，六連的價格另外列出。
            return Range(item, rows.Where(q => q.Links < 5).ToArray(), 1) with { SixLink = rows.Where(q => q.Links == 6).MinBy(q => q.Low) };
        }
        if (book.Exchange(name.English) is { } quote)
            return item.Title.Item.Prefixes is { Count: > 0 } ? new(item, quote, NoPrice.Hidden) : Range(item, [quote], item.Count);
        if (GroundRules.Gem(name.Class))
        {
            var gems = book.Gem(name.English).Where(q => q.Corrupted == item.Corrupted).ToArray();
            // 等級與品質都相符，或市場上最接近且不高於手上這顆的一筆。
            var fit = gems.Where(q => (q.GemLevel ?? 1) <= (item.GemLevel ?? 1) && q.GemQuality <= item.GemQuality).OrderByDescending(q => q.GemLevel ?? 1).ThenByDescending(q => q.GemQuality).Take(1).ToArray();
            // 不完全相符時是較低等級或品質的價格，標成「≥」。
            return fit.Length > 0 ? Range(item, fit, 1) with { AtLeast = fit[0].GemLevel != (item.GemLevel ?? 1) || fit[0].GemQuality != item.GemQuality } : new(item, null, gems.Length > 0 ? NoPrice.Hidden : NoPrice.NoQuote);
        }
        return new(item, null, GroundRules.Equipment(name.Class) || GroundRules.Map(name.Class) ? NoPrice.Hidden : NoPrice.NoQuote);
    }

    private static TooltipPrice Range(ItemTooltip item, IReadOnlyList<Quote> rows, int count)
    {
        if (rows.Count == 0)
            return new(item, null, NoPrice.NoQuote);
        Quote low = rows.MinBy(q => q.Low)!, high = rows.MaxBy(q => q.Low)!, usual = rows.MaxBy(q => q.Listings ?? 0)!;
        return high.Low <= low.Low * 1.25m
            ? new(item, usual, NoPrice.None, usual.Low * count, usual.Divine * count, usual.Low * count, usual.Divine * count)
            : new(item, usual, NoPrice.None, low.Low * count, low.Divine * count, high.Low * count, high.Divine * count);
    }

    // 例："12 c"、"5 × 3.4 c = 17 c"、"0.8–3.2 div"。
    public string Text(MarketBook book, GroundOptions options, DateTimeOffset now)
    {
        string One(decimal low, decimal divine, Quote? other = null) => GroundValuer.Text(new(Item.Title, other ?? Quote, NoPrice.None, low, divine, AtLeast), book, options, now);
        string six = SixLink is { } s && s.Low > High * 1.25m ? "（6L " + One(s.Low, s.Divine, s) + "）" : "";
        if (High > Low)
            return One(Low, LowDivine) + " – " + One(High, HighDivine) + six;
        return Item.Count > 1 && Quote is { } q && q.Low * Item.Count == Low ? $"{Item.Count} × {One(q.Low, q.Divine)} = {One(Low, LowDivine)}" : One(Low, LowDivine) + six;
    }
}
