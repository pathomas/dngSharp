using DngSharp.Dng.Sdk.Render;

namespace DngSharp.Dng.Sdk.Tests.Render;

/// <summary>Native <c>dng_spline_solver</c> (dng_spline.cpp): C2 cubic through the points, zero second derivative at the ends, flat beyond them.</summary>
public class SplineSolverTests
{
    private static readonly (double, double)[] Curve = [(0, 0), (22, 16), (40, 35), (127, 127), (224, 230), (240, 246), (255, 255)];

    [Fact]
    public void Passes_through_every_point()
    {
        var s = new SplineSolver(Curve);
        foreach (var (x, y) in Curve)
            Assert.Equal(y, s.Evaluate(x), 12);
    }

    [Fact]
    public void Two_points_give_a_straight_line()
    {
        var s = new SplineSolver([(0, 0), (1, 1)]);
        Assert.True(s.IsIdentity);
        Assert.Equal(0.3, s.Evaluate(0.3), 12);
        Assert.False(new SplineSolver([(0, 0), (1, 0.9)]).IsIdentity);
    }

    [Fact]
    public void Collinear_points_give_a_straight_line()
    {
        var s = new SplineSolver([(0, 0), (0.25, 0.5), (0.5, 1.0), (1.0, 2.0)]);
        for (double x = 0; x <= 1.0; x += 0.05)
            Assert.Equal(2 * x, s.Evaluate(x), 9);
    }

    [Fact]
    public void Is_flat_outside_the_points()
    {
        var s = new SplineSolver([(10, 20), (100, 90), (200, 210)]);
        Assert.Equal(20, s.Evaluate(-5));
        Assert.Equal(210, s.Evaluate(300));
    }

    [Fact]
    public void Slope_is_continuous_and_curvature_is_zero_at_the_ends()
    {
        var s = new SplineSolver(Curve);
        const double h = 1e-4;
        foreach (var (x, _) in Curve[1..^1])
        {
            double left = (s.Evaluate(x) - s.Evaluate(x - h)) / h;
            double right = (s.Evaluate(x + h) - s.Evaluate(x)) / h;
            Assert.Equal(left, right, 2);
        }
        double SecondDerivative(double x) => (s.Evaluate(x + h) - 2 * s.Evaluate(x) + s.Evaluate(x - h)) / (h * h);
        Assert.Equal(0.0, SecondDerivative(0 + 2 * h), 1);
        Assert.Equal(0.0, SecondDerivative(255 - 2 * h), 1);
    }

    [Fact]
    public void Matches_native_values_between_the_points()
    {
        // Hand computation of native Solve for (0,0) (1,1) (2,0): S = [1.5, 0, -1.5]; EvaluateSplineSegment at x = 0.5
        // gives B = C = 0.5, D = (0 + 1.5 * 0.5) * 0.25 + (1 * 2 - 0) * 0.25 = 0.6875.
        var s = new SplineSolver([(0, 0), (1, 1), (2, 0)]);
        Assert.Equal(0.6875, s.Evaluate(0.5), 12);
        Assert.Equal(0.6875, s.Evaluate(1.5), 12);
    }

    /// <summary>
    /// Native's curve is the natural cubic spline (C2, zero second derivative at the ends), which is unique. A textbook
    /// second-derivative solve on uneven knots must give the same values; one sided swap in the solver would not.
    /// </summary>
    [Fact]
    public void Matches_an_independent_natural_spline_on_uneven_knots()
    {
        var s = new SplineSolver(Curve);
        for (double x = 0; x <= 255; x += 0.5)
            Assert.Equal(NaturalSpline(Curve, x), s.Evaluate(x), 9);
    }

    internal static double NaturalSpline((double X, double Y)[] p, double x)
    {
        int n = p.Length;
        var m = new double[n];      // second derivatives; m[0] = m[n-1] = 0
        var a = new double[n]; var b = new double[n]; var c = new double[n]; var d = new double[n];
        for (int i = 1; i < n - 1; i++)
        {
            double h0 = p[i].X - p[i - 1].X, h1 = p[i + 1].X - p[i].X;
            a[i] = h0; b[i] = 2 * (h0 + h1); c[i] = h1;
            d[i] = 6 * ((p[i + 1].Y - p[i].Y) / h1 - (p[i].Y - p[i - 1].Y) / h0);
        }
        for (int i = 2; i < n - 1; i++) { double w = a[i] / b[i - 1]; b[i] -= w * c[i - 1]; d[i] -= w * d[i - 1]; }
        for (int i = n - 2; i >= 1; i--) m[i] = (d[i] - c[i] * m[i + 1]) / b[i];
        if (x <= p[0].X) return p[0].Y;
        if (x >= p[n - 1].X) return p[n - 1].Y;
        int k = 1; while (x > p[k].X) k++;
        double h = p[k].X - p[k - 1].X, t0 = p[k].X - x, t1 = x - p[k - 1].X;
        return m[k - 1] * t0 * t0 * t0 / (6 * h) + m[k] * t1 * t1 * t1 / (6 * h)
            + (p[k - 1].Y / h - m[k - 1] * h / 6) * t0 + (p[k].Y / h - m[k] * h / 6) * t1;
    }

    [Theory]
    [InlineData(new double[] { 0 }, new double[] { 0 })]
    [InlineData(new double[] { 0, 0 }, new double[] { 0, 1 })]
    [InlineData(new double[] { 0, 2, 1 }, new double[] { 0, 1, 2 })]
    public void Needs_at_least_two_increasing_points(double[] xs, double[] ys)
    {
        Assert.Throws<ArgumentException>(() => new SplineSolver(xs.Zip(ys).ToArray()));
    }
}
