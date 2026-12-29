// 移植自 ExileAppraiser（MIT，Hsiung-Shao）poe2/src/desecration/ocr-match.ts @ 514a640。見 THIRD_PARTY_NOTICES.md。
// 沒有移植「最近查價的物品當作底材」：那不一定是正在褻瀆的裝備。
namespace PoeTw.Core.Desecration;

// 一個選項可能是的詞綴。Tiers：在可能的底材上的階級（由高到低，不重複）。
// Rows：每一行文字對應的詞綴行與採用的寫法，與選項中命中的行同序。
public sealed record RevealCandidate(int[] Tiers, ModPool Pool, string[] Gods, (ModPart Part, ModForm Form)[] Rows, bool Fuzzy, List<string> Ids);

// 一個選項。Partial：有對不上的行；NumberMissing：有一行漏了數字；
// Shifted：不在面板固定的位置上，表示有一整行沒讀到（剩下的字可能剛好是另一條詞綴）；
// Unsure：同一行讀兩次的數字不同（例如 261 讀成 26），不知道哪一次才對。
public sealed record RevealGroup(ModRow[] Rows, RevealCandidate[] Candidates, bool Partial, bool NumberMissing, bool Shifted = false, bool Unsure = false)
{
    // 這個選項完整而且正確地讀出來了；只有這樣的選項可以用來推定底材。
    public bool Clear => this is { Partial: false, NumberMissing: false, Shifted: false, Unsure: false } && Covers.Any(c => !c.Fuzzy);
    internal List<RevealMatcher.Cover> Covers { get; init; } = [];
    public double Centre => (Rows[0].Top(Rows[0].LineHeight) + Rows[^1].End(Rows[^1].LineHeight)) / 2;
    public (double X, double Y, double Right, double Bottom) Box => TextRow.Union(Rows);
}

// Profiles：三個選項都骰得出來的底材種類；Shared：是交集（否則沒有共同底材，列出全部可能）。
public sealed record RevealResult(RevealGroup[] Groups, int[] Profiles, bool Shared, int Anchors);

public static class RevealMatcher
{
    internal sealed record Cover(ModEntry Entry, (ModPart Part, ModForm Form)[] Rows, bool Fuzzy);

    private sealed class Segment(List<ModRow> rows, List<Cover> covers, bool partial, bool bridge = false)
    {
        public List<ModRow> Rows { get; } = rows;
        public List<Cover> Covers { get; } = covers;
        public bool Partial { get; set; } = partial;
        public bool Bridge { get; } = bridge;
        public (double X, double Y, double Right, double Bottom) Box => TextRow.Union(Rows);
    }

    // 中間沒認出的選項：行高與其他選項相近才算。
    private const double BridgeHeight = 1.3;

    // rows：畫面上的文字行。沒有面板時回傳 null；veto：看起來像、但判定為說明視窗的原因。
    public static RevealResult? Match(IEnumerable<TextRow> rows, ModIndex index, out PanelVeto? veto, bool intersect = true)
    {
        var lines = Prepare(rows, index);
        var segments = new List<Segment>();
        foreach (var g in GroupLines(lines))
            if (Split(g) is not { } parts)
                segments.Add(new(g, [], true));
            else
                segments.AddRange(parts.Select(p => new Segment([.. p.Rows], p.Covers, false)));
        var free = lines.Where(l => l.Match is null).ToList();
        if (Select(Bridge(segments, free), free, index.Chinese, out veto) is not { } panel)
            return null;

        // 對不上的行貼到最近的選項，顯示原文並標成不完整。
        double height = PanelShape.LineHeight(panel.Where(s => !s.Bridge).SelectMany(s => s.Rows));
        var inside = panel.SelectMany(s => s.Rows).ToHashSet(ReferenceEqualityComparer.Instance);
        // 標題與按鈕不是選項的文字（上游沒有排除；字高估得偏大時按鈕會被貼到第三個選項）。
        foreach (var row in free.Where(l => !inside.Contains(l) && !PanelShape.IsFixed(l.Text, index.Chinese)))
        {
            Segment? nearest = null;
            double closest = double.PositiveInfinity;
            foreach (var s in panel)
            {
                if (Math.Abs(row.CentreX - TextRow.Median(s.Rows.Select(l => l.CentreX))) > PanelShape.Align * height)
                    continue;
                foreach (var l in s.Rows)
                    if (Math.Abs(l.CentreY - row.CentreY) is var d && d <= PanelShape.GroupGap * height && d < closest)
                        (closest, nearest) = (d, s);
            }
            if (nearest is null)
                continue;
            nearest.Rows.Add(row);
            nearest.Partial = true;
        }

        // 三個選項屬於同一件裝備：每個選項都骰得出來的底材。
        var all = Enumerable.Range(0, index.Table.Profiles.Length).ToArray();
        int[] shared = [];
        if (intersect && panel.Where(s => s.Covers.Count > 0).Select(s => s.Covers.SelectMany(c => c.Entry.Tiers.Keys).ToHashSet()).ToArray() is { Length: > 0 } each)
            shared = [.. each[0].Where(p => each.All(e => e.Contains(p))).Order()];
        var profiles = shared.Length > 0 ? shared : all;
        return new([.. panel.Select(s =>
        {
            var sorted = s.Rows.OrderBy(r => r.CentreY).ToArray();
            return new RevealGroup(sorted, Candidates(s.Covers, profiles), s.Partial, sorted.Any(r => r.Match?.NumberMissing == true)) { Covers = s.Covers };
        })], profiles, shared.Length > 0, PanelShape.Anchors([.. panel.Where(s => !s.Bridge).SelectMany(s => s.Rows)], free, index.Chinese));
    }

    // 檢查過每個選項之後重新推定底材：沒讀好的選項會指向錯的底材，讓其他選項的階級看起來只剩一個（上游沒有處理）。
    // 褻瀆時就決定了是前綴還是後綴，所以三個選項也同為前綴或同為後綴（真實畫面 9 個面板、27 個選項全部如此）。
    // 讀好的選項之間沒有共同的底材與前後綴時，一定有哪裡讀錯了：Shared 為 false，階級都只能算推定。
    // heights：由物品圖推斷的格數（ItemSlot）；和文字矛盾時不採用。
    public static RevealResult Narrow(RevealResult result, ModIndex index, int[]? heights = null)
    {
        var each = result.Groups.Where(g => g.Clear).Select(g => g.Covers.SelectMany(c => c.Entry.Tiers.Keys.Select(p => (Profile: p, c.Entry.Type))).ToHashSet()).ToArray();
        HashSet<(int Profile, string Type)> shared = each.Length == 0 ? [] : [.. each[0].Where(p => each.All(e => e.Contains(p)))];
        if (heights is not null && shared.Where(s => index.Table.Profiles[s.Profile].Heights is not { Length: > 0 } h || h.Intersect(heights).Any()).ToHashSet() is { Count: > 0 } sized)
            shared = sized;
        int[] profiles = shared.Count > 0 ? [.. shared.Select(s => s.Profile).Distinct().Order()] : [.. Enumerable.Range(0, index.Table.Profiles.Length)];
        return result with { Groups = [.. result.Groups.Select(g => g with { Candidates = Candidates(g.Covers, profiles, shared.Count > 0 ? shared.Contains : null) })], Profiles = profiles, Shared = shared.Count > 0 };
    }

    // 逐行比對；自己對不上、與下一行接起來正好是一條詞綴的，是面板太窄造成的折行。
    private static List<ModRow> Prepare(IEnumerable<TextRow> rows, ModIndex index)
    {
        var sorted = rows.Where(r => ModText.Speaks(r.Text, index.Chinese)).OrderBy(r => r.CentreY).ThenBy(r => r.X).Select(r => new ModRow(r.Text, r.X, r.Y, r.Width, r.Height, index.Match(r.Text))).ToArray();
        double height = TextRow.Median(sorted.Select(r => r.Height)) is > 0 and var h ? h : 1;
        bool Follows(ModRow above, ModRow below) => below.CentreY - above.CentreY <= PanelShape.GroupGap * height && Math.Abs(below.CentreX - above.CentreX) <= PanelShape.Align * height;
        var lines = new List<ModRow>();
        for (int i = 0; i < sorted.Length; i++)
        {
            var a = sorted[i];
            if (i + 1 < sorted.Length && sorted[i + 1] is var b && b.Match is not { Fuzzy: false } && !(a.Match is { Fuzzy: false } && b.Match is not null)
                && Follows(a, b)
                && index.Match(index.Chinese ? a.Text + b.Text : $"{a.Text} {b.Text}") is { Fuzzy: false } both)
            {
                var box = TextRow.Union([a, b]);
                lines.Add(new($"{a.Text} {b.Text}", box.X, box.Y, box.Right - box.X, box.Bottom - box.Y, both, 2));
                i++;
                continue;
            }
            if (i + 2 < sorted.Length && a.Match is null && sorted[i + 1] is { Match: null } second && sorted[i + 2] is { Match: null } third
                && Follows(a, second) && Follows(second, third) && index.Match(index.Chinese ? a.Text + second.Text + third.Text : $"{a.Text} {second.Text} {third.Text}") is { Fuzzy: false } all)
            {
                var box = TextRow.Union([a, second, third]);
                lines.Add(new($"{a.Text} {second.Text} {third.Text}", box.X, box.Y, box.Right - box.X, box.Bottom - box.Y, all, 3));
                i += 2;
                continue;
            }
            lines.Add(a);
        }
        return lines;
    }

    private static List<List<ModRow>> GroupLines(List<ModRow> lines)
    {
        var hits = lines.Where(l => l.Match is not null).OrderBy(l => l.CentreY).ToArray();
        double height = PanelShape.LineHeight(hits);
        var groups = new List<List<ModRow>>();
        foreach (var row in hits)
            if (groups.Count == 0 || row.Top(height) - groups[^1][^1].End(height) > PanelShape.GroupGap * height
                || Math.Abs(row.CentreX - TextRow.Median(groups[^1].Select(l => l.CentreX))) > PanelShape.Align * height)
                groups.Add([row]);
            else
                groups[^1].Add(row);
        return groups;
    }

    // 這幾行正好是某一條詞綴的全部行（順序不拘，數值在範圍內）的所有詞綴。
    private static List<Cover> Covers(IReadOnlyList<ModRow> rows)
    {
        var found = new List<Cover>();
        if (rows.Count == 0 || rows.Any(r => r.Match is null))
            return found;
        var seen = new HashSet<ModEntry>(ReferenceEqualityComparer.Instance);
        foreach (var hit in rows[0].Match!.Hits)
            foreach (var entry in hit.Skeleton.Refs.Select(r => r.Entry))
            {
                if (entry.Parts.Length != rows.Count || !seen.Add(entry))
                    continue;
                var used = new bool[entry.Parts.Length];
                var assigned = new (ModPart, ModForm)[rows.Count];
                bool fuzzy = false;
                bool Assign(int i)
                {
                    if (i == rows.Count)
                        return true;
                    for (int part = 0; part < used.Length; part++)
                    {
                        if (used[part] || rows[i].Match!.Fits(entry, part) is not { } fit)
                            continue;
                        bool before = fuzzy;
                        (used[part], assigned[i], fuzzy) = (true, (entry.Parts[part], fit.Form), fuzzy || fit.Fuzzy);
                        if (Assign(i + 1))
                            return true;
                        (used[part], fuzzy) = (false, before);
                    }
                    return false;
                }
                if (Assign(0))
                    found.Add(new(entry, assigned, fuzzy));
            }
        return found;
    }

    // 把連續的行切成最少的段，每一段都是一條詞綴；做不到時回傳 null。
    private static List<(List<ModRow> Rows, List<Cover> Covers)>? Split(List<ModRow> rows)
    {
        var best = new List<(List<ModRow>, List<Cover>)>?[rows.Count + 1];
        best[0] = [];
        for (int i = 1; i <= rows.Count; i++)
            for (int k = Math.Max(0, i - 3); k < i; k++)
            {
                if (best[k] is not { } before)
                    continue;
                var part = rows.GetRange(k, i - k);
                var covers = Covers(part);
                if (covers.Count > 0 && (best[i] is null || before.Count + 1 < best[i]!.Count))
                    best[i] = [.. before, (part, covers)];
            }
        return best[rows.Count];
    }

    // 夾在兩個選項之間、完全沒認出的行自成一個選項，面板才不會從中間斷開。
    private static List<Segment> Bridge(List<Segment> segments, List<ModRow> free)
    {
        if (free.Count == 0 || segments.Count == 0)
            return segments;
        double height = PanelShape.LineHeight(segments.SelectMany(s => s.Rows)), gap = PanelShape.GroupGap * height, align = PanelShape.Align * height;
        var all = new List<Segment>();
        var used = new HashSet<ModRow>(ReferenceEqualityComparer.Instance);
        for (int i = 0; i < segments.Count; i++)
        {
            all.Add(segments[i]);
            if (i + 1 == segments.Count)
                break;
            var (a, b) = (segments[i].Box, segments[i + 1].Box);
            double ax = (a.X + a.Right) / 2, bx = (b.X + b.Right) / 2;
            if (Math.Abs(ax - bx) > align)
                continue;
            var near = segments[i].Rows.Concat(segments[i + 1].Rows).ToArray();
            var between = free.Where(u => !used.Contains(u) && u.CentreY > a.Bottom && u.CentreY < b.Y && Math.Abs(u.CentreX - ax) <= align && Math.Abs(u.CentreX - bx) <= align
                && Math.Max(u.Height, height) / Math.Max(ModText.Epsilon, Math.Min(u.Height, height)) <= BridgeHeight + ModText.Epsilon && near.All(l => Math.Abs(l.CentreY - u.CentreY) > gap)).OrderBy(u => u.CentreY).ToArray();
            List<ModRow> current = [];
            foreach (var u in between)
            {
                if (current.Count > 0 && u.CentreY - current[^1].CentreY > gap)
                {
                    all.Add(new(current, [], true, true));
                    current = [];
                }
                current.Add(u);
                used.Add(u);
            }
            if (current.Count > 0)
                all.Add(new(current, [], true, true));
        }
        return all;
    }

    // 上下相連、對齊、間距合理的二到三個選項；排除說明視窗之後，取認得最多的一段。
    private static List<Segment>? Select(List<Segment> segments, List<ModRow> free, bool chinese, out PanelVeto? veto)
    {
        veto = null;
        if (segments.Count < 2)
            return null;
        double height = PanelShape.LineHeight(segments.Where(s => !s.Bridge).SelectMany(s => s.Rows));
        var runs = new List<List<Segment>> { new() { segments[0] } };
        for (int i = 1; i < segments.Count; i++)
        {
            var (a, b) = (segments[i - 1].Box, segments[i].Box);
            if (b.Y - a.Bottom <= PanelShape.PanelGap * height && Math.Abs((a.X + a.Right) / 2 - (b.X + b.Right) / 2) <= PanelShape.Align * height)
                runs[^1].Add(segments[i]);
            else
                runs.Add([segments[i]]);
        }
        double Score(List<Segment> run) => run.Sum(s => (s.Covers.Count > 0 ? 10 : 0) + s.Rows.Sum(r => r.Match is { Fuzzy: false } ? 2 : 1))
            + 5 * PanelShape.Anchors([.. run.Where(s => !s.Bridge).SelectMany(s => s.Rows)], free, chinese);
        bool Better(List<Segment> run, List<Segment>? than) => than is null || run.Count > than.Count || run.Count == than.Count && Score(run) > Score(than);
        PanelVeto? Veto(List<Segment> run, Func<IReadOnlyList<ModRow>, IReadOnlyList<TextRow>, bool, Func<IReadOnlyList<ModRow>, int>, PanelVeto?> check)
        {
            var owner = new Dictionary<ModRow, int>(ReferenceEqualityComparer.Instance);
            for (int i = 0; i < run.Count; i++)
                foreach (var r in run[i].Rows)
                    owner[r] = i;
            return check([.. run.SelectMany(s => s.Rows)], free, chinese, rows => rows.Select(r => owner[r]).Distinct().Count());
        }

        List<Segment>? best = null;
        foreach (var run in runs)
        {
            List<Segment> real = [.. run.Where(s => !s.Bridge)];
            if (real.Count >= 2 && Veto(real, PanelShape.Raw) is { } raw)
            {
                veto ??= raw;
                continue;
            }
            var from = run.Count > 3 && real.Count >= 2 ? real : run;
            if (from.Count < 2)
                continue;
            int size = Math.Min(3, from.Count);
            List<Segment>? window = null;
            for (int i = 0; i + size <= from.Count; i++)
                if (from.GetRange(i, size) is var w && w.Count(s => !s.Bridge) >= 2 && Better(w, window))
                    window = w;
            if (window is null)
                continue;
            if (Veto([.. window.Where(s => !s.Bridge)], PanelShape.Check) is { } reason)
            {
                veto ??= reason;
                continue;
            }
            if (Better(window, best))
                best = window;
        }
        if (best is not null)
            veto = null;
        return best;
    }

    // possible：這種底材上可能出現前綴或後綴；null：都可能。
    private static RevealCandidate[] Candidates(List<Cover> covers, int[] profiles, Func<(int Profile, string Type), bool>? possible = null)
    {
        var found = new List<(string Key, RevealCandidate Candidate)>();
        foreach (var c in covers)
        {
            int[] tiers = [.. profiles.Where(p => c.Entry.Tiers.ContainsKey(p) && possible?.Invoke((p, c.Entry.Type)) != false).Select(p => c.Entry.Tiers[p]).Distinct().Order()];
            if (tiers.Length == 0)
                continue; // 這些底材骰不出這條
            string key = $"{tiers[0]}-{tiers[^1]}|{c.Entry.Pool}|{string.Join('+', c.Entry.Gods)}|{string.Join(' ', c.Rows.Select(r => Average(r.Part.Chinese[0].Ranges)))}";
            int same = found.FindIndex(f => f.Key == key);
            if (same < 0)
                found.Add((key, new(tiers, c.Entry.Pool, c.Entry.Gods, c.Rows, c.Fuzzy, [c.Entry.Id])));
            else
            {
                var old = found[same].Candidate;
                old.Ids.Add(c.Entry.Id);
                found[same] = (key, old with { Fuzzy = old.Fuzzy && c.Fuzzy, Tiers = [.. old.Tiers.Union(tiers).Order()] });
            }
        }
        return [.. found.Select(f => f.Candidate).OrderBy(c => c.Tiers[0]).ThenBy(c => c.Pool switch { ModPool.Exclusive => 0, ModPool.Jewel => 1, _ => 2 })];
    }

    // 一行的範圍（多個數值取平均）：用來判斷兩個候選是不是同一件事。
    public static (double Low, double High)? Average((double Low, double High)[]? ranges) =>
        ranges is { Length: > 0 } ? (ranges.Sum(r => r.Low) / ranges.Length, ranges.Sum(r => r.High) / ranges.Length) : null;
}
