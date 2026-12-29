// 移植自 ExileAppraiser（MIT，Hsiung-Shao）poe2/src/desecration/ocr-text.ts @ 514a640。見 THIRD_PARTY_NOTICES.md。
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using PoeTw.Core.Names;

namespace PoeTw.Core.Desecration;

// 詞綴文字的正規化與比對。畫面上的文字與資料表的模板經過同一套處理：
// 去掉空白、全形轉半形、修正數字旁的誤讀，再把數值換成 #（骨架），骨架相同就是同一條詞綴。
public static partial class ModText
{
    public const double Epsilon = 1e-6;
    // 模糊比對的相似度下限；繁中另限制長度差（詞綴只有 5–15 字）。英文 20–60 字，長度差由相似度決定。
    public const double LeastSimilarity = .85;
    private const int MostLengthDifference = 2;

    // 數值，含進階格式的「15(10-20)」；前面的正負號一起取走。
    private const string Value = @"(?<![0-9]|\))[+-]?[0-9]+(?:\.[0-9]+)?(?:\(.[^)-]*(?:-[^)]+)?\))?";

    [GeneratedRegex(Value, RegexOptions.CultureInvariant)]
    private static partial Regex Values();
    [GeneratedRegex(@"[+-]?#|" + Value, RegexOptions.CultureInvariant)]
    private static partial Regex Slots();
    [GeneratedRegex(@"^[+-]?[0-9]+(?:\.[0-9]+)?", RegexOptions.CultureInvariant)]
    private static partial Regex Leading();
    // 夾在兩個數字之間的中點是小數點的誤讀。
    [GeneratedRegex(@"(?<=[0-9])[·・･•‧∙⋅](?=[0-9])", RegexOptions.CultureInvariant)]
    private static partial Regex Middle();
    [GeneratedRegex(@"[\u3400-\u9fff]")]
    private static partial Regex Han();
    [GeneratedRegex("[A-Za-z]{2}")]
    private static partial Regex Word();

    // 這一行有沒有該語言的文字（數字、符號、圖示的雜訊不算）。
    public static bool Speaks(string text, bool chinese) => chinese ? Han().IsMatch(text) : Word().IsMatch(text);

    // fold：把異體字與簡體字形歸一（辨識模型偶爾輸出「减少」）。與上游對照時關閉。
    public static string Normalize(string text, bool chinese, bool fold = true) => chinese ? Chinese(text, fold) : English(text);

    private static string Half(string text) => string.Create(text.Length, text, (to, from) =>
    {
        for (int i = 0; i < to.Length; i++)
            to[i] = from[i] is >= '！' and <= '～' ? (char)(from[i] - 0xFEE0) : from[i];
    });

    // 辨識偶爾輸出簡體字形。ZhText 的對照表依物品名稱用字挑選，這裡補上詞綴用字；
    // 兩邊經過同一套處理，所以「后」同時是另一個字也沒有關係。
    private const string AlsoSimplified = "復复撿捡檻槛發发跡迹顆颗後后禦御範范迴回鬥斗";
    private static char Fold(char c) => AlsoSimplified.IndexOf(c) is var i && i % 2 == 1 ? ZhText.Fold(AlsoSimplified[i - 1]) : ZhText.Fold(c);

    private static bool Numeric(char c) => c is >= '0' and <= '9' or '%' or '.';
    private static bool Letter(char c) => char.IsAsciiLetter(c);
    private static char At(string s, int i) => i >= 0 && i < s.Length ? s[i] : '\0';
    private static string Bare(string s, string also = "") => string.Concat(s.Where(c => !char.IsWhiteSpace(c) && c != '\uFEFF' && !also.Contains(c)));

    private static string Chinese(string text, bool fold)
    {
        string t = Half(Bare(text));
        var b = new StringBuilder(t.Length);
        for (int i = 0; i < t.Length; i++)
        {
            char c = t[i];
            if (c is 'O' or 'o' or 'I' or 'l' or '|' && (Numeric(At(t, i - 1)) || Numeric(At(t, i + 1))))
                c = c is 'O' or 'o' ? '0' : '1';
            b.Append(fold ? Fold(c) : c);
        }
        // 小字的「暈」常被讀成「量」；沒有詞綴寫作「量眩」，還原不會有歧義。
        return Middle().Replace(b.ToString(), ".").Replace("量眩", "暈眩");
    }

    private static string English(string text)
    {
        string t = Half(text);
        t = string.Concat(t.Select(c => c is '‘' or '’' or 'ʼ' or '`' or '´' ? '\'' : c is '‐' or '‑' or '‒' or '–' or '—' or '−' ? '-' : c));
        // 數字旁的 O、l：另一邊不能是字母（to45 的 o、Level 19 的 l 不動）。去掉空白之前做，字界還在。
        string first = t;
        t = string.Concat(first.Select((c, i) => c is 'O' or 'o' or 'I' or 'l' or '|' && (Numeric(At(first, i - 1)) && !Letter(At(first, i + 1)) || Numeric(At(first, i + 1)) && !Letter(At(first, i - 1))) ? c is 'O' or 'o' ? '0' : '1' : c));
        string second = t;
        t = string.Concat(second.Select((c, i) => c is '0' or '1' or '|' && Letter(At(second, i - 1)) && Letter(At(second, i + 1)) ? c == '0' ? 'o' : 'l' : c));
        return Bare(t, "'").ToLowerInvariant();
    }

    private static double Number(string value) => Math.Abs(double.Parse(Leading().Match(value).Value, NumberStyles.Float, CultureInfo.InvariantCulture));

    // 畫面上的一行：骨架與其中的數值（絕對值，依出現順序）。
    public static (string Skeleton, double[] Numbers) Skeleton(string normalized)
    {
        var numbers = new List<double>();
        string s = Values().Replace(normalized, m => { numbers.Add(Number(m.Value)); return "#"; });
        return (s, [.. numbers]);
    }

    // 模板：# 與寫死的數字（每 100 點…）都換成 #；null 是會變動的位置，數字是寫死的數值。
    public static (string Skeleton, double?[] Slots) Template(string template, bool chinese, bool fold = true)
    {
        var slots = new List<double?>();
        string s = Slots().Replace(Normalize(template, chinese, fold), m => { slots.Add(m.Value.EndsWith('#') ? null : Number(m.Value)); return "#"; });
        return (s, [.. slots]);
    }

    public static Rune[] Runes(string s) => [.. s.EnumerateRunes()];

    public static int Distance(ReadOnlySpan<Rune> a, ReadOnlySpan<Rune> b)
    {
        Span<int> before = stackalloc int[b.Length + 1], now = stackalloc int[b.Length + 1];
        for (int j = 0; j <= b.Length; j++)
            before[j] = j;
        for (int i = 1; i <= a.Length; i++)
        {
            now[0] = i;
            for (int j = 1; j <= b.Length; j++)
                now[j] = Math.Min(Math.Min(before[j], now[j - 1]) + 1, before[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
            var t = before;
            before = now;
            now = t;
        }
        return before[b.Length];
    }

    // 長度差這麼多，還有沒有可能達到相似度下限（先排除就不必算距離）。
    public static bool Comparable(int a, int b, bool chinese)
    {
        int difference = Math.Abs(a - b);
        return (!chinese || difference <= MostLengthDifference) && 1 - difference / (double)Math.Max(Math.Max(a, b), 1) >= LeastSimilarity - Epsilon;
    }
}
