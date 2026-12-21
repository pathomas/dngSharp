using DngSharp.Dng.Sdk.Codecs;
using DngSharp.Dng.Sdk.Container;
using DngSharp.Dng.Sdk.IO;
using DngSharp.Dng.Sdk.Imaging.Profile;
using DngSharp.Dng.Sdk.Pipeline;
using DngSharp.Dng.Sdk.Render;
using DngSharp.Dng.Sdk.Tests.TestImages;
using Xunit;

namespace DngSharp.Dng.Sdk.Tests.Render;

/// <summary>
/// Compare tool T4: a tuned profile saved as a .dcp and loaded again must render exactly as the tuned
/// profile did. Write, read, render: the plan's round-trip check.
/// </summary>
public class ProfileDcpRoundTripRenderTests
{
    private static PreparedNegative Prepare(byte[] dng)
    {
        var path = Path.Combine(Path.GetTempPath(), $"rt_{Guid.NewGuid():N}.dng");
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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Tuned_profile_round_trips_through_a_dcp_with_the_same_render(bool bigEndian)
    {
        var prepared = Prepare(SyntheticDngBuilder.BuildGradientLeftToRightDng(64, 64));
        var tuned = new ProfileEdits(ExposureOffset: 0.75).Apply(prepared.Profile!);
        var expected = DngRenderer.RenderRgb8(prepared, new RenderSettings(ProfileOverride: tuned));

        var memory = new MemoryStream();
        using (var ds = new DngStream(memory, bigEndian, leaveOpen: true))
            DcpProfileWriter.Write(ds, tuned, bigEndian);
        var loaded = DcpProfileReader.Read(DngMemoryStream.Wrap(memory.ToArray()));
        var actual = DngRenderer.RenderRgb8(prepared, new RenderSettings(ProfileOverride: loaded));

        Assert.Equal(expected, actual);
    }
}
