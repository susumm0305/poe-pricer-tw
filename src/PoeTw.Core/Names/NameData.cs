using System.Text.Json;
using System.Text.Json.Nodes;

namespace PoeTw.Core.Names;

// 一個官方名稱：英文（市場價格的鍵）、客戶端顯示的文字、物品種類代碼、是否為傳奇名稱。
public sealed record NameEntry(string English, string Shown, string Class, bool Unique);

// 一款遊戲的名稱資料（tools/tw/build_data.mjs 產生的 names-<game>.json）。
public sealed class NameData
{
    public const int Format = 1;

    public required GameId Game { get; init; }
    public required string Patch { get; init; }
    public required IReadOnlyList<(string English, string Chinese, string Class)> Items { get; init; }
    public required IReadOnlyList<(string English, string Chinese)> Uniques { get; init; }
    // ClientStrings 代碼 → (英文, 繁中) 格式字串。
    public required IReadOnlyDictionary<string, (string English, string Chinese)> Strings { get; init; }

    // 官方物品代號（Metadata/Items/ 之下）→ 英文名稱與圖檔名；官方成交資料以代號標示物品。舊版資料沒有。
    public IReadOnlyDictionary<string, (string English, string Art)> Ids { get; set; } = new Dictionary<string, (string, string)>();

    public static NameData Load(string file) => Parse(File.ReadAllText(file));

    // 格式不符或內容殘缺一律丟出 InvalidDataException，呼叫端沿用舊版。
    public static NameData Parse(string json)
    {
        try
        {
            var root = JsonNode.Parse(json) ?? throw new InvalidDataException("空檔案");
            if ((int?)root["format"] != Format)
                throw new InvalidDataException($"資料格式 {root["format"]} 不是 {Format}");
            var game = (string?)root["game"] switch { "poe1" => GameId.Poe1, "poe2" => GameId.Poe2, var g => throw new InvalidDataException($"未知的遊戲 {g}") };
            var items = root["items"]!.AsArray().Select(i => ((string)i![0]!, (string)i[1]!, (string)i[2]!)).ToArray();
            var uniques = root["uniques"]!.AsArray().Select(u => ((string)u![0]!, (string)u[1]!)).ToArray();
            if (items.Length < 1000 || uniques.Length < 100)
                throw new InvalidDataException($"名稱過少：物品 {items.Length}、傳奇 {uniques.Length}");
            return new NameData
            {
                Game = game,
                Patch = (string)root["patch"]!,
                Items = items,
                Uniques = uniques,
                Ids = root["ids"]?.AsObject().ToDictionary(i => i.Key, i => ((string)i.Value![0]!, (string)i.Value[1]!)) ?? [],
                Strings = root["strings"]!.AsObject().ToDictionary(s => s.Key, s => ((string)s.Value![0]!, (string)s.Value[1]!)),
            };
        }
        catch (Exception e) when (e is JsonException or NullReferenceException or InvalidOperationException or ArgumentOutOfRangeException or FormatException)
        {
            throw new InvalidDataException("名稱資料無法讀取：" + e.Message, e);
        }
    }
}
