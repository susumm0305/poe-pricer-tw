using OpenCvSharp;
using Poe2Pricer.Core.Market;
using PoeTw.Core.Desecration;
using PoeTw.Core.Ground;

namespace Poe2Pricer.Core.Ground;

// POE2 靈魂之井的三選一：在每個選項旁標出推定的階級、數值範圍與來源。
// 使用地面標籤同一次按鍵、同一張畫面、同一次辨識的文字，不另外擷取；不是這個面板時幾乎沒有成本。
// say：標示的文字；預設是程式介面的語言。
public sealed class RevealPanel(GroundReaders readers, ModStore mods, Func<string, object[], string>? say = null)
{
    private readonly Lazy<RevealReader> reader = new(() => new(readers.Detector, readers.Recognizer));
    private readonly RevealText words = new(say ?? ((key, with) => Texts.Get(key, with)));

    // 不是靈魂之井時回傳 null，照常處理地面標籤與說明視窗。
    public IOpenWindow? Look(IGameWindow owner, GameCapture.Frame frame, GroundScan scan, LookContext context)
    {
        if (!context.Settings.Desecration || frame.Game != GameId.Poe2)
            return null;
        if (reader.Value.Read(frame.Image, scan.Lines, frame.Language == GameLanguage.Chinese, () => mods.Table) is { } found)
            return new Open(owner, found, mods.Problem, words);
        if (reader.Value.Missed is { } missed)
            context.Log($"desecration: the title or the button is there, but no options were read ({missed.Veto?.ToString() ?? "too few lines known"}): {string.Join(" | ", missed.Rows.Select(r => r.Text).Take(40))} (+{missed.Unknown} other lines)");
        return null;
    }

    private sealed record Open(IGameWindow Window, Reveal Found, string? Problem, RevealText Words) : IOpenWindow
    {
        public Glance Glance(Mat frame, PriceBook? ready, LookContext context) => Core.Glance.Unchanged;
        public Glance Glance(GameCapture.Frame frame, PriceBook? ready, LookContext context) => Core.Glance.Unchanged;
        public Task<IOpenWindow?> FollowAsync(GameCapture.Frame frame, LookContext context) => Task.FromResult<IOpenWindow?>(this);

        public Task<Picture> LabelAsync(GameCapture.Frame frame, Task<PriceBook> prices, LookContext context)
        {
            var tags = Words.Tags(Found, Problem);
            var rows = Found.Result.Groups.SelectMany(g => g.Rows).ToArray();
            // 字級不超過選項本身的字，相鄰兩行的標示才不會疊在一起。
            double most = Math.Clamp(Math.Min(context.Settings.GroundFontSize, rows.Min(r => r.LineHeight) * .95), 10, 40);
            var (places, size) = RevealText.Place(tags, [.. rows.Select(r => new Rect((int)r.X, (int)r.Y, (int)r.Width, (int)r.Height))], frame.Image.Size(), most, GroundGameWindow.TagSize);
            var labels = tags.Zip(places, (t, p) => new Label(new Box(p.X, p.Y, p.Width, p.Height), t.Text, null, "low", t.Tier switch { 1 => Tier.Divine, 2 => Tier.High, 0 => Tier.Low, _ => Tier.Normal /* 三階以下，或有幾個可能 */ }, false, Tag: size)).ToArray();
            string status = Problem is null ? Texts.Get("RevealShown", Found.Result.Groups.Length) : Texts.Get("RevealDataOld", Problem);
            return Task.FromResult(new Picture(this, labels, null, status, $"desecration: {string.Join(" ; ", tags.Select(t => t.Text))}", new RevealReport(Found.Report(Problem, tags))));
        }
    }
}

// 診斷用的內容；型別讓診斷紀錄認得這是褻瀆面板。
public sealed record RevealReport(System.Text.Json.Nodes.JsonObject Desecration);
