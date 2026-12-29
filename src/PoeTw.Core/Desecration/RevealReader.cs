using System.Diagnostics;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using OpenCvSharp;
using PoeTw.Core.Ground;
using PoeTw.Core.Ocr;

namespace PoeTw.Core.Desecration;

// 一次讀取的結果。Region：放大重讀的範圍（沒有重讀時為 null）；Rows：面板範圍內的文字行（診斷用，不含聊天等其他文字）。
public sealed record Reveal(RevealResult Result, IReadOnlyList<TextRow> Rows, Rect? Region, double Milliseconds, ModTable Table, bool Chinese, double? ItemCells = null)
{
    // 診斷紀錄：資料版本、讀到的原文與正規化結果、面板位置、候選與數值範圍、沒有確認的原因（shown）。
    public JsonObject Report(string? problem, IReadOnlyList<RevealTag> shown)
    {
        JsonArray Box(double x, double y, double right, double bottom) => new((int)x, (int)y, (int)(right - x), (int)(bottom - y));
        return new()
        {
            ["dataPatch"] = Table.Patch, ["dataContent"] = Table.Content, ["problem"] = problem, ["language"] = Chinese ? "zh-Hant" : "en", ["milliseconds"] = Math.Round(Milliseconds, 1),
            ["region"] = Region is { } r ? Box(r.X, r.Y, r.Right, r.Bottom) : null, ["anchors"] = Result.Anchors, ["itemCells"] = ItemCells is { } cells ? Math.Round(cells, 2) : null,
            ["bases"] = Result.Shared ? new JsonArray([.. Result.Profiles.Select(p => Table.Profiles[p].Category).Distinct().Select(c => (JsonNode)c)]) : null,
            ["options"] = new JsonArray([.. Result.Groups.Select(g => (JsonNode)new JsonObject
            {
                ["box"] = Box(g.Box.X, g.Box.Y, g.Box.Right, g.Box.Bottom), ["partial"] = g.Partial, ["numberMissing"] = g.NumberMissing, ["shifted"] = g.Shifted, ["unsure"] = g.Unsure,
                ["rows"] = new JsonArray([.. g.Rows.Select(l => (JsonNode)new JsonObject { ["text"] = l.Text, ["normalized"] = l.Match?.Normalized, ["numbers"] = l.Match is { } m ? new JsonArray([.. m.Numbers.Select(n => (JsonNode)n)]) : null, ["similarity"] = l.Match is { } s ? Math.Round(s.Hits[0].Score, 3) : null })]),
                ["candidates"] = new JsonArray([.. g.Candidates.Select(c => (JsonNode)new JsonObject
                {
                    ["tiers"] = new JsonArray([.. c.Tiers.Select(t => (JsonNode)t)]), ["pool"] = c.Pool.ToString(), ["gods"] = string.Join('+', c.Gods), ["fuzzy"] = c.Fuzzy, ["mods"] = new JsonArray([.. c.Ids.Select(i => (JsonNode)i)]),
                    ["ranges"] = new JsonArray([.. c.Rows.Select(x => (JsonNode)string.Join(" ", (x.Form.Ranges ?? []).Select(v => $"{v.Low}-{v.High}")))]),
                })]),
            })]),
            ["shown"] = new JsonArray([.. shown.Select(t => (JsonNode)t.Text)]),
            ["read"] = new JsonArray([.. Rows.Select(l => (JsonNode)l.Text)]),
        };
    }
}

// 看起來有面板的標題或按鈕，卻沒有採用的原因（診斷用）。Rows 只有認得的詞綴與面板固定的字，其餘只計行數：
// 沒有確定是面板，附近的文字可能是聊天。
public sealed record RevealMiss(PanelVeto? Veto, IReadOnlyList<TextRow> Rows, int Unknown);

// 從畫面讀出靈魂之井的三個選項。輸入是地面標籤那一次辨識的全部文字行，所以平常不需要額外的擷取與辨識；
// 找到面板但有字沒讀清楚時，才把同一張畫面的面板區域放大再讀一次。
public sealed partial class RevealReader(LineDetector detector, TextRecognizer recognizer)
{
    private readonly Lock gate = new();
    private readonly Dictionary<bool, ModIndex> indexes = [];

    public RevealMiss? Missed { get; private set; }

    private ModIndex Index(ModTable table, bool chinese)
    {
        lock (gate)
            return indexes.TryGetValue(chinese, out var index) && ReferenceEquals(index.Table, table) ? index : indexes[chinese] = new(table, chinese);
    }

    // table：需要時才載入；不是這個面板就不會用到。
    public Reveal? Read(Mat bgr, IReadOnlyList<GroundText> texts, bool chinese, Func<ModTable?> table)
    {
        Missed = null;
        long started = Stopwatch.GetTimestamp();
        var (title, confirm) = Fixed(texts.Select(t => (t.Text, t.Box)), chinese);
        if (title is null && confirm is null || table() is not { } mods)
            return null;
        IReadOnlyList<TextRow> Inside(List<TextRow> all)
        {
            // 面板的中央那一欄：面板不透明，那裡不會有其他文字。
            var area = Around(title, confirm, bgr.Size(), chinese);
            var a = title ?? confirm!.Value;
            return [.. all.Where(r => Math.Abs(r.CentreX - a.X - a.Width / 2.0) < 6 * Em(a, title is not null, chinese) && r.CentreY > area.Y && r.CentreY < area.Bottom)];
        }

        var index = Index(mods, chinese);
        var rows = Rows(texts.Select(t => (t.Text, t.Box)), LabelHeight(chinese));
        // 標題與按鈕都在時，物品格的位置就確定了。
        var cells = new Lazy<double?>(() => title is { } t && confirm is { } c && Paired(t, c, chinese) ? ItemSlot.Measure(bgr, new(t.X + t.Width / 2.0, t.Y + t.Height / 2.0), new(c.X + c.Width / 2.0, c.Y + c.Height / 2.0)) : null);
        var result = Judge(rows, index, title, confirm, out var veto, Twice(bgr, chinese), () => ItemSlot.Heights(cells.Value));
        Rect? region = null;
        // 只有按鈕（一般對話框）或只有標題（物件的名稱）、又沒有任何像詞綴的字，就不是打開的面板。
        bool open = title is not null && (confirm is not null || rows.Any(r => index.Match(r.Text) is not null)) || result is not null;
        if (open && (result is not { Anchors: > 0 } || !Clear(result)))
        {
            region = Around(title, confirm, bgr.Size(), chinese);
            var closer = Closer(bgr, region.Value);
            var again = Judge(closer, index, title, confirm, out var vetoAgain, Twice(bgr, chinese), () => ItemSlot.Heights(cells.Value));
            if (again is { Anchors: > 0 } && (result is not { Anchors: > 0 } || Worth(again) > Worth(result)))
                (result, rows) = (again, closer);
            veto ??= vetoAgain;
        }
        if (result is not { Anchors: > 0 })
        {
            if (open)
            {
                var near = Inside(rows);
                var known = near.Where(r => PanelShape.IsConfirm(r.Text, chinese) || index.Match(r.Text) is not null).ToArray();
                Missed = new(veto, known, near.Count - known.Length);
            }
            return null;
        }
        return new(result, Inside(rows), region, Stopwatch.GetElapsedTime(started).TotalMilliseconds, mods, chinese, cells.IsValueCreated ? cells.Value : null);
    }

    // 選項和標題、按鈕在同一欄置中。只看那一欄：旁邊的物品說明視窗有許多高度交錯的詞綴，會把三個選項隔開。
    private static RevealResult? Column(IReadOnlyList<TextRow> rows, ModIndex index, Rect? title, Rect? confirm, out PanelVeto? veto)
    {
        bool chinese = index.Chinese;
        veto = null;
        RevealResult? loose = null;
        foreach (var (anchor, em) in new[] { (title, Em(title, true, chinese)), (confirm, Em(confirm, false, chinese)) })
        {
            if (anchor is not { } a)
                continue;
            TextRow[] column = [.. rows.Where(r => Math.Abs(r.CentreX - a.X - a.Width / 2.0) <= 6 * em)];
            var found = RevealMatcher.Match(column, index, out var reason);
            if (found is { Anchors: > 0 })
            {
                (Rect Title, Rect Confirm)? pair = title is { } t && confirm is { } c && Paired(t, c, chinese) ? (t, c) : null;
                return Spare(pair is { } p ? Whole(found, column, p.Title, p.Confirm, chinese) : found, column, index, pair);
            }
            loose ??= found; // 像三個選項，但離標題與按鈕太遠：可能有一個選項沒讀好，值得放大再讀
            veto ??= reason;
        }
        return loose;
    }

    // 欄位裡認得的詞綴行都應該屬於某個選項。有多出來的，表示混合詞綴漏了一行、剩下的被切成兩個選項
    //（三行的詞綴只剩中間一行時，位置剛好正確）：同一個位置上的選項不可信。
    private static RevealResult Spare(RevealResult found, TextRow[] column, ModIndex index, (Rect Title, Rect Confirm)? pair)
    {
        TextRow[] left = [.. column.Where(r => !found.Groups.Any(g => r.CentreY > g.Box.Y && r.CentreY < g.Box.Bottom) && index.Match(r.Text) is not null)];
        if (pair is not { } p || found.Groups.Any(Tall))
            return left.Length == 0 ? found : found with { Groups = [.. found.Groups.Select(g => g with { Shifted = true })] };
        double end = p.Confirm.Y + p.Confirm.Height / 2.0, span = end - p.Title.Y - p.Title.Height / 2.0;
        int Place(double y) => Enumerable.Range(0, Places.Length).MinBy(i => Math.Abs((end - y) / span - Places[i]));
        var used = found.Groups.Select(g => Place(g.Centre)).Concat(left.Select(r => Place(r.CentreY))).ToLookup(i => i);
        return found with { Groups = [.. found.Groups.Select(g => g with { Shifted = used[Place(g.Centre)].Count() > 1 })] };
    }

    // 有一個選項完全沒認出來時，它固定的位置上仍有文字：也列出來，讓畫面說明原因。
    private static RevealResult Whole(RevealResult found, TextRow[] column, Rect title, Rect confirm, bool chinese)
    {
        double end = confirm.Y + confirm.Height / 2.0, span = end - title.Y - title.Height / 2.0;
        var groups = found.Groups.ToList();
        foreach (double place in Places)
            if (groups.Count < Places.Length && !groups.Any(g => Math.Abs((end - g.Centre) / span - place) < .06))
            {
                ModRow[] unread = [.. column.Where(r => Math.Abs((end - r.CentreY) / span - place) < .06 && !PanelShape.IsFixed(r.Text, chinese)).Select(r => new ModRow(r.Text, r.X, r.Y, r.Width, r.Height, null))];
                if (unread.Length > 0)
                    groups.Add(new(unread, [], true, false));
            }
        return found with { Groups = [.. groups.OrderBy(g => g.Centre)] };
    }

    // 從標題或按鈕的外框推算選項文字的高度：標題的字比較大，按鈕的字與選項相同。
    private static double Em(Rect? anchor, bool title, bool chinese) => (anchor?.Height ?? 0) / LabelHeight(chinese) / (title ? chinese ? 1.9 : 1.25 : 1);

    // 按鈕在標題正下方，屬於同一個面板。
    private static bool Paired(Rect title, Rect confirm, bool chinese) => confirm.Y > title.Bottom && Math.Abs(confirm.X + confirm.Width / 2.0 - title.X - title.Width / 2.0) < 6 * Em(title, true, chinese);

    // 從文字行判斷三個選項，並標出沒讀好的。same：同一行再讀一次的數字是否相同（行、文字高度）。heights：物品可能有幾格高。
    public static RevealResult? Judge(IReadOnlyList<TextRow> rows, ModIndex index, Rect? title, Rect? confirm, out PanelVeto? veto, Func<ModRow, double, bool>? same = null, Func<int[]?>? heights = null)
    {
        if (Column(rows, index, title, confirm, out veto) is not { } found)
            return null;
        found = Laid(found, title, confirm, index.Chinese);
        if (found.Anchors > 0 && same is not null)
        {
            double height = TextRow.Median(found.Groups.SelectMany(g => g.Rows).Select(r => r.LineHeight));
            found = found with { Groups = [.. found.Groups.Select(g => g with { Unsure = !g.Rows.All(r => same(r, height)) })] };
        }
        return RevealMatcher.Narrow(found, index, found.Anchors > 0 ? heights?.Invoke() : null);
    }

    // 數字是判斷階級的唯一依據，少讀一位數會得到另一個看起來正常的階級。
    // 所以每一行再整行裁切、辨識一次，兩次的數字要相同。
    private Func<ModRow, double, bool> Twice(Mat bgr, bool chinese)
    {
        return Same;
        string Again(ModRow row, double height, double centre)
        {
            var area = new Rect((int)(row.X - height * .6), (int)Math.Round(centre - height * .75), (int)(row.Width + height * 1.2), (int)Math.Round(height * 1.5)).Intersect(new Rect(0, 0, bgr.Width, bgr.Height));
            if (area.Width < 8 || area.Height < 8)
                return "";
            using var crop = new Mat(bgr, area);
            return recognizer.Read(crop).Text;
        }
        string[] Numbers(string text) => [.. Digits().Matches(ModText.Normalize(text, chinese)).Select(m => m.Value)];
        bool Same(ModRow row, double height) => row.Match is null
            || Numbers(row.Text).SequenceEqual(Numbers(string.Join(' ', Enumerable.Range(0, row.Lines).Select(i => Again(row, height, row.Lines == 1 ? row.CentreY : row.Top(height) + (row.End(height) - row.Top(height)) * i / (row.Lines - 1))))));
    }

    [GeneratedRegex(@"\d+(?:\.\d+)?")]
    private static partial Regex Digits();

    // 每個選項都完整讀出來了。
    private static bool Clear(RevealResult r) => r.Groups.Length == 3 && r.Groups.All(g => g is { Clear: true, Candidates.Length: > 0 });

    private static int Worth(RevealResult r) => r.Groups.Sum(g => 4 + (g.Candidates.Length > 0 ? 8 : 0) + (g.Partial ? 0 : 4) + (g.NumberMissing ? 0 : 2) + (g.Shifted ? 0 : 6) + (g.Unsure ? 0 : 6) + (g.Candidates.Any(c => !c.Fuzzy) ? 1 : 0));

    // 選項中心到按鈕的距離，占標題到按鈕距離的比例。五張真實截圖（不同解析度、語言與行數）量到的差異在 .005 以內；
    // 漏掉一行時中心會偏移半個行距，約 .025。
    private static readonly double[] Places = [.428, .278, .126];
    private const double Off = .0125;

    // 每個選項在三行以內時，面板的高度是固定的。
    private static bool Tall(RevealGroup g) => g.Rows.Sum(r => r.Lines) > 3;

    // 檢查每個選項是不是在面板固定的位置上。一個選項超過三行時面板會變高，位置不固定，不檢查。
    private static RevealResult Laid(RevealResult result, Rect? title, Rect? confirm, bool chinese)
    {
        // 但其中有一行認不出時，也可能是把隔壁選項的一行算了進來：沒有位置可以核對，全部不採用。
        if (result.Groups.FirstOrDefault(Tall) is { } tall)
            return tall.Clear ? result : result with { Groups = [.. result.Groups.Select(g => g with { Shifted = true })] };
        double Middle(Rect r) => r.Y + r.Height / 2.0;
        if (title is { } t && confirm is { } c && Paired(t, c, chinese))
        {
            double span = Middle(c) - Middle(t), em = span / 30.1;
            var off = result.Groups.Select(g => Places.Select(p => (Middle(c) - g.Centre) / span - p).MinBy(Math.Abs)).ToArray();
            if (off.Max() - off.Min() > Off)
                return result with { Groups = [.. result.Groups.Select((g, i) => g with { Shifted = g.Shifted || Math.Abs(off[i]) > Off })] };
            // 三個選項一起偏移：先扣掉標題與按鈕的外框估得太高時中心可能的誤差。
            double Slack(Rect r, bool title) => Math.Max(0, Em(r, title, chinese) / em - 1) * LabelHeight(chinese) * em * (title ? chinese ? 1.9 : 1.25 : 1) / 2 / span;
            bool shifted = Math.Abs(TextRow.Median(off)) > Off + Slack(t, true) + Slack(c, false);
            return result with { Groups = [.. result.Groups.Select(g => g with { Shifted = g.Shifted || shifted })] };
        }
        // 標題或按鈕被蓋住：三個選項的間距要相等。
        if (result.Groups is not [var a, var b, var d])
            return result;
        double first = b.Centre - a.Centre, second = d.Centre - b.Centre;
        return Math.Abs(first - second) <= .08 * (first + second) / 2 ? result : result with { Groups = [.. result.Groups.Select(g => g with { Shifted = true })] };
    }

    // 面板固定的字：標題「靈魂之井」與按鈕「確認」。
    private static (Rect? Title, Rect? Confirm) Fixed(IEnumerable<(string Text, Rect Box)> texts, bool chinese)
    {
        List<Rect> titles = [], buttons = [];
        foreach (var (text, box) in texts)
        {
            if (text.Length > (chinese ? 8 : 24)) // 較長的是別的文字（聊天提到靈魂之井）
                continue;
            if (PanelShape.IsTitle(text, chinese))
                titles.Add(box);
            else if (PanelShape.IsConfirm(text, chinese))
                buttons.Add(box);
        }
        // 場景中的靈魂之井本身也可能標著同樣的名稱：優先取上下成對的標題與按鈕。
        foreach (var t in titles)
            foreach (var c in buttons)
                if (Paired(t, c, chinese))
                    return (t, c);
        return (titles.Count > 0 ? titles[0] : null, buttons.Count > 0 ? buttons[0] : null);
    }

    // 面板的文字範圍。
    private static Rect Around(Rect? title, Rect? confirm, Size screen, bool chinese)
    {
        double em, x, top, bottom;
        if (title is { } t)
        {
            em = Em(t, true, chinese);
            (x, top) = (t.X + t.Width / 2.0, t.Y);
            bottom = confirm is { } c && Paired(t, c, chinese) ? c.Bottom + em : t.Bottom + 34 * em;
        }
        else
        {
            var c = confirm!.Value;
            em = Em(c, false, chinese);
            (x, top, bottom) = (c.X + c.Width / 2.0, c.Y - 34 * em, c.Bottom + em);
        }
        double left = x - 17 * em, right = x + 17 * em;
        return new Rect((int)left, (int)(top - em), (int)(right - left), (int)(bottom - top + em)).Intersect(new Rect(0, 0, screen.Width, screen.Height));
    }

    // 同一張畫面的面板區域放大之後再讀一次。
    private List<TextRow> Closer(Mat bgr, Rect region)
    {
        if (region.Width < 40 || region.Height < 40)
            return [];
        using var part = new Mat(bgr, region);
        double scale = Math.Clamp(1400.0 / region.Height, 1, 2.5);
        using var large = new Mat();
        Cv2.Resize(part, large, new Size(), scale, scale, InterpolationFlags.Cubic);
        var lines = LineReader.Read(detector, recognizer, large, new Rect(0, 0, large.Width, large.Height));
        return Rows(lines.Select(l => (l.Text, new Rect(region.X + (int)(l.Box.X / scale), region.Y + (int)(l.Box.Y / scale), Math.Max(1, (int)(l.Box.Width / scale)), Math.Max(1, (int)(l.Box.Height / scale))))), LineHeight);
    }

    // 外框高度與文字高度之比。地面標籤的外框依筆畫高度推算，英文全是大寫、沒有上下伸出的筆畫，所以比較矮；
    // 量自合成的兩行選項（行距 1.5 個字高）與真實截圖。
    private static double LabelHeight(bool chinese) => chinese ? 1.4 : 1.2;
    private const double LineHeight = 1.5;

    // 文字框 → 文字行：同一列上靠得很近的幾段接成一行（英文在單字之間會被切開）。
    internal static List<TextRow> Rows(IEnumerable<(string Text, Rect Box)> texts, double boxHeight)
    {
        var rows = new List<TextRow>();
        foreach (var (text, box) in texts.OrderBy(t => t.Box.X))
        {
            double height = box.Height / boxHeight, y = box.Y + (box.Height - height) / 2;
            int i = rows.FindIndex(r => Math.Abs(r.CentreY - (y + height / 2)) < .4 * Math.Min(r.Height, height) && box.X - r.Right < 1.1 * Math.Min(r.Height, height) && Math.Max(r.Height, height) < 1.6 * Math.Min(r.Height, height));
            if (i < 0)
            {
                rows.Add(new(text, box.X, y, box.Width, height));
                continue;
            }
            var a = rows[i];
            // 一行對到兩個物品名稱時，同一行文字會出現兩次。
            string joined = a.Text == text || a.Text.EndsWith(text, StringComparison.Ordinal) && box.X < a.Right - height ? a.Text : $"{a.Text} {text}";
            double top = Math.Min(a.Y, y), bottom = Math.Max(a.Bottom, y + height);
            rows[i] = new(joined, a.X, top, Math.Max(a.Right, box.Right) - a.X, Math.Max(a.Height, bottom - top > a.Height * 1.3 ? a.Height : bottom - top));
        }
        return [.. rows.OrderBy(r => r.CentreY).ThenBy(r => r.X)];
    }
}
