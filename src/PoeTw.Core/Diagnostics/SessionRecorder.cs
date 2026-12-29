using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenCvSharp;
using PoeTw.Core.Ground;
using PoeTw.Core.Market;

namespace PoeTw.Core.Diagnostics;

// 一次診斷：由使用者開始與停止，只寫在本機，不上傳。
//   events.jsonl：每行一筆事件（辨識結果、面板、效能、紀錄檔、問題回報）
//   f0001.jpg…：少量遊戲畫面，聊天與隊伍區域塗黑
//   info.json、摘要.md；停止時打包成一個 ZIP。
// 大小與張數有上限；寫檔在背景進行，來不及時捨棄畫面而不是拖慢遊戲。
public sealed class SessionRecorder : IDisposable
{
    public const int MostFrames = 160, KeptZips = 5;
    public const long MostBytes = 300L * 1024 * 1024;

    private static readonly JsonSerializerOptions Compact = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private static readonly JsonSerializerOptions Indented = new(Compact) { WriteIndented = true };

    private readonly string root;
    private readonly StreamWriter events;
    private readonly Lock gate = new();
    private readonly TimeProvider time;
    private readonly BlockingCollection<(string File, Mat Picture)> pictures = new(3);
    private readonly Thread writer;
    private readonly SessionSummary summary = new();
    private DateTimeOffset pictureAt = DateTimeOffset.MinValue;
    private int frames;
    private long bytes;
    private TimeSpan processor = Process.GetCurrentProcess().TotalProcessorTime;
    private long processorAt = Stopwatch.GetTimestamp();
    private bool finished;

    public DateTimeOffset Started { get; }
    public string Folder { get; }
    public SessionSummary Summary => summary;

    // root：診斷資料夾；info：版本、聯盟、解析度等環境資料。
    public SessionRecorder(string root, JsonObject info, TimeProvider? time = null)
    {
        this.root = root;
        this.time = time ?? TimeProvider.System;
        Started = this.time.GetUtcNow();
        Folder = Path.Combine(root, "診斷-" + Started.ToLocalTime().ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture));
        Directory.CreateDirectory(Folder);
        info["started"] = Started.ToString("o");
        info["masked"] = new JsonArray([.. Masked.Select(m => (JsonNode)new JsonArray(m.X, m.Y, m.Width, m.Height))]);
        File.WriteAllText(Path.Combine(Folder, "info.json"), info.ToJsonString(Indented));
        events = new StreamWriter(Path.Combine(Folder, "events.jsonl"), false, new UTF8Encoding(false)) { AutoFlush = true };
        writer = new Thread(WritePictures) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "Diagnostics" };
        writer.Start();
    }

    // 不存入畫面的區域（占畫面的比例）：左下的聊天、左上的隊伍成員。
    public static readonly Rect2d[] Masked = [new(0, .30, .28, .60), new(0, 0, .13, .30)];

    public static bool IsMasked(Rect box, Size picture) =>
        Masked.Any(m => m.Contains(new Point2d((box.X + box.Width / 2.0) / picture.Width, (box.Y + box.Height / 2.0) / picture.Height)));

    public void Reading(GroundReading reading, Mat bgr, GameId game, string language, bool byKey)
    {
        bool doubtful = reading.Prices.Any(p => p.Reason is NoPrice.Unclear or NoPrice.SameName);
        var frame = Picture(bgr, TimeSpan.FromSeconds(byKey ? 2 : doubtful ? 8 : 25));
        summary.Add(reading);
        Write("ground", new JsonObject
        {
            ["game"] = game.Code(), ["language"] = language, ["byKey"] = byKey, ["frame"] = frame, ["width"] = bgr.Width, ["height"] = bgr.Height,
            ["detectMs"] = Math.Round(reading.Scan.DetectMilliseconds), ["readMs"] = Math.Round(reading.Scan.ReadMilliseconds),
            ["labels"] = new JsonArray([.. reading.Prices.Where(p => !IsMasked(p.Label.Box, bgr.Size())).Select(p => (JsonNode)Label(p))]),
        });
    }

    // margin：沒有第二個候選時為無限大，寫成 null。
    private static JsonObject Label(GroundPrice p)
    {
        var l = p.Label;
        var o = new JsonObject
        {
            ["x"] = l.Box.X, ["y"] = l.Box.Y, ["w"] = l.Box.Width, ["h"] = l.Box.Height, ["text"] = l.Text, ["confidence"] = Math.Round(l.Confidence, 3), ["ms"] = Math.Round(l.Milliseconds, 1),
            ["english"] = l.Item?.Name.English, ["count"] = l.Item?.Count ?? 1, ["margin"] = double.IsFinite(l.Match.Margin) ? Math.Round(l.Match.Margin, 1) : null, ["rival"] = l.Match.Rival, ["reason"] = p.Reason.ToString(),
        };
        if (p.Quote is { } q)
            (o["low"], o["divine"], o["category"], o["priceAt"], o["listings"]) = (Math.Round(p.Low, 4), Math.Round(p.Divine, 6), q.Category, q.At.ToString("o"), q.Listings);
        return o;
    }

    public void Hovered(TooltipPrice p)
    {
        summary.Seen(p.Shown ? "滑鼠指向查價" : "滑鼠指向查價（無價格）");
        Write("hover", new JsonObject
        {
            ["text"] = p.Item.Title.Text, ["english"] = p.Item.Title.Item?.Name.English, ["count"] = p.Item.Count, ["level"] = p.Item.GemLevel, ["quality"] = p.Item.GemQuality,
            ["corrupted"] = p.Item.Corrupted, ["reason"] = p.Reason.ToString(), ["low"] = p.Low, ["high"] = p.High, ["priceAt"] = p.Quote?.At.ToString("o"),
        });
    }

    // 遊戲面板（祭祀、倉庫、換界石…）：讀到什麼、顯示了幾個價格。
    public void Panel(string name, string description, int prices, int unknown, Mat? bgr)
    {
        summary.Seen(name);
        Write("panel", new JsonObject { ["name"] = name, ["prices"] = prices, ["unknown"] = unknown, ["description"] = description, ["frame"] = bgr is null ? null : Picture(bgr, TimeSpan.FromSeconds(6), mask: false) });
    }

    // 靈魂之井的三選一。report：資料版本、原文、候選與沒有確認的原因（Reveal.Report）。
    // 畫面照樣塗黑聊天與隊伍，只留下面板本身，離線才能重讀。
    public void Desecration(JsonObject report, Mat bgr)
    {
        summary.Seen("褻瀆三選一（POE2）");
        var data = report.DeepClone().AsObject();
        Rect panel = default;
        foreach (var box in data["options"]!.AsArray().Select(o => o!["box"]!.AsArray()))
        {
            var r = new Rect((int)box[0]!, (int)box[1]!, (int)box[2]!, (int)box[3]!);
            panel = panel == default ? r : panel | r;
        }
        // 標題在選項上方約 20 個字高處，按鈕在下方。
        int em = Math.Max(12, (int)(data["options"]!.AsArray().Min(o => (int)o!["box"]![3]! / (double)Math.Max(1, o["rows"]!.AsArray().Count)))) ;
        // 左右只到面板的框（半寬約 14 個字），外面可能是聊天。
        int half = Math.Min(Math.Max(panel.Width / 2 + em, em * 8), em * 14);
        panel = new Rect(panel.X + panel.Width / 2 - half, panel.Y - em * 24, half * 2, panel.Height + em * 28 + em / 2) & new Rect(0, 0, bgr.Width, bgr.Height);
        (data["width"], data["height"], data["frame"]) = (bgr.Width, bgr.Height, Picture(bgr, TimeSpan.FromSeconds(2), keep: panel));
        Write("desecration", data);
    }

    // 使用者按下「回報問題」：無論間隔都存下畫面。
    public void Problem(Mat? bgr)
    {
        summary.Problems++;
        Write("problem", new JsonObject { ["frame"] = bgr is null ? null : Picture(bgr, TimeSpan.Zero) });
    }

    public void Log(string line)
    {
        line = Anonymous(line);
        summary.Log(line);
        Write("log", new JsonObject { ["text"] = line });
    }

    // 使用者資料夾路徑含有 Windows 帳號名稱。
    public static string Anonymous(string text)
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (home.Length > 3)
            text = text.Replace(home, "%USERPROFILE%", StringComparison.OrdinalIgnoreCase);
        return System.Text.RegularExpressions.Regex.Replace(text, @"(?i)([a-z]:\\users\\)[^\\/""]+", "$1…");
    }

    // 本程式的處理器與記憶體用量；每次呼叫間的平均。fps：畫面更新率（量得到時），paused：量測時暫停讀取。
    public void Performance(double? fps = null, bool paused = false)
    {
        using var p = Process.GetCurrentProcess();
        var now = Stopwatch.GetTimestamp();
        double seconds = Stopwatch.GetElapsedTime(processorAt, now).TotalSeconds, cpu = seconds <= 0 ? 0 : (p.TotalProcessorTime - processor).TotalSeconds / seconds / Environment.ProcessorCount * 100;
        (processor, processorAt) = (p.TotalProcessorTime, now);
        double memory = p.WorkingSet64 / 1048576.0;
        summary.Performance(cpu, memory, fps, paused);
        Write("performance", new JsonObject { ["cpuPercent"] = Math.Round(cpu, 2), ["memoryMb"] = Math.Round(memory), ["fps"] = fps is { } f ? Math.Round(f, 1) : null, ["paused"] = paused });
    }

    private void Write(string kind, JsonObject data)
    {
        data["at"] = time.GetUtcNow().ToString("o");
        data["kind"] = kind;
        try
        {
            lock (gate)
                if (!finished)
                    events.WriteLine(data.ToJsonString(Compact));
        }
        catch (IOException)
        {
            // 磁碟滿了：少一筆紀錄，不影響標價。
        }
    }

    // mask：整張畫面時塗黑聊天與隊伍區域；只存面板那一塊時不需要。
    // keep：塗黑範圍內仍要保留的面板。
    private string? Picture(Mat bgr, TimeSpan apart, bool mask = true, Rect? keep = null)
    {
        var now = time.GetUtcNow();
        lock (gate)
        {
            if (finished || now - pictureAt < apart || frames >= MostFrames || Interlocked.Read(ref bytes) >= MostBytes)
                return null;
            var name = $"f{frames + 1:0000}.jpg";
            var copy = bgr.Clone();
            foreach (var m in mask ? Masked : [])
                Cv2.Rectangle(copy, new Rect((int)(m.X * copy.Width), (int)(m.Y * copy.Height), (int)(m.Width * copy.Width), (int)(m.Height * copy.Height)), Scalar.Black, -1);
            if (keep is { Width: > 0, Height: > 0 } panel)
            {
                using var from = new Mat(bgr, panel);
                using var to = new Mat(copy, panel);
                from.CopyTo(to);
            }
            if (!pictures.TryAdd((Path.Combine(Folder, name), copy)))
            {
                copy.Dispose();
                return null;
            }
            frames++;
            pictureAt = now;
            return name;
        }
    }

    private void WritePictures()
    {
        foreach (var (file, picture) in pictures.GetConsumingEnumerable())
            using (picture)
                try
                {
                    Cv2.ImEncode(".jpg", picture, out var data, new ImageEncodingParam(ImwriteFlags.JpegQuality, 95), new ImageEncodingParam((ImwriteFlags)7 /* IMWRITE_JPEG_SAMPLING_FACTOR 4:4:4 */, 0x111111));
                    File.WriteAllBytes(file, data);
                    Interlocked.Add(ref bytes, data.Length);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or OpenCVException)
                {
                    Write("log", new JsonObject { ["text"] = "畫面沒有寫入：" + e.Message });
                }
    }

    // 停止：寫摘要、打包、刪掉展開的資料夾與過舊的 ZIP。回傳 ZIP 的路徑。
    public string Finish(IReadOnlyList<string> mechanics)
    {
        lock (gate)
            if (finished)
                throw new InvalidOperationException("診斷已經停止");
        pictures.CompleteAdding();
        writer.Join(TimeSpan.FromSeconds(30));
        lock (gate)
        {
            finished = true;
            events.Dispose();
        }
        File.WriteAllText(Path.Combine(Folder, "摘要.md"), summary.Text(Started, time.GetUtcNow(), frames, mechanics));
        var zip = Folder + ".zip";
        ZipFile.CreateFromDirectory(Folder, zip, CompressionLevel.Fastest, includeBaseDirectory: false);
        Directory.Delete(Folder, recursive: true);
        Prune(root);
        return zip;
    }

    public static void Prune(string root)
    {
        foreach (var old in Directory.GetFiles(root, "診斷-*.zip").OrderDescending(StringComparer.Ordinal).Skip(KeptZips))
            File.Delete(old);
    }

    // 「清除診斷資料」：只刪本功能產生的檔案。
    // single：單次診斷（一張圖與一份 JSON）的資料夾，其中的檔案都是本程式寫的。
    public static int Clear(string root, string? single = null)
    {
        int n = 0;
        if (Directory.Exists(single))
            foreach (var file in Directory.GetFiles(single).Where(f => Path.GetExtension(f) is ".png" or ".jpg" or ".json"))
                (n, _) = (n + 1, Try(() => File.Delete(file)));
        if (!Directory.Exists(root))
            return n;
        foreach (var zip in Directory.GetFiles(root, "診斷-*.zip"))
            (n, _) = (n + 1, Try(() => File.Delete(zip)));
        foreach (var folder in Directory.GetDirectories(root, "診斷-*"))
            (n, _) = (n + 1, Try(() => Directory.Delete(folder, recursive: true)));
        return n;
    }

    private static bool Try(Action act)
    {
        try
        {
            act();
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            finished = true;
            events.Dispose();
        }
        if (!pictures.IsAddingCompleted)
            pictures.CompleteAdding();
    }
}
