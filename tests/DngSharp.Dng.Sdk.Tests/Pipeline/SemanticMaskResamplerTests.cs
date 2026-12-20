using DngSharp.Dng.Sdk.Imaging;
using DngSharp.Dng.Sdk.Pipeline;
using DngSharp.Dng.Sdk.Pixels;
using DngSharp.Dng.Sdk.Primitives;

namespace DngSharp.Dng.Sdk.Tests.Pipeline;

/// <summary>
/// Plan 2026-12-19 Task 5 (TODO <c>mask-resample</c>): masks not on the Stage 3 grid are resampled to it, as native
/// <c>dng_negative::ResizeSemanticMasksToMatchStage3</c> does with <c>dng_host::ResampleImage</c> (bicubic,
/// dng_resample.cpp), in the mask's own sample type.
/// </summary>
public class SemanticMaskResamplerTests
{
    private static SemanticMask Mask(int w, int h, PixelType type, Func<int, int, double> value)
    {
        var image = new SimpleImage(new DngRect(0, 0, h, w), 1, type);
        var bytes = image.Buffer.AsByteSpan();
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int o = (int)image.Buffer.OffsetBytes(y, x, 0);
                double v = value(x, y);
                switch (type)
                {
                    case PixelType.UInt8: bytes[o] = (byte)v; break;
                    case PixelType.UInt16: BitConverter.TryWriteBytes(bytes[o..], (ushort)v); break;
                    default: BitConverter.TryWriteBytes(bytes[o..], (float)v); break;
                }
            }
        return new SemanticMask { Name = "sky", Image = image };
    }

    private static float[] Weights(SemanticMask m)
    {
        var b = m.Image.Bounds;
        var all = new float[(int)(b.W * b.H)];
        for (int r = 0; r < (int)b.H; r++) m.ReadRow((int)b.T + r, all.AsSpan(r * (int)b.W, (int)b.W));
        return all;
    }

    [Fact]
    public void A_mask_on_the_grid_is_returned_unchanged()
    {
        var mask = Mask(16, 8, PixelType.UInt8, (x, y) => x * 10);
        var result = SemanticMaskResampler.ResizeToStage3([mask], new DngRect(0, 0, 8, 16));
        Assert.Same(mask, result[0]);
    }

    [Theory]
    [InlineData(32, 32, 64, 48)]   // half resolution, different ratios per axis
    [InlineData(30, 20, 45, 30)]   // 3:2
    [InlineData(64, 64, 40, 24)]   // smaller grid (downsample)
    public void An_eight_bit_constant_mask_stays_exactly_constant(int w, int h, int gridW, int gridH)
    {
        // The 16-bit weights sum to exactly 16384 for every phase, so a constant is kept exactly.
        var result = SemanticMaskResampler.ResizeToStage3([Mask(w, h, PixelType.UInt8, (_, _) => 200)], new DngRect(0, 0, gridH, gridW));
        var image = result[0].Image;
        Assert.Equal(PixelType.UInt8, image.PixelType);
        Assert.Equal((gridW, gridH), ((int)image.Bounds.W, (int)image.Bounds.H));
        Assert.All(image.Buffer.AsByteSpan().ToArray(), v => Assert.Equal(200, v));
    }

    [Fact]
    public void A_float_constant_mask_stays_constant()
    {
        var result = SemanticMaskResampler.ResizeToStage3([Mask(20, 10, PixelType.Float32, (_, _) => 0.3)], new DngRect(0, 0, 25, 35));
        Assert.Equal(PixelType.Float32, result[0].Image.PixelType);
        Assert.All(Weights(result[0]), v => Assert.Equal(0.3f, v, 1e-4f));
    }

    [Fact]
    public void A_full_mask_covers_the_whole_grid_with_no_unset_border()
    {
        var result = SemanticMaskResampler.ResizeToStage3([Mask(30, 20, PixelType.UInt16, (_, _) => 65535)], new DngRect(0, 0, 30, 45));
        Assert.All(Weights(result[0]), v => Assert.Equal(1f, v));
    }

    [Fact]
    public void A_ramp_keeps_its_direction_and_range()
    {
        // A left-to-right ramp, upsampled 2x: values rise along each row and stay within the source's range.
        var result = SemanticMaskResampler.ResizeToStage3([Mask(16, 4, PixelType.UInt8, (x, _) => x * 17)], new DngRect(0, 0, 8, 32));
        var w = Weights(result[0]);
        for (int r = 0; r < 8; r++)
        {
            Assert.True(w[r * 32 + 31] > w[r * 32], "the ramp must rise to the right");
            for (int c = 1; c < 32; c++) Assert.True(w[r * 32 + c] >= w[r * 32 + c - 1] - 1e-6f);
        }
        Assert.All(w, v => Assert.InRange(v, 0f, 255f / 255f));
    }

    [Fact]
    public void Prepare_resamples_a_half_resolution_mask_and_the_render_uses_it()
    {
        // A 64 x 64 image with a 32 x 32 sky mask: before this, the mask was off the grid and its table was skipped.
        var maskPixels = new byte[32 * 32];
        for (int y = 0; y < 32; y++) for (int x = 0; x < 16; x++) maskPixels[y * 32 + x] = 255;
        var tables = DngSharp.Dng.Sdk.Imaging.Profile.MaskedRgbTables.Create(
            DngSharp.Dng.Sdk.Imaging.Profile.RgbTableComposite.Sequential, [Table(""), Table("sky", swap: true)]);
        var pixels = new ushort[64 * 64 * 3];
        for (int i = 0; i < pixels.Length; i += 3) { pixels[i] = 30000; pixels[i + 1] = 10000; pixels[i + 2] = 50000; }

        byte[] Dng(bool withMask) => DngSharp.Dng.Sdk.Tests.TestImages.SyntheticDngBuilder.BuildLinearRawDngWithSemanticMasks(64,
            withMask ? [new("sky", null, 32, 32, maskPixels)] : [], rgbTables: tables, dngVersion: [1, 6, 0, 0], mainPixels: pixels);

        (byte[] Rgb, DngSharp.Dng.Sdk.Render.PreparedNegative Prepared) Render(byte[] dng)
        {
            using var stream = DngSharp.Dng.Sdk.IO.DngMemoryStream.Wrap(dng);
            var container = DngSharp.Dng.Sdk.Container.DngContainer.Parse(stream);
            var registry = new DngSharp.Dng.Sdk.Codecs.CodecRegistry();
            registry.Register(new DngSharp.Dng.Sdk.Codecs.UncompressedDecoder());
            var prepared = DngSharp.Dng.Sdk.Render.DngRenderer.Prepare(stream, container, registry);
            return (DngSharp.Dng.Sdk.Render.DngRenderer.RenderRgb8(prepared, new DngSharp.Dng.Sdk.Render.RenderSettings()), prepared);
        }

        var (withMask, prepared) = Render(Dng(true));
        Assert.Equal((64, 64), ((int)prepared.SemanticMasks[0].Image.Bounds.W, (int)prepared.SemanticMasks[0].Image.Bounds.H));
        var (withoutMask, _) = Render(Dng(false));
        Assert.NotEqual(withoutMask, withMask);
        // The left half of the mask (columns 0-15 of 32) is full, which maps to image columns 0-31: column 0 is fully
        // masked, column 63 not at all.
        Assert.NotEqual(withoutMask.AsSpan(0, 3).ToArray(), withMask.AsSpan(0, 3).ToArray());
        Assert.Equal(withoutMask.AsSpan(63 * 3, 3).ToArray(), withMask.AsSpan(63 * 3, 3).ToArray());
    }

    private static DngSharp.Dng.Sdk.Imaging.Profile.RgbTable Table(string name, bool swap = false)
    {
        const int d = 5;
        var s = new ushort[d * d * d * 3];
        for (int r = 0; r < d; r++)
            for (int g = 0; g < d; g++)
                for (int b = 0; b < d; b++)
                {
                    int i = ((r * d + g) * d + b) * 3;
                    ushort R = (ushort)(r * 65535 / (d - 1)), G = (ushort)(g * 65535 / (d - 1)), B = (ushort)(b * 65535 / (d - 1));
                    (s[i], s[i + 1], s[i + 2]) = swap ? (B, G, R) : (R, G, B);
                }
        return new DngSharp.Dng.Sdk.Imaging.Profile.RgbTable(name, d, DngSharp.Dng.Sdk.Imaging.Profile.RgbTablePixelType.UInt16,
            DngSharp.Dng.Sdk.Imaging.Profile.RgbTableGamma.Srgb, DngSharp.Dng.Sdk.Imaging.Profile.RgbTablePrimaries.Srgb,
            DngSharp.Dng.Sdk.Imaging.Profile.RgbTableGamut.Clip, s, []);
    }

    [Fact]
    public void Name_and_instance_are_kept()
    {
        var mask = new SemanticMask { Name = "person", InstanceId = "3", Image = Mask(8, 8, PixelType.UInt8, (_, _) => 1).Image };
        var result = SemanticMaskResampler.ResizeToStage3([mask], new DngRect(0, 0, 16, 16));
        Assert.Equal(("person", "3"), (result[0].Name, result[0].InstanceId));
    }
}
