using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using OpenCvSharp;
using PoeTw.Core;
using PoeTw.Core.Data;
using PoeTw.Core.Diagnostics;
using PoeTw.Core.Ground;
using PoeTw.Core.Market;
using PoeTw.Core.Names;

namespace PoeTw.Tests;

public class DataTests
{
    private static readonly string Shipped = Path.Combine(AppContext.BaseDirectory, "data");

    private static string Temporary() => Directory.CreateTempSubdirectory("poe-tw-").FullName;

    // 頻道的回應：manifest 與檔案；broken：檔案內容與雜湊值不符。
    private sealed class Channel(string patch, Func<string, string>? change = null, bool broken = false) : HttpMessageHandler
    {
        public int Downloads;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string file = request.RequestUri!.Segments[^1];
            string Body(string game)
            {
                var node = JsonNode.Parse(File.ReadAllText(Path.Combine(Shipped, $"names-{game}.json")))!;
                node["patch"] = patch;
                string text = node.ToJsonString();
                return change?.Invoke(text) ?? text;
            }
            string answer = file == "manifest.json"
                ? new JsonObject { ["format"] = 1, ["games"] = new JsonObject { ["poe2"] = new JsonObject { ["patch"] = patch, ["sha256"] = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Body("poe2")))) } } }.ToJsonString()
                : Body("poe2") + (broken ? " " : "");
            if (file != "manifest.json")
                Downloads++;
            return Task.FromResult(new HttpResponseMessage { Content = new StringContent(answer, Encoding.UTF8) });
        }
    }

    [Fact]
    public async Task NewDataIsInstalledOnceAndCanBeRolledBack()
    {
        var store = new DataStore(Shipped, Temporary());
        string before = store.Load(GameId.Poe2).Patch;
        var channel = new Channel("99.0");
        using var http = new HttpClient(channel);
        Assert.Equal([GameId.Poe2], await store.UpdateAsync(http));
        Assert.Equal("99.0", store.Load(GameId.Poe2).Patch);
        Assert.Empty(await store.UpdateAsync(http));
        Assert.True(store.RollBack(GameId.Poe2));
        Assert.Equal(before, store.Load(GameId.Poe2).Patch);
        // 使用者退回的版本不會自動再裝上。
        Assert.Empty(await store.UpdateAsync(http));
        Assert.Equal(1, channel.Downloads);
    }

    [Fact]
    public async Task BrokenOrShrunkenDataLeavesTheOldOneInUse()
    {
        var store = new DataStore(Shipped, Temporary());
        string before = store.Load(GameId.Poe2).Patch;
        using var broken = new HttpClient(new Channel("99.0", broken: true));
        await Assert.ThrowsAsync<InvalidDataException>(() => store.UpdateAsync(broken));
        static string Half(string text)
        {
            var node = JsonNode.Parse(text)!;
            node["items"] = new JsonArray([.. node["items"]!.AsArray().Take(1200).Select(i => i!.DeepClone())]);
            return node.ToJsonString();
        }
        using var shrunken = new HttpClient(new Channel("99.0", Half));
        await Assert.ThrowsAsync<InvalidDataException>(() => store.UpdateAsync(shrunken));
        Assert.Equal(before, store.Load(GameId.Poe2).Patch);
    }

    [Fact]
    public void VersionsAreComparedByNumber()
    {
        Assert.True(DataStore.Compare("3.30.0.10", "3.30.0.9.2") > 0);
        Assert.Equal(0, DataStore.Compare("1.0.1.2.2", "1.0.1.2.2"));
    }

    [Fact]
    public void ADiagnosisIsPackedWithMaskedPicturesAndASummary()
    {
        var root = Temporary();
        using var picture = new Mat(1440, 2560, MatType.CV_8UC3, new Scalar(200, 200, 200));
        var item = new GroundText(new Rect(1200, 700, 200, 34), "混沌石", .99f, new LabelMatch(new LabelItem(new("Chaos Orb", "混沌石", "StackableCurrency", false), 3), Doubt.None, double.PositiveInfinity, Rival: "富豪石"), 8);
        var chat = item with { Box = new Rect(100, 900, 200, 34), Text = "聊天內容" };
        var scan = new GroundScan([item, chat], 100, 200, 2);
        using var recorder = new SessionRecorder(root, new JsonObject { ["program"] = "test" });
        recorder.Reading(new(DateTimeOffset.UtcNow, scan, scan.Texts.Select(t => GroundValuer.Value(t, null, new())).ToArray()), picture, GameId.Poe2, "zh-Hant", byKey: true);
        recorder.Log(@"Error: C:\Users\somebody\file missing");
        recorder.Performance();
        var zip = recorder.Finish(["地面標價", "祭祀"]);
        using var archive = ZipFile.OpenRead(zip);
        string Read(string name)
        {
            using var reader = new StreamReader(archive.Entries.Single(e => e.FullName == name).Open());
            return reader.ReadToEnd();
        }
        var events = Read("events.jsonl");
        Assert.Contains("混沌石", events);
        Assert.DoesNotContain("聊天內容", events);
        Assert.Contains("\"reason\":\"NoQuote\"", events);
        Assert.Contains("\"rival\":\"富豪石\"", events);
        Assert.DoesNotContain("somebody", events);
        Assert.Contains("- 祭祀", Read("摘要.md"));
        using var bytes = new MemoryStream();
        archive.GetEntry("f0001.jpg")!.Open().CopyTo(bytes);
        using var saved = Cv2.ImDecode(bytes.ToArray(), ImreadModes.Color);
        Assert.True(saved.At<Vec3b>(900, 100).Item0 < 10);
        Assert.True(saved.At<Vec3b>(700, 1200).Item0 > 190);
        Assert.Equal(1, SessionRecorder.Clear(root));
    }
}
