using DngSharp.Dng.Sdk.Codecs;
using DngSharp.Dng.Sdk.Container;
using DngSharp.Dng.Sdk.IO;
using DngSharp.Dng.Sdk.Pipeline;
using DngSharp.Dng.Sdk.Render;
using DngSharp.Dng.Sdk.Tests.TestImages;
using Xunit;

namespace DngSharp.Dng.Sdk.Tests.Render;

/// <summary>
/// <see cref="PreviewSubsample"/> renders a preview from every k-th Stage 3 pixel, so a preview costs
/// about 1/k² of a full render. The colour pipeline is per pixel, so for a plain image the preview
/// equals the full render sampled at the same pixels.
/// </summary>
public class PreviewSubsampleTests
{
    private static PreparedNegative Prepare(byte[] dng)
    {
        var path = Path.Combine(Path.GetTempPath(), $"preview_{Guid.NewGuid():N}.dng");
        File.WriteAllBytes(path, dng);
        try
        {
            using var stream = DngFileStream.OpenRead(path);
            var container = DngContainer.Parse(stream);
            var registry = new CodecRegistry();
            registry.Register(new UncompressedDecoder());
            return DngRenderer.Prepare(stream, container, registry);
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>The full render sampled at every k-th pixel (the same pixels the preview uses).</summary>
    private static byte[] NearestSample(byte[] full, int width, int height, int k)
    {
        int w = (width + k - 1) / k, h = (height + k - 1) / k;
        var result = new byte[w * h * 3];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int s = (System.Math.Min(y * k, height - 1) * width + System.Math.Min(x * k, width - 1)) * 3;
                int d = (y * w + x) * 3;
                result[d] = full[s];
                result[d + 1] = full[s + 1];
                result[d + 2] = full[s + 2];
            }
        return result;
    }

    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    public void Preview_equals_the_full_render_sampled_at_the_same_pixels(int k)
    {
        var prepared = Prepare(SyntheticDngBuilder.BuildGradientLeftToRightDng(64, 64));
        var full = DngRenderer.RenderRgb8(prepared, new RenderSettings());

        var preview = PreviewSubsample.Subsample(prepared, k);
        var rendered = DngRenderer.RenderRgb8(preview, new RenderSettings());

        Assert.Equal(NearestSample(full, 64, 64, k), rendered);
    }

    [Fact]
    public void Preview_has_the_subsampled_size()
    {
        var prepared = Prepare(SyntheticDngBuilder.BuildGradientLeftToRightDng(64, 48));

        var preview = PreviewSubsample.Subsample(prepared, 4);

        Assert.Equal(16u, preview.Stage3.Bounds.W);
        Assert.Equal(12u, preview.Stage3.Bounds.H);
    }

    [Fact]
    public void Grid_offsets_sum_to_the_coarse_position_of_the_full_offsets()
    {
        // Crop offset 1 and stage origin 1 sum to 2; on a 2x grid that is coarse position 1, not 0 + 0.
        var prepared = Prepare(SyntheticDngBuilder.BuildGradientLeftToRightDng(64, 64));
        var negative = new PreparedNegative
        {
            Stage3 = prepared.Stage3,
            Shared = prepared.Shared,
            UncroppedBounds = prepared.UncroppedBounds,
            CropOffsetX = 1,
            Stage3OriginX = 1,
        };

        var preview = PreviewSubsample.Subsample(negative, 2);

        Assert.Equal(1, preview.CropOffsetX + preview.Stage3OriginX);
    }

    [Fact]
    public void Positions_relative_to_the_frame_origin_are_preserved()
    {
        // The renderer computes local = (offsets sum) - frame origin. Full: 0 - 7 = -7 pixels, which on
        // the 8x grid is -0.875 coarse pixels, so the floor is -1. The preview must give that same local
        // position, so (its offsets sum) - (its frame origin) must be -1.
        var prepared = Prepare(SyntheticDngBuilder.BuildGradientLeftToRightDng(64, 64));
        var negative = new PreparedNegative
        {
            Stage3 = prepared.Stage3,
            Shared = prepared.Shared,
            UncroppedBounds = new DngSharp.Dng.Sdk.Primitives.DngRect(0, 7, 64, 64),
        };

        var preview = PreviewSubsample.Subsample(negative, 8);

        int local = preview.CropOffsetX + preview.Stage3OriginX - (int)preview.UncroppedBounds.L;
        Assert.Equal(-1, local);
    }

    [Fact]
    public void Uncropped_frame_keeps_the_width_of_the_subsampled_masks()
    {
        // The frame spans columns 1..5 (width 4). Subsampled by 2 it spans 2 coarse columns, and a mask
        // of width 4 subsamples to width 2, so the two must agree for the mask to stay on the grid.
        var prepared = Prepare(SyntheticDngBuilder.BuildGradientLeftToRightDng(64, 64));
        var negative = new PreparedNegative
        {
            Stage3 = prepared.Stage3,
            Shared = prepared.Shared,
            UncroppedBounds = new DngSharp.Dng.Sdk.Primitives.DngRect(0, 1, 6, 5),
        };

        var preview = PreviewSubsample.Subsample(negative, 2);

        Assert.Equal(2u, preview.UncroppedBounds.W);
    }

    [Fact]
    public void Scale_one_is_the_same_negative()
    {
        var prepared = Prepare(SyntheticDngBuilder.BuildGradientLeftToRightDng(64, 64));

        Assert.Same(prepared, PreviewSubsample.Subsample(prepared, 1));
    }
}
