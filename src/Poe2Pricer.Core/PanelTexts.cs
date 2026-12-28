using System.Text.Json;
using System.Text.Json.Serialization;
using PoeTw.Core.Names;

namespace Poe2Pricer.Core;

// What the Traditional Chinese client writes on the panels and tooltips of PoE2: mods of
// waystones and tablets, tablet kinds, rumours, runes and fixed labels, from the game's own
// tables (data/tw/panels-poe2.json, written by tools/tw/panel_texts.py). The English line stays
// the name everywhere else, as with the German texts.
public static class PanelTexts
{
    public sealed record RuneText([property: JsonPropertyName("name")] string Name, [property: JsonPropertyName("effect")] string[] Effect);

    private sealed record Document(
        Dictionary<string, string> Labels, Dictionary<string, string> Waystones, Dictionary<string, string> Tablets, Dictionary<string, string> Kinds,
        Dictionary<string, string[]> Implicits, string[][] Rumours, Dictionary<string, RuneText> Runes);

    private static readonly Document Data = Load();

    private static Document Load()
    {
        using var stream = typeof(PanelTexts).Assembly.GetManifestResourceStream("Panels.zh-Hant.json") ?? throw new InvalidOperationException("Panels.zh-Hant.json missing");
        return JsonSerializer.Deserialize<Document>(stream, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
    }

    public static string? Waystone(string english) => Data.Waystones.GetValueOrDefault(english);

    public static string? Tablet(string english) => Data.Tablets.GetValueOrDefault(english);

    public static string? Kind(string english) => Data.Kinds.GetValueOrDefault(english);

    // The line the client writes for this implicit ("在地圖內加入一個深淵").
    public static string? Implicit(string english) => Data.Implicits.Where(i => i.Value.Contains(english)).Select(i => i.Key).FirstOrDefault();

    public static string Label(string name) => Data.Labels[name];

    public static string LabelKey(string name) => Key(Data.Labels[name]);

    public static IReadOnlyList<(string English, string Chinese, string Island)> Rumours { get; } = Data.Rumours.Select(r => (r[0], r[1], r[2])).ToArray();

    public static RuneText? Rune(string id) => Data.Runes.GetValueOrDefault(id);

    public static bool Chinese(string text) => text.Any(c => c is >= '一' and <= '鿿');

    // Full-width digits, colons and brackets as the patterns write them; other text unchanged.
    public static string Plain(string line) => Chinese(line) ? ZhText.Width(line) : line;

    // Letters only (WaystoneMods.KeyOf), with the variants of a character folded.
    public static string Key(string line) => new(ZhText.Key(line).Where(char.IsLetter).ToArray());
}
