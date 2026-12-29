using System.Text.Json.Nodes;
using OpenCvSharp;
using PoeTw.Core;
using PoeTw.Core.Desecration;
using PoeTw.Core.Ground;

namespace PoeTw.Replay;

// 褻瀆三選一的評分（docs/tw/ACCEPTANCE.md 的 C3、C6、C7）。門檻只能照文件，不得在此放寬。
public sealed class WellScore
{
    public int Panels, Found, Options, Contained, Single, SingleWrong, Guessed, GuessedWrong, False, Pictures, Again;
    public List<double> Milliseconds { get; } = [];
    public List<string> Errors { get; } = [];

    public double WrongRate => Single == 0 ? 0 : (double)SingleWrong / Single;
    public double Containing => Options == 0 ? 1 : (double)Contained / Options;

    public IEnumerable<string> Below()
    {
        if (False > 0)
            yield return $"C3 把 {False} 張不是面板的畫面當成褻瀆面板";
        if (WrongRate > .005)
            yield return $"C6 單一階級錯誤率 {WrongRate:P2} > 0.5 %";
        if (Containing < .97)
            yield return $"C7 正確階級在候選之內 {Containing:P1} < 97 %";
        if (Panels == 0 && Score.Percentile(Milliseconds, .5) is > 10 and var extra)
            yield return $"C10 沒有面板時多花 {extra:0.0} ms > 10 ms";
    }

    public JsonObject Json() => new()
    {
        ["pictures"] = Pictures, ["panels"] = Panels, ["found"] = Found, ["options"] = Options, ["contained"] = Containing, ["single"] = Single, ["singleWrong"] = SingleWrong,
        ["guessed"] = Guessed, ["guessedWrong"] = GuessedWrong, ["false"] = False, ["readAgain"] = Again, ["medianMs"] = Score.Percentile(Milliseconds, .5), ["p95Ms"] = Score.Percentile(Milliseconds, .95),
    };

    public override string ToString() => Panels == 0
        ? $"畫面 {Pictures} 張（沒有面板），誤判 {False}，判斷耗時中位數 {Score.Percentile(Milliseconds, .5):0.0} ms"
        : $"面板 {Panels}，找到 {Found}；選項 {Options}，正確階級在候選內 {Containing:P1}；單一階級 {Single}（{(double)Single / Math.Max(1, Options):P0}），錯 {SingleWrong}（{WrongRate:P2}）；列出多個 {Guessed}，漏掉正確的 {GuessedWrong}；放大重讀 {Again} 次，額外耗時中位數 {Score.Percentile(Milliseconds, .5):0} ms、p95 {Score.Percentile(Milliseconds, .95):0} ms";
}

public static class Wells
{
    public static WellScore Run(string folder, Func<bool, GroundReader> readers, RevealReader reveal, ModTable table, int height, bool list)
    {
        var score = new WellScore();
        foreach (var file in Directory.GetFiles(folder, "*.png").Order())
        {
            var well = JsonNode.Parse(File.ReadAllText(Path.ChangeExtension(file, ".json")))!["well"]!;
            bool chinese = (bool)well["chinese"]!;
            using var image = Cv2.ImRead(file);
            var scan = readers(chinese).Read(image, height);
            long started = System.Diagnostics.Stopwatch.GetTimestamp();
            var found = reveal.Read(image, scan.Lines, chinese, () => table);
            score.Milliseconds.Add(System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            score.Add(Path.GetFileName(file), well["options"]!.AsArray(), found, reveal.Missed, table);
        }
        if (list)
            foreach (var e in score.Errors)
                Console.WriteLine("  " + e);
        return score;
    }

    // 其他場景裡不應該出現褻瀆面板（C3），判斷也不能拖慢平常的按鍵（C10）：只記錄誤判與這一步花的時間。
    public static Action<Mat, GroundScan> Elsewhere(WellScore score, RevealReader reveal, ModTable table) => (image, scan) =>
    {
        long started = System.Diagnostics.Stopwatch.GetTimestamp();
        bool chinese = !scan.Lines.Any(l => l.Text.Contains("CONFIRM", StringComparison.OrdinalIgnoreCase));
        var found = reveal.Read(image, scan.Lines, chinese, () => table);
        score.Milliseconds.Add(System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        score.Pictures++;
        if (found is not null)
            score.False++;
    };

    private static void Add(this WellScore score, string name, JsonArray truth, Reveal? found, RevealMiss? missed, ModTable table)
    {
        score.Pictures++;
        if (truth.Count == 0)
        {
            if (found is null)
                return;
            score.False++;
            score.Errors.Add($"{name} 誤判：{string.Join(" | ", found.Result.Groups.Select(g => string.Join(" / ", g.Rows.Select(r => r.Text))))}");
            return;
        }
        score.Panels++;
        score.Options += truth.Count;
        if (found is null)
        {
            score.Errors.Add($"{name} 找不到面板（{missed?.Veto}）：{string.Join(" | ", missed?.Rows.Select(r => r.Text) ?? [])}");
            return;
        }
        score.Found++;
        if (found.Region is not null)
            score.Again++;
        for (int i = 0; i < truth.Count; i++)
        {
            string id = (string)truth[i]!["id"]!, texts = string.Join(" / ", truth[i]!["texts"]!.AsArray().Select(t => ((string)t!).Replace('\n', ' ')));
            int tier = (int)truth[i]!["tier"]!;
            // 選項由上而下；少讀一個選項時用詞綴代號對應。
            var g = found.Result.Groups.Length == truth.Count ? found.Result.Groups[i] : found.Result.Groups.FirstOrDefault(g => g.Candidates.Any(c => c.Ids.Contains(id)));
            string read = g is null ? "—" : string.Join(" / ", g.Rows.Select(r => r.Text));
            if (g is null || g.Partial || g.NumberMissing || g.Shifted || g.Unsure || g.Candidates.Length == 0)
            {
                score.Errors.Add($"{name} 階級未確認：{texts}（T{tier}）讀成 {read}{(g?.NumberMissing == true ? "，漏數字" : g?.Partial == true ? "，有一行認不出" : g?.Shifted == true ? "，漏了一行" : g?.Unsure == true ? "，兩次讀到的數字不同" : "")}");
                continue;
            }
            bool right = g.Candidates.Any(c => c.Ids.Contains(id) && c.Tiers.Contains(tier)), single = found.Result.Shared && g.Candidates is [{ Tiers.Length: 1, Fuzzy: false }];
            if (right)
                score.Contained++;
            if (single)
                (score.Single, score.SingleWrong) = (score.Single + 1, score.SingleWrong + (right ? 0 : 1));
            else
                (score.Guessed, score.GuessedWrong) = (score.Guessed + 1, score.GuessedWrong + (right ? 0 : 1));
            if (!right)
                score.Errors.Add($"{name} 階級錯誤：{texts}（T{tier}）得到 {string.Join("；", g.Candidates.Select(c => $"T{string.Join('/', c.Tiers)}"))}，讀成 {read}");
        }
    }
}
