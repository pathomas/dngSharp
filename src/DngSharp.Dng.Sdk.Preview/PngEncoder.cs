using SkiaSharp;

namespace DngSharp.Dng.Sdk.Preview;

/// <summary>
/// Encodes an 8-bit sRGB RGB buffer (width × height × 3 bytes) to lossless PNG
/// using SkiaSharp. Pixels are written unchanged, so decoding the PNG gives back
/// the same bytes.
/// </summary>
public static class PngEncoder
{
    /// <summary>Encodes <paramref name="rgbBytes"/> to PNG file bytes (starts with 89 50 4E 47).</summary>
    public static byte[] Encode(ReadOnlySpan<byte> rgbBytes, int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        if (rgbBytes.Length < width * height * 3)
            throw new ArgumentException($"rgbBytes too small for {width}×{height} RGB24");

        using var bmp = CreateBitmap(rgbBytes, width, height);
        using var image = SKImage.FromBitmap(bmp);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    private static SKBitmap CreateBitmap(ReadOnlySpan<byte> rgb, int width, int height)
    {
        var info = new SKImageInfo(width, height, SKColorType.Rgb888x, SKAlphaType.Opaque);
        var bmp = new SKBitmap(info);
        unsafe
        {
            byte* dst = (byte*)bmp.GetPixels().ToPointer();
            int srcIdx = 0;
            int pixels = width * height;
            for (int i = 0; i < pixels; i++, srcIdx += 3, dst += 4)
            {
                dst[0] = rgb[srcIdx];
                dst[1] = rgb[srcIdx + 1];
                dst[2] = rgb[srcIdx + 2];
                dst[3] = 255;
            }
        }
        return bmp;
    }
}
