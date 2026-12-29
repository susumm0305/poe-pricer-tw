using System.Collections.Concurrent;
using System.Globalization;
using System.Text.RegularExpressions;
using OpenCvSharp;
using PoeTw.Core.Desecration;

namespace PoeTw.Replay;

// 詞綴表的辨識回歸：表內每一條詞綴，數值取下限、中間、上限，和同一種底材、同為前綴或同為後綴的另外兩條一起放進面板。
//   Run     文字都讀對：真正的階級一定要在候選之內，所以只剩一個候選時一定是對的。
//   Damaged 有一行沒讀好（漏掉、認不出、少一位數）：沒把握的可以不顯示，但不能顯示錯的單一階級。
// 資料更新發佈前與單元測試共用。
public static class ModCheck
{
    public enum Damage { Lost, Garbled, Digit }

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

    // 面板上的文字行，位置與比例和真實截圖相同：選項中心離按鈕 .428、.278、.126（占標題到按鈕的 30.1 個字高），行距 1.5。
    public static (List<TextRow> Rows, Rect Title, Rect Confirm) Panel(IEnumerable<string?[]> options, bool chinese, double em = 24)
    {
        const double top = 100;
        var rows = new List<TextRow>();
        double span = 30.1 * em;
        void Add(string text, double centre, double height) => rows.Add(new(text, 800 - text.Length * height * (chinese ? .45 : .28), centre - height / 2, text.Length * height * (chinese ? .9 : .56), height));
        Rect Box(double centre, double height) => new(700, (int)Math.Round(centre - height / 2), 200, (int)Math.Round(height));
        double big = em * (chinese ? 1.9 : 1.25), frame = chinese ? 1.4 : 1.2;
        Add(chinese ? "靈魂之井" : "The Well of Souls", top, big);
        foreach (var (lines, place) in options.Zip(new[] { .428, .278, .126 }))
            for (int i = 0; i < lines.Length; i++)
                if (lines[i] is { } text)
                    Add(text, top + span * (1 - place) + (i - (lines.Length - 1) / 2.0) * em * 1.5, em);
        Add(chinese ? "確認" : "Confirm", top + span, em);
        return (rows, Box(top, big * frame), Box(top + span, em * frame));
    }

    public static Outcome Run(ModTable table, bool chinese) => Each(table, chinese, [0, .5, 1], null);

    public static Outcome Damaged(ModTable table, bool chinese, Damage damage, int seed = 0) => Each(table, chinese, [.2, .5, .8], damage, seed);

    private static Outcome Each(ModTable table, bool chinese, double[] values, Damage? damage, int seed = 0)
    {
        var index = new ModIndex(table, chinese);
        var byProfile = Enumerable.Range(0, table.Profiles.Length).Select(p => table.Entries.Where(e => e.Tiers.ContainsKey(p)).ToArray()).ToArray();
        var wrong = new ConcurrentBag<string>();
        int single = 0, all = 0;
        Parallel.For(0, table.Entries.Length, i =>
        {
            var random = new Random(i + seed * 7919);
            var entry = table.Entries[i];
            foreach (double at in values)
            {
                int profile = entry.Tiers.Keys.ElementAt(random.Next(entry.Tiers.Count));
                var same = byProfile[profile].Where(e => e.Type == entry.Type).ToArray();
                ModEntry[] three = [entry, .. Enumerable.Range(0, 2).Select(_ => same[random.Next(same.Length)])];
                string?[][] texts = [.. three.Select((e, k) => e.Parts.Select(p => p.In(chinese)[0]).Select(f => (string?)Shown(f, k == 0 ? at : random.NextDouble())).ToArray())];
                string? changed = null;
                if (damage is { } kind)
                {
                    int line = random.Next(texts[0].Length);
                    string text = texts[0][line]!;
                    if (kind == Damage.Digit)
                    {
                        if (Regex.Match(text, @"\d{2,}") is not { Success: true } number)
                            continue;
                        texts[0][line] = changed = text.Remove(number.Index + random.Next(number.Length), 1);
                    }
                    else if (kind == Damage.Garbled)
                    {
                        // 遮住三個字：滑鼠游標或說明視窗的邊緣。
                        int from = random.Next(Math.Max(1, text.Length - 3));
                        texts[0][line] = text.Remove(from, Math.Min(3, text.Length - from)).Insert(from, chinese ? "口" : "q");
                    }
                    else
                        texts[0][line] = null;
                }
                var (rows, title, confirm) = Panel(texts, chinese);
                // 少一位數由「同一行讀兩次」發現；這裡直接當成兩次不同。
                var result = RevealReader.Judge(rows, index, title, confirm, out var veto, changed is null ? null : (row, _) => row.Text != changed && !row.Text.Contains(changed));
                string said = string.Join(" | ", texts.Select(t => string.Join(" / ", t.Select(x => x ?? "（漏讀）"))));
                if (damage is not null)
                {
                    foreach (var g in result?.Groups ?? [])
                    {
                        Interlocked.Increment(ref all);
                        if (!g.Clear || !result!.Shared || g.Candidates is not [{ Tiers: [var tier] } only])
                            continue;
                        Interlocked.Increment(ref single);
                        int k = Enumerable.Range(0, 3).FirstOrDefault(k => only.Ids.Contains(three[k].Id), -1);
                        if (k < 0 || three[k].Tiers[profile] != tier)
                            wrong.Add($"{damage} 顯示 T{tier}（{table.Profiles[profile].Category}，{string.Join(" / ", g.Rows.Select(r => r.Text))}）：{said}");
                    }
                    continue;
                }
                if (result is null || result.Groups.Length != 3)
                {
                    wrong.Add($"{entry.Id} 讀不出面板（{veto}）：{said}");
                    continue;
                }
                for (int k = 0; k < 3; k++)
                {
                    var g = result.Groups[k];
                    var tiers = g.Candidates.SelectMany(c => c.Tiers).Distinct().ToArray();
                    Interlocked.Increment(ref all);
                    if (tiers.Length == 1)
                        Interlocked.Increment(ref single);
                    if (!g.Clear || !tiers.Contains(three[k].Tiers[profile]) || !g.Candidates.Any(c => c.Ids.Contains(three[k].Id)))
                        wrong.Add($"{three[k].Id}（{table.Profiles[profile].Category}）應為 T{three[k].Tiers[profile]}，得到 {string.Join('／', tiers)}{(g.Clear ? "" : "（未確認）")}：{said}");
                }
            }
        });
        return new(all, single, [.. wrong]);
    }
}
