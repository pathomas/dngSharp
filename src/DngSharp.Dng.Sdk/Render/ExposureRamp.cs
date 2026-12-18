namespace DngSharp.Dng.Sdk.Render;

/// <summary>
/// Exposure and shadow ramp applied per channel before the tone curve.
/// Mirrors <c>dng_function_exposure_ramp</c> (<c>dng_render.cpp</c>): zero
/// below the black point, a quadratic rounding around it, then a straight
/// segment that maps <c>white</c> to 1.
/// </summary>
public sealed class ExposureRamp
{
    private readonly double _slope;
    private readonly double _black;
    private readonly double _radius;
    private readonly double _qScale;
    private readonly bool _supportOverrange;

    /// <summary>Ramp slope (1 / (white - black)); 0 when the inputs were degenerate.</summary>
    public double Slope => _slope;
    /// <summary>Black point.</summary>
    public double Black => _black;
    /// <summary>Rounding radius around the black point.</summary>
    public double Radius => _radius;
    /// <summary>Quadratic scale of the rounding segment.</summary>
    public double QScale => _qScale;
    /// <summary>True when values above 1 are kept.</summary>
    public bool SupportOverrange => _supportOverrange;

    /// <param name="white">Input value that maps to 1.0.</param>
    /// <param name="black">Input value at the black point (the ramp starts here).</param>
    /// <param name="minBlack">Upper bound source for the rounding radius (native passes black).</param>
    /// <param name="supportOverrange">When false, outputs are clamped to 1.0.</param>
    public ExposureRamp(double white, double black, double minBlack, bool supportOverrange)
    {
        _black = black;
        _supportOverrange = supportOverrange;

        // Require finite, ordered inputs. Anything else leaves the ramp
        // degenerate (Evaluate is 0 below black and the identity slope above),
        // matching native's CR-4208475 hygiene.
        const double kMaxCurveX = 0.5;        // fraction of minBlack
        const double kMaxCurveY = 1.0 / 16.0; // fraction of white
        if (double.IsFinite(white) && double.IsFinite(black) && double.IsFinite(minBlack) && white > black)
        {
            double denom = white - black;
            double slope = 1.0 / denom;
            if (double.IsFinite(denom) && double.IsFinite(slope))
            {
                _slope = slope;
                _radius = System.Math.Min(kMaxCurveX * minBlack, kMaxCurveY / _slope);
                _qScale = _radius > 0.0 ? _slope / (4.0 * _radius) : 0.0;
            }
        }
    }

    /// <summary>Apply the ramp to one channel value.</summary>
    public double Evaluate(double x)
    {
        if (x <= _black - _radius)
            return 0.0;

        if (x >= _black + _radius)
        {
            double y = (x - _black) * _slope;
            if (!_supportOverrange)
                y = System.Math.Min(y, 1.0);
            return y;
        }

        double t = x - (_black - _radius);
        return _qScale * t * t;
    }
}

/// <summary>
/// Darkening for negative exposure, applied before the tone curve. Mirrors
/// <c>dng_function_exposure_tone</c>: a NOP when the exposure
/// is non-negative; otherwise linear below 0.25 and a quadratic that keeps
/// pure white at white above.
/// </summary>
public sealed class ExposureTone
{
    private readonly bool _isNop;
    private readonly double _slope;
    private readonly double _a;
    private readonly double _b;
    private readonly double _c;

    /// <summary>True when the exposure is non-negative, so the function is the identity.</summary>
    public bool IsNop => _isNop;
    /// <summary>Linear segment slope (2^exposure).</summary>
    public double Slope => _slope;
    /// <summary>Quadratic coefficient a.</summary>
    public double A => _a;
    /// <summary>Quadratic coefficient b.</summary>
    public double B => _b;
    /// <summary>Quadratic coefficient c.</summary>
    public double C => _c;

    /// <param name="exposure">Net exposure in stops (baseline plus user exposure).</param>
    public ExposureTone(double exposure)
    {
        _isNop = exposure >= 0.0;
        if (_isNop) return;

        _slope = System.Math.Pow(2.0, exposure);
        _a = 16.0 / 9.0 * (1.0 - _slope);
        _b = _slope - 0.5 * _a;
        _c = 1.0 - _a - _b;
    }

    public double Evaluate(double x)
    {
        if (_isNop) return x;
        return x <= 0.25 ? x * _slope : (_a * x + _b) * x + _c;
    }
}
