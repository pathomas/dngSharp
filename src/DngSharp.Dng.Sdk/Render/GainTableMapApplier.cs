using DngSharp.Dng.Sdk.Imaging.Profile;
using DngSharp.Dng.Sdk.Primitives;

namespace DngSharp.Dng.Sdk.Render;

/// <summary>
/// Applies a profile gain table map to one linear ProPhoto pixel. Mirrors
/// <c>RefBaselineProfileGainTableMap</c> (dng_reference.cpp): the pixel's position in the
/// uncropped image selects a grid cell, its weighted input level selects a table entry,
/// and the gain is a trilinear blend of the eight surrounding samples.
/// </summary>
public static class GainTableMapApplier
{
    /// <summary>
    /// Applies the gain in place. <paramref name="x"/> and <paramref name="y"/> are the
    /// absolute pixel coordinates in the uncropped Stage 3 image; <paramref name="imageArea"/>
    /// is that uncropped bounds. <paramref name="exposureWeightGain"/> is 2^(baseline exposure):
    /// native scales the table weight by it because the map is applied before exposure.
    /// </summary>
    public static void Apply(
        ref double r, ref double g, ref double b,
        int x, int y, DngRect imageArea, double exposureWeightGain,
        GainTableMap map, bool overrange)
    {
        var w = map.InputWeights;
        double min = System.Math.Min(r, System.Math.Min(g, b));
        double max = System.Math.Max(r, System.Math.Max(g, b));

        double weight = w[0] * r + w[1] * g + w[2] * b + w[3] * min + w[4] * max;
        weight *= exposureWeightGain;
        weight = double.IsFinite(weight) ? System.Math.Clamp(weight, 0.0, 1.0) : 0.0;
        if (map.Gamma != 1f) weight = System.Math.Pow(weight, map.Gamma);

        int tableSize = map.NumTablePoints;
        int tableLimit = tableSize - 1;
        double weightScaled = weight * tableSize;
        int w0 = System.Math.Clamp((int)weightScaled, 0, tableLimit);
        int w1 = System.Math.Min(w0 + 1, tableLimit);
        double wf = weightScaled - w0;

        // Normalised position in the uncropped image, at the pixel centre.
        double u = (x + 0.5 - imageArea.L) / imageArea.W;
        double v = (y + 0.5 - imageArea.T) / imageArea.H;
        double xMap = System.Math.Clamp((u - map.OriginH) / map.SpacingH, 0.0, map.PointsH - 1.0);
        double yMap = System.Math.Clamp((v - map.OriginV) / map.SpacingV, 0.0, map.PointsV - 1.0);

        int x0 = (int)xMap;
        int x1 = System.Math.Min(x0 + 1, map.PointsH - 1);
        int y0 = (int)yMap;
        int y1 = System.Math.Min(y0 + 1, map.PointsV - 1);
        double xf = xMap - x0;
        double yf = yMap - y0;

        // Trilinear: table entry, then column, then row.
        double g00 = Lerp(map.Entry(y0, x0, w0), map.Entry(y0, x0, w1), wf);
        double g01 = Lerp(map.Entry(y0, x1, w0), map.Entry(y0, x1, w1), wf);
        double g10 = Lerp(map.Entry(y1, x0, w0), map.Entry(y1, x0, w1), wf);
        double g11 = Lerp(map.Entry(y1, x1, w0), map.Entry(y1, x1, w1), wf);
        double gain = Lerp(Lerp(g00, g01, xf), Lerp(g10, g11, xf), yf);

        r *= gain;
        g *= gain;
        b *= gain;

        if (!overrange)
        {
            r = System.Math.Clamp(r, 0.0, 1.0);
            g = System.Math.Clamp(g, 0.0, 1.0);
            b = System.Math.Clamp(b, 0.0, 1.0);
        }
    }

    private static double Lerp(double a, double b, double t) => a + (b - a) * t;
}
