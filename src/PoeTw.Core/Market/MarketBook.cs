using System.Text.Json;
using System.Text.Json.Nodes;

namespace PoeTw.Core.Market;

// 一筆市場價格。Low：以小單位計（POE1 混沌石、POE2 崇高石）；Divine：以神聖石計。
public sealed record Quote(string Name, decimal Low, decimal Divine, string Category, DateTimeOffset At)
{
    public int? Listings { get; init; } // 傳奇與寶石：上架數；兌換類為 null
    public string? Base { get; init; }
    public string? Variant { get; init; }
    public int Links { get; init; }
    public int? GemLevel { get; init; }
    public int GemQuality { get; init; }
    public bool Corrupted { get; init; }
}

// 一款遊戲、一個聯盟的價格。內容來自 poe.ninja 的回應（每個分類各自帶有取得時間）。
// 沒有價格的物品查不到，不會回傳 0；其他聯盟的資料不會混入（每個聯盟一本）。
public sealed class MarketBook(GameId game, string league)
{
    // 少於這麼多筆上架的傳奇／寶石價格不穩定，顯示時加上「~」。
    public const int ThinBelow = 5;

    private readonly Dictionary<string, Quote> exchange = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<Quote>> uniques = new(StringComparer.OrdinalIgnoreCase), gems = new(StringComparer.OrdinalIgnoreCase);

    public GameId Game { get; } = game;
    public string League { get; } = league;
    public string LowUnit => Game == GameId.Poe1 ? "c" : "ex";
    // 一顆神聖石等於多少小單位；0：未知。
    public decimal LowPerDivine { get; private set; }
    public DateTimeOffset? Newest { get; private set; }
    public DateTimeOffset? Oldest { get; private set; }
    public int Count => exchange.Count + uniques.Count + gems.Count;

    public Quote? Exchange(string english) => exchange.GetValueOrDefault(english);
    public IReadOnlyList<Quote> Unique(string english) => uniques.GetValueOrDefault(english, []);
    public IReadOnlyList<Quote> Gem(string english) => gems.GetValueOrDefault(english, []);
    public IEnumerable<string> ExchangeNames => exchange.Keys;

    // Currency 分類必須最先加入：它的匯率是整本的基準。
    public void Add(MarketType type, JsonNode body, DateTimeOffset at)
    {
        if (body["lines"] is not JsonArray { Count: > 0 } lines)
            return;
        var (toLow, toDivine) = Rates(body);
        if (LowPerDivine == 0 && toLow > 0 && toDivine > 0)
            LowPerDivine = toLow / toDivine;
        Newest = Newest is null || at > Newest ? at : Newest;
        Oldest = Oldest is null || at < Oldest ? at : Oldest;
        if (type.Kind == MarketKind.Exchange)
        {
            var names = body["items"]!.AsArray().ToDictionary(i => (string)i!["id"]!, i => (string)i!["name"]!);
            foreach (var line in lines)
            {
                var id = (string)line!["id"]!;
                if (!names.TryGetValue(id, out var name) || line["primaryValue"] is not { } value || value.GetValue<decimal>() is not (> 0 and var primary))
                    continue;
                decimal low = primary * toLow, divine = id == "divine" ? 1 : primary * toDivine;
                // 新賽季頭幾小時可能沒有匯率：無法換算就不收。
                if (low > 0 && divine > 0)
                    exchange.TryAdd(name, new(name, low, divine, type.Name, at));
            }
            return;
        }
        var into = type.Kind == MarketKind.Gem ? gems : uniques;
        foreach (var line in lines)
        {
            var name = (string?)line!["name"];
            decimal low, divine;
            if (line["primaryValue"] is { } primary)
                (low, divine) = (primary.GetValue<decimal>() * toLow, primary.GetValue<decimal>() * toDivine);
            else
                (low, divine) = (line[Game == GameId.Poe1 ? "chaosValue" : "exaltedValue"]?.GetValue<decimal>() ?? 0, line["divineValue"]?.GetValue<decimal>() ?? 0);
            if (name is null || low <= 0)
                continue;
            if (divine <= 0 && LowPerDivine > 0)
                divine = low / LowPerDivine;
            if (!into.TryGetValue(name, out var list))
                into[name] = list = [];
            list.Add(new(name, low, divine, type.Name, at)
            {
                Listings = (int?)line["listingCount"],
                Base = (string?)line["baseType"],
                Variant = (string?)line["variant"],
                Links = (int?)line["links"] ?? 0,
                GemLevel = (int?)line["gemLevel"],
                GemQuality = (int?)line["gemQuality"] ?? 0,
                Corrupted = (bool?)line["corrupted"] == true,
            });
        }
    }

    // 以官方成交價取代 poe.ninja 的估計，並補上它沒有的物品。成交太少的只在沒有其他價格時採用，並標成「~」。
    public void Use(ExchangeTrades trades)
    {
        if (trades.LowPerDivine <= 0)
            return;
        LowPerDivine = trades.LowPerDivine;
        foreach (var t in trades.Items)
            if (t.Units >= ExchangeTrades.Few || !exchange.ContainsKey(t.Name))
                exchange[t.Name] = new(t.Name, t.Low, t.Divine, "Exchange", trades.At) { Listings = t.Units < ExchangeTrades.Few ? 1 : null };
        Newest = Newest is null || trades.At > Newest ? trades.At : Newest;
    }

    // 回應的主要貨幣一單位等於多少小單位、多少神聖石。
    private (decimal Low, decimal Divine) Rates(JsonNode body)
    {
        if (body["core"] is not { } core)
            return (0, 0);
        string primary = (string)core["primary"]!, lowId = Game == GameId.Poe1 ? "chaos" : "exalted";
        decimal Rate(string id) => id == primary ? 1 : core["rates"]?[id]?.GetValue<decimal>() ?? 0;
        decimal low = Rate(lowId), divine = Rate("divine");
        // 某些分類沒有自己的匯率時沿用整本的。
        if (LowPerDivine > 0)
        {
            if (low == 0)
                low = divine * LowPerDivine;
            else if (divine == 0)
                divine = low / LowPerDivine;
        }
        return (low, divine);
    }

    // 由快取檔建立（NinjaClient 寫入的 {FetchedAt, ETag, Body}）；沒有 Currency 就沒有這本。
    public static MarketBook? FromCache(string folder, GameId game, string league, IEnumerable<MarketType> types)
    {
        var book = new MarketBook(game, league);
        foreach (var type in types.OrderBy(t => t.Name != "Currency"))
        {
            var file = Path.Combine(folder, league, type.Name + ".json");
            if (!File.Exists(file))
                continue;
            try
            {
                var entry = JsonNode.Parse(File.ReadAllText(file))!;
                book.Add(type, JsonNode.Parse((string)entry["Body"]!)!, entry["FetchedAt"]!.GetValue<DateTimeOffset>());
            }
            // 損壞的快取檔等同沒有這個分類；下次更新會重寫。
            catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException or NullReferenceException or InvalidOperationException or FormatException) { }
        }
        return book.LowPerDivine > 0 && book.Count > 0 ? book : null;
    }
}
