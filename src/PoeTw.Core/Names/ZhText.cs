using System.Text;

namespace PoeTw.Core.Names;

// 名稱比較前的正規化：全形轉半形、異體字歸一、去掉標點與空白。
// 字典與辨識結果都經過同一套處理，所以歸一的方向不重要，只要一致。
public static class ZhText
{
    // 每組的字在遊戲名稱中不會用來區分兩個物品（建置資料時與測試中檢查）。
    // 內容：辨識模型實際輸出過的異體字，以及同一字的簡體／日文字形。
    private static readonly string[] Variants =
    [
        "虛虚", "奧奥", "里裡裏", "抹抺", "鍊錬", "汙污", "臺台", "啟啓", "為爲", "眾衆", "強强", "說説", "內内", "沒没", "黑黒", "步歩",
        "惠恵", "德徳", "綠緑绿", "錄録录", "戰戦战", "劍剣剑", "鐵鉄铁", "龍竜龙", "靈霊灵", "亞亜亚", "惡悪恶", "廣広广", "銳鋭锐", "脫脱", "產産产",
        "每毎", "溫温", "鹽塩盐", "亂乱", "邊辺边", "齊斉齐", "晉晋", "吳吴", "蛻蜕", "淨浄净", "靜静", "清淸", "青靑", "真眞", "顏顔颜", "教敎", "尚尙",
        "贖赎", "魂䰟", "術术", "風风", "聖圣", "碎砕", "鑽钻鑚", "雙双", "輔辅", "體体", "寶宝", "頭头", "獻献", "獸兽獣", "縛缚", "殘残", "滅灭",
        "鏡镜", "傳传伝", "隱隐隠", "擊击撃", "壓压圧", "獄狱", "鬥斗闘", "閃闪", "電电", "凍冻", "熱热", "巖岩", "鋒锋", "刃刄", "遺遗", "賢贤",
    ];

    private static readonly Dictionary<char, char> Folded = Build();

    private static Dictionary<char, char> Build()
    {
        var map = new Dictionary<char, char>();
        foreach (var group in Variants)
            foreach (var c in group.Skip(1))
                map.Add(c, group[0]);
        return map;
    }

    public static char Fold(char c) => Folded.GetValueOrDefault(c, c);

    // 同一組異體字（含自己），供辨識模型合併機率。
    public static IEnumerable<char> SameAs(char c)
    {
        var key = Fold(c);
        yield return key;
        foreach (var (from, to) in Folded)
            if (to == key)
                yield return from;
    }

    // 全形轉半形、相容字形歸一；保留括號與空白供解析使用。
    public static string Width(string text) => text.Normalize(NormalizationForm.FormKC);

    // 比較用的鍵：只留文字與數字，小寫。
    public static string Key(string text)
    {
        var b = new StringBuilder(text.Length);
        foreach (var c in Width(text))
            if (char.IsLetterOrDigit(c))
                b.Append(Fold(char.ToLowerInvariant(c)));
        return b.ToString();
    }

    public static int Distance(string a, string b)
    {
        Span<int> d = stackalloc int[b.Length + 1];
        for (int j = 0; j <= b.Length; j++)
            d[j] = j;
        for (int i = 1; i <= a.Length; i++)
        {
            int prev = d[0];
            d[0] = i;
            for (int j = 1; j <= b.Length; j++)
            {
                int old = d[j];
                d[j] = Math.Min(Math.Min(d[j] + 1, d[j - 1] + 1), prev + (a[i - 1] == b[j - 1] ? 0 : 1));
                prev = old;
            }
        }
        return d[b.Length];
    }
}
