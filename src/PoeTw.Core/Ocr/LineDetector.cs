using System.Buffers;
using Microsoft.ML.OnnxRuntime;
using OpenCvSharp;

namespace PoeTw.Core.Ocr;

// PP-OCR 文字偵測模型：整張畫面縮小後找出每一行文字的外框（原圖座標）。
public sealed class LineDetector : IDisposable
{
    private readonly InferenceSession session;
    private readonly string input;

    public const float Threshold = .3f;
    // 模型標出的是縮小過的文字核心；依面積與周長比例還原成整行外框（DB 後處理的標準做法）。
    private const double Unclip = 1.6;

    public LineDetector(string model, int threads = 2)
    {
        session = new InferenceSession(model, Onnx.Options(threads));
        input = session.InputMetadata.Keys.Single();
    }

    // height：偵測時的影像高度（32 的倍數），越大越能找到小字，也越慢。
    public List<Rect> Detect(Mat bgr, int height = 544)
    {
        height = Math.Max(32, height / 32 * 32);
        int width = Math.Max(32, (int)Math.Round(bgr.Width * (double)height / bgr.Height / 32) * 32);
        using var sized = new Mat();
        Cv2.Resize(bgr, sized, new Size(width, height), 0, 0, bgr.Height > height * 3 / 2 ? InterpolationFlags.Area : InterpolationFlags.Linear);
        int size = 3 * width * height;
        var data = ArrayPool<float>.Shared.Rent(size);
        try
        {
            Onnx.Planes(sized, data, [.485f, .456f, .406f], [.229f, .224f, .225f]);
            using var value = OrtValue.CreateTensorValueFromMemory(OrtMemoryInfo.DefaultInstance, new Memory<float>(data, 0, size), [1, 3, height, width]);
            using var run = new RunOptions();
            using var result = session.Run(run, [input], [value], session.OutputNames);
            return Boxes(result[0].GetTensorDataAsSpan<float>(), width, height, bgr.Width, bgr.Height);
        }
        finally
        {
            ArrayPool<float>.Shared.Return(data);
        }
    }

    private static List<Rect> Boxes(ReadOnlySpan<float> map, int width, int height, int fullWidth, int fullHeight)
    {
        using var mask = new Mat(height, width, MatType.CV_8UC1);
        unsafe
        {
            for (int y = 0; y < height; y++)
            {
                var row = new Span<byte>((void*)mask.Ptr(y), width);
                for (int x = 0; x < width; x++)
                    row[x] = map[y * width + x] > Threshold ? (byte)255 : (byte)0;
            }
        }
        using var labels = new Mat();
        using var stats = new Mat();
        using var centres = new Mat();
        int n = Cv2.ConnectedComponentsWithStats(mask, labels, stats, centres, PixelConnectivity.Connectivity4);
        double sx = (double)fullWidth / width, sy = (double)fullHeight / height;
        var boxes = new List<Rect>(n);
        for (int i = 1; i < n; i++)
        {
            int x = stats.At<int>(i, 0), y = stats.At<int>(i, 1), w = stats.At<int>(i, 2), h = stats.At<int>(i, 3), area = stats.At<int>(i, 4);
            if (area < 8 || w < 3)
                continue;
            double grow = w * h * Unclip / (2.0 * (w + h));
            int left = Math.Max(0, (int)Math.Round((x - grow) * sx)), top = Math.Max(0, (int)Math.Round((y - grow) * sy));
            int right = Math.Min(fullWidth, (int)Math.Round((x + w + grow) * sx)), bottom = Math.Min(fullHeight, (int)Math.Round((y + h + grow) * sy));
            if (right - left >= 8 && bottom - top >= 6)
                boxes.Add(new Rect(left, top, right - left, bottom - top));
        }
        return boxes;
    }

    public void Dispose() => session.Dispose();
}
