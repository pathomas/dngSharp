using DngSharp.Dng.Sdk.Color;

namespace DngSharp.Dng.Sdk.Tests.Color;

public class CieLabTests
{
    [Fact]
    public void White_is_L100()
    {
        var lab = CieLab.FromSrgb8(255, 255, 255);
        Assert.Equal(100.0, lab.L, 2);
        Assert.Equal(0.0, lab.A, 2);
        Assert.Equal(0.0, lab.B, 2);
    }

    [Fact]
    public void Black_is_L0()
    {
        var lab = CieLab.FromSrgb8(0, 0, 0);
        Assert.Equal(0.0, lab.L, 6);
        Assert.Equal(0.0, lab.A, 6);
        Assert.Equal(0.0, lab.B, 6);
    }

    [Fact]
    public void Srgb_red()
    {
        var lab = CieLab.FromSrgb8(255, 0, 0);
        Assert.Equal(53.24, lab.L, 1);
        Assert.Equal(80.09, lab.A, 1);
        Assert.Equal(67.20, lab.B, 1);
    }

    [Fact]
    public void FromXyz_of_the_white_point_is_L100_neutral()
    {
        var white = XyCoord.D50.ToXyz();
        var lab = CieLab.FromXyz(white[0], white[1], white[2], XyCoord.D50);
        Assert.Equal(100.0, lab.L, 9);
        Assert.Equal(0.0, lab.A, 9);
        Assert.Equal(0.0, lab.B, 9);
    }

    // Reference pairs from Sharma, Wu & Dalal (2005), "The CIEDE2000
    // Color-Difference Formula", supplementary test data, rows 1 and 2.
    // Row 17 (hue-mean edge case, h1'+h2' across the 360 wrap) is taken from
    // the test-data table; it was checked against the code, not against the paper.
    [Theory]
    [InlineData(50.0, 2.6772, -79.7751, 50.0, 0.0, -82.7485, 2.0425)]
    [InlineData(50.0, 3.1571, -77.2803, 50.0, 0.0, -82.7485, 2.8615)]
    [InlineData(50.0, -0.001, 2.49, 50.0, 0.0009, -2.49, 4.8045)]
    public void DeltaE2000_matches_Sharma(
        double l1, double a1, double b1, double l2, double a2, double b2, double expected)
    {
        Assert.Equal(expected, CieLab.DeltaE2000(new Lab(l1, a1, b1), new Lab(l2, a2, b2)), 4);
    }

    [Fact]
    public void DeltaE_is_symmetric_and_zero_on_identity()
    {
        var a = CieLab.FromSrgb8(200, 30, 90);
        var b = CieLab.FromSrgb8(40, 180, 220);
        Assert.Equal(0.0, CieLab.DeltaE2000(a, a), 12);
        Assert.Equal(CieLab.DeltaE2000(a, b), CieLab.DeltaE2000(b, a), 9);
        Assert.True(CieLab.DeltaE2000(a, b) > 10.0);
    }

    [Fact]
    public void DeltaE_of_neutral_grays_is_finite()
    {
        // Both chromas are zero, so the hue terms are degenerate. Mean L is 50,
        // so S_L = 1 and the result is exactly the lightness difference.
        double e = CieLab.DeltaE2000(new Lab(40, 0, 0), new Lab(60, 0, 0));
        Assert.Equal(20.0, e, 9);
    }
}
