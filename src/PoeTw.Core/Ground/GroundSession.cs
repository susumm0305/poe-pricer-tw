using System.Diagnostics;
using OpenCvSharp;
using PoeTw.Core.Market;

namespace PoeTw.Core.Ground;

// 完整辨識一次的結果；診斷模式記錄它。
public sealed record GroundReading(DateTimeOffset At, GroundScan Scan, IReadOnlyList<GroundPrice> Prices);

// 地面標價的流程，不含擷取與繪圖。
//   Once：一張畫面 → 所有標籤的估價（按鍵讀取）。
//   Advance：連續的畫面 → 追蹤中的價格（自動讀取）；完整辨識在背景執行，期間仍持續追蹤。
public sealed class GroundSession(Func<GroundReader?> reader, Func<MarketBook?> book, Func<GroundOptions> options, TimeProvider time) : IDisposable
{
    private readonly GroundTracker<GroundPrice> tracker = new();
    private Task<(GroundReading Reading, Mat Small, Point2d Travelled)?>? reading;
    private DateTimeOffset readAt;
    private Mat? before; // 上次開始辨識時的畫面
    private int generation;
    private (GroundReading Reading, Point2d Travelled)? latest;

    // 最近一次完整辨識的結果。
    public GroundReading? Latest => latest?.Reading;

    // 最近一次辨識到的所有標籤（含沒有價格的），換算到目前畫面；價格牌不可蓋住它們。
    public IReadOnlyList<Rect> Around
    {
        get
        {
            if (latest is not { } l)
                return [];
            var moved = tracker.Travelled - l.Travelled;
            return [.. l.Reading.Scan.Texts.Select(t => new Rect((int)(t.Box.X + moved.X), (int)(t.Box.Y + moved.Y), t.Box.Width, t.Box.Height))];
        }
    }

    // 每次完整辨識結束（背景執行緒）。
    public event Action<GroundReading, Mat>? Read;

    // 兩次完整辨識的最短間隔；畫面沒有變化時放寬為 IdleEvery。
    public TimeSpan Every { get; set; } = TimeSpan.FromMilliseconds(400);
    public TimeSpan IdleEvery { get; set; } = TimeSpan.FromSeconds(2);
    public int DetectHeight { get; set; } = 544;

    public GroundReading? Once(Mat bgr)
    {
        if (reader() is not { } r)
            return null;
        return Priced(r.Read(bgr, DetectHeight), book(), bgr);
    }

    // 讀到的標籤 → 估價；bgr：讀取時的畫面，交給診斷紀錄。
    public GroundReading Priced(GroundScan scan, MarketBook? prices, Mat bgr)
    {
        var o = options();
        var result = new GroundReading(time.GetUtcNow(), scan, scan.Texts.Select(t => GroundValuer.Value(t, prices, o)).ToArray());
        Read?.Invoke(result, bgr);
        return result;
    }

    public IReadOnlyList<(GroundPrice Price, Rect Box)> Advance(Mat bgr)
    {
        using var small = GroundTracker<GroundPrice>.Shrunk(bgr);
        var shown = tracker.Step(small);
        if (reading is { IsCompleted: true } done)
        {
            reading = null;
            if (done is { IsCompletedSuccessfully: true, Result: { } r })
            {
                using (r.Small)
                    tracker.Replace(r.Small, r.Reading.Prices.Where(p => p.Shown).Select(p => (p, p.Label.Box)), r.Travelled);
                latest = (r.Reading, r.Travelled);
                shown = tracker.Step(small);
            }
            else if (done.Exception is { } e)
                throw e.GetBaseException();
        }
        var now = time.GetUtcNow();
        if (reading is null && now - readAt >= Every && (now - readAt >= IdleEvery || Changed(small)))
        {
            readAt = now;
            before?.Dispose();
            before = small.Clone();
            var picture = bgr.Clone();
            var seen = small.Clone();
            var travelled = tracker.Travelled;
            int started = generation;
            reading = Task.Run<(GroundReading, Mat, Point2d)?>(() =>
            {
                using (picture)
                    if (Once(picture) is { } reading && started == Volatile.Read(ref generation))
                        return (reading, seen, travelled);
                seen.Dispose();
                return null;
            });
        }
        return shown;
    }

    // 與上次辨識時的畫面相比有沒有明顯變化；靜止的畫面不必重讀。
    private bool Changed(Mat small)
    {
        if (before is null || before.Size() != small.Size())
            return true;
        using var a = new Mat();
        using var b = new Mat();
        Cv2.Resize(before, a, new Size(160, 90), 0, 0, InterpolationFlags.Area);
        Cv2.Resize(small, b, new Size(160, 90), 0, 0, InterpolationFlags.Area);
        using var difference = new Mat();
        Cv2.Absdiff(a, b, difference);
        using var mask = new Mat();
        Cv2.Threshold(difference, mask, 18, 255, ThresholdTypes.Binary);
        return Cv2.CountNonZero(mask) > 160 * 90 * .004;
    }

    // 換地圖、失去焦點、切換遊戲或關閉：忘掉所有價格，進行中的辨識作廢。
    public void Reset()
    {
        Interlocked.Increment(ref generation);
        tracker.Clear();
        latest = null;
        before?.Dispose();
        before = null;
        readAt = default;
    }

    public void Dispose()
    {
        Reset();
        tracker.Dispose();
    }
}
