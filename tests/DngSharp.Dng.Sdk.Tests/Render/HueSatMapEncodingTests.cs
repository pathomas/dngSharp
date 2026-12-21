using DngSharp.Dng.Sdk.Imaging.Profile;
using DngSharp.Dng.Sdk.Render;

namespace DngSharp.Dng.Sdk.Tests.Render;

public class HueSatMapEncodingTests
{
    // One hue and one saturation division, so only the value axis varies.
    private static HueSatMap Map(int valDivisions, float[] valScales, ProfileTableEncoding encoding)
    {
        var data = new float[valDivisions * 3];
        for (int v = 0; v < valDivisions; v++)
        {
            data[v * 3 + 0] = 0f;            // hue shift
            data[v * 3 + 1] = 1f;            // sat scale
            data[v * 3 + 2] = valScales[v];  // value scale
        }
        return new HueSatMap(1, 1, valDivisions, data) { ValueEncoding = encoding };
    }

    private static (double R, double G, double B) Apply(HueSatMap map, double r, double g, double b)
    {
        map.Apply(ref r, ref g, ref b);
        return (r, g, b);
    }

    [Fact]
    public void Srgb_encoding_with_unit_value_scale_is_a_round_trip()
    {
        // With every value scale 1 the encode/decode pair must return the input.
        var map = Map(3, [1f, 1f, 1f], ProfileTableEncoding.Srgb);
        foreach (double v in new[] { 0.02, 0.2, 0.5, 0.8, 1.0 })
        {
            var (r, g, b) = Apply(map, v, v, v);
            Assert.Equal(v, r, 5);
            Assert.Equal(v, g, 5);
            Assert.Equal(v, b, 5);
        }
    }

    [Fact]
    public void Srgb_and_linear_differ_when_value_scale_varies()
    {
        var linear = Map(3, [1f, 1.2f, 1f], ProfileTableEncoding.Linear);
        var srgb = Map(3, [1f, 1.2f, 1f], ProfileTableEncoding.Srgb);
        var a = Apply(linear, 0.2, 0.2, 0.2);
        var b = Apply(srgb, 0.2, 0.2, 0.2);
        Assert.NotEqual(a.R, b.R, 3);
    }

    [Fact]
    public void Single_value_division_decodes_sRGB_like_native()
    {
        // Native decodes the sRGB value axis even without a value division (2.5D path):
        // out = sRGBdecode(clamp(v * valScale)).
        var srgb = Map(1, [1.3f], ProfileTableEncoding.Srgb);
        var (r, _, _) = Apply(srgb, 0.4, 0.4, 0.4);
        double e = System.Math.Clamp(0.4 * 1.3, 0.0, 1.0);
        double expected = e <= 0.04045 ? e / 12.92 : System.Math.Pow((e + 0.055) / 1.055, 2.4);
        Assert.Equal(expected, r, 4);
    }

    [Fact]
    public void Interpolate_refuses_mixed_encodings()
    {
        var linear = Map(3, [1f, 1f, 1f], ProfileTableEncoding.Linear);
        var srgb = Map(3, [1f, 1f, 1f], ProfileTableEncoding.Srgb);
        Assert.Throws<ArgumentException>(() => HueSatMap.Interpolate(linear, srgb, 0.5));
    }

    [Fact]
    public void Interpolate_keeps_the_encoding()
    {
        var a = Map(3, [1f, 1f, 1f], ProfileTableEncoding.Srgb);
        var b = Map(3, [1f, 1f, 1f], ProfileTableEncoding.Srgb);
        Assert.Equal(ProfileTableEncoding.Srgb, HueSatMap.Interpolate(a, b, 0.5).ValueEncoding);
    }
}
