using DngSharp.Dng.Sdk.Render;

namespace DngSharp.Dng.Sdk.Tests.Render;

public class ExposureRampTests
{
    [Fact]
    public void Zero_below_black_radius()
    {
        var ramp = new ExposureRamp(white: 1.0, black: 0.005, minBlack: 0.005, supportOverrange: false);
        Assert.Equal(0.0, ramp.Evaluate(-1.0));
        Assert.Equal(0.0, ramp.Evaluate(0.0));
    }

    [Fact]
    public void Maps_white_to_one_on_the_straight_segment()
    {
        var ramp = new ExposureRamp(white: 1.0, black: 0.005, minBlack: 0.005, supportOverrange: false);
        Assert.Equal(1.0, ramp.Evaluate(1.0), 9);
    }

    [Fact]
    public void Straight_segment_is_linear_above_black()
    {
        var ramp = new ExposureRamp(white: 1.0, black: 0.005, minBlack: 0.005, supportOverrange: false);
        double slope = 1.0 / (1.0 - 0.005);
        Assert.Equal((0.5 - 0.005) * slope, ramp.Evaluate(0.5), 9);
    }

    [Fact]
    public void Clamps_to_one_without_overrange()
    {
        var ramp = new ExposureRamp(white: 1.0, black: 0.005, minBlack: 0.005, supportOverrange: false);
        Assert.Equal(1.0, ramp.Evaluate(4.0), 9);
    }

    [Fact]
    public void Passes_overrange_with_overrange_support()
    {
        var ramp = new ExposureRamp(white: 1.0, black: 0.005, minBlack: 0.005, supportOverrange: true);
        Assert.True(ramp.Evaluate(4.0) > 1.0);
    }

    [Fact]
    public void Degenerate_inputs_do_not_produce_nan()
    {
        var ramp = new ExposureRamp(white: double.NaN, black: 0.0, minBlack: 0.0, supportOverrange: false);
        Assert.True(double.IsFinite(ramp.Evaluate(0.5)));
        var inverted = new ExposureRamp(white: 0.1, black: 0.5, minBlack: 0.5, supportOverrange: false);
        Assert.True(double.IsFinite(inverted.Evaluate(0.3)));
    }

    [Fact]
    public void Exposure_tone_is_identity_for_non_negative_exposure()
    {
        var tone = new ExposureTone(0.0);
        Assert.Equal(0.3, tone.Evaluate(0.3), 12);
        Assert.Equal(1.0, new ExposureTone(1.5).Evaluate(1.0), 12);
    }

    [Fact]
    public void Exposure_tone_darkens_and_keeps_white_at_white()
    {
        var tone = new ExposureTone(-1.0);
        // Linear segment below 0.25 scales by 2^-1.
        Assert.Equal(0.1 * 0.5, tone.Evaluate(0.1), 9);
        // Pure white stays white (the quadratic is fitted through (1, 1)).
        Assert.Equal(1.0, tone.Evaluate(1.0), 9);
        Assert.True(tone.Evaluate(0.5) < 0.5);
    }
}
