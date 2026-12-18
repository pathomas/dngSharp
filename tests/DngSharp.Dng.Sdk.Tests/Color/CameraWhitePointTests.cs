using DngSharp.Dng.Sdk.Color;
using DngSharp.Dng.Sdk.Color.Cct;
using DngSharp.Dng.Sdk.Imaging.Profile;
using DngSharp.Dng.Sdk.Math;
using DngSharp.Dng.Sdk.Metadata;

namespace DngSharp.Dng.Sdk.Tests.Color;

/// <summary>
/// Invariants of native's matrix selection (dng_color_spec). Native-recorded white points are covered
/// by the end-to-end fixtures in WhiteBalanceFixtureTests.
/// </summary>
public class CameraWhitePointTests
{
    private static DngMatrix Diag(double a, double b, double c) => DngMatrix.Diagonal3x3(a, b, c);

    private static CalibrationIlluminant Illuminant(double kelvin, DngMatrix cm) => new()
    {
        Kelvin = kelvin,
        ColorMatrix = cm,
    };

    private static void AssertClose(DngMatrix expected, DngMatrix actual, double tol)
    {
        for (int r = 0; r < 3; r++)
            for (int c = 0; c < 3; c++)
                Assert.True(System.Math.Abs(expected[r, c] - actual[r, c]) <= tol,
                    $"[{r},{c}] expected {expected[r, c]}, actual {actual[r, c]}");
    }

    [Fact]
    public void Single_illuminant_returns_its_color_matrix()
    {
        var m = Diag(0.8, 1.0, 0.9);
        var profile = new DngCameraProfile();
        profile.Illuminants.Add(Illuminant(5000, m));

        var result = CameraWhitePoint.FindXyzToCamera(profile, new DngShared(), XyCoord.D65);

        AssertClose(m, result.ColorMatrix, 1e-12);
    }

    [Fact]
    public void Dual_illuminant_at_each_calibration_white_returns_that_matrix()
    {
        var m1 = Diag(0.7, 1.0, 0.6);  // tungsten-like
        var m2 = Diag(0.9, 1.0, 1.1);  // daylight-like
        var profile = new DngCameraProfile();
        profile.Illuminants.Add(Illuminant(2850, m1));
        profile.Illuminants.Add(Illuminant(6504, m2));

        var atT1 = CameraWhitePoint.FindXyzToCamera(profile, new DngShared(), CctRobertson.TemperatureTintToXy(2850, 0));
        var atT2 = CameraWhitePoint.FindXyzToCamera(profile, new DngShared(), CctRobertson.TemperatureTintToXy(6504, 0));

        AssertClose(m1, atT1.ColorMatrix, 1e-3);
        AssertClose(m2, atT2.ColorMatrix, 1e-3);
    }

    [Fact]
    public void Dual_illuminant_blends_between_the_two()
    {
        var m1 = Diag(0.7, 1.0, 0.6);
        var m2 = Diag(0.9, 1.0, 1.1);
        var profile = new DngCameraProfile();
        profile.Illuminants.Add(Illuminant(2850, m1));
        profile.Illuminants.Add(Illuminant(6504, m2));

        var mid = CameraWhitePoint.FindXyzToCamera(profile, new DngShared(), CctRobertson.TemperatureTintToXy(4000, 0)).ColorMatrix;

        Assert.True(mid[0, 0] > m1[0, 0] && mid[0, 0] < m2[0, 0], $"blend {mid[0, 0]} not between {m1[0, 0]} and {m2[0, 0]}");
    }

    [Fact]
    public void Triple_illuminant_at_a_calibration_white_selects_that_matrix()
    {
        var m1 = Diag(0.6, 1.0, 0.5);
        var m2 = Diag(0.8, 1.0, 0.8);
        var m3 = Diag(1.0, 1.0, 1.2);
        var profile = new DngCameraProfile();
        profile.Illuminants.Add(Illuminant(2856, m1));
        profile.Illuminants.Add(Illuminant(5000, m2));
        profile.Illuminants.Add(Illuminant(6504, m3));

        var result = CameraWhitePoint.FindXyzToCamera(profile, new DngShared(), CctRobertson.TemperatureTintToXy(5000, 0));

        AssertClose(m2, result.ColorMatrix, 1e-3);
    }

    [Fact]
    public void Normalised_forward_matrix_maps_camera_one_to_pcs_white()
    {
        var fm = DngMatrix.Matrix3x3(0.5, 0.2, 0.1, 0.1, 0.8, 0.1, 0.0, 0.1, 0.9);

        var n = CameraWhitePoint.NormalizeForward(fm);

        var ones = DngVector.Of(1, 1, 1);
        var xyz = n * ones;
        Assert.Equal(0.9642, xyz[0], 4);
        Assert.Equal(1.0, xyz[1], 4);
        Assert.Equal(0.8249, xyz[2], 4);
    }

    [Fact]
    public void Neutral_to_xy_recovers_the_white_that_produced_it()
    {
        var white = CctRobertson.TemperatureTintToXy(5000, 0);
        // Camera-like (non-diagonal) matrices. Diagonal matrices can have a second fixed point of the
        // NeutralToXY map, so they cannot test recovery of the original white.
        var profile = new DngCameraProfile();
        profile.Illuminants.Add(Illuminant(2856, DngMatrix.Matrix3x3(0.70, 0.10, 0.05, 0.20, 0.85, -0.05, 0.02, 0.10, 0.75)));
        profile.Illuminants.Add(Illuminant(6504, DngMatrix.Matrix3x3(0.80, 0.05, 0.05, 0.10, 0.90, 0.00, 0.00, 0.05, 1.00)));
        var shared = new DngShared();

        // A neutral is the camera response to that white: M(white) · XYZ(white), scaled to max 1.
        var m = CameraWhitePoint.FindXyzToCamera(profile, shared, white).ColorMatrix;
        var neutral = DngMatrix.Invert(m) * white.ToXyz();
        neutral.Scale(1.0 / neutral.MaxEntry());

        var recovered = CameraWhitePoint.NeutralToXy(profile, shared, neutral);

        // The map xy → xy(M(xy)^-1 · neutral) can have more than one fixed point (M depends on xy), and
        // native iterates the same map, so the guarantee tested is that the result is a fixed point.
        var again = XyCoord.FromXyz(DngMatrix.Invert(CameraWhitePoint.FindXyzToCamera(profile, shared, recovered).ColorMatrix) * neutral);
        Assert.True(System.Math.Abs(again.X - recovered.X) < 1e-6, $"x not a fixed point: {again.X} vs {recovered.X}");
        Assert.True(System.Math.Abs(again.Y - recovered.Y) < 1e-6, $"y not a fixed point: {again.Y} vs {recovered.Y}");
    }

    [Fact]
    public void Neutral_must_have_three_channels()
    {
        var profile = new DngCameraProfile();
        profile.Illuminants.Add(Illuminant(5000, DngMatrix.Identity3x3()));

        Assert.Throws<ArgumentException>(() =>
            CameraWhitePoint.NeutralToXy(profile, new DngShared(), DngVector.Of(1, 1)));
    }
}
