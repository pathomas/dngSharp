using DngSharp.Dng.Sdk.Render;

namespace DngSharp.Dng.Sdk.Tests.Render;

/// <summary>
/// Highlight recovery (not native): native clips each camera channel at its camera white, which for a typical camera
/// cuts red and blue at about 0.6 of their range and turns bright skies grey-cyan. Recovery keeps every channel that is
/// not saturated in the file, rebuilds only the saturated ones from the others, and rolls the result off softly.
/// </summary>
public class HighlightRecoveryTests
{
    // Camera white of the HDR test files (Canon EOS 250D, daylight): red and blue clip at about 0.59 of their range.
    private const double Wr = 0.591, Wg = 1.0, Wb = 0.582;

    private static (double R, double G, double B) Rebuild(double r, double g, double b)
    {
        HighlightRecovery.Reconstruct(ref r, ref g, ref b, Wr, Wg, Wb);
        return (r, g, b);
    }

    [Fact]
    public void Channels_that_are_not_saturated_are_kept_above_the_camera_white()
    {
        var (r, g, b) = Rebuild(0.3, 0.8, 0.85);
        Assert.Equal(0.3, r, 12);
        Assert.Equal(0.8, g, 12);
        Assert.Equal(0.85, b, 12);
    }

    [Fact]
    public void A_fully_saturated_pixel_becomes_neutral()
    {
        var (r, g, b) = Rebuild(1.0, 1.0, 1.0);
        Assert.Equal(r / Wr, g / Wg, 6);
        Assert.Equal(b / Wb, g / Wg, 6);
        Assert.True(g >= 1.0);
    }

    [Fact]
    public void A_saturated_green_next_to_bright_red_and_blue_is_rebuilt_near_neutral_not_magenta()
    {
        var (r, g, b) = Rebuild(0.88, 1.0, 0.87);
        Assert.InRange(g / Wg, r / Wr - 0.05, r / Wr + 0.05);
        Assert.InRange(g / Wg, b / Wb - 0.05, b / Wb + 0.05);
    }

    /// <summary>
    /// Hazy sky by the horizon (IMG_0908-HDR): red and green saturated, blue not. Red saturates at 1.69 white-balanced,
    /// above the blue, so keeping red at its floor turned the band purple; saturated channels take the estimate.
    /// </summary>
    [Fact]
    public void Saturated_red_and_green_with_bright_blue_do_not_turn_magenta()
    {
        var (r, g, b) = Rebuild(1.0, 1.0, 0.88);
        Assert.InRange(r / Wr, b / Wb - 0.05, b / Wb + 0.05);
        Assert.InRange(g / Wg, b / Wb - 0.05, b / Wb + 0.05);
        Assert.Equal(0.88, b, 12);
    }

    [Fact]
    public void A_sky_with_saturated_green_stays_blue()
    {
        var (r, g, b) = Rebuild(0.4, 1.0, 0.85);
        Assert.True(b / Wb > g / Wg && g / Wg > r / Wr, $"{r / Wr} {g / Wg} {b / Wb}");
        Assert.Equal(0.4, r, 12);
        Assert.Equal(0.85, b, 12);
    }

    /// <summary>
    /// A saturated channel is at least what native keeps (its value clipped at the camera white): a sodium lamp, a
    /// yellow flower and a red sunset must not go dark or change which channel leads.
    /// </summary>
    [Theory]
    [InlineData(1.0, 1.0, 0.02)]
    [InlineData(0.5, 1.0, 0.1)]
    [InlineData(1.0, 0.6, 0.1)]
    [InlineData(1.0, 1.0, 1.0)]
    public void A_saturated_channel_never_drops_below_the_native_clip(double r0, double g0, double b0)
    {
        var (r, g, b) = Rebuild(r0, g0, b0);
        Assert.True(r >= System.Math.Min(r0, Wr) - 1e-9, $"red {r}");
        Assert.True(g >= System.Math.Min(g0, Wg) - 1e-9, $"green {g}");
        Assert.True(b >= System.Math.Min(b0, Wb) - 1e-9, $"blue {b}");
    }

    /// <summary>Each channel in turn is the last to saturate: no step as it does (a ring around clipped areas).</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void Saturating_the_last_channel_has_no_step(int channel)
    {
        double[] w = [Wr, Wg, Wb];
        double[] prev = [];
        for (double v = 0.95; v <= 1.0; v += 0.0005)
        {
            double[] c = [1.0, 1.0, 1.0];
            c[channel] = v;
            var (r, g, b) = Rebuild(c[0], c[1], c[2]);
            double[] u = [r / w[0], g / w[1], b / w[2]];
            if (prev.Length > 0)
                for (int k = 0; k < 3; k++)
                    Assert.True(System.Math.Abs(u[k] - prev[k]) < 0.03, $"channel {channel} at {v}: {prev[k]} -> {u[k]}");
            prev = u;
        }
    }

    /// <summary>
    /// With recovery, ProPhoto values above 1 reach a 3-D HueSatMap; its value axis must not extrapolate past the
    /// last division.
    /// </summary>
    [Fact]
    public void A_three_d_table_does_not_extrapolate_above_one()
    {
        var data = new float[8 * 4 * 3 * 3];
        for (int vi = 0; vi < 3; vi++)
            for (int i = 0; i < 8 * 4; i++)
            {
                int e = (vi * 8 * 4 + i) * 3;
                data[e] = 0f;
                data[e + 1] = 1f;
                data[e + 2] = 1f + 0.5f * vi;
            }
        var table = new HueSatMap(8, 4, 3, data);
        double r = 3.0, g = 1.5, b = 0.75;
        table.Apply(ref r, ref g, ref b);
        Assert.Equal(6.0, r, 6);
    }

    [Theory]
    [InlineData(0.4, 0.8999, 0.85, 0.4, 0.9001, 0.85)]
    [InlineData(1.0, 1.0, 0.989, 1.0, 1.0, 0.991)]
    [InlineData(0.95, 0.95, 0.95, 0.951, 0.951, 0.951)]
    public void Reconstruction_is_continuous(double r1, double g1, double b1, double r2, double g2, double b2)
    {
        var a = Rebuild(r1, g1, b1);
        var c = Rebuild(r2, g2, b2);
        Assert.InRange(System.Math.Abs(a.R / Wr - c.R / Wr), 0, 0.02);
        Assert.InRange(System.Math.Abs(a.G / Wg - c.G / Wg), 0, 0.02);
        Assert.InRange(System.Math.Abs(a.B / Wb - c.B / Wb), 0, 0.02);
    }

    [Fact]
    public void The_shoulder_leaves_values_below_the_knee_alone()
    {
        double r = 0.2, g = 0.5, b = HighlightRecovery.Knee;
        HighlightRecovery.Shoulder(ref r, ref g, ref b);
        Assert.Equal(0.2, r, 12);
        Assert.Equal(0.5, g, 12);
        Assert.Equal(HighlightRecovery.Knee, b, 12);
    }

    [Fact]
    public void The_shoulder_never_exceeds_one_rises_steadily_and_whitens_very_bright_colours()
    {
        double last = 0.0;
        for (double m = 0.8; m <= 8.0; m += 0.05)
        {
            double r = m, g = 0.5 * m, b = 0.25 * m;
            HighlightRecovery.Shoulder(ref r, ref g, ref b);
            Assert.True(r <= 1.0 && r >= last, $"m {m}: {r} after {last}");
            Assert.True(g <= r + 1e-12 && b <= g + 1e-12, $"m {m}: {r} {g} {b}");
            last = r;
        }

        double hr = 4.0, hg = 2.0, hb = 1.0;
        HighlightRecovery.Shoulder(ref hr, ref hg, ref hb);
        Assert.True(hb / hr > 0.9, $"very bright orange should be near white: {hr} {hg} {hb}");
        double lr = 0.95, lg = 0.475, lb = 0.2375;
        HighlightRecovery.Shoulder(ref lr, ref lg, ref lb);
        Assert.InRange(lg / lr, 0.45, 0.55);
    }

    [Fact]
    public void Cli_takes_recover_highlights()
    {
        Assert.False(Cli.ParseOptions(["in.dng"]).RecoverHighlights);
        Assert.True(Cli.ParseOptions(["-recover-highlights", "in.dng"]).RecoverHighlights);
    }
}
