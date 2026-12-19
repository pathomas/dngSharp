using DngSharp.Dng.Sdk.Codecs;
using DngSharp.Dng.Sdk.Container;
using DngSharp.Dng.Sdk.IO;
using DngSharp.Dng.Sdk.Pipeline;
using DngSharp.Dng.Sdk.Render;
using DngSharp.Dng.Sdk.Tests.TestImages;
using Xunit;

namespace DngSharp.Dng.Sdk.Tests.Render;

/// <summary>
/// White-balance edit and fit (compare tool T2, second step): per-channel gains on the camera values,
/// applied to a copy of the Stage 3 image before the render.
/// </summary>
public class ProfileWhiteBalanceFitTests
{
    private static PreparedNegative Prepare(byte[] dng)
    {
        var path = Path.Combine(Path.GetTempPath(), $"wb_{Guid.NewGuid():N}.dng");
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

    [Fact]
    public void Unit_gains_give_the_same_negative()
    {
        var prepared = Prepare(SyntheticDngBuilder.BuildGradientLeftToRightDng(64, 64));

        Assert.Same(prepared, new ProfileEdits().ApplyGains(prepared));
    }

    [Fact]
    public void Fit_recovers_known_channel_gains()
    {
        var prepared = Prepare(SyntheticDngBuilder.BuildGradientLeftToRightDng(64, 64));

        // The reference is the render with red x1.15 and blue x0.9 on the camera values.
        var gained = new ProfileEdits(RedGain: 1.15, BlueGain: 0.9).ApplyGains(prepared);
        var reference = DngRenderer.RenderRgb8(gained, new RenderSettings());

        var (red, blue) = ProfileFit.FitWhiteBalance(prepared, reference);

        Assert.InRange(red, 1.12, 1.18);
        Assert.InRange(blue, 0.87, 0.93);
    }
}
