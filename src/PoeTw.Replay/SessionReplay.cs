using System.IO.Compression;
using System.Text.Json.Nodes;
using OpenCvSharp;
using PoeTw.Core;
using PoeTw.Core.Diagnostics;
using PoeTw.Core.Ground;

namespace PoeTw.Replay;

// 重現一次診斷：以目前的程式重讀當時保存的畫面，與當時的結果逐個標籤比較。
public static class SessionReplay
{
    private sealed record Seen(Rect Box, string? English, int Count, string Text);

    // 診斷 ZIP 展開到暫存資料夾；已展開的資料夾直接使用。
    public static string Open(string path)
    {
        if (Directory.Exists(path))
            return path;
        var folder = Path.Combine(Path.GetTempPath(), "poe-tw-replay", Path.GetFileNameWithoutExtension(path));
        if (Directory.Exists(folder))
            Directory.Delete(folder, true);
        ZipFile.ExtractToDirectory(path, folder);
        return folder;
    }

    private static IEnumerable<JsonNode> Frames(string folder) =>
        File.ReadLines(Path.Combine(folder, "events.jsonl")).Select(l => JsonNode.Parse(l)!).Where(e => (string?)e["kind"] == "ground" && (string?)e["frame"] is { } f && File.Exists(Path.Combine(folder, f)));

    public static JsonObject Compare(string path, Func<GameId, bool, GroundReader> readers, int height)
    {
        string folder = Open(path);
        int same = 0, changed = 0, lost = 0, gained = 0, frames = 0;
        var before = new List<double>();
        var after = new List<double>();
        foreach (var e in Frames(folder))
        {
            frames++;
            using var image = Cv2.ImRead(Path.Combine(folder, (string)e["frame"]!));
            var scan = readers((string)e["game"]! == "poe1" ? GameId.Poe1 : GameId.Poe2, (string)e["language"]! != "en").Read(image, height);
            before.Add((double)e["detectMs"]! + (double)e["readMs"]!);
            after.Add(scan.DetectMilliseconds + scan.ReadMilliseconds);
            var old = e["labels"]!.AsArray().Select(l => new Seen(new((int)l!["x"]!, (int)l["y"]!, (int)l["w"]!, (int)l["h"]!), (string?)l["english"], (int)l["count"]!, (string)l["text"]!)).Where(o => !Blackened(o.Box, image.Size())).ToArray();
            var now = scan.Texts.Where(t => !Blackened(t.Box, image.Size())).Select(t => new Seen(t.Box, t.Item?.Name.English, t.Item?.Count ?? 1, t.Text)).ToList();
            foreach (var o in old.Where(o => o.English is not null))
            {
                var n = now.Where(n => Overlap(n.Box, o.Box) > .4).MaxBy(n => Overlap(n.Box, o.Box));
                if (n is not null)
                    now.Remove(n);
                if (n?.English == o.English && n?.Count == o.Count)
                    same++;
                else
                {
                    string what = n?.English is null ? "不再辨識" : "結果改變";
                    if (n?.English is null) lost++; else changed++;
                    Console.WriteLine($"{e["frame"]} {what}：{o.Text}（{o.English} ×{o.Count}）→ {n?.Text ?? "—"}（{n?.English ?? "—"} ×{n?.Count ?? 0}）");
                }
            }
            foreach (var n in now.Where(n => n.English is not null))
            {
                gained++;
                Console.WriteLine($"{e["frame"]} 新辨識：{n.Text}（{n.English} ×{n.Count}）");
            }
        }
        Console.WriteLine($"畫面 {frames} 張：相同 {same}、改變 {changed}、不再辨識 {lost}、新辨識 {gained}；耗時中位數 {Score.Percentile(before, .5):0} → {Score.Percentile(after, .5):0} ms（當時的電腦與現在不同時不可比較）");
        return new() { ["frames"] = frames, ["same"] = same, ["changed"] = changed, ["lost"] = lost, ["gained"] = gained };
    }

    // 保存的畫面塗黑了聊天與隊伍區域：碰到塗黑處的標籤當時是完整的，現在不是，不能比較。
    private static bool Blackened(Rect box, Size picture) => SessionRecorder.Masked.Any(m =>
        box.X < (m.X + m.Width) * picture.Width && box.Right > m.X * picture.Width && box.Y < (m.Y + m.Height) * picture.Height && box.Bottom > m.Y * picture.Height);

    private static double Overlap(Rect a, Rect b)
    {
        var both = a & b;
        return both.Width <= 0 || both.Height <= 0 ? 0 : (double)both.Width * both.Height / Math.Min(a.Width * a.Height, b.Width * b.Height);
    }

    // 把診斷裡的一張畫面變成回歸測試案例：圖片與「當時讀到的內容」寫成 bench 的真值格式，再由人工改成正確答案。
    public static void Adopt(string path, string frame, string target)
    {
        string folder = Open(path);
        var e = Frames(folder).FirstOrDefault(f => (string)f["frame"]! == frame) ?? throw new ArgumentException($"診斷裡沒有這張畫面：{frame}");
        Directory.CreateDirectory(target);
        string name = $"{Path.GetFileNameWithoutExtension(path)}-{Path.GetFileNameWithoutExtension(frame)}";
        using var image = Cv2.ImRead(Path.Combine(folder, frame));
        Cv2.ImWrite(Path.Combine(target, name + ".png"), image);
        var labels = new JsonArray([.. e["labels"]!.AsArray().Where(l => !Blackened(new((int)l!["x"]!, (int)l["y"]!, (int)l["w"]!, (int)l["h"]!), image.Size())).Select(l => (JsonNode)new JsonObject
        {
            ["text"] = (string)l!["text"]!, ["english"] = (string?)l["english"], ["count"] = (int)l["count"]!, ["x"] = (int)l["x"]!, ["y"] = (int)l["y"]!, ["w"] = (int)l["w"]!, ["h"] = (int)l["h"]!, ["px"] = (int)((int)l["h"]! / 1.4),
        })]);
        File.WriteAllText(Path.Combine(target, name + ".json"), new JsonObject { ["game"] = (string)e["game"]!, ["labels"] = labels }.ToJsonString(new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
        Console.WriteLine($"已加入 {Path.Combine(target, name)}.json；請對照圖片把內容改成正確答案（非物品的 english 寫 null）。");
    }
}
