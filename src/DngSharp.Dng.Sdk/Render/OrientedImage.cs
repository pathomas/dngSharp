using DngSharp.Dng.Sdk.Primitives;

namespace DngSharp.Dng.Sdk.Render;

/// <summary>
/// Turns a rendered image upright for its orientation, as native <c>dng_validate</c> does to the final image
/// before writing it (<c>finalImage->Rotate (negative->Orientation ())</c>, dng_validate.cpp).
/// </summary>
public static class OrientedImage
{
    /// <summary>
    /// The interleaved image turned by <paramref name="orientation"/>. Port of native
    /// <c>dng_simple_image::Rotate</c> (dng_simple_image.cpp): the origin moves to the right edge for FlipH and
    /// to the bottom for FlipV, those steps are negated, and FlipD swaps the row and column steps and the
    /// width and height. Orientations 5–8 (TIFF) swap the width and height.
    /// </summary>
    /// <param name="pixels">Row-major interleaved samples, <paramref name="width"/> × <paramref name="height"/> × <paramref name="planes"/>.</param>
    /// <param name="width">Stored width in pixels.</param>
    /// <param name="height">Stored height in pixels.</param>
    /// <param name="planes">Samples per pixel.</param>
    /// <param name="orientation">The image's orientation (its Orientation tag).</param>
    /// <returns>The turned samples and their width and height.</returns>
    public static (byte[] Pixels, int Width, int Height) Rotate(
        ReadOnlySpan<byte> pixels, int width, int height, int planes, DngOrientation orientation)
    {
        if (width <= 0 || height <= 0 || planes <= 0)
            throw new ArgumentException("Width, height and planes must be positive.");
        if (pixels.Length != (long)width * height * planes)
            throw new ArgumentException(
                $"Buffer has {pixels.Length} bytes; {width} x {height} x {planes} needs {(long)width * height * planes}.", nameof(pixels));

        var o = orientation.IsValid ? orientation : DngOrientation.FromAdobe(DngOrientation.Normal);

        // Source steps in pixels, as native fColStep and fRowStep.
        int originX = o.FlipH ? width - 1 : 0;
        int originY = o.FlipV ? height - 1 : 0;
        int colStepX = o.FlipH ? -1 : 1, colStepY = 0;
        int rowStepX = 0, rowStepY = o.FlipV ? -1 : 1;
        int outW = width, outH = height;
        if (o.FlipD)
        {
            (colStepX, rowStepX) = (rowStepX, colStepX);
            (colStepY, rowStepY) = (rowStepY, colStepY);
            (outW, outH) = (height, width);
        }

        var result = new byte[pixels.Length];
        for (int r = 0; r < outH; r++)
        {
            for (int c = 0; c < outW; c++)
            {
                int sx = originX + c * colStepX + r * rowStepX;
                int sy = originY + c * colStepY + r * rowStepY;
                pixels.Slice((sy * width + sx) * planes, planes).CopyTo(result.AsSpan((r * outW + c) * planes, planes));
            }
        }
        return (result, outW, outH);
    }
}
