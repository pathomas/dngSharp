using DngSharp.Dng.Sdk.Container;
using DngSharp.Dng.Sdk.IO;
using DngSharp.Dng.Sdk.Imaging.Profile;
using DngSharp.Dng.Sdk.Metadata;
using DngSharp.Dng.Sdk.Tests.TestImages;
using DngSharp.Dng.Sdk.Tiff;
using DngSharp.Dng.Sdk.Writer;

namespace DngSharp.Dng.Sdk.Tests.Imaging.Profile;

/// <summary>
/// The calibration signatures are ASCII tags (0xC6F3, 0xC6F4). They must reach the shared metadata and the
/// embedded profile, or the camera calibration gate never closes.
/// </summary>
public class CalibrationSignatureTests
{
    private static (DngCameraProfile? Profile, DngShared Shared) ReadSignatures(string? cameraSig, string? profileSig)
    {
        var px = new ushort[16 * 16 * 3];
        var dng = SyntheticDngBuilder.BuildLinearRawDng(px, 16, 16, planes: 3, configureIfd: (ifd, be) =>
        {
            if (cameraSig is not null) ifd.Entries.Add(TagBuilder.Ascii(DngTagCode.CameraCalibrationSignature, cameraSig));
            if (profileSig is not null) ifd.Entries.Add(TagBuilder.Ascii(DngTagCode.ProfileCalibrationSignature, profileSig));
        });
        using var stream = DngMemoryStream.Wrap(dng);
        var container = DngContainer.Parse(stream);
        var shared = new DngShared();
        var profile = CameraProfileReader.Read(stream, container.TopLevelIfds[0], container.Header.BigEndian, shared);
        return (profile, shared);
    }

    [Fact]
    public void Matching_signatures_are_equal_on_shared_and_profile()
    {
        var (profile, shared) = ReadSignatures("SIG-A", "SIG-A");

        Assert.Equal(shared.CameraCalibrationSignature, shared.ProfileCalibrationSignature);
        Assert.Equal(shared.ProfileCalibrationSignature, profile?.CalibrationSignature);
    }

    [Fact]
    public void Different_camera_signature_does_not_match_the_profile()
    {
        var (profile, shared) = ReadSignatures("SIG-B", "SIG-A");

        Assert.NotEqual(shared.CameraCalibrationSignature, profile?.CalibrationSignature);
    }

    [Fact]
    public void Absent_signatures_are_default_and_equal()
    {
        var (profile, shared) = ReadSignatures(null, null);

        Assert.Equal(default, shared.CameraCalibrationSignature);
        Assert.Equal(shared.CameraCalibrationSignature, profile?.CalibrationSignature ?? default);
    }
}
