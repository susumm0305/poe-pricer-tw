using OpenCvSharp;
using Poe2Pricer.Core.Market;
using PoeTw.Core.Ground;
using PoeTw.Core.Market;

namespace Poe2Pricer.Core.Ground;

// 地面掉落物標價與滑鼠指向物品查價，兩款遊戲共用。接在上游「視窗」的介面上，
// 因此按鍵、隱藏、前景判斷、診斷與繪圖都沿用原有流程。
//   按鍵讀取：LookAsync 讀一次畫面；之後不再擷取。
//   自動讀取：開啟後由 Glance 逐張推進 GroundSession（追蹤＋背景重讀）。
public sealed class GroundGameWindow : IGameWindow, IDisposable
{
    private readonly GroundReaders readers;
    private readonly Func<PriceBook?> ready;
    private readonly Lock gate = new();
    private volatile Settings settings;
    private (GameId Game, string Language) client = (GameId.Poe2, GameLanguage.English);

    public GroundGameWindow(GroundReaders readers, Func<PriceBook?> ready, Settings settings, TimeProvider time)
    {
        this.readers = readers;
        this.ready = ready;
        this.settings = settings;
        Session = new GroundSession(() => Reader(client.Game, client.Language), () => Book(client.Game, ready()), () => Options(this.settings), time);
    }

    public WindowProfile Profile { get; } = new("Ground", AutoSwitch.Ground);
    public bool In(GameId game) => true;
    // 自動讀取時地面永遠「在」：用按鍵關掉後要維持關閉，直到再按一次。
    public bool IsThere(GameCapture.Frame frame) => true;

    public GroundSession Session { get; }
    public (GameId Game, string Language) Client => client;

    // 有面板開著時不標地面（GameWindows.Standard 設定）。
    public IReadOnlyList<IGameWindow> Panels { get; set; } = [];

    // 上一次讀取沒有認出任何物品時：讀到幾行文字、當成哪一款遊戲與語言（狀態列用）。
    public (int Lines, GameId Game, string Language)? Nothing { get; private set; }

    // 滑鼠指向的物品查價完成（診斷紀錄用）。
    public event Action<TooltipPrice>? Hovered;

    // POE2 靈魂之井的三選一；沒有設定時不判斷。
    public RevealPanel? Reveal { get; init; }

    public static GroundOptions Options(Settings s) => new(s.GroundMinimum, s.GroundMinimumUnit);

    // 價格必須屬於正在讀的那款遊戲；切換遊戲後新價格還沒載入時寧可沒有。
    private static MarketBook? Book(GameId game, PriceBook? prices) => prices?.Market is { } m && m.Game == game ? m : null;

    private GroundReader? Reader(GameId game, string language) =>
        language is GameLanguage.Chinese or GameLanguage.English ? readers.Get(game, language == GameLanguage.Chinese) : null;

    private void Use(GameCapture.Frame frame, Settings now)
    {
        settings = now;
        if (client != (frame.Game, frame.Language))
        {
            client = (frame.Game, frame.Language);
            Session.Reset();
        }
        (int every, int idle, int height) = now.Performance switch { "saver" => (900, 4000, 480), "fast" => (250, 1000, 640), _ => (400, 2000, 544) };
        Session.Every = TimeSpan.FromMilliseconds(every);
        Session.IdleEvery = TimeSpan.FromMilliseconds(idle);
        Session.DetectHeight = height;
    }

    public Task<IOpenWindow?> LookAsync(GameCapture.Frame frame, LookContext context)
    {
        lock (gate)
        {
            Use(frame, context.Settings);
            Nothing = null;
            if (Reader(frame.Game, frame.Language) is not { } reader)
                return Task.FromResult<IOpenWindow?>(null);
            if (context.Settings.AutomaticReading && !context.Observe)
            {
                Session.Reset();
                return Task.FromResult<IOpenWindow?>(new Open(this, null, null, []));
            }
            var scan = reader.Read(frame.Image, Session.DetectHeight);
            if (Reveal?.Look(this, frame, scan, context) is { } reveal)
                return Task.FromResult<IOpenWindow?>(reveal);
            var hover = context.Settings.HoverPrices ? Hover(scan, reader, frame) : null;
            bool any = hover is not null || context.Settings.GroundPrices && scan.Texts.Any(t => t.Item is not null);
            if (any)
                return Task.FromResult<IOpenWindow?>(new Open(this, scan, hover, []));
            // 什麼都沒認出來也要交給診斷紀錄：這正是最需要查原因的畫面。
            Nothing = (scan.Texts.Count, frame.Game, frame.Language);
            if (!context.Observe)
                Session.Priced(scan, null, frame.Image);
            return Task.FromResult<IOpenWindow?>(null);
        }
    }

    private static ItemTooltip? Hover(GroundScan scan, GroundReader reader, GameCapture.Frame frame) =>
        ItemTooltip.Find(scan.Lines, reader.Matcher.Index, frame.Pointer is { } p ? new Point(p.X, p.Y) : null);

    // scan：按鍵讀取的結果；自動讀取時為 null，價格來自 Session。tracked：目前追蹤中的價格。
    private sealed record Open(GroundGameWindow Owner, GroundScan? Scan, ItemTooltip? Hover, IReadOnlyList<(GroundPrice Price, Rect Box)> Tracked) : IOpenWindow
    {
        public IGameWindow Window => Owner;

        public Glance Glance(Mat frame, PriceBook? ready, LookContext context) => Core.Glance.Unchanged;

        public Glance Glance(GameCapture.Frame frame, PriceBook? ready, LookContext context)
        {
            if (Scan is not null)
                return Core.Glance.Unchanged;
            lock (Owner.gate)
            {
                if (Owner.client != (frame.Game, frame.Language))
                    return new Glance.Gone("another game or language");
                Owner.Use(frame, context.Settings);
                var tracked = context.Settings.GroundPrices ? Owner.Session.Advance(frame.Image) : [];
                return tracked.Count == 0 && Tracked.Count == 0 || tracked.SequenceEqual(Tracked) ? Core.Glance.Unchanged : new Glance.Relabel(this with { Tracked = tracked });
            }
        }

        // 自動讀取：有面板打開就讓給面板。
        public Task<IOpenWindow?> FollowAsync(GameCapture.Frame frame, LookContext context)
        {
            if (Owner.Panels.FirstOrDefault(w => w.In(frame.Game) && w.Profile.Auto.Get(context.Settings) && w.IsThere(frame)) is not { } panel)
                return Task.FromResult<IOpenWindow?>(this);
            context.Log($"ground prices: {panel.Profile.Name} is open");
            return Task.FromResult<IOpenWindow?>(null);
        }

        public async Task<Picture> LabelAsync(GameCapture.Frame frame, Task<PriceBook> prices, LookContext context)
        {
            // 自動讀取不等第一次載入；按鍵讀取要等，否則這次按鍵什麼都看不到。
            var book = Scan is null ? prices.IsCompletedSuccessfully ? await prices : null : await prices;
            var market = Book(frame.Game, book);
            var options = Options(context.Settings);
            var now = context.Now;
            if (Hover is { } hover)
            {
                var price = TooltipPrice.Of(hover, market);
                Owner.Hovered?.Invoke(price);
                string shown = market is not null && price.Shown ? price.Text(market, options, now) : Texts.Get("Reason" + price.Reason);
                var tag = Tag(context.Settings, shown, new Box(0, 0, 0, 0), price.HighDivine);
                var title = hover.Title.Box;
                int x = Math.Clamp(title.X + title.Width / 2 - tag.Bounds.Width / 2, 0, Math.Max(0, frame.Image.Width - tag.Bounds.Width)), y = title.Y - tag.Bounds.Height - 16;
                tag = tag with { Bounds = tag.Bounds with { X = x, Y = y >= 0 ? y : 0 } };
                string name = hover.Title.Item!.Name.Shown;
                return new Picture(this, [tag], null, $"{name}：{shown}", $"hover {hover.Title.Item.Name.English}: {shown}", new { Hover = hover.Title.Item.Name.English, hover.Count, hover.GemLevel, hover.GemQuality, Price = shown });
            }
            IReadOnlyList<(GroundPrice Price, Rect Box)> priced;
            IReadOnlyList<Rect> around;
            if (Scan is { } scan)
            {
                var reading = Owner.Session.Priced(scan, market, frame.Image);
                priced = [.. reading.Prices.Where(p => p.Shown).Select(p => (p, p.Label.Box))];
                around = [.. scan.Texts.Select(t => t.Box)];
            }
            else
                lock (Owner.gate)
                    (priced, around) = (Tracked, [.. Owner.Session.Around, .. Tracked.Select(t => t.Box)]);
            var tags = market is null ? [] : priced.Select(p => Tag(context.Settings, GroundValuer.Text(p.Price, market, options, now), new Box(p.Box.X, p.Box.Y, p.Box.Width, p.Box.Height), p.Price.Divine)).ToArray();
            var places = TagLayout.Place([.. tags.Select((t, i) => (priced[i].Box, new Size(t.Bounds.Width, t.Bounds.Height)))], around, frame.Image.Size());
            // 夾在別的標籤中間、左右都沒有位置的：連同名稱放到最近的空地，貴的先放。
            var taken = new List<Rect>([.. around, .. places.OfType<Rect>()]);
            foreach (int i in Enumerable.Range(0, tags.Length).Where(i => places[i] is null).OrderByDescending(i => priced[i].Price.Low))
            {
                var item = priced[i].Price.Label.Item!;
                string name = (item.Count > 1 ? $"{item.Count}x " : "") + item.Name.Shown + (item.Level is { } level ? $" {level}" : "");
                tags[i] = Tag(context.Settings, $"{name}  {tags[i].Text}", tags[i].Bounds, priced[i].Price.Divine);
                places[i] = TagLayout.Near(priced[i].Box, new Size(tags[i].Bounds.Width, tags[i].Bounds.Height), taken, frame.Image.Size());
            }
            var labels = tags.Zip(places).Where(p => p.Second is not null).Select(p => p.First with { Bounds = new Box(p.Second!.Value.X, p.Second.Value.Y, p.Second.Value.Width, p.Second.Value.Height) }).ToArray();
            return new Picture(this, labels, null, Texts.Get("GroundShown", labels.Length), $"ground: {labels.Length} prices",
                new { Ground = priced.Select(p => new { p.Price.Label.Text, Name = p.Price.Label.Item!.Name.English, p.Price.Label.Item.Count, p.Price.Low, p.Price.Divine }) });
        }

        // 價格牌的大小由字數估算；實際繪製時以量到的字寬為準（LabelLayer.DrawTag）。
        private static Label Tag(Settings settings, string text, Box at, decimal divine)
        {
            double size = Math.Clamp(settings.GroundFontSize, 10, 40);
            var (width, height) = TagSize(text, size);
            return new Label(at with { Width = width, Height = height }, text, null, divine >= 1 ? "div" : "low", Labels.TierOf(divine), false, Tag: size);
        }
    }

    internal static Size TagSize(string text, double size) =>
        new((int)Math.Ceiling(text.Sum(c => c > 0x2E80 ? 1 : c is ' ' or '.' or ',' ? .3 : .62) * size + 12), (int)Math.Ceiling(size * 1.5));

    public void Dispose() => Session.Dispose();
}
