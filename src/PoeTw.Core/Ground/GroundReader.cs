using System.Diagnostics;
using OpenCvSharp;
using PoeTw.Core.Names;
using PoeTw.Core.Ocr;

namespace PoeTw.Core.Ground;

// 畫面上的一行文字：外框（傳入影像的座標）、讀到的字、對應的物品或原因。
public sealed record GroundText(Rect Box, string Text, float Confidence, LabelMatch Match, double Milliseconds)
{
    public LabelItem? Item => Match.Item;
    // 傳奇名稱下一行的基底名稱；已鑑定的傳奇才會有兩行。
    public string? Base { get; init; }
}

public sealed record GroundScan(IReadOnlyList<GroundText> Texts, double DetectMilliseconds, double ReadMilliseconds, int Boxes);

// 一張畫面 → 所有認得出的物品標籤。偵測一次，逐行辨識，再與官方名稱比對。
public sealed class GroundReader(LineDetector detector, TextRecognizer recognizer, LabelMatcher matcher, int workers = 3)
{
    public LabelMatcher Matcher => matcher;

    public GroundScan Read(Mat bgr, int detectHeight = 544, int most = 120)
    {
        var clock = Stopwatch.StartNew();
        var boxes = Detect(bgr, detectHeight).Take(most).ToArray();
        double detect = clock.Elapsed.TotalMilliseconds;
        var texts = ReadLines(bgr, boxes);
        return new(texts, detect, clock.Elapsed.TotalMilliseconds - detect, boxes.Length);
    }

    // 標籤的外框，靠近畫面中央的在前。物品名稱至少兩個字：太短的框（堆疊數字、按鍵圖示）不必辨識。
    public List<Rect> Detect(Mat bgr, int detectHeight)
    {
        int x = bgr.Width / 2, y = bgr.Height / 2;
        return PlateFinder.Find(bgr, detector.Detect(bgr, detectHeight).Where(b => b.Height is >= 10 and <= 90).ToArray())
            .Select(p => p.Box)
            .Where(b => b.Width >= b.Height * 1.4)
            .OrderBy(b => Math.Abs(b.X + b.Width / 2 - x) + Math.Abs(b.Y + b.Height / 2 - y))
            .ToList();
    }

    public List<GroundText> ReadLines(Mat bgr, IReadOnlyList<Rect> boxes)
    {
        var found = new GroundText[boxes.Count][];
        Parallel.For(0, boxes.Count, new ParallelOptions { MaxDegreeOfParallelism = workers }, i => found[i] = ReadLine(bgr, boxes[i]));
        return WithBases(found.SelectMany(f => f).ToList());
    }

    private GroundText[] ReadLine(Mat bgr, Rect box)
    {
        long started = Stopwatch.GetTimestamp();
        using var crop = new Mat(bgr, box);
        var read = recognizer.Read(crop);
        var matches = matcher.Match(read);
        // 沒有可見邊界的相鄰標籤：兩段文字的間隙是左右留白之和，比名稱裡的空格寬得多。
        if (matches is [{ Item: null }] && Gap(crop, read) is { } gap)
            return [.. ReadLine(bgr, box with { Width = gap }), .. ReadLine(bgr, new Rect(box.X + gap, box.Y, box.Width - gap, box.Height))];
        double ms = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        // 超出畫面的標籤看不到全部的字。
        if (box.X <= 0 || box.Right >= bgr.Width || Cut(crop, read))
            matches = [.. matches.Select(m => m.Item is null ? m : m with { Item = null, Doubt = Doubt.Unclear })];
        return matches.Select(m => new GroundText(Around(box, read, m), read.Text, read.Confidence, m, ms)).ToArray();
    }

    // 頭尾的字緊貼外框，表示標籤被切斷：「x20」只剩「x2」，價格會差十倍，寧可不顯示。
    private static bool Cut(Mat crop, LineRead read)
    {
        var chars = read.Chars.Where(c => c.Char != ' ').ToArray();
        if (chars.Length == 0)
            return false;
        double em = crop.Height / 1.4;
        static double Half(char c) => c > 0x2E80 ? .45 : .23;
        return chars[0].At * crop.Width < em * Half(chars[0].Char) || (1 - chars[^1].At) * crop.Width < em * Half(chars[^1].Char);
    }

    // 這個物品的外框。暗字暗底的標籤，底板外的雜亂地面會被當成筆畫而使外框多出好幾個字寬，
    // 價格就會貼到別處：名稱已經讀出來了，用字的位置把多出的部分收回來。
    private static Rect Around(Rect box, LineRead read, LabelMatch match)
    {
        double em = box.Height / 1.4, from = match.From * box.Width, to = match.To * box.Width;
        var chars = read.Chars.Where(c => c.Char != ' ' && c.At >= match.From && c.At <= match.To).Select(c => c.At * box.Width).ToList();
        if (match.Item is not null && chars.Count > 1)
        {
            // 離其他字很遠的單一字元是地面的雜訊。
            while (chars.Count > 2 && chars[1] - chars[0] > em * 1.6)
                chars.RemoveAt(0);
            while (chars.Count > 2 && chars[^1] - chars[^2] > em * 1.6)
                chars.RemoveAt(chars.Count - 1);
            if (chars[0] - em * .92 - from > em * .8)
                from = chars[0] - em * .92;
            if (to - chars[^1] - em * .92 > em * .8)
                to = chars[^1] + em * .92;
        }
        return new(box.X + (int)from, box.Y, Math.Max(1, (int)(to - from)), box.Height);
    }

    // 最寬的字距明顯大於一般字距時，回傳空白處的中央（相對於框的左緣）。
    private static int? Gap(Mat crop, LineRead read)
    {
        var chars = read.Chars.Where(c => c.Char != ' ').ToArray();
        if (chars.Length < 4)
            return null;
        var steps = chars.Zip(chars.Skip(1), (a, b) => (Step: (b.At - a.At) * crop.Width, From: (int)(a.At * crop.Width), To: (int)(b.At * crop.Width))).ToArray();
        double usual = steps.Select(s => s.Step).Order().ElementAt(steps.Length / 2);
        var widest = steps.MaxBy(s => s.Step);
        if (widest.Step <= Math.Max(usual * 1.5, crop.Height * .8))
            return null;
        // 兩個字之間最長的一段「沒有筆畫」的行；切在數字中間會讀錯數量，所以不直接用字的位置。
        var (start, length) = Blank(crop, widest.From, widest.To);
        int cut = start + length / 2;
        return length >= crop.Height * .35 && cut >= crop.Height && crop.Width - cut >= crop.Height ? cut : null;
    }

    private static (int Start, int Length) Blank(Mat crop, int from, int to)
    {
        using var part = new Mat(crop, new Rect(from, crop.Height / 8, Math.Max(1, to - from), crop.Height * 3 / 4));
        using var gray = new Mat();
        Cv2.CvtColor(part, gray, ColorConversionCodes.BGR2GRAY);
        using var high = new Mat();
        using var low = new Mat();
        Cv2.Reduce(gray, high, ReduceDimension.Row, ReduceTypes.Max, -1);
        Cv2.Reduce(gray, low, ReduceDimension.Row, ReduceTypes.Min, -1);
        var spread = Enumerable.Range(0, gray.Width).Select(x => high.At<byte>(0, x) - low.At<byte>(0, x)).ToArray();
        int limit = Math.Max(12, spread.Max() / 3), best = 0, bestStart = 0, start = 0;
        for (int x = 0; x <= spread.Length; x++)
            if (x == spread.Length || spread[x] > limit)
            {
                if (x - start > best)
                    (best, bestStart) = (x - start, start);
                start = x + 1;
            }
        return (from + bestStart, best);
    }

    // 傳奇名稱的正下方緊接著一行基底名稱時記在一起：這是已鑑定傳奇標籤的樣子。
    private static List<GroundText> WithBases(List<GroundText> texts)
    {
        for (int i = 0; i < texts.Count; i++)
        {
            if (texts[i].Item?.Name.Unique != true)
                continue;
            var b = texts[i].Box;
            var below = texts.FirstOrDefault(t => t.Item is { Name.Unique: false } && t.Box.Y > b.Y && t.Box.Y - b.Bottom < b.Height * .6
                && Math.Abs(t.Box.X + t.Box.Width / 2 - b.X - b.Width / 2) < b.Height * 1.2);
            if (below is not null)
                texts[i] = texts[i] with { Base = below.Item!.Name.English };
        }
        return texts;
    }
}
