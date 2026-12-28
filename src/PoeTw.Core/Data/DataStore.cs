using System.Security.Cryptography;
using System.Text.Json.Nodes;
using PoeTw.Core.Names;

namespace PoeTw.Core.Data;

// 一款遊戲目前使用的名稱資料。
public sealed record DataVersion(GameId Game, string Patch, DateTimeOffset? Built, string File, bool Shipped);

// 官方中英名稱資料：隨程式安裝一份，之後獨立於程式更新。
//   下載 → 核對雜湊值與內容 → 換上；上一個有效版本保留供還原。任何一步失敗都沿用現有版本。
// 資料夾：<folder>/names-poe1.json（使用中）、names-poe1.previous.json（上一版）。
public sealed class DataStore(string shipped, string folder, Action<string>? log = null)
{
    public const string Channel = "https://github.com/susumm0305/poe-pricer-tw/releases/download/data/";

    private readonly Lock gate = new();
    private readonly Dictionary<GameId, NameData> loaded = [];

    // 換上新版或還原之後。
    public event Action<GameId>? Changed;

    private string Active(GameId game) => Path.Combine(folder, $"names-{game.Code()}.json");
    private string Previous(GameId game) => Path.Combine(folder, $"names-{game.Code()}.previous.json");
    private string Shipped(GameId game) => Path.Combine(shipped, $"names-{game.Code()}.json");
    private string Note(string file) => file + ".info";

    // 使用中的資料；下載的那份損壞或比隨程式安裝的舊時，用隨程式安裝的。
    public NameData Load(GameId game)
    {
        lock (gate)
            return loaded.TryGetValue(game, out var data) ? data : loaded[game] = Read(game);
    }

    private NameData Read(GameId game)
    {
        var own = NameData.Load(Shipped(game));
        if (!File.Exists(Active(game)))
            return own;
        try
        {
            var active = NameData.Load(Active(game));
            if (active.Ids.Count == 0)
                active.Ids = own.Ids;
            return active.Game == game && Compare(active.Patch, own.Patch) >= 0 ? active : own;
        }
        catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            log?.Invoke($"名稱資料 {game.Shown()} 無法使用，改用隨程式安裝的版本：{e.Message}");
            return own;
        }
    }

    public bool CanRollBack(GameId game) => File.Exists(Previous(game));

    public bool RollBack(GameId game)
    {
        lock (gate)
        {
            if (!CanRollBack(game))
                return false;
            // 被放棄的版本記下雜湊值，下次更新不再換上同一份。
            var rejected = Hash(File.ReadAllBytes(Active(game)));
            File.Move(Previous(game), Active(game), overwrite: true);
            File.WriteAllText(Note(Active(game)), rejected);
            loaded.Remove(game);
        }
        Changed?.Invoke(game);
        return true;
    }

    // 查詢頻道上的版本，較新就下載。回傳換上新版的遊戲。
    public async Task<IReadOnlyList<GameId>> UpdateAsync(HttpClient http, CancellationToken cancel = default)
    {
        var manifest = JsonNode.Parse(await http.GetStringAsync(Channel + "manifest.json", cancel)) ?? throw new InvalidDataException("manifest 是空的");
        if ((int?)manifest["format"] != NameData.Format)
            throw new InvalidDataException($"資料格式 {manifest["format"]} 需要較新的程式版本");
        var updated = new List<GameId>();
        foreach (var game in new[] { GameId.Poe1, GameId.Poe2 })
        {
            if (manifest["games"]?[game.Code()] is not { } entry)
                continue;
            string patch = (string)entry["patch"]!, sha = (string)entry["sha256"]!;
            var current = Load(game);
            var file = File.Exists(Active(game)) ? Active(game) : Shipped(game);
            if (Compare(patch, current.Patch) < 0 || Hash(File.ReadAllBytes(file)) == sha || Rejected(game) == sha)
                continue;
            var body = await http.GetByteArrayAsync(Channel + $"names-{game.Code()}.json", cancel);
            Install(game, body, sha, current);
            updated.Add(game);
            log?.Invoke($"名稱資料 {game.Shown()} 更新為 {patch}");
        }
        return updated;
    }

    private string? Rejected(GameId game) => File.Exists(Note(Active(game))) ? File.ReadAllText(Note(Active(game))).Trim() : null;

    // 核對通過才換上；current：現有資料，用來擋下明顯殘缺的新資料。
    public void Install(GameId game, byte[] body, string sha, NameData current)
    {
        if (Hash(body) != sha)
            throw new InvalidDataException($"{game.Shown()} 名稱資料的雜湊值不符");
        var data = NameData.Parse(System.Text.Encoding.UTF8.GetString(body));
        if (data.Game != game)
            throw new InvalidDataException($"{game.Shown()} 名稱資料是另一款遊戲的");
        if (data.Items.Count < current.Items.Count * .9 || data.Uniques.Count < current.Uniques.Count * .9)
            throw new InvalidDataException($"{game.Shown()} 名稱資料比現有的少了一成以上，不採用");
        lock (gate)
        {
            Directory.CreateDirectory(folder);
            var part = Active(game) + ".part";
            File.WriteAllBytes(part, body);
            File.Copy(File.Exists(Active(game)) ? Active(game) : Shipped(game), Previous(game), overwrite: true);
            File.Move(part, Active(game), overwrite: true);
            loaded.Remove(game);
        }
        Changed?.Invoke(game);
    }

    private static string Hash(byte[] body) => Convert.ToHexStringLower(SHA256.HashData(body));

    // 版本號逐段比較："3.30.0.10" 比 "3.30.0.9.2" 新。
    public static int Compare(string a, string b)
    {
        int[] Parts(string s) => s.Split('.').Select(p => int.TryParse(p, out int n) ? n : 0).ToArray();
        int[] x = Parts(a), y = Parts(b);
        for (int i = 0; i < Math.Max(x.Length, y.Length); i++)
            if ((x.ElementAtOrDefault(i), y.ElementAtOrDefault(i)) is var (p, q) && p != q)
                return p.CompareTo(q);
        return 0;
    }
}
