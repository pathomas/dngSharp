using DngSharp.Dng.Sdk.Container;
using DngSharp.Dng.Sdk.Errors;
using DngSharp.Dng.Sdk.Imaging.Profile;
using DngSharp.Dng.Sdk.IO;
using DngSharp.Dng.Sdk.Tiff;

namespace DngSharp.Dng.Sdk.Writer;

/// <summary>
/// Copies a DNG, optionally replacing its embedded camera profile. Every strip and
/// tile is copied with its pixel bytes; strip and tile offsets are relocated to the
/// new layout. Writes classic TIFF (32-bit offsets) in the source byte order.
/// </summary>
public static class DngCopier
{
    /// <summary>Profile tags removed from IFD 0 when a replacement profile is given.</summary>
    private static readonly HashSet<DngTagCode> ProfileTags =
    [
        DngTagCode.ColorMatrix1, DngTagCode.ColorMatrix2,
        DngTagCode.ForwardMatrix1, DngTagCode.ForwardMatrix2,
        DngTagCode.CameraCalibration1, DngTagCode.CameraCalibration2,
        DngTagCode.CalibrationIlluminant1, DngTagCode.CalibrationIlluminant2,
        DngTagCode.ProfileToneCurve,
        DngTagCode.ProfileHueSatMapDims, DngTagCode.ProfileHueSatMapData1,
        DngTagCode.ProfileHueSatMapData2, DngTagCode.ProfileHueSatMapData3,
        DngTagCode.ProfileHueSatMapEncoding,
        DngTagCode.ProfileLookTableDims, DngTagCode.ProfileLookTableData,
        DngTagCode.ProfileLookTableEncoding,
        DngTagCode.BaselineExposureOffset, DngTagCode.DefaultBlackRender,
        DngTagCode.ProfileName, DngTagCode.ProfileCopyright,
        DngTagCode.ProfileCalibrationSignature,
        DngTagCode.RGBTablesDraft,
        DngTagCode.CalibrationIlluminant3, DngTagCode.CameraCalibration3,
        DngTagCode.ColorMatrix3, DngTagCode.ForwardMatrix3,
        DngTagCode.IlluminantData1, DngTagCode.IlluminantData2, DngTagCode.IlluminantData3,
        DngTagCode.ProfileDynamicRange, DngTagCode.ProfileGroupName, DngTagCode.ProfileEmbedPolicy,
        DngTagCode.ProfileGainTableMap, DngTagCode.ProfileGainTableMap2, DngTagCode.RGBTables,
    ];

    /// <summary>
    /// Writes a copy of the DNG to <paramref name="dest"/>. When
    /// <paramref name="replaceProfile"/> is set, the profile tags of IFD 0 are replaced
    /// by that profile's tags (see <see cref="CameraProfileWriter"/>).
    /// </summary>
    public static void Copy(DngStream source, DngContainer container, DngStream dest, DngCameraProfile? replaceProfile = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(container);
        ArgumentNullException.ThrowIfNull(dest);

        bool bigEndian = container.Header.BigEndian;
        dest.SetBigEndian(bigEndian);

        var ifds = new List<TiffIfdToWrite>(container.TopLevelIfds.Count);
        for (int i = 0; i < container.TopLevelIfds.Count; i++)
        {
            var replace = i == 0 ? replaceProfile : null;
            ifds.Add(BuildIfd(source, dest, container.TopLevelIfds[i], bigEndian, container.Header.BigTiff, replace));
        }

        new TiffWriter(bigEndian).Write(dest, ifds);
    }

    /// <summary>True for a DNGVersion (major, minor, patch, build) below 1.6.</summary>
    private static bool IsBelow16(ReadOnlySpan<byte> v) =>
        v.Length >= 2 && (v[0] < 1 || (v[0] == 1 && v[1] < 6));

    private static TiffIfdToWrite BuildIfd(DngStream source, DngStream dest, TiffIfd src, bool bigEndian, bool bigTiff, DngCameraProfile? replaceProfile)
    {
        var dst = new TiffIfdToWrite();
        var countsEntries = new Dictionary<DngTagCode, TiffIfdEntry>();

        foreach (var e in src.Entries)
        {
            if (e.Tag is DngTagCode.StripByteCounts or DngTagCode.TileByteCounts)
                countsEntries[e.Tag] = e;
        }

        foreach (var e in src.Entries)
        {
            if (replaceProfile is not null && ProfileTags.Contains(e.Tag))
                continue;

            if (e.Tag is DngTagCode.StripOffsets or DngTagCode.TileOffsets)
            {
                var countsTag = e.Tag == DngTagCode.StripOffsets ? DngTagCode.StripByteCounts : DngTagCode.TileByteCounts;
                if (!countsEntries.TryGetValue(countsTag, out var countsEntry))
                    throw new DngException(DngError.BadFormat, $"{e.Tag} has no matching byte-count tag.");
                dst.Entries.Add(RelocateBlocks(source, dest, dst, e, countsEntry, bigEndian));
                continue;
            }

            if (e.Tag is DngTagCode.ExifIFD or DngTagCode.GPSInfo or (DngTagCode)0xA005 or DngTagCode.ExtraCameraProfiles)
            {
                // Pointer to another IFD: re-serialise the nested IFDs so the offset is right in the copy.
                var pointed = ReadNestedIfds(source, e, bigEndian, bigTiff)
                    .Select(nested => BuildIfd(source, dest, nested, bigEndian, bigTiff, null)).ToList();
                if (pointed.Count == 0) continue;
                dst.Entries.Add(new TiffEntryToWrite
                {
                    Tag = e.Tag,
                    Type = TiffDataType.Long,
                    Count = (uint)pointed.Count,
                    Payload = ReadOnlyMemory<byte>.Empty,
                    SubIfds = pointed,
                });
                continue;
            }

            if (e.Tag == DngTagCode.SubIFDs)
            {
                var nested = src.SubIfds.Select(sub => BuildIfd(source, dest, sub, bigEndian, bigTiff, null)).ToList();
                if (nested.Count == 0) continue;
                dst.Entries.Add(new TiffEntryToWrite
                {
                    Tag = DngTagCode.SubIFDs,
                    Type = TiffDataType.Long,
                    Count = (uint)nested.Count,
                    Payload = ReadOnlyMemory<byte>.Empty,
                    SubIfds = nested,
                });
                continue;
            }

            // RGBTables is a DNG 1.6 tag. A copy that carries it must say it is at least 1.6; a newer version stays.
            if (replaceProfile?.RgbTables is not null && e.Tag == DngTagCode.DNGVersion
                && IsBelow16(CameraProfileReader.ReadTagBytes(source, e).Span))
            {
                dst.Entries.Add(TagBuilder.Bytes(DngTagCode.DNGVersion, [1, 6, 0, 0]));
                continue;
            }

            dst.Entries.Add(CopyEntry(source, e));
        }

        if (replaceProfile is not null)
            dst.Entries.AddRange(CameraProfileWriter.BuildEntries(replaceProfile, bigEndian));

        return dst;
    }

    /// <summary>Reads the IFDs an offset-valued entry points to. Malformed offsets are skipped.</summary>
    private static List<TiffIfd> ReadNestedIfds(DngStream source, TiffIfdEntry e, bool bigEndian, bool bigTiff)
    {
        var result = new List<TiffIfd>();
        long[] offsets;
        try { offsets = ReadUIntArray(source, e, bigEndian); }
        catch (DngException) { return result; }
        foreach (var off in offsets)
        {
            if (off <= 0 || off >= source.Length) continue;
            result.Add(TiffIfd.Read(source, bigTiff, off));
        }
        return result;
    }

    /// <summary>Copies one non-offset entry verbatim (inline or out-of-line payload).</summary>
    private static TiffEntryToWrite CopyEntry(DngStream source, TiffIfdEntry e)
    {
        var bytes = (e.IsInline ? e.InlineValue : ReadRange(source, e.ValueOffset, (long)e.PayloadSize)).ToArray();
        return new TiffEntryToWrite
        {
            Tag = e.Tag,
            Type = e.Type,
            Count = (uint)System.Math.Min(e.Count, uint.MaxValue),
            Payload = bytes,
        };
    }

    /// <summary>
    /// Copies each strip or tile block as a deferred blob and patches its new offset
    /// into the offsets entry after layout. One block keeps the offset inline in the
    /// entry; several blocks use an out-of-line offset array.
    /// </summary>
    private static TiffEntryToWrite RelocateBlocks(
        DngStream source, DngStream dest, TiffIfdToWrite dst, TiffIfdEntry offsetsEntry, TiffIfdEntry countsEntry, bool bigEndian)
    {
        var offsets = ReadUIntArray(source, offsetsEntry, bigEndian);
        var lengths = ReadUIntArray(source, countsEntry, bigEndian);
        if (offsets.Length != lengths.Length)
            throw new DngException(DngError.BadFormat, $"{offsetsEntry.Tag} and its byte counts differ in length.");

        int n = offsets.Length;
        var layout = new OffsetLayout();

        var entry = new TiffEntryToWrite
        {
            Tag = offsetsEntry.Tag,
            Type = TiffDataType.Long,
            Count = (uint)n,
            Payload = new byte[n * 4],
            OffsetSlotCallback = n == 1 ? slot => layout.ValueSlot = slot : null,
            PayloadPositionCallback = n > 1 ? pos => layout.ArrayPosition = pos : null,
        };

        for (int i = 0; i < n; i++)
        {
            var blob = new DeferredBlob { Bytes = ReadRange(source, offsets[i], lengths[i]) };
            int index = i;
            blob.OffsetWriters.Add(here =>
            {
                long slot = n == 1 ? layout.ValueSlot : layout.ArrayPosition + index * 4L;
                PatchUInt32(dest, slot, (uint)here, bigEndian);
            });
            dst.Blobs.Add(blob);
        }

        return entry;
    }

    private sealed class OffsetLayout
    {
        public long ValueSlot = -1;
        public long ArrayPosition = -1;
    }

    private static void PatchUInt32(DngStream dest, long position, uint value, bool bigEndian)
    {
        long saved = dest.Position;
        dest.SetBigEndian(bigEndian);
        dest.Position = position;
        dest.WriteUInt32(value);
        dest.Position = saved;
    }

    /// <summary>Reads an integer array (SHORT or LONG) from an entry, inline or out of line.</summary>
    private static long[] ReadUIntArray(DngStream source, TiffIfdEntry e, bool bigEndian)
    {
        int width = e.Type switch
        {
            TiffDataType.Short => 2,
            TiffDataType.Long => 4,
            _ => throw new DngException(DngError.BadFormat, $"{e.Tag} must be SHORT or LONG."),
        };

        int count = checked((int)e.Count);
        var bytes = (e.IsInline ? e.InlineValue : ReadRange(source, e.ValueOffset, (long)e.PayloadSize)).ToArray();
        var values = new long[count];
        for (int i = 0; i < count; i++)
        {
            var slice = bytes.AsSpan(i * width, width);
            values[i] = width == 2
                ? (bigEndian ? System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(slice) : System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(slice))
                : (bigEndian ? System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(slice) : System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(slice));
        }
        return values;
    }

    private static ReadOnlyMemory<byte> ReadRange(DngStream source, long offset, long length)
    {
        if (length < 0 || length > int.MaxValue)
            throw new DngException(DngError.BadFormat, $"Block length {length} is out of range.");
        var buffer = new byte[length];
        long saved = source.Position;
        try
        {
            source.Position = offset;
            source.ReadExactly(buffer);
        }
        finally
        {
            source.Position = saved;
        }
        return buffer;
    }
}
