using DngSharp.Dng.Sdk.Codecs;
using DngSharp.Dng.Sdk.Container;
using DngSharp.Dng.Sdk.IO;
using DngSharp.Dng.Sdk.Imaging.Profile;
using DngSharp.Dng.Sdk.Pipeline;
using DngSharp.Dng.Sdk.Render;
using DngSharp.Dng.Sdk.Tests.TestImages;
using DngSharp.Dng.Sdk.Imaging;
using DngSharp.Dng.Sdk.Math;

namespace DngSharp.Dng.Sdk.Tests.Render;

public class NativeToneOrderTests
{
    [Fact]
    public void RgbTone_applies_curve_to_max_and_min_and_interpolates_middle()
    {
        // Curve x^2. Max 0.8 -> 0.64, min 0.2 -> 0.04. Middle 0.4 sits at (0.4-0.2)/(0.8-0.2)
        // of the way between them: 0.04 + 0.6 * (1/3) = 0.24. Per-channel would give 0.16.
        double r = 0.8, g = 0.4, b = 0.2;
        Stage3Renderer.RgbTone(ref r, ref g, ref b, x => x * x);
        Assert.Equal(0.64, r, 9);
        Assert.Equal(0.24, g, 9);
        Assert.Equal(0.04, b, 9);
    }

    [Fact]
    public void RgbTone_identity_curve_is_a_no_op_for_in_range_values()
    {
        double r = 0.9, g = 0.3, b = 0.6;
        Stage3Renderer.RgbTone(ref r, ref g, ref b, x => x);
        Assert.Equal(0.9, r, 9);
        Assert.Equal(0.3, g, 9);
        Assert.Equal(0.6, b, 9);
    }

    [Fact]
    public void RgbTone_grey_stays_neutral_and_nan_is_finite()
    {
        double r = 0.5, g = 0.5, b = 0.5;
        Stage3Renderer.RgbTone(ref r, ref g, ref b, x => x * 0.5);
        Assert.Equal(0.25, r, 9);
        Assert.Equal(r, g, 9);
        Assert.Equal(r, b, 9);

        double nan = double.NaN, z = 0.2, w = 0.3;
        Stage3Renderer.RgbTone(ref nan, ref z, ref w, x => x);
        Assert.True(double.IsFinite(nan));
    }

    [Fact]
    public void Overrange_brackets_with_identity_tone_round_trip()
    {
        // Encode, tone (identity), decode must return the input, so overrange with an
        // identity curve matches the plain native path for in-range pixels.
        var input = Pixel(0.8, 0.4, 0.2);
        var identity = (Func<double, double>)(x => x);
        var plain = Stage3Renderer.Render(input, DngMatrix.Identity3x3(), 0.0, toneCurve: identity, nativeSdrTone: true);
        var brackets = Stage3Renderer.Render(input, DngMatrix.Identity3x3(), 0.0, toneCurve: identity, overrange: true);
        var a = Out(plain);
        var b = Out(brackets);
        Assert.Equal(a.R, b.R, 4);
        Assert.Equal(a.G, b.G, 4);
        Assert.Equal(a.B, b.B, 4);
    }

    [Fact]
    public void Overrange_keeps_values_above_one()
    {
        var input = Pixel(3.0, 3.0, 3.0);
        var (r, g, b) = Out(Stage3Renderer.Render(input, DngMatrix.Identity3x3(), 0.0, toneCurve: x => x, overrange: true));
        Assert.True(System.Math.Max(r, System.Math.Max(g, b)) > 1.0);
    }

    [Fact]
    public void Hue_sat_map_with_value_axis_round_trips_overrange_values()
    {
        // Identity table with two value divisions: the overrange encode/decode must
        // return a grey of 3.0 unchanged.
        var data = new float[2 * 2 * 2 * 3];
        for (int i = 0; i < 8; i++) { data[i * 3] = 0f; data[i * 3 + 1] = 1f; data[i * 3 + 2] = 1f; }
        var map = new HueSatMap(2, 2, 2, data);
        double r = 3.0, g = 3.0, b = 3.0;
        map.Apply(ref r, ref g, ref b, overrange: true);
        Assert.Equal(3.0, r, 4);
        Assert.Equal(3.0, g, 4);
        Assert.Equal(3.0, b, 4);
    }

    private static SimpleImage Pixel(double r, double g, double b)
    {
        var img = new SimpleImage(new DngSharp.Dng.Sdk.Primitives.DngRect(0, 0, 1, 1), 3, DngSharp.Dng.Sdk.Pixels.PixelType.Float32);
        var tile = img.GetTile(img.Bounds);
        var s = tile.AsTypedSpan<float>();
        s[0] = (float)r;
        s[1] = (float)g;
        s[2] = (float)b;
        img.WriteTile(tile);
        return img;
    }

    private static (double R, double G, double B) Out(SimpleImage img)
    {
        var s = img.GetTile(img.Bounds).AsTypedSpan<float>();
        return (s[0], s[1], s[2]);
    }
}
