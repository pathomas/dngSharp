using DngSharp.Dng.Sdk.Color;
using DngSharp.Dng.Sdk.Imaging.Profile;

namespace DngSharp.Dng.Sdk.Render;

/// <summary>
/// Fits profile adjustments to a reference image (compare tool T2). The fit minimises the mean CIEDE2000
/// between the render and the reference, over the pixels of the render.
/// </summary>
public static class ProfileFit
{
    /// <summary>
    /// Mean CIEDE2000 between two interleaved RGB8 images of the same size, in sRGB (D65).
    /// </summary>
    public static double MeanDeltaE(byte[] a, byte[] b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        if (a.Length != b.Length) throw new ArgumentException("images differ in size");
        int n = a.Length / 3;
        if (n == 0) throw new ArgumentException("no pixels to compare", nameof(a));

        double sum = 0.0;
        for (int i = 0; i < n; i++)
        {
            int k = i * 3;
            sum += CieLab.DeltaE2000(
                CieLab.FromSrgb8(a[k], a[k + 1], a[k + 2]),
                CieLab.FromSrgb8(b[k], b[k + 1], b[k + 2]));
        }
        return sum / n;
    }

    /// <summary>
    /// The exposure offset (stops) that makes the render of <paramref name="negative"/> closest to
    /// <paramref name="reference"/>, found by golden-section search over [<paramref name="low"/>,
    /// <paramref name="high"/>]. The search assumes the error is unimodal in the offset over that range.
    /// <paramref name="reference"/> must be the same size as the render of <paramref name="negative"/>.
    /// </summary>
    public static double FitExposureOffset(PreparedNegative negative, byte[] reference, double low = -2.0, double high = 2.0, int iterations = 40)
    {
        ArgumentNullException.ThrowIfNull(negative);
        ArgumentNullException.ThrowIfNull(reference);
        if (negative.Profile is null) return 0.0;
        // An HDR profile renders linear light, which the sRGB comparison below would misread.
        if (negative.Profile.DynamicRange == ProfileDynamicRange.HighDynamicRange)
            throw new NotSupportedException("exposure fit is defined for SDR profiles only: the HDR render is linear light");

        double Error(double offset)
        {
            var edited = new ProfileEdits(offset).Apply(negative.Profile);
            var rgb = DngRenderer.RenderRgb8(negative, new RenderSettings(ProfileOverride: edited));
            return MeanDeltaE(rgb, reference);
        }

        const double invPhi = 0.61803398874989484;
        double a = low, b = high;
        double c = b - invPhi * (b - a), d = a + invPhi * (b - a);
        double fc = Error(c), fd = Error(d);
        for (int i = 0; i < iterations; i++)
        {
            if (fc < fd)
            {
                b = d;
                d = c;
                fd = fc;
                c = b - invPhi * (b - a);
                fc = Error(c);
            }
            else
            {
                a = c;
                c = d;
                fc = fd;
                d = a + invPhi * (b - a);
                fd = Error(d);
            }
        }
        return (a + b) / 2;
    }

    /// <summary>
    /// The red and blue white-balance gains (green is 1) that bring the render of <paramref name="negative"/>
    /// closest to <paramref name="reference"/>, at exposure <paramref name="exposure"/>. Found by coordinate
    /// descent: each gain in turn by golden-section search over [<paramref name="low"/>, <paramref name="high"/>]
    /// on the log scale, for <paramref name="sweeps"/> rounds.
    /// </summary>
    public static (double Red, double Blue) FitWhiteBalance(PreparedNegative negative, byte[] reference,
        double exposure = 0.0, double low = 0.5, double high = 2.0, int sweeps = 3)
    {
        ArgumentNullException.ThrowIfNull(negative);
        ArgumentNullException.ThrowIfNull(reference);
        if (negative.Profile is not { } profile) return (1.0, 1.0);

        double red = 1.0, blue = 1.0;
        double Error(double r, double b)
        {
            var edits = new ProfileEdits(exposure, r, b);
            var gained = edits.ApplyGains(negative);
            var rgb = DngRenderer.RenderRgb8(gained, new RenderSettings(ProfileOverride: edits.Apply(profile)));
            return MeanDeltaE(rgb, reference);
        }

        for (int s = 0; s < sweeps; s++)
        {
            double fixedBlue = blue;
            red = System.Math.Exp(GoldenSection(x => Error(System.Math.Exp(x), fixedBlue), System.Math.Log(low), System.Math.Log(high), 30));
            double fixedRed = red;
            blue = System.Math.Exp(GoldenSection(x => Error(fixedRed, System.Math.Exp(x)), System.Math.Log(low), System.Math.Log(high), 30));
        }
        return (red, blue);
    }

    /// <summary>Golden-section minimum of <paramref name="f"/> over [<paramref name="a"/>, <paramref name="b"/>].</summary>
    private static double GoldenSection(Func<double, double> f, double a, double b, int iterations)
    {
        const double invPhi = 0.61803398874989484;
        double c = b - invPhi * (b - a), d = a + invPhi * (b - a);
        double fc = f(c), fd = f(d);
        for (int i = 0; i < iterations; i++)
        {
            if (fc < fd)
            {
                b = d; d = c; fd = fc;
                c = b - invPhi * (b - a); fc = f(c);
            }
            else
            {
                a = c; c = d; fc = fd;
                d = a + invPhi * (b - a); fd = f(d);
            }
        }
        return (a + b) / 2;
    }
}
