// 移植自 ExileAppraiser（MIT，Hsiung-Shao）poe2/src/desecration/panel-veto.ts @ 514a640。見 THIRD_PARTY_NOTICES.md。
using System.Text.RegularExpressions;

namespace PoeTw.Core.Desecration;

// 一行文字的位置。Height 是文字本身的高度（不含上下留白），下面的倍數都以它為單位。
public record TextRow(string Text, double X, double Y, double Width, double Height)
{
    public double CentreX => X + Width / 2;
    public double CentreY => Y + Height / 2;
    public double Right => X + Width;
    public double Bottom => Y + Height;

    public static (double X, double Y, double Right, double Bottom) Union(IEnumerable<TextRow> rows)
    {
        var all = rows as IReadOnlyCollection<TextRow> ?? [.. rows];
        return (all.Min(r => r.X), all.Min(r => r.Y), all.Max(r => r.Right), all.Max(r => r.Bottom));
    }

    public static double Median(IEnumerable<double> values)
    {
        var sorted = values.Order().ToArray();
        return sorted.Length == 0 ? 0 : sorted[sorted.Length / 2];
    }
}

// 一行詞綴文字與它的比對結果。Lines：由折行的幾行接成（上游只接兩行；英文最長的詞綴會折成三行）。
public sealed record ModRow(string Text, double X, double Y, double Width, double Height, LineMatch? Match, int Lines = 1) : TextRow(Text, X, Y, Width, Height)
{
    public double LineHeight => Height / Lines;
    // 折行的詞綴：最上面與最下面那一行的中心。
    public double Top(double height) => Lines > 1 ? Y + height / 2 : CentreY;
    public double End(double height) => Lines > 1 ? Bottom - height / 2 : CentreY;
}

public enum PanelVeto
{
    TooltipHeader, // 詞綴上方有「前綴詞綴（階級…）」這類標頭：物品的說明視窗
    KeywordLine, // 附近有說明視窗才有的字
    TooManyGroups, // 面板最多三個選項
    GroupTooTall, // 一個選項最多三行
}

// 一簇像詞綴的行是不是靈魂之井的面板：說明視窗、背包物品的詞綴長得一樣，要靠它們才有的特徵排除。
public static partial class PanelShape
{
    // 組內與組間的分界、面板各組的最大間距、同一欄的最大水平差（都以文字高度為單位）。
    // 真實面板量測：組內 1.50–1.54、組間 2.31–4.64。
    public const double GroupGap = 1.9, PanelGap = 6, Align = 4;
    private const int MostGroups = 3, MostLines = 3, HeadersNeeded = 2;
    private const double NearY = PanelGap, NearX = 2;

    private static readonly string[] ChineseWords = ["前綴", "後綴", "詞綴", "階級", "物品等級"], ChineseSoft = ["需求", "品質"];
    private static readonly string[] EnglishWords = ["prefix", "suffix", "modifier", "tier", "itemlevel"], EnglishSoft = ["requires", "quality"];

    [GeneratedRegex(@"%|\+[0-9]")]
    private static partial Regex ModValue();

    public static double LineHeight(IEnumerable<ModRow> hits) => TextRow.Median(hits.Select(r => r.LineHeight)) is > 0 and var h ? h : 1;

    // 說明視窗才有的屬性行或標頭（冒號、關鍵字）。
    public static bool TooltipOnly(string text, bool chinese)
    {
        string t = ModText.Normalize(text, chinese, fold: false);
        if (!ModText.Speaks(t, chinese))
            return false;
        return t.IndexOfAny([':', '：', '∶', '﹕']) >= 0 || (chinese ? ChineseWords : EnglishWords).Any(t.Contains) || !t.Contains('%') && (chinese ? ChineseSoft : EnglishSoft).Any(t.Contains);
    }

    private static bool LikeModValue(TextRow row, bool chinese) => ModValue().IsMatch(ModText.Normalize(row.Text, chinese, fold: false)) && !TooltipOnly(row.Text, chinese);

    private static bool Aligned(TextRow a, TextRow b, double height) =>
        Math.Abs(a.CentreX - b.CentreX) <= Align * height || Math.Abs(a.X - b.X) <= Align * height || Math.Abs(a.Right - b.Right) <= Align * height;

    // 依上下間距分組；兩組之間夾著一行認錯字的詞綴時，其實是同一個選項。
    private static List<(List<ModRow> Hits, int Glue)> Groups(IReadOnlyList<ModRow> hits, IReadOnlyList<TextRow> free, double height, bool chinese)
    {
        var geometric = new List<List<ModRow>>();
        foreach (var row in hits.OrderBy(r => r.CentreY))
            if (geometric.Count == 0 || row.Top(height) - geometric[^1][^1].End(height) > GroupGap * height)
                geometric.Add([row]);
            else
                geometric[^1].Add(row);
        var groups = new List<(List<ModRow> Hits, int Glue)>();
        foreach (var g in geometric)
        {
            if (groups.Count > 0)
            {
                var (before, glued) = groups[^1];
                double end = before[^1].End(height), top = g[0].Top(height), gap = GroupGap * height;
                int glue = free.Count(u => u.CentreY > end && u.CentreY < top && u.CentreY - end <= gap && top - u.CentreY <= gap
                    && (Aligned(u, before[^1], height) || Aligned(u, g[0], height)) && LikeModValue(u, chinese));
                if (glue > 0)
                {
                    before.AddRange(g);
                    groups[^1] = (before, glued + glue);
                    continue;
                }
            }
            groups.Add(([.. g], 0));
        }
        return groups;
    }

    private static List<TextRow> Spoken(IEnumerable<TextRow> others, bool chinese) => [.. others.Where(u => ModText.Speaks(u.Text, chinese))];

    // 挑選三個選項之前：明顯是說明視窗（組數太多，或連續四行以上各自是一條詞綴）。
    public static PanelVeto? Raw(IReadOnlyList<ModRow> hits, IReadOnlyList<TextRow> others, bool chinese, Func<IReadOnlyList<ModRow>, int> split)
    {
        if (hits.Count == 0)
            return null;
        int groups = 0;
        foreach (var (g, glue) in Groups(hits, Spoken(others, chinese), LineHeight(hits), chinese))
        {
            if (g.Count + glue <= MostLines)
            {
                groups++;
                continue;
            }
            int parts = split(g);
            if (parts > MostGroups)
                return PanelVeto.TooManyGroups;
            groups += parts;
        }
        return groups > MostGroups + 1 ? PanelVeto.TooManyGroups : null;
    }

    // 挑出的選項是不是說明視窗的一部分。split：超過三行的組在語意上是幾條詞綴。
    public static PanelVeto? Check(IReadOnlyList<ModRow> hits, IReadOnlyList<TextRow> others, bool chinese, Func<IReadOnlyList<ModRow>, int> split)
    {
        if (hits.Count == 0)
            return null;
        double height = LineHeight(hits);
        var free = Spoken(others, chinese);
        int groups = 0;
        foreach (var (g, glue) in Groups(hits, free, height, chinese))
            groups += g.Count + glue > MostLines ? split(g) : 1;
        if (groups > MostGroups)
            return PanelVeto.TooManyGroups;
        var box = TextRow.Union(hits);
        if (free.Any(u => u.CentreY >= box.Y - NearY * height && u.CentreY <= box.Bottom + NearY * height && u.Right >= box.X - NearX * height && u.X <= box.Right + NearX * height && TooltipOnly(u.Text, chinese)))
            return PanelVeto.KeywordLine;
        return Headers(hits, free, height, chinese) >= HeadersNeeded ? PanelVeto.TooltipHeader : null;
    }

    // 緊貼在下一條詞綴上方、上一條詞綴也緊貼（或上方沒有詞綴）的未命中行：說明視窗的詞綴標頭。
    private static int Headers(IReadOnlyList<ModRow> hits, IReadOnlyList<TextRow> free, double height, bool chinese)
    {
        var sorted = hits.OrderBy(r => r.CentreY).ToArray();
        double gap = GroupGap * height;
        return free.Count(u =>
        {
            int i = Array.FindIndex(sorted, r => r.Top(height) > u.CentreY);
            if (i < 0 || sorted[i].Top(height) - u.CentreY > gap)
                return false;
            var above = i > 0 ? sorted[i - 1] : null;
            if (above is not null && u.CentreY - above.End(height) is var d && (d <= 0 || d > gap))
                return false;
            return (Aligned(u, sorted[i], height) || above is not null && Aligned(u, above, height)) && !LikeModValue(u, chinese);
        });
    }

    public static bool IsTitle(string text, bool chinese) => ModText.Normalize(text, chinese, fold: false).Contains(chinese ? "魂之井" : "wellofsoul");
    public static bool IsConfirm(string text, bool chinese) => ModText.Normalize(text, chinese, fold: false) == (chinese ? "確認" : "confirm");
    public static bool IsFixed(string text, bool chinese) => IsTitle(text, chinese) || IsConfirm(text, chinese);

    // 面板固定的字：下方的「確認」與上方的「靈魂之井」，各一分。
    public static int Anchors(IReadOnlyList<ModRow> hits, IEnumerable<TextRow> others, bool chinese)
    {
        if (hits.Count == 0)
            return 0;
        int far = chinese ? 20 : 24;
        double height = LineHeight(hits);
        var box = TextRow.Union(hits);
        double centre = (box.X + box.Right) / 2;
        var near = others.Where(u => Math.Abs(u.CentreX - centre) <= Align * height).ToArray();
        return (near.Any(u => IsConfirm(u.Text, chinese) && u.CentreY > box.Bottom && u.CentreY - box.Bottom <= PanelGap * height) ? 1 : 0)
            + (near.Any(u => IsTitle(u.Text, chinese) && u.CentreY < box.Y && box.Y - u.CentreY <= far * height) ? 1 : 0);
    }
}
