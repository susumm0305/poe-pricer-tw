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
            {"lines":[{"name":"Enlighten Support","gemLevel":4,"corrupted":true,"chaosValue":900,"divineValue":4.5,"listingCount":9},{"name":"Enlighten Support","gemLevel":1,"chaosValue":60,"divineValue":0.3,"listingCount":40},
                      {"name":"Arc","gemLevel":20,"gemQuality":20,"chaosValue":10,"divineValue":0.05,"listingCount":40}]}
            """)!, At);
        book.Add(new("UniqueArmour", MarketKind.Unique), JsonNode.Parse("""
            {"lines":[{"name":"Shavronne's Wrappings","baseType":"Occultist's Vestment","links":6,"chaosValue":199.8,"divineValue":1,"listingCount":9},{"name":"Shavronne's Wrappings","baseType":"Occultist's Vestment","chaosValue":19,"divineValue":0.1,"listingCount":3},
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
        Assert.Equal("~19 c", GroundValuer.Text(GroundValuer.Value(Label("Shavronne's Wrappings", "", unique: true, under: "Occultist's Vestment"), book, All), book, All, At));
        Assert.Equal(NoPrice.Hidden, GroundValuer.Value(Label("Yriel's Fostering", "", unique: true, under: "Exquisite Leather"), book, All).Reason);
        Assert.Equal(NoPrice.Hidden, GroundValuer.Value(Label("Chaos Orb", "StackableCurrency", prefixes: ["QualityItem"]), book, All).Reason);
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
