using System.Buffers;
using Microsoft.ML.OnnxRuntime;
using OpenCvSharp;
using PoeTw.Core.Names;

namespace PoeTw.Core.Ocr;

// 一行文字的辨識結果，保留每個時間步的機率，讓比對器能問「這張圖是某個名稱的機率」。
public sealed class LineRead
{
    private readonly float[] p;
    private readonly int steps, classes;
    private readonly TextRecognizer model;

    public string Text { get; }
    // 每個字的位置（0..1，沿文字方向）與機率。
    public IReadOnlyList<(char Char, double At, float Probability)> Chars { get; }
    public float Confidence => Chars.Count == 0 ? 0 : Chars.Average(c => c.Probability);

    internal LineRead(TextRecognizer model, float[] p, int steps, int classes)
    {
        (this.model, this.p, this.steps, this.classes) = (model, p, steps, classes);
        var chars = new List<(char, double, float)>();
        int last = 0;
        for (int t = 0; t < steps; t++)
        {
            var row = p.AsSpan(t * classes, classes);
            int best = System.Numerics.Tensors.TensorPrimitives.IndexOfMax(row);
            if (best != last && best != 0)
                foreach (var c in model.Char(best))
                    chars.Add((c, (t + .5) / steps, row[best]));
            last = best;
        }
        Chars = chars;
        Text = string.Concat(chars.Select(c => c.Item1));
    }

    // log P(這段圖的文字是 text)。羅馬數字（POE2 輔助寶石的 I～V）可能被讀成單一字元，取最可能的寫法。
    public double LogProbability(string text)
    {
        double best = One(text);
        foreach (var (plain, single) in Roman)
            if (text.Contains(plain))
                best = Math.Max(best, One(text.Replace(plain, single)));
        return best;
    }

    private static readonly (string, string)[] Roman = [("III", "Ⅲ"), ("III", "ⅡI"), ("II", "Ⅱ"), ("IV", "Ⅳ"), ("V", "Ⅴ")];

    // CTC 前向演算法。異體字合併機率；空白視為可有可無。模型不認識的字回傳負無限大。
    private double One(string text)
    {
        var symbols = text.Where(c => c != ' ').Select(model.Classes).ToArray();
        if (symbols.Length == 0 || symbols.Any(s => s.Length == 0))
            return double.NegativeInfinity;
        int n = symbols.Length * 2 + 1;
        Span<double> a = n <= 256 ? stackalloc double[n] : new double[n];
        Span<double> b = n <= 256 ? stackalloc double[n] : new double[n];
        double P(int t, int s)
        {
            if (s % 2 == 0)
                return p[t * classes] + p[t * classes + model.Space];
            float sum = 0;
            foreach (var c in symbols[s / 2])
                sum += p[t * classes + c];
            return sum;
        }
        double log = 0;
        a[0] = P(0, 0);
        a[1] = P(0, 1);
        for (int t = 0; t < steps; t++)
        {
            if (t > 0)
            {
                b.Clear();
                for (int s = 0; s < n; s++)
                {
                    double sum = a[s] + (s > 0 ? a[s - 1] : 0);
                    if (s > 1 && s % 2 == 1 && !symbols[s / 2].AsSpan().SequenceEqual(symbols[s / 2 - 1]))
                        sum += a[s - 2];
                    if (sum > 0)
                        b[s] = sum * P(t, s);
                }
                b.CopyTo(a);
            }
            double scale = 0;
            foreach (var v in a)
                scale += v;
            if (scale <= 0)
                return double.NegativeInfinity;
            for (int s = 0; s < n; s++)
                a[s] /= scale;
            log += Math.Log(scale);
        }
        return log + Math.Log(a[n - 1] + a[n - 2]);
    }
}

// PP-OCR 文字辨識模型（ONNX，CPU）。可由多個執行緒同時呼叫。
public sealed class TextRecognizer : IDisposable
{
    private const int Height = 48;
    private readonly InferenceSession session;
    private readonly string input;
    private readonly string[] characters;
    private readonly Dictionary<char, int> index = [];
    private readonly Dictionary<char, int[]> classes = [];

    internal int Space { get; }

    public TextRecognizer(string model, int threads = 1)
    {
        session = new InferenceSession(model, Onnx.Options(threads));
        input = session.InputMetadata.Keys.Single();
        var list = session.ModelMetadata.CustomMetadataMap["character"].Split('\n');
        // 0 是 CTC 的空白符；最後一個是空格。
        characters = ["", .. list, " "];
        Space = characters.Length - 1;
        for (int i = 1; i < characters.Length; i++)
            if (characters[i].Length == 1)
                index.TryAdd(characters[i][0], i);
        // 標點「．·・」在各字型中幾乎無法區分，視為同一個符號。
        foreach (var c in index.Keys.Concat("．·・‧•".Where(c => !index.ContainsKey(c))).ToArray())
            classes[c] = ("．·・‧•".Contains(c) ? "．·・‧•" : Same(c)).Where(index.ContainsKey).Select(x => index[x]).Distinct().ToArray();
    }

    // 同一符號的所有寫法：異體字、全形與半形。
    private static IEnumerable<char> Same(char c)
    {
        foreach (var v in ZhText.SameAs(c))
            yield return v;
        yield return c;
        // 「I」在這個字型只是一條直線。
        if (c == 'I')
            foreach (var bar in "l|1Ⅰ｜丨")
                yield return bar;
        var half = ZhText.Width(c.ToString());
        if (half.Length == 1)
            yield return half[0];
        if (c is > '!' and <= '~')
            yield return (char)(c + 0xFEE0);
        else if (c is '\'' or '’' or '‘')
        {
            yield return '\'';
            yield return '’';
        }
    }

    internal string Char(int i) => characters[i];

    internal int[] Classes(char c) => classes.TryGetValue(c, out var found) ? found : ZhText.SameAs(c).Where(index.ContainsKey).Select(x => index[x]).ToArray();

    public bool Knows(char c) => c == ' ' || Classes(c).Length > 0;

    // bgr：只含一行文字的影像。
    public LineRead Read(Mat bgr)
    {
        int width = Math.Max(16, (int)Math.Round(bgr.Width * (double)Height / bgr.Height));
        using var sized = new Mat();
        Cv2.Resize(bgr, sized, new Size(width, Height), 0, 0, bgr.Height > Height ? InterpolationFlags.Area : InterpolationFlags.Linear);
        int size = 3 * Height * width;
        var data = ArrayPool<float>.Shared.Rent(size);
        try
        {
            Onnx.Planes(sized, data, [.5f, .5f, .5f], [.5f, .5f, .5f]);
            using var value = OrtValue.CreateTensorValueFromMemory(OrtMemoryInfo.DefaultInstance, new Memory<float>(data, 0, size), [1, 3, Height, width]);
            using var run = new RunOptions();
            using var result = session.Run(run, [input], [value], session.OutputNames);
            var shape = result[0].GetTensorTypeAndShape().Shape;
            return new LineRead(this, result[0].GetTensorDataAsSpan<float>().ToArray(), (int)shape[1], (int)shape[2]);
        }
        finally
        {
            ArrayPool<float>.Shared.Return(data);
        }
    }

    public void Dispose() => session.Dispose();
}
