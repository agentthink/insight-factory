using OpenCvSharp;
using System.IO;
using System.Windows.Media.Imaging;

namespace VisionForge.Utils;

public static class BitmapConverter
{
    //把 Mat 编码成 PNG 字节流，再喂给 BitmapImage
    public static BitmapImage ToBitmapImage(Mat mat)
    {
        Cv2.ImEncode(".png",mat,out byte[] bytes);
        using var stream = new MemoryStream(bytes);
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = stream;
        image.EndInit();
        image.Freeze();
        return image;
    }
}
