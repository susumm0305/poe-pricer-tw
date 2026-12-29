using System.Text.Json.Nodes;
using OpenCvSharp;
using PoeTw.Core;
using PoeTw.Core.Desecration;
using PoeTw.Core.Ground;
using PoeTw.Core.Names;
using PoeTw.Core.Ocr;
using PoeTw.Replay;

// 用法見 docs/tw/DEVELOPMENT.md。
var options = new Dictionary<string, string>();
var words = new List<string>();
foreach (var a in args)
    if (a.StartsWith("--"))
        options[a.Split('=')[0][2..]] = a.Contains('=') ? a[(a.IndexOf('=') + 1)..] : "true";
    else
        words.Add(a);

string data = options.GetValueOrDefault("data", Path.Combine(AppContext.BaseDirectory, "data", "tw"));
string models = options.GetValueOrDefault("models", OcrModels.Folder);
int threads = int.Parse(options.GetValueOrDefault("threads", "2")), workers = int.Parse(options.GetValueOrDefault("workers", "3")), height = int.Parse(options.GetValueOrDefault("height", "544"));

// 只檢查資料，不需要辨識模型。
if (words.FirstOrDefault() == "mods")
{
    var table = ModTable.Load(words.ElementAtOrDefault(1) ?? Path.Combine(data, ModTable.FileName));
    int bad = 0;
    foreach (bool chinese in new[] { true, false })
    {
        var outcome = ModCheck.Run(table, chinese);
        Console.WriteLine($"{(chinese ? "繁中" : "英文")}：{table.Entries.Length} 條詞綴、{outcome.Options} 個選項，單一階級 {100.0 * outcome.Single / outcome.Options:0.0} %，錯誤 {outcome.Wrong.Count}");
        foreach (var w in outcome.Wrong.Take(20))
            Console.WriteLine("  " + w);
        bad += outcome.Wrong.Count;
        foreach (var damage in Enum.GetValues<ModCheck.Damage>())
        {
            var hurt = ModCheck.Damaged(table, chinese, damage);
            Console.WriteLine($"  有一行{damage switch { ModCheck.Damage.Lost => "漏讀", ModCheck.Damage.Garbled => "認不出", _ => "少一位數" }}：仍顯示單一階級 {hurt.Single}／{hurt.Options}，其中錯誤 {hurt.Wrong.Count}");
            foreach (var w in hurt.Wrong.Take(6))
                Console.WriteLine("    " + w);
            bad += hurt.Wrong.Count;
        }
    }
    return bad == 0 ? 0 : 2;
}

using var detector = new LineDetector(Path.Combine(models, OcrModels.Detector), threads);
using var recognizer = new TextRecognizer(Path.Combine(models, OcrModels.Recognizer));
var readers = new Dictionary<(GameId, bool), GroundReader>();
GroundReader In(GameId game, bool chinese)
{
    if (!readers.TryGetValue((game, chinese), out var reader))
        readers[(game, chinese)] = reader = new GroundReader(detector, recognizer, new LabelMatcher(new NameIndex(NameData.Load(Path.Combine(data, $"names-{game.Code()}.json")), chinese)), workers);
    return reader;
}
GroundReader Reader(GameId game) => In(game, chinese: true);

switch (words.FirstOrDefault())
{
    case "bench":
        var report = new JsonObject();
        bool passed = true;
        var mods = ModTable.Load(Path.Combine(data, ModTable.FileName));
        var reveal = new RevealReader(detector, recognizer);
        var elsewhere = new WellScore();
        foreach (var folder in Directory.GetDirectories(words[1]).Order())
        {
            if (Path.GetFileName(folder).Contains("well"))
            {
                var wells = Wells.Run(folder, chinese => In(GameId.Poe2, chinese), reveal, mods, height, options.ContainsKey("list"));
                Console.WriteLine($"{Path.GetFileName(folder)}：{wells}");
                report[Path.GetFileName(folder)] = wells.Json();
                foreach (var miss in wells.Below())
                {
                    passed = false;
                    Console.WriteLine($"  未達標：{miss}");
                }
                continue;
            }
            var score = folder.EndsWith("tooltip") ? Bench.Tooltips(folder, Reader, height, options.ContainsKey("list"), Wells.Elsewhere(elsewhere, reveal, mods)) : Bench.Still(folder, Reader, height, options.ContainsKey("list"), Wells.Elsewhere(elsewhere, reveal, mods));
            Console.WriteLine($"{Path.GetFileName(folder)}：{score}");
            report[Path.GetFileName(folder)] = score.Json();
            foreach (var miss in Bench.Below(score, dense: !Path.GetFileName(folder).EndsWith("sparse")))
            {
                passed = false;
                Console.WriteLine($"  未達標：{miss}");
            }
        }
        if (elsewhere.Pictures > 0)
        {
            Console.WriteLine($"其他場景中的褻瀆判斷：{elsewhere}");
            report["elsewhere"] = elsewhere.Json();
            foreach (var miss in elsewhere.Below())
            {
                passed = false;
                Console.WriteLine($"  未達標：{miss}");
            }
        }
        if (options.TryGetValue("json", out var file))
            File.WriteAllText(file, report.ToJsonString(new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
        return passed || !options.ContainsKey("gate") ? 0 : 2;
    case "session":
        // 有「改變」或「不再辨識」時回傳 3，讓腳本知道這次修改影響了舊結果。
        var difference = SessionReplay.Compare(words[1], In, height);
        var reveals = SessionReplay.CompareReveals(words[1], In, new RevealReader(detector, recognizer), ModTable.Load(options.GetValueOrDefault("mods") ?? Path.Combine(data, ModTable.FileName)), height);
        return new[] { difference, reveals }.Sum(d => (int)d["changed"]! + (int)d["lost"]!) == 0 ? 0 : 3;
    case "adopt":
        SessionReplay.Adopt(words[1], words[2], words[3]);
        return 0;
    case "draw":
        // 把偵測到的外框與比對結果畫在圖上：綠＝有對應物品，紅＝沒有。
        using (var image = Cv2.ImRead(words[1]))
        {
            var scan = Reader(options.GetValueOrDefault("game", "poe2") == "poe1" ? GameId.Poe1 : GameId.Poe2).Read(image, height);
            foreach (var t in scan.Texts)
            {
                Cv2.Rectangle(image, t.Box, t.Item is null ? new Scalar(0, 0, 255) : new Scalar(0, 255, 0), 1);
                Console.WriteLine($"{t.Box} {t.Text} → {t.Item?.Name.English ?? t.Match.Doubt.ToString()} {t.Confidence:0.00} {t.Match.Margin:0.0}");
            }
            Cv2.ImWrite(words[2], image);
        }
        return 0;
    default:
        Console.WriteLine("poe-tw-replay bench <畫面資料夾> [--list] [--json=結果.json] [--height=544] [--threads=2] [--workers=3] [--gate]");
        Console.WriteLine("poe-tw-replay session <診斷 ZIP> [--mods=詞綴表.json]   以目前的程式重讀診斷畫面（標籤與褻瀆選項），列出與當時不同的結果");
        Console.WriteLine("poe-tw-replay adopt <診斷 ZIP> <f0001.jpg> <資料夾>   把一張診斷畫面加入回歸測試");
        Console.WriteLine("poe-tw-replay mods [desecration-poe2.json]              檢查褻瀆詞綴表：每一條詞綴的每個邊界都要推得出正確階級");
        Console.WriteLine("poe-tw-replay draw <圖片> <輸出圖片> [--game=poe1|poe2]");
        return 1;
}
