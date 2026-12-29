using System.Text.Json;
using System.Text.Json.Nodes;

namespace PoeTw.Core.Desecration;

public enum ModPool
{
    Normal, // 一般詞綴池（褻瀆也可能骰出）
    Exclusive, // 烏拉曼、阿姆那姆、柯戈專屬
    Jewel, // 深淵珠寶專屬
    Otherworldly, // 項鍊、戒指、腰帶的異界詞綴；只有一個等級
    Unique, // 某一種傳奇物品專屬；只有一個等級，沒有階級
}

// 一種顯示寫法。Ranges：每個 # 的範圍（絕對值）；null：資料沒有範圍，不能用數值判斷。
// Negate：與主要寫法極性相反（增加／減少）；只有上游格式的資料才有。
public sealed record ModForm(string Text, (double Low, double High)[]? Ranges, bool Negate = false);

// 詞綴的一行。Chinese、English：可能的寫法，第一個是主要寫法。
public sealed record ModPart(ModForm[] Chinese, ModForm[] English)
{
    public ModForm[] In(bool chinese) => chinese ? Chinese : English;
}

// 一條詞綴。Tiers：底材種類 → 階級（1 最高）；沒有的底材骰不出這條。
public sealed record ModEntry(string Id, ModPool Pool, string[] Gods, string Type, string Group, int Level, IReadOnlyDictionary<int, int> Tiers, ModPart[] Parts);

// Heights：這種底材的物品有幾格高；沒有資料時是空的。
public sealed record BaseProfile(string Category, string[] Tags, int[]? Heights = null);

// 褻瀆詞綴表。由 tools/tw/build_mods.mjs 從官方遊戲資料產生；也讀得懂上游（ExileAppraiser schema 1、2）的格式，用來對照。
public sealed class ModTable
{
    public const int Format = 3;
    public const string FileName = "desecration-poe2.json";

    public required string Patch { get; init; }
    // 詞綴與底材內容的雜湊值：遊戲小改版而內容沒變時相同。
    public string Content { get; init; } = "";
    public required BaseProfile[] Profiles { get; init; }
    public required ModEntry[] Entries { get; init; }
    // 底材英文名稱 → 底材種類。
    public IReadOnlyDictionary<string, int> Bases { get; init; } = new Dictionary<string, int>();

    public static ModTable Load(string file)
    {
        try
        {
            using var stream = File.OpenRead(file);
            return Parse(stream);
        }
        catch (JsonException e)
        {
            throw new InvalidDataException($"詞綴資料無法讀取：{e.Message}", e);
        }
    }

    public static ModTable Parse(Stream stream)
    {
        try
        {
            var root = JsonNode.Parse(stream) ?? throw new InvalidDataException("詞綴資料是空的");
            if ((int?)root["format"] != Format || (string?)root["game"] != "poe2")
                throw new InvalidDataException($"詞綴資料格式 {root["format"]} 需要較新的程式版本");
            (double, double)[] Ranges(JsonNode n) => [.. n.AsArray().Select(r => ((double)r![0]!, (double)r[1]!))];
            var table = new ModTable
            {
                Patch = (string)root["patch"]!,
                Content = (string)root["content"]!,
                Profiles = [.. root["profiles"]!.AsArray().Select(p => new BaseProfile((string)p!["category"]!, Strings(p["tags"]), [.. (p["heights"]?.AsArray() ?? []).Select(h => (int)h!)]))],
                Bases = root["bases"]!.AsObject().ToDictionary(b => b.Key, b => (int)b.Value!),
                Entries = [.. root["entries"]!.AsArray().Select(e => new ModEntry((string)e!["id"]!, Pool((string)e["pool"]!), Strings(e["gods"]), (string)e["type"]!, (string)e["group"]!, (int)e["level"]!,
                    e["tiers"]!.AsObject().ToDictionary(t => int.Parse(t.Key), t => (int)t.Value!),
                    [.. e["parts"]!.AsArray().Select(p => new ModPart(
                        [.. p!["forms"]!.AsArray().Select(f => new ModForm((string)f!["zh"]!, Ranges(f["zhRanges"] ?? f["ranges"]!)))],
                        [.. p["forms"]!.AsArray().Select(f => new ModForm((string)f!["en"]!, Ranges(f["ranges"]!)))]))]))],
            };
            if (table.Entries.Length == 0 || table.Entries.Any(e => e.Parts.Length == 0 || e.Tiers.Count == 0 || e.Tiers.Keys.Any(p => p < 0 || p >= table.Profiles.Length)))
                throw new InvalidDataException("詞綴資料不完整");
            return table;
        }
        catch (Exception e) when (e is JsonException or NullReferenceException or InvalidOperationException or FormatException or ArgumentException or KeyNotFoundException)
        {
            throw new InvalidDataException($"詞綴資料無法讀取：{e.Message}", e);
        }
    }

    // 上游的 tiers.json。
    public static ModTable FromUpstream(JsonNode root)
    {
        var ids = root["profiles"]!.AsArray().Select((p, i) => (Id: (string)p!["id"]!, i)).ToDictionary(p => p.Id, p => p.i);
        return new()
        {
            Patch = "",
            Profiles = [.. root["profiles"]!.AsArray().Select(p => new BaseProfile((string)p!["category"]!, Strings(p["tags"])))],
            Entries = [.. root["entries"]!.AsArray().Select(e => new ModEntry((string)e!["mod_id"]!, Pool((string)e["pool"]!), Strings(e["gods"]), (string)e["type"]!, (string)e["group"]!, (int)e["required_level"]!,
                e["profile_tiers"]!.AsObject().ToDictionary(t => ids[t.Key], t => (int)t.Value!), [.. e["parts"]!.AsArray().Select(p => Part(p!))]))],
        };
        static ModPart Part(JsonNode p)
        {
            var ranges = p["ranges"]?.AsArray().Select(r => (Math.Min(Math.Abs((double)r![0]!), Math.Abs((double)r[1]!)), Math.Max(Math.Abs((double)r[0]!), Math.Abs((double)r[1]!)))).ToArray();
            ModForm[] Forms(string main, string variants) => [new((string)p["text"]![main]!, ranges),
                .. (p["text"]![variants]?.AsArray() ?? []).Where(v => ((string)v!["text"]!).Trim().Length > 0).Select(v => new ModForm((string)v!["text"]!, ranges, (bool?)v["negate"] == true))];
            return new(Forms("zh", "zhVariants"), Forms("en", "enVariants"));
        }
    }

    private static string[] Strings(JsonNode? n) => n is JsonArray a ? [.. a.Select(x => (string)x!)] : [];
    private static ModPool Pool(string s) => s switch { "normal" => ModPool.Normal, "desecration_exclusive" => ModPool.Exclusive, "desecration_exclusive_jewel" => ModPool.Jewel, "desecration_otherworldly" => ModPool.Otherworldly, "desecration_unique" => ModPool.Unique, _ => throw new InvalidDataException($"不認得的詞綴池 {s}") };
}
