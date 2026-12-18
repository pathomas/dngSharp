using System.Buffers.Binary;
using DngSharp.Dng.Sdk.Errors;
using DngSharp.Dng.Sdk.Imaging.Profile;
using DngSharp.Dng.Sdk.IO;
using DngSharp.Dng.Sdk.Tiff;
using DngSharp.Dng.Sdk.Writer;

namespace DngSharp.Dng.Sdk.Tests.Imaging.Profile;

public class DcpProfileReaderTests
{
    private static TiffEntryToWrite SRationals(DngTagCode tag, double[] values, bool bigEndian)
    {
        // Denominator 10000 keeps the values exact enough for 1e-4 comparisons.
        var bytes = new byte[values.Length * 8];
        for (int i = 0; i < values.Length; i++)
        {
            int num = (int)System.Math.Round(values[i] * 10000);
            if (bigEndian)
            {
                BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(i * 8), num);
                BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(i * 8 + 4), 10000);
            }
            else
            {
                BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(i * 8), num);
                BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(i * 8 + 4), 10000);
            }
        }
        return new TiffEntryToWrite { Tag = tag, Type = TiffDataType.SRational, Count = (uint)values.Length, Payload = bytes };
    }

    /// <summary>Builds a DCP: TIFF layout with the RC magic in place of 42.</summary>
    private static byte[] Dcp(bool bigEndian, bool withMatrix = true, ushort? magicOverride = null)
    {
        var ifd = new TiffIfdToWrite();
        ifd.Entries.Add(TagBuilder.Ascii(DngTagCode.ProfileName, "Test Camera Profile"));
        ifd.Entries.Add(TagBuilder.UInt16(DngTagCode.CalibrationIlluminant1, 21, bigEndian)); // D65
        if (withMatrix)
            ifd.Entries.Add(SRationals(DngTagCode.ColorMatrix1,
                [0.5, 0, 0, 0, 1, 0, 0, 0, 1.25], bigEndian));

        var memory = new MemoryStream();
        using (var ds = new DngStream(memory, bigEndian, leaveOpen: true))
            new TiffWriter(bigEndian).Write(ds, [ifd]);

        var bytes = memory.ToArray();
        // TIFF writes 42 at offset 2; a DCP uses 0x4352 in the same byte order.
        ushort magic = magicOverride ?? 0x4352;
        if (bigEndian) BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(2), magic);
        else BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(2), magic);
        return bytes;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Reads_name_illuminant_and_matrix(bool bigEndian)
    {
        var stream = DngMemoryStream.Wrap(Dcp(bigEndian));
        using (stream)
        {
            var profile = DcpProfileReader.Read(stream);

            Assert.Equal("Test Camera Profile", profile.Name);
            Assert.Single(profile.Illuminants);
            Assert.Equal(6500.0, profile.Illuminants[0].Kelvin, 0); // EXIF D65 (light source 21): native 6500 K

            var m = profile.Illuminants[0].ColorMatrix!;
            Assert.Equal(0.5, m[0, 0], 4);
            Assert.Equal(1.0, m[1, 1], 4);
            Assert.Equal(1.25, m[2, 2], 4);
        }
    }

    [Fact]
    public void Rejects_bad_magic()
    {
        using var stream = DngMemoryStream.Wrap(Dcp(false, magicOverride: 42));
        Assert.Throws<DngException>(() => DcpProfileReader.Read(stream));
    }

    [Fact]
    public void Rejects_file_without_matrix()
    {
        using var stream = DngMemoryStream.Wrap(Dcp(false, withMatrix: false));
        Assert.Throws<DngException>(() => DcpProfileReader.Read(stream));
    }

    [Fact]
    public void Rejects_truncated_file()
    {
        var bytes = Dcp(false);
        using var stream = DngMemoryStream.Wrap(bytes.AsMemory(0, 6).ToArray());
        Assert.ThrowsAny<Exception>(() => DcpProfileReader.Read(stream));
    }
}
