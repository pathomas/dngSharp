using DngSharp.Dng.Sdk.Codecs;
using DngSharp.Dng.Sdk.Container;
using DngSharp.Dng.Sdk.IO;
using DngSharp.Dng.Sdk.Primitives;
using DngSharp.Dng.Sdk.Render;
using DngSharp.Dng.Sdk.Tiff;
using DngSharp.Dng.Sdk.Writer;
using SkiaSharp;

namespace DngSharp.Dng.Sdk.Tests.TestImages;

/// <summary>
/// Orientation: TODO.md's <c>test-orientation-tags</c>, rewritten for orientation parity with native
/// (plan 2026-12-19 Task 2). Native <c>dng_validate</c> turns the final image upright before writing it
/// (<c>finalImage->Rotate (negative->Orientation ())</c>, dng_validate.cpp), and its TIFF carries no
/// Orientation tag. The CLI's outputs now do the same. <see cref="DngRenderer.RenderRgb8"/> stays unrotated:
/// it returns pixels in stored order, and callers turn them with <see cref="OrientedImage.Rotate"/>.
/// <para>The fixture differs along both axes (red follows the column, blue the row), so every flip and
/// turn is visible.</para>
/// </summary>
public class OrientationTagDngTests
{
    private const int Width = 40;
    private const int Height = 24;

    // All defined TIFF Orientation tag values: 1-8 are the 8 dihedral-group
    // transforms, 9 is "unknown" (rendered as normal).
    public static IEnumerable<object[]> AllOrientationValues =>
        Enumerable.Range(1, 9).Select(v => new object[] { (ushort)v });

    private static byte[] Fixture(ushort tiffOrientation)
    {
        var px = new ushort[Width * Height * 3];
        for (int y = 0; y < Height; y++)
            for (int x = 0; x < Width; x++)
            {
                int i = (y * Width + x) * 3;
                px[i] = (ushort)(60000 * (x + 1) / Width);
                px[i + 1] = 20000;
                px[i + 2] = (ushort)(60000 * (y + 1) / Height);
            }
        return SyntheticDngBuilder.BuildLinearRawDng(px, Width, Height, 3, configureIfd: (ifd, be) =>
            ifd.Entries.Add(TagBuilder.UInt16(DngTagCode.Orientation, tiffOrientation, be)));
    }

    /// <summary>Runs the CLI with one output option and returns the output file's bytes.</summary>
    private static byte[] RunCli(ushort tiffOrientation, string option, string extension)
    {
        var dngPath = Path.Combine(Path.GetTempPath(), $"dng_orient_{tiffOrientation}_{Guid.NewGuid():N}.dng");
        var outPath = Path.Combine(Path.GetTempPath(), $"dng_orient_{tiffOrientation}_{Guid.NewGuid():N}.{extension}");
        try
        {
            File.WriteAllBytes(dngPath, Fixture(tiffOrientation));
            Assert.Equal(0, Cli.Run([option, outPath, dngPath]));
            return File.ReadAllBytes(outPath);
        }
        finally
        {
            if (File.Exists(dngPath)) File.Delete(dngPath);
            if (File.Exists(outPath)) File.Delete(outPath);
        }
    }

    private static (byte[] Rgb, int Width, int Height) Png(ushort tiffOrientation)
    {
        using var bitmap = SKBitmap.Decode(RunCli(tiffOrientation, "-png", "png"));
        Assert.NotNull(bitmap);
        var rgb = new byte[bitmap.Width * bitmap.Height * 3];
        for (int y = 0; y < bitmap.Height; y++)
            for (int x = 0; x < bitmap.Width; x++)
            {
                var c = bitmap.GetPixel(x, y);
                int i = (y * bitmap.Width + x) * 3;
                rgb[i] = c.Red; rgb[i + 1] = c.Green; rgb[i + 2] = c.Blue;
            }
        return (rgb, bitmap.Width, bitmap.Height);
    }

    [Theory]
    [MemberData(nameof(AllOrientationValues))]
    public void Cli_output_is_the_normal_render_turned_upright(ushort tiffOrientation)
    {
        var (normal, nw, nh) = Png(1);
        Assert.Equal((Width, Height), (nw, nh));

        var (rgb, w, h) = Png(tiffOrientation);
        var expected = OrientedImage.Rotate(normal, nw, nh, 3, DngOrientation.FromTiff(tiffOrientation));

        // TIFF 5-8 turn by 90 degrees, so the width and height swap.
        bool swaps = tiffOrientation is >= 5 and <= 8;
        Assert.Equal(swaps ? (Height, Width) : (Width, Height), (w, h));
        Assert.Equal((expected.Width, expected.Height), (w, h));
        Assert.Equal(expected.Pixels, rgb);
        if (tiffOrientation is >= 2 and <= 8)
            Assert.NotEqual(normal, rgb); // the pattern does change for every orientation but normal
    }

    [Theory]
    [InlineData((ushort)6)]
    [InlineData((ushort)8)]
    public void Cli_tif_is_upright_and_has_no_orientation_tag(ushort tiffOrientation)
    {
        var tif = RunCli(tiffOrientation, "-tif", "tif");
        using var stream = DngMemoryStream.Wrap(tif);
        var container = DngContainer.Parse(stream);
        var ifd = container.TopLevelIfds[0];
        bool be = container.Header.BigEndian;

        Assert.Equal((uint)Height, ifd.Find(DngTagCode.ImageWidth)!.GetScalarUInt(be));
        Assert.Equal((uint)Width, ifd.Find(DngTagCode.ImageLength)!.GetScalarUInt(be));
        Assert.Null(ifd.Find(DngTagCode.Orientation));
    }

    [Fact]
    public void Library_render_stays_in_stored_order()
    {
        // RenderRgb8 is unrotated for every orientation; the CLI turns its outputs (plan decision D1).
        byte[] RenderStored(ushort o)
        {
            using var stream = DngMemoryStream.Wrap(Fixture(o));
            var container = DngContainer.Parse(stream);
            var registry = new CodecRegistry();
            registry.Register(new UncompressedDecoder());
            var prepared = DngRenderer.Prepare(stream, container, registry);
            Assert.Equal((uint)o, prepared.Orientation);
            return DngRenderer.RenderRgb8(prepared, new RenderSettings());
        }

        var normal = RenderStored(1);
        for (ushort o = 2; o <= 8; o++)
            Assert.Equal(normal, RenderStored(o));
    }
}
