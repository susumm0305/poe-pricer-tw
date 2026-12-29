using System.IO.Compression;
using System.Text.Json.Nodes;
using PoeTw.Core.Desecration;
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

    // 模板填入數值之後畫面上的樣子。at：0 下限、1 上限、.5 中間。
    private static string Shown(ModForm form, double at)
    {
        int n = 0;
        return System.Text.RegularExpressions.Regex.Replace(form.Text.Replace("\n", " "), "#", _ =>
        {
            var (low, high) = form.Ranges![n++];
            double value = low + (high - low) * at;
            return (low % 1 == 0 && high % 1 == 0 ? Math.Round(value) : Math.Round(value, 2)).ToString(System.Globalization.CultureInfo.InvariantCulture);
        });
    }

    private static List<TextRow> Panel(IEnumerable<string[]> options, bool chinese, double em = 24)
    {
        var rows = new List<TextRow>();
        double y = 700;
        void Add(string text, double height) => rows.Add(new(text, 800 - text.Length * height * (chinese ? .45 : .28), y, text.Length * height * (chinese ? .9 : .56), height));
        Add(chinese ? "靈魂之井" : "The Well of Souls", em * 1.9);
        y += em * 14;
        foreach (var option in options)
        {
            foreach (var text in option)
            {
                Add(text, em);
                y += em * 1.5;
            }
            y += em * 1.2;
        }
        Add(chinese ? "確認" : "Confirm", em);
        return rows;
    }

    // 資料表的每一條詞綴，數值取下限、中間、上限，和同一種底材的另外兩條一起放進面板：
    // 真正的階級一定在候選之內；只顯示一個階級時一定是對的。
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void EveryModifierKeepsItsTrueTier(bool chinese)
    {
        var table = Official.Value;
        var index = new ModIndex(table, chinese);
        var byProfile = Enumerable.Range(0, table.Profiles.Length).Select(p => table.Entries.Where(e => e.Tiers.ContainsKey(p)).ToArray()).ToArray();
        var wrong = new System.Collections.Concurrent.ConcurrentBag<string>();
        int single = 0, all = 0;
        Parallel.For(0, table.Entries.Length, i =>
        {
            var random = new Random(i);
            var entry = table.Entries[i];
            foreach (double at in new[] { 0, .5, 1 })
            {
                int profile = entry.Tiers.Keys.ElementAt(random.Next(entry.Tiers.Count));
                ModEntry[] three = [entry, .. Enumerable.Range(0, 2).Select(_ => byProfile[profile][random.Next(byProfile[profile].Length)])];
                string[][] texts = [.. three.Select((e, k) => e.Parts.Select(p => p.In(chinese)[0]).Select(f => Shown(f, k == 0 ? at : random.NextDouble())).ToArray())];
                var result = RevealMatcher.Match(Panel(texts, chinese), index, out var veto);
                if (result is null || result.Groups.Length != 3)
                {
                    wrong.Add($"{entry.Id} 讀不出面板（{veto}）：{string.Join(" | ", texts.Select(t => string.Join(" / ", t)))}");
                    continue;
                }
                for (int k = 0; k < 3; k++)
                {
                    var tiers = result.Groups[k].Candidates.SelectMany(c => c.Tiers).Distinct().ToArray();
                    Interlocked.Increment(ref all);
                    if (tiers.Length == 1)
                        Interlocked.Increment(ref single);
                    if (!tiers.Contains(three[k].Tiers[profile]) || !result.Groups[k].Candidates.Any(c => c.Ids.Contains(three[k].Id)))
                        wrong.Add($"{three[k].Id}（{table.Profiles[profile].Category}）應為 T{three[k].Tiers[profile]}，得到 {string.Join('／', tiers)}：{string.Join(" / ", texts[k])}");
                }
            }
        });
        Assert.True(wrong.IsEmpty, $"{wrong.Count} 項不對\n" + string.Join("\n", wrong.Take(12)));
        Assert.True(single > all * .6, $"單一階級 {single}/{all}");
    }
}
