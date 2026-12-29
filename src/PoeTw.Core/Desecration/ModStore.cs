using System.Text.Json;
using System.Text.Json.Nodes;
using PoeTw.Core.Data;

namespace PoeTw.Core.Desecration;

// 褻瀆詞綴表：隨程式安裝一份，之後和名稱資料走同一個頻道更新。一個檔案就是完整的一批（詞綴、底材、索引用的文字），
// 不會混用不同版本。頻道的 manifest 另外記錄「目前的遊戲版本是哪一版、那一版的內容雜湊、有沒有通過驗證」：
// 遊戲已經改版、而手上的資料不是那一版的內容時，不再顯示階級，直到換上新資料。
public sealed class ModStore(string shipped, string folder, Action<string>? log = null)
{
    private const string Name = "desecration-poe2", Key = "desecration";

    private sealed record State(string Checked, string Content, bool Verified, string? Reason);

    private readonly VersionedFile file = new(shipped, folder, Name);
    private readonly string stateFile = Path.Combine(folder, Name + ".state.json");
    private readonly Lock gate = new();
    private ModTable? table;
    private State? state;
    private bool read;

    // 執行中的遊戲版本（Client.txt，例如「1.0.1c」）；不知道時為 null。
    public string? GameVersion { get; set; }

    // 第一次用到時才載入。沒有可用的檔案時為 null。
    public ModTable? Table
    {
        get
        {
            lock (gate)
            {
                if (!read)
                {
                    (table, state, read) = (Load(), ReadState(), true);
                }
                return table;
            }
        }
    }

    private ModTable? Load()
    {
        ModTable? Try(string path)
        {
            try
            {
                return File.Exists(path) ? ModTable.Load(path) : null;
            }
            catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException)
            {
                log?.Invoke($"褻瀆詞綴資料 {Path.GetFileName(path)} 無法使用：{e.Message}");
                return null;
            }
        }
        var own = Try(file.Shipped);
        return file.Updated && Try(file.Active) is { } active && (own is null || DataStore.Compare(active.Patch, own.Patch) >= 0) ? active : own;
    }

    private State? ReadState()
    {
        try
        {
            return File.Exists(stateFile) ? JsonSerializer.Deserialize<State>(File.ReadAllText(stateFile)) : null;
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    // 不能用來判斷階級的原因；null：可以用。
    public string? Problem
    {
        get
        {
            if (Table is not { } mods)
                return "沒有可用的詞綴資料";
            string covers = mods.Patch;
            if (state is { } s && DataStore.Compare(s.Checked, mods.Patch) > 0)
            {
                if (!s.Verified)
                    return $"遊戲已更新到 {s.Checked}，詞綴資料仍是 {mods.Patch}（{s.Reason ?? "新版資料未通過驗證"}）";
                if (s.Content != mods.Content)
                    return $"遊戲已更新到 {s.Checked}，新版詞綴資料尚未下載";
                covers = s.Checked;
            }
            return GameVersion is { } running && DataStore.Compare(Numbers(running), Numbers(covers)) > 0 ? $"遊戲版本 {running} 比詞綴資料（{covers}）新" : null;
        }
    }

    // 「1.0.1c」與「1.0.1.2.2」都取前三段；字母是小修正，遊戲紀錄與更新伺服器的寫法不同，無法比較。
    private static string Numbers(string version) => string.Join('.', version.TrimEnd([.. "abcdefghijklmnopqrstuvwxyz"]).Split('.').Take(3));

    public bool CanRollBack => file.CanRollBack;

    public bool RollBack()
    {
        lock (gate)
        {
            if (!file.RollBack())
                return false;
            read = false;
        }
        return true;
    }

    // 有新的內容就下載換上，並記下頻道目前的狀態。回傳是否換上新版。
    public async Task<bool> UpdateAsync(HttpClient http, CancellationToken cancel = default)
    {
        var manifest = JsonNode.Parse(await http.GetStringAsync(DataStore.Channel + "manifest.json", cancel));
        if (manifest?[Key] is not JsonObject entry)
            return false; // 頻道還沒有這份資料
        var current = Table;
        string patch = (string)entry["patch"]!, latest = (string)entry["checked"]!, content = (string)entry["content"]!, sha = (string)entry["sha256"]!;
        bool readable = (int?)entry["format"] == ModTable.Format, verified = (bool?)entry["verified"] == true;
        Remember(new(latest, content, verified && readable, readable ? (string?)entry["reason"] : "需要較新的程式版本"));
        if (!readable || current is not null && (current.Content == content || DataStore.Compare(patch, current.Patch) < 0) || file.Known(sha))
            return false;
        Install(await http.GetByteArrayAsync(DataStore.Channel + ModTable.FileName, cancel), sha, content);
        log?.Invoke($"褻瀆詞綴資料更新為 {patch}");
        return true;
    }

    private void Remember(State now)
    {
        lock (gate)
        {
            if (now == state)
                return;
            Directory.CreateDirectory(folder);
            File.WriteAllText(stateFile + ".part", JsonSerializer.Serialize(now));
            File.Move(stateFile + ".part", stateFile, overwrite: true);
            state = now;
        }
    }

    // 核對通過才換上。
    public void Install(byte[] body, string sha, string content)
    {
        if (VersionedFile.Hash(body) != sha)
            throw new InvalidDataException("褻瀆詞綴資料的雜湊值不符");
        using var stream = new MemoryStream(body);
        var next = ModTable.Parse(stream);
        if (next.Content != content)
            throw new InvalidDataException("褻瀆詞綴資料的內容與清單不符");
        if (Table is { } current && Enum.GetValues<ModPool>().Any(p => next.Entries.Count(e => e.Pool == p) < current.Entries.Count(e => e.Pool == p) * .7))
            throw new InvalidDataException("褻瀆詞綴資料比現有的少了三成以上，不採用");
        lock (gate)
        {
            file.Replace(body);
            read = false;
        }
    }
}
