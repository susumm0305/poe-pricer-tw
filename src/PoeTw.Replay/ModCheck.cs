using System.Collections.Concurrent;
using System.Globalization;
using System.Text.RegularExpressions;
using PoeTw.Core.Desecration;

namespace PoeTw.Replay;

// 詞綴表的辨識回歸：表內每一條詞綴，數值取下限、中間、上限，和同一種底材的另外兩條一起放進面板；
// 真正的階級一定要在候選之內，所以只剩一個候選時一定是對的。資料更新發佈前與單元測試共用。
public static class ModCheck
{
    public sealed record Outcome(int Options, int Single, IReadOnlyList<string> Wrong);

    // 模板填入數值之後畫面上的樣子。at：0 下限、1 上限。
    public static string Shown(ModForm form, double at)
    {
        int n = 0;
        return Regex.Replace(form.Text.Replace("\n", " "), "#", _ =>
        {
            var (low, high) = form.Ranges![n++];
            double value = low + (high - low) * at;
            return (low % 1 == 0 && high % 1 == 0 ? Math.Round(value) : Math.Round(value, 2)).ToString(CultureInfo.InvariantCulture);
        });
    }

    // 面板上的文字行，比例與真實截圖相同。
    public static List<TextRow> Panel(IEnumerable<string[]> options, bool chinese, double em = 24)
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

    public static Outcome Run(ModTable table, bool chinese)
    {
        var index = new ModIndex(table, chinese);
        var byProfile = Enumerable.Range(0, table.Profiles.Length).Select(p => table.Entries.Where(e => e.Tiers.ContainsKey(p)).ToArray()).ToArray();
        var wrong = new ConcurrentBag<string>();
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
        return new(all, single, [.. wrong]);
    }
}
