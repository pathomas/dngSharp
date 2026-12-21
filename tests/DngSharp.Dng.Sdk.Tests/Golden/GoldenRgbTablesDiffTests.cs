using DngSharp.Dng.Sdk.Codecs;
using DngSharp.Dng.Sdk.Color;
using DngSharp.Dng.Sdk.Container;
using DngSharp.Dng.Sdk.IO;
using DngSharp.Dng.Sdk.Pipeline;
using DngSharp.Dng.Sdk.Render;
using Xunit;
using Xunit.Abstractions;

namespace DngSharp.Dng.Sdk.Tests.Golden;

/// <summary>
/// Masked RGB tables against native <c>dng_validate -tif</c> on the synthetic fixtures from
/// <c>SyntheticImageGenerator --golden-rgbtables</c>: 16 (background only), 17 (weighted sum), 18 (sequential),
/// 22 (as 18, half-resolution ramp masks) and 23 (as 18, 170x170 masks with hard edges). Each is a 256x256 DNG 1.6
/// with RGBTables. 22 and 23 check the mask resample (measured 2026-12-19, max dE for 22 / 23): kernel constant
/// -0.5 instead of -0.75: 6.1 / 4.6; bilinear kernel: 8.5 / 17.6; half-pixel phase error: 12.8 / 62.9; zeros instead
/// of edge repeat: 53.2 / 42.5. Each is caught by the 2.0 max limit on both fixtures; none by the 0.5 mean limit.
/// Native itself reaches max 1.06 / 1.23. Skips when the native render is absent, and fails when
/// <c>DNG_GOLDEN_REQUIRED=1</c>.
/// </summary>
public class GoldenRgbTablesDiffTests(ITestOutputHelper output)
{
    private static readonly string RepoRoot = Path.GetFullPath(Path.Combine(
        AppContext.BaseDirectory, "..", "..", "..", "..", ".."));

    public static TheoryData<string> Folders() =>
    [
        "16_synthetic_rgbtables_background",
        "17_synthetic_rgbtables_weighted",
        "18_synthetic_rgbtables_sequential",
        "22_synthetic_rgbtables_halfmask",
        "23_synthetic_rgbtables_oddmask",
    ];

    [Theory]
    [MemberData(nameof(Folders))]
    public void Managed_render_matches_native(string folder)
    {
        var dir = Path.Combine(RepoRoot, "tests", "golden", folder);
        var golden = Path.Combine(dir, "rendered.tif");
        var source = Path.Combine(dir, "sample.dng");
        if (!File.Exists(golden) || !File.Exists(source))
        {
            var why = "run SyntheticImageGenerator --golden-rgbtables and dng_validate -tif to create the golden";
            if (Environment.GetEnvironmentVariable("DNG_GOLDEN_REQUIRED") == "1")
                Assert.Fail($"golden required but not checked ({why}).");
            output.WriteLine($"skipped: {why}");
            return;
        }

        var native = GoldenTiffReader.ReadRawDouble(golden, out uint nw, out uint nh, out uint nplanes);

        using var stream = DngFileStream.OpenRead(source);
        var container = DngContainer.Parse(stream);
        var registry = new CodecRegistry();
        registry.Register(new UncompressedDecoder());
        var prepared = DngRenderer.Prepare(stream, container, registry);
        var managed = DngRenderer.RenderRgb8(prepared, new RenderSettings());

        int w = (int)prepared.Stage3.Bounds.W, h = (int)prepared.Stage3.Bounds.H;
        Assert.Equal((int)nw, w);
        Assert.Equal((int)nh, h);
        Assert.Equal(3u, nplanes);

        var de = new double[w * h];
        for (int i = 0; i < w * h; i++)
        {
            int m = i * 3;
            var a = CieLab.FromSrgb8(managed[m], managed[m + 1], managed[m + 2]);
            var b = CieLab.FromSrgb8((byte)native[m], (byte)native[m + 1], (byte)native[m + 2]);
            de[i] = CieLab.DeltaE2000(a, b);
        }

        double mean = de.Average();
        double max = de.Max();
        output.WriteLine($"{folder}: {w}x{h}  mean dE {mean:F3}  max {max:F3}  masks {prepared.SemanticMasks.Count}  warning {prepared.SemanticMaskWarning ?? "none"}");

        Assert.True(mean <= 0.5, $"mean dE {mean:F3} exceeds 0.5");
        Assert.True(max <= 2.0, $"max dE {max:F3} exceeds 2.0");

        // Guard: the tables must change the render. Without them the render must be clearly different
        // from native, or the thresholds above would pass for a render that ignores the tables.
        var tables = prepared.Profile!.RgbTables;
        byte[] without;
        try
        {
            prepared.Profile.RgbTables = null;
            without = DngRenderer.RenderRgb8(prepared, new RenderSettings());
        }
        finally
        {
            prepared.Profile.RgbTables = tables;
        }
        double withoutMean = 0;
        for (int i = 0; i < w * h; i++)
        {
            int m = i * 3;
            var a = CieLab.FromSrgb8(without[m], without[m + 1], without[m + 2]);
            var b = CieLab.FromSrgb8((byte)native[m], (byte)native[m + 1], (byte)native[m + 2]);
            withoutMean += CieLab.DeltaE2000(a, b);
        }
        withoutMean /= w * h;
        output.WriteLine($"  without the tables: mean dE {withoutMean:F3} to native");
        Assert.True(withoutMean > 5.0, $"tables do not change the render enough (without them mean dE {withoutMean:F3})");
    }
}
