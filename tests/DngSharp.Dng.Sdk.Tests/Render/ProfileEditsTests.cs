using DngSharp.Dng.Sdk.Codecs;
using DngSharp.Dng.Sdk.Container;
using DngSharp.Dng.Sdk.IO;
using DngSharp.Dng.Sdk.Pipeline;
using DngSharp.Dng.Sdk.Render;
using DngSharp.Dng.Sdk.Tests.TestImages;
using Xunit;

namespace DngSharp.Dng.Sdk.Tests.Render;

/// <summary>
/// <see cref="ProfileEdits"/> is a list of adjustments applied to a copy of a profile before a render
/// (the compare tool's model). An empty list must reproduce the original render exactly.
/// </summary>
public class ProfileEditsTests
{
    private static PreparedNegative Prepare(byte[] dng)
    {
        var path = Path.Combine(Path.GetTempPath(), $"edits_{Guid.NewGuid():N}.dng");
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

    private static byte[] Gradient() => SyntheticDngBuilder.BuildGradientLeftToRightDng(64, 64);

    [Fact]
    public void Empty_edits_reproduce_the_original_render_exactly()
    {
        var prepared = Prepare(Gradient());
        var original = DngRenderer.RenderRgb8(prepared, new RenderSettings());

        var edited = new ProfileEdits().Apply(prepared.Profile!);
        var viaEdits = DngRenderer.RenderRgb8(prepared, new RenderSettings(ProfileOverride: edited));

        Assert.Equal(original, viaEdits);
    }

    [Fact]
    public void Exposure_offset_changes_the_render()
    {
        var prepared = Prepare(Gradient());
        var original = DngRenderer.RenderRgb8(prepared, new RenderSettings());

        var brighter = new ProfileEdits(ExposureOffset: 1.0).Apply(prepared.Profile!);
        var changed = DngRenderer.RenderRgb8(prepared, new RenderSettings(ProfileOverride: brighter));

        Assert.NotEqual(original, changed);
    }

    [Fact]
    public void Apply_leaves_the_source_profile_unchanged()
    {
        var prepared = Prepare(Gradient());
        var source = prepared.Profile!;
        double before = source.BaselineExposureOffset;

        _ = new ProfileEdits(ExposureOffset: 1.5).Apply(source);

        Assert.Equal(before, source.BaselineExposureOffset);
    }
}
