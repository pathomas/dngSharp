using DngSharp.Dng.Sdk.Color;
using DngSharp.Dng.Sdk.Imaging;
using DngSharp.Dng.Sdk.Imaging.Profile;
using DngSharp.Dng.Sdk.Math;
using DngSharp.Dng.Sdk.Metadata;
using DngSharp.Dng.Sdk.Pixels;
using DngSharp.Dng.Sdk.Primitives;
using DngSharp.Dng.Sdk.Render;

namespace DngSharp.Dng.Sdk.Tests.Render;

/// <summary>
/// <see cref="RenderSettings.WhiteXy"/>: a render with its own white, as native <c>dng_render::SetWhiteXY</c>.
/// </summary>
public class WhiteOverrideTests
{
    private const int W = 48, H = 16;

    /// <summary>A white near 3000 K; the file's neutral is near daylight.</summary>
    private static readonly XyCoord Warm = new(0.4369, 0.4041);

    private static SimpleImage Stage3()
    {
        var img = new SimpleImage(new DngRect(0, 0, H, W), 3, PixelType.Float32);
        var tile = img.GetTile(img.Bounds);
        var floats = tile.AsTypedSpan<float>();
        for (int r = 0; r < H; r++)
            for (int c = 0; c < W; c++)
                for (int p = 0; p < 3; p++)
                {
                    double phase = 2 * System.Math.PI * (c / (double)W - p / 3.0);
                    double v = (0.1 + 0.4 * r / H) * (0.6 + 0.4 * System.Math.Cos(phase));
                    floats[(int)(tile.OffsetBytes(r, c, (uint)p) / 4)] = (float)v;
                }
        img.WriteTile(tile);
        return img;
    }

    private static HueSatMap Map(float hueShift)
    {
        var data = new float[6 * 2 * 1 * 3];
        for (int i = 0; i < data.Length; i += 3)
        {
            data[i] = hueShift;
            data[i + 1] = 1f;
            data[i + 2] = 1f;
        }
        return new HueSatMap(6, 2, 1, data);
    }

    /// <summary>Different matrices per illuminant, so the white also moves the matrix blend.</summary>
    private static DngCameraProfile Dual(bool withMaps)
    {
        var p = new DngCameraProfile { Name = "dual" };
        p.Illuminants.Add(new CalibrationIlluminant
        {
            Kelvin = 2856, WhitePoint = XyCoord.StdA,
            ColorMatrix = DngMatrix.Matrix3x3(0.95, -0.25, -0.05, -0.35, 1.2, 0.15, 0.0, 0.1, 0.6),
            HueSatMap = withMaps ? Map(30f) : null,
        });
        p.Illuminants.Add(new CalibrationIlluminant
        {
            Kelvin = 6504, WhitePoint = XyCoord.D65,
            ColorMatrix = DngMatrix.Matrix3x3(0.8, -0.15, -0.1, -0.45, 1.3, 0.1, -0.05, 0.15, 0.7),
            HueSatMap = withMaps ? Map(0f) : null,
        });
        return p;
    }

    private static PreparedNegative Negative(DngCameraProfile? profile, Action<DngShared> white)
    {
        var shared = new DngShared();
        white(shared);
        return new PreparedNegative { Stage3 = Stage3(), Shared = shared, Profile = profile };
    }

    private static void Neutral(DngShared s) => s.SetAsShotNeutral(DngVector.Of(0.55, 1.0, 0.68));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Override_equal_to_the_files_white_changes_nothing(bool withMaps)
    {
        var profile = Dual(withMaps);
        var n = Negative(profile, Neutral);
        var own = new RenderSettings { WhiteXy = Stage3Renderer.ResolveWhiteXy(profile, n.Shared) };
        Assert.NotNull(own.WhiteXy);

        Assert.Equal(DngRenderer.RenderRgb8(n, new RenderSettings()), DngRenderer.RenderRgb8(n, own));
        Assert.Equal(DngRenderer.RenderRgb16(n, new RenderSettings()), DngRenderer.RenderRgb16(n, own));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Override_renders_as_a_file_with_that_white(bool withMaps)
    {
        var profile = Dual(withMaps);
        var neutralFile = Negative(profile, Neutral);
        var whiteXyFile = Negative(profile, s => s.SetAsShotWhiteXy(XyCoord.D65));
        var expected = DngRenderer.RenderRgb16(Negative(profile, s => s.SetAsShotWhiteXy(Warm)), new RenderSettings());
        var settings = new RenderSettings { WhiteXy = Warm };

        Assert.Equal(expected, DngRenderer.RenderRgb16(neutralFile, settings));
        Assert.Equal(expected, DngRenderer.RenderRgb16(whiteXyFile, settings));
        Assert.NotEqual(expected, DngRenderer.RenderRgb16(neutralFile, new RenderSettings()));
    }

    [Fact]
    public void Override_moves_the_hue_sat_map_blend()
    {
        var shared = Negative(null, Neutral).Shared;
        var profile = Dual(withMaps: true);

        Assert.InRange(Stage3Renderer.ResolveHueSatKelvin(profile, shared, Warm), 2900, 3100);
        Assert.True(Stage3Renderer.ResolveHueSatKelvin(profile, shared) > 4000);
    }

    [Fact]
    public void Override_is_ignored_without_a_colour_matrix()
    {
        foreach (var profile in new[] { null, new DngCameraProfile { Name = "no matrix" } })
        {
            var n = Negative(profile, Neutral);
            Assert.Equal(
                DngRenderer.RenderRgb16(n, new RenderSettings()),
                DngRenderer.RenderRgb16(n, new RenderSettings { WhiteXy = Warm }));
        }
    }

    [Theory]
    [InlineData(0.0, 0.0)]
    [InlineData(-0.3, 0.3)]
    [InlineData(double.NaN, 0.3)]
    public void Invalid_override_is_the_files_white(double x, double y)
    {
        var n = Negative(Dual(withMaps: true), Neutral);
        Assert.Equal(
            DngRenderer.RenderRgb16(n, new RenderSettings()),
            DngRenderer.RenderRgb16(n, new RenderSettings { WhiteXy = new XyCoord(x, y) }));
    }

    [Fact]
    public async Task Concurrent_renders_of_one_negative_keep_their_own_white()
    {
        var n = Negative(Dual(withMaps: true), Neutral);
        RenderSettings[] settings = [new() { WhiteXy = Warm }, new() { WhiteXy = XyCoord.D65 }];
        var single = settings.Select(s => DngRenderer.RenderRgb16(n, s)).ToArray();
        Assert.NotEqual(single[0], single[1]);

        var together = await Task.WhenAll(Enumerable.Range(0, 16)
            .Select(i => Task.Run(() => DngRenderer.RenderRgb16(n, settings[i % 2]))));

        for (int i = 0; i < together.Length; i++)
            Assert.Equal(single[i % 2], together[i]);
    }
}
