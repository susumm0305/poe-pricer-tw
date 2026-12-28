using OpenCvSharp;

namespace PoeTw.Core.Ground;

// 自動讀取模式：兩次完整辨識之間，標籤隨鏡頭移動；以標籤本身的影像在附近找到它的新位置。
// 找不到（被撿走、換地圖、開啟視窗）就立即不再回報。T：標籤附帶的內容（估價）。
public sealed class GroundTracker<T> : IDisposable
{
    private const int Shrink = 2; // 以半解析度的灰階影像追蹤
    private const int Reach = 34; // 預測位置周圍的搜尋範圍（半解析度像素）
    private const double SameAt = .72; // 樣板相關係數

    private sealed class Target(T value, Rect box, Mat patch)
    {
        public T Value = value;
        public Point2d At = new(box.X, box.Y); // 完整解析度
        public Size Size = box.Size;
        public Mat Patch = patch;
        public int Missed;
    }

    private List<Target> targets = [];
    private Point2d speed; // 上一步的整體位移（完整解析度）

    // 開始追蹤以來累積的鏡頭位移；完整辨識需要數百毫秒，用它把舊畫面的座標換算到現在。
    public Point2d Travelled { get; private set; }
    public int Count => targets.Count;

    public static Mat Shrunk(Mat bgr)
    {
        using var gray = new Mat();
        Cv2.CvtColor(bgr, gray, ColorConversionCodes.BGR2GRAY);
        var small = new Mat();
        Cv2.Resize(gray, small, new Size(bgr.Width / Shrink, bgr.Height / Shrink), 0, 0, InterpolationFlags.Area);
        return small;
    }

    // seen：完整辨識的結果與它所用的畫面（半解析度）；travelled：擷取那張畫面時的 Travelled。
    public void Replace(Mat seen, IEnumerable<(T Value, Rect Box)> found, Point2d travelled)
    {
        var moved = Travelled - travelled;
        var fresh = new List<Target>();
        foreach (var (value, box) in found)
        {
            var small = new Rect(box.X / Shrink, box.Y / Shrink, box.Width / Shrink, box.Height / Shrink).Intersect(new Rect(0, 0, seen.Width, seen.Height));
            if (small.Width < 8 || small.Height < 5)
                continue;
            using var part = new Mat(seen, small);
            fresh.Add(new(value, new Rect((int)(box.X + moved.X), (int)(box.Y + moved.Y), box.Width, box.Height), part.Clone()));
        }
        Clear();
        targets = fresh;
    }

    // 下一張畫面：每個標籤的新外框。
    public IReadOnlyList<(T Value, Rect Box)> Step(Mat small)
    {
        var moves = new Point2d?[targets.Count];
        for (int i = 0; i < targets.Count; i++)
            moves[i] = Find(small, targets[i], speed);
        // 鏡頭移動時所有標籤的位移幾乎相同；取中位數當整體位移。
        var known = moves.OfType<Point2d>().ToArray();
        if (known.Length > 0)
        {
            speed = new(Middle(known.Select(k => k.X)), Middle(known.Select(k => k.Y)));
            Travelled += speed;
        }
        else
            speed = default;
        var shown = new List<(T, Rect)>();
        for (int i = 0; i < targets.Count; i++)
        {
            var t = targets[i];
            if (moves[i] is { } move)
            {
                t.At += move;
                t.Missed = 0;
            }
            else
            {
                // 一步找不到可能是角色或特效剛好擋住：隨整體移動一步，再找不到就消失。
                t.At += speed;
                t.Missed++;
            }
            if (t.Missed < 2)
                shown.Add((t.Value, new Rect((int)Math.Round(t.At.X), (int)Math.Round(t.At.Y), t.Size.Width, t.Size.Height)));
        }
        foreach (var gone in targets.Where(t => t.Missed >= 2))
            gone.Patch.Dispose();
        targets.RemoveAll(t => t.Missed >= 2);
        return shown;
    }

    private static Point2d? Find(Mat small, Target t, Point2d expected)
    {
        int x = (int)Math.Round((t.At.X + expected.X) / Shrink), y = (int)Math.Round((t.At.Y + expected.Y) / Shrink);
        var area = new Rect(x - Reach, y - Reach, t.Patch.Width + 2 * Reach, t.Patch.Height + 2 * Reach).Intersect(new Rect(0, 0, small.Width, small.Height));
        if (area.Width < t.Patch.Width || area.Height < t.Patch.Height)
            return null;
        using var where = new Mat(small, area);
        using var result = new Mat();
        Cv2.MatchTemplate(where, t.Patch, result, TemplateMatchModes.CCoeffNormed);
        Cv2.MinMaxLoc(result, out _, out double best, out _, out Point at);
        if (!(best >= SameAt))
            return null;
        // 拋物線內插到次像素，避免半解析度的誤差逐步累積。
        double Refine(double before, double middle, double after) => 2 * middle - before - after is > 1e-6 and var d ? Math.Clamp((after - before) / (2 * d), -.5, .5) : 0;
        double dx = at.X > 0 && at.X < result.Width - 1 ? Refine(result.At<float>(at.Y, at.X - 1), best, result.At<float>(at.Y, at.X + 1)) : 0;
        double dy = at.Y > 0 && at.Y < result.Height - 1 ? Refine(result.At<float>(at.Y - 1, at.X), best, result.At<float>(at.Y + 1, at.X)) : 0;
        return new((area.X + at.X + dx) * Shrink - t.At.X, (area.Y + at.Y + dy) * Shrink - t.At.Y);
    }

    private static double Middle(IEnumerable<double> values)
    {
        var sorted = values.Order().ToArray();
        return sorted[sorted.Length / 2];
    }

    // 換地圖、失去焦點、切換遊戲：全部忘掉。
    public void Clear()
    {
        foreach (var t in targets)
            t.Patch.Dispose();
        targets = [];
    }

    public void Dispose() => Clear();
}
