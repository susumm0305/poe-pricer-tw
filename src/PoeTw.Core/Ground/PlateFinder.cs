using OpenCvSharp;

namespace PoeTw.Core.Ground;

// 文字偵測只給出「有文字的地方」：相鄰標籤會黏成一框，長名稱也可能被截斷。
// 截斷的名稱可能剛好是另一個物品（覺醒．X 截成 X），所以辨識前先找出標籤底板的左右邊界：
// 底板邊緣（或框線）在整個標籤高度都有顏色變化，文字筆畫則碰不到上下留白。
public static class PlateFinder
{
    // Closed：至少一側緊接著底板邊界。Before／After：第一筆之前、最後一筆之後到底板盡頭的留白（以字高計）。
    // Box：給辨識用的範圍，高度固定為字高的 1.4 倍，之後所有以字高計的判斷都以它為準；底板實際多高因過濾器而異
    // （實機量到 1.9 倍）。Outer：整塊底板。Covered：一端緊貼著面板的邊緣，名稱可能被蓋住一段。
    public readonly record struct Plate(Rect Box, bool Closed, double Before, double After, Rect Outer, bool Covered);

    private const double RowsNeeded = .8; // 至少這麼多列在同一個 x 有變化才算邊界
    private const double Margin = .1; // 而且最上與最下這一部分也要有：文字筆畫碰不到留白
    private const double LeastContrast = 9;

    public static List<Plate> Find(Mat bgr, IReadOnlyList<Rect> boxes)
    {
        var plates = new List<Plate>();
        var walls = Walls(bgr);
        foreach (var line in Lines(boxes))
            foreach (var plate in Cut(bgr, line, walls))
                if (!plates.Any(p => Same(p.Box, plate.Box)))
                    plates.Add(plate);
        return plates;
    }

    private static bool Same(Rect a, Rect b)
    {
        var both = a.Intersect(b);
        return both.Width * both.Height > .5 * Math.Min(a.Width * a.Height, b.Width * b.Height);
    }

    // 同一水平線上靠得很近的框屬於同一段；段內再依邊界切開。
    private static List<List<Rect>> Lines(IReadOnlyList<Rect> boxes)
    {
        var lines = new List<List<Rect>>();
        foreach (var box in boxes.OrderBy(b => b.X))
        {
            var line = lines.FirstOrDefault(l => l[^1] is var last
                && box.X - l.Max(b => b.Right) < Math.Min(last.Height, box.Height) * 1.2
                // 同一個標籤的文字上下對齊；錯開三分之一個高度的是隔壁的標籤。
                && Math.Abs(last.Y + last.Bottom - box.Y - box.Bottom) < .5 * Math.Min(last.Height, box.Height)
                && Math.Max(last.Height, box.Height) < 1.6 * Math.Min(last.Height, box.Height));
            if (line is null)
                lines.Add([box]);
            else
                line.Add(box);
        }
        return lines;
    }

    // 比這更寬（以字寬計）的空白一定是兩個標籤。「（等級 7） x20」的右括號之後約有 1 個字寬的空白，
    // 所以不能更小；更窄但其實是兩個標籤的情形，由 GroundReader 在讀不出名稱時再切。
    private const double LabelGap = 1.2;

    // reach：往偵測框外找多遠（以高度計）。文字一直延伸到範圍邊緣時加倍再找：長名稱（英文尤其長）
    // 只偵測到一小段時，固定的範圍會把名稱截斷，剩下的字可能是另一個物品。
    private static unsafe List<Plate> Cut(Mat bgr, List<Rect> line, List<(int X, int Top, int Bottom)> walls, int heights = 4)
    {
        int height = (int)line.Average(b => b.Height);
        var (top, bottom, seen) = Band(bgr, line, height);
        (top, bottom) = Fit(bgr, line, height, (top, bottom), seen);
        height = bottom - top;
        int reach = height * heights, from = Math.Max(0, line[0].X - reach), to = Math.Min(bgr.Width, line.Max(b => b.Right) + reach), width = to - from;
        var band = new Rect(from, top + 1, width, bottom - top - 2);
        if (width < 8 || band.Height < 6)
            return [];

        // 每一行（x）與每一列（y）的明暗變化：筆畫所在之處變化大，留白與底板邊界則否。
        int skip = Math.Max(1, band.Height / 12), rows = band.Height - 2 * skip;
        var spread = new int[width];
        var low = new byte[width];
        var high = new byte[width];
        Array.Fill(low, (byte)255);
        var inBox = new bool[width];
        foreach (var b in line)
            Array.Fill(inBox, true, Math.Max(0, b.X - from), Math.Min(width, b.Right - from) - Math.Max(0, b.X - from));
        // 量字高只看標籤內側：偵測框比底板寬幾個像素，底板與地面的明暗差會讓每一列都像有筆畫。
        var inside = new bool[width];
        foreach (var b in line)
        {
            int inset = Math.Min((int)(height * .3), b.Width / 5);
            for (int x = Math.Max(0, b.X - from + inset); x < Math.Min(width, b.Right - from - inset); x++)
                inside[x] = true;
        }
        var rowSpread = new int[band.Height];
        for (int y = 0; y < band.Height; y++)
        {
            byte* row = (byte*)bgr.Ptr(band.Y + y) + from * 3;
            byte rowLow = 255, rowHigh = 0;
            for (int x = 0; x < width; x++)
            {
                byte v = (byte)((row[x * 3] + 2 * row[x * 3 + 1] + row[x * 3 + 2]) >> 2);
                if (y >= skip && y < band.Height - skip)
                {
                    low[x] = Math.Min(low[x], v);
                    high[x] = Math.Max(high[x], v);
                }
                if (inside[x])
                    (rowLow, rowHigh) = (Math.Min(rowLow, v), Math.Max(rowHigh, v));
            }
            rowSpread[y] = rowHigh - rowLow;
        }
        for (int x = 0; x < width; x++)
            spread[x] = high[x] - low[x];
        var strong = Enumerable.Range(0, width).Where(x => inBox[x]).Select(x => spread[x]).Order().ToArray();
        double contrast = strong[(int)(strong.Length * .8)];
        double limit = Math.Max(14, contrast * .38);
        var (inkTop, inkBottom) = Ink(rowSpread, contrast * .5);
        double em = Math.Clamp((inkBottom - inkTop) / .92, band.Height * .42, band.Height * .95);
        int tall = Math.Min(bottom - top, (int)Math.Round(em * 1.4)), middle = band.Y + (inkTop + inkBottom) / 2;
        int upper = Math.Clamp(middle - tall / 2, top, bottom - tall);

        bool[] edge = new bool[width], lines = new bool[width];
        var straight = Edges(bgr, band);
        foreach (var e in straight)
            if (!Panel(bgr, band, e) && !walls.Any(w => w.Top <= band.Y && w.Bottom >= band.Bottom && w.X >= from + e.From - 2 && w.X <= from + e.To + 2))
                Array.Fill(lines, true, e.From, e.To - e.From + 1);
        foreach (var e in straight.Where(e => Bare(bgr, band, e.From, -1) && Bare(bgr, band, e.To, 1)))
            Array.Fill(edge, true, e.From, e.To - e.From + 1);

        // 連續的筆畫群：被底板邊界或夠寬的空白分開。真正的邊界至少有一側是底板的留白；
        // 兩側筆畫都貼得很近的「邊界」其實是長直筆畫（階、符），切下去會變成另一個名稱。
        var clusters = new List<(int From, int To)>();
        var grounds = Grounds(bgr, band, line, em, lines);
        foreach (var (left, right) in grounds)
        {
        int start = -1, last = -1, edgeFrom = -1, edgeTo = -1;
        for (int x = left; x <= right; x++)
        {
            if (x < right && edge[x])
                (edgeFrom, edgeTo) = (edgeFrom < 0 ? x : edgeFrom, x);
            else if (x == right || spread[x] > limit)
            {
                if (start >= 0 && (x == right || x - last > em * LabelGap || edgeFrom >= 0 && Math.Max(edgeFrom - last, x - edgeTo) > em * .13))
                {
                    clusters.Add((start, last + 1));
                    start = -1;
                }
                if (start < 0)
                    start = x;
                last = x;
                edgeFrom = edgeTo = -1;
            }
        }
        }
        var found = new List<Plate>();
        foreach (var (inkFrom, inkTo) in clusters)
        {
            int covered = 0;
            for (int x = inkFrom; x < inkTo; x++)
                if (inBox[x])
                    covered++;
            if (covered < em * .5 || inkTo - inkFrom < em * 1.1)
                continue;
            if (heights < 32 && grounds.Any(g => g.From == 0 && from > 0 && inkFrom < g.To && inkTo > g.From || g.To == width && to < bgr.Width && inkFrom < g.To && inkTo > g.From))
                return Cut(bgr, line, walls, heights * 2);
            var ground = grounds.First(g => inkFrom >= g.From && inkTo <= g.To);
            // 左右各留一點底板；附近有底板邊界就到邊界為止，碰到別的筆畫就停。
            int left = Math.Max(ground.From, Side(inkFrom, -1)), right = Math.Min(ground.To, Side(inkTo - 1, 1) + 1);
            found.Add(new(new Rect(from + left, upper, right - left, tall), left > 0 && edge[left - 1] || right < width && edge[right] || left == ground.From || right == ground.To,
                (inkFrom - ground.From) / em, (ground.To - inkTo) / em, new Rect(from + left, top, right - left, bottom - top),
                walls.Any(w => w.Top <= top && w.Bottom >= bottom && new[] { ground.From, ground.To, left, right }.Any(end => Math.Abs(from + end - w.X) <= em * .35))));
        }
        return found;

        int Side(int ink, int step)
        {
            int pad = (int)(em * .42), far = (int)(em * 1.3), free = 0;
            for (int x = ink + step; x >= 0 && x < width && free < far; x += step)
            {
                if (edge[x])
                    return ink + step * free;
                if (spread[x] > limit)
                    break;
                free++;
            }
            return ink + step * Math.Min(free, pad);
        }
    }

    // 文字筆畫所在的列：最長的一段，容許中間有兩三列空白（「二」）。
    private static (int From, int To) Ink(int[] rows, double limit)
    {
        (int From, int To) best = (0, rows.Length);
        int from = -1, last = -1, length = 0;
        for (int y = 0; y <= rows.Length; y++)
        {
            if (y < rows.Length && rows[y] > limit)
            {
                from = from < 0 ? y : from;
                last = y;
            }
            else if (from >= 0 && (y == rows.Length || y - last > Math.Max(2, rows.Length / 8)))
            {
                if (last + 1 - from > length)
                    (best, length) = ((from, last + 1), last + 1 - from);
                from = -1;
            }
        }
        return best;
    }

    // 直線往底板的上方與下方都繼續延伸：是蓋住標籤的面板（物品欄、倉庫）的邊緣，不是標籤的外框。
    private static unsafe bool Panel(Mat bgr, Rect band, (int From, int To) line)
    {
        bool Goes(int from, int to)
        {
            int seen = 0, same = 0;
            for (int y = Math.Max(0, from); y < Math.Min(bgr.Height, to); y++, seen++)
            {
                byte* row = (byte*)bgr.Ptr(y);
                int most = 0;
                for (int x = Math.Max(1, band.X + line.From); x <= Math.Min(bgr.Width - 2, band.X + line.To); x++)
                    for (int c = 0; c < 3; c++)
                        most = Math.Max(most, Math.Abs(row[(x - 1) * 3 + c] - row[(x + 1) * 3 + c]));
                if (most >= LeastContrast * 2) // 雜亂的地面幾乎每一列都有 LeastContrast
                    same++;
            }
            return seen == 0 || same >= seen * .85;
        }
        // 上下各兩個標籤高：堆在一起的兩三個標籤，邊緣也常常剛好對齊。
        int reach = band.Height * 2;
        return Goes(band.Y - 4 - reach, band.Y - 4) && Goes(band.Bottom + 4, band.Bottom + 4 + reach);
    }

    // 面板（物品欄、倉庫）的左右邊緣：貫穿畫面三成以上高度、幾乎每一列都有明顯變化的垂直直線。
    // 標籤的外框只有幾十個像素高；地面的紋理斷斷續續，連不成這麼長。方向不必一致：旁邊貼著亮色標籤時明暗會反過來。
    private static unsafe List<(int X, int Top, int Bottom)> Walls(Mat bgr)
    {
        // Clear 由實機畫面選定：24 時一張草地就有上千條假的線，80 時 8 張地面畫面合計 1 條，倉庫與合成面板的邊緣都還在。
        const int Step = 2, Clear = 80, Most = 30;
        int w = bgr.Width, h = bgr.Height, needed = (int)(h * .3);
        var found = new List<(int X, int Top, int Bottom)>();
        // 每一行正在進行中的一段：起點、最後一個相符的列、分數（不符的列扣兩分，扣完就中斷）。
        int[] start = new int[w], last = new int[w], score = new int[w];
        for (int y = 0; y < h + Step; y += Step)
        {
            byte* row = y < h ? (byte*)bgr.Ptr(y) : null;
            for (int x = 1; x < w - 1; x++)
            {
                if (row is not null)
                {
                    byte* a = row + (x - 1) * 3, b = row + (x + 1) * 3;
                    if (Math.Abs(b[0] - a[0]) + Math.Abs(b[1] - a[1]) + Math.Abs(b[2] - a[2]) >= Clear)
                    {
                        if (score[x] == 0)
                            start[x] = y;
                        (last[x], score[x]) = (y, Math.Min(Most, score[x] + 1));
                        continue;
                    }
                    if ((score[x] = Math.Max(0, score[x] - 2)) > 0)
                        continue;
                }
                if (last[x] - start[x] >= needed)
                    found.Add((x, start[x], last[x]));
                (start[x], last[x], score[x]) = (y, y, 0);
            }
        }
        return found;
    }

    // 底板的左右範圍（相對於 band.X）。底板最上與最下的幾列沒有筆畫，顏色從頭到尾一致；一離開底板就變成
    // 地面的顏色。從每個文字框往兩側走，連續幾行不一樣就是底板的盡頭，所以和地面有沒有紋理無關。
    private static unsafe List<(int From, int To)> Grounds(Mat bgr, Rect band, List<Rect> line, double em, bool[] lines)
    {
        int width = band.Width, rows = Math.Max(2, (int)Math.Round(band.Height * .09)), patience = Math.Max(3, (int)(em * .15));
        var above = new Vec3f[width];
        var below = new Vec3f[width];
        for (int y = 0; y < rows; y++)
        {
            byte* top = (byte*)bgr.Ptr(band.Y + y) + band.X * 3, bottom = (byte*)bgr.Ptr(band.Bottom - 1 - y) + band.X * 3;
            for (int x = 0; x < width; x++)
            {
                above[x] += new Vec3f(top[x * 3], top[x * 3 + 1], top[x * 3 + 2]) * (1f / rows);
                below[x] += new Vec3f(bottom[x * 3], bottom[x * 3 + 1], bottom[x * 3 + 2]) * (1f / rows);
            }
        }
        var found = new List<(int From, int To)>();
        foreach (var box in line)
        {
            // 偵測框兩側附近都有貫穿整塊底板的直線：就是標籤的外框。半透明的底板會透出明暗漸層，用顏色判斷不了盡頭。
            int? Line(int at, int inward)
            {
                for (int d = 0; d <= em * .45; d++)
                    foreach (int x in new[] { at - inward * d, at + inward * d })
                        if (x >= 0 && x < width && lines[x] && (d <= em * .3 || (x - at) * inward < 0))
                            return x;
                return null;
            }
            if (Line(box.X - band.X, 1) is { } leftLine && Line(box.Right - band.X - 1, -1) is { } rightLine && rightLine - leftLine > em * 1.4)
            {
                while (leftLine < rightLine && lines[leftLine])
                    leftLine++;
                while (rightLine > leftLine && lines[rightLine])
                    rightLine--;
                found.Add((leftLine, rightLine + 1));
                continue;
            }
            // 偵測框左右常比底板寬一點，參考顏色只取中段。
            int inset = Math.Min((int)(em * .6), box.Width / 4), a = Math.Clamp(box.X - band.X + inset, 0, width - 1), b = Math.Clamp(box.Right - band.X - inset, a + 1, width);
            var (up, upSpread) = Usual(above, a, b);
            var (down, downSpread) = Usual(below, a, b);
            // 上緣或下緣有一邊還是底板就算：緊貼著的上下標籤會蓋到其中一邊。
            bool Same(int x) => Apart(above[x], up) <= Math.Clamp(upSpread * 3, 20, 50) || Apart(below[x], down) <= Math.Clamp(downSpread * 3, 20, 50);
            int Walk(int x, int step, int end)
            {
                int kept = x;
                for (int other = 0; x != end; x += step)
                    if (Same(x))
                        (kept, other) = (x, 0);
                    else if (++other >= patience)
                        return kept;
                return kept;
            }
            found.Add((Walk(a, -1, -1), Walk(b - 1, 1, width) + 1));
        }
        // 同一塊底板上的幾個文字框（名稱中間有空格）合在一起；相鄰的兩塊底板各自分開。
        found.Sort();
        for (int i = found.Count - 1; i > 0; i--)
            if (found[i].From < found[i - 1].To - 2)
            {
                found[i - 1] = (found[i - 1].From, Math.Max(found[i - 1].To, found[i].To));
                found.RemoveAt(i);
            }
        return found;
    }

    private static float Apart(Vec3f a, Vec3f b) => Math.Max(Math.Abs(a.Item0 - b.Item0), Math.Max(Math.Abs(a.Item1 - b.Item1), Math.Abs(a.Item2 - b.Item2)));

    // 中位數顏色，與各行離它多遠的中位數。
    private static (Vec3f Colour, float Spread) Usual(Vec3f[] row, int from, int to)
    {
        float Middle(IEnumerable<float> v) => v.Order().ElementAt((to - from) / 2);
        var part = row[from..to];
        var colour = new Vec3f(Middle(part.Select(p => p.Item0)), Middle(part.Select(p => p.Item1)), Middle(part.Select(p => p.Item2)));
        return (colour, Middle(part.Select(p => Apart(p, colour))));
    }

    // 邊界的這一側緊接著一段沒有筆畫的留白（底板的內距或底板外的地面）。
    // 夠長的直筆（階、符）也可能貫穿底板，但旁邊緊鄰其他筆畫。
    private static unsafe bool Bare(Mat bgr, Rect band, int edge, int side)
    {
        int reach = Math.Max(2, band.Height / 9), changed = 0, seen = 0;
        for (int i = 2; i < 2 + reach; i++)
        {
            int x = band.X + edge + side * i;
            if (x < 0 || x >= bgr.Width)
                break;
            for (int y = band.Y + 1; y < band.Bottom; y++, seen++)
            {
                byte* above = (byte*)bgr.Ptr(y - 1) + x * 3, here = (byte*)bgr.Ptr(y) + x * 3;
                if (Math.Abs(above[0] - here[0]) + Math.Abs(above[1] - here[1]) + Math.Abs(above[2] - here[2]) > 90)
                    changed++;
            }
        }
        return changed <= seen * .03;
    }

    // 底板上下緣不明顯時（暗底標籤在暗地面上），改由文字筆畫的上下範圍推算；
    // 標籤的留白約為字高的 .22。
    private static unsafe (int Top, int Bottom) Fit(Mat bgr, List<Rect> line, int height, (int Top, int Bottom) band, bool seen)
    {
        var widest = line.MaxBy(b => b.Width);
        int inset = Math.Min((int)(height * .6), widest.Width / 4), reach = height / 2, first = Math.Max(0, band.Top - reach), last = Math.Min(bgr.Height, band.Bottom + reach);
        var spread = new int[last - first];
        for (int y = first; y < last; y++)
        {
            byte* row = (byte*)bgr.Ptr(y);
            int low = 255, high = 0;
            for (int x = Math.Max(0, widest.X + inset); x < Math.Min(bgr.Width, widest.Right - inset); x++)
            {
                int v = (row[x * 3] + 2 * row[x * 3 + 1] + row[x * 3 + 2]) >> 2;
                (low, high) = (Math.Min(low, v), Math.Max(high, v));
            }
            spread[y - first] = high - low;
        }
        int centre = (line.Min(b => b.Y) + line.Max(b => b.Bottom)) / 2 - first;
        double limit = spread.Skip(Math.Max(0, centre - height / 4)).Take(height / 2).Order().ElementAt(height / 4) * .5;
        int from = centre, to = centre;
        while (from > 0 && (spread[from - 1] > limit || from > 1 && spread[from - 2] > limit))
            from--;
        while (to < spread.Length - 1 && (spread[to + 1] > limit || to < spread.Length - 2 && spread[to + 2] > limit))
            to++;
        int ink = to - from + 1, pad = Math.Max(2, (int)Math.Round(ink * .22));
        var fitted = (Top: Math.Max(0, first + from - pad), Bottom: Math.Min(bgr.Height, first + to + 1 + pad));
        // 筆畫範圍不像一行字（整片亂紋）時不採用。
        bool sensible = ink >= height * .4 && ink <= height * 1.3 && from > 0 && to < spread.Length - 1;
        // 找到的邊緣若切過筆畫，那是字裡的橫筆而不是底板。
        bool crossed = first + from < band.Top - 1 || first + to > band.Bottom;
        return sensible && (!seen || crossed) ? fitted : band;
    }

    // 底板的上下緣：在文字框的上下邊附近，找幾乎橫貫整個文字寬度的顏色變化；找不到就用文字框。
    private static (int Top, int Bottom, bool Seen) Band(Mat bgr, List<Rect> line, int height)
    {
        int top = line.Min(b => b.Y), bottom = line.Max(b => b.Bottom);
        var widest = line.MaxBy(b => b.Width);
        int above = Math.Max(0, top - (int)(height * .45)), below = Math.Min(bgr.Height, bottom + (int)(height * .45));
        // 偵測框左右常比底板寬一點，只取中段。
        int inset = Math.Min((int)(height * .6), widest.Width / 4);
        using var strip = new Mat(bgr, new Rect(widest.X + inset, above, widest.Width - 2 * inset, below - above));
        using var turned = new Mat();
        Cv2.Transpose(strip, turned);
        // 轉置後「列」就是原圖的行，沿用同一個邊界搜尋。
        var edges = Edges(turned, new Rect(0, 0, turned.Width, turned.Height)).Select(e => (From: e.From + above, To: e.To + above)).ToArray();
        // 小字的偵測框會比底板還高，所以往內找到接近文字中心為止；取最靠近中心的邊，才是自己的底板。
        int centre = (top + bottom) / 2, core = height / 5;
        int? first = edges.Where(e => e.To <= centre - core).Select(e => (int?)e.To + 1).LastOrDefault();
        int? last = edges.Where(e => e.From >= centre + core).Select(e => (int?)e.From).FirstOrDefault();
        // 文字在底板裡垂直置中：只找到一側時，另一側取對稱的距離。
        if (first is null && last is null)
            return (top, bottom, false);
        bool both = first is not null && last is not null;
        first ??= top - (last - bottom);
        last ??= bottom + (top - first);
        int from = Math.Max(0, (int)first!), to = Math.Min(bgr.Height, (int)last!);
        return to - from >= height * .5 && to - from < height * 1.6 ? (from, to, both) : (top, bottom, false);
    }

    // 區域內每個「幾乎每一列都有水平顏色變化」的 x 範圍（框線的兩側合成一個）。
    private static unsafe List<(int From, int To)> Edges(Mat bgr, Rect area)
    {
        var edges = new List<(int, int)>();
        if (area.Width < 8 || area.Height < 5)
            return edges;
        int w = area.Width, h = area.Height;
        var difference = new byte[w * h];
        for (int y = 0; y < h; y++)
        {
            var row = new ReadOnlySpan<byte>((byte*)bgr.Ptr(area.Y + y) + area.X * 3, w * 3);
            for (int x = 1; x < w - 1; x++)
            {
                int a = (x - 1) * 3, b = (x + 1) * 3;
                int d = Math.Max(Math.Abs(row[a] - row[b]), Math.Max(Math.Abs(row[a + 1] - row[b + 1]), Math.Abs(row[a + 2] - row[b + 2])));
                difference[y * w + x] = (byte)d;
            }
        }
        int needed = (int)Math.Ceiling(h * RowsNeeded), margin = Math.Max(2, (int)Math.Round(h * Margin)), start = -1;
        for (int x = 1; x < w; x++)
        {
            int rows = 0, above = 0, below = 0;
            if (x < w - 1)
                for (int y = 0; y < h; y++)
                    if (difference[y * w + x] >= LeastContrast)
                    {
                        rows++;
                        if (y < margin)
                            above++;
                        else if (y >= h - margin)
                            below++;
                    }
            bool edge = rows >= needed && above >= margin - 1 && below >= margin - 1;
            if (edge && start < 0)
                start = x;
            else if (!edge && start >= 0)
            {
                if (edges.Count > 0 && start - edges[^1].Item2 <= 3)
                    edges[^1] = (edges[^1].Item1, x - 1);
                else
                    edges.Add((start, x - 1));
                start = -1;
            }
        }
        return edges;
    }
}
