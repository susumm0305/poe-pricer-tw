using System.Text.Json.Nodes;
using OpenCvSharp;
using Poe2Pricer.Core;
using Poe2Pricer.Core.Ground;
using Poe2Pricer.Core.Market;
using PoeTw.Core.Data;
using PoeTw.Core.Ground;
using PoeTw.Core.Market;
using PoeTw.Core.Ocr;

namespace PoeTw.WinTests;

// 整條流程：按一次鍵擷取一張畫面、標價、再按一次或離開遊戲就消失。畫面是合成圖。
public sealed class OverlayTests : IDisposable
{
    private static readonly string Root = Folder(AppContext.BaseDirectory);
    private static string Folder(string from) => File.Exists(Path.Combine(from, "Poe2Pricer.sln")) ? from : Folder(Path.GetDirectoryName(from)!);

    private sealed class Still(GameId game) : IGameScreen
    {
        private readonly Mat picture = Cv2.ImRead(Path.Combine(AppContext.BaseDirectory, "fixtures", $"ground-{(game == GameId.Poe1 ? "poe1" : "poe2")}.jpg"));
        public int Captures;
        public bool Front = true;
        public bool InFront => Front;
        public GameId Game => game;

        public GameCapture.Frame? Capture(Box? area = null)
        {
            Interlocked.Increment(ref Captures);
            return GameCapture.Stored(picture, (5, 5), area, language: GameLanguage.Chinese) with { Game = game };
        }

        public GameCapture.Shot? Snapshot() => null;
    }

    private sealed class Prices(MarketBook market) : IPrices
    {
        private readonly PriceBook book = new(market.League) { Market = market };
        public Task Loading = Task.CompletedTask;
        public async Task<PriceBook> GetAsync()
        {
            await Loading;
            return book;
        }
        public PriceBook? Ready => Loading.IsCompleted ? book : null;
    }

    private readonly DataStore names = new(Path.Combine(Root, "data", "tw"), Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")), _ => { });
    private readonly GroundReaders readers;
    private readonly Pipeline pipeline = new(Path.Combine(Root, "data", "catalog"), Path.Combine(Root, "data", "ui"));

    public OverlayTests()
    {
        readers = new(Path.Combine(Root, "data", "ocr"), names);
        pipeline.Titles.Chinese = readers;
    }

    public void Dispose()
    {
        pipeline.Dispose();
        readers.Dispose();
    }

    // 畫面上每個標籤的物品都給 7 個小單位的價格；另給一個畫面上沒有的物品當反例。
    private static MarketBook Market(GameId game, IEnumerable<string> english)
    {
        string low = game == GameId.Poe1 ? "chaos" : "exalted";
        var items = english.Append("Mirror of Kalandra").Distinct().Select((name, i) => (Id: "i" + i, Name: name)).ToArray();
        var body = new JsonObject
        {
            ["core"] = new JsonObject { ["primary"] = low, ["rates"] = new JsonObject { ["divine"] = 0.005 } },
            ["items"] = new JsonArray([.. items.Select(i => new JsonObject { ["id"] = i.Id, ["name"] = i.Name })]),
            ["lines"] = new JsonArray([.. items.Select(i => new JsonObject { ["id"] = i.Id, ["primaryValue"] = 7 })]),
        };
        var book = new MarketBook(game, "Test");
        book.Add(new("Currency", MarketKind.Exchange), JsonNode.Parse(body.ToJsonString())!, DateTimeOffset.UtcNow);
        return book;
    }

    // 辨識要一秒左右，等不及連按的每一次都不能取消前一次；沒有價格可顯示時，下一次按鍵要重新讀取，不是「隱藏」。
    [Fact]
    public async Task PressingAgainNeverTakesThePricesAway()
    {
        var told = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "fixtures", "ground-poe1.json")))!["labels"]!.AsArray();
        var none = new Prices(Market(GameId.Poe1, []));
        var all = new Prices(Market(GameId.Poe1, told.Select(l => (string?)l!["english"]).OfType<string>()));
        var settings = new Settings { GroundMinimum = 0 };
        var screen = new Still(GameId.Poe1);
        foreach (var prices in new[] { all, none })
        {
            screen.Captures = 0;
            using var ground = new GroundGameWindow(readers, () => prices.Ready, settings, TimeProvider.System);
            using var engine = new OverlayEngine(GameWindows.Standard(pipeline, ground: ground), screen, prices, () => RumourBook.LoadCached(), settings, TimeProvider.System, _ => { });
            Scene? drawn = null;
            engine.Draw += s => drawn = s;
            engine.Toggle();
            await Task.Delay(120, TestContext.Current.CancellationToken);
            engine.Toggle();
            await Task.Delay(60, TestContext.Current.CancellationToken);
            engine.Toggle();
            await engine.IdleAsync();
            Assert.Equal(1, screen.Captures);
            Assert.True(prices == all ? drawn is { Labels.Length: > 1 } : drawn is { Labels: [{ Text: var why }] } && why == Texts.Get("NothingPriced"));
            if (prices == all)
                continue;
            engine.Toggle();
            await engine.IdleAsync();
            Assert.Equal(2, screen.Captures);
            await Task.Delay(Tuning.Control.NoticeStands + TimeSpan.FromSeconds(1), TestContext.Current.CancellationToken);
            Assert.Null(drawn); // 提示會自己消失
        }
    }

    [Theory] // 價格還在載入時玩家已經走開：畫面上的位置不再正確，不能畫出來
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task WhoMovesWhileThePricesLoadGetsNone(bool moves, bool shown)
    {
        var told = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "fixtures", "ground-poe1.json")))!["labels"]!.AsArray();
        var loading = new TaskCompletionSource();
        var prices = new Prices(Market(GameId.Poe1, told.Select(l => (string?)l!["english"]).OfType<string>())) { Loading = loading.Task };
        var settings = new Settings { GroundMinimum = 0 };
        var screen = new Still(GameId.Poe1);
        using var ground = new GroundGameWindow(readers, () => prices.Ready, settings, TimeProvider.System);
        using var engine = new OverlayEngine(GameWindows.Standard(pipeline, ground: ground), screen, prices, () => RumourBook.LoadCached(), settings, TimeProvider.System, _ => { });
        bool acted = false, drew = false;
        engine.PlayerActed = () => Interlocked.Exchange(ref acted, false);
        engine.Draw += s => drew |= s is { Labels.Length: > 1 }; // 一行提示不算
        engine.Toggle();
        await Task.Delay(3000, TestContext.Current.CancellationToken);
        Assert.False(drew);
        Volatile.Write(ref acted, moves);
        await Task.Delay(500, TestContext.Current.CancellationToken);
        loading.SetResult();
        await engine.IdleAsync();
        Assert.Equal(shown, drew);
        Assert.Equal(1, screen.Captures);
    }

    [Theory]
    [InlineData(GameId.Poe1)]
    [InlineData(GameId.Poe2)]
    public async Task OnePressReadsOnePictureAndTheSecondHides(GameId game)
    {
        var told = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "fixtures", $"ground-{(game == GameId.Poe1 ? "poe1" : "poe2")}.json")))!["labels"]!.AsArray();
        var wanted = told.Where(l => (string?)l!["english"] is not null).Select(l => (English: (string)l!["english"]!, Count: (int)l["count"]!, X: (int)l["x"]!, Y: (int)l["y"]!, W: (int)l["w"]!, H: (int)l["h"]!)).ToArray();
        var settings = new Settings { GroundMinimum = 0 };
        Assert.False(settings.AutomaticReading); // 預設只在按鍵時讀取
        var prices = new Prices(Market(game, wanted.Select(w => w.English)));
        var screen = new Still(game);
        using var ground = new GroundGameWindow(readers, () => prices.Ready, settings, TimeProvider.System);
        var log = new List<string>();
        using var engine = new OverlayEngine(GameWindows.Standard(pipeline, ground: ground), screen, prices, () => RumourBook.LoadCached(), settings, TimeProvider.System, l => { lock (log) log.Add(l); });
        Scene? drawn = null;
        engine.Draw += s => drawn = s;

        await Task.Delay(500, TestContext.Current.CancellationToken);
        Assert.Equal(0, screen.Captures); // 沒有按鍵就不擷取

        engine.Toggle();
        await engine.IdleAsync();
        Assert.True(screen.Captures == 1, $"{screen.Captures} captures\n" + string.Join("\n", log));
        Assert.True(drawn is { Labels.Length: > 0 }, string.Join("\n", log));
        string shown = string.Join("\n", drawn!.Labels.Select(l => $"{l.Text} {l.Bounds}"));
        int found = wanted.Count(w => drawn.Labels.Any(l => (w.Count * 7 >= 200 ? l.Text!.EndsWith("div") : l.Text!.StartsWith($"{w.Count * 7} ")) && Near(l.Bounds, w)));
        Assert.True(found >= wanted.Length * .9, $"{found} of {wanted.Length}\n{shown}");

        await Task.Delay(1000, TestContext.Current.CancellationToken);
        Assert.Equal(1, screen.Captures); // 顯示期間也不再擷取

        engine.Toggle();
        await engine.IdleAsync();
        Assert.True(drawn is null || drawn.Labels.Length == 0);

        engine.Toggle();
        await engine.IdleAsync();
        Assert.Equal(2, screen.Captures);
        Assert.True(drawn is { Labels.Length: > 0 });
        screen.Front = false;
        engine.ForegroundChanged();
        await engine.IdleAsync();
        Assert.True(drawn is null || drawn.Labels.Length == 0); // 離開遊戲視窗就清除

        // 標價框要在物品旁邊：與標籤同一行，水平距離不超過一個標籤高。
        static bool Near(Box b, (string English, int Count, int X, int Y, int W, int H) w) =>
            Math.Abs(b.Y + b.Height / 2.0 - (w.Y + w.H / 2.0)) < w.H * 1.6 && b.X < w.X + w.W + w.H && b.Right > w.X - w.H;
    }
}
