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

    // 按住 Alt（快速鍵 Alt+F 就會按到）或開啟選項時，繁中客戶端的物品名稱是英文。
    [Fact]
    public void EnglishItemNamesAreKnownInTheChineseClient()
    {
        var book = new PriceBook("Test");
        book.AddExchange(System.Text.Json.Nodes.JsonNode.Parse("""{"core":{"primary":"exalted","rates":{"divine":0.005}},"items":[{"id":"a","name":"Orb of Annulment"},{"id":"b","name":"Chaos Orb"}],"lines":[{"id":"a","primaryValue":50},{"id":"b","primaryValue":7}]}""")!, "Currency");
        Assert.Equal("Orb of Annulment", book.Match("Orb of Annulment", GameLanguage.Chinese)?.Name);
        Assert.Null(book.Match("Orb of Something", GameLanguage.Chinese));
        CatalogItem Omen(string name) => new(name, name, null, "omen", "", 1, 1, "", "", null);
        Assert.Equal("Omen of Whittling", TitleReader.Match(["堆疊數量: 1 / 10", "Omen of Whittling"], [Omen("Omen of Whittling"), Omen("Omen of Light")], GameLanguage.Chinese)?.Item.NameEn);
        Assert.Equal("獵首！", Labels.Fixed("Unique Belt", GameLanguage.Chinese));
    }

    // 倉庫換了外觀（商城裝飾）：背景不同，但格子的位置不變。每個頁籤換上雜亂背景仍要認對，沒有格子就不能認。
    [Fact]
    public void ADecoratedStashIsKnownByItsSlots()
    {
        string ui = Path.Combine(Root, "data", "ui");
        var stash = new StashTabReader(ui);
        var layout = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine(ui, "stash-tabs.json")))!.AsObject();
        System.Text.Json.Nodes.JsonNode Of(System.Text.Json.Nodes.JsonNode n, string name) => n.AsObject().First(p => p.Key.Equals(name, StringComparison.OrdinalIgnoreCase)).Value!;
        var random = new Random(1);
        foreach (var tab in Of(layout, "tabs").AsArray())
        {
            using var art = OpenCvSharp.Cv2.ImRead(Path.Combine(ui, (string)Of(tab!, "template")!));
            using var coarse = new OpenCvSharp.Mat(art.Rows / 6, art.Cols / 6, OpenCvSharp.MatType.CV_8UC3);
            var noise = new byte[coarse.Rows * coarse.Cols * 3];
            random.NextBytes(noise);
            System.Runtime.InteropServices.Marshal.Copy(noise, 0, coarse.Data, noise.Length);
            using var other = new OpenCvSharp.Mat();
            OpenCvSharp.Cv2.Resize(coarse, other, art.Size(), 0, 0, OpenCvSharp.InterpolationFlags.Cubic);
            using var picture = new OpenCvSharp.Mat(1440, 2560, OpenCvSharp.MatType.CV_8UC3, OpenCvSharp.Scalar.All(40));
            using var place = new OpenCvSharp.Mat(picture, new OpenCvSharp.Rect(40, 240, art.Width, art.Height));
            other.CopyTo(place);
            Assert.Null(stash.Locate(picture));
            foreach (var s in Of(tab!, "slots").AsArray())
            {
                double x = (double)Of(s!, "x")! - 40, y = (double)Of(s!, "y")! - 240;
                int w = (int)Of(s!, "w")! + 16, h = (int)Of(s!, "h")! + 16;
                var slot = new OpenCvSharp.Rect((int)(x - w / 2.0), (int)(y - h / 2.0), w, h) & new OpenCvSharp.Rect(0, 0, art.Width, art.Height);
                using var from = new OpenCvSharp.Mat(art, slot);
                using var to = new OpenCvSharp.Mat(place, slot);
                from.CopyTo(to);
            }
            Assert.Equal((string)Of(tab!, "kind")!, stash.Locate(picture)?.Kind);
        }
    }

    private static readonly string Root = Folder(AppContext.BaseDirectory);
    private static string Folder(string from) => File.Exists(Path.Combine(from, "Poe2Pricer.sln")) ? from : Folder(Path.GetDirectoryName(from)!);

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
