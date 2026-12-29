using OpenCvSharp;

namespace PoeTw.Core.Desecration;

// 面板上方的物品格：量物品圖有幾格高，用來排除不可能的底材（頭盔 2 格、胸甲 3 格、長杖 4 格）。
// 依據（遊戲 1.0.1.2.2 的 624 張官方底材圖）：圖的高度 1 格 .75–.96、2 格 1.04–1.95、3 格 2.51–2.96、4 格 3.76–3.97，彼此不重疊。
// 量到的高度落在兩種之間時兩種都保留；格子或底色與預期不同時不判斷。
public static class ItemSlot
{
    // 物品圖有幾格高（連續值）。title、confirm：面板標題與按鈕的中心。量不出來時為 null。
    public static double? Measure(Mat bgr, Point2d title, Point2d confirm)
    {
        double span = confirm.Y - title.Y;
        var area = new Rect((int)(confirm.X - .13 * span), (int)(title.Y + .035 * span), (int)(.26 * span), (int)(.455 * span)).Intersect(new Rect(0, 0, bgr.Width, bgr.Height));
        if (area.Width < 40 || area.Height < 70)
            return null;
        using var part = new Mat(bgr, area);
        using var empty = Background(part);
        // 格子的內緣：藍色的底，正好 2×4 格。
        int[] columns = [.. Enumerable.Range(0, empty.Width).Where(x => Cv2.CountNonZero(empty.Col(x)) >= .25 * empty.Height)];
        if (columns.Length < 20)
            return null;
        using var wide = new Mat(empty, new Rect(columns[0], 0, columns[^1] - columns[0] + 1, empty.Height));
        int[] rows = [.. Enumerable.Range(0, wide.Height).Where(y => Cv2.CountNonZero(wide.Row(y)) >= .7 * wide.Width)];
        if (rows.Length < 4)
            return null;
        using var slot = new Mat(wide, new Rect(0, rows[0], wide.Width, rows[^1] - rows[0] + 1));
        // 畫面比 1080p 小時細節會糊在一起，量不準。
        if (slot.Height < 200 || Math.Abs((double)slot.Width / slot.Height - .5) > .04 || Math.Abs(slot.Height / span - .39) > .02)
            return null;
        // 物品是最大的一塊；手套、靴子這種分開的幾塊也算，底紋的雜點不算。
        // 除了不像底色的像素，與格子左右邊緣的實際底色差太多的也是物品（暗藍色的裝備很像底色）。
        using var item = new Mat();
        Cv2.BitwiseNot(slot, item);
        using var picture = new Mat(part, new Rect(columns[0], rows[0], slot.Width, slot.Height));
        using var other = Unlike(picture, slot);
        Cv2.BitwiseOr(item, other, item);
        // 最外側是格子的框線。
        int border = Math.Max(1, (int)Math.Round(slot.Width * .03));
        item.ColRange(0, border).SetTo(Scalar.Black);
        item.ColRange(item.Width - border, item.Width).SetTo(Scalar.Black);
        Cv2.MorphologyEx(item, item, MorphTypes.Open, Cv2.GetStructuringElement(MorphShapes.Rect, new Size(2, 2)));
        using var labels = new Mat();
        using var stats = new Mat();
        using var centres = new Mat();
        int count = Cv2.ConnectedComponentsWithStats(item, labels, stats, centres);
        var parts = Enumerable.Range(1, Math.Max(0, count - 1)).Select(i => (Top: stats.At<int>(i, 1), Bottom: stats.At<int>(i, 1) + stats.At<int>(i, 3), Area: stats.At<int>(i, 4))).ToArray();
        if (parts.Length == 0 || parts.Max(p => p.Area) is var largest && largest < .015 * slot.Width * slot.Height)
            return null;
        var kept = parts.Where(p => p.Area >= .06 * largest).ToArray();
        return (kept.Max(p => p.Bottom) - kept.Min(p => p.Top)) / (slot.Height / 4.0);
    }

    private const int Near = 26;

    // 與底色的差距：底色取左右邊緣（物品圖很少碰到）底色像素的中位數。
    private static Mat Unlike(Mat picture, Mat empty)
    {
        int edge = Math.Max(2, picture.Width / 16);
        var colour = new Vec3b();
        for (int channel = 0; channel < 3; channel++)
        {
            var values = new List<byte>();
            for (int y = picture.Height / 20; y < picture.Height * 19 / 20; y++)
                for (int x = 1; x < edge; x++)
                    foreach (int at in new[] { x, picture.Width - 1 - x })
                        if (empty.At<byte>(y, at) != 0)
                            values.Add(picture.At<Vec3b>(y, at)[channel]);
            values.Sort();
            colour[channel] = values.Count == 0 ? (byte)0 : values[values.Count / 2];
        }
        var far = new Mat();
        Cv2.InRange(picture, new Scalar(colour.Item0 - Near, colour.Item1 - Near, colour.Item2 - Near), new Scalar(colour.Item0 + Near, colour.Item1 + Near, colour.Item2 + Near), far);
        Cv2.BitwiseNot(far, far);
        return far;
    }

    // 暗藍色的底。不能裝備的物品是紅底，深褐色的木頭在上面分不出來（官方圖測試有 2 % 會量錯），所以不判斷。
    private static Mat Background(Mat bgr)
    {
        var channels = Cv2.Split(bgr);
        try
        {
            using var other = new Mat();
            using var above = new Mat();
            using var low = new Mat();
            Cv2.Max(channels[1], channels[2], other);
            Cv2.Subtract(channels[0], other, above);
            Cv2.Threshold(above, above, 8, 255, ThresholdTypes.Binary);
            Cv2.Threshold(other, low, 75, 255, ThresholdTypes.BinaryInv);
            var blue = new Mat();
            Cv2.BitwiseAnd(above, low, blue);
            return blue;
        }
        finally
        {
            foreach (var c in channels)
                c.Dispose();
        }
    }

    // 可能的格數；null：不判斷。
    public static int[]? Heights(double? measured) => measured switch
    {
        null or < .5 or > 4.15 => null,
        < 1 => [1],
        < 1.3 => [1, 2],
        < 2.1 => [2],
        < 2.4 => [2, 3],
        < 3.1 => [3],
        < 3.6 => [3, 4],
        _ => [4],
    };
}
