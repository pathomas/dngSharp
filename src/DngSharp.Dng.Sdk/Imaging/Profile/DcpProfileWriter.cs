using System.Buffers.Binary;
using DngSharp.Dng.Sdk.IO;
using DngSharp.Dng.Sdk.Tiff;
using DngSharp.Dng.Sdk.Writer;

namespace DngSharp.Dng.Sdk.Imaging.Profile;

/// <summary>
/// Writes a standalone Adobe camera profile (<c>.dcp</c>): the TIFF layout that
/// <see cref="DcpProfileReader"/> reads, with the <c>RC</c> magic (0x4352) in
/// place of 42.
/// </summary>
public static class DcpProfileWriter
{
    /// <summary>Writes <paramref name="profile"/> to <paramref name="dest"/>.</summary>
    public static void Write(DngStream dest, DngCameraProfile profile, bool bigEndian = false)
    {
        ArgumentNullException.ThrowIfNull(dest);
        ArgumentNullException.ThrowIfNull(profile);

        var ifd = new TiffIfdToWrite();
        ifd.Entries.AddRange(CameraProfileWriter.BuildEntries(profile, bigEndian).OrderBy(e => (uint)e.Tag));

        byte[] bytes;
        using (var memory = new MemoryStream())
        {
            using (var ds = new DngStream(memory, bigEndian, leaveOpen: true))
                new TiffWriter(bigEndian).Write(ds, [ifd]);
            bytes = memory.ToArray();
        }

        // TIFF writes 42 at offset 2; a DCP stores 0x4352 in the same byte order.
        if (bigEndian) BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(2), 0x4352);
        else BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(2), 0x4352);

        dest.Write(bytes);
    }
}
