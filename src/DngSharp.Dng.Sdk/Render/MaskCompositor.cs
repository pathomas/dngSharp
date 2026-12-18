using DngSharp.Dng.Sdk.Imaging;
using DngSharp.Dng.Sdk.Pixels;

namespace DngSharp.Dng.Sdk.Render;

/// <summary>
/// Flattens masked-out pixels onto white. Native shows a solid background
/// where the transparency mask is zero, rather than the raw (often noisy)
/// sensor content there.
/// </summary>
public static class MaskCompositor
{
    /// <summary>
    /// Alpha-composite an 8-bit interleaved RGB buffer against white using a
    /// single-plane mask (0 = background, max = foreground). Does nothing when
    /// <paramref name="mask"/> is null or its bounds differ from
    /// <paramref name="w"/>×<paramref name="h"/>. Mask pixel types other than
    /// UInt8, UInt16 and Float32 are ignored.
    /// </summary>
    public static void CompositeAgainstWhite(byte[] rgbBytes, SimpleImage? mask, int w, int h)
    {
        ArgumentNullException.ThrowIfNull(rgbBytes);
        if (mask is null) return;
        if ((int)mask.Bounds.W != w || (int)mask.Bounds.H != h) return;

        var maskTile = mask.GetTile(mask.Bounds);
        int pixelCount = w * h;

        switch (mask.PixelType)
        {
            case PixelType.UInt8:
            {
                var maskSpan = maskTile.AsTypedSpan<byte>();
                for (int i = 0; i < pixelCount; i++)
                    Blend(rgbBytes, i, maskSpan[i] / 255.0);
                break;
            }
            case PixelType.UInt16:
            {
                var maskSpan = maskTile.AsTypedSpan<ushort>();
                for (int i = 0; i < pixelCount; i++)
                    Blend(rgbBytes, i, maskSpan[i] / 65535.0);
                break;
            }
            case PixelType.Float32:
            {
                var maskSpan = maskTile.AsTypedSpan<float>();
                for (int i = 0; i < pixelCount; i++)
                    Blend(rgbBytes, i, System.Math.Clamp((double)maskSpan[i], 0.0, 1.0));
                break;
            }
        }
    }

    private static void Blend(byte[] rgb, int pixelIndex, double alpha)
    {
        if (alpha >= 1.0) return; // fully opaque: foreground already correct
        int b = pixelIndex * 3;
        for (int c = 0; c < 3; c++)
            rgb[b + c] = (byte)(alpha * rgb[b + c] + (1.0 - alpha) * 255.0 + 0.5);
    }
}
