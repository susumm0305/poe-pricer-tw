using System.Text.Json.Nodes;
using OpenCvSharp;
using Poe2Pricer.Core;
using Poe2Pricer.Core.Ground;
using Poe2Pricer.Core.Market;
using PoeTw.Core.Data;
using PoeTw.Core.Desecration;
using PoeTw.Core.Ground;

namespace PoeTw.WinTests;

// 靈魂之井三選一的整條流程：按一次鍵、擷取一張畫面、三個選項旁出現標示、換畫面後不留下舊結果。
// well.jpg 是合成圖（旁邊有一個物品說明視窗）；真實截圖由 CI 下載，見 tools/tw/fetch_wells.py。
public sealed class RevealTests : IDisposable
{
    private static readonly string Root = Folder(AppContext.BaseDirectory);
    private static readonly string Fixtures = Path.Combine(AppContext.BaseDirectory, "fixtures");
    private static string Folder(string from) => File.Exists(Path.Combine(from, "Poe2Pricer.sln")) ? from : Folder(Path.GetDirectoryName(from)!);

    private sealed class Still(GameId game, string file) : IGameScreen
    {
        public string Picture = Path.Combine(Fixtures, file);
        public int Captures;
        public bool InFront => true;
        public GameId Game => game;

        public GameCapture.Frame? Capture(Box? area = null)
        {
            Interlocked.Increment(ref Captures);
            return GameCapture.Stored(Cv2.ImRead(Picture), (5, 5), area, language: GameLanguage.Chinese) with { Game = game };
        }

        public GameCapture.Shot? Snapshot() => null;
    }

    private sealed class NoPrices : IPrices
    {
        public Task<PriceBook> GetAsync() => Task.FromResult(new PriceBook("Test"));
        public PriceBook? Ready => null;
    }

    private readonly string temporary = Directory.CreateTempSubdirectory("poe-tw-reveal-").FullName;
    private readonly DataStore names;
    private readonly GroundReaders readers;
    private readonly Pipeline pipeline = new(Path.Combine(Root, "data", "catalog"), Path.Combine(Root, "data", "ui"));

    public RevealTests()
    {
        names = new(Path.Combine(Root, "data", "tw"), temporary, _ => { });
        readers = new(Path.Combine(Root, "data", "ocr"), names);
        pipeline.Titles.Chinese = readers;
    }

    public void Dispose()
    {
        pipeline.Dispose();
        readers.Dispose();
        Directory.Delete(temporary, true);
    }

    private ModStore Mods(List<string>? log = null, string? shipped = null) => new(shipped ?? Path.Combine(Root, "data", "tw"), temporary, l => log?.Add(l));

    private GroundGameWindow Ground(ModStore mods, Settings settings) =>
        new(readers, () => null, settings, TimeProvider.System) { Reveal = new(readers, mods, (key, with) => Texts.In("zh-Hant", key, with)) };

    private OverlayEngine Engine(GroundGameWindow ground, IGameScreen screen, Settings settings, List<string> log) =>
        new(GameWindows.Standard(pipeline, ground: ground), screen, new NoPrices(), () => RumourBook.LoadCached(), settings, TimeProvider.System, l => { lock (log) log.Add(l); });

    [Fact]
    public async Task OnePressLabelsTheThreeOptionsAndANewPressReplacesThem()
    {
        var settings = new Settings();
        Assert.True(settings.Desecration);
        var screen = new Still(GameId.Poe2, "well.jpg");
        var log = new List<string>();
        using var ground = Ground(Mods(), settings);
        using var engine = Engine(ground, screen, settings, log);
        Scene? drawn = null;
        engine.Draw += s => drawn = s;
        engine.Toggle();
        await engine.IdleAsync();
        string all = string.Join("\n", log);
        Assert.True(drawn is { Labels.Length: 6 }, all);
        string[] texts = [.. drawn!.Labels.Select(l => l.Text!)];
        // 三個選項、六行文字；階級見 well.json。
        Assert.True(texts[0].StartsWith("T2｜") && texts[0].Contains("（目前 67）") && texts[1].Contains("（目前 157）"), all);
        Assert.True(texts[2].StartsWith("T8｜") && texts[2].Contains("（目前 17）") && texts[3].Contains("（目前 17）"), all);
        Assert.True(texts[4].StartsWith("T1｜") && texts[4].EndsWith("｜阿姆那姆") && texts[4].Contains("（目前 113）") && texts[5].Contains("（目前 21）"), all);
        // 標示由上而下，彼此不重疊，也不蓋住選項的文字（面板置中在 x≈ 選項中心）。
        for (int i = 1; i < drawn.Labels.Length; i++)
            Assert.True(drawn.Labels[i].Bounds.Y >= drawn.Labels[i - 1].Bounds.Y + drawn.Labels[i - 1].Bounds.Height - 1, string.Join("\n", drawn.Labels.Select(l => $"{l.Text} {l.Bounds}")));

        await Task.Delay(1500, TestContext.Current.CancellationToken);
        Assert.Equal(1, screen.Captures); // 一次按鍵只擷取一張

        engine.Toggle(); // 隱藏
        await engine.IdleAsync();
        Assert.True(drawn is null || drawn.Labels.Length == 0);

        // 面板關閉後再按：不留下任何褻瀆標示。
        screen.Picture = Path.Combine(Fixtures, "ground-poe2.jpg");
        engine.Toggle();
        await engine.IdleAsync();
        Assert.Equal(2, screen.Captures);
        Assert.DoesNotContain(drawn?.Labels ?? [], l => l.Text!.Contains('｜'));
    }

    [Theory] // 關閉功能或 POE1：完全不載入詞綴表（這裡的檔案是壞的，一載入就會留下紀錄）
    [InlineData(GameId.Poe2, true, true)]
    [InlineData(GameId.Poe2, false, false)]
    [InlineData(GameId.Poe1, true, false)]
    public async Task NothingIsLoadedWhenItIsOffOrInTheOtherGame(GameId game, bool on, bool loaded)
    {
        string broken = Path.Combine(temporary, "broken");
        Directory.CreateDirectory(broken);
        await File.WriteAllTextAsync(Path.Combine(broken, ModTable.FileName), "{", TestContext.Current.CancellationToken);
        var settings = new Settings { Desecration = on };
        var (said, log) = (new List<string>(), new List<string>());
        using var ground = Ground(Mods(said, broken), settings);
        using var engine = Engine(ground, new Still(game, "well.jpg"), settings, log);
        Scene? drawn = null;
        engine.Draw += s => drawn = s;
        engine.Toggle();
        await engine.IdleAsync();
        Assert.Equal(loaded, said.Count > 0);
        Assert.DoesNotContain(drawn?.Labels ?? [], l => l.Text!.Contains('｜'));
    }

    [Fact] // 遊戲比資料新：只說明資料狀態，不顯示任何階級
    public async Task DataForAnOlderGameShowsNoTiers()
    {
        var settings = new Settings();
        var mods = Mods();
        mods.GameVersion = "99.0.0";
        var log = new List<string>();
        using var ground = Ground(mods, settings);
        using var engine = Engine(ground, new Still(GameId.Poe2, "well.jpg"), settings, log);
        Scene? drawn = null;
        engine.Draw += s => drawn = s;
        engine.Toggle();
        await engine.IdleAsync();
        Assert.True(drawn is { Labels.Length: 3 }, string.Join("\n", log));
        Assert.All(drawn!.Labels, l => Assert.Equal("階級未確認｜詞綴資料與遊戲版本不符", l.Text));
    }

    private static JsonArray Pictures => JsonNode.Parse(File.ReadAllText(Path.Combine(Fixtures, "desecration", "real-wells.json")))!["pictures"]!.AsArray();
    public static TheoryData<string> Real => [.. Pictures.Select(p => (string)p!["file"]!)];

    [Theory] // 真實遊戲截圖經過全部遊戲視窗的判斷：祭祀、倉庫等面板不能搶先，說明視窗不能誤判
    [MemberData(nameof(Real))]
    public async Task RealPicturesAreReadLineByLine(string file)
    {
        string? folder = Environment.GetEnvironmentVariable("POE_TW_REAL_WELLS");
        Assert.SkipUnless(folder is not null && File.Exists(Path.Combine(folder, file)), "沒有下載真實截圖（tools/tw/fetch_wells.py）");
        var picture = Pictures.First(p => (string)p!["file"]! == file)!;
        var settings = new Settings();
        using var ground = Ground(Mods(), settings);
        using var image = Cv2.ImRead(Path.Combine(folder!, file));
        var frame = new GameCapture.Frame(image, new Box(0, 0, image.Width, image.Height)) { Game = GameId.Poe2, Language = (string)picture["language"]! };
        var context = new LookContext(RumourBook.LoadCached(), settings, _ => { });
        var open = await GameWindows.Standard(pipeline, ground: ground).LookAsync(frame, context, _ => true);
        var shown = open is null || open.Window != ground ? null : await open.LabelAsync(frame, new NoPrices().GetAsync(), context);
        string[] expected = [.. picture["shown"]!.AsArray().Select(s => (string)s!)];
        if (expected.Length == 0)
            Assert.False(shown?.Description is RevealReport);
        else
            Assert.Equal(expected, shown?.Labels.Select(l => l.Text));
    }
}
