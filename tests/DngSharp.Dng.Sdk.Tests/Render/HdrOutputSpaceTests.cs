using System.Runtime.InteropServices;
using DngSharp.Dng.Sdk.Imaging;
using DngSharp.Dng.Sdk.Pixels;
using DngSharp.Dng.Sdk.Primitives;
using DngSharp.Dng.Sdk.Render;

namespace DngSharp.Dng.Sdk.Tests.Render;

/// <summary>
/// HDR profiles render to linear light (native substitutes a linear output space); SDR stays sRGB.
/// Verified against dng_validate -tif on an HDR profile: linear 8-bit matched to a mean 0.007 codes.
/// </summary>
public class HdrOutputSpaceTests
{
    private static SimpleImage Uniform(float value)
    {
        var image = new SimpleImage(new DngRect(0, 0, 1, 1), 3, PixelType.Float32);
        MemoryMarshal.Cast<byte, float>(image.Buffer.AsByteSpan()).Fill(value);
        return image;
    }

    [Theory]
    [InlineData(0.0f, 0)]
    [InlineData(0.5f, 128)]
    [InlineData(1.0f, 255)]
    [InlineData(1.5f, 255)]
    public void Linear_output_is_not_gamma_encoded(float linear, byte expected)
    {
        var rgb = DngRenderer.Quantize8(Uniform(linear), null, linearOutput: true);

        Assert.Equal(expected, rgb[0]);
    }

    [Fact]
    public void Sdr_output_is_srgb_encoded_by_default()
    {
        var rgb = DngRenderer.Quantize8(Uniform(0.5f), null);

        Assert.InRange(rgb[0], (byte)187, (byte)189);   // sRGB(0.5) ≈ 0.7354 → 188
    }

    [Fact]
    public void Linear_16_bit_output_is_not_gamma_encoded()
    {
        var rgb = DngRenderer.Quantize16(Uniform(0.5f), null, linearOutput: true);

        Assert.Equal((ushort)32768, rgb[0]);
    }
}
