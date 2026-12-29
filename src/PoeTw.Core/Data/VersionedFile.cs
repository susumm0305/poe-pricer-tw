using System.Security.Cryptography;

namespace PoeTw.Core.Data;

// 一份隨程式安裝、之後獨立更新的資料檔。
//   <folder>/<name>.json（使用中）、<name>.previous.json（上一版）、<name>.json.info（使用者退回的版本的雜湊值）。
// 換上新版：先完整寫到 .part 再改名，所以中途關閉程式不會留下寫到一半的檔案；上一個有效版本保留供還原。
internal sealed class VersionedFile(string shipped, string folder, string name)
{
    public string Shipped { get; } = Path.Combine(shipped, name + ".json");
    public string Active { get; } = Path.Combine(folder, name + ".json");
    private readonly string previous = Path.Combine(folder, name + ".previous.json");
    private string Note => Active + ".info";

    public bool Updated => File.Exists(Active);
    public string Current => Updated ? Active : Shipped;
    public bool CanRollBack => File.Exists(previous);

    public static string Hash(byte[] body) => Convert.ToHexStringLower(SHA256.HashData(body));

    // 已經是這一份，或是使用者退回過的那一份：不必下載。
    public bool Known(string sha) => Hash(File.ReadAllBytes(Current)) == sha || File.Exists(Note) && File.ReadAllText(Note).Trim() == sha;

    public void Replace(byte[] body)
    {
        Directory.CreateDirectory(folder);
        string part = Active + ".part";
        File.WriteAllBytes(part, body);
        File.Copy(Current, previous, overwrite: true);
        File.Move(part, Active, overwrite: true);
    }

    // 被放棄的版本記下雜湊值，下次更新不再換上同一份。
    public bool RollBack()
    {
        if (!CanRollBack)
            return false;
        string rejected = Hash(File.ReadAllBytes(Active));
        File.Move(previous, Active, overwrite: true);
        File.WriteAllText(Note, rejected);
        return true;
    }
}
