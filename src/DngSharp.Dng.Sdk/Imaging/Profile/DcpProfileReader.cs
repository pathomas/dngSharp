using DngSharp.Dng.Sdk.Errors;
using DngSharp.Dng.Sdk.IO;
using DngSharp.Dng.Sdk.Tiff;
using DngSharp.Dng.Sdk.Container;

namespace DngSharp.Dng.Sdk.Imaging.Profile;

/// <summary>
/// Reads a standalone Adobe camera profile (<c>.dcp</c>). A DCP is a TIFF-like
/// container: byte order <c>II</c> or <c>MM</c>, the magic <c>0x4352</c> (<c>RC</c>)
/// where TIFF has 42, and a 4-byte offset to one IFD holding the profile tags.
/// </summary>
public static class DcpProfileReader
{
    private const ushort DcpMagic = 0x4352;

    /// <summary>Reads a .dcp from <paramref name="stream"/>. Throws <see cref="DngException"/> when the file is not a valid DCP.</summary>
    public static DngCameraProfile Read(DngStream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);

        stream.Position = 0;
        byte b0 = stream.ReadUInt8();
        byte b1 = stream.ReadUInt8();
        bool bigEndian = (b0, b1) switch
        {
            (0x49, 0x49) => false, // "II"
            (0x4D, 0x4D) => true,  // "MM"
            _ => throw new DngException(DngError.Unknown, "Not a DCP file: bad byte-order mark."),
        };
        stream.SetBigEndian(bigEndian);

        if (stream.ReadUInt16() != DcpMagic)
            throw new DngException(DngError.Unknown, "Not a DCP file: bad magic (expected RC).");

        long ifdOffset = stream.ReadUInt32();
        if (ifdOffset < 8 || ifdOffset >= stream.Length)
            throw new DngException(DngError.Unknown, "DCP IFD offset is outside the file.");

        var ifd = TiffIfd.Read(stream, bigTiff: false, ifdOffset);

        var profile = CameraProfileReader.ReadProfileTags(stream, ifd, bigEndian)
            ?? throw new DngException(DngError.Unknown, "DCP has no usable calibration (ColorMatrix1 or ForwardMatrix1).");

        profile.Name = CameraProfileReader.ReadAsciiTag(stream, ifd, DngTagCode.ProfileName) ?? string.Empty;
        profile.CopyrightInfo = CameraProfileReader.ReadAsciiTag(stream, ifd, DngTagCode.ProfileCopyright) ?? string.Empty;
        // Native compares the profile's own signature with the file's camera signature.
        profile.CalibrationSignature = CameraProfileReader.SignatureOf(CameraProfileReader.ReadAsciiTag(stream, ifd, DngTagCode.ProfileCalibrationSignature));
        return profile;
    }
}
