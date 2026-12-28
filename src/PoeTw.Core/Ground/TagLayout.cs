using OpenCvSharp;

namespace PoeTw.Core.Ground;

// 價格牌的位置：優先放在標籤右側，其次左側，再往外找空位；不蓋住任何標籤或其他價格牌，
// 也不越過它們：隔著別的標籤，看起來就像是那個物品的價格。
public static class TagLayout
{
    private const int Gap = 4;

    public static Rect?[] Place(IReadOnlyList<(Rect Label, Size Tag)> wanted, IReadOnlyList<Rect> labels, Size screen)
    {
        var placed = new Rect?[wanted.Count];
        var taken = new List<Rect>(labels);
        // 靠近畫面中央（角色）的先放。
        foreach (int i in Enumerable.Range(0, wanted.Count).OrderBy(i => Math.Abs(wanted[i].Label.X + wanted[i].Label.Width / 2 - screen.Width / 2) + Math.Abs(wanted[i].Label.Y + wanted[i].Label.Height / 2 - screen.Height / 2)))
        {
            var (label, tag) = wanted[i];
            int y = label.Y + (label.Height - tag.Height) / 2;
            foreach (var spot in Spots(label, tag, y))
            {
                if (spot.X < 0 || spot.Right > screen.Width || spot.Y < 0 || spot.Bottom > screen.Height || taken.Any(t => t != label && Overlap(t, Way(label, spot))))
                    continue;
                placed[i] = spot;
                taken.Add(spot);
                break;
            }
        }
        return placed;
    }

    // 從標籤邊緣到價格牌外側的整段範圍。
    private static Rect Way(Rect label, Rect spot) => spot.X >= label.Right ? spot with { X = label.Right, Width = spot.Right - label.Right } : spot with { Width = label.X - spot.X };

    private static IEnumerable<Rect> Spots(Rect label, Size tag, int y)
    {
        yield return new(label.Right + Gap, y, tag.Width, tag.Height);
        yield return new(label.X - Gap - tag.Width, y, tag.Width, tag.Height);
        // 左右都有緊貼的標籤：沿同一列往外找，最多三個價格牌的寬度。
        for (int step = tag.Width / 2; step <= tag.Width * 3; step += tag.Width / 2)
        {
            yield return new(label.Right + Gap + step, y, tag.Width, tag.Height);
            yield return new(label.X - Gap - tag.Width - step, y, tag.Width, tag.Height);
        }
    }

    // 上下緊貼的標籤列允許 3 像素的重疊（價格牌可比標籤略高）。
    private static bool Overlap(Rect a, Rect b) => Math.Min(a.Right, b.Right) - Math.Max(a.X, b.X) > 0 && Math.Min(a.Bottom, b.Bottom) - Math.Max(a.Y, b.Y) > 3;
}
