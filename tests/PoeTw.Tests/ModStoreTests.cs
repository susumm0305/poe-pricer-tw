using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using PoeTw.Core.Desecration;

namespace PoeTw.Tests;

// 褻瀆詞綴表的更新：任何一步出錯，上一個有效版本都要能用；不能確認相容時要說明原因，不能拿舊資料顯示階級。
public class ModStoreTests
{
    private static readonly string Shipped = Path.Combine(AppContext.BaseDirectory, "data");
    private static readonly string Original = File.ReadAllText(Path.Combine(Shipped, ModTable.FileName));
    private static string Patch => (string)JsonNode.Parse(Original)!["patch"]!;

    private static string Temporary() => Directory.CreateTempSubdirectory("poe-tw-mods-").FullName;

    // 頻道：change 修改內容（雜湊跟著算），state 修改 manifest 的狀態；broken 讓檔案內容與雜湊不符。
    private sealed class Channel(string patch, bool newContent = true, Action<JsonObject>? change = null, Action<JsonObject>? state = null, bool broken = false, bool offline = false) : HttpMessageHandler
    {
        public int Downloads;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (offline)
                throw new HttpRequestException("沒有網路");
            var data = JsonNode.Parse(Original)!.AsObject();
            data["patch"] = patch;
            if (newContent)
                data["content"] = "content of " + patch;
            change?.Invoke(data);
            string body = data.ToJsonString();
            if (request.RequestUri!.Segments[^1] == ModTable.FileName)
            {
                Downloads++;
                return Answer(broken ? body[..(body.Length / 2)] : body);
            }
            var entry = new JsonObject { ["format"] = ModTable.Format, ["patch"] = patch, ["checked"] = patch, ["verified"] = true, ["content"] = (string)data["content"]!, ["sha256"] = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(body))) };
            state?.Invoke(entry);
            return Answer(new JsonObject { ["format"] = 1, ["games"] = new JsonObject(), ["desecration"] = entry }.ToJsonString());
        }

        private static Task<HttpResponseMessage> Answer(string text) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(text, Encoding.UTF8) });
    }

    private static async Task<bool> Update(ModStore store, HttpMessageHandler channel)
    {
        using var http = new HttpClient(channel);
        return await store.UpdateAsync(http, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task NewContentIsInstalledOnceAndCanBeRolledBack()
    {
        string folder = Temporary();
        var store = new ModStore(Shipped, folder);
        Assert.Null(store.Problem);
        var channel = new Channel("9.0.0");
        Assert.True(await Update(store, channel));
        Assert.Equal("9.0.0", store.Table!.Patch);
        Assert.Null(store.Problem);
        Assert.False(await Update(store, channel));
        // 重新開啟程式仍是新版。
        Assert.Equal("9.0.0", new ModStore(Shipped, folder).Table!.Patch);
        Assert.True(store.RollBack());
        Assert.Equal(Patch, store.Table!.Patch);
        Assert.NotNull(store.Problem); // 遊戲是 9.0.0，退回的資料不是
        Assert.False(await Update(store, channel)); // 退回的版本不會自動再裝上
        Assert.Equal(1, channel.Downloads);
    }

    [Fact] // 遊戲小改版而詞綴沒變：不必下載，資料照常使用
    public async Task TheSameContentForANewPatchNeedsNoDownload()
    {
        var store = new ModStore(Shipped, Temporary());
        var channel = new Channel("9.0.0", newContent: false);
        Assert.False(await Update(store, channel));
        Assert.Equal(0, channel.Downloads);
        store.GameVersion = "9.0.0b";
        Assert.Null(store.Problem);
    }

    [Fact] // 遊戲已改版、新資料沒有通過驗證：保留檔案，但不用來顯示階級
    public async Task UnverifiedDataForTheNewPatchIsNotUsed()
    {
        string folder = Temporary();
        var store = new ModStore(Shipped, folder);
        var channel = new Channel("9.0.0", state: e => (e["patch"], e["verified"], e["reason"], e["content"]) = (Patch, false, "沒有獨立來源可以佐證", JsonNode.Parse(Original)!["content"]!.DeepClone()));
        Assert.False(await Update(store, channel));
        Assert.Contains("沒有獨立來源可以佐證", store.Problem);
        Assert.Contains("9.0.0", new ModStore(Shipped, folder).Problem); // 離線重開也記得
        Assert.NotNull(store.Table);
        // 之後通過驗證就恢復。
        Assert.True(await Update(store, new Channel("9.0.0")));
        Assert.Null(store.Problem);
    }

    [Fact]
    public async Task ABrokenDownloadLeavesTheOldDataAndSaysSo()
    {
        string folder = Temporary();
        var store = new ModStore(Shipped, folder);
        await Assert.ThrowsAsync<InvalidDataException>(() => Update(store, new Channel("9.0.0", broken: true)));
        Assert.Equal(Patch, store.Table!.Patch);
        Assert.Contains("尚未下載", store.Problem);
        Assert.False(File.Exists(Path.Combine(folder, ModTable.FileName)));
    }

    [Fact]
    public async Task ShrunkenIncompleteOrNewerFormatsAreRefused()
    {
        var store = new ModStore(Shipped, Temporary());
        await Assert.ThrowsAsync<InvalidDataException>(() => Update(store, new Channel("9.0.0", change: d => d["entries"] = new JsonArray([.. d["entries"]!.AsArray().Take(900).Select(e => e!.DeepClone())]))));
        await Assert.ThrowsAsync<InvalidDataException>(() => Update(store, new Channel("9.0.0", change: d => d["entries"]![0]!.AsObject().Remove("tiers"))));
        await Assert.ThrowsAsync<InvalidDataException>(() => Update(store, new Channel("9.0.0", state: e => e["content"] = "another")));
        Assert.Equal(Patch, store.Table!.Patch);
        // 格式太新：不下載，並說明需要更新程式。
        var newer = new Channel("9.0.0", state: e => e["format"] = ModTable.Format + 1);
        Assert.False(await Update(store, newer));
        Assert.Equal(0, newer.Downloads);
        Assert.Contains("需要較新的程式版本", store.Problem);
    }

    [Fact] // 程式比頻道新（格式已改、頻道還沒重新產生）：同一個遊戲版本照常使用自己的資料
    public async Task AnOlderFormatOnTheChannelChangesNothing()
    {
        var store = new ModStore(Shipped, Temporary());
        var old = new Channel(Patch, state: e => e["format"] = ModTable.Format - 1);
        Assert.False(await Update(store, old));
        Assert.Equal(0, old.Downloads);
        Assert.Null(store.Problem);
    }

    [Fact] // 寫到一半就關閉程式、或檔案事後損壞
    public async Task AnInterruptedOrDamagedFileFallsBackToTheShippedOne()
    {
        string folder = Temporary();
        await File.WriteAllTextAsync(Path.Combine(folder, ModTable.FileName + ".part"), "{\"format\":1,", TestContext.Current.CancellationToken);
        Assert.Equal(Patch, new ModStore(Shipped, folder).Table!.Patch);
        await File.WriteAllTextAsync(Path.Combine(folder, ModTable.FileName), Original[..5000], TestContext.Current.CancellationToken);
        var log = new List<string>();
        var store = new ModStore(Shipped, folder, log.Add);
        Assert.Equal(Patch, store.Table!.Patch);
        Assert.Single(log);
        // 損壞的檔案不影響之後的更新。
        Assert.True(await Update(store, new Channel("9.0.0")));
        Assert.Equal("9.0.0", store.Table!.Patch);
    }

    [Fact]
    public async Task WithoutANetworkTheDataAtHandIsUsed()
    {
        var store = new ModStore(Shipped, Temporary());
        await Assert.ThrowsAsync<HttpRequestException>(() => Update(store, new Channel("9.0.0", offline: true)));
        Assert.NotNull(store.Table);
        Assert.Null(store.Problem);
        // 遊戲本身比資料新：即使沒有網路也知道。
        store.GameVersion = "9.1.0";
        Assert.Contains("9.1.0", store.Problem);
        store.GameVersion = string.Join('.', Patch.Split('.').Take(3)) + "f";
        Assert.Null(store.Problem);
    }

    [Fact] // 完全沒有檔案：只有這個功能不能用
    public void WithoutAnyFileThereIsAReason()
    {
        var store = new ModStore(Temporary(), Temporary());
        Assert.Null(store.Table);
        Assert.NotNull(store.Problem);
    }
}
