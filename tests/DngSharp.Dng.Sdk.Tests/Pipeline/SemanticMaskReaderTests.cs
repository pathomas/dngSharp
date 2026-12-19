using System.Runtime.InteropServices;
using DngSharp.Dng.Sdk.Codecs;
using DngSharp.Dng.Sdk.Container;
using DngSharp.Dng.Sdk.Errors;
using DngSharp.Dng.Sdk.Imaging;
using DngSharp.Dng.Sdk.IO;
using DngSharp.Dng.Sdk.Pipeline;
using DngSharp.Dng.Sdk.Pixels;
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
            new SyntheticDngBuilder.SemanticMaskSpec("person", null, 4, 4, pixels,
                SubArea: (Top: 2, Left: 3, WholeWidth: 8, WholeHeight: 8)),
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
        Assert.Equal(8, masks[1].WholeImageArea!.Value.R);
        Assert.Equal(8, masks[1].WholeImageArea!.Value.B);
    }

    [Fact]
    public void Mask_pixels_are_float32_normalised_to_zero_to_one()
    {
        var dng = SyntheticDngBuilder.BuildLinearRawDngWithSemanticMasks(8,
        [
            new SyntheticDngBuilder.SemanticMaskSpec("sky", null, 4, 4, [0, 128, 255, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0]),
        ]);

        var image = Read(dng)[0].Image;

        Assert.Equal(PixelType.Float32, image.PixelType);
        Assert.Equal(1u, image.Planes);
        var floats = MemoryMarshal.Cast<byte, float>(image.Buffer.AsByteSpan()).ToArray();
        float At(int r, int c) => floats[(int)(image.Buffer.OffsetBytes(r, c, 0) / sizeof(float))];
        Assert.Equal(0f, At(0, 0), 6);
        Assert.Equal(128f / 255f, At(0, 1), 6);
        Assert.Equal(1f, At(0, 2), 6);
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
