using System.Text.Json;

namespace PoeTw.Core.Market;

// 一個物品在遊戲內通貨交易所的成交價。Low：小單位（POE1 混沌石、POE2 崇高石）；Units：這段時間成交的件數。
public sealed record Traded(string Name, string Art, decimal Low, decimal Divine, long Units);

// GGG 公開的通貨交易所成交紀錄，每小時一份（https://www.pathofexile.com/developer/docs/reference#currencyexchange）。
// 同一個物品在崇高石、神聖石、混沌石三個市場的成交價常差一兩成；顯示成哪個單位，就用那個市場的實際成交，
// 不經過換算。2026-12-28 以 5 小時、2509 筆比較「預測下一小時成交價」的中位誤差：這個做法 6 %，
// 取成交額最大的市場再換算 27 %，poe.ninja 12 %（對照它自己所屬的那一小時）。
public sealed class ExchangeTrades
{
    private const string Prefix = "Metadata/Items/", Exalted = "Currency/CurrencyAddModToRare", Divine = "Currency/CurrencyModValues", Chaos = "Currency/CurrencyRerollRare";
    // 至少成交這麼多件，才用那個市場、那一小時的價格。
    private const long EnoughSmall = 20, EnoughDivine = 5;
    // 三小時合計不到這麼多件的，價格容易被一兩筆成交帶偏；有其他來源時用其他來源。
    public const long Few = 20;

    // 一小時的成交：物品 → 計價通貨 → （付出的通貨數、成交件數）。
    public sealed class Hour(DateTimeOffset at)
    {
        public DateTimeOffset At { get; } = at;
        internal Dictionary<string, Dictionary<string, (decimal Paid, decimal Units)>> Items { get; } = [];
        public int Count => Items.Count;

        internal void Add(string item, string currency, decimal paid, decimal units)
        {
            if (!Items.TryGetValue(item, out var markets))
                Items[item] = markets = [];
            var (p, u) = markets.GetValueOrDefault(currency);
            markets[currency] = (p + paid, u + units);
        }
    }

    // 讀出一個聯盟的成交；格式不符時丟出 JsonException。整份有 4 MB，所以逐段讀、只留需要的部分。
    public static Hour Read(Stream json, string league, DateTimeOffset at)
    {
        using var all = JsonDocument.Parse(json);
        if (all.RootElement.ValueKind != JsonValueKind.Object || !all.RootElement.TryGetProperty("markets", out var markets) || markets.ValueKind != JsonValueKind.Array)
            throw new JsonException("no markets");
        var hour = new Hour(at);
        foreach (var market in markets.EnumerateArray())
        {
            if (!market.TryGetProperty("league", out var l) || l.GetString() != league || !market.TryGetProperty("market_pair", out var pair) || pair.GetArrayLength() != 2 || !market.TryGetProperty("volume_traded", out var volume))
                continue;
            string a = pair[0].GetString()!, b = pair[1].GetString()!;
            if (!volume.TryGetProperty(a, out var va) || !volume.TryGetProperty(b, out var vb) || va.GetDecimal() is not (> 0 and var x) || vb.GetDecimal() is not (> 0 and var y))
                continue;
            (a, b) = (Short(a), Short(b));
            if (b is Exalted or Divine or Chaos)
                hour.Add(a, b, y, x);
            if (a is Exalted or Divine or Chaos)
                hour.Add(b, a, x, y);
        }
        return hour;
    }

    private static string Short(string id) => id.StartsWith(Prefix, StringComparison.Ordinal) ? id[Prefix.Length..] : id;

    public DateTimeOffset At { get; }
    // 一顆神聖石等於多少小單位；0：這段時間沒有成交，整份不能用。
    public decimal LowPerDivine { get; }
    public decimal ChaosPerDivine { get; }
    public IReadOnlyList<Traded> Items { get; }

    // hours：由舊到新。最近一小時成交夠多就只看它，否則合併全部。
    public ExchangeTrades(GameId game, IReadOnlyList<Hour> hours, IReadOnlyDictionary<string, (string English, string Art)> names)
    {
        Items = [];
        if (hours.Count == 0)
            return;
        At = hours[^1].At;
        string small = game == GameId.Poe1 ? Chaos : Exalted, other = game == GameId.Poe1 ? Exalted : Chaos;
        var pooled = new Hour(At);
        foreach (var hour in hours)
            foreach (var (item, markets) in hour.Items)
                foreach (var (currency, (paid, units)) in markets)
                    pooled.Add(item, currency, paid, units);
        decimal? Price(string item, string currency, long enough)
        {
            foreach (var hour in new[] { hours[^1], pooled })
                if (hour.Items.TryGetValue(item, out var m) && m.TryGetValue(currency, out var t) && t.Units >= enough)
                    return t.Paid / t.Units;
            return null;
        }
        if (Price(Divine, small, 1) is not { } rate)
            return;
        LowPerDivine = rate;
        ChaosPerDivine = game == GameId.Poe1 ? rate : Price(Divine, Chaos, 1) ?? 0;
        decimal otherRate = Price(other, small, 1) ?? 0;
        var found = new List<Traded>();
        foreach (var (item, markets) in pooled.Items)
        {
            if (!names.TryGetValue(item, out var name))
                continue;
            long units = (long)markets.Values.Sum(m => m.Units);
            if (item == small)
                found.Add(new(name.English, name.Art, 1, 1 / rate, units));
            else if (item == Divine)
                found.Add(new(name.English, name.Art, rate, 1, units));
            else
            {
                decimal To(string currency) => currency == small ? 1 : currency == Divine ? rate : otherRate;
                // 大約值多少，決定顯示的單位；成交件數最多的市場最能代表。
                var most = markets.Where(m => To(m.Key) > 0).OrderByDescending(m => m.Value.Units).Select(m => (decimal?)(m.Value.Paid / m.Value.Units * To(m.Key))).FirstOrDefault();
                if (most is not { } about)
                    continue;
                decimal low = about >= rate ? Price(item, Divine, EnoughDivine) * rate ?? about : Price(item, small, EnoughSmall) ?? about;
                found.Add(new(name.English, name.Art, low, low / rate, units));
            }
        }
        Items = found;
    }
}
