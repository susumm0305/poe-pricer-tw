using System.IO.Compression;
using System.Text.Json.Nodes;
using OpenCvSharp;
using PoeTw.Core;
using PoeTw.Core.Desecration;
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

    private static IEnumerable<JsonNode> Frames(string folder, string kind = "ground") =>
        File.ReadLines(Path.Combine(folder, "events.jsonl")).Select(l => JsonNode.Parse(l)!).Where(e => (string?)e["kind"] == kind && (string?)e["frame"] is { } f && File.Exists(Path.Combine(folder, f)));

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

    // 褻瀆三選一：重讀面板，逐個選項比較文字、候選階級與沒有確認的原因。
    // 當時沒認出面板的畫面只會留在地面標籤的紀錄裡，所以也看一遍。
    public static JsonObject CompareReveals(string path, Func<GameId, bool, GroundReader> readers, RevealReader reveal, ModTable table, int height)
    {
        string folder = Open(path);
        int same = 0, changed = 0, lost = 0, gained = 0, panels = 0;
        Reveal? Now(JsonNode e)
        {
            using var image = Cv2.ImRead(Path.Combine(folder, (string)e["frame"]!));
            bool chinese = (string)e["language"]! != "en";
            return reveal.Read(image, readers(GameId.Poe2, chinese).Read(image, height).Lines, chinese, () => table);
        }
        static string[] Options(JsonNode report) => [.. report["options"]!.AsArray().Select(o =>
        {
            string why = string.Concat(new[] { ("partial", "，有一行認不出"), ("numberMissing", "，漏數字"), ("shifted", "，漏了一行"), ("unsure", "，數字不確定") }.Where(f => (bool?)o![f.Item1] == true).Select(f => f.Item2));
            string tiers = string.Join("；", o!["candidates"]!.AsArray().Select(c => $"T{string.Join('/', c!["tiers"]!.AsArray())} {c["pool"]} {c["gods"]} {string.Join(", ", c["ranges"]!.AsArray())}".Replace("  ", " ")));
            return $"{string.Join(" / ", o["rows"]!.AsArray().Select(r => (string)r!["text"]!))} → {(tiers.Length > 0 ? tiers : "沒有候選")}{why}";
        })];
        foreach (var e in Frames(folder, "desecration"))
        {
            panels++;
            if ((string?)e["dataContent"] != table.Content)
                Console.WriteLine($"{e["frame"]} 當時的詞綴表是 {e["dataPatch"]}，現在用 {table.Patch}，階級可能因此不同");
            string[] before = Options(e), after = Now(e) is { } found ? Options(found.Report(null, [])) : [];
            for (int i = 0; i < Math.Max(before.Length, after.Length); i++)
            {
                string? was = before.ElementAtOrDefault(i), now = after.ElementAtOrDefault(i);
                if (was == now)
                {
                    same++;
                    continue;
                }
                if (now is null) lost++; else if (was is null) gained++; else changed++;
                Console.WriteLine($"{e["frame"]} 選項 {i + 1} {(now is null ? "不再辨識" : was is null ? "新辨識" : "結果改變")}：\n  當時 {was ?? "—"}\n  現在 {now ?? "—"}");
            }
        }
        foreach (var e in Frames(folder).Where(e => (string)e["game"]! == "poe2"))
            if (Now(e) is { } found)
            {
                gained += found.Result.Groups.Length;
                Console.WriteLine($"{e["frame"]} 當時沒認出褻瀆面板，現在讀到：\n  {string.Join("\n  ", Options(found.Report(null, [])))}");
            }
            else if (reveal.Missed is { } missed)
                Console.WriteLine($"{e["frame"]} 有靈魂之井的標題或按鈕，但沒有讀到選項（{missed.Veto?.ToString() ?? "認得的行太少"}）：{string.Join(" | ", missed.Rows.Select(r => r.Text))}，另有 {missed.Unknown} 行");
        Console.WriteLine($"褻瀆面板 {panels} 張：選項相同 {same}、改變 {changed}、不再辨識 {lost}、新辨識 {gained}");
        return new() { ["panels"] = panels, ["same"] = same, ["changed"] = changed, ["lost"] = lost, ["gained"] = gained };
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
