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
/// Out-of-gamut render: the synthetic 64x64 DNG from <c>SyntheticImageGenerator --golden-outofgamut</c>
/// (saturated red ramp, fixed green and blue) against native <c>dng_validate -tif</c>. The render
/// clips camera values and pins ProPhoto before the output matrix; native's result decides the
/// measured error. Skips when the native render is absent.
/// </summary>
public class GoldenOutOfGamutTests(ITestOutputHelper output)
{
    private static readonly string RepoRoot = Path.GetFullPath(Path.Combine(
        AppContext.BaseDirectory, "..", "..", "..", "..", ".."));

    private static readonly string Dir = Path.Combine(RepoRoot, "tests", "golden", "19_synthetic_outofgamut_red");

    [Fact]
    public void Out_of_gamut_render_matches_native()
    {
        var golden = Path.Combine(Dir, "rendered.tif");
        var source = Path.Combine(Dir, "sample.dng");
        if (!File.Exists(golden) || !File.Exists(source))
        {
            var why = "run SyntheticImageGenerator --golden-outofgamut and dng_validate -tif to create the golden";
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
        var sorted = de.OrderBy(v => v).ToArray();
        double p99 = sorted[(int)System.Math.Ceiling(sorted.Length * 0.99) - 1];

        // Band near the saturating edge (the last 8 columns).
        double bandMean = 0;
        int bandCount = 0;
        for (int y = 0; y < h; y++)
            for (int x = w - 8; x < w; x++)
            {
                bandMean += de[y * w + x];
                bandCount++;
            }
        bandMean /= bandCount;

        output.WriteLine($"19_synthetic_outofgamut_red: {w}x{h}  mean dE {mean:F3}  p99 {p99:F3}  max {max:F3}  edge-band mean {bandMean:F3}");

        // Measured 2026-12-18: mean 0.009, p99 0.247, max 0.247, edge band 0.031. Pinned with margin
        // as a regression guard; a clip or pin change that moves these fails here.
        Assert.True(mean <= 0.05, $"mean dE {mean:F3} exceeds 0.05");
        Assert.True(p99 <= 0.5, $"p99 dE {p99:F3} exceeds 0.5");
        Assert.True(bandMean <= 0.1, $"edge-band mean dE {bandMean:F3} exceeds 0.1");
    }
}
