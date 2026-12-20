namespace DngSharp.Dng.Sdk.Render;

/// <summary>
/// Port of native <c>dng_spline_solver</c> (dng_spline.cpp / dng_spline.h): the C2-continuous cubic through the points
/// with zero second derivative at the end points, flat beyond them (native's slope extensions default to off).
/// </summary>
public sealed class SplineSolver
{
    private readonly double[] _x;
    private readonly double[] _y;
    private readonly double[] _s;

    /// <summary>Solves the spline. Needs at least two points with strictly increasing x (native DNG_REQUIRE).</summary>
    public SplineSolver(IReadOnlyList<(double X, double Y)> points)
    {
        int count = points.Count;
        if (count < 2) throw new ArgumentException("Too few points", nameof(points));
        _x = new double[count];
        _y = new double[count];
        for (int k = 0; k < count; k++)
        {
            (_x[k], _y[k]) = points[k];
            if (k > 0 && !(_x[k] > _x[k - 1]))
                throw new ArgumentException("Spline knots must be strictly increasing", nameof(points));
        }
        _s = Solve(_x, _y);
    }

    /// <summary>Native <c>IsIdentity</c>: exactly the two points (0,0) and (1,1).</summary>
    public bool IsIdentity => _x.Length == 2 && _x[0] == 0.0 && _x[1] == 1.0 && _y[0] == 0.0 && _y[1] == 1.0;

    private static double[] Solve(double[] x, double[] y)
    {
        int count = x.Length;
        int start = 0, end = count;
        var s = new double[count];

        double a = x[start + 1] - x[start];
        double b = (y[start + 1] - y[start]) / a;
        s[start] = b;

        // Slopes here are a weighted average of the slopes to each of the adjacent control points.
        for (int j = start + 2; j < end; ++j)
        {
            double c = x[j] - x[j - 1];
            double d = (y[j] - y[j - 1]) / c;
            s[j - 1] = (b * c + d * a) / (a + c);
            a = c;
            b = d;
        }

        s[end - 1] = 2.0 * b - s[end - 2];
        s[start] = 2.0 * s[start] - s[start + 1];

        if (end - start > 2)
        {
            var e = new double[count];
            var f = new double[count];
            var g = new double[count];

            f[start] = 0.5;
            e[end - 1] = 0.5;
            g[start] = 0.75 * (s[start] + s[start + 1]);
            g[end - 1] = 0.75 * (s[end - 2] + s[end - 1]);

            for (int j = start + 1; j < end - 1; ++j)
            {
                a = (x[j + 1] - x[j - 1]) * 2.0;
                e[j] = (x[j + 1] - x[j]) / a;
                f[j] = (x[j] - x[j - 1]) / a;
                g[j] = 1.5 * s[j];
            }

            for (int j = start + 1; j < end; ++j)
            {
                a = 1.0 - f[j - 1] * e[j];
                if (j != end - 1) f[j] /= a;
                g[j] = (g[j] - g[j - 1] * e[j]) / a;
            }

            for (int j = end - 2; j >= start; --j)
                g[j] = g[j] - f[j] * g[j + 1];

            for (int j = start; j < end; ++j)
                s[j] = g[j];
        }
        return s;
    }

    /// <summary>Native <c>Evaluate</c>: the end values outside the points, a point's own y on it, else the cubic segment.</summary>
    public double Evaluate(double x)
    {
        int count = _x.Length;
        if (x <= _x[0]) return _y[0];
        if (x >= _x[count - 1]) return _y[count - 1];

        int lower = 1, upper = count - 1;
        while (upper > lower)
        {
            int mid = (lower + upper) >> 1;
            if (x == _x[mid]) return _y[mid];
            if (x > _x[mid]) lower = mid + 1;
            else upper = mid;
        }
        int j = lower;
        return EvaluateSegment(x, _x[j - 1], _y[j - 1], _s[j - 1], _x[j], _y[j], _s[j]);
    }

    /// <summary>Native <c>EvaluateSplineSegment</c> (dng_spline.h).</summary>
    private static double EvaluateSegment(double x, double x0, double y0, double s0, double x1, double y1, double s1)
    {
        double a = x1 - x0;
        double b = (x - x0) / a;
        double c = (x1 - x) / a;
        return ((y0 * (2.0 - c + b) + (s0 * a * b)) * (c * c)) +
               ((y1 * (2.0 - b + c) - (s1 * a * c)) * (b * b));
    }
}
