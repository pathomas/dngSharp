using DngSharp.Dng.Sdk.Codecs;
using DngSharp.Dng.Sdk.Color;
using DngSharp.Dng.Sdk.Container;
using DngSharp.Dng.Sdk.IO;
using DngSharp.Dng.Sdk.Render;
using Xunit;
using Xunit.Abstractions;

namespace DngSharp.Dng.Sdk.Tests.Golden;

/// <summary>
/// White-balance gains written by <see cref="DngSharp.Dng.Sdk.Writer.DngCopier"/>: native <c>dng_validate -tif</c> of the copy
/// (from <c>SyntheticImageGenerator --golden-copier-gains</c>: sample 04 with gains 1.1, 1, 0.95) against the
/// managed render of sample 04 with the same gains applied in memory by <see cref="ProfileEdits.ApplyGains"/>.
/// Passing means a DNG written from the compare tool's white balance renders in native as it does in the tool.
/// Skips when the native render or the sample is absent.
/// </summary>
public class GoldenCopierGainTests(ITestOutputHelper output)
{
    private static readonly string RepoRoot = Path.GetFullPath(Path.Combine(
        AppContext.BaseDirectory, "..", "..", "..", "..", ".."));

    private static readonly string Dir = Path.Combine(RepoRoot, "tests", "golden", "20_copier_gains");
    private static readonly string Source = Path.Combine(RepoRoot, "dng_sdk_1_7_1", "sample_files", "04_PGTM2_per_profile.dng");

    [Fact]
    public void Native_render_of_a_gain_copy_matches_the_managed_gain_render()
    {
        var golden = Path.Combine(Dir, "rendered.tif");
        if (!File.Exists(golden) || !File.Exists(Source))
        {
            var why = "run SyntheticImageGenerator --golden-copier-gains and dng_validate -tif to create the golden";
            if (Environment.GetEnvironmentVariable("DNG_GOLDEN_REQUIRED") == "1")
                Assert.Fail($"golden required but not checked ({why}).");
            output.WriteLine($"skipped: {why}");
            return;
        }

        // The captured native render is only evidence for the copier as it is now if the copier still writes the
        // same file: copy sample 04 again in memory and require it to equal the captured copy byte for byte.
        // On a mismatch the white-balance tags are compared first, for a readable message.
        var captured = File.ReadAllBytes(Path.Combine(Dir, "sample.dng"));
        var now = CopyNow();
        Assert.Equal(WhiteBalanceTags(captured), WhiteBalanceTags(now));
        Assert.True(captured.AsSpan().SequenceEqual(now),
            "the copier no longer writes the captured sample.dng; regenerate it and the native render (--golden-copier-gains)");

        var native = GoldenTiffReader.ReadRawDouble(golden, out uint nw, out uint nh, out uint nplanes);

        using var stream = DngFileStream.OpenRead(Source);
        var container = DngContainer.Parse(stream);
        var registry = new CodecRegistry();
        registry.Register(new UncompressedDecoder());
        registry.Register(new DeflateDecoder());
        var prepared = DngRenderer.Prepare(stream, container, registry);
        var edits = new ProfileEdits(RedGain: 1.1, BlueGain: 0.95);
        var managed = DngRenderer.RenderRgb8(edits.ApplyGains(prepared), new RenderSettings());
        var plain = DngRenderer.RenderRgb8(prepared, new RenderSettings());

        int w = (int)prepared.Stage3.Bounds.W, h = (int)prepared.Stage3.Bounds.H;
        Assert.Equal((int)nw, w);
        Assert.Equal((int)nh, h);
        Assert.Equal(3u, nplanes);

        var de = new double[w * h];
        var dePlain = new double[w * h];
        for (int i = 0; i < w * h; i++)
        {
            int m = i * 3;
            var b = CieLab.FromSrgb8((byte)native[m], (byte)native[m + 1], (byte)native[m + 2]);
            de[i] = CieLab.DeltaE2000(CieLab.FromSrgb8(managed[m], managed[m + 1], managed[m + 2]), b);
            dePlain[i] = CieLab.DeltaE2000(CieLab.FromSrgb8(plain[m], plain[m + 1], plain[m + 2]), b);
        }

        double mean = de.Average(), max = de.Max();
        var sorted = de.OrderBy(v => v).ToArray();
        double p99 = sorted[(int)System.Math.Ceiling(sorted.Length * 0.99) - 1];
        double meanPlain = dePlain.Average();
        output.WriteLine($"20_copier_gains: {w}x{h}  mean dE {mean:F3}  p99 {p99:F3}  max {max:F3}  (without the gains: mean {meanPlain:F3})");

        // Measured 2026-12-19: mean 0.003, p99 0.000, max 1.102. Pinned with margin, well below the general golden
        // thresholds (1.0 / 3.0): sample 04's exposure factor m is 1/0.95, and losing it (about 0.07 stops) must fail
        // here. The plain render must be clearly further away, or the gains are not being tested.
        Assert.True(mean <= 0.1, $"mean dE {mean:F3} exceeds 0.1");
        Assert.True(p99 <= 0.5, $"p99 dE {p99:F3} exceeds 0.5");
        Assert.True(meanPlain > 5 * mean + 0.5, $"without the gains mean dE {meanPlain:F3} is too close to {mean:F3}");
    }

    private static byte[] CopyNow()
    {
        using var src = DngFileStream.OpenRead(Source);
        var container = DngContainer.Parse(src);
        var memory = new MemoryStream();
        using (var dest = new DngStream(memory, container.Header.BigEndian, leaveOpen: true))
            DngSharp.Dng.Sdk.Writer.DngCopier.Copy(src, container, dest, replaceProfile: null,
                cameraGains: DngSharp.Dng.Sdk.Math.DngVector.Of(1.1, 1.0, 0.95));
        return memory.ToArray();
    }

    /// <summary>The raw bytes of IFD 0's AnalogBalance and AsShotNeutral, as written.</summary>
    private static string WhiteBalanceTags(byte[] file)
    {
        using var stream = DngMemoryStream.Wrap(file);
        var container = DngContainer.Parse(stream);
        var parts = new List<string>();
        foreach (var tag in new[] { DngSharp.Dng.Sdk.Tiff.DngTagCode.AnalogBalance, DngSharp.Dng.Sdk.Tiff.DngTagCode.AsShotNeutral })
        {
            var e = container.TopLevelIfds[0].Find(tag);
            parts.Add(e is null ? $"{tag}: none"
                : $"{tag}: {e.Type} {Convert.ToHexString(DngSharp.Dng.Sdk.Imaging.Profile.CameraProfileReader.ReadTagBytes(stream, e).Span)}");
        }
        return string.Join("; ", parts);
    }
}
