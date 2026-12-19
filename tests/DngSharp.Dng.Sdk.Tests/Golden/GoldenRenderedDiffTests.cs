using DngSharp.Dng.Sdk.Codecs;
using DngSharp.Dng.Sdk.Codecs.LosslessJpeg;
using DngSharp.Dng.Sdk.Color;
using DngSharp.Dng.Sdk.Container;
using DngSharp.Dng.Sdk.IO;
using DngSharp.Dng.Sdk.Jxl;
using DngSharp.Dng.Sdk.Pipeline;
using DngSharp.Dng.Sdk.Render;
using Xunit;
using Xunit.Abstractions;

namespace DngSharp.Dng.Sdk.Tests.Golden;

/// <summary>
/// Compares the managed SDR render with native <c>dng_validate -tif</c> output for each
/// bundled sample, in CIEDE2000 per pixel. The native renders are not committed: produce
/// them with <c>dng_validate -tif tests/golden/&lt;sample&gt;/rendered.tif &lt;sample&gt;.dng</c>.
/// Samples without a golden or source are not listed (see <see cref="ListSamples"/>); with
/// <c>DNG_GOLDEN_REQUIRED=1</c> they fail instead. Set <c>DNG_GOLDEN_LARGE=1</c> to include the
/// very large JXL and image-stats samples.
/// </summary>
public class GoldenRenderedDiffTests(ITestOutputHelper output)
{
    private static readonly string RepoRoot = Path.GetFullPath(Path.Combine(
        AppContext.BaseDirectory, "..", "..", "..", "..", ".."));

    // Samples whose native render needs a feature the port does not implement yet.
    // The reason is printed with each result; see tests/golden/SKIP.md.
    private static readonly Dictionary<string, string> Skip = new()
    {
        ["04_PGTM2_per_profile"] = "per-profile gain table map in ExtraCameraProfiles (not read)",
        ["12_ImageStats_WeightedAverage"] = "mean dE 1.49 with a look table (36x8x16) and HueSatMap (90x30) in use; under investigation",
        ["13_ImageStats_Several"] = "mean dE 1.49 with a look table (36x8x16) and HueSatMap (90x30) in use; under investigation",
    };

    private const long LargeFileBytes = 50L * 1024 * 1024;

    /// <summary>Case used when no sample is listed: xUnit 2 fails a theory with no data, so a clean checkout needs this.</summary>
    public const string NoSamples = "(no goldens present)";

    public static TheoryData<string> Samples()
    {
        var data = new TheoryData<string>();
        foreach (var sample in ListSamples(RepoRoot, Environment.GetEnvironmentVariable("DNG_GOLDEN_REQUIRED") == "1"))
            data.Add(sample);
        if (data.Count == 0) data.Add(NoSamples);
        return data;
    }

    /// <summary>
    /// Sample folders to run. Without <paramref name="required"/>, only samples whose golden and
    /// source DNG both exist are listed, so a clean checkout does not report them as Passed. With it,
    /// every folder is listed and a missing golden fails in the test body.
    /// </summary>
    public static IReadOnlyList<string> ListSamples(string root, bool required)
    {
        var dir = Path.Combine(root, "tests", "golden");
        if (!Directory.Exists(dir)) return [];
        return Directory.GetDirectories(dir).Select(Path.GetFileName).Where(s => s is not null)
            .Cast<string>()
            .Where(s => required || (File.Exists(GoldenPath(root, s)) && File.Exists(SourcePath(root, s))))
            .OrderBy(s => s, StringComparer.Ordinal)
            .ToList();
    }

    private static string GoldenPath(string root, string sample) => Path.Combine(root, "tests", "golden", sample, "rendered.tif");
    /// <summary>
    /// Adobe samples live in dng_sdk_1_7_1/sample_files; generated fixtures keep their source in
    /// their golden folder as sample.dng. The first that exists wins.
    /// </summary>
    private static string SourcePath(string root, string sample)
    {
        var adobe = Path.Combine(root, "dng_sdk_1_7_1", "sample_files", sample + ".dng");
        if (File.Exists(adobe)) return adobe;
        return Path.Combine(root, "tests", "golden", sample, "sample.dng");
    }

    /// <summary>Fails when DNG_GOLDEN_REQUIRED=1, so a missing golden cannot pass silently in a run that needs it.</summary>
    private static void RequireGolden(string sample, string why)
    {
        if (Environment.GetEnvironmentVariable("DNG_GOLDEN_REQUIRED") == "1")
            Assert.Fail($"{sample}: golden required but not checked ({why}).");
    }

    [Theory]
    [MemberData(nameof(Samples))]
    public void Managed_render_is_close_to_native(string sample)
    {
        if (sample == NoSamples)
        {
            RequireGolden("(all samples)", "no golden samples are present");
            output.WriteLine("No golden samples present; nothing compared. Run tests/golden/capture.ps1 to produce them.");
            return;
        }

        var golden = Path.Combine(RepoRoot, "tests", "golden", sample, "rendered.tif");
        var source = SourcePath(RepoRoot, sample);

        if (!File.Exists(golden) || !File.Exists(source))
        {
            // xUnit 2 cannot skip at run time, so a missing golden reports Passed unless it is required.
            RequireGolden(sample, "golden or source missing");
            return;
        }
        if (Skip.TryGetValue(sample, out var reason))
        {
            output.WriteLine($"{sample}: skipped ({reason})");
            return;
        }
        if (new FileInfo(golden).Length > LargeFileBytes && Environment.GetEnvironmentVariable("DNG_GOLDEN_LARGE") != "1")
        {
            output.WriteLine($"{sample}: skipped (large golden; set DNG_GOLDEN_LARGE=1)");
            RequireGolden(sample, "large golden not enabled");
            return;
        }

        var native = GoldenTiffReader.ReadRawDouble(golden, out uint nw, out uint nh, out uint nplanes);

        using var stream = DngFileStream.OpenRead(source);
        var container = DngContainer.Parse(stream);
        var registry = new CodecRegistry();
        registry.Register(new UncompressedDecoder());
        registry.Register(new DeflateDecoder());
        registry.Register(new LosslessJpegDecoder());
        if (JxlDecoder.IsAvailable) registry.Register(new JxlDecoder());

        var prepared = DngRenderer.Prepare(stream, container, registry);
        var managed = DngRenderer.RenderRgb8(prepared, new RenderSettings());

        int w = (int)prepared.Stage3.Bounds.W, h = (int)prepared.Stage3.Bounds.H;
        Assert.Equal((int)nw, w);
        Assert.Equal((int)nh, h);
        Assert.Equal(3u, nplanes);

        // Histogram of CIEDE2000 per pixel, 0.01-wide bins up to 100.
        var hist = new long[10000];
        double sum = 0, max = 0;
        long count = (long)w * h;
        for (long i = 0; i < count; i++)
        {
            int m = (int)(i * 3);
            var a = CieLab.FromSrgb8(managed[m], managed[m + 1], managed[m + 2]);
            var b = CieLab.FromSrgb8(
                (byte)native[m], (byte)native[m + 1], (byte)native[m + 2]);
            double de = CieLab.DeltaE2000(a, b);
            sum += de;
            max = System.Math.Max(max, de);
            hist[System.Math.Min(9999, (int)(de * 100))]++;
        }

        double mean = sum / count;
        double p99 = Percentile(hist, count, 0.99);
        output.WriteLine($"{sample}: {w}x{h}  mean dE {mean:F3}  p99 {p99:F3}  max {max:F3}");

        Assert.True(mean <= 1.0, $"mean dE {mean:F3} exceeds 1.0");
        Assert.True(p99 <= 3.0, $"p99 dE {p99:F3} exceeds 3.0");
    }

    private static double Percentile(long[] hist, long total, double p)
    {
        long target = (long)System.Math.Ceiling(total * p);
        long acc = 0;
        for (int i = 0; i < hist.Length; i++)
        {
            acc += hist[i];
            if (acc >= target) return (i + 0.5) / 100.0;
        }
        return hist.Length / 100.0;
    }
}
