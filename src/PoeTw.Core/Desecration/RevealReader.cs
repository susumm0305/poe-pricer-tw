using System.Diagnostics;
using System.Text.Json.Nodes;
using OpenCvSharp;
using PoeTw.Core.Ground;
using PoeTw.Core.Ocr;

namespace PoeTw.Core.Desecration;

// 一次讀取的結果。Region：放大重讀的範圍（沒有重讀時為 null）；Rows：判斷時使用的文字行（診斷用）。
public sealed record Reveal(RevealResult Result, IReadOnlyList<TextRow> Rows, Rect? Region, double Milliseconds, ModTable Table, bool Chinese)
{
    // 診斷紀錄：資料版本、讀到的原文與正規化結果、面板位置、候選與數值範圍、沒有確認的原因（shown）。
    public JsonObject Report(string? problem, IReadOnlyList<RevealTag> shown)
    {
        JsonArray Box(double x, double y, double right, double bottom) => new((int)x, (int)y, (int)(right - x), (int)(bottom - y));
        return new()
        {
            ["dataPatch"] = Table.Patch, ["dataContent"] = Table.Content, ["problem"] = problem, ["language"] = Chinese ? "zh-Hant" : "en", ["milliseconds"] = Math.Round(Milliseconds, 1),
            ["region"] = Region is { } r ? Box(r.X, r.Y, r.Right, r.Bottom) : null, ["anchors"] = Result.Anchors,
            ["bases"] = Result.Shared ? new JsonArray([.. Result.Profiles.Select(p => Table.Profiles[p].Category).Distinct().Select(c => (JsonNode)c)]) : null,
            ["options"] = new JsonArray([.. Result.Groups.Select(g => (JsonNode)new JsonObject
            {
                ["box"] = Box(g.Box.X, g.Box.Y, g.Box.Right, g.Box.Bottom), ["partial"] = g.Partial, ["numberMissing"] = g.NumberMissing,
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

// 看起來有面板的標題或按鈕，卻沒有採用的原因（診斷用）。
public sealed record RevealMiss(PanelVeto? Veto, IReadOnlyList<TextRow> Rows, Rect? Region);

// 從畫面讀出靈魂之井的三個選項。輸入是地面標籤那一次辨識的全部文字行，所以平常不需要額外的擷取與辨識；
// 找到面板但有字沒讀清楚時，才把同一張畫面的面板區域放大再讀一次。
public sealed class RevealReader(LineDetector detector, TextRecognizer recognizer)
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
        var index = Index(mods, chinese);
        var rows = Rows(texts.Select(t => (t.Text, t.Box)), LabelHeight);
        var result = RevealMatcher.Match(rows, index, out var veto);
        Rect? region = null;
        if (result is not { Anchors: > 0 } || !Clear(result))
        {
            region = Around(title, confirm, bgr.Size());
            var closer = Closer(bgr, region.Value);
            var again = RevealMatcher.Match(closer, index, out var vetoAgain);
            if (again is { Anchors: > 0 } && (result is not { Anchors: > 0 } || Worth(again) > Worth(result)))
                (result, rows) = (again, closer);
            veto ??= vetoAgain;
        }
        if (result is not { Anchors: > 0 })
        {
            Missed = new(veto, rows, region);
            return null;
        }
        return new(result, rows, region, Stopwatch.GetElapsedTime(started).TotalMilliseconds, mods, chinese);
    }

    // 每個選項都完整讀出來了。
    private static bool Clear(RevealResult r) => r.Groups.Length == 3 && r.Groups.All(g => g is { Partial: false, NumberMissing: false, Candidates.Length: > 0 } && g.Candidates.Any(c => !c.Fuzzy));

    private static int Worth(RevealResult r) => r.Groups.Sum(g => 4 + (g.Candidates.Length > 0 ? 8 : 0) + (g.Partial ? 0 : 4) + (g.NumberMissing ? 0 : 2) + (g.Candidates.Any(c => !c.Fuzzy) ? 1 : 0));

    // 面板固定的字：標題「靈魂之井」與按鈕「確認」。
    private static (Rect? Title, Rect? Confirm) Fixed(IEnumerable<(string Text, Rect Box)> texts, bool chinese)
    {
        Rect? title = null, confirm = null;
        foreach (var (text, box) in texts)
        {
            if (text.Length > 24)
                continue;
            string t = ModText.Normalize(text, chinese);
            if (t.Contains(chinese ? "魂之井" : "wellofsoul"))
                title = box;
            else if (t == (chinese ? "確認" : "confirm"))
                confirm = box;
        }
        return (title, confirm);
    }

    // 面板的文字範圍。標題的字比選項大一倍左右，按鈕的字與選項相同。
    private static Rect Around(Rect? title, Rect? confirm, Size screen)
    {
        double em, x, top, bottom;
        if (title is { } t)
        {
            em = t.Height / LabelHeight / 1.9;
            (x, top) = (t.X + t.Width / 2.0, t.Y);
            bottom = confirm is { } c && c.Y > t.Bottom && Math.Abs(c.X + c.Width / 2.0 - x) < 6 * em ? c.Bottom + em : t.Bottom + 34 * em;
        }
        else
        {
            var c = confirm!.Value;
            em = c.Height / LabelHeight;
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

    // 外框高度與文字高度之比：地面標籤的外框統一為 1.4；偵測框略高。
    private const double LabelHeight = 1.4, LineHeight = 1.5;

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
