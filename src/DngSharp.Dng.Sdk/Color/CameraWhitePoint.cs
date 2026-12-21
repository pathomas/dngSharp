using DngSharp.Dng.Sdk.Color.Cct;
using DngSharp.Dng.Sdk.Imaging.Profile;
using DngSharp.Dng.Sdk.Math;
using DngSharp.Dng.Sdk.Metadata;

namespace DngSharp.Dng.Sdk.Color;

/// <summary>
/// Port of <c>dng_color_spec</c>'s matrix selection: <c>FindXYZtoCamera</c> (single, dual and
/// triple illuminant), <c>NeutralToXY</c>, and <c>dng_camera_profile::NormalizeForwardMatrix</c>.
/// Matrices are interpolated at a white point, not at an estimated Kelvin, as native does.
/// </summary>
public static class CameraWhitePoint
{
    /// <summary>D50 PCS white as XYZ (native <c>PCStoXYZ</c> = XYtoXYZ(D50)).</summary>
    private static readonly DngVector PcsWhiteXyz = XyCoord.D50.ToXyz();

    private const int MaxNeutralPasses = 30;
    private const double NeutralConvergence = 1.0e-7;

    /// <summary>Matrices at a white point. Color matrices already include AnalogBalance × CameraCalibration.</summary>
    public readonly record struct Interpolated(DngMatrix ColorMatrix, DngMatrix? ForwardMatrix, DngMatrix? CameraCalibration);

    /// <summary>
    /// Native <c>dng_camera_profile::NormalizeForwardMatrix</c>: <c>diag(PCS) · inv(diag(m·1)) · m</c>.
    /// </summary>
    public static DngMatrix NormalizeForward(DngMatrix m)
    {
        if (m.IsEmpty) return m;
        var ones = new DngVector(m.Cols);
        for (int i = 0; i < m.Cols; i++) ones[i] = 1.0;
        var xyz = m * ones;

        var result = new DngMatrix(m.Rows, m.Cols);
        for (int r = 0; r < m.Rows; r++)
            for (int c = 0; c < m.Cols; c++)
                result[r, c] = PcsWhiteXyz[r] / xyz[r] * m[r, c];
        return result;
    }

    /// <summary>
    /// Native <c>dng_color_spec::FindXYZtoCamera</c>: interpolated XYZ→camera color matrix (with
    /// AnalogBalance × CameraCalibration applied), forward matrix and camera calibration at <paramref name="white"/>.
    /// </summary>
    public static Interpolated FindXyzToCamera(DngCameraProfile profile, DngShared shared, XyCoord white)
    {
        // Native uses only illuminants that carry a ColorMatrix, in profile order.
        var all = profile.Illuminants.Where(i => i.ColorMatrix is not null).ToList();
        if (all.Count == 0)
            throw new ArgumentException("CameraWhitePoint: profile has no ColorMatrix.", nameof(profile));

        // Native's single-illuminant model (dng_color_spec constructor): one illuminant, or a first two whose
        // temperature is unknown (<= 0) or equal, even with a third matrix. Only the first matrix is used. Otherwise
        // a third matrix gives the triple model, whatever its light source.
        bool firstTwoValid = all.Count >= 2 && all[0].Kelvin > 0.0 && all[1].Kelvin > 0.0 && all[0].Kelvin != all[1].Kelvin;
        List<CalibrationIlluminant> used;
        if (!firstTwoValid)
            used = [all[0]];
        else
            used = all.OrderBy(i => i.Kelvin).ToList();

        // Native applies CameraCalibration only when the file's signature matches the profile's.
        bool calibrationApplies = shared.CameraCalibrationSignature == profile.CalibrationSignature;
        var ab = AnalogBalanceMatrix(shared);

        var colorMatrices = new DngMatrix[used.Count];
        var forwardMatrices = new DngMatrix?[used.Count];
        var calibrations = new DngMatrix[used.Count];
        for (int i = 0; i < used.Count; i++)
        {
            var ill = used[i];
            var cc = calibrationApplies && ill.CameraCalibration is { } ccm ? ccm : DngMatrix.Identity3x3();
            calibrations[i] = cc;
            colorMatrices[i] = ab * cc * ill.ColorMatrix!;
            forwardMatrices[i] = ill.ForwardMatrix is { } fm ? NormalizeForward(fm) : null;
        }

        if (used.Count == 1)
            return new Interpolated(colorMatrices[0], forwardMatrices[0], calibrations[0]);

        if (used.Count == 2)
        {
            double t1 = used[0].Kelvin, t2 = used[1].Kelvin;
            double temp = CctRobertson.XyToTemperatureTint(white).Kelvin;
            double g = DualWeight(temp, t1, t2);
            return new Interpolated(
                Blend(g, colorMatrices[0], colorMatrices[1]),
                BlendOptional(g, forwardMatrices[0], forwardMatrices[1]),
                Blend(g, calibrations[0], calibrations[1]));
        }

        // Triple: weights from the white point's (1/temperature, tint) position relative to each illuminant.
        var weights = TripleWeights(white, used);
        var cmSum = new DngMatrix(3, 3);
        var calSum = new DngMatrix(3, 3);
        var fmSum = new DngMatrix(3, 3);
        bool hasForward = forwardMatrices.All(f => f is not null);
        for (int i = 0; i < 3; i++)
        {
            cmSum = cmSum + weights[i] * colorMatrices[i];
            calSum = calSum + weights[i] * calibrations[i];
            if (hasForward) fmSum = fmSum + weights[i] * forwardMatrices[i]!;
        }
        return new Interpolated(cmSum, hasForward ? fmSum : null, calSum);
    }

    /// <summary>
    /// Native <c>dng_color_spec::NeutralToXY</c>: the white point whose matrix maps the camera neutral
    /// back to that white. Fixed-point iteration from D50, at most 30 passes.
    /// </summary>
    public static XyCoord NeutralToXy(DngCameraProfile profile, DngShared shared, DngVector neutral)
    {
        if (neutral.Count != 3)
            throw new ArgumentException("CameraWhitePoint: neutral must have 3 channels.", nameof(neutral));

        var last = XyCoord.D50;
        for (int pass = 0; pass < MaxNeutralPasses; pass++)
        {
            var xyzToCamera = FindXyzToCamera(profile, shared, last).ColorMatrix;
            var next = XyCoord.FromXyz(DngMatrix.Invert(xyzToCamera) * neutral);

            if (System.Math.Abs(next.X - last.X) + System.Math.Abs(next.Y - last.Y) < NeutralConvergence)
                return next;

            // Two-value oscillation: average the last two estimates on the final pass.
            if (pass == MaxNeutralPasses - 1)
                next = new XyCoord((last.X + next.X) * 0.5, (last.Y + next.Y) * 0.5);

            last = next;
        }
        return last;
    }

    public static DngMatrix AnalogBalanceMatrix(DngShared shared) =>
        shared.AnalogBalance is { } ab && ab.Count >= 3
            ? DngMatrix.Diagonal3x3(ab[0], ab[1], ab[2])
            : DngMatrix.Identity3x3();

    /// <summary>
    /// Native <c>MapWhiteMatrix</c>: the linearised Bradford adaptation from <paramref name="from"/> to
    /// <paramref name="to"/>, with per-channel scaling limited to [0.1, 10].
    /// </summary>
    public static DngMatrix MapWhiteMatrix(XyCoord from, XyCoord to)
    {
        var mb = DngMatrix.Matrix3x3(
             0.8951,  0.2664, -0.1614,
            -0.7502,  1.7135,  0.0367,
             0.0389, -0.0685,  1.0296);
        var w1 = mb * from.ToXyz();
        var w2 = mb * to.ToXyz();

        var a = new DngMatrix(3, 3);
        for (int i = 0; i < 3; i++)
        {
            double s1 = System.Math.Max(w1[i], 0.0);
            double s2 = System.Math.Max(w2[i], 0.0);
            a[i, i] = System.Math.Clamp(s1 > 0.0 ? s2 / s1 : 10.0, 0.1, 10.0);
        }
        return DngMatrix.Invert(mb) * a * mb;
    }

    /// <summary>
    /// Native camera-to-PCS when the profile has no forward matrix:
    /// <c>pcsToCamera = colorMatrix × MapWhiteMatrix(D50 → white)</c>, scaled so the PCS white reaches
    /// camera saturation first, then inverted.
    /// </summary>
    public static DngMatrix CameraToPcsFromColorMatrix(DngMatrix colorMatrix, XyCoord white)
    {
        var pcsToCamera = colorMatrix * MapWhiteMatrix(XyCoord.D50, white);
        double scale = (pcsToCamera * PcsWhiteXyz).MaxEntry();
        if (scale == 0.0)
            throw new InvalidOperationException("CameraWhitePoint: degenerate colour matrix.");
        return DngMatrix.Invert((1.0 / scale) * pcsToCamera);
    }

    /// <summary>Native dual-illuminant weight: 1 at or below T1, 0 at or above T2, linear in 1/T between.</summary>
    private static double DualWeight(double temp, double t1, double t2)
    {
        if (temp <= t1) return 1.0;
        if (temp >= t2) return 0.0;
        return (1.0 / temp - 1.0 / t2) / (1.0 / t1 - 1.0 / t2);
    }

    private static DngMatrix Blend(double g, DngMatrix a, DngMatrix b)
    {
        if (g >= 1.0) return a;
        if (g <= 0.0) return b;
        return g * a + (1.0 - g) * b;
    }

    private static DngMatrix? BlendOptional(double g, DngMatrix? a, DngMatrix? b)
    {
        if (a is not null && b is not null) return Blend(g, a, b);
        return a ?? b;
    }

    /// <summary>
    /// Native <c>CalculateTripleIlluminantWeights</c>: squared distances in (tint/200, 1500/T) space,
    /// inverse-distance normalised, smoothed, small weights suppressed, renormalised.
    /// </summary>
    /// <summary>
    /// Native <c>CalculateTripleIlluminantWeights</c> for three calibration illuminants, in the order given: the
    /// weights native uses for the colour matrices and for <c>HueSatMapForWhite_Triple</c>.
    /// </summary>
    public static (double W1, double W2, double W3) TripleIlluminantWeights(
        XyCoord white, CalibrationIlluminant first, CalibrationIlluminant second, CalibrationIlluminant third)
    {
        var w = TripleWeights(white, [first, second, third]);
        return (w[0], w[1], w[2]);
    }

    private static double[] TripleWeights(XyCoord white, List<CalibrationIlluminant> illuminants)
    {
        var (pt, pt1, pt2, pt3) = (
            MapPoint(white),
            MapPoint(IlluminantWhite(illuminants[0])),
            MapPoint(IlluminantWhite(illuminants[1])),
            MapPoint(IlluminantWhite(illuminants[2])));

        var w = new double[3];
        w[0] = 1.0 / (Distance2(pt, pt1) + 1.0e-8);
        w[1] = 1.0 / (Distance2(pt, pt2) + 1.0e-8);
        w[2] = 1.0 / (Distance2(pt, pt3) + 1.0e-8);
        double sum = w[0] + w[1] + w[2];
        for (int i = 0; i < 3; i++) w[i] = SmoothStep(w[i] / sum);

        const double minWeight = 0.02;
        double scale = 1.0 / (1.0 - minWeight);
        for (int i = 0; i < 3; i++) w[i] = System.Math.Clamp((w[i] - minWeight) * scale, 0.0, 1.0);
        sum = w[0] + w[1] + w[2];
        w[0] /= sum;
        w[1] /= sum;
        w[2] = System.Math.Max(1.0 - w[0] - w[1], 0.0);
        return w;
    }

    private static (double Tint, double Temp) MapPoint(XyCoord xy)
    {
        var (kelvin, tint) = CctRobertson.XyToTemperatureTint(xy);
        return (tint / 200.0, System.Math.Min(1500.0 / kelvin, 1.0));
    }

    private static double Distance2((double Tint, double Temp) a, (double Tint, double Temp) b)
    {
        double dv = a.Tint - b.Tint, dh = a.Temp - b.Temp;
        return dv * dv + dh * dh;
    }

    private static double SmoothStep(double x) => x * x * (3.0 - 2.0 * x);

    /// <summary>The illuminant's white point; when the profile does not state one, the Kelvin's chromaticity on the Planckian locus.</summary>
    private static XyCoord IlluminantWhite(CalibrationIlluminant ill) =>
        ill.WhitePoint.IsValid ? ill.WhitePoint : CctRobertson.TemperatureTintToXy(ill.Kelvin, 0.0);
}
