using System.Globalization;
using OpenCvSharp;

namespace PoeTw.Core.Desecration;

// 一個標示：貼在哪一行旁邊、寫什麼。Tier：只剩一個可能時的階級；有幾個可能時為 null；0：沒有確認。
public sealed record RevealTag(string Text, Rect Line, int? Tier);

// 面板的結果 → 標示文字。階級都是由文字與數值推定的，不是遊戲提供的：
//   T4｜21–26%（目前 25）｜一般            只剩一個可能
//   T3／T4（推定）｜…                      有幾個可能，或文字是模糊比對出來的
//   40–60（目前 53）｜傳奇專屬            傳奇物品自己的詞綴，只有一個等級
//   T4／T5／T6｜有 3 種可能的詞綴（推定）
//   階級未確認｜數字沒有讀到                無法驗證
// say：介面文字（鍵 → 目前語言的文字）。
public sealed class RevealText(Func<string, object[], string> say)
{
    private string Say(string key, params object[] with) => say(key, with);

    // problem：資料不能用來判斷階級的原因；有的話只顯示原因。
    public IReadOnlyList<RevealTag> Tags(Reveal reveal, string? problem)
    {
        var tags = new List<RevealTag>();
        foreach (var g in reveal.Result.Groups)
        {
            var matched = g.Rows.Where(r => r.Match is not null).ToArray();
            string? why = problem is not null ? Say("RevealNoData")
                : g.NumberMissing ? Say("RevealNumberMissing")
                : g.Partial ? Say("RevealLineUnread")
                : g.Shifted ? Say("RevealLineLost")
                : g.Unsure ? Say("RevealNumberUnsure")
                : g.Candidates.Length == 0 ? Say("RevealOutOfRange")
                : null;
            if (why is not null)
            {
                tags.Add(new($"{Say("RevealUnconfirmed")}{Bar}{why}", At(g.Rows[0]), 0));
                continue;
            }
            // 可能太多（例如單手與雙手武器的範圍重疊）：只列階級，不列每一種的範圍。
            if (g.Candidates.Length > 2)
            {
                string tiers = Tiers([.. g.Candidates.Where(Tiered).SelectMany(c => c.Tiers).Distinct().Order()]);
                tags.Add(new($"{(tiers.Length > 0 ? tiers + Bar : "")}{Say("RevealTooMany", g.Candidates.Length)}{Say("RevealGuess")}", At(g.Rows[0]), null));
                continue;
            }
            // 兩種可能：各自列出；詞綴池與範圍都相同的已經合併成一個候選。
            bool guess = !reveal.Result.Shared || g.Candidates.Length > 1 || g.Candidates[0].Tiers.Length > 1 || g.Candidates[0].Fuzzy;
            for (int i = 0; i < matched.Length; i++)
            {
                string Part(RevealCandidate c) => string.Join(Bar, new[] { i == 0 && Tiered(c) ? Tiers(c.Tiers) : null, Values(c.Rows[i].Form, matched[i].Match!.Numbers, c == g.Candidates[^1]), i == 0 ? Source(c) : null }.Where(t => !string.IsNullOrEmpty(t)));
                string text = string.Join($" {Say("RevealOr")} ", g.Candidates.Select(Part).Where(t => t.Length > 0).Distinct());
                if (i == 0 && guess)
                    text += Say("RevealGuess");
                if (text.Length > 0)
                    tags.Add(new(text, At(matched[i]), guess || !Tiered(g.Candidates[0]) ? null : g.Candidates[0].Tiers[0]));
            }
        }
        return tags;
    }

    // 標示的位置：全部對齊在選項文字的右側；右側放不下時放到左側，不蓋住任何選項的文字。
    // 兩側都放不下就縮小字級；縮到最小還是放不下（視窗極窄）時靠空間較大的一側。measure：文字與字級 → 大小。
    public static (Rect[] Places, double Size) Place(IReadOnlyList<RevealTag> tags, IReadOnlyList<Rect> rows, Size screen, double size, Func<string, double, Size> measure)
    {
        const int Gap = 14;
        const double Smallest = 10;
        if (tags.Count == 0)
            return ([], size);
        int right = rows.Max(r => r.Right) + Gap, left = rows.Min(r => r.X) - Gap;
        int Widest() => tags.Max(t => measure(t.Text, size).Width);
        while (Widest() > Math.Max(screen.Width - right, left) && size > Smallest)
            size = Math.Max(Smallest, size - 1);
        bool toRight = right + Widest() <= screen.Width || screen.Width - right >= left;
        var measured = tags.Select(t => (t.Line, Tag: measure(t.Text, size))).ToArray();
        return ([.. measured.Select(t => new Rect(Math.Clamp(toRight ? right : left - t.Tag.Width, 0, Math.Max(0, screen.Width - t.Tag.Width)), Math.Clamp(t.Line.Y + (t.Line.Height - t.Tag.Height) / 2, 0, Math.Max(0, screen.Height - t.Tag.Height)), t.Tag.Width, t.Tag.Height))], size);
    }

    private const string Bar = "｜";

    private static Rect At(ModRow r) => new((int)r.X, (int)r.Y, (int)Math.Ceiling(r.Width), (int)Math.Ceiling(r.LineHeight));

    // T4、T3／T4、T2–T6。
    private static string Tiers(int[] tiers) =>
        tiers.Length > 3 ? $"T{tiers[0]}–T{tiers[^1]}" : string.Join('／', tiers.Select(t => $"T{t}"));

    // 傳奇專屬與異界詞綴只有一個等級，寫 T1 沒有意義。
    private static bool Tiered(RevealCandidate c) => c.Pool is not (ModPool.Unique or ModPool.Otherworldly);

    private string Source(RevealCandidate c) => c.Pool switch
    {
        ModPool.Exclusive => string.Join('／', c.Gods.Select(g => Say($"RevealGod_{g}"))),
        ModPool.Jewel => Say("RevealJewel"),
        ModPool.Otherworldly => Say("RevealOtherworldly"),
        ModPool.Unique => Say("RevealUnique"),
        _ => Say("RevealNormal"),
    };

    // 每個 # 的範圍與目前的數值：21–26%（目前 25）、24–31 至 40–52（目前 28、45）。
    private string Values(ModForm form, double[] numbers, bool current)
    {
        if (form.Ranges is not { Length: > 0 } ranges)
            return "";
        // 每個 # 後面緊接著 % 的，單位跟著顯示。
        var units = form.Text.Split('#').Skip(1).Select(rest => rest.StartsWith('%') ? "%" : "").ToArray();
        string range = string.Join(Say("RevealTo"), ranges.Select((r, i) => (r.Low == r.High ? Number(r.Low) : $"{Number(r.Low)}–{Number(r.High)}") + units.ElementAtOrDefault(i)));
        // 模板寫死的數字不算目前的數值。
        var slots = ModText.Template(form.Text, true, fold: false).Slots;
        var moving = numbers.Length == slots.Length ? numbers.Where((_, i) => slots[i] is null).ToArray() : [];
        return current && moving.Length > 0 && ranges.Any(r => r.Low != r.High) ? range + Say("RevealNow", string.Join('、', moving.Select(Number))) : range;
    }

    private static string Number(double value) => value.ToString("0.##", CultureInfo.InvariantCulture);
}
