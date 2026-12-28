using System.Text.Json.Nodes;
using OpenCvSharp;
using PoeTw.Core;
using PoeTw.Core.Ground;
using PoeTw.Core.Names;

namespace PoeTw.Tests;

public class GroundTests
{
    // 有紋理的地面加上數個標籤，鏡頭每步移動 (dx, dy)。
    private static Mat Scene(Mat ground, IReadOnlyList<Rect> labels, Point camera)
    {
        var view = new Mat(ground, new Rect(camera.X, camera.Y, 1280, 720)).Clone();
        for (int i = 0; i < labels.Count; i++)
        {
            var b = new Rect(labels[i].X - camera.X, labels[i].Y - camera.Y, labels[i].Width, labels[i].Height);
            Cv2.Rectangle(view, b, new Scalar(10, 10, 10), -1);
            Cv2.PutText(view, "Item " + (char)('A' + i) + (i * 37), new Point(b.X + 8, b.Bottom - 9), HersheyFonts.HersheySimplex, .7, new Scalar(200, 230, 170), 2);
        }
        return view;
    }

    private static Mat Ground()
    {
        using var noise = new Mat(100, 160, MatType.CV_8UC3);
        var random = new Random(7);
        for (int y = 0; y < noise.Rows; y++)
            for (int x = 0; x < noise.Cols; x++)
                noise.Set(y, x, new Vec3b((byte)random.Next(20, 110), (byte)random.Next(20, 110), (byte)random.Next(20, 110)));
        var big = new Mat();
        Cv2.Resize(noise, big, new Size(3200, 2000), 0, 0, InterpolationFlags.Cubic);
        return big;
    }

    // A5、A6：每秒 600 像素、每秒 15 張（每步 40 像素），途中變向；標籤拿掉後兩步內消失。
    [Fact]
    public void LabelsAreFollowedAndForgotten()
    {
        using var ground = Ground();
        var labels = new[] { new Rect(700, 500, 150, 34), new Rect(900, 640, 170, 34), new Rect(1100, 760, 160, 34) };
        var camera = new Point(300, 300);
        using var tracker = new GroundTracker<int>();
        using (var first = Scene(ground, labels, camera))
        using (var small = GroundTracker<int>.Shrunk(first))
            tracker.Replace(small, labels.Select((l, i) => (i, new Rect(l.X - camera.X, l.Y - camera.Y, l.Width, l.Height))), tracker.Travelled);
        var errors = new List<double>();
        for (int step = 0; step < 24; step++)
        {
            camera += step < 8 ? new Point(32, 24) : step < 16 ? new Point(-24, -32) : new Point(40, 0);
            using var view = Scene(ground, labels, camera);
            using var small = GroundTracker<int>.Shrunk(view);
            var found = tracker.Step(small);
            Assert.Equal(3, found.Count);
            errors.AddRange(found.Select(f => Math.Sqrt(Math.Pow(f.Box.X - labels[f.Value].X + camera.X, 2) + Math.Pow(f.Box.Y - labels[f.Value].Y + camera.Y, 2))));
        }
        Assert.True(errors.Order().ElementAt((int)(errors.Count * .95)) <= 12, $"p95 {errors.Order().ElementAt((int)(errors.Count * .95)):0.0}px");
        using var empty = Scene(ground, [], camera);
        using var gone = GroundTracker<int>.Shrunk(empty);
        tracker.Step(gone);
        Assert.Empty(tracker.Step(gone));
    }

    [Fact]
    public void TagsNeverCoverLabelsOrEachOther()
    {
        var labels = Enumerable.Range(0, 5).SelectMany(row => Enumerable.Range(0, 3).Select(col => new Rect(400 + col * 210, 300 + row * 34, 206, 32))).ToArray();
        var tags = TagLayout.Place(labels.Select(l => (l, new Size(80, 32))).ToArray(), labels, new Size(1280, 720));
        var placed = tags.OfType<Rect>().ToArray();
        Assert.True(placed.Length >= 10);
        Assert.All(placed, t => Assert.All(labels, l => Assert.True(t.Intersect(l) is var o && o.Width * o.Height <= 3 * 80)));
        for (int i = 0; i < placed.Length; i++)
            for (int j = i + 1; j < placed.Length; j++)
                Assert.True(placed[i].Intersect(placed[j]) is var o && o.Width * o.Height <= 3 * 80);
    }

    // 左右都被標籤夾住的：放到附近的空地，不蓋住任何標籤或其他價格牌。
    [Fact]
    public void ALabelWithoutRoomBesideItGetsATagNearby()
    {
        var labels = Enumerable.Range(0, 5).SelectMany(row => Enumerable.Range(0, 3).Select(col => new Rect(400 + col * 210, 300 + row * 34, 206, 32))).ToArray();
        var places = TagLayout.Place(labels.Select(l => (l, new Size(80, 32))).ToArray(), labels, new Size(1280, 720));
        var taken = new List<Rect>([.. labels, .. places.OfType<Rect>()]);
        var blocked = labels.Zip(places).Where(p => p.Second is null).Select(p => p.First).ToArray();
        Assert.NotEmpty(blocked);
        foreach (var label in blocked)
        {
            var others = taken.ToArray();
            var spot = Assert.NotNull(TagLayout.Near(label, new Size(200, 32), taken, new Size(1280, 720)));
            Assert.All(others, t => Assert.True(spot.Intersect(t) is var o && o.Width * o.Height <= 3 * 200));
        }
    }

    // 辨識模型會輸出罕用字（兩個 char 的字）；曾使整次讀取中斷。
    [Fact]
    public void ARareCharacterDoesNotEndTheReading()
    {
        foreach (var c in "神𠀀石")
            Assert.Equal(1, ZhText.Width(c.ToString()).Length);
        Assert.NotNull(ZhText.Key("神聖石𠀀"));
    }

    // A7：有市場價格的兌換類物品都能由繁中名稱對應回同一個英文名稱；同名多物是遊戲本身的歧義，逐項列出。
    [Theory]
    [InlineData("poe1", "poe1")]
    [InlineData("poe2", "poe2")]
    public void EveryPricedNameIsFoundByItsChineseName(string code, string file)
    {
        var data = NameData.Load(Path.Combine(AppContext.BaseDirectory, "data", $"names-{file}.json"));
        var index = new NameIndex(data, chinese: true);
        var byEnglish = data.Items.ToLookup(i => i.English, StringComparer.OrdinalIgnoreCase);
        var priced = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "fixtures", "priced-names.json")))![code]!.AsArray().Select(n => (string)n!).ToArray();
        var missing = priced.Where(n => !byEnglish.Contains(n)).ToArray();
        Assert.Empty(missing.Except(Known));
        var twins = priced.Except(missing).Where(n => byEnglish[n].All(i => index.Exact(ZhText.Key(i.Chinese)).Select(e => e.English).Distinct(StringComparer.OrdinalIgnoreCase).Count() != 1)).ToArray();
        Assert.True(twins.Length <= 20, string.Join(", ", twins));
        // 按住 Alt（快速鍵 Alt+F）時，繁中客戶端的物品名稱是英文。
        Assert.Empty(priced.Except(missing).Where(n => index.Exact(ZhText.Key(n)).Select(e => e.English).Distinct(StringComparer.OrdinalIgnoreCase).Count() != 1));
    }

    // 名稱資料裡沒有的市場名稱：POE1 的瓦爾＋變異寶石組合（poe.ninja 自訂的寫法）。
    private static readonly string[] Known = [];
}
