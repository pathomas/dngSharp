using DngSharp.Dng.Sdk.Codecs;
using DngSharp.Dng.Sdk.Container;
using DngSharp.Dng.Sdk.IO;
using DngSharp.Dng.Sdk.Imaging.Profile;
using DngSharp.Dng.Sdk.Pipeline;
using DngSharp.Dng.Sdk.Render;

namespace DngSharp.Dng.Sdk.Tests.Imaging.Profile;

public class SampleGainMapTests
{
    private static readonly string RepoRoot = Path.GetFullPath(Path.Combine(
        AppContext.BaseDirectory, "..", "..", "..", "..", ".."));

    [Theory]
    [InlineData("05_PGTM2_unsigned8", 0)]
    [InlineData("06_PGTM2_unsigned16", 1)]
    [InlineData("07_PGTM2_float16", 2)]
    [InlineData("08_PGTM2_float32", 3)]
    public void Sample_gain_map_is_read_with_its_data_type(string stem, int dataType)
    {
        var path = Path.Combine(RepoRoot, "dng_sdk_1_7_1", "sample_files", stem + ".dng");
        if (!File.Exists(path)) return;

        using var stream = DngFileStream.OpenRead(path);
        var container = DngContainer.Parse(stream);
        var registry = new CodecRegistry();
        registry.Register(new DngSharp.Dng.Sdk.Codecs.UncompressedDecoder());
        var prepared = DngRenderer.Prepare(stream, container, registry);

        var map = prepared.Profile?.GainMap;
        Assert.NotNull(map);
        Assert.Equal((uint)dataType, (uint)map!.DataType);
        // Samples 05-07 carry ProfileGainTableMap2 in IFD 0; 08 uses the legacy tag in the raw IFD.
        var expected = stem.StartsWith("08_") ? GainTableSource.RawIfdLegacy : GainTableSource.Ifd0;
        Assert.Equal(expected, prepared.Profile!.GainTableSource);
    }
}
