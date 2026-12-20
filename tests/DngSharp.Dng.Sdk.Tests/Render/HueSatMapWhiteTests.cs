using DngSharp.Dng.Sdk.Codecs;
using DngSharp.Dng.Sdk.Color;
using DngSharp.Dng.Sdk.Color.Cct;
using DngSharp.Dng.Sdk.Container;
using DngSharp.Dng.Sdk.Imaging.Profile;
using DngSharp.Dng.Sdk.IO;
using DngSharp.Dng.Sdk.Math;
using DngSharp.Dng.Sdk.Render;
using DngSharp.Dng.Sdk.Tests.TestImages;
using DngSharp.Dng.Sdk.Tiff;
using DngSharp.Dng.Sdk.Writer;

namespace DngSharp.Dng.Sdk.Tests.Render;

/// <summary>
/// The dual-illuminant HueSatMap is blended at the temperature of the render's white, as native
/// <c>dng_camera_profile::HueSatMapForWhite_Dual</c> does with <c>spec->WhiteXY ()</c> (dng_render.cpp).
/// The white comes from AsShotNeutral through NeutralToXY, with AnalogBalance included.
/// </summary>
public class HueSatMapWhiteTests
{
    private const double KelvinA = 2856.0, KelvinD65 = 6500.0;

    private static CodecRegistry Registry()
    {
        var r = new CodecRegistry();
        r.Register(new UncompressedDecoder());
        return r;
    }

    /// <summary>Saturated colours in every hue, so a hue shift moves the codes.</summary>
    private static byte[] Fixture(double[] neutral, double[]? analogBalance)
    {
        const int w = 48, h = 16;
        var px = new ushort[w * h * 3];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int i = (y * w + x) * 3;
                double t = 2 * System.Math.PI * x / w;
                double v = 0.2 + 0.4 * y / h;
                px[i] = (ushort)(65535 * v * (0.6 + 0.4 * System.Math.Cos(t)));
                px[i + 1] = (ushort)(65535 * v * (0.6 + 0.4 * System.Math.Cos(t - 2.1)));
                px[i + 2] = (ushort)(65535 * v * (0.6 + 0.4 * System.Math.Cos(t + 2.1)));
            }
        return SyntheticDngBuilder.BuildLinearRawDng(px, w, h, 3, configureIfd: (ifd, be) =>
        {
            ifd.Entries.Add(TagBuilder.URationalArray(DngTagCode.AsShotNeutral, neutral, be));
            if (analogBalance is not null)
                ifd.Entries.Add(TagBuilder.URationalArray(DngTagCode.AnalogBalance, analogBalance, be));
        });
    }

    /// <summary>A 6x2x1 map: every entry shifts hue by <paramref name="hueShift"/> degrees.</summary>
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

    private static DngCameraProfile Profile(HueSatMap mapA, HueSatMap mapD65)
    {
        var p = new DngCameraProfile { Name = "dual" };
        p.Illuminants.Add(new CalibrationIlluminant
        {
            Kelvin = KelvinA, WhitePoint = XyCoord.StdA, ColorMatrix = DngMatrix.Identity3x3(), HueSatMap = mapA,
        });
        p.Illuminants.Add(new CalibrationIlluminant
        {
            Kelvin = KelvinD65, WhitePoint = XyCoord.D65, ColorMatrix = DngMatrix.Identity3x3(), HueSatMap = mapD65,
        });
        return p;
    }

    private static DngCameraProfile Profile(double kelvin1, HueSatMap? map1, double kelvin2, HueSatMap? map2)
    {
        var p = new DngCameraProfile { Name = "dual" };
        p.Illuminants.Add(new CalibrationIlluminant
        {
            Kelvin = kelvin1, WhitePoint = XyCoord.StdA, ColorMatrix = DngMatrix.Identity3x3(), HueSatMap = map1,
        });
        p.Illuminants.Add(new CalibrationIlluminant
        {
            Kelvin = kelvin2, WhitePoint = XyCoord.D65, ColorMatrix = DngMatrix.Identity3x3(), HueSatMap = map2,
        });
        return p;
    }

    // Native HueSatMapForWhite_Dual (dng_camera_profile.cpp): table 1 alone is used at any temperature; a
    // calibration temperature not above 0 uses table 1; table 2 alone is not used.
    [Fact]
    public void Table_1_alone_is_used_above_both_illuminants()
    {
        var dng = Fixture([0.6, 1.0, 1.3], null); // a cool white, above 6500 K with identity matrices
        var (rendered, prepared) = Render(dng, Profile(KelvinA, Map(30f), KelvinD65, null));
        var white = CameraWhitePoint.NeutralToXy(Profile(KelvinA, null, KelvinD65, null), prepared.Shared, prepared.Shared.AsShotNeutral!);
        Assert.True(CctRobertson.XyToTemperatureTint(white).Kelvin > KelvinD65);

        var (expected, _) = Render(dng, Profile(KelvinA, Map(30f), KelvinD65, Map(30f)));
        Assert.True(LargestDifference(rendered, expected) <= 1);
    }

    [Fact]
    public void Illuminants_in_reverse_temperature_order_blend_the_same_way()
    {
        // Illuminant 1 is D65 and illuminant 2 is A: native swaps them to weight and flips the weight back
        // (HueSatMapForWhite_Dual, reverseOrder), so the blend matches the same tables in the usual order.
        var dng = Fixture([1.0, 1.0, 0.65], null);
        var reversed = new DngCameraProfile { Name = "reversed" };
        reversed.Illuminants.Add(new CalibrationIlluminant
        {
            Kelvin = KelvinD65, WhitePoint = XyCoord.D65, ColorMatrix = DngMatrix.Identity3x3(), HueSatMap = Map(0f),
        });
        reversed.Illuminants.Add(new CalibrationIlluminant
        {
            Kelvin = KelvinA, WhitePoint = XyCoord.StdA, ColorMatrix = DngMatrix.Identity3x3(), HueSatMap = Map(30f),
        });

        var (rendered, _) = Render(dng, reversed);
        var (expected, _) = Render(dng, Profile(Map(30f), Map(0f)));
        Assert.True(LargestDifference(rendered, expected) <= 1, $"largest code difference {LargestDifference(rendered, expected)}");
    }

    [Fact]
    public void An_unknown_calibration_temperature_uses_table_1()
    {
        var dng = Fixture([1.0, 1.0, 0.65], null);
        var (rendered, _) = Render(dng, Profile(0.0, Map(30f), KelvinD65, Map(0f)));
        var (expected, _) = Render(dng, Profile(0.0, Map(30f), KelvinD65, Map(30f)));
        Assert.True(LargestDifference(rendered, expected) <= 1);
    }

    [Fact]
    public void Table_2_alone_is_not_used()
    {
        var dng = Fixture([1.0, 1.0, 0.65], null);
        var (rendered, _) = Render(dng, Profile(KelvinA, null, KelvinD65, Map(30f)));
        var (expected, _) = Render(dng, Profile(KelvinA, null, KelvinD65, null));
        Assert.True(LargestDifference(rendered, expected) <= 1);
    }

    private static (byte[] Rgb, PreparedNegative Prepared) Render(byte[] dng, DngCameraProfile profile)
    {
        using var stream = DngMemoryStream.Wrap(dng);
        var container = DngContainer.Parse(stream);
        var prepared = DngRenderer.Prepare(stream, container, Registry());
        return (DngRenderer.RenderRgb8(prepared, new RenderSettings(ProfileOverride: profile)), prepared);
    }

    private static int LargestDifference(byte[] a, byte[] b)
    {
        Assert.Equal(a.Length, b.Length);
        int worst = 0;
        for (int i = 0; i < a.Length; i++) worst = System.Math.Max(worst, System.Math.Abs(a[i] - b[i]));
        return worst;
    }

    // Warm neutral (about 4000 K with identity matrices), with and without an AnalogBalance that moves the white.
    [Theory]
    [InlineData(new[] { 1.0, 1.0, 0.65 }, null)]
    [InlineData(new[] { 1.0, 1.0, 0.65 }, new[] { 1.0, 1.0, 1.3 })]
    public void Dual_hue_sat_map_is_blended_at_the_white_temperature(double[] neutral, double[]? analogBalance)
    {
        var dng = Fixture(neutral, analogBalance);
        var mapA = Map(30f);
        var mapD65 = Map(0f);
        var dual = Profile(mapA, mapD65);

        var (rendered, prepared) = Render(dng, dual);

        // The white native uses: NeutralToXY with AnalogBalance, then its temperature.
        var white = CameraWhitePoint.NeutralToXy(dual, prepared.Shared, prepared.Shared.AsShotNeutral!);
        double kelvin = CctRobertson.XyToTemperatureTint(white).Kelvin;
        Assert.InRange(kelvin, KelvinA + 100, KelvinD65 - 100);

        double weightA = ColorSpec.InterpolationWeight(kelvin, KelvinA, KelvinD65);
        var blended = HueSatMap.Interpolate(mapA, mapD65, weightA);
        var (expected, _) = Render(dng, Profile(blended, blended));

        Assert.True(LargestDifference(rendered, expected) <= 1,
            $"largest code difference {LargestDifference(rendered, expected)} at {kelvin:F0} K");

        // The test can tell the blends apart: the D65 map alone gives a different render.
        var (d65Only, _) = Render(dng, Profile(mapD65, mapD65));
        Assert.True(LargestDifference(d65Only, expected) > 2);
    }
}
