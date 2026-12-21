using System.Runtime.InteropServices;
using DngSharp.Dng.Sdk.Codecs;
using DngSharp.Dng.Sdk.Container;
using DngSharp.Dng.Sdk.Errors;
using DngSharp.Dng.Sdk.Imaging;
using DngSharp.Dng.Sdk.IO;
using DngSharp.Dng.Sdk.Pipeline;
using DngSharp.Dng.Sdk.Pixels;
using DngSharp.Dng.Sdk.Primitives;
using DngSharp.Dng.Sdk.Tests.TestImages;
using Xunit;

namespace DngSharp.Dng.Sdk.Tests.Pipeline;

public class SemanticMaskReaderTests
{
    private static IReadOnlyList<SemanticMask> Read(byte[] dng)
    {
        using var stream = DngMemoryStream.Wrap(dng);
        var container = DngContainer.Parse(stream);
        var registry = new CodecRegistry();
        registry.Register(new UncompressedDecoder());
        return SemanticMaskReader.ReadAll(stream, container, registry);
    }

    private static byte[] Gradient(int w, int h)
    {
        var px = new byte[w * h];
        for (int i = 0; i < px.Length; i++) px[i] = (byte)(i * 255 / System.Math.Max(1, px.Length - 1));
        return px;
    }

    [Fact]
    public void Reads_named_masks_with_instance_ids_and_sub_areas()
    {
        // Two half-resolution masks in an 8x8 image: values 0, 128, 255 across each row.
        var pixels = new byte[] { 0, 128, 255, 0, 0, 128, 255, 0, 0, 128, 255, 0, 0, 128, 255, 0 };
        var dng = SyntheticDngBuilder.BuildLinearRawDngWithSemanticMasks(8,
        [
            new SyntheticDngBuilder.SemanticMaskSpec("sky", "sky-1", 4, 4, pixels),
            // Whole image 12 wide and 8 high, so width and height are not interchangeable.
            new SyntheticDngBuilder.SemanticMaskSpec("person", null, 4, 4, pixels,
                SubArea: (Top: 2, Left: 3, WholeWidth: 12, WholeHeight: 8)),
        ]);

        var masks = Read(dng);

        Assert.Equal(2, masks.Count);
        Assert.Equal("sky", masks[0].Name);
        Assert.Equal("sky-1", masks[0].InstanceId);
        Assert.Null(masks[0].WholeImageArea);
        Assert.Equal("person", masks[1].Name);
        Assert.Equal(string.Empty, masks[1].InstanceId);

        // The person mask sits at (top 2, left 3) of an 8x8 image.
        Assert.Equal(2, masks[1].Origin.V);
        Assert.Equal(3, masks[1].Origin.H);
        Assert.Equal(12, masks[1].WholeImageArea!.Value.R);
        Assert.Equal(8, masks[1].WholeImageArea!.Value.B);
    }

    [Fact]
    public void Big_endian_masks_read_the_same_values()
    {
        var pixels = new byte[16];
        var dng = SyntheticDngBuilder.BuildLinearRawDngWithSemanticMasks(8,
        [
            new SyntheticDngBuilder.SemanticMaskSpec("person", null, 4, 4, pixels,
                SubArea: (Top: 2, Left: 3, WholeWidth: 12, WholeHeight: 8)),
        ], bigEndian: true);

        var mask = Read(dng).Single();

        Assert.Equal(new DngPoint(2, 3), mask.Origin);
        Assert.Equal(12, mask.WholeImageArea!.Value.R);
        Assert.Equal(8, mask.WholeImageArea!.Value.B);
    }

    [Fact]
    public void Sub_area_outside_the_whole_image_is_ignored()
    {
        // The 4x4 mask at (6,6) runs past the 8x8 whole image, so its placement is unknown.
        var dng = SyntheticDngBuilder.BuildLinearRawDngWithSemanticMasks(8,
        [
            new SyntheticDngBuilder.SemanticMaskSpec("person", null, 4, 4, new byte[16],
                SubArea: (Top: 6, Left: 6, WholeWidth: 8, WholeHeight: 8)),
        ]);

        var mask = Read(dng).Single();

        Assert.Equal(default, mask.Origin);
        Assert.Null(mask.WholeImageArea);
    }

    [Fact]
    public void Sub_area_stored_as_short_is_an_error()
    {
        var dng = SyntheticDngBuilder.BuildLinearRawDngWithSemanticMasks(8,
        [
            new SyntheticDngBuilder.SemanticMaskSpec("person", null, 4, 4, new byte[16],
                SubArea: (Top: 0, Left: 0, WholeWidth: 8, WholeHeight: 8), SubAreaAsShort: true),
        ]);

        Assert.Throws<DngException>(() => Read(dng));
    }

    [Fact]
    public void Unnamed_mask_payload_is_never_read()
    {
        // The unnamed mask's strip is too short for its declared size. Reading it would fail,
        // so this passes only if the reader skips it before reading any pixels.
        var dng = SyntheticDngBuilder.BuildLinearRawDngWithSemanticMasks(8,
        [
            new SyntheticDngBuilder.SemanticMaskSpec(null, null, 4, 4, new byte[3]),
            new SyntheticDngBuilder.SemanticMaskSpec("sky", null, 4, 4, new byte[16]),
        ]);

        var masks = Read(dng);

        Assert.Single(masks);
        Assert.Equal("sky", masks[0].Name);
    }

    [Fact]
    public void Planar_mask_does_not_stop_the_render_prepare()
    {
        var dng = SyntheticDngBuilder.BuildLinearRawDngWithSemanticMasks(8,
        [
            new SyntheticDngBuilder.SemanticMaskSpec("sky", null, 4, 4, new byte[16], PlanarConfig2: true),
        ]);
        var path = Path.Combine(Path.GetTempPath(), $"planar_mask_{Guid.NewGuid():N}.dng");
        File.WriteAllBytes(path, dng);
        try
        {
            using var stream = DngSharp.Dng.Sdk.IO.DngFileStream.OpenRead(path);
            var container = DngContainer.Parse(stream);
            var registry = new CodecRegistry();
            registry.Register(new UncompressedDecoder());

            var prepared = DngSharp.Dng.Sdk.Render.DngRenderer.Prepare(stream, container, registry);

            Assert.Empty(prepared.SemanticMasks);
            Assert.NotNull(prepared.SemanticMaskWarning);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Eight_bit_mask_is_held_as_eight_bit()
    {
        // Plan 2026-12-19 Task 7: a mask keeps the file's sample type (native keeps it too, and resamples in it),
        // so an 8-bit 6000 x 4000 mask takes 24 MB instead of 96 MB as Float32.
        var dng = SyntheticDngBuilder.BuildLinearRawDngWithSemanticMasks(8,
        [
            new SyntheticDngBuilder.SemanticMaskSpec("sky", null, 4, 4, [0, 128, 255, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0]),
        ]);

        var image = Read(dng)[0].Image;

        Assert.Equal(PixelType.UInt8, image.PixelType);
        Assert.Equal(1u, image.Planes);
        Assert.Equal(4 * 4, image.Buffer.AsByteSpan().Length);
        Assert.Equal(128, image.Buffer.AsByteSpan()[(int)image.Buffer.OffsetBytes(0, 1, 0)]);
    }

    [Fact]
    public void ReadRow_normalises_to_zero_to_one()
    {
        var dng = SyntheticDngBuilder.BuildLinearRawDngWithSemanticMasks(8,
        [
            new SyntheticDngBuilder.SemanticMaskSpec("sky", null, 4, 4, [0, 128, 255, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0]),
        ]);

        var mask = Read(dng)[0];
        var row = new float[4];
        mask.ReadRow((int)mask.Image.Bounds.T, row);

        Assert.Equal(0f, row[0], 6);
        Assert.Equal(128f / 255f, row[1], 6);
        Assert.Equal(1f, row[2], 6);
        Assert.Throws<ArgumentException>(() => mask.ReadRow((int)mask.Image.Bounds.T, new float[3]));
    }

    [Fact]
    public void Prepare_exposes_the_masks_on_the_prepared_negative()
    {
        var dng = SyntheticDngBuilder.BuildLinearRawDngWithSemanticMasks(8,
        [
            new SyntheticDngBuilder.SemanticMaskSpec("sky", null, 4, 4, Gradient(4, 4)),
        ]);
        var path = Path.Combine(Path.GetTempPath(), $"semantic_{Guid.NewGuid():N}.dng");
        File.WriteAllBytes(path, dng);
        try
        {
            using var stream = DngSharp.Dng.Sdk.IO.DngFileStream.OpenRead(path);
            var container = DngContainer.Parse(stream);
            var registry = new CodecRegistry();
            registry.Register(new UncompressedDecoder());

            var prepared = DngSharp.Dng.Sdk.Render.DngRenderer.Prepare(stream, container, registry);

            Assert.Single(prepared.SemanticMasks);
            Assert.Equal("sky", prepared.SemanticMasks[0].Name);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void File_without_masks_gives_an_empty_list()
    {
        var dng = SyntheticDngBuilder.BuildLinearRawDngWithSemanticMasks(8, []);

        Assert.Empty(Read(dng));
    }

    [Fact]
    public void Mask_without_a_semantic_name_is_skipped()
    {
        var dng = SyntheticDngBuilder.BuildLinearRawDngWithSemanticMasks(8,
        [
            new SyntheticDngBuilder.SemanticMaskSpec(null, null, 4, 4, Gradient(4, 4)),
            new SyntheticDngBuilder.SemanticMaskSpec("sky", null, 4, 4, Gradient(4, 4)),
        ]);

        var masks = Read(dng);

        Assert.Single(masks);
        Assert.Equal("sky", masks[0].Name);
    }

    [Fact]
    public void More_masks_than_the_limit_throw()
    {
        var many = new SyntheticDngBuilder.SemanticMaskSpec[DngLimits.MaxSemanticMasks + 1];
        for (int i = 0; i < many.Length; i++)
            many[i] = new SyntheticDngBuilder.SemanticMaskSpec($"m{i}", null, 2, 2, [0, 0, 0, 0]);
        var dng = SyntheticDngBuilder.BuildLinearRawDngWithSemanticMasks(8, many);

        Assert.Throws<DngException>(() => Read(dng));
    }
}
