using System.Globalization;
using PoeTw.Core.Ground;
using PoeTw.Core.Names;

namespace PoeTw.Core.Market;

// 沒有顯示價格的原因；診斷報告照這個分類。
public enum NoPrice
{
    None,
    NotAnItem, // 不是官方物品名稱
    Unclear, // 辨識不可靠
    SameName, // 同名多物
    Hidden, // 價值取決於標籤上看不到的內容（詞綴、變體、鑑定結果、地圖加成）
    NoQuote, // 市場沒有這個物品的價格
    BelowMinimum, // 低於使用者設定的最低價值
}

// 一個地面標籤的估價。Total：整疊價值（小單位）；AtLeast：標籤看不到等級與品質的寶石，顯示的是最低價。
public sealed record GroundPrice(GroundText Label, Quote? Quote, NoPrice Reason, decimal Low = 0, decimal Divine = 0, bool AtLeast = false)
{
    public bool Shown => Reason == NoPrice.None;
}

public sealed record GroundOptions(decimal Minimum = 1, string MinimumUnit = "low", TimeSpan? StaleAfter = null)
{
    public TimeSpan Stale => StaleAfter ?? TimeSpan.FromHours(6);
}

// 標籤 → 價格。看不到的資訊決定價值時不估價。
public static class GroundValuer
{
    public static GroundPrice Value(GroundText label, MarketBook? book, GroundOptions options)
    {
        if (label.Item is not { } item)
            return new(label, null, label.Match.Doubt switch { Doubt.Unclear => NoPrice.Unclear, Doubt.SameName => NoPrice.SameName, _ => NoPrice.NotAnItem });
        if (book is null)
            return new(label, null, NoPrice.NoQuote);
        if (item.Name.Unique)
            return Unique(label, item, book, options);
        // 前綴（精良的、凋落的、追憶之…）與沒有寫在名稱裡的階級都會改變價值。
        if (book.Exchange(item.Name.English) is { } quote)
            return item.Prefixes is { Count: > 0 } || item.Tier is not null || item.Level is not null ? new(label, quote, NoPrice.Hidden) : Priced(label, quote, item.Count, false, options);
        if (GroundRules.Gem(item.Name.Class))
            return Gem(label, item, book, options);
        return new(label, null, GroundRules.Equipment(item.Name.Class) || GroundRules.Map(item.Name.Class) ? NoPrice.Hidden : NoPrice.NoQuote);
    }

    // 掉落的寶石標籤沒有等級與品質（有寫等級者照等級）：以未汙染的最低等級、零品質價格當下限。
    private static GroundPrice Gem(GroundText label, LabelItem item, MarketBook book, GroundOptions options)
    {
        var plain = book.Gem(item.Name.English).Where(q => !q.Corrupted && q.GemQuality == 0).ToArray();
        var quote = item.Level is { } level ? plain.FirstOrDefault(q => q.GemLevel == level) : plain.Where(q => q.GemLevel == 1).MinBy(q => q.Low);
        return quote is null ? new(label, null, book.Gem(item.Name.English).Count > 0 ? NoPrice.Hidden : NoPrice.NoQuote)
            : Priced(label, quote, 1, item.Level is null || item.Prefixes is { Count: > 0 }, options);
    }

    // 已鑑定的傳奇標籤有名稱與基底兩行，兩者都要相符；價格因變體而差異很大時不顯示。
    private static GroundPrice Unique(GroundText label, LabelItem item, MarketBook book, GroundOptions options)
    {
        if (label.Base is null)
            return new(label, null, NoPrice.NotAnItem);
        if (item.Prefixes is { Count: > 0 })
            return new(label, null, NoPrice.Hidden);
        var all = book.Unique(item.Name.English).Where(q => !q.Corrupted && string.Equals(q.Base, label.Base, StringComparison.OrdinalIgnoreCase)).ToArray();
        var rows = all.Where(q => q.Links < 5).ToArray();
        if (rows.Length == 0)
            return new(label, null, NoPrice.NoQuote);
        if (rows.Max(q => q.Low) > rows.Min(q => q.Low) * 1.25m)
            return new(label, null, NoPrice.Hidden);
        // 標籤看不到連結數；六連明顯較貴時，顯示的是最低價。
        return Priced(label, rows.MaxBy(q => q.Listings ?? 0)!, 1, all.Any(q => q.Links == 6 && q.Low > rows.Max(r => r.Low) * 1.25m), options);
    }

    private static GroundPrice Priced(GroundText label, Quote quote, int count, bool atLeast, GroundOptions options)
    {
        decimal low = quote.Low * count, divine = quote.Divine * count;
        bool below = (options.MinimumUnit == "div" ? divine : low) < options.Minimum;
        return new(label, quote, below ? NoPrice.BelowMinimum : NoPrice.None, low, divine, atLeast);
    }

    // 一顆神聖石起用 div，以下用小單位。「≥」最低價、「~」上架數少、「(舊)」資料逾時。
    public static string Text(GroundPrice price, MarketBook book, GroundOptions options, DateTimeOffset now)
    {
        bool divine = price.Divine >= 1;
        decimal value = divine ? price.Divine : price.Low;
        // 四捨五入後會變成 0 的寫成「<0.1」：不是沒有價值。
        string number = value is > 0 and < .05m ? "<0.1" : value.ToString(value >= 100 ? "0" : value >= 10 ? "0.#" : divine ? "0.0#" : "0.#", CultureInfo.InvariantCulture);
        return (price.AtLeast ? "≥" : price.Quote!.Listings < MarketBook.ThinBelow ? "~" : "")
            + number + (divine ? " div" : " " + book.LowUnit) + (now - price.Quote!.At > options.Stale ? " (舊)" : "");
    }
}
