using PoeTw.Core.Data;
using PoeTw.Core.Names;
using PoeTw.Core.Ocr;

namespace PoeTw.Core.Ground;

// 兩款遊戲、兩種語言（繁中、英文）的標籤辨識器。模型只載入一次；名稱資料更新後重建該遊戲的比對表。
public sealed class GroundReaders : IDisposable
{
    private readonly Lazy<(LineDetector Detector, TextRecognizer Recognizer)> models;
    private readonly DataStore data;
    private readonly Dictionary<(GameId, bool), GroundReader> readers = [];
    private readonly Lock gate = new();
    private readonly int workers;

    public GroundReaders(string modelFolder, DataStore data, int workers = 3)
    {
        this.data = data;
        this.workers = workers;
        models = new(() => (new LineDetector(Path.Combine(modelFolder, OcrModels.Detector)), new TextRecognizer(Path.Combine(modelFolder, OcrModels.Recognizer))));
        data.Changed += game =>
        {
            lock (gate)
                foreach (var key in readers.Keys.Where(k => k.Item1 == game).ToArray())
                    readers.Remove(key);
        };
    }

    public LineDetector Detector => models.Value.Detector;
    public TextRecognizer Recognizer => models.Value.Recognizer;

    public GroundReader Get(GameId game, bool chinese)
    {
        lock (gate)
        {
            if (!readers.TryGetValue((game, chinese), out var reader))
                readers[(game, chinese)] = reader = new GroundReader(Detector, Recognizer, new LabelMatcher(new NameIndex(data.Load(game), chinese)), workers);
            return reader;
        }
    }

    public void Dispose()
    {
        if (!models.IsValueCreated)
            return;
        models.Value.Detector.Dispose();
        models.Value.Recognizer.Dispose();
    }
}
