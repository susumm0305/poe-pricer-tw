using System.Text.Json.Nodes;
using OpenCvSharp;
using PoeTw.Core;
using PoeTw.Core.Ground;
using PoeTw.Core.Market;
using PoeTw.Core.Names;

namespace PoeTw.Tests;

public class MarketTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 28, 0, 0, 0, TimeSpan.Zero);
    private static readonly GroundOptions All = new(0);

    private static MarketBook Poe1()
    {
        var book = new MarketBook(GameId.Poe1, "Test");
        book.Add(new("Currency", MarketKind.Exchange), JsonNode.Parse("""
            {"core":{"primary":"chaos","rates":{"divine":0.005}},"items":[{"id":"chaos","name":"Chaos Orb"},{"id":"divine","name":"Divine Orb"},{"id":"new","name":"Awakener's Orb"}],
             "lines":[{"id":"chaos","primaryValue":1},{"id":"divine","primaryValue":199.7},{"id":"new","primaryValue":0}]}
            """)!, At);
        book.Add(new("SkillGem", MarketKind.Gem), JsonNode.Parse("""
            {"lines":[{"name":"Enlighten Support","gemLevel":4,"corrupted":true,"chaosValue":900,"divineValue":4.5,"listingCount":9},{"name":"Arc","gemLevel":21,"gemQuality":20,"corrupted":true,"chaosValue":18,"listingCount":9},{"name":"Enlighten Support","gemLevel":1,"chaosValue":60,"divineValue":0.3,"listingCount":40},
                      {"name":"Arc","gemLevel":20,"gemQuality":20,"chaosValue":10,"divineValue":0.05,"listingCount":40}]}
            """)!, At);
        book.Add(new("UniqueArmour", MarketKind.Unique), JsonNode.Parse("""
            {"lines":[{"name":"Shavronne's Wrappings","baseType":"Occultist's Vestment","links":6,"chaosValue":199.8,"divineValue":1,"listingCount":9},{"name":"Shavronne's Wrappings","baseType":"Occultist's Vestment","chaosValue":19,"divineValue":0.1,"listingCount":3},{"name":"Foulborn Shavronne's Wrappings","baseType":"Occultist's Vestment","chaosValue":5000,"listingCount":9},
                      {"name":"Yriel's Fostering","baseType":"Exquisite Leather","variant":"Bleeding","chaosValue":5,"listingCount":9},{"name":"Yriel's Fostering","baseType":"Exquisite Leather","variant":"Maim","chaosValue":50,"listingCount":9}]}
            """)!, At);
        return book;
    }

    private static GroundText Label(string english, string cls, int count = 1, bool unique = false, string? under = null, string[]? prefixes = null, int? level = null) =>
        new(new Rect(0, 0, 100, 30), english, 1, new LabelMatch(new LabelItem(new(english, english, cls, unique), count, level, null, prefixes), Doubt.None, 9), 0) { Base = under };

    [Fact]
    public void StacksAreSummedAndWrittenInChaosBelowOneDivine()
    {
        var book = Poe1();
        var p = GroundValuer.Value(Label("Chaos Orb", "StackableCurrency", 20), book, All);
        Assert.Equal("20 c", GroundValuer.Text(p, book, All, At));
        p = GroundValuer.Value(Label("Divine Orb", "StackableCurrency", 3), book, All);
        Assert.Equal("3.0 div", GroundValuer.Text(p, book, All, At));
    }

    [Fact]
    public void WithoutAPriceNothingIsShownInsteadOfZero()
    {
        Assert.Null(Poe1().Exchange("Awakener's Orb"));
        Assert.Equal(NoPrice.NoQuote, GroundValuer.Value(Label("Awakener's Orb", "StackableCurrency"), Poe1(), All).Reason);
        Assert.Equal(NoPrice.NoQuote, GroundValuer.Value(Label("Chaos Orb", "StackableCurrency"), null, All).Reason);
    }

    [Fact]
    public void ALeagueWithoutRatesGivesNoPrices()
    {
        var book = new MarketBook(GameId.Poe2, "New League");
        book.Add(new("Currency", MarketKind.Exchange), JsonNode.Parse("""{"core":{"primary":"exalted","rates":{}},"items":[{"id":"alch","name":"Orb of Alchemy"}],"lines":[{"id":"alch","primaryValue":0.2}]}""")!, At);
        Assert.Equal(0, book.Count);
    }

    [Fact]
    public void WhatTheLabelDoesNotTellIsNotGuessed()
    {
        var book = Poe1();
        var gem = GroundValuer.Value(Label("Enlighten Support", "Support Skill Gem"), book, All);
        Assert.Equal("≥60 c", GroundValuer.Text(gem, book, All, At));
        Assert.Equal(NoPrice.Hidden, GroundValuer.Value(Label("Arc", "Active Skill Gem"), book, All).Reason);
        Assert.Equal(NoPrice.Hidden, GroundValuer.Value(Label("Vaal Regalia", "Body Armour"), book, All).Reason);
        Assert.Equal(NoPrice.NotAnItem, GroundValuer.Value(Label("Shavronne's Wrappings", "", unique: true), book, All).Reason);
        Assert.Equal("≥19 c", GroundValuer.Text(GroundValuer.Value(Label("Shavronne's Wrappings", "", unique: true, under: "Occultist's Vestment"), book, All), book, All, At));
        Assert.Equal(NoPrice.Hidden, GroundValuer.Value(Label("Yriel's Fostering", "", unique: true, under: "Exquisite Leather"), book, All).Reason);
        Assert.Equal(NoPrice.Hidden, GroundValuer.Value(Label("Chaos Orb", "StackableCurrency", prefixes: ["QualityItem"]), book, All).Reason);
    }

    // 官方通貨交易所的成交紀錄。每筆：物品、計價通貨、付出的通貨數、成交件數。
    private const string Ex = "Currency/CurrencyAddModToRare", Div = "Currency/CurrencyModValues", Chaos = "Currency/CurrencyRerollRare";
    private static ExchangeTrades.Hour Hour(string league, params (string Item, string Currency, long Paid, long Units)[] trades) =>
        ExchangeTrades.Read(new MemoryStream(System.Text.Encoding.UTF8.GetBytes("{\"next_change_id\":1,\"markets\":[" + string.Join(",", trades.Select(t =>
            $"{{\"league\":\"{league}\",\"market_pair\":[\"Metadata/Items/{t.Item}\",\"Metadata/Items/{t.Currency}\"],\"volume_traded\":{{\"Metadata/Items/{t.Item}\":{t.Units},\"Metadata/Items/{t.Currency}\":{t.Paid}}}}}")) + "]}")), "Now", At);
    private static readonly Dictionary<string, (string, string)> Ids = new() { [Ex] = ("Exalted Orb", ""), [Div] = ("Divine Orb", ""), [Chaos] = ("Chaos Orb", ""), ["Gem"] = ("Uncut Skill Gem (Level 18)", ""), ["Iron"] = ("Sovereign Iron", "perfectcrimsoniron"), ["Rare"] = ("Orb of Annulment", ""), ["New"] = ("Mark of Silas", "") };

    [Fact] // 顯示成哪個單位，就用那個市場的成交價；一兩筆離譜的神聖石成交不會影響
    public void TradesArePricedInTheMarketOfTheUnitShown()
    {
        var trades = new ExchangeTrades(GameId.Poe2, [Hour("Now", (Div, Ex, 350000, 1000), (Chaos, Ex, 1880, 100), (Chaos, Div, 50, 1000), ("Gem", Ex, 140, 1000), ("Gem", Div, 2, 74), ("Iron", Div, 67, 10), ("Rare", Ex, 900, 3), ("New", Ex, 5, 2)), ], Ids);
        Assert.Equal(350, trades.LowPerDivine);
        decimal Low(string name) => trades.Items.Single(t => t.Name == name).Low;
        Assert.Equal(18.8m, Low("Chaos Orb"));
        Assert.Equal(.14m, Low("Uncut Skill Gem (Level 18)"));
        Assert.Equal(6.7m, trades.Items.Single(t => t.Name == "Sovereign Iron").Divine);
        // 取代 poe.ninja 的估計；成交太少的保留原價，沒有其他來源才採用並標「~」。
        var book = new MarketBook(GameId.Poe2, "Now");
        book.Add(new("Currency", MarketKind.Exchange), JsonNode.Parse("""{"core":{"primary":"exalted","rates":{"divine":0.0025}},"items":[{"id":"c","name":"Chaos Orb"},{"id":"r","name":"Orb of Annulment"}],"lines":[{"id":"c","primaryValue":17},{"id":"r","primaryValue":140}]}""")!, At);
        book.Use(trades);
        Assert.Equal((18.8m, 140m, 2345m), (book.Exchange("Chaos Orb")!.Low, book.Exchange("Orb of Annulment")!.Low, book.Exchange("Sovereign Iron")!.Low));
        Assert.StartsWith("~", GroundValuer.Text(GroundValuer.Value(Label("Mark of Silas", "StackableCurrency"), book, All), book, All, At));
    }

    [Fact] // 很便宜的不寫成 0
    public void ASmallPriceIsNotWrittenAsZero()
    {
        var book = new MarketBook(GameId.Poe2, "Now");
        book.Use(new ExchangeTrades(GameId.Poe2, [Hour("Now", (Div, Ex, 350000, 1000), ("Rare", Ex, 40, 1000), ("Gem", Ex, 60, 1000))], Ids));
        string Text(string name) => GroundValuer.Text(GroundValuer.Value(Label(name, "StackableCurrency"), book, All), book, All, At);
        Assert.StartsWith("<0.1 ", Text("Orb of Annulment"));
        Assert.StartsWith("0.1 ", Text("Uncut Skill Gem (Level 18)"));
    }

    [Fact] // 別的聯盟的成交不算；沒有神聖石匯率時整份不採用
    public void TradesOfAnotherLeagueAreLeftOut()
    {
        Assert.Equal(0, Hour("Old", (Div, Ex, 350000, 1000)).Count);
        var trades = new ExchangeTrades(GameId.Poe2, [Hour("Now", ("Gem", Ex, 140, 1000))], Ids);
        Assert.Equal((0m, 0), (trades.LowPerDivine, trades.Items.Count));
        Assert.ThrowsAny<System.Text.Json.JsonException>(() => ExchangeTrades.Read(new MemoryStream("[]"u8.ToArray()), "Now", At));
    }

    private static ItemTooltip Hovered(string english, string cls, bool unique = false, string? under = null, string[]? prefixes = null, int? level = null, int quality = 0, bool corrupted = false) =>
        new(Label(english, cls, unique: unique, under: under, prefixes: prefixes), 1, level, quality, corrupted, false);

    [Theory] // 說明視窗看不到連結數；穢生是另一種物品；寶石等級或品質不符時只能說「至少」
    [InlineData("Shavronne's Wrappings", null, "~19 c（6L 1.0 div）")]
    [InlineData("Shavronne's Wrappings", "MutatedUniqueName", "25 div")]
    [InlineData("Shavronne's Wrappings", "SynthesisedItem", null)]
    public void AHoveredUniqueIsNotPricedAsAnother(string english, string? prefix, string? text)
    {
        var p = TooltipPrice.Of(Hovered(english, "", true, "Occultist's Vestment", prefix is null ? null : [prefix]), Poe1());
        Assert.Equal(text, p.Shown ? p.Text(Poe1(), All, At) : null);
    }

    [Theory]
    [InlineData(20, 20, false, "10 c")]
    [InlineData(20, 23, false, "≥10 c")]
    [InlineData(21, 20, true, "18 c")]
    public void AHoveredGemSaysWhenOnlyALesserOneHasAPrice(int level, int quality, bool corrupted, string text) =>
        Assert.Equal(text, TooltipPrice.Of(Hovered("Arc", "Active Skill Gem", level: level, quality: quality, corrupted: corrupted), Poe1()).Text(Poe1(), All, At));

    [Theory] // 「已汙染」在說明視窗最下面：說明再長也要讀到，下方其他標籤的字不算
    [InlineData(8, true)]
    [InlineData(45, true)]
    [InlineData(45, false)]
    public void TheWholeTooltipIsRead(int lines, bool corrupted)
    {
        var names = new PoeTw.Core.Data.DataStore(Path.Combine(AppContext.BaseDirectory, "data"), Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")), _ => { }).Load(GameId.Poe1);
        var index = new NameIndex(names, chinese: true);
        GroundText Line(int y, string text, LabelItem? item = null) => new(new Rect(500, y, 200, 28), text, 1, new LabelMatch(item, item is null ? Doubt.NotAnItem : Doubt.None, 9), 0);
        var texts = new List<GroundText> { Line(100, "電弧", new LabelItem(new("Arc", "電弧", "Active Skill Gem", false))), Line(140, index.Word("Level") + ": 21") };
        for (int i = 0; i < lines; i++)
            texts.Add(Line(180 + i * 30, "說明文字"));
        texts.Add(Line(corrupted ? 200 + lines * 30 : 400 + lines * 30, index.Word("ItemPopupCorrupted")));
        Assert.Equal(corrupted, ItemTooltip.Find(texts, index, new Point(600, 90))!.Corrupted);
    }

    [Fact]
    public void OldPricesAreMarkedAndCheapOnesLeftOut()
    {
        var book = Poe1();
        var p = GroundValuer.Value(Label("Chaos Orb", "StackableCurrency", 2), book, All);
        Assert.Equal("2 c (舊)", GroundValuer.Text(p, book, All, At.AddHours(7)));
        Assert.Equal(NoPrice.BelowMinimum, GroundValuer.Value(Label("Chaos Orb", "StackableCurrency", 2), book, new(5)).Reason);
        Assert.Equal(NoPrice.BelowMinimum, GroundValuer.Value(Label("Chaos Orb", "StackableCurrency", 2), book, new(1, "div")).Reason);
    }
}
