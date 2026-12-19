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
    public void Scale_one_is_the_same_negative()
    {
        var prepared = Prepare(SyntheticDngBuilder.BuildGradientLeftToRightDng(64, 64));

        Assert.Same(prepared, PreviewSubsample.Subsample(prepared, 1));
    }
}
