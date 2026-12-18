using DngSharp.Dng.Sdk.Color;
using DngSharp.Dng.Sdk.Imaging.Profile;
using DngSharp.Dng.Sdk.Math;
using DngSharp.Dng.Sdk.Metadata;
using DngSharp.Dng.Sdk.Render;

namespace DngSharp.Dng.Sdk.Tests.Render;

/// <summary>
/// With no white tag, native renders at D55 (dng_render.cpp: SetWhiteXY(D55_xy_coord())). A file with
/// no neutral and no AsShotWhiteXY therefore resolves exactly as the D55 formula does.
/// </summary>
public class WhitePointSelectionTests
{
    private static DngCameraProfile ColorMatrixOnly()
    {
        var profile = new DngCameraProfile();
        profile.Illuminants.Add(new CalibrationIlluminant
        {
            Kelvin = 6500,
            WhitePoint = XyCoord.D65,
            ColorMatrix = DngMatrix.Matrix3x3(0.8, 0.1, 0.05, 0.2, 0.7, 0.1, 0.0, 0.1, 0.9),
        });
        return profile;
    }

    [Fact]
    public void No_white_tag_resolves_as_d55()
    {
        var profile = ColorMatrixOnly();
        var shared = new DngShared();

        var resolved = Stage3Renderer.ResolveCameraToXyzD50(profile, shared);

        var expected = CameraWhitePoint.CameraToPcsFromColorMatrix(
            CameraWhitePoint.FindXyzToCamera(profile, shared, XyCoord.D55).ColorMatrix, XyCoord.D55);
        for (int r = 0; r < 3; r++)
            for (int c = 0; c < 3; c++)
                Assert.True(System.Math.Abs(expected[r, c] - resolved[r, c]) < 1e-12, $"[{r},{c}]");
    }

    [Fact]
    public void Empty_profile_resolves_to_identity()
    {
        var resolved = Stage3Renderer.ResolveCameraToXyzD50(null, new DngShared());

        for (int r = 0; r < 3; r++)
            for (int c = 0; c < 3; c++)
                Assert.Equal(r == c ? 1.0 : 0.0, resolved[r, c], 12);
    }
}
