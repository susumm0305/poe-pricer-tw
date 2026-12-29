// 比對規則移植自 ExileAppraiser（MIT，Hsiung-Shao）poe2/src/desecration/ocr-match.ts @ 514a640。見 THIRD_PARTY_NOTICES.md。
using System.Text;
using System.Text.RegularExpressions;

namespace PoeTw.Core.Desecration;

// 骨架指向的詞綴行：同一個骨架可能屬於很多階級、很多底材。
public sealed record ModRef(ModEntry Entry, int Part, ModForm Form, double?[] Slots);
public sealed record ModSkeleton(string Text, List<ModRef> Refs);
public sealed record ModHit(ModSkeleton Skeleton, double Score, bool Fuzzy);

// 一行文字比對的結果。Hits：精確時一個；模糊時是分數最高的幾個。
public sealed record LineMatch(string Normalized, string Skeleton, double[] Numbers, ModHit[] Hits)
{
    public bool Fuzzy => Hits[0].Fuzzy;
    // 數值比每一個命中的模板都少：辨識漏掉了數字，不能用數值判斷階級。
    public bool NumberMissing => Hits.All(h => h.Skeleton.Refs.All(r => r.Slots.Length > Numbers.Length));

    // 這一行能不能是 entry 的第 part 行：有一種寫法相符，而且數值在範圍內。
    public (bool Fuzzy, ModForm Form)? Fits(ModEntry entry, int part)
    {
        foreach (var h in Hits)
            foreach (var r in h.Skeleton.Refs)
                if (ReferenceEquals(r.Entry, entry) && r.Part == part && InRange(r))
                    return (h.Fuzzy, r.Form);
        return null;
    }

    private bool InRange(ModRef r)
    {
        if (r.Form.Ranges is not { } ranges)
            return true;
        double[]? moving = Numbers.Length == r.Slots.Length ? [.. Numbers.Where((_, i) => r.Slots[i] is null)] : null;
        // 沒有數字可以比：反向寫法只有在下限為 0 時才可能出現。
        if (moving is null || moving.Length != ranges.Length)
            return !r.Form.Negate || ranges.All(x => x.Low <= ModText.Epsilon);
        return ranges.Zip(moving).All(p => (r.Form.Negate ? -p.Second : p.Second) is var v && v >= p.First.Low - ModText.Epsilon && v <= p.First.High + ModText.Epsilon);
    }
}

// 詞綴表的一種語言的索引。
public sealed partial class ModIndex
{
    private readonly Dictionary<string, ModSkeleton> exact = [];
    private readonly List<(Rune[] Text, ModSkeleton Skeleton)> all = [];
    private readonly Dictionary<string, ModHit[]?> fuzzy = [];
    private readonly Lock gate = new();
    private readonly bool fold;

    public ModTable Table { get; }
    public bool Chinese { get; }
    public int Count => exact.Count;

    public ModIndex(ModTable table, bool chinese, bool fold = true)
    {
        (Table, Chinese, this.fold) = (table, chinese, fold);
        foreach (var entry in table.Entries)
        {
            // 有一行沒有這個語言的文字：對不上畫面，整條不收。
            if (entry.Parts.Any(p => p.In(chinese)[0].Text.Trim().Length == 0))
                continue;
            for (int part = 0; part < entry.Parts.Length; part++)
                foreach (var form in entry.Parts[part].In(chinese))
                {
                    var (text, slots) = ModText.Template(form.Text, chinese, fold);
                    if (!exact.TryGetValue(text, out var skeleton))
                        all.Add((ModText.Runes(text), exact[text] = skeleton = new(text, [])));
                    if (!skeleton.Refs.Any(r => ReferenceEquals(r.Entry, entry) && r.Part == part && r.Form.Negate == form.Negate && r.Slots.SequenceEqual(slots) && Same(r.Form.Ranges, form.Ranges)))
                        skeleton.Refs.Add(new(entry, part, form, slots));
                }
        }
    }

    private static bool Same((double, double)[]? a, (double, double)[]? b) => a is null ? b is null : b is not null && a.SequenceEqual(b);

    public string Normalize(string text) => ModText.Normalize(text, Chinese, fold);

    // 行首只剩正負號，數字沒讀到（「+最大生命」）。
    [GeneratedRegex("^[+-](?!#)")]
    private static partial Regex Signed();

    public LineMatch? Match(string text)
    {
        string normalized = Normalize(text);
        if (!ModText.Speaks(normalized, Chinese))
            return null;
        var (skeleton, numbers) = ModText.Skeleton(normalized);
        if (exact.TryGetValue(skeleton, out var found))
            return new(normalized, skeleton, numbers, [new(found, 1, false)]);
        string wanted = Signed().Replace(skeleton, "#");
        if (wanted != skeleton && exact.TryGetValue(wanted, out found))
            return new(normalized, skeleton, numbers, [new(found, 1, true)]);
        ModHit[]? hits;
        lock (gate)
            if (!fuzzy.TryGetValue(wanted, out hits))
            {
                if (fuzzy.Count >= 2000)
                    fuzzy.Clear();
                fuzzy[wanted] = hits = Nearest(wanted);
            }
        return hits is null ? null : new(normalized, skeleton, numbers, hits);
    }

    // 相似度達到下限的模板中分數最高的（同分全收，依資料順序）。
    private ModHit[]? Nearest(string skeleton)
    {
        var text = ModText.Runes(skeleton);
        double best = 0;
        var hits = new List<ModHit>();
        foreach (var (other, target) in all)
        {
            if (!ModText.Comparable(text.Length, other.Length, Chinese))
                continue;
            double score = 1 - ModText.Distance(text, other) / (double)Math.Max(text.Length, other.Length);
            if (score < ModText.LeastSimilarity - ModText.Epsilon || score < best - ModText.Epsilon)
                continue;
            if (score > best + ModText.Epsilon)
            {
                best = score;
                hits.Clear();
            }
            hits.Add(new(target, score, true));
        }
        return hits.Count > 0 ? [.. hits] : null;
    }
}
