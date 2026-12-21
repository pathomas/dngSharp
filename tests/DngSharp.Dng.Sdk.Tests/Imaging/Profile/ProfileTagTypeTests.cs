using System.Buffers.Binary;
using DngSharp.Dng.Sdk.Imaging.Profile;
using DngSharp.Dng.Sdk.Tiff;
using DngSharp.Dng.Sdk.Writer;

namespace DngSharp.Dng.Sdk.Tests.Imaging.Profile;

/// <summary>
/// Guards the on-disk type of opaque profile tags. Native dng_validate ignores a tag whose type is
/// wrong, and our own reader does not check the type, so only the written entry can catch it.
/// </summary>
public class ProfileTagTypeTests
{
    private static TiffEntryToWrite? Find(List<TiffEntryToWrite> entries, DngTagCode tag) =>
        entries.Find(e => e.Tag == tag);

    /// <summary>A small valid version-2 Float32 gain map (1 x 2 points, 2 tables), little-endian.</summary>
    private static GainTableMap SmallGainMap()
    {
        const int header = 80;
        var samples = new byte[16];
        for (int i = 0; i < 4; i++) BinaryPrimitives.WriteSingleLittleEndian(samples.AsSpan(i * 4), 1f + i);
        var b = new byte[header + samples.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(0), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(4), 2);
        BinaryPrimitives.WriteDoubleLittleEndian(b.AsSpan(8), 9);
        BinaryPrimitives.WriteDoubleLittleEndian(b.AsSpan(16), 0.5);
        BinaryPrimitives.WriteDoubleLittleEndian(b.AsSpan(24), 9);
        BinaryPrimitives.WriteDoubleLittleEndian(b.AsSpan(32), 0.0);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(40), 2);
        for (int i = 0; i < 5; i++) BinaryPrimitives.WriteSingleLittleEndian(b.AsSpan(44 + i * 4), 1f);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(64), 3);     // Float32
        BinaryPrimitives.WriteSingleLittleEndian(b.AsSpan(68), 1.5f);  // gamma
        BinaryPrimitives.WriteSingleLittleEndian(b.AsSpan(72), 1f);    // gain min
        BinaryPrimitives.WriteSingleLittleEndian(b.AsSpan(76), 1f);    // gain max
        samples.CopyTo(b, header);
        return GainTableMap.Parse(b, version2: true, bigEndian: false);
    }

    [Fact]
    public void Gain_table_map_is_written_as_undefined()
    {
        var profile = new DngCameraProfile();
        profile.SetGainMap(GainTableSource.Ifd0, SmallGainMap());

        var entry = Find(CameraProfileWriter.BuildEntries(profile, bigEndian: false), DngTagCode.ProfileGainTableMap2);

        Assert.NotNull(entry);
        Assert.Equal(TiffDataType.Undefined, entry!.Type);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Dynamic_range_is_written_as_eight_byte_undefined(bool bigEndian)
    {
        var profile = new DngCameraProfile
        {
            DynamicRange = ProfileDynamicRange.HighDynamicRange,
            HintMaxOutputValue = 2.5f,
        };

        var entry = Find(CameraProfileWriter.BuildEntries(profile, bigEndian), DngTagCode.ProfileDynamicRange);

        Assert.NotNull(entry);
        Assert.Equal(TiffDataType.Undefined, entry!.Type);
        Assert.Equal(8u, entry.Count);

        var b = entry.Payload.Span;
        ushort version = bigEndian ? BinaryPrimitives.ReadUInt16BigEndian(b) : BinaryPrimitives.ReadUInt16LittleEndian(b);
        ushort range = bigEndian ? BinaryPrimitives.ReadUInt16BigEndian(b[2..]) : BinaryPrimitives.ReadUInt16LittleEndian(b[2..]);
        float hint = bigEndian ? BinaryPrimitives.ReadSingleBigEndian(b[4..]) : BinaryPrimitives.ReadSingleLittleEndian(b[4..]);
        Assert.Equal(1, version);
        Assert.Equal(1, range);
        Assert.Equal(2.5f, hint);
    }

    [Fact]
    public void Standard_dynamic_range_is_not_written()
    {
        var entries = CameraProfileWriter.BuildEntries(new DngCameraProfile(), bigEndian: false);

        Assert.Null(Find(entries, DngTagCode.ProfileDynamicRange));
    }
}
