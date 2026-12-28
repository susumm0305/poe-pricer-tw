using Poe2Pricer.Core;
using Poe2Pricer.Core.Market;
using Poe2Pricer.Core.Tablets;
using Poe2Pricer.Core.Waystones;

namespace PoeTw.WinTests;

// 繁中客戶端的換界石、碑牌說明視窗與倉庫搜尋文字。文字來自官方資料，排版為依英文版推定，實機仍待驗證。
public class PanelTests
{
    private static string Zh(WaystoneMod mod, int value) => mod.Zh!.Replace("#", value.ToString());

    [Fact]
    public void EveryChineseWaystoneLineNamesItsMod()
    {
        foreach (var mod in WaystoneMods.All)
        {
            Assert.NotNull(mod.Zh);
            var found = WaystoneMods.Match(Zh(mod, mod.Max ?? 1));
            Assert.Equal(mod.Text, found?.Mod.Text);
            if (mod.HasValue)
                Assert.Equal(mod.Max, Math.Abs(WaystoneMods.ValueOf(Zh(mod, mod.Max!.Value))!.Value));
        }
    }

    [Fact]
    public void EveryChineseTabletLineNamesItsMod()
    {
        foreach (var kind in TabletMods.Kinds)
        {
            Assert.Equal(kind, TabletMods.KindOf(kind.Zh!));
            foreach (var mod in TabletMods.For(kind))
                Assert.Equal(mod.Text, TabletMods.Match(mod.Zh!.Replace("#", (mod.Max ?? 1).ToString()), kind)?.Mod.Text);
        }
    }

    [Fact]
    public void AChineseWaystoneTooltipIsRead()
    {
        var a = WaystoneMods.All.First(m => m.Stat == "map_monsters_life_+%_final" || m.Text == "#% more Monster Life");
        var b = WaystoneMods.All.First(m => m.Text == "#% increased Monster Damage");
        var reading = WaystoneTooltip.Parse(["怨恨之界", "換界石（階級 15）", "怪物等級：79", "可用的復活數: 2", "物品稀有度: +19%", "怪物稀有度：+23％", "怪群大小: +11%", "換界石掉落機率: +105%", Zh(a, 30), Zh(b, 21), "已污染", "可用於地圖裝置以進入地圖。每個換界石只能被使用一次。"])!;
        Assert.Equal((15, 2, 19, 23, 11, 105), (reading.Tier, reading.Revives, reading.ItemRarity, reading.MonsterRarity, reading.PackSize, reading.DropChance));
        Assert.Null(reading.Effectiveness);
        Assert.Equal([(a.Text, 30), (b.Text, 21)], reading.Mods.Select(m => (m.Mod.Text, m.Value ?? 0)));
        Assert.True(reading is { Corrupted: true, Ended: true, Unidentified: false, Name: "怨恨之界" });
        Assert.Empty(reading.Unread);
        Assert.True(WaystoneTooltip.Parse(["換界石（階級 3）", "未鑑定"])!.Unidentified);
        Assert.Null(WaystoneTooltip.Parse(["神聖石", "堆疊數量: 3/10"]));
    }

    [Fact]
    public void AChineseTabletTooltipIsRead()
    {
        var kind = TabletMods.KindNamed("Overseer Tablet")!;
        var mod = TabletMods.For(kind).First(m => m.Text == "#% increased Pack Size in Map");
        var reading = TabletTooltip.Parse(["幽影石板", "總督碑牌", "強化地圖的頭目", "剩餘10次使用", mod.Zh!.Replace("#", "7"), "可以使用於個人的地圖裝置來增加地圖的詞綴。"])!;
        Assert.Equal((kind, 10, true), (reading.Kind, reading.Uses, reading.Ended));
        Assert.Equal([(mod.Text, 7)], reading.Mods.Select(m => (m.Mod.Text, m.Value ?? 0)));
        Assert.Empty(reading.Unread);
    }

    [Fact]
    public void TheChineseSearchTextFindsOnlyWhatTheProfileAsks()
    {
        var mod = WaystoneMods.All.First(m => m.Text == "#% increased Monster Damage");
        var profile = new WaystoneProfile { TierMin = 15, RevivesMin = 1, ItemRarity = 20, Corrupted = CorruptedChoice.No };
        string search = SearchRegex.Build(profile, GameLanguage.Chinese);
        Assert.True(search.Length <= SearchRegex.Limit, search);
        string[] Item(int tier, int rarity, bool corrupted) =>
            ["怨恨之界", $"換界石（階級 {tier}）", "可用的復活數: 2", $"物品稀有度: +{rarity}%", "怪物稀有度: +90%", Zh(mod, 21), .. corrupted ? new[] { "已汙染" } : []];
        Assert.True(SearchRegex.Holds(search, Item(15, 25, false)), search);
        Assert.False(SearchRegex.Holds(search, Item(14, 25, false)), search);
        Assert.False(SearchRegex.Holds(search, Item(15, 19, false)), search);
        Assert.False(SearchRegex.Holds(search, Item(15, 25, true)), search);
        foreach (var m in WaystoneMods.All)
        {
            string pattern = "\"" + SearchRegex.ModPattern(m.Zh!, m.Max, null, SearchRegex.PoolZh) + "\"";
            Assert.Equal([m.Text], WaystoneMods.All.Where(o => SearchRegex.Holds(pattern, [Zh(o, o.Max ?? 1)])).Select(o => o.Text));
        }
    }

    [Fact]
    public void RumoursAndRunesAreNamedInChinese()
    {
        Assert.Equal(RumourTexts.All.Select(r => r.Text).Order(), PanelTexts.Rumours.Select(r => r.English).Order());
        Assert.Equal("有點可疑……", RumourTexts.Shown(GameLanguage.Chinese, "Somethin' fishy...")?.Rumour);
        Assert.Equal("火焰符文", PanelTexts.Rune("Fire")?.Name);
    }
}
