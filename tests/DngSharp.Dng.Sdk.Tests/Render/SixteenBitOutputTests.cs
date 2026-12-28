using DngSharp.Dng.Sdk.Codecs;
using DngSharp.Dng.Sdk.Container;
using DngSharp.Dng.Sdk.IO;
using DngSharp.Dng.Sdk.Imaging;
using DngSharp.Dng.Sdk.Pipeline;
using DngSharp.Dng.Sdk.Pixels;
using DngSharp.Dng.Sdk.Preview;
using DngSharp.Dng.Sdk.Primitives;
using DngSharp.Dng.Sdk.Render;
using DngSharp.Dng.Sdk.Tests.TestImages;
using SkiaSharp;

namespace DngSharp.Dng.Sdk.Tests.Render;

public class SixteenBitOutputTests
{
    private static CodecRegistry Registry()
    {
        var r = new CodecRegistry();
        r.Register(new UncompressedDecoder());
        return r;
    }

    private static SimpleImage Linear(double r, double g, double b)
    {
        var img = new SimpleImage(new DngRect(0, 0, 1, 1), 3, PixelType.Float32);
        var tile = img.GetTile(img.Bounds);
        var s = tile.AsTypedSpan<float>();
        s[0] = (float)r;
        s[1] = (float)g;
        s[2] = (float)b;
        img.WriteTile(tile);
        return img;
    }

    [Fact]
    public void Quantize16_endpoints_and_midpoint()
    {
        var black = Quantize16.Gamma(Linear(0, 0, 0));
        Assert.Equal(new ushort[] { 0, 0, 0 }, black);

        var white = Quantize16.Gamma(Linear(1, 1, 1));
        Assert.Equal(new ushort[] { 65535, 65535, 65535 }, white);

        var mid = Quantize16.Gamma(Linear(0.5, 0.5, 0.5));
        double expected = Stage3Renderer.SrgbGamma(0.5) * 65535.0;
        Assert.True(System.Math.Abs(mid[0] - expected) <= 1.0);
    }

    [Fact]
    public void Quantize16_is_clamped_outside_zero_one()
    {
        var q = Quantize16.Gamma(Linear(-0.5, 2.0, 0.5));
        Assert.Equal(0, q[0]);
        Assert.Equal(65535, q[1]);
    }

    [Fact]
    public void Quantize16_is_identical_with_one_thread_and_with_several()
    {
        const int w = 257, h = 131;
        var img = new SimpleImage(new DngRect(0, 0, h, w), 3, PixelType.Float32);
        var tile = img.GetTile(img.Bounds);
        var floats = tile.AsTypedSpan<float>();
        for (int r = 0; r < h; r++)
            for (int c = 0; c < w; c++)
                for (uint p = 0; p < 3; p++)
                    floats[(int)(tile.OffsetBytes(r, c, p) / 4)] = (float)((r * 31 + c * 17 + (int)p * 101) % 1021) / 1000f - 0.01f;
        float sample = floats[(int)(tile.OffsetBytes(2, 3, 1) / 4)];
        img.WriteTile(tile);

        var one = Quantize16.Gamma(img, false, new DngHost { MaxThreads = 1 });
        var several = Quantize16.Gamma(img, false, new DngHost { MaxThreads = 4 });

        Assert.Equal(one, several);
        Assert.Equal(one, Quantize16.Gamma(img));
        // Planes land in interleaved order: (row 2, col 3, plane 1).
        double v = System.Math.Clamp((double)sample, 0.0, 1.0);
        Assert.Equal((ushort)(Stage3Renderer.SrgbGamma(v) * 65535.0 + 0.5), one[(2 * w + 3) * 3 + 1]);
    }

    [Fact]
    public void RenderRgb16_agrees_with_RenderRgb8_to_one_code_value()
    {
        var dng = SyntheticDngBuilder.BuildGradientLeftToRightDng(64, 64);
        using var stream = DngMemoryStream.Wrap(dng);
        var container = DngContainer.Parse(stream);
        var prepared = DngRenderer.Prepare(stream, container, Registry());

        var rgb8 = DngRenderer.RenderRgb8(prepared, new RenderSettings());
        var rgb16 = DngRenderer.RenderRgb16(prepared, new RenderSettings());

        Assert.Equal(rgb8.Length, rgb16.Length);
        for (int i = 0; i < rgb8.Length; i++)
            Assert.True(System.Math.Abs((rgb16[i] >> 8) - rgb8[i]) <= 1, $"sample {i}: 16-bit {rgb16[i]} vs 8-bit {rgb8[i]}");
    }

    [Fact]
    public void Png_round_trips_pixels_exactly()
    {
        byte[] pixels = [255, 0, 0, 0, 255, 0, 0, 0, 255, 10, 20, 30, 128, 128, 128, 1, 2, 3];
        var png = PngEncoder.Encode(pixels, 3, 2);

        Assert.Equal(0x89, png[0]);
        Assert.Equal((byte)'P', png[1]);

        using var bmp = SKBitmap.Decode(png);
        Assert.Equal(3, bmp.Width);
        Assert.Equal(2, bmp.Height);
        for (int y = 0; y < 2; y++)
            for (int x = 0; x < 3; x++)
            {
                var px = bmp.GetPixel(x, y);
                int i = (y * 3 + x) * 3;
                Assert.Equal(pixels[i], px.Red);
                Assert.Equal(pixels[i + 1], px.Green);
                Assert.Equal(pixels[i + 2], px.Blue);
            }
    }

    [Fact]
    public void RenderRgb16_rejects_hdr_settings()
    {
        var dng = SyntheticDngBuilder.BuildGradientLeftToRightDng(64, 64);
        using var stream = DngMemoryStream.Wrap(dng);
        var container = DngContainer.Parse(stream);
        var prepared = DngRenderer.Prepare(stream, container, Registry());
        Assert.Throws<ArgumentException>(() =>
            DngRenderer.RenderRgb16(prepared, new RenderSettings(ToneMapToSdr: false)));
    }
}
