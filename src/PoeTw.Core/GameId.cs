namespace PoeTw.Core;

public enum GameId { Poe1 = 1, Poe2 = 2 }

public static class Games
{
    public static string Code(this GameId game) => game == GameId.Poe1 ? "poe1" : "poe2";

    public static string Shown(this GameId game) => game == GameId.Poe1 ? "POE1" : "POE2";

    // 兩款遊戲的執行檔名稱相同，只能靠視窗標題與安裝資料夾分辨。
    // 標題是遊戲自己寫的 "Path of Exile"／"Path of Exile 2"；標題讀不到時看資料夾。
    public static GameId? Of(string? windowTitle, string? folder)
    {
        var title = windowTitle?.Trim();
        if (title is { Length: > 0 } && title.StartsWith("Path of Exile", StringComparison.OrdinalIgnoreCase))
            return title["Path of Exile".Length..].TrimStart().StartsWith('2') ? GameId.Poe2 : GameId.Poe1;
        if (string.IsNullOrEmpty(folder))
            return null;
        return folder.Contains("Path of Exile 2", StringComparison.OrdinalIgnoreCase) ? GameId.Poe2
            : folder.Contains("Path of Exile", StringComparison.OrdinalIgnoreCase) ? GameId.Poe1
            : null;
    }
}
