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
/// Plan 2026-12-19 Task 4 (TODO <c>mask-crop-alignment-test</c>): semantic masks are on the uncropped image grid,
/// and native renders the DefaultCrop area (dng_render.cpp, ProcessRGBTables reads the mask at the same image
/// coordinates). A cropped render must equal the matching window of the uncropped render.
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

    private static byte[] Dng(bool crop, bool withMask)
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

        // The sky mask covers columns 0-31: a sharp edge at column 32, which moves if the mask is misaligned.
        var mask = new byte[Size * Size];
        for (int y = 0; y < Size; y++)
            for (int x = 0; x < Size / 2; x++) mask[y * Size + x] = 255;
        SyntheticDngBuilder.SemanticMaskSpec[] masks = withMask ? [new("sky", null, Size, Size, mask)] : [];

        var tables = MaskedRgbTables.Create(RgbTableComposite.Sequential,
            [Grid("", (r, g, b) => (r, g, b)), Grid("sky", (r, g, b) => (b, r, g))]);

        return SyntheticDngBuilder.BuildLinearRawDngWithSemanticMasks(Size, masks, rgbTables: tables,
            dngVersion: [1, 6, 0, 0], mainPixels: pixels, configureIfd: (ifd, be) =>
            {
                if (!crop) return;
                // DefaultCropOrigin and DefaultCropSize are (horizontal, vertical).
                ifd.Entries.Add(TagBuilder.UInt32Array(DngTagCode.DefaultCropOrigin, [CropX, CropY], be));
                ifd.Entries.Add(TagBuilder.UInt32Array(DngTagCode.DefaultCropSize, [CropW, CropH], be));
            });
    }

    private static (byte[] Rgb, int Width, int Height) Render(byte[] dng)
    {
        using var stream = DngMemoryStream.Wrap(dng);
        var container = DngContainer.Parse(stream);
        var registry = new CodecRegistry();
        registry.Register(new UncompressedDecoder());
        var prepared = DngRenderer.Prepare(stream, container, registry);
        Assert.Null(prepared.SemanticMaskWarning);
        return (DngRenderer.RenderRgb8(prepared, new RenderSettings()),
            (int)prepared.Stage3.Bounds.W, (int)prepared.Stage3.Bounds.H);
    }

    [Fact]
    public void Cropped_render_with_masks_equals_the_crop_of_the_uncropped_render()
    {
        var (full, fw, fh) = Render(Dng(crop: false, withMask: true));
        var (cropped, cw, ch) = Render(Dng(crop: true, withMask: true));
        Assert.Equal((Size, Size), (fw, fh));
        Assert.Equal((CropW, CropH), (cw, ch));

        for (int y = 0; y < CropH; y++)
            for (int x = 0; x < CropW; x++)
                for (int c = 0; c < 3; c++)
                {
                    int got = cropped[(y * CropW + x) * 3 + c];
                    int want = full[((y + CropY) * Size + x + CropX) * 3 + c];
                    Assert.True(got == want, $"pixel ({x},{y}) channel {c}: cropped {got}, uncropped window {want}");
                }

        // The mask does change the cropped area, so the comparison above checks its alignment.
        var (noMask, _, _) = Render(Dng(crop: true, withMask: false));
        Assert.NotEqual(noMask, cropped);
    }
}
