using System.IO;
using System.Text.Json.Nodes;
using OpenCvSharp;
using Poe2Pricer.Core;
using Poe2Pricer.Core.Ground;
using PoeTw.Core.Diagnostics;
using PoeTw.Core.Ground;

namespace Poe2Pricer.App;

// 診斷模式的開始與停止：把引擎、地面標價與紀錄檔的事件接到 SessionRecorder，並定時量測效能。
// 沒有開始時不接任何事件，也不寫任何檔案。
public sealed class DiagnosticControl(OverlayEngine engine, GroundGameWindow ground, WindowsGameScreen screen, Func<JsonObject> info, Func<bool> automatic) : IDisposable
{
    public static string Folder => Path.Combine(Settings.Folder, "sessions");

    // 摘要用的名稱：遊戲面板的代號 → 中文。
    private static readonly Dictionary<string, string> Names = new()
    {
        ["Favours"] = "祭祀獎勵（POE2）", ["Stash"] = "倉庫標價（POE2）", ["Remnant"] = "探險遺骸與符文（POE2）", ["Rumours"] = "島嶼傳聞（POE2）", ["Waystone"] = "換界石／碑牌（POE2）",
    };
    private static readonly string[] Both = ["地面標價", "滑鼠指向查價"];
    private const string Well = "褻瀆三選一（POE2）";

    private readonly Lock gate = new();
    private SessionRecorder? recorder;
    private Timer? timer;
    private int ticks, measuring;

    public bool Running => recorder is not null;
    public DateTimeOffset? Started => recorder?.Started;
    public SessionSummary? Summary => recorder?.Summary;

    public void Start()
    {
        lock (gate)
        {
            if (recorder is not null)
                return;
            recorder = new SessionRecorder(Folder, info());
            ground.Session.Read += Read;
            ground.Hovered += Hovered;
            engine.Labelled += Labelled;
            FileLog.Listener = recorder.Log;
            ticks = 0;
            timer = new Timer(_ => Tick(), null, TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(10));
        }
        FileLog.Write("Diagnosis started");
    }

    // 停止並打包；回傳 ZIP 的路徑。沒有在記錄時回傳 null。
    public string? Stop()
    {
        lock (gate)
        {
            if (recorder is not { } r)
                return null;
            timer?.Dispose();
            ground.Session.Read -= Read;
            ground.Hovered -= Hovered;
            engine.Labelled -= Labelled;
            engine.Resting = false;
            FileLog.Listener = null;
            recorder = null;
            try
            {
                return r.Finish([.. Both, .. Names.Values.Append(Well).Where(_ => screen.Game == GameId.Poe2)]);
            }
            finally
            {
                r.Dispose();
            }
        }
    }

    // 「回報問題」鍵：存下當時的畫面。
    public void Problem() => _ = Task.Run(() =>
    {
        if (recorder is not { } r)
            return;
        using var frame = screen.Capture();
        r.Problem(frame?.Image);
    });

    private void Read(GroundReading reading, Mat picture) => recorder?.Reading(reading, picture, ground.Client.Game, ground.Client.Language, !automatic());

    private void Hovered(TooltipPrice price) => recorder?.Hovered(price);

    private void Labelled(string window, Picture picture, Mat image)
    {
        if (recorder is not { } r)
            return;
        if (picture.Description is RevealReport report)
            r.Desecration(report.Desecration, image);
        if (window == ground.Profile.Name)
            return;
        // 只保存有標價的範圍，不是整張畫面。
        Rect area = default;
        foreach (var l in picture.Labels)
        {
            var b = new Rect(l.Bounds.X - 200, l.Bounds.Y - 120, l.Bounds.Width + 400, l.Bounds.Height + 240);
            area = area == default ? b : area | b;
        }
        area &= new Rect(0, 0, image.Width, image.Height);
        using var part = area.Width > 0 && area.Height > 0 ? new Mat(image, area) : null;
        r.Panel(Names.GetValueOrDefault(window, window), picture.Shown, picture.Labels.Length, picture.Labels.Count(l => l.Text?.Contains('?') == true), part);
    }

    // 每 10 秒記錄本程式的用量。自動讀取時每分鐘另量一次畫面更新率：先照常讀取，再暫停讀取各 3 秒。
    // 按鍵讀取時不量：量更新率要連續擷取視窗，而這個模式只在按鍵時擷取。
    private void Tick()
    {
        if (Interlocked.Exchange(ref measuring, 1) == 1)
            return;
        try
        {
            if (recorder is not { } r)
                return;
            if (!automatic() || ++ticks % 6 != 0 || !screen.InFront)
            {
                r.Performance();
                return;
            }
            var over = TimeSpan.FromSeconds(3);
            r.Performance(WindowCapture.Rate(screen.Window, over));
            engine.Resting = true;
            Thread.Sleep(500);
            r.Performance(WindowCapture.Rate(screen.Window, over), paused: true);
        }
        catch (Exception e)
        {
            FileLog.Write("Diagnosis: performance not measured: " + e.Message);
        }
        finally
        {
            engine.Resting = false;
            Interlocked.Exchange(ref measuring, 0);
        }
    }

    public void Dispose() => Stop();
}
