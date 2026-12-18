using DngSharp.Dng.Sdk.Imaging;

namespace DngSharp.Dng.Sdk.Render;

/// <summary>
/// 16-bit sRGB quantisation of a linear Float32 image: the same sRGB transfer as
/// <see cref="Stage3Renderer.GammaAndQuantize"/>, scaled to 0..65535.
/// </summary>
public static class Quantize16
{
    /// <summary>Gamma-encode and quantise to interleaved 16-bit RGB (<c>w × h × 3</c>).</summary>
    public static ushort[] Gamma(SimpleImage linear, bool linearOutput = false)
    {
        ArgumentNullException.ThrowIfNull(linear);
        if (linear.Planes != 3)
            throw new ArgumentException("Quantize16 expects 3 planes.", nameof(linear));

        var bounds = linear.Bounds;
        int w = (int)bounds.W, h = (int)bounds.H;
        var tile = linear.GetTile(bounds);
        var floats = tile.AsTypedSpan<float>();
        var rgb = new ushort[w * h * 3];

        for (int r = 0; r < h; r++)
        {
            int row = bounds.T + r;
            for (int c = 0; c < w; c++)
            {
                int col = bounds.L + c;
                for (int p = 0; p < 3; p++)
                {
                    float v = floats[(int)(tile.OffsetBytes(row, col, (uint)p) / 4)];
                    double c01 = System.Math.Clamp((double)v, 0.0, 1.0);
                    double g = linearOutput ? c01 : Stage3Renderer.SrgbGamma(c01);
                    rgb[(r * w + c) * 3 + p] = (ushort)(g * 65535.0 + 0.5);
                }
            }
        }
        return rgb;
    }
}
