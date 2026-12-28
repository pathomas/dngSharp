using System.Runtime.InteropServices;
using DngSharp.Dng.Sdk.Imaging;
using DngSharp.Dng.Sdk.Pipeline;
using DngSharp.Dng.Sdk.Tasks;

namespace DngSharp.Dng.Sdk.Render;

/// <summary>
/// 16-bit sRGB quantisation of a linear Float32 image: the same sRGB transfer as
/// <see cref="Stage3Renderer.GammaAndQuantize"/>, scaled to 0..65535.
/// </summary>
public static class Quantize16
{
    /// <summary>Gamma-encode and quantise to interleaved 16-bit RGB (<c>w × h × 3</c>).</summary>
    public static ushort[] Gamma(SimpleImage linear, bool linearOutput = false) => Gamma(linear, linearOutput, null);

    /// <summary>
    /// Gamma-encode and quantise to interleaved 16-bit RGB (<c>w × h × 3</c>), rows in parallel.
    /// <paramref name="host"/> gives the thread count and cancellation; the output does not depend on it.
    /// </summary>
    public static ushort[] Gamma(SimpleImage linear, bool linearOutput, DngHost? host)
    {
        ArgumentNullException.ThrowIfNull(linear);
        if (linear.Planes != 3)
            throw new ArgumentException("Quantize16 expects 3 planes.", nameof(linear));

        var bounds = linear.Bounds;
        int w = (int)bounds.W, h = (int)bounds.H;
        var tile = linear.GetTile(bounds);
        var rgb = new ushort[w * h * 3];

        ParallelWork.For(0, h, host?.Sniffer, host?.MaxThreads, r =>
        {
            var floats = MemoryMarshal.Cast<byte, float>(tile.AsByteSpan());
            int colStep = (int)tile.ColStep;
            for (uint p = 0; p < 3; p++)
            {
                int off = (int)(tile.OffsetBytes(bounds.T + r, bounds.L, p) / 4);
                int d = r * w * 3 + (int)p;
                for (int c = 0; c < w; c++, d += 3)
                {
                    double c01 = System.Math.Clamp((double)floats[off + c * colStep], 0.0, 1.0);
                    double g = linearOutput ? c01 : Stage3Renderer.SrgbGamma(c01);
                    rgb[d] = (ushort)(g * 65535.0 + 0.5);
                }
            }
        });
        return rgb;
    }
}
