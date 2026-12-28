using Microsoft.ML.OnnxRuntime;
using OpenCvSharp;

namespace PoeTw.Core.Ocr;

internal static class Onnx
{
    public static SessionOptions Options(int threads)
    {
        var o = new SessionOptions
        {
            IntraOpNumThreads = threads,
            InterOpNumThreads = 1,
            ExecutionMode = ExecutionMode.ORT_SEQUENTIAL,
            GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL,
            LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR,
        };
        // 等待工作時不空轉：旁邊正在跑遊戲。
        o.AddSessionConfigEntry("session.intra_op.allow_spinning", "0");
        return o;
    }

    // 8 位元 BGR 影像 → 標準化的 CHW 浮點數（順序維持 BGR，與模型訓練時相同）。
    public static unsafe void Planes(Mat bgr, float[] into, ReadOnlySpan<float> mean, ReadOnlySpan<float> std)
    {
        int w = bgr.Width, h = bgr.Height, plane = w * h;
        Span<float> table = stackalloc float[3 * 256];
        for (int c = 0; c < 3; c++)
            for (int v = 0; v < 256; v++)
                table[c * 256 + v] = (v / 255f - mean[c]) / std[c];
        for (int y = 0; y < h; y++)
        {
            var row = new ReadOnlySpan<byte>((void*)bgr.Ptr(y), w * 3);
            int at = y * w;
            for (int x = 0; x < w; x++, at++)
            {
                into[at] = table[row[x * 3]];
                into[plane + at] = table[256 + row[x * 3 + 1]];
                into[2 * plane + at] = table[512 + row[x * 3 + 2]];
            }
        }
    }
}
