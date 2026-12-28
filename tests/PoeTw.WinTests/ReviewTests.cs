using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using OpenCvSharp;
using Window = System.Windows.Window;
using Poe2Pricer.App;
using Poe2Pricer.Core;
using Poe2Pricer.Core.Market;

namespace PoeTw.WinTests;

// 獨立審查找到的問題，各留一個能重現的測試。
public sealed class ReviewTests
{
    // 有自己的視窗執行緒。
    private sealed class Desk : IDisposable
    {
        public Dispatcher Dispatcher { get; }

        public Desk()
        {
            var ready = new TaskCompletionSource<Dispatcher>();
            var thread = new Thread(() =>
            {
                ready.SetResult(Dispatcher.CurrentDispatcher);
                Dispatcher.Run();
            }) { IsBackground = true };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            Dispatcher = ready.Task.GetAwaiter().GetResult();
        }

        public void Dispose() => Dispatcher.InvokeShutdown();
    }

    private static void Report(string text)
    {
        using (var output = new StreamWriter(Console.OpenStandardOutput(), new System.Text.UTF8Encoding(false)))
            output.WriteLine("REPORT " + text);
        if (Environment.GetEnvironmentVariable("GITHUB_STEP_SUMMARY") is { Length: > 0 } file)
            File.AppendAllText(file, "- " + text + "\n");
    }

    // 第二次按鍵要得到當下的畫面，不是上一次按鍵時留在緩衝裡的。
    [Fact]
    public void TheSecondPressSeesTheWindowAsItIsNow()
    {
        using var desk = new Desk();
        Window window = null!;
        nint handle = 0;
        desk.Dispatcher.Invoke(() =>
        {
            window = new Window { Width = 640, Height = 360, Left = 0, Top = 0, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, Topmost = true, Background = Brushes.Red };
            window.Show();
            handle = new WindowInteropHelper(window).Handle;
        });
        try
        {
            Thread.Sleep(800);
            string? Seen()
            {
                using var frame = GameCapture.Capture(handle, null, GameConfig.StandardPopup, GameLanguage.English, GameConfig.StandardTextSize, gameWindow: true, out _);
                if (frame is null)
                    return null;
                var c = frame.Image.At<Vec3b>(frame.Image.Height / 2, frame.Image.Width / 2);
                return c.Item0 > 200 ? "blue" : c.Item1 > 100 ? "green" : c.Item2 > 200 ? "red" : c.ToString();
            }
            void Paint(Brush brush)
            {
                desk.Dispatcher.Invoke(() => window.Background = brush);
                Thread.Sleep(500);
            }
            var first = Seen();
            if (first is null)
            {
                Report("視窗擷取在這台機器上不能用，沒有驗證：" + WindowCapture.Unavailable);
                Assert.Skip("window capture not available: " + WindowCapture.Unavailable);
            }
            Assert.Equal("red", first);
            Paint(Brushes.Green);
            Paint(Brushes.Blue);
            var kept = Seen(); // 工作階段一直開著
            GameCapture.EndWindowCapture();
            Paint(Brushes.Red);
            Paint(Brushes.Green);
            Paint(Brushes.Blue);
            var ended = Seen(); // 每次按鍵重新開啟
            GameCapture.EndWindowCapture();
            Report($"視窗擷取：現在是 blue；工作階段一直開著時讀到 {kept}，每次重新開啟時讀到 {ended}");
            Assert.Equal("blue", ended);
        }
        finally
        {
            GameCapture.EndWindowCapture();
            desk.Dispatcher.Invoke(window.Close);
        }
    }

    [Fact]
    public void TheWheelCountsAsAnAct()
    {
        using var desk = new Desk();
        using var input = desk.Dispatcher.Invoke(() => new PlayerInput(desk.Dispatcher));
        input.Watch();
        bool Within(int ms)
        {
            bool acted = false;
            for (int i = 0; i < ms / 50; i++)
            {
                Thread.Sleep(50);
                acted |= input.Acted();
            }
            return acted;
        }
        Assert.False(Within(500));
        Report($"滾輪之前：{input.Heard}");
        // 對照：低階掛鉤看不看得到這台機器上模擬的滾輪。
        int hooked = 0;
        HookProc proc = (code, message, data) =>
        {
            hooked += message == 0x020A ? 1 : 0;
            return CallNextHookEx(0, code, message, data);
        };
        nint hook = desk.Dispatcher.Invoke(() => SetWindowsHookExW(14, proc, GetModuleHandleW(null), 0));
        mouse_event(0x0001, 5, 5, 0, 0);
        mouse_event(0x0800, 0, 0, -120, 0);
        bool seen = Within(1000);
        desk.Dispatcher.Invoke(() => UnhookWindowsHookEx(hook));
        GC.KeepAlive(proc);
        Report($"滑鼠滾輪：{(seen ? "偵測到" : "沒有偵測到")}；{input.Heard}；掛鉤看到 {hooked} 次");
        Assert.True(seen);
        Assert.False(Within(500));
    }

    // poe.ninja 的物品圖示（2026-12 起為 assets.poe.ninja 的 WebP）：倉庫的自由格靠它辨認。
    private sealed class Art(Func<string, byte[]?> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            Task.FromResult(answer(request.RequestUri!.ToString()) is { } body ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) } : new HttpResponseMessage(HttpStatusCode.NotFound));
    }

    [Fact]
    public async Task ItemArtIsReadAsPngAndAsWebP()
    {
        using var picture = new Mat(48, 48, MatType.CV_8UC4, new Scalar(10, 200, 30, 0));
        Cv2.Circle(picture, new OpenCvSharp.Point(24, 24), 15, new Scalar(20, 40, 220, 255), -1);
        Cv2.ImEncode(".webp", picture, out var webp, new ImageEncodingParam(ImwriteFlags.WebPQuality, 101));
        Cv2.ImEncode(".png", picture, out var png);
        using var icons = new IconStore(Directory.CreateTempSubdirectory("poe-tw-").FullName, handler: new Art(url => url switch
        {
            "https://assets.poe.ninja/poe2/items/a.webp" => webp,
            "https://web.poecdn.com/gen/image/b.png" => png,
            "https://assets.poe.ninja/poe2/items/cut.webp" => webp[..^9],
            _ => webp,
        }));
        await icons.EnsureAsync([("A", "https://assets.poe.ninja/poe2/items/a.webp"), ("B", "/gen/image/b.png"), ("Cut", "https://assets.poe.ninja/poe2/items/cut.webp"), ("Elsewhere", "https://example.com/x.webp")]);
        foreach (var name in new[] { "A", "B" })
        {
            Assert.True(icons.Has(name), name);
            var m = icons.Get(name)!;
            Assert.Equal((48, 48, MatType.CV_8UC4), (m.Width, m.Height, m.Type()));
            Assert.Equal((255, 0), (m.At<Vec4b>(24, 24).Item3, m.At<Vec4b>(1, 1).Item3));
            Assert.True(m.At<Vec4b>(24, 24).Item2 > 200);
        }
        Assert.Null(icons.Get("Cut"));
        Assert.False(icons.Has("Elsewhere"));
    }

    // 官方成交紀錄：只問已經結束的小時，每小時只問一次；拿不到就沒有，不影響其他價格來源。
    [Fact]
    public async Task EachHourOfTradesIsAskedForOnce()
    {
        var before = TradesClient.Names;
        TradesClient.Names = _ => new Dictionary<string, (string, string)> { ["Currency/CurrencyModValues"] = ("Divine Orb", ""), ["Currency/CurrencyAddModToRare"] = ("Exalted Orb", "") };
        try
        {
            var asked = new List<string>();
            bool works = true;
            byte[] body = System.Text.Encoding.UTF8.GetBytes("""{"markets":[{"league":"L","market_pair":["Metadata/Items/Currency/CurrencyModValues","Metadata/Items/Currency/CurrencyAddModToRare"],"volume_traded":{"Metadata/Items/Currency/CurrencyModValues":10,"Metadata/Items/Currency/CurrencyAddModToRare":3450}}]}""");
            using var client = new TradesClient(GameId.Poe2, new Art(url => { asked.Add(url); return works ? body : null; }), TimeSpan.Zero);
            var now = DateTimeOffset.FromUnixTimeSeconds(1798466400 + 600);
            Assert.Equal(345, (await client.TradesAsync("L", now, TestContext.Current.CancellationToken))!.LowPerDivine);
            Assert.All(asked, url => Assert.True(long.Parse(url.Split('/')[^1]) < 1798466400 && url.Contains("/poe2/")));
            int first = asked.Count;
            await client.TradesAsync("L", now.AddMinutes(5), TestContext.Current.CancellationToken);
            Assert.Equal(first, asked.Count);
            works = false;
            Assert.Null(await client.TradesAsync("Other", now, TestContext.Current.CancellationToken));
        }
        finally
        {
            TradesClient.Names = before;
        }
    }

    private sealed class Ninja : HttpMessageHandler
    {
        public string[] Leagues = ["Old", "Standard"];
        public bool NewHasPrices;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            string url = request.RequestUri!.ToString(), body;
            if (url.EndsWith("/leagues"))
                body = "[" + string.Join(",", Leagues.Select(l => $"{{\"name\":\"{l}\"}}")) + "]";
            else if (url.Contains("=New") && !NewHasPrices)
                body = """{"core":{"primary":"exalted","rates":{}},"items":[],"lines":[]}""";
            else
                body = """{"core":{"primary":"exalted","rates":{"divine":0.005}},"items":[{"id":"annul","name":"Orb of Annulment"}],"lines":[{"id":"annul","primaryValue":50}]}""";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });
        }
    }

    // 「目前聯盟」換成新聯盟之後，第一次按鍵就不能再得到舊聯盟的價格；新聯盟沒有價格就沒有。
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ANewLeagueNeverShowsTheOldOnesPrices(bool hasPrices)
    {
        var cache = Directory.CreateTempSubdirectory("poe-tw-").FullName;
        var ninja = new Ninja();
        using var prices = new NinjaPrices(new Settings(), new NinjaClient(cache, ninja, TimeSpan.Zero), maxAge: TimeSpan.Zero);
        Assert.Equal("Old", (await prices.GetAsync()).League);
        (ninja.Leagues, ninja.NewHasPrices) = (["New", "Old", "Standard"], hasPrices);
        await Task.Delay(200, TestContext.Current.CancellationToken);
        File.Delete(Path.Combine(cache, "leagues.json"));
        if (hasPrices)
            Assert.Equal("New", (await prices.GetAsync()).League);
        else
        {
            await Assert.ThrowsAnyAsync<Exception>(prices.GetAsync);
            Assert.Null(prices.Ready);
        }
    }

    private delegate nint HookProc(int code, nint message, nint data);
    [DllImport("user32.dll")] private static extern nint SetWindowsHookExW(int id, HookProc proc, nint module, uint thread);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(nint hook);
    [DllImport("user32.dll")] private static extern nint CallNextHookEx(nint hook, int code, nint message, nint data);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern nint GetModuleHandleW(string? name);
    [DllImport("user32.dll")] private static extern void mouse_event(uint flags, int x, int y, int data, nint extra);
}
