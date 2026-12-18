using DngSharp.Dng.Sdk.Codecs;
using DngSharp.Dng.Sdk.Container;
using DngSharp.Dng.Sdk.IO;
using DngSharp.Dng.Sdk.Render;
using SkiaSharp;

namespace DngSharp.Dng.Sdk.Tests.TestImages;

/// <summary>
/// End-to-end regression tests built on <see cref="SyntheticDngBuilder"/>'s
/// analytically-known gradient fixture. These exercise the exact same code
/// path (<c>Cli.Run</c> → <c>DngContainer.Parse</c> → <c>StripReader</c> →
/// <c>Stage2Builder</c>/<c>Stage3Builder</c> → <c>Stage3Renderer</c> →
/// <c>HdrToneMapper</c> → JPEG encode) that a real <c>-jpeg</c> invocation
/// uses, so they catch the class of bug found in the "DNG left-edge render
/// divergence" investigation: crop/opcode omissions, tile/strip decode
/// duplicate-column bugs, and tone-curve fidelity gaps.
///
/// <para>Fixture DNGs are also written to <c>tests/testdata/synthetic/</c>
/// (alongside a plain baseline TIFF for eyeballing in any image viewer) so
/// they can be rendered through the native reference <c>dng_validate.exe</c>
/// for manual or scripted comparison — see
/// <c>dng_sdk_1_7_1/dng_sdk/targets/win/release64_x64/dng_validate.exe</c>.</para>
/// </summary>
public class GradientDngTests
{
    private const int Width = 6000;
    private const int Height = 4000;

    private static readonly string TestDataDir = Path.GetFullPath(Path.Combine(
        AppContext.BaseDirectory, "..", "..", "..", "..", "..",
        "tests", "testdata", "synthetic"));

    /// <summary>
    /// Writes the gradient fixture (DNG + companion plain TIFF) to
    /// <c>tests/testdata/synthetic/</c> so it's available on disk for manual
    /// inspection or native-tool comparison. Regenerates on every run (cheap
    /// relative to the render tests below) so the fixture always matches the
    /// current builder.
    /// </summary>
    [Fact]
    public void Gradient_fixture_is_written_to_testdata_synthetic()
    {
        Directory.CreateDirectory(TestDataDir);

        var dngBytes = SyntheticDngBuilder.BuildGradientLeftToRightDng(Width, Height);
        var dngPath = Path.Combine(TestDataDir, "gradient_lr_6000x4000.dng");
        File.WriteAllBytes(dngPath, dngBytes);

        Assert.True(File.Exists(dngPath));
        Assert.True(new FileInfo(dngPath).Length > 1000);

        // Companion plain (non-DNG) baseline TIFF with identical pixel data,
        // for feeding through an external TIFF-to-DNG converter and
        // comparing the resulting DNG's render against this one.
        var tiffBytes = SyntheticTiffBuilder.BuildGradientLeftToRightTiff(Width, Height);
        var tiffPath = Path.Combine(TestDataDir, "gradient_lr_6000x4000.tiff");
        File.WriteAllBytes(tiffPath, tiffBytes);

        Assert.True(File.Exists(tiffPath));
        Assert.True(new FileInfo(tiffPath).Length > 1000);
    }

    [Fact]
    public void Gradient_renders_with_monotonic_non_decreasing_brightness()
    {
        var dngBytes = SyntheticDngBuilder.BuildGradientLeftToRightDng(Width, Height);
        var dngPath = Path.Combine(Path.GetTempPath(), $"dng_gradient_{Guid.NewGuid():N}.dng");
        var jpegPath = Path.Combine(Path.GetTempPath(), $"dng_gradient_{Guid.NewGuid():N}.jpg");
        try
        {
            File.WriteAllBytes(dngPath, dngBytes);

            int exitCode = Cli.Run(["-jpeg", jpegPath, dngPath]);
            Assert.Equal(0, exitCode);
            Assert.True(File.Exists(jpegPath));

            using var bitmap = SKBitmap.Decode(File.ReadAllBytes(jpegPath));
            Assert.NotNull(bitmap);
            Assert.Equal(Width, bitmap.Width);
            Assert.Equal(Height, bitmap.Height);

            // Sample every 20th column's mean brightness at a fixed row (mid-height).
            const int sampleStep = 20;
            int row = Height / 2;
            var means = new List<double>();
            for (int col = 0; col < Width; col += sampleStep)
            {
                var px = bitmap.GetPixel(col, row);
                means.Add((px.Red + px.Green + px.Blue) / 3.0);
            }

            // Left edge should render dark, right edge near-white — the
            // gradient spans the tone curve's full input range. (The current
            // default SCurve fallback has a small shadow lift, ~47/255 — see
            // the 'acr3-default-tone-curve' todo for why native lifts this
            // much higher; 60 leaves headroom for that lift without masking
            // a genuine "left edge renders mid-gray or brighter" regression.)
            Assert.True(means[0] < 60,
                $"Leftmost column should render dark; got {means[0]}");
            Assert.True(means[^1] > 220,
                $"Rightmost column should render near-white; got {means[^1]}");

            // Global monotonicity (allow a tiny tolerance for JPEG quantization
            // noise): brightness must never decrease by more than a couple of
            // levels moving left→right. A real reversal indicates a crop,
            // opcode, or tile/strip decode bug reordering columns.
            const double tolerance = 3.0;
            for (int i = 1; i < means.Count; i++)
            {
                Assert.True(means[i] >= means[i - 1] - tolerance,
                    $"Brightness decreased moving left→right at sample {i} " +
                    $"(col {i * sampleStep}): {means[i - 1]} -> {means[i]}. " +
                    "This is the signature of the left-edge streak bug " +
                    "(see 'DNG left-edge render divergence' investigation).");
            }

            // No anomalous "stuck" flat run away from the clipped ends. Near
            // column 0 and column (Width-1) a flat run is *expected* (the
            // default tone curve clips shadows/highlights), and short flat
            // runs can also occur mid-ramp wherever the curve's local slope
            // compresses several adjacent raw values into the same 8-bit
            // JPEG level (normal quantization, not a bug). A *long* flat run
            // mid-ramp, however, is the exact signature of the tile/strip
            // duplicate-column decode bug this fixture guards against (the
            // original bug held ~90 of 400 columns in a JXL tile column
            // near-flat — about 22% of a tile's width).
            int midLo = (int)(0.1 * (means.Count - 1));
            int midHi = (int)(0.9 * (means.Count - 1));
            const int maxFlatRun = 20; // samples (= 400 columns at sampleStep=20)
            int flatRun = 0;
            for (int i = midLo + 1; i <= midHi; i++)
            {
                if (System.Math.Abs(means[i] - means[i - 1]) < 0.5)
                {
                    flatRun++;
                    Assert.True(flatRun <= maxFlatRun,
                        $"Found a {flatRun}-sample flat/duplicate run around sample {i} " +
                        $"(col {i * sampleStep}), well outside the expected clipped " +
                        "shadow/highlight regions near the image edges. This is the " +
                        "signature of a tile/strip decode bug duplicating a column " +
                        "across many output columns.");
                }
                else
                {
                    flatRun = 0;
                }
            }
        }
        finally
        {
            if (File.Exists(dngPath)) File.Delete(dngPath);
            if (File.Exists(jpegPath)) File.Delete(jpegPath);
        }
    }

    /// <summary>
    /// Pins the left-edge tone against native <c>dng_validate</c>. Native renders
    /// the 64×64 gradient (raw ramp 0→65535 across the width) with the ACR3
    /// default curve and shadow ramp, mapping column 0 to black. Measured with
    /// the bundled <c>dng_validate.exe</c> on this fixture; the rendered values
    /// at the sampled columns were (0, 27, 55, 93, 145, 197, 237, 255) for the
    /// red channel. The port's remaining offset is a colour cast (about +5 on
    /// red, −5 on blue) from the white-balance path, tracked separately.
    /// </summary>
    [Fact]
    public void Gradient_left_edge_matches_native_tone()
    {
        var dng = SyntheticDngBuilder.BuildGradientLeftToRightDng(64, 64);
        using var stream = DngMemoryStream.Wrap(dng);
        var container = DngContainer.Parse(stream);
        var registry = new CodecRegistry();
        registry.Register(new UncompressedDecoder());
        var prepared = DngRenderer.Prepare(stream, container, registry);
        var rgb = DngRenderer.RenderRgb8(prepared, new RenderSettings());

        int[] columns = [0, 1, 2, 4, 8, 16, 32, 63];
        int[] nativeRed = [0, 27, 55, 93, 145, 197, 237, 255];
        for (int i = 0; i < columns.Length; i++)
        {
            int row = 32;
            int red = rgb[(row * 64 + columns[i]) * 3];
            Assert.True(System.Math.Abs(red - nativeRed[i]) <= 8,
                $"column {columns[i]}: port red {red}, native {nativeRed[i]}");
        }
    }
}
