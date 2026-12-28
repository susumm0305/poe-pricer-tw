using System.Text.Json.Nodes;
using OpenCvSharp;
using PoeTw.Core;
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

using var detector = new LineDetector(Path.Combine(models, OcrModels.Detector), threads);
using var recognizer = new TextRecognizer(Path.Combine(models, OcrModels.Recognizer));
var readers = new Dictionary<GameId, GroundReader>();
GroundReader Reader(GameId game)
{
    if (!readers.TryGetValue(game, out var reader))
        readers[game] = reader = new GroundReader(detector, recognizer, new LabelMatcher(new NameIndex(NameData.Load(Path.Combine(data, $"names-{game.Code()}.json")), chinese: true)), workers);
    return reader;
}

switch (words.FirstOrDefault())
{
    case "bench":
        var report = new JsonObject();
        bool passed = true;
        foreach (var folder in Directory.GetDirectories(words[1]).Order())
        {
            var score = Bench.Still(folder, Reader, height, options.ContainsKey("list"));
            Console.WriteLine($"{Path.GetFileName(folder)}：{score}");
            report[Path.GetFileName(folder)] = score.Json();
            foreach (var miss in Bench.Below(score, dense: Path.GetFileName(folder).EndsWith("dense")))
            {
                passed = false;
                Console.WriteLine($"  未達標：{miss}");
            }
        }
        if (options.TryGetValue("json", out var file))
            File.WriteAllText(file, report.ToJsonString(new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
        return passed || !options.ContainsKey("gate") ? 0 : 2;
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
        Console.WriteLine("poe-tw-replay draw <圖片> <輸出圖片> [--game=poe1|poe2]");
        return 1;
}
