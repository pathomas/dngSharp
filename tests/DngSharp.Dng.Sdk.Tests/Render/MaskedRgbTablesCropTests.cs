using DngSharp.Dng.Sdk.Codecs;
using DngSharp.Dng.Sdk.Container;
using DngSharp.Dng.Sdk.Imaging.Profile;
using DngSharp.Dng.Sdk.IO;
using DngSharp.Dng.Sdk.Render;
using DngSharp.Dng.Sdk.Tests.TestImages;
using DngSharp.Dng.Sdk.Tiff;
using DngSharp.Dng.Sdk.Writer;

namespace DngSharp.Dng.Sdk.Tests.Render;

/// <summary>
/// Plan 2026-12-19 Task 4 (TODO <c>mask-crop-alignment-test</c>): semantic masks are on the Stage 3 grid (the
/// ActiveArea, native <c>ResizeSemanticMasksToMatchStage3</c>), and native renders the DefaultCrop area, reading
/// the mask at the same image coordinates (dng_render.cpp). A cropped render must equal the matching window of
/// the uncropped render.
/// </summary>
public class MaskedRgbTablesCropTests
{
    private const int Size = 64;
    private const int CropX = 8, CropY = 4, CropW = 40, CropH = 48;

    private static RgbTable Grid(string name, Func<double, double, double, (double, double, double)> f)
    {
        const int d = 9;
        var samples = new ushort[d * d * d * 3];
        for (int r = 0; r < d; r++)
            for (int g = 0; g < d; g++)
                for (int b = 0; b < d; b++)
                {
                    var (or, og, ob) = f(r / (double)(d - 1), g / (double)(d - 1), b / (double)(d - 1));
                    int i = ((r * d + g) * d + b) * 3;
                    samples[i] = (ushort)System.Math.Round(System.Math.Clamp(or, 0, 1) * 65535);
                    samples[i + 1] = (ushort)System.Math.Round(System.Math.Clamp(og, 0, 1) * 65535);
                    samples[i + 2] = (ushort)System.Math.Round(System.Math.Clamp(ob, 0, 1) * 65535);
                }
        return new RgbTable(name, d, RgbTablePixelType.UInt16, RgbTableGamma.Srgb, RgbTablePrimaries.Srgb,
            RgbTableGamut.Clip, samples, []);
    }

    /// <param name="crop">DefaultCropOrigin and DefaultCropSize (horizontal, vertical), or null for none.</param>
    /// <param name="withMask">Whether the file has the sky mask.</param>
    /// <param name="activeArea">ActiveArea (top, left, bottom, right), or null for the whole image.</param>
    private static byte[] Dng(double[]? crop, bool withMask, uint[]? activeArea = null)
    {
        var pixels = new ushort[Size * Size * 3];
        for (int y = 0; y < Size; y++)
            for (int x = 0; x < Size; x++)
            {
                int i = (y * Size + x) * 3;
                pixels[i] = (ushort)(x * 1000);
                pixels[i + 1] = (ushort)(y * 1000);
                pixels[i + 2] = 20000;
            }

        // The mask is on the Stage 3 grid (the ActiveArea). It covers the top-left quadrant of that grid, so it has
        // a vertical and a horizontal edge: either moves if the mask is misaligned in that direction.
        int gridW = activeArea is null ? Size : (int)(activeArea[3] - activeArea[1]);
        int gridH = activeArea is null ? Size : (int)(activeArea[2] - activeArea[0]);
        var mask = new byte[gridW * gridH];
        for (int y = 0; y < gridH / 2; y++)
            for (int x = 0; x < gridW / 2; x++) mask[y * gridW + x] = 255;
        SyntheticDngBuilder.SemanticMaskSpec[] masks = withMask ? [new("sky", null, gridW, gridH, mask)] : [];

        var tables = MaskedRgbTables.Create(RgbTableComposite.Sequential,
            [Grid("", (r, g, b) => (r, g, b)), Grid("sky", (r, g, b) => (b, r, g))]);

        return SyntheticDngBuilder.BuildLinearRawDngWithSemanticMasks(Size, masks, rgbTables: tables,
            dngVersion: [1, 6, 0, 0], mainPixels: pixels, configureIfd: (ifd, be) =>
            {
                if (activeArea is not null)
                    ifd.Entries.Add(TagBuilder.UInt32Array(DngTagCode.ActiveArea, activeArea, be));
                if (crop is null) return;
                ifd.Entries.Add(TagBuilder.URationalArray(DngTagCode.DefaultCropOrigin, [crop[0], crop[1]], be));
                ifd.Entries.Add(TagBuilder.URationalArray(DngTagCode.DefaultCropSize, [crop[2], crop[3]], be));
            });
    }

    private static (byte[] Rgb, int Width, int Height, PreparedNegative Prepared) Render(byte[] dng)
    {
        using var stream = DngMemoryStream.Wrap(dng);
        var container = DngContainer.Parse(stream);
        var registry = new CodecRegistry();
        registry.Register(new UncompressedDecoder());
        var prepared = DngRenderer.Prepare(stream, container, registry);
        Assert.Null(prepared.SemanticMaskWarning);
        return (DngRenderer.RenderRgb8(prepared, new RenderSettings()),
            (int)prepared.Stage3.Bounds.W, (int)prepared.Stage3.Bounds.H, prepared);
    }

    private static void AssertWindow(byte[] cropped, int cw, int ch, byte[] full, int fw, int dx, int dy)
    {
        for (int y = 0; y < ch; y++)
            for (int x = 0; x < cw; x++)
                for (int c = 0; c < 3; c++)
                {
                    int got = cropped[(y * cw + x) * 3 + c];
                    int want = full[((y + dy) * fw + x + dx) * 3 + c];
                    Assert.True(got == want, $"pixel ({x},{y}) channel {c}: cropped {got}, uncropped window {want}");
                }
    }

    [Fact]
    public void Cropped_render_with_masks_equals_the_crop_of_the_uncropped_render()
    {
        var (full, fw, fh, _) = Render(Dng(null, withMask: true));
        var (cropped, cw, ch, _) = Render(Dng([CropX, CropY, CropW, CropH], withMask: true));
        Assert.Equal((Size, Size), (fw, fh));
        Assert.Equal((CropW, CropH), (cw, ch));
        AssertWindow(cropped, cw, ch, full, fw, CropX, CropY);

        // The mask does change the cropped area, so the comparison above checks its alignment.
        var (noMask, _, _, _) = Render(Dng([CropX, CropY, CropW, CropH], withMask: false));
        Assert.NotEqual(noMask, cropped);
    }

    [Fact]
    public void Cropped_render_with_masks_equals_the_window_when_the_active_area_is_offset()
    {
        // ActiveArea (top 2, left 6, bottom 62, right 58): Stage 3 is 52 x 60 and the crop is relative to it.
        uint[] active = [2, 6, 62, 58];
        var (full, fw, fh, _) = Render(Dng(null, withMask: true, active));
        var (cropped, cw, ch, _) = Render(Dng([CropX, CropY, CropW, CropH], withMask: true, active));
        Assert.Equal((52, 60), (fw, fh));
        Assert.Equal((CropW, CropH), (cw, ch));
        AssertWindow(cropped, cw, ch, full, fw, CropX, CropY);

        var (noMask, _, _, _) = Render(Dng([CropX, CropY, CropW, CropH], withMask: false, active));
        Assert.NotEqual(noMask, cropped);
    }

    [Fact]
    public void A_fractional_crop_origin_rounds_half_away_from_zero_as_native_does()
    {
        // Native DefaultCropArea uses Round_int32 (dng_utils.h: x + 0.5 truncated), so 8.5 -> 9 and 4.5 -> 5.
        var (full, fw, _, _) = Render(Dng(null, withMask: true));
        var (cropped, cw, ch, prepared) = Render(Dng([8.5, 4.5, CropW, CropH], withMask: true));
        Assert.Equal((9, 5), (prepared.CropOffsetX, prepared.CropOffsetY));
        AssertWindow(cropped, cw, ch, full, fw, 9, 5);
    }
}
