namespace PoeTw.Core.Ocr;

// 隨程式安裝的模型檔（tools/tw/fetch_models.py 取得並核對雜湊值）。
public static class OcrModels
{
    public const string Detector = "PP-OCRv6_det_small.onnx";
    public const string Recognizer = "PP-OCRv6_rec_small.onnx";

    public static string Folder => Path.Combine(AppContext.BaseDirectory, "data", "ocr");

    public static bool Present(string folder) => File.Exists(Path.Combine(folder, Detector)) && File.Exists(Path.Combine(folder, Recognizer));
}
