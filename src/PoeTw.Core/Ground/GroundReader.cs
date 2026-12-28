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
    // 文字前後到底板邊緣的留白（以字高為單位）；不在行首／行尾的一側為 null。
    internal double? Before { get; init; }
    internal double? After { get; init; }
}

public sealed record GroundScan(IReadOnlyList<GroundText> Texts, double DetectMilliseconds, double ReadMilliseconds, int Boxes)
{
    // 同樣的文字，但沒有排除「看起來被遮住一段」的：物品說明框裡的文字沒有自己的底板，不能用留白判斷。
    public IReadOnlyList<GroundText> Lines { get; init; } = Texts;
}

// 一張畫面 → 所有認得出的物品標籤。偵測一次，逐行辨識，再與官方名稱比對。
public sealed class GroundReader(LineDetector detector, TextRecognizer recognizer, LabelMatcher matcher, int workers = 3)
{
    public LabelMatcher Matcher => matcher;

    public GroundScan Read(Mat bgr, int detectHeight = 544, int most = 120)
    {
        var clock = Stopwatch.StartNew();
        var plates = Plates(bgr, detectHeight).Take(most).ToArray();
        double detect = clock.Elapsed.TotalMilliseconds;
        var lines = ReadLines(bgr, plates);
        return new(WithBases(Whole(lines)), detect, clock.Elapsed.TotalMilliseconds - detect, plates.Length) { Lines = WithBases([.. lines]) };
    }

    // 標籤的外框，靠近畫面中央的在前。物品名稱至少兩個字：太短的框（堆疊數字、按鍵圖示）不必辨識。
    public List<Rect> Detect(Mat bgr, int detectHeight) => [.. Plates(bgr, detectHeight).Select(p => p.Box)];

    private IEnumerable<PlateFinder.Plate> Plates(Mat bgr, int detectHeight)
    {
        int x = bgr.Width / 2, y = bgr.Height / 2;
        return PlateFinder.Find(bgr, detector.Detect(bgr, detectHeight).Where(b => b.Height is >= 10 and <= 140).ToArray())
            .Where(p => p.Box.Width >= p.Box.Height * 1.4)
            .OrderBy(p => Math.Abs(p.Box.X + p.Box.Width / 2 - x) + Math.Abs(p.Box.Y + p.Box.Height / 2 - y));
    }

    private List<GroundText> ReadLines(Mat bgr, IReadOnlyList<PlateFinder.Plate> plates)
    {
        var found = new GroundText[plates.Count][];
        Parallel.For(0, plates.Count, new ParallelOptions { MaxDegreeOfParallelism = workers }, i => found[i] = Levelled(bgr, Known(ReadLine(bgr, plates[i].Box), plates[i])));
        return found.SelectMany(f => f).ToList();
    }

    // 底板的盡頭離文字有多遠：半透明的底板透出地面的紋理時，逐行看顏色量不到留白，但底板本身還在。
    private static GroundText[] Known(GroundText[] texts, PlateFinder.Plate plate)
    {
        if (texts.Length > 0 && texts[0].Before is { } before)
            texts[0] = texts[0] with { Before = Math.Max(before, plate.Before) };
        if (texts.Length > 0 && texts[^1].After is { } after)
            texts[^1] = texts[^1] with { After = Math.Max(after, plate.After) };
        return texts;
    }

    // 「Uncut Skill Gem (Level 4)」的括號是貫穿整行的直筆，會被當成底板邊界而切開。
    // 名稱本身分等級卻沒有讀到等級：往右多讀一段；還是沒有就不採用。
    private GroundText[] Levelled(Mat bgr, GroundText[] texts)
    {
        for (int i = 0; i < texts.Length; i++)
        {
            var t = texts[i];
            if (t.Item is not { Level: null } item || !matcher.Index.Levelled(ZhText.Key(item.Name.Shown)))
                continue;
            var wider = t.Box with { Width = Math.Min(bgr.Width - t.Box.X, t.Box.Width + t.Box.Height * 9 / 2) };
            var again = i == texts.Length - 1 ? ReadLine(bgr, wider).FirstOrDefault(r => r.Item is { } full && full.Name.English.StartsWith(item.Name.English, StringComparison.Ordinal) && full.Name.English.Length > item.Name.English.Length) : null;
            texts[i] = again ?? t with { Match = t.Match with { Item = null, Doubt = Doubt.Unclear } };
        }
        return texts;
    }

    // 被面板或其他視窗遮住一段的標籤，剩下的字可能剛好是另一個物品（低階接地精髓 → 接地精髓）。
    // 完整的標籤前後都有留白；正常的留白多寬由同一張畫面的其他標籤得知，明顯不足的不標價。
    private double usual;

    private List<GroundText> Whole(List<GroundText> texts)
    {
        var sides = texts.SelectMany(t => new[] { t.Before, t.After }).OfType<double>().Order().ToArray();
        if (sides.Length >= 8)
            usual = sides[sides.Length / 2];
        // 七成：要比名稱與「x20」之間的空格寬，否則剛好切在空格上的堆疊會被當成一個。
        double needed = Math.Min(usual, .5) * .7;
        return [.. texts.Select(t => t.Item is not null && (t.Before < needed || t.After < needed) ? t with { Match = t.Match with { Item = null, Doubt = Doubt.Unclear } } : t)];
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
        var (before, after) = Padding(bgr, box, read);
        return matches.Select((m, i) => new GroundText(Around(box, read, m), read.Text, read.Confidence, m, ms) { Before = i == 0 ? before : null, After = i == matches.Count - 1 ? after : null }).ToArray();
    }

    // 頭尾的字緊貼外框，表示標籤被切斷：「x20」只剩「x2」，價格會差十倍，寧可不顯示。
    private static bool Cut(Mat crop, LineRead read)
    {
        var chars = read.Chars.Where(c => c.Char != ' ').ToArray();
        if (chars.Length == 0)
            return false;
        // 沒有名稱以間隔號開頭或結尾：另一半被遮住了。
        if (chars[0].Char is '·' or '．' || chars[^1].Char is '·' or '．')
            return true;
        double em = Letter(crop.Size(), chars);
        static double Half(char c) => c > 0x2E80 ? .45 : .23;
        return chars[0].At * crop.Width < em * Half(chars[0].Char) || (1 - chars[^1].At) * crop.Width < em * Half(chars[^1].Char);
    }

    // 字高。由相鄰中文字的間距得知：沒找到底板上下緣的外框會高出許多。
    private static double Letter(Size box, (char Char, double At, float Probability)[] chars)
    {
        var steps = chars.Zip(chars.Skip(1)).Where(c => c.First.Char > 0x2E80 && c.Second.Char > 0x2E80).Select(c => (c.Second.At - c.First.At) * box.Width).Order().ToArray();
        return Math.Min(box.Height / 1.4, steps.Length > 0 ? steps[steps.Length / 2] * 1.1 : double.MaxValue);
    }

    // 第一個字之前與最後一個字之後，底板顏色一致、沒有筆畫的寬度。
    // 量的範圍比外框寬一個字：偵測到的外框有時少框了留白。
    private static (double? Before, double? After) Padding(Mat bgr, Rect box, LineRead read)
    {
        var chars = read.Chars.Where(c => c.Char != ' ').ToArray();
        if (chars.Length < 2)
            return (null, null);
        double em = Letter(box.Size, chars);
        if (em < 6)
            return (null, null);
        int tall = (int)(em * 1.4), left = Math.Max(0, box.X - (int)em);
        box = box with { Y = box.Y + (box.Height - tall) / 2, Height = tall };
        using var crop = new Mat(bgr, new Rect(left, box.Y, Math.Min(bgr.Width, box.Right + (int)em) - left, box.Height));
        var (spread, level, _) = Columns(crop, 0, crop.Width);
        int width = crop.Width;
        int Place(double at) => Math.Clamp(box.X - left + (int)(at * box.Width), 0, width - 1);
        int first = Place(chars[0].At), last = Place(chars[^1].At);
        // 筆畫的門檻只看文字本身：旁邊的亮框線或地面會使暗色文字被當成沒有筆畫。
        int limit = Math.Max(12, spread[first..(last + 1)].Order().ElementAt((last - first) * 9 / 10) / 3);
        // 底板的亮度：從這一側往內最近的空白中，最乾淨的幾行（筆畫的淡邊也低於門檻，但不是底板；同一框裡的兩個標籤底色可能不同）。
        double? Plate(int at, int step) =>
            Enumerable.Range(1, Math.Max(1, last - first)).Select(i => at - step * i).Where(x => x >= first && x <= last && spread[x] <= limit).Take(15).OrderBy(x => spread[x]).Take(5).Select(x => (double?)level[x]).Order().ToArray() is { Length: > 0 } near ? near[near.Length / 2] : null;
        double? Side(int at, int step)
        {
            if (Plate(at, step) is not { } plate)
                return null;
            // 從字的位置往外一個多字寬內，最長的一段底板。偏旁之間的空隙比留白窄；辨識給的字位置有誤差，所以不假設字的邊緣在哪裡。
            int most = (int)(em * 1.35), run = 0, other = 0, blank = 0;
            for (int i = 1; i <= most && at + step * i is >= 0 and var x && x < width; i++)
            {
                bool plain = spread[x] <= limit, same = Math.Abs(level[x] - plate) <= 26;
                run = plain && same ? run + 1 : 0;
                other = plain && !same ? other + 1 : 0;
                if (other == 3)
                    break; // 底板到此為止，後面是蓋住它的面板。只有一兩行的是筆畫的淡邊。
                blank = Math.Max(blank, run);
            }
            return blank / em;
        }
        return (Side(first, -1), Side(last, 1));
    }

    // 每一行像素的明暗差與平均亮度；明暗差超過 Limit 的算有筆畫。
    private static (int[] Spread, double[] Level, int Limit) Columns(Mat crop, int from, int width)
    {
        using var part = new Mat(crop, new Rect(from, crop.Height / 8, width, crop.Height * 3 / 4));
        using var gray = new Mat();
        Cv2.CvtColor(part, gray, ColorConversionCodes.BGR2GRAY);
        using var high = new Mat();
        using var low = new Mat();
        using var mean = new Mat();
        Cv2.Reduce(gray, high, ReduceDimension.Row, ReduceTypes.Max, -1);
        Cv2.Reduce(gray, low, ReduceDimension.Row, ReduceTypes.Min, -1);
        Cv2.Reduce(gray, mean, ReduceDimension.Row, ReduceTypes.Avg, MatType.CV_64F);
        var spread = Enumerable.Range(0, width).Select(x => high.At<byte>(0, x) - low.At<byte>(0, x)).ToArray();
        return (spread, Enumerable.Range(0, width).Select(x => mean.At<double>(0, x)).ToArray(), Math.Max(12, spread.Max() / 3));
    }

    // 這個物品的外框。暗字暗底的標籤，底板外的雜亂地面會被當成筆畫而使外框多出好幾個字寬，
    // 價格就會貼到別處：名稱已經讀出來了，用字的位置把多出的部分收回來。
    // 容許外框比文字該有的留白多出多少（以字高計）。
    private const double Loose = .25;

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
            if (chars[0] - em * .92 - from > em * Loose)
                from = chars[0] - em * .92;
            if (to - chars[^1] - em * .92 > em * Loose)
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
        // 英文單字之間的空格約 .3 個字寬；兩個標籤之間是兩份留白，約 .9。
        return length >= crop.Height * (ZhText.Chinese(read.Text) ? .35 : .55) && cut >= crop.Height && crop.Width - cut >= crop.Height ? cut : null;
    }

    private static (int Start, int Length) Blank(Mat crop, int from, int to)
    {
        var (spread, _, limit) = Columns(crop, from, Math.Max(1, to - from));
        int best = 0, bestStart = 0, start = 0;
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
