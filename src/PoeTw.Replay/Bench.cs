using System.Globalization;
using System.Text.Json.Nodes;
using OpenCvSharp;
using PoeTw.Core;
using PoeTw.Core.Ground;
using PoeTw.Core.Names;

namespace PoeTw.Replay;

// 以附真值的畫面計算驗收指標（docs/tw/ACCEPTANCE.md）。
public sealed record Truth(string Text, string? English, int Count, Rect Box, int Height);

public sealed class Score
{
    public int Labels, Priced, Right, Wrong, Shown;
    public List<double> Offsets { get; } = [];
    public List<double> Milliseconds { get; } = [];
    public Dictionary<string, int> Missed { get; } = [];
    public List<string> Errors { get; } = [];

    public double Coverage => Priced == 0 ? 1 : (double)(Right + Wrong) / Priced;
    public double WrongRate => Shown == 0 ? 0 : (double)Wrong / Shown;
    public double Correct => Priced == 0 ? 1 : (double)Right / Priced;
    public double Offset95 => Percentile(Offsets, .95);

    public static double Percentile(IEnumerable<double> values, double at)
    {
        var sorted = values.Order().ToArray();
        return sorted.Length == 0 ? 0 : sorted[Math.Min(sorted.Length - 1, (int)Math.Ceiling(at * sorted.Length) - 1)];
    }

    // 市場上有價格的英文名稱（make_scenes.py 寫在場景資料夾的 market.txt）；空的時候每個名稱都算。
    public HashSet<string> Market { get; init; } = [];

    public void Add(IReadOnlyList<Truth> truth, IReadOnlyList<(Rect Box, string English, int Count, string Text)> shown, IReadOnlyList<GroundText>? all = null)
    {
        Labels += truth.Count;
        Shown += shown.Count;
        var taken = new HashSet<int>();
        foreach (var t in truth.Where(t => t.English is not null))
        {
            Priced++;
            int at = Enumerable.Range(0, shown.Count).Where(i => !taken.Contains(i) && Inside(t.Box, shown[i].Box)).DefaultIfEmpty(-1).First();
            if (at < 0)
            {
                var why = all?.FirstOrDefault(a => Inside(t.Box, a.Box) || Inside(a.Box, t.Box));
                string reason = why is null ? "未偵測" : why.Match.Doubt switch { Doubt.Unclear => "辨識不可靠", Doubt.SameName => "同名多物", _ => "未對應到名稱" };
                Missed[reason] = Missed.GetValueOrDefault(reason) + 1;
                if (why is not null)
                    Errors.Add($"未顯示（{reason}）：{t.Text} 讀成 {why.Text} [{why.Match.Rival} {why.Match.Margin:0.0}]");
                continue;
            }
            taken.Add(at);
            var s = shown[at];
            if (s.English == t.English && s.Count == t.Count)
            {
                Right++;
                Offsets.Add(Math.Sqrt(Math.Pow(s.Box.X + s.Box.Width / 2.0 - t.Box.X - t.Box.Width / 2.0, 2) + Math.Pow(s.Box.Y + s.Box.Height / 2.0 - t.Box.Y - t.Box.Height / 2.0, 2)));
            }
            else
            {
                Wrong++;
                Errors.Add($"錯誤：{t.Text} 標成 {s.English} ×{s.Count}（讀成 {s.Text}）");
            }
        }
        // 標在非物品上的價格也是錯誤標價。
        for (int i = 0; i < shown.Count; i++)
            if (!taken.Contains(i))
            {
                // 「地圖」「金幣」是官方物品名稱，但市場上沒有價格，程式不會顯示任何東西。
                if (Market.Count > 0 && !Market.Contains(shown[i].English))
                    continue;
                Wrong++;
                Errors.Add($"多出的標價：{shown[i].English}（讀成 {shown[i].Text}）");
            }
    }

    private static bool Inside(Rect outer, Rect inner)
    {
        int x = inner.X + inner.Width / 2, y = inner.Y + inner.Height / 2;
        return x >= outer.X && x < outer.Right && y >= outer.Y && y < outer.Bottom;
    }

    public JsonObject Json() => new()
    {
        ["labels"] = Labels, ["priced"] = Priced, ["shown"] = Shown, ["right"] = Right, ["wrong"] = Wrong,
        ["correct"] = Math.Round(Correct, 4), ["coverage"] = Math.Round(Coverage, 4), ["wrongRate"] = Math.Round(WrongRate, 4),
        ["offset95"] = Math.Round(Offset95, 1), ["millisecondsMedian"] = Math.Round(Percentile(Milliseconds, .5)), ["milliseconds95"] = Math.Round(Percentile(Milliseconds, .95)),
        ["missed"] = new JsonObject(Missed.Select(m => KeyValuePair.Create(m.Key, (JsonNode?)m.Value))),
    };

    public override string ToString() => string.Create(CultureInfo.InvariantCulture,
        $"標籤 {Labels}，有價 {Priced}，正確 {Right}（{Correct:P1}），涵蓋率 {Coverage:P1}，錯誤標價 {Wrong}（{WrongRate:P2}），座標誤差 p95 {Offset95:0.0}px，耗時中位數 {Percentile(Milliseconds, .5):0}ms／p95 {Percentile(Milliseconds, .95):0}ms，未顯示 {string.Join("、", Missed.Select(m => $"{m.Key} {m.Value}"))}");
}

public static class Bench
{
    // docs/tw/ACCEPTANCE.md 的 A1～A4；門檻只能照文件，不得在此放寬。
    public static IEnumerable<string> Below(Score s, bool dense)
    {
        if (s.WrongRate > .005)
            yield return $"A1 錯誤標價率 {s.WrongRate:P2} > 0.5 %";
        if (s.Coverage < (dense ? .90 : .95))
            yield return $"{(dense ? "A3" : "A2")} 涵蓋率 {s.Coverage:P1} < {(dense ? 90 : 95)} %";
        if (s.Offset95 > 6)
            yield return $"A4 座標誤差 p95 {s.Offset95:0.0}px > 6px";
    }

    public static (GameId Game, Truth[] Labels) Load(string json)
    {
        var node = JsonNode.Parse(File.ReadAllText(json))!;
        return ((string)node["game"]! == "poe1" ? GameId.Poe1 : GameId.Poe2,
            node["labels"]!.AsArray().Select(l => new Truth((string)l!["text"]!, (string?)l["english"], (int)l["count"]!, new Rect((int)l["x"]!, (int)l["y"]!, (int)l["w"]!, (int)l["h"]!), (int)l["px"]!)).ToArray());
    }

    public static Score Still(string folder, Func<GameId, GroundReader> readers, int height, bool list, Action<Mat, GroundScan>? seen = null)
    {
        var market = Path.Combine(folder, "market.txt");
        var score = new Score { Market = File.Exists(market) ? File.ReadLines(market).ToHashSet(StringComparer.OrdinalIgnoreCase) : [] };
        foreach (var file in Directory.GetFiles(folder, "*.png").Order())
        {
            var (game, truth) = Load(Path.ChangeExtension(file, ".json"));
            using var image = Cv2.ImRead(file);
            var scan = readers(game).Read(image, height);
            score.Milliseconds.Add(scan.DetectMilliseconds + scan.ReadMilliseconds);
            seen?.Invoke(image, scan);
            score.Add(truth, scan.Texts.Where(t => t.Item is not null && Priceable(t)).Select(t => (t.Box, t.Item!.Name.English, t.Item.Count, t.Text)).ToArray(), scan.Texts);
        }
        if (list)
            foreach (var e in score.Errors)
                Console.WriteLine("  " + e);
        return score;
    }

    // 滑鼠指向物品的說明視窗：名稱、堆疊數、等級、品質、汙染全部正確才算對。
    public static Score Tooltips(string folder, Func<GameId, GroundReader> readers, int height, bool list, Action<Mat, GroundScan>? seen = null)
    {
        var score = new Score();
        foreach (var file in Directory.GetFiles(folder, "*.png").Order())
        {
            var node = JsonNode.Parse(File.ReadAllText(Path.ChangeExtension(file, ".json")))!;
            var reader = readers((string)node["game"]! == "poe1" ? GameId.Poe1 : GameId.Poe2);
            var t = node["tooltip"]!;
            using var image = Cv2.ImRead(file);
            var scan = reader.Read(image, height);
            score.Milliseconds.Add(scan.DetectMilliseconds + scan.ReadMilliseconds);
            seen?.Invoke(image, scan);
            var found = ItemTooltip.Find(scan.Lines, reader.Matcher.Index, new Point((int)t["pointer"]![0]!, (int)t["pointer"]![1]!));
            score.Labels++;
            score.Priced++;
            string wanted = $"{t["english"]} ×{t["count"]} 等級 {t["level"]} 品質 {t["quality"]} 汙染 {(bool)t["corrupted"]!}".ToLowerInvariant();
            if (found is null)
            {
                score.Missed["未找到"] = score.Missed.GetValueOrDefault("未找到") + 1;
                score.Errors.Add($"{Path.GetFileName(file)} 未找到：{wanted}（讀到 {string.Join("｜", scan.Texts.Select(x => x.Text).Take(12))}）");
                continue;
            }
            score.Shown++;
            string got = $"{found.Title.Item!.Name.English} ×{found.Count} 等級 {found.GemLevel} 品質 {found.GemQuality} 汙染 {found.Corrupted}".ToLowerInvariant();
            if (got == wanted && found.Title.Base == (string?)t["base"])
                score.Right++;
            else
            {
                score.Wrong++;
                score.Errors.Add($"{Path.GetFileName(file)} 錯誤：{wanted} {t["base"]} 讀成 {got} {found.Title.Base}");
            }
        }
        if (list)
            foreach (var e in score.Errors)
                Console.WriteLine("  " + e);
        return score;
    }

    // 與程式顯示價格的規則一致：裝備基底與傳奇名稱（合成畫面沒有第二行）不算有價格。
    private static bool Priceable(GroundText t) => !t.Item!.Name.Unique && !GroundRules.Equipment(t.Item.Name.Class);
}
