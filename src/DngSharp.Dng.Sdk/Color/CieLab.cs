namespace DngSharp.Dng.Sdk.Color;

/// <summary>CIE L*a*b* color value.</summary>
public readonly record struct Lab(double L, double A, double B);

/// <summary>
/// CIE L*a*b* conversion and CIEDE2000 color difference. Used by golden
/// render comparisons and the profile-compare tool.
/// </summary>
public static class CieLab
{
    // sRGB (D65) linear RGB → XYZ matrix, derived from the sRGB primaries and
    // D65 white (Lindbloom). White is normalised by the row sums below, so the
    // exact coefficients only affect color values, not white's L=100 / a=b=0.
    private static readonly double[,] SrgbToXyz =
    {
        { 0.4124564, 0.3575761, 0.1804375 },
        { 0.2126729, 0.7151522, 0.0721750 },
        { 0.0193339, 0.1191920, 0.9503041 },
    };

    private const double Epsilon = 216.0 / 24389.0;   // (6/29)^3
    private const double Kappa = 24389.0 / 27.0;      // 29^3 / 27

    /// <summary>sRGB 8-bit value → L*a*b* relative to the D65 white point.</summary>
    public static Lab FromSrgb8(byte r, byte g, byte b)
    {
        double lr = SrgbToLinear(r / 255.0);
        double lg = SrgbToLinear(g / 255.0);
        double lb = SrgbToLinear(b / 255.0);

        double x = SrgbToXyz[0, 0] * lr + SrgbToXyz[0, 1] * lg + SrgbToXyz[0, 2] * lb;
        double y = SrgbToXyz[1, 0] * lr + SrgbToXyz[1, 1] * lg + SrgbToXyz[1, 2] * lb;
        double z = SrgbToXyz[2, 0] * lr + SrgbToXyz[2, 1] * lg + SrgbToXyz[2, 2] * lb;

        // Normalise against the matrix's own white (its row sums), so that
        // sRGB white maps to exactly L=100, a=b=0.
        double wx = SrgbToXyz[0, 0] + SrgbToXyz[0, 1] + SrgbToXyz[0, 2];
        double wy = SrgbToXyz[1, 0] + SrgbToXyz[1, 1] + SrgbToXyz[1, 2];
        double wz = SrgbToXyz[2, 0] + SrgbToXyz[2, 1] + SrgbToXyz[2, 2];
        return LabFromWhite(x, y, z, wx, wy, wz);
    }

    /// <summary>XYZ (any scale) → L*a*b* relative to the given white chromaticity.</summary>
    public static Lab FromXyz(double x, double y, double z, XyCoord white)
    {
        var w = white.ToXyz(); // unit luminance
        return LabFromWhite(x, y, z, w[0], w[1], w[2]);
    }

    private static Lab LabFromWhite(double x, double y, double z, double wx, double wy, double wz)
    {
        double fx = F(x / wx);
        double fy = F(y / wy);
        double fz = F(z / wz);

        return new Lab(
            116.0 * fy - 16.0,
            500.0 * (fx - fy),
            200.0 * (fy - fz));
    }

    /// <summary>CIEDE2000 color difference with kL = kC = kH = 1.</summary>
    public static double DeltaE2000(Lab c1, Lab c2)
    {
        const double pow25to7 = 6103515625.0; // 25^7

        double c1Ab = System.Math.Sqrt(c1.A * c1.A + c1.B * c1.B);
        double c2Ab = System.Math.Sqrt(c2.A * c2.A + c2.B * c2.B);
        double cBar = 0.5 * (c1Ab + c2Ab);
        double cBar7 = System.Math.Pow(cBar, 7.0);
        double g = 0.5 * (1.0 - System.Math.Sqrt(cBar7 / (cBar7 + pow25to7)));

        double a1p = (1.0 + g) * c1.A;
        double a2p = (1.0 + g) * c2.A;
        double c1p = System.Math.Sqrt(a1p * a1p + c1.B * c1.B);
        double c2p = System.Math.Sqrt(a2p * a2p + c2.B * c2.B);
        double h1p = c1p == 0.0 ? 0.0 : HueDegrees(c1.B, a1p);
        double h2p = c2p == 0.0 ? 0.0 : HueDegrees(c2.B, a2p);

        double dLp = c2.L - c1.L;
        double dCp = c2p - c1p;

        double dhp = 0.0;
        if (c1p * c2p != 0.0)
        {
            dhp = h2p - h1p;
            if (dhp > 180.0) dhp -= 360.0;
            else if (dhp < -180.0) dhp += 360.0;
        }
        double dHp = 2.0 * System.Math.Sqrt(c1p * c2p) * System.Math.Sin(Rad(dhp / 2.0));

        double lBarP = 0.5 * (c1.L + c2.L);
        double cBarP = 0.5 * (c1p + c2p);

        double hBarP;
        if (c1p * c2p == 0.0)
            hBarP = h1p + h2p;
        else if (System.Math.Abs(h1p - h2p) <= 180.0)
            hBarP = 0.5 * (h1p + h2p);
        else if (h1p + h2p < 360.0)
            hBarP = 0.5 * (h1p + h2p + 360.0);
        else
            hBarP = 0.5 * (h1p + h2p - 360.0);

        double t = 1.0
            - 0.17 * System.Math.Cos(Rad(hBarP - 30.0))
            + 0.24 * System.Math.Cos(Rad(2.0 * hBarP))
            + 0.32 * System.Math.Cos(Rad(3.0 * hBarP + 6.0))
            - 0.20 * System.Math.Cos(Rad(4.0 * hBarP - 63.0));

        double dTheta = 30.0 * System.Math.Exp(-System.Math.Pow((hBarP - 275.0) / 25.0, 2.0));
        double cBarP7 = System.Math.Pow(cBarP, 7.0);
        double rC = 2.0 * System.Math.Sqrt(cBarP7 / (cBarP7 + pow25to7));

        double lDev = lBarP - 50.0;
        double sL = 1.0 + 0.015 * lDev * lDev / System.Math.Sqrt(20.0 + lDev * lDev);
        double sC = 1.0 + 0.045 * cBarP;
        double sH = 1.0 + 0.015 * cBarP * t;
        double rT = -System.Math.Sin(Rad(2.0 * dTheta)) * rC;

        double termL = dLp / sL;
        double termC = dCp / sC;
        double termH = dHp / sH;
        return System.Math.Sqrt(termL * termL + termC * termC + termH * termH
                                + rT * termC * termH);
    }

    private static double SrgbToLinear(double c) =>
        c <= 0.04045 ? c / 12.92 : System.Math.Pow((c + 0.055) / 1.055, 2.4);

    private static double F(double t) =>
        t > Epsilon ? System.Math.Cbrt(t) : (Kappa * t + 16.0) / 116.0;

    private static double HueDegrees(double b, double a)
    {
        double h = System.Math.Atan2(b, a) * 180.0 / System.Math.PI;
        return h < 0.0 ? h + 360.0 : h;
    }

    private static double Rad(double deg) => deg * System.Math.PI / 180.0;
}
