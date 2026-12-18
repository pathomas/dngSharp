using DngSharp.Dng.Sdk.Render;

namespace DngSharp.Dng.Sdk.Tests.Render;

public class Acr3DefaultToneCurveTests
{
    [Fact]
    public void Endpoints_are_zero_and_one()
    {
        Assert.Equal(0.0, Acr3DefaultToneCurve.Evaluate(0.0), 6);
        Assert.Equal(1.0, Acr3DefaultToneCurve.Evaluate(1.0), 6);
    }

    [Fact]
    public void Samples_at_native_table_nodes()
    {
        // Node values copied from dng_tone_curve_acr3_default::Evaluate (dng_render.cpp):
        // index 1 = 0.00078, index 11 = 0.00906 (the last value before the flat run),
        // index 1024 = 1.00000.
        Assert.Equal(0.00078, Acr3DefaultToneCurve.Evaluate(1.0 / 1024.0), 6);
        Assert.Equal(0.00906, Acr3DefaultToneCurve.Evaluate(11.0 / 1024.0), 6);
        Assert.Equal(1.0, Acr3DefaultToneCurve.Evaluate(1.0), 6);
    }

    [Fact]
    public void Monotonic_over_fine_grid()
    {
        double prev = Acr3DefaultToneCurve.Evaluate(0.0);
        for (int i = 1; i <= 2048; i++)
        {
            double v = Acr3DefaultToneCurve.Evaluate(i / 2048.0);
            Assert.True(v >= prev, $"not monotonic at {i}");
            prev = v;
        }
    }

    [Fact]
    public void Outside_unit_range_extrapolates_like_native()
    {
        // Native does not clamp: the end segment is extended linearly.
        Assert.True(Acr3DefaultToneCurve.Evaluate(2.0) > 1.0);
        Assert.True(Acr3DefaultToneCurve.Evaluate(-0.5) < 0.0);
    }

    [Fact]
    public void Nan_input_gives_zero()
    {
        Assert.Equal(0.0, Acr3DefaultToneCurve.Evaluate(double.NaN));
        Assert.Equal(0.0, Acr3DefaultToneCurve.EvaluateInverse(double.NaN));
    }

    [Fact]
    public void Infinite_input_stays_finite()
    {
        Assert.True(double.IsFinite(Acr3DefaultToneCurve.Evaluate(double.PositiveInfinity)));
        Assert.True(double.IsFinite(Acr3DefaultToneCurve.Evaluate(double.NegativeInfinity)));
    }

    [Theory]
    [InlineData(0.05)]
    [InlineData(0.25)]
    [InlineData(0.5)]
    [InlineData(0.75)]
    [InlineData(0.95)]
    public void Inverse_round_trips(double x)
    {
        // Both tables are quantised to 1/1024 steps, so allow a small tolerance.
        double y = Acr3DefaultToneCurve.Evaluate(x);
        Assert.Equal(x, Acr3DefaultToneCurve.EvaluateInverse(y), 2e-3);
    }
}
