using DngSharp.Dng.Sdk.Codecs;
using DngSharp.Dng.Sdk.Container;
using DngSharp.Dng.Sdk.IO;
using DngSharp.Dng.Sdk.Pipeline;
using DngSharp.Dng.Sdk.Render;
using DngSharp.Dng.Sdk.Tests.TestImages;
using Xunit;

namespace DngSharp.Dng.Sdk.Tests.Render;

/// <summary>
/// Auto-fit (compare tool T2): the profile is adjusted until its render matches a reference image.
/// A reference rendered from a known perturbed profile must be recovered.
/// </summary>
public class ProfileFitTests
{
    private static PreparedNegative Prepare(byte[] dng)
    {
        var path = Path.Combine(Path.GetTempPath(), $"fit_{Guid.NewGuid():N}.dng");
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
    public void Fit_recovers_a_known_exposure_offset()
    {
        var prepared = Prepare(SyntheticDngBuilder.BuildGradientLeftToRightDng(64, 64));

        // The reference is the render of a profile with a known exposure offset of +0.5 stops.
        var perturbed = new ProfileEdits(ExposureOffset: 0.5).Apply(prepared.Profile!);
        var reference = DngRenderer.RenderRgb8(prepared, new RenderSettings(ProfileOverride: perturbed));

        double fitted = ProfileFit.FitExposureOffset(prepared, reference);

        Assert.InRange(fitted, 0.48, 0.52);
        var fittedRender = DngRenderer.RenderRgb8(prepared,
            new RenderSettings(ProfileOverride: new ProfileEdits(fitted).Apply(prepared.Profile!)));
        Assert.True(ProfileFit.MeanDeltaE(fittedRender, reference) < 1.0);
    }

    [Fact]
    public void Mean_delta_e_is_zero_for_identical_images()
    {
        var rgb = new byte[] { 10, 20, 30, 200, 100, 50 };

        Assert.Equal(0.0, ProfileFit.MeanDeltaE(rgb, rgb), 9);
    }
}
