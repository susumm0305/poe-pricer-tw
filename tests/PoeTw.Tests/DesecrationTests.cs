using System.IO.Compression;
using System.Text.Json.Nodes;
using PoeTw.Core.Desecration;
using PoeTw.Replay;
using Xunit;

namespace PoeTw.Tests;

public class DesecrationTests
{
    private static string Root([System.Runtime.CompilerServices.CallerFilePath] string here = "") => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", ".."));

    private static JsonNode Gz(string name)
    {
        using var stream = new GZipStream(File.OpenRead(Path.Combine(Root(), "tests/fixtures/desecration", name)), CompressionMode.Decompress);
        return JsonNode.Parse(stream)!;
    }

    // 上游（ExileAppraiser 0.9.9）自己的測試與 600 個隨機面板，錄下每次呼叫的輸入與輸出；在同一份資料上結果要完全相同。
    private static readonly Lazy<(ModIndex Chinese, ModIndex English, JsonNode Calls)> Upstream = new(() =>
    {
        var table = ModTable.FromUpstream(Gz("upstream-tiers.json.gz"));
        return (new(table, true, fold: false), new(table, false, fold: false), Gz("upstream-calls.json.gz"));
    });

    [Fact]
    public void LinesAreMatchedAsUpstreamDoes()
    {
        var (chinese, english, calls) = Upstream.Value;
        var wrong = new List<string>();
        foreach (var call in calls["lines"]!.AsArray())
        {
            string text = (string)call!["text"]!;
            var match = ((string)call["lang"]! == "zh" ? chinese : english).Match(text);
            string mine = match is null ? "null" : $"{match.Normalized}|{match.Skeleton}|{string.Join(',', match.Numbers)}|{string.Join(';', match.Hits.Select(h => $"{h.Skeleton.Text} {h.Score:0.000000} {h.Fuzzy}"))}";
            string theirs = call["result"] is not { } r ? "null" : $"{r["norm"]}|{r["skeleton"]}|{string.Join(',', r["values"]!.AsArray().Select(v => (double)v!))}|{string.Join(';', r["hits"]!.AsArray().Select(h => $"{h!["s"]} {(double)h["score"]!:0.000000} {(bool)h["fuzzy"]!}"))}";
            if (mine != theirs)
                wrong.Add($"{text}\n  我：{mine}\n  上游：{theirs}");
        }
        Assert.True(wrong.Count == 0, $"{wrong.Count} 行不同\n" + string.Join("\n", wrong.Take(8)));
    }

    [Fact]
    public void PanelsAreReadAsUpstreamDoes()
    {
        var (chinese, english, calls) = Upstream.Value;
        var wrong = new List<string>();
        int found = 0;
        foreach (var call in calls["reveal"]!.AsArray())
        {
            var rows = call!["lines"]!.AsArray().Select(l => new TextRow((string)l!["text"]!, (double)l["x"]!, (double)l["y"]!, (double)l["w"]!, (double)l["h"]!)).ToArray();
            var result = RevealMatcher.Match(rows, (string)call["lang"]! == "zh" ? chinese : english, out var veto, (bool)call["intersect"]!);
            string mine = result is null ? $"none {veto}" : (result.Shared ? "shared" : "all") + "\n" + string.Join("\n", result.Groups.Select(g => $"{string.Join('/', g.Rows.Select(r => r.Text))} {g.Partial} {g.NumberMissing}: "
                + string.Join(" ; ", g.Candidates.Select(c => $"{c.Tiers[0]}-{c.Tiers[^1]} {c.Pool} {string.Join('+', c.Gods)} {string.Join(' ', c.Rows.Select(r => Shown(RevealMatcher.Average(r.Part.Chinese[0].Ranges))))} {c.Fuzzy} {string.Join(',', c.Ids)}"))));
            var their = call["result"]!;
            string theirs = !(bool)their["ok"]! ? $"none {Veto((string?)their["veto"])}" : ((string)their["source"]! == "intersection" ? "shared" : "all") + "\n" + string.Join("\n", their["groups"]!.AsArray().Select(g => $"{string.Join('/', g!["lines"]!.AsArray())} {(bool)g["partial"]!} {(bool)g["missing"]!}: "
                + string.Join(" ; ", g["candidates"]!.AsArray().Select(c => $"{c!["range"]![0]}-{c["range"]![1]} {Pool((string)c["pool"]!)} {string.Join('+', c["gods"]!.AsArray())} {string.Join(' ', c["ranges"]!.AsArray().Select(r => Shown(r is null ? null : ((double)r[0]!, (double)r[1]!))))} {(bool)c["fuzzy"]!} {string.Join(',', c["ids"]!.AsArray())}"))));
            found += result is null ? 0 : 1;
            if (mine != theirs)
                wrong.Add($"我：{mine}\n上游：{theirs}");
        }
        Assert.True(found > 300);
        Assert.True(wrong.Count == 0, $"{wrong.Count} 個面板不同\n" + string.Join("\n\n", wrong.Take(5)));

        static string Shown((double Low, double High)? r) => r is { } x ? $"[{x.Low:0.####},{x.High:0.####}]" : "null";
        static ModPool Pool(string s) => s switch { "normal" => ModPool.Normal, "desecration_exclusive" => ModPool.Exclusive, _ => ModPool.Jewel };
        static string Veto(string? kind) => kind switch { null => "", "tooltip-header" => nameof(PanelVeto.TooltipHeader), "keyword-line" => nameof(PanelVeto.KeywordLine), "too-many-groups" => nameof(PanelVeto.TooManyGroups), _ => nameof(PanelVeto.GroupTooTall) };
    }

    private static readonly Lazy<ModTable> Official = new(() => ModTable.Load(Path.Combine(Root(), "data", "tw", ModTable.FileName)));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void EveryModifierKeepsItsTrueTier(bool chinese)
    {
        var outcome = ModCheck.Run(Official.Value, chinese);
        Assert.True(outcome.Wrong.Count == 0, $"{outcome.Wrong.Count} 項不對\n" + string.Join("\n", outcome.Wrong.Take(12)));
        Assert.True(outcome.Single > outcome.Options * .6, $"單一階級 {outcome.Single}/{outcome.Options}");
    }

    // 有一行漏讀、認不出或少一位數：可以不顯示，但不能讓任何選項顯示錯的單一階級。
    [Theory]
    [InlineData(true, ModCheck.Damage.Lost)]
    [InlineData(true, ModCheck.Damage.Garbled)]
    [InlineData(true, ModCheck.Damage.Digit)]
    [InlineData(false, ModCheck.Damage.Lost)]
    [InlineData(false, ModCheck.Damage.Garbled)]
    [InlineData(false, ModCheck.Damage.Digit)]
    public void ABadlyReadLineNeverMakesAWrongTierLookCertain(bool chinese, ModCheck.Damage damage)
    {
        var outcome = ModCheck.Damaged(Official.Value, chinese, damage);
        Assert.True(outcome.Wrong.Count == 0, $"{outcome.Wrong.Count} 項不對\n" + string.Join("\n", outcome.Wrong.Take(12)));
        Assert.True(outcome.Single > outcome.Options * .3, $"單一階級 {outcome.Single}/{outcome.Options}");
    }

    // 傳奇物品自己的詞綴（第一次實機測試遇到的三個選項）：只有一個等級，顯示範圍與「傳奇專屬」，不寫階級。
    [Fact]
    public void ModifiersOfAUniqueItemShowTheirRangeWithoutATier()
    {
        string[][] options = [["+53精魂", "技能增加8%精魂保留效用"], ["增加43%你所賦予的不潔之力增益效果幅度", "你具有不潔之力"], ["增加10%敵人身上的元素異常狀態持續時間", "增加106%元素傷害"]];
        var (rows, title, confirm) = ModCheck.Panel(options, true);
        var result = RevealReader.Judge(rows, new ModIndex(Official.Value, true), title, confirm, out _)!;
        var words = new RevealText((key, with) => key == "RevealNow" ? $"（{with[0]}）" : key);
        Assert.Equal(["40–60（53）｜RevealUnique", "6–10%（8）", "28–56%（43）｜RevealUnique", "10–20%（10）｜RevealUnique", "100–160%（106）"],
            words.Tags(new(result, rows, null, 0, Official.Value, true), null).Select(t => t.Text));
        // 範圍是負數的詞綴，畫面上是減號。
        Assert.NotNull(new ModIndex(Official.Value, true).Match("你所詛咒的敵人-7%混沌抗性"));
    }

    // 褻瀆前就決定了是前綴還是後綴：前兩個選項只可能是前綴時，第三個也是前綴（實機測試遇到的頭盔）。
    [Fact]
    public void TheThreeOptionsShareTheirAffixType()
    {
        var (rows, title, confirm) = ModCheck.Panel([["增加24%能量護盾", "+19最大魔力"], ["+424命中值"], ["增加15%找到的物品稀有度"]], true);
        var result = RevealReader.Judge(rows, new ModIndex(Official.Value, true), title, confirm, out _)!;
        Assert.True(result.Shared);
        Assert.Equal(["LocalIncreasedEnergyShieldAndMana3", "IncreasedAccuracy8", "ItemFoundRarityIncreasePrefix2"], result.Groups.Select(g => Assert.Single(Assert.Single(g.Candidates).Ids)));
        Assert.Equal([4, 2, 2], result.Groups.Select(g => Assert.Single(g.Candidates[0].Tiers)));
    }

    // 物品圖的格數排除不可能的底材（實機測試遇到的頭盔）；和文字矛盾時不採用。
    [Fact]
    public void TheSizeOfTheItemNarrowsTheBase()
    {
        var index = new ModIndex(Official.Value, true);
        var (rows, title, confirm) = ModCheck.Panel([["增加17%能量護盾充能率"], ["+17點智慧"], ["+21%閃電抗性"]], true);
        int[] Tiers(int[]? heights) => RevealReader.Judge(rows, index, title, confirm, out _, heights: () => heights)!.Groups[0].Candidates.SelectMany(c => c.Tiers).ToArray();
        Assert.Equal([1, 3], Tiers(null));
        Assert.Equal([1], Tiers([2]));
        Assert.Equal([1, 3], Tiers([1])); // 沒有一格高的底材骰得出這三條
    }

    // 物品格的量測。畫的是簡單的色塊；門檻以全部官方物品圖驗證過（docs/tw/DESECRATION.md）。
    [Theory]
    [InlineData(2.8, false, 1.0, 3)]
    [InlineData(1.85, false, .8, 2)]
    [InlineData(3.85, false, 1.6, 4)]
    [InlineData(.85, false, 1.0, 1)]
    [InlineData(2.8, true, 1.0, 0)] // 紅底（不能裝備）：不判斷
    [InlineData(2.8, false, .5, 0)] // 畫面太小：不判斷
    public void TheItemIsMeasuredInItsSlot(double cells, bool red, double scale, int expected)
    {
        double span = 720 * scale, cell = span * .39 / 4, x = 400 * scale, title = 60 * scale, middle = title + .261 * span;
        using var picture = new OpenCvSharp.Mat((int)(850 * scale), (int)(800 * scale), OpenCvSharp.MatType.CV_8UC3, new OpenCvSharp.Scalar(16, 30, 18));
        void Fill(double wide, double tall, OpenCvSharp.Scalar colour) => OpenCvSharp.Cv2.Rectangle(picture, new OpenCvSharp.Rect((int)Math.Round(x - wide / 2), (int)Math.Round(middle - tall / 2), (int)Math.Round(wide), (int)Math.Round(tall)), colour, -1);
        Fill(cell * 2.16, cell * 4.16, new(20, 60, 50));
        Fill(cell * 2, cell * 4, red ? new(14, 14, 54) : new(56, 16, 18));
        Fill(cell * 1.2, cell * cells, new(60, 90, 110));
        var heights = ItemSlot.Heights(ItemSlot.Measure(picture, new(x, title), new(x, title + span)));
        Assert.Equal(expected == 0 ? null : [expected], heights);
    }
}
