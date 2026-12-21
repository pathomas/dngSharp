using DngSharp.Dng.Sdk.Tests.Golden;
using Xunit;

namespace DngSharp.Dng.Sdk.Tests.Golden;

/// <summary>
/// Discovery rule for <see cref="GoldenRenderedDiffTests"/>: a sample is listed only when its golden
/// and its source DNG are both present, unless DNG_GOLDEN_REQUIRED=1. An unlisted sample is not run,
/// so a clean checkout reports fewer cases instead of reporting missing goldens as Passed.
/// </summary>
public class GoldenSampleListTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "dng-golden-list-" + Guid.NewGuid().ToString("N"));

    public GoldenSampleListTests()
    {
        // sampleA: golden and source present.
        Touch("tests/golden/sampleA/rendered.tif");
        Touch("dng_sdk_1_7_1/sample_files/sampleA.dng");
        // sampleB: golden present, source missing.
        Touch("tests/golden/sampleB/rendered.tif");
        // sampleC: golden folder present without rendered.tif; source present.
        Directory.CreateDirectory(Path.Combine(_root, "tests", "golden", "sampleC"));
        Touch("dng_sdk_1_7_1/sample_files/sampleC.dng");
        // sampleD: generated fixture; source lives in its golden folder.
        Touch("tests/golden/sampleD/rendered.tif");
        Touch("tests/golden/sampleD/sample.dng");
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
        GC.SuppressFinalize(this);
    }

    private void Touch(string relative)
    {
        var path = Path.Combine(_root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "x");
    }

    private static readonly string[] CompleteOnly = ["sampleA", "sampleD"];
    private static readonly string[] AllFolders = ["sampleA", "sampleB", "sampleC", "sampleD"];

    [Fact]
    public void Without_required_only_complete_samples_are_listed()
    {
        var listed = GoldenRenderedDiffTests.ListSamples(_root, required: false);
        Assert.Equal(CompleteOnly, listed);
    }

    [Fact]
    public void With_required_every_folder_is_listed_so_missing_goldens_fail()
    {
        var listed = GoldenRenderedDiffTests.ListSamples(_root, required: true);
        Assert.Equal(AllFolders, listed);
    }

    [Fact]
    public void Missing_golden_directory_lists_nothing()
    {
        var empty = Path.Combine(Path.GetTempPath(), "dng-golden-empty-" + Guid.NewGuid().ToString("N"));
        Assert.Empty(GoldenRenderedDiffTests.ListSamples(empty, required: false));
    }
}
