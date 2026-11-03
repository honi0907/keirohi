using System.IO;
using Avalonia.Media.Imaging;
using Keirohi_App.Services;
using QRCoder;

namespace Keirohi.Avalonia.Helpers;

public static class MobileWebQrCodeHelper
{
    public static Bitmap? TryCreateBitmap(string? rawUrl, int pixelsPerModule = 5)
    {
        if (!MobileWebUrlDefaults.TryCreateUri(rawUrl, out var uri))
        {
            return null;
        }

        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(uri.ToString(), QRCodeGenerator.ECCLevel.Q);
        var png = new PngByteQRCode(data).GetGraphic(pixelsPerModule);
        return new Bitmap(new MemoryStream(png));
    }
}
