using System.IO;
using System.Windows.Media.Imaging;
using QRCoder;

namespace TelMic.Windows;

/// <summary>Zamienia tekst (payload QR TelMic) na obraz BitmapSource do WPF.</summary>
public static class QrImageMaker
{
    public static BitmapSource CreateBitmapSource(string payload)
    {
        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(payload, QRCodeGenerator.ECCLevel.M);
        using var code = new QRCode(data);
        using var bitmap = code.GetGraphic(8);
        using var stream = new MemoryStream();
        bitmap.Save(stream, System.Drawing.Imaging.ImageFormat.Png);
        stream.Position = 0;
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = stream;
        image.EndInit();
        image.Freeze();
        return image;
    }
}
