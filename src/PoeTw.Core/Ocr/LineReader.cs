using OpenCvSharp;

namespace PoeTw.Core.Ocr;

// 一個區域內的所有文字行（說明視窗、清單），座標為傳入影像的座標，由上而下、由左而右。
public sealed record TextLine(string Text, IReadOnlyList<(string Text, Rect Box)> Words, Rect Box);

public static class LineReader
{
    public static TextLine[] Read(LineDetector detector, TextRecognizer recognizer, Mat bgr, Rect region)
    {
        var area = region.Intersect(new Rect(0, 0, bgr.Width, bgr.Height));
        if (area.Width < 16 || area.Height < 8)
            return [];
        using var part = new Mat(bgr, area);
        // 介面文字高約 20 像素；偵測模型在約 0.6 倍時最穩定。
        // 四周加上空白：貼著邊的文字行否則會被切掉。
        using var padded = new Mat();
        const int pad = 16;
        Cv2.CopyMakeBorder(part, padded, pad, pad, pad, pad, BorderTypes.Replicate);
        var boxes = detector.Detect(padded, Math.Max(64, (int)Math.Ceiling(padded.Height * .65 / 32) * 32));
        var lines = new List<TextLine>();
        foreach (var box in boxes)
        {
            var wide = new Rect(box.X - 3, box.Y - 1, box.Width + 6, box.Height + 2).Intersect(new Rect(0, 0, padded.Width, padded.Height));
            using var crop = new Mat(padded, wide);
            var read = recognizer.Read(crop);
            if (read.Text.Trim().Length == 0 || read.Confidence < .5f)
                continue;
            var at = new Rect(area.X + wide.X - pad, area.Y + wide.Y - pad, wide.Width, wide.Height);
            lines.Add(new(read.Text.Trim(), Words(read, at), at));
        }
        // 同一列上被分成幾段的文字，依左右順序各自成行。
        return [.. lines.OrderBy(l => l.Box.Y + l.Box.Height / 2).ThenBy(l => l.Box.X)];
    }

    private static List<(string, Rect)> Words(LineRead read, Rect line)
    {
        var words = new List<(string, Rect)>();
        double half = line.Height * .3;
        int start = -1;
        var chars = read.Chars;
        for (int i = 0; i <= chars.Count; i++)
        {
            bool gap = i == chars.Count || chars[i].Char == ' ';
            if (!gap && start < 0)
                start = i;
            if (!gap || start < 0)
                continue;
            int left = Math.Max(line.X, (int)(line.X + chars[start].At * line.Width - half)), right = Math.Min(line.Right, (int)(line.X + chars[i - 1].At * line.Width + half));
            words.Add((string.Concat(chars.Skip(start).Take(i - start).Select(c => c.Char)), new Rect(left, line.Y, Math.Max(1, right - left), line.Height)));
            start = -1;
        }
        return words;
    }
}
