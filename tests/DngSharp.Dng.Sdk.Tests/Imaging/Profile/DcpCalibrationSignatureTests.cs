using DngSharp.Dng.Sdk.Hashing;
using DngSharp.Dng.Sdk.Imaging.Profile;
using DngSharp.Dng.Sdk.IO;
using DngSharp.Dng.Sdk.Tests.TestImages;
using DngSharp.Dng.Sdk.Tiff;
using DngSharp.Dng.Sdk.Writer;

namespace DngSharp.Dng.Sdk.Tests.Imaging.Profile;

/// <summary>
/// A DCP carries its own ProfileCalibrationSignature (0xC6F4). Native compares it with the file's camera
/// signature, so the reader must set it; a DCP without it has the default signature.
/// </summary>
public class DcpCalibrationSignatureTests
{
    /// <summary>A TIFF-shaped file with the DCP magic (RC, 0x4352) and the given profile signature tag.</summary>
    private static byte[] DcpWithSignature(string? signature)
    {
        var px = new ushort[16 * 16 * 3];
        var bytes = SyntheticDngBuilder.BuildLinearRawDng(px, 16, 16, planes: 3, configureIfd: (ifd, be) =>
        {
            if (signature is not null)
                ifd.Entries.Add(TagBuilder.Ascii(DngTagCode.ProfileCalibrationSignature, signature));
        });
        // Little-endian DNG: the magic is at offset 2; a DCP stores 0x4352 there.
        bytes[2] = 0x52;
        bytes[3] = 0x43;
        return bytes;
    }

    [Fact]
    public void Dcp_profile_signature_is_read()
    {
        var profile = DcpProfileReader.Read(DngMemoryStream.Wrap(DcpWithSignature("SIG-A")));

        Assert.Equal(DngFingerprint.MD5("SIG-A"u8), profile.CalibrationSignature);
    }

    [Fact]
    public void Dcp_signature_text_round_trips_through_the_writer()
    {
        var original = DcpProfileReader.Read(DngMemoryStream.Wrap(DcpWithSignature("SIG-A")));

        var memory = new MemoryStream();
        using (var ds = new DngStream(memory, bigEndian: false, leaveOpen: true))
            DcpProfileWriter.Write(ds, original, bigEndian: false);
        var read = DcpProfileReader.Read(DngMemoryStream.Wrap(memory.ToArray()));

        Assert.Equal("SIG-A", read.CalibrationSignatureText);
        Assert.Equal(original.CalibrationSignature, read.CalibrationSignature);
    }

    [Fact]
    public void Dcp_without_signature_has_the_default()
    {
        var profile = DcpProfileReader.Read(DngMemoryStream.Wrap(DcpWithSignature(null)));

        Assert.Equal(default, profile.CalibrationSignature);
    }
}
