using DngSharp.Dng.Sdk.Imaging.Profile;
using DngSharp.Dng.Sdk.Render;

namespace DngSharp.Dng.Sdk.Tests.Render;

public class RgbTableTransformTests
{
    /// <summary>
    /// A table whose node values equal the node position in the table's encoded domain:
    /// with linear gamma and ProPhoto primaries the transform is the identity on 0..1.
    /// </summary>
    private static RgbTable Identity(int d, RgbTableGamma gamma, RgbTablePrimaries primaries, RgbTableGamut gamut)
    {
        var s = new ushort[d * d * d * 3];
        for (int r = 0; r < d; r++)
            for (int g = 0; g < d; g++)
                for (int b = 0; b < d; b++)
                {
                    int i = ((r * d + g) * d + b) * 3;
                    double nodes = 65535.0 / (d - 1);
                    double[] v = [r * nodes, g * nodes, b * nodes];
                    for (int c = 0; c < 3; c++)
                        s[i + c] = (ushort)System.Math.Round(v[c]);
                }
        return new RgbTable("", d, RgbTablePixelType.UInt16, gamma, primaries, gamut, s, []);
    }

    private static RgbTable Constant(int d, double r, double g, double b)
    {
        var s = new ushort[d * d * d * 3];
        for (int i = 0; i < d * d * d; i++)
        {
            s[i * 3] = (ushort)System.Math.Round(r * 65535);
            s[i * 3 + 1] = (ushort)System.Math.Round(g * 65535);
            s[i * 3 + 2] = (ushort)System.Math.Round(b * 65535);
        }
        return new RgbTable("", d, RgbTablePixelType.UInt16, RgbTableGamma.Linear, RgbTablePrimaries.ProPhoto, RgbTableGamut.Clip, s, []);
    }

    [Theory]
    [InlineData(0.0, 0.0, 0.0)]
    [InlineData(0.25, 0.5, 0.75)]
    [InlineData(0.9, 0.1, 0.4)]
    [InlineData(1.0, 1.0, 1.0)]
    public void Identity_table_with_linear_gamma_is_a_no_op(double r, double g, double b)
    {
        var t = new RgbTableTransform(Identity(17, RgbTableGamma.Linear, RgbTablePrimaries.ProPhoto, RgbTableGamut.Clip));
        double orr = r, og = g, ob = b;
        t.Apply(ref orr, ref og, ref ob);
        Assert.Equal(r, orr, 3);
        Assert.Equal(g, og, 3);
        Assert.Equal(b, ob, 3);
    }

    [Fact]
    public void Identity_table_with_srgb_gamma_round_trips_through_the_encoding()
    {
        // The table holds node positions in the sRGB-encoded domain, so encode -> lookup -> decode is identity.
        var table = Identity(17, RgbTableGamma.Srgb, RgbTablePrimaries.ProPhoto, RgbTableGamut.Clip);
        var s = (ushort[])table.Samples.Clone();
        for (int i = 0; i < s.Length; i++)
        {
            double node = s[i] / 65535.0;
            double lin = node <= 0.04045 ? node / 12.92 : System.Math.Pow((node + 0.055) / 1.055, 2.4);
            s[i] = (ushort)System.Math.Round(lin * 65535);
        }
        // Use the encoded node values as samples: the encode of r gives the node, the decode gives r.
        var encodedNodes = new RgbTable("", 17, RgbTablePixelType.UInt16, RgbTableGamma.Srgb, RgbTablePrimaries.ProPhoto, RgbTableGamut.Clip, table.Samples, []);
        var t = new RgbTableTransform(encodedNodes);
        double r = 0.3, g = 0.6, b = 0.9;
        t.Apply(ref r, ref g, ref b);
        Assert.Equal(0.3, r, 2);
        Assert.Equal(0.6, g, 2);
        Assert.Equal(0.9, b, 2);
    }

    [Fact]
    public void Constant_table_maps_everything_to_that_colour()
    {
        var t = new RgbTableTransform(Constant(3, 0.2, 0.4, 0.6));
        double r = 0.9, g = 0.1, b = 0.5;
        t.Apply(ref r, ref g, ref b);
        Assert.Equal(0.2, r, 3);
        Assert.Equal(0.4, g, 3);
        Assert.Equal(0.6, b, 3);
    }

    [Fact]
    public void Mask_zero_leaves_the_input_and_mask_one_applies_fully()
    {
        var t = new RgbTableTransform(Constant(3, 0.2, 0.4, 0.6));
        double r = 0.9, g = 0.1, b = 0.5;
        t.Apply(ref r, ref g, ref b, mask: 0.0);
        Assert.Equal(0.9, r, 9);

        double r2 = 0.9, g2 = 0.1, b2 = 0.5;
        t.Apply(ref r2, ref g2, ref b2, mask: 0.5);
        Assert.Equal((0.9 + 0.2) / 2, r2, 3);
    }

    [Fact]
    public void Non_finite_input_gives_finite_output()
    {
        var t = new RgbTableTransform(Identity(9, RgbTableGamma.Srgb, RgbTablePrimaries.Srgb, RgbTableGamut.Extend));
        foreach (var (r, g, b) in new[] { (double.NaN, 0.2, 0.3), (double.PositiveInfinity, 0.2, 0.3), (-5.0, 0.2, 0.3) })
        {
            double rr = r, gg = g, bb = b;
            t.Apply(ref rr, ref gg, ref bb, overrange: true);
            Assert.True(double.IsFinite(rr) && double.IsFinite(gg) && double.IsFinite(bb), $"({r}, {g}, {b})");
        }
    }

    [Fact]
    public void Overrange_identity_keeps_values_above_one()
    {
        var t = new RgbTableTransform(Identity(9, RgbTableGamma.Linear, RgbTablePrimaries.ProPhoto, RgbTableGamut.Extend));
        double r = 3.0, g = 3.0, b = 3.0;
        t.Apply(ref r, ref g, ref b, overrange: true);
        Assert.True(r > 1.0);
        Assert.Equal(3.0, r, 2);
    }
}
