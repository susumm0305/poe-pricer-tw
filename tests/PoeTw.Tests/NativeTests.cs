using OpenCvSharp;
namespace PoeTw.Tests;
public class NativeTests
{
    [Fact]
    public void OpenCvLoads()
    {
        using var a = new Mat(100, 200, MatType.CV_8UC3, Scalar.All(7));
        using var b = new Mat();
        Cv2.Resize(a, b, new Size(50, 25), 0, 0, InterpolationFlags.Area);
        Assert.Equal(7, b.At<Vec3b>(3, 3).Item0);
    }
}
