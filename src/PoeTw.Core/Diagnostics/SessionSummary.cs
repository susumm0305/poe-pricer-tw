using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using PoeTw.Core.Ground;
using PoeTw.Core.Market;

namespace PoeTw.Core.Diagnostics;

// 診斷期間的統計。這些是程式自己的紀錄，不是正確率：正確與否要對照畫面人工確認。
public sealed partial class SessionSummary
{
    private readonly Lock gate = new();
    private readonly Dictionary<NoPrice, int> reasons = [];
    private readonly Dictionary<string, int> unread = [], seen = [], errors = [];
    private readonly List<double> readMs = [], latencies = [], cpu = [], memory = [], fps = [], fpsPaused = [];
    private int readings, labels;

    public int Problems { get; set; }
    public int Readings => readings;

    public void Add(GroundReading reading)
    {
        lock (gate)
        {
            readings++;
            labels += reading.Prices.Count;
            readMs.Add(reading.Scan.DetectMilliseconds + reading.Scan.ReadMilliseconds);
            if (reading.Prices.Any(p => p.Shown))
                seen["地面標價"] = seen.GetValueOrDefault("地面標價") + 1;
            foreach (var p in reading.Prices)
            {
                reasons[p.Reason] = reasons.GetValueOrDefault(p.Reason) + 1;
                if (p.Reason is NoPrice.Unclear or NoPrice.SameName or NoPrice.NoQuote && p.Label.Text.Length > 1)
                    unread[p.Label.Text] = unread.GetValueOrDefault(p.Label.Text) + 1;
            }
        }
    }

    public void Seen(string mechanic)
    {
        lock (gate)
            seen[mechanic] = seen.GetValueOrDefault(mechanic) + 1;
    }

    public void Log(string line)
    {
        lock (gate)
        {
            if (Latency().Match(line) is { Success: true } m)
                latencies.Add(double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture));
            if (line.Contains("Error", StringComparison.Ordinal))
            {
                var first = line.Split('\n')[0].Trim();
                errors[first] = errors.GetValueOrDefault(first) + 1;
            }
        }
    }

    public void Performance(double cpuPercent, double memoryMb, double? rate, bool paused)
    {
        lock (gate)
        {
            cpu.Add(cpuPercent);
            memory.Add(memoryMb);
            if (rate is { } r)
                (paused ? fpsPaused : fps).Add(r);
        }
    }

    [GeneratedRegex(@"hotkey to overlay (\d+) ms")] private static partial Regex Latency();

    private static double At(List<double> values, double p) => values.Count == 0 ? 0 : values.Order().ElementAt(Math.Min(values.Count - 1, (int)Math.Ceiling(p * values.Count) - 1));

    // mechanics：這個版本支援、這次應該測到的項目；沒出現的列為尚未測試。
    public string Text(DateTimeOffset from, DateTimeOffset to, int frames, IReadOnlyList<string> mechanics)
    {
        lock (gate)
        {
            var t = new StringBuilder();
            string N(double v, string format = "0") => v.ToString(format, CultureInfo.InvariantCulture);
            t.AppendLine("# 診斷摘要").AppendLine();
            t.AppendLine($"- 時間：{from.ToLocalTime():yyyy-MM-dd HH:mm} 起，共 {N((to - from).TotalMinutes, "0.0")} 分鐘");
            t.AppendLine($"- 地面辨識 {readings} 次、標籤 {labels} 個；保存畫面 {frames} 張；使用者回報問題 {Problems} 次");
            t.AppendLine($"- 辨識耗時：中位數 {N(At(readMs, .5))} ms、p95 {N(At(readMs, .95))} ms");
            if (latencies.Count > 0)
                t.AppendLine($"- 按鍵到顯示：{latencies.Count} 次，中位數 {N(At(latencies, .5))} ms、p95 {N(At(latencies, .95))} ms");
            if (cpu.Count > 0)
                t.AppendLine($"- 本程式：處理器平均 {N(cpu.Average(), "0.0")} %（占整台電腦）、記憶體最高 {N(memory.Max())} MB");
            if (fps.Count > 0 && fpsPaused.Count > 0)
                t.AppendLine($"- 遊戲畫面更新率（上限為螢幕更新率）：讀取中 {N(fps.Average(), "0.0")}、暫停讀取 {N(fpsPaused.Average(), "0.0")}（{N((fps.Average() / Math.Max(1, fpsPaused.Average()) - 1) * 100, "+0.0;-0.0")} %）");
            else
                t.AppendLine("- 遊戲畫面更新率：這次沒有足夠的量測");
            t.AppendLine().AppendLine("> 以上是程式自己的紀錄，不代表辨識正確率；正確率要對照保存的畫面確認。").AppendLine();
            t.AppendLine("## 標籤結果").AppendLine().AppendLine("| 結果 | 次數 |").AppendLine("|---|---|");
            foreach (var (reason, n) in reasons.OrderByDescending(r => r.Value))
                t.AppendLine($"| {Name(reason)} | {n} |");
            if (unread.Count > 0)
            {
                t.AppendLine().AppendLine("## 最常沒有標價的文字").AppendLine();
                foreach (var (text, n) in unread.OrderByDescending(u => u.Value).Take(30))
                    t.AppendLine($"- {text}（{n}）");
            }
            t.AppendLine().AppendLine("## 測到的功能").AppendLine();
            foreach (var (name, n) in seen.OrderByDescending(s => s.Value))
                t.AppendLine($"- {name}：{n} 次");
            var missing = mechanics.Where(m => !seen.ContainsKey(m)).ToArray();
            t.AppendLine().AppendLine("## 尚未測到的功能").AppendLine();
            t.AppendLine(missing.Length == 0 ? "- 無" : string.Join("\n", missing.Select(m => "- " + m)));
            if (errors.Count > 0)
            {
                t.AppendLine().AppendLine("## 錯誤").AppendLine();
                foreach (var (text, n) in errors.OrderByDescending(e => e.Value).Take(20))
                    t.AppendLine($"- {text}（{n}）");
            }
            return t.ToString();
        }
    }

    public static string Name(NoPrice reason) => reason switch
    {
        NoPrice.None => "已標價",
        NoPrice.NotAnItem => "不是可估價的物品名稱",
        NoPrice.Unclear => "辨識不可靠，未顯示",
        NoPrice.SameName => "同名多物，未顯示",
        NoPrice.Hidden => "價值取決於看不到的內容，未顯示",
        NoPrice.NoQuote => "市場沒有價格",
        NoPrice.BelowMinimum => "低於最低顯示價值",
        _ => reason.ToString(),
    };
}
