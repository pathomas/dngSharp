using DngSharp.Dng.Sdk.Container;
using DngSharp.Dng.Sdk.Errors;
using DngSharp.Dng.Sdk.Imaging.Profile;
using DngSharp.Dng.Sdk.IO;
using DngSharp.Dng.Sdk.Math;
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
        // Gain maps in IFD 0 (ProfileGainTableMap 0xCD2D, ProfileGainTableMap2 0xCD40) are not here: native treats
        // them as the negative's map and writes it unless the main profile writes its own (see BuildIfd).
        DngTagCode.RGBTables,
    ];

    /// <summary>
    /// Writes a copy of the DNG to <paramref name="dest"/>. When
    /// <paramref name="replaceProfile"/> is set, the profile tags of IFD 0 are replaced
    /// by that profile's tags (see <see cref="CameraProfileWriter"/>).
    /// <para>When <paramref name="cameraGains"/> is set (one value per colour plane), AnalogBalance and
    /// AsShotNeutral are divided by them, plane by plane, and the pixel data is unchanged. The colour model is
    /// XYZtoCamera = AnalogBalance × CameraCalibration × ColorMatrix (native <c>dng_color_spec</c> constructor),
    /// so the white point stays the same. Native renormalises the camera white so its largest entry is 1
    /// (<c>SetWhiteXY</c>), so the copy renders as the raw values multiplied by <c>m × g</c>, clipped at the
    /// camera white, with <c>m = max_i(cameraWhite_i / g_i)</c>: exactly what
    /// <see cref="Render.ProfileEdits.ApplyGains"/> does. A uniform scale of the gains does not change the copy.
    /// AsShotWhiteXY is device-independent and is kept. Null or all-ones gains copy the tags as they are.</para>
    /// </summary>
    /// <exception cref="ArgumentException">A gain is not finite and positive, or the count is not the plane count.</exception>
    public static void Copy(DngStream source, DngContainer container, DngStream dest, DngCameraProfile? replaceProfile = null,
        DngVector? cameraGains = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(container);
        ArgumentNullException.ThrowIfNull(dest);

        bool bigEndian = container.Header.BigEndian;
        if (cameraGains is not null)
            ValidateGains(cameraGains, PlaneCount(source, container.TopLevelIfds[0], bigEndian));
        var gains = cameraGains is not null && !IsUnit(cameraGains) ? cameraGains : null;
        dest.SetBigEndian(bigEndian);

        var ifds = new List<TiffIfdToWrite>(container.TopLevelIfds.Count);
        for (int i = 0; i < container.TopLevelIfds.Count; i++)
        {
            var replace = i == 0 ? replaceProfile : null;
            var ifd = BuildIfd(source, dest, container.TopLevelIfds[i], bigEndian, container.Header.BigTiff, replace,
                i == 0 ? gains : null);
            ifds.Add(ifd);
        }

        new TiffWriter(bigEndian).Write(dest, ifds);
    }

    private static bool IsUnit(DngVector g)
    {
        for (int i = 0; i < g.Count; i++)
            if (g[i] != 1.0) return false;
        return true;
    }

    private static void ValidateGains(DngVector g, int planes)
    {
        if (planes == 0)
            throw new ArgumentException("The image has no colour-plane count (no ColorMatrix1), so white-balance gains do not apply.", nameof(g));
        if (g.Count != planes)
            throw new ArgumentException($"Camera gains have {g.Count} values; the image has {planes} colour planes.", nameof(g));
        for (int i = 0; i < g.Count; i++)
            if (!double.IsFinite(g[i]) || g[i] <= 0)
                throw new ArgumentException($"Camera gain {i} is {g[i]}; gains must be finite and positive.", nameof(g));
    }

    /// <summary>
    /// Colour planes, as native sets them: ColorMatrix1's count / 3 pinned to <see cref="DngLimits.MaxColorPlanes"/>
    /// (dng_shared.cpp, tcColorMatrix1). Without ColorMatrix1 the count is unknown (0) and native ignores the
    /// white-balance tags (CheckColorImage), so gains are refused.
    /// </summary>
    private static int PlaneCount(DngStream source, TiffIfd ifd0, bool bigEndian) =>
        ifd0.Find(DngTagCode.ColorMatrix1) is { } cm ? (int)System.Math.Min(cm.Count / 3, (ulong)DngLimits.MaxColorPlanes) : 0;

    /// <summary>
    /// The source tag's values, or null when the tag is absent or not numeric. Native logs a warning for a
    /// type other than RATIONAL (<c>CheckTagType</c>) but still reads the values with <c>TagValue_real64</c>,
    /// so any numeric type is read here too.
    /// </summary>
    private static double[]? ReadRationals(DngStream source, TiffIfd ifd, DngTagCode tag, bool bigEndian)
    {
        if (ifd.Find(tag) is not { } e) return null;
        return TiffValues.ToReal64(CameraProfileReader.ReadTagBytes(source, e).Span, e.Type, (long)e.Count, bigEndian);
    }

    /// <summary>
    /// AnalogBalance and AsShotNeutral divided by the gains, written as RATIONAL. An AnalogBalance native would
    /// not use (absent, not numeric, wrong count, or an entry not above 0: native <c>SetAnalogBalance</c> clears
    /// it) counts as all ones. An AsShotNeutral native would not use (not numeric or wrong count) is not
    /// rewritten: the source entry is kept, as native ignores it either way.
    /// </summary>
    private static List<TiffEntryToWrite> GainEntries(DngStream source, TiffIfd ifd0, DngVector gains, bool bigEndian)
    {
        var entries = new List<TiffEntryToWrite>(2);
        var ab = ReadRationals(source, ifd0, DngTagCode.AnalogBalance, bigEndian);
        if (ab is null || ab.Length != gains.Count || ab.Any(v => !(v > 0))) ab = Enumerable.Repeat(1.0, gains.Count).ToArray();
        entries.Add(TagBuilder.URationalArray(DngTagCode.AnalogBalance, Divide(ab, gains), bigEndian));

        // Native keeps a neutral whose largest entry is above 0 (SetCameraNeutral), negative entries included; a
        // neutral with a negative entry is written as SRATIONAL, as RATIONAL cannot hold it.
        if (ReadRationals(source, ifd0, DngTagCode.AsShotNeutral, bigEndian) is { } neutral && neutral.Length == gains.Count && neutral.Max() > 0.0)
        {
            var divided = Divide(neutral, gains);
            entries.Add(divided.Any(v => v < 0)
                ? TagBuilder.SRationalArray(DngTagCode.AsShotNeutral, divided, bigEndian, denominator: 1000000)
                : TagBuilder.URationalArray(DngTagCode.AsShotNeutral, divided, bigEndian));
        }
        return entries;
    }

    private static double[] Divide(double[] values, DngVector gains)
    {
        var r = new double[values.Length];
        for (int i = 0; i < r.Length; i++) r[i] = values[i] / gains[i];
        return r;
    }

    /// <summary>
    /// The DNGVersion to write when the replacement profile needs a newer one than the source has, and the
    /// DNGBackwardVersion to write with it: the source's effective value as native reads it, so that raising
    /// DNGVersion does not change it (native derives an absent or zero DNGBackwardVersion from DNGVersion and clamps
    /// it to DNGVersion, dng_shared.cpp). Null when nothing is raised.
    /// </summary>
    private static (byte[] Version, byte[] Backward)? PlanVersionRaise(DngStream source, TiffIfd ifd0, DngCameraProfile profile)
    {
        if (RequiredVersion(profile) is not { } required || ifd0.Find(DngTagCode.DNGVersion) is not { } versionEntry)
            return null;
        var sourceVersion = CameraProfileReader.ReadTagBytes(source, versionEntry).ToArray();
        if (!IsBelow(sourceVersion, required)) return null;

        // The source's effective DNGBackwardVersion, as native reads it (dng_shared.cpp): absent or zero means
        // DNGVersion with patch and build cleared; below 1.0 means 1.0; above DNGVersion means DNGVersion. Written
        // explicitly so that raising DNGVersion does not change it.
        var version = Pad4(sourceVersion);
        var backward = ifd0.Find(DngTagCode.DNGBackwardVersion) is { } b
            ? Pad4(CameraProfileReader.ReadTagBytes(source, b).Span)
            : new byte[4];
        if (backward.All(x => x == 0)) backward = [version[0], version[1], 0, 0];
        if (IsBelow(backward, [1, 0, 0, 0])) backward = [1, 0, 0, 0];
        // Native raises a DNGVersion below 1.0 to 1.0 first, then clamps the backward version to it.
        var effectiveVersion = IsBelow(version, [1, 0, 0, 0]) ? new byte[] { 1, 0, 0, 0 } : version;
        if (IsBelow(effectiveVersion, backward)) backward = effectiveVersion;
        return (required, backward);
    }

    private static byte[] Pad4(ReadOnlySpan<byte> v)
    {
        var r = new byte[4];
        v[..System.Math.Min(4, v.Length)].CopyTo(r);
        return r;
    }

    /// <summary>
    /// Native <c>IlluminantModel () == 3</c> (Uses_1_6_Features): illuminants 2 and 3 known (Kelvin above 0) and each
    /// with a ColorMatrix. The profile writer writes all three.
    /// </summary>
    private static bool UsesTripleIlluminantModel(DngCameraProfile profile) =>
        profile.Illuminants.Count >= 3
        && profile.Illuminants[1] is { Kelvin: > 0, ColorMatrix: not null }
        && profile.Illuminants[2] is { Kelvin: > 0, ColorMatrix: not null };

    /// <summary>The profile writer emits a gain map for this profile (ProfileGainTableMap2; not a legacy one).</summary>
    private static bool WritesGainMap(DngCameraProfile profile) =>
        profile.GainMap is not null && profile.GainTableSource != GainTableSource.RawIfdLegacy;

    /// <summary>True when a DNGVersion (major, minor, patch, build; missing bytes count as 0) is below <paramref name="required"/>.</summary>
    private static bool IsBelow(ReadOnlySpan<byte> version, byte[] required)
    {
        for (int i = 0; i < 4; i++)
        {
            byte v = i < version.Length ? version[i] : (byte)0;
            if (v != required[i]) return v < required[i];
        }
        return false;
    }

    /// <summary>
    /// The DNGVersion the written profile needs, as native's DNG writer raises it (dng_image_writer.cpp
    /// WriteDNGWithMetadata): 1.7 when the profile uses 1.7 features (<c>dng_camera_profile::Uses_1_7_Features</c>:
    /// a gain table map, RGB tables, or an HDR dynamic range), else 1.6 when it uses the triple-illuminant model
    /// (<c>Uses_1_6_Features</c>), else null. Only what <see cref="CameraProfileWriter"/> writes counts: a legacy (Raw
    /// IFD) gain map is not written. Custom illuminant data (<c>Requires_1_6_Reader</c>) is not represented in the
    /// managed profile and is not written.
    /// </summary>
    internal static byte[]? RequiredVersion(DngCameraProfile profile)
    {
        if (WritesGainMap(profile) || profile.RgbTables is not null
            || profile.DynamicRange == ProfileDynamicRange.HighDynamicRange)
            return [1, 7, 0, 0];
        if (UsesTripleIlluminantModel(profile))
            return [1, 6, 0, 0];
        return null;
    }

    private static TiffIfdToWrite BuildIfd(DngStream source, DngStream dest, TiffIfd src, bool bigEndian, bool bigTiff, DngCameraProfile? replaceProfile,
        DngVector? cameraGains = null)
    {
        var dst = new TiffIfdToWrite();
        // Rewritten white-balance tags replace the source entries of the same tag; others are kept.
        var gainEntries = cameraGains is not null ? GainEntries(source, src, cameraGains, bigEndian) : null;
        var versionRaise = replaceProfile is not null ? PlanVersionRaise(source, src, replaceProfile) : null;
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

            // Native writes the negative's gain map only when the main profile wrote none
            // (dng_image_writer.cpp, !mainProfileDidWritePGTMtoMainIFD): a profile with its own map replaces both.
            if (replaceProfile is not null && WritesGainMap(replaceProfile)
                && e.Tag is DngTagCode.ProfileGainTableMap or DngTagCode.ProfileGainTableMap2)
                continue;

            if (gainEntries is not null && gainEntries.Any(g => g.Tag == e.Tag))
                continue;

            if (e.Tag is DngTagCode.StripOffsets or DngTagCode.TileOffsets)
            {
                var countsTag = e.Tag == DngTagCode.StripOffsets ? DngTagCode.StripByteCounts : DngTagCode.TileByteCounts;
                if (!countsEntries.TryGetValue(countsTag, out var countsEntry))
                    throw new DngException(DngError.BadFormat, $"{e.Tag} has no matching byte-count tag.");
                dst.Entries.Add(RelocateBlocks(source, dest, dst, e, countsEntry, bigEndian));
                continue;
            }

            if (e.Tag == DngTagCode.ExtraCameraProfiles)
            {
                // Each extra profile is a self-contained block whose inner offsets are relative to its own
                // start (native dng_camera_profile_info::ParseExtended), so it is copied verbatim and only
                // the pointer is relocated. A block native would not parse is left out, as native ignores it.
                var starts = new List<long>();
                var lengths = new List<long>();
                foreach (var start in ReadUIntArray(source, e, bigEndian))
                {
                    if (ExtendedProfileLength(source, start) is not { } length) continue;
                    starts.Add(start);
                    lengths.Add(length);
                }
                if (starts.Count == 0) continue;
                dst.Entries.Add(RelocateBlocks(source, dest, dst, e.Tag, starts.ToArray(), lengths.ToArray(), bigEndian));
                continue;
            }

            if (e.Tag is DngTagCode.ExifIFD or DngTagCode.GPSInfo or (DngTagCode)0xA005)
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

            // A replacement profile's features set a minimum DNGVersion, as native's writer raises it; a newer
            // version stays. Native raises DNGBackwardVersion only for how pixels and opcodes are encoded, which a
            // copy keeps, so the source's effective backward version is written next to it (PlanVersionRaise).
            if (e.Tag == DngTagCode.DNGVersion && versionRaise is { } raise)
            {
                dst.Entries.Add(TagBuilder.Bytes(DngTagCode.DNGVersion, raise.Version));
                dst.Entries.Add(TagBuilder.Bytes(DngTagCode.DNGBackwardVersion, raise.Backward));
                continue;
            }
            if (e.Tag == DngTagCode.DNGBackwardVersion && versionRaise is not null)
                continue; // replaced next to DNGVersion above

            dst.Entries.Add(CopyEntry(source, e));
        }

        if (replaceProfile is not null)
            dst.Entries.AddRange(CameraProfileWriter.BuildEntries(replaceProfile, bigEndian));

        if (gainEntries is not null)
            dst.Entries.AddRange(gainEntries);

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
        return RelocateBlocks(source, dest, dst, offsetsEntry.Tag, offsets, lengths, bigEndian);
    }

    /// <summary>
    /// The length of an extended camera profile block at <paramref name="start"/>, or null when native would not
    /// parse it. Layout from native <c>dng_camera_profile_info::ParseExtended</c> (dng_shared.cpp): a TIFF-like
    /// header (byte order, magic 0x4352 'CR', IFD offset of at least 8), one IFD, and out-of-line values, all at
    /// offsets relative to <paramref name="start"/>. The block ends after the furthest of the header, the IFD's
    /// entry table and next-IFD pointer, and every out-of-line value.
    /// </summary>
    private static long? ExtendedProfileLength(DngStream source, long start)
    {
        if (start <= 0 || start + 8 > source.Length) return null;
        var head = ReadRange(source, start, 8).Span;
        bool be;
        if (head[0] == (byte)'M' && head[1] == (byte)'M') be = true;
        else if (head[0] == (byte)'I' && head[1] == (byte)'I') be = false;
        else return null;

        if (U16(head[2..], be) != 0x4352) return null;
        uint ifdRelative = U32(head[4..], be);
        if (ifdRelative < 8) return null;
        long ifd = start + ifdRelative;
        if (ifd + 2 > source.Length) return null;

        int entries = U16(ReadRange(source, ifd, 2).Span, be);
        if (entries < 1) return null;
        long tableEnd = ifd + 2 + 12L * entries;
        if (tableEnd > source.Length) return null;

        long end = System.Math.Min(tableEnd + 4, source.Length);
        var table = ReadRange(source, ifd + 2, 12L * entries).Span;
        for (int i = 0; i < entries; i++)
        {
            var entry = table.Slice(i * 12, 12);
            ulong size = (ulong)((TiffDataType)U16(entry[2..], be)).Size() * U32(entry[4..], be);
            if (size <= 4) continue;
            long valueEnd = start + U32(entry[8..], be) + (long)size;
            if (valueEnd > source.Length) return null;
            end = System.Math.Max(end, valueEnd);
        }
        return end - start;
    }

    private static ushort U16(ReadOnlySpan<byte> s, bool bigEndian) =>
        bigEndian ? System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(s) : System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(s);

    private static uint U32(ReadOnlySpan<byte> s, bool bigEndian) =>
        bigEndian ? System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(s) : System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(s);

    /// <summary>Copies each block and points a new LONG entry for <paramref name="tag"/> at the copies.</summary>
    private static TiffEntryToWrite RelocateBlocks(
        DngStream source, DngStream dest, TiffIfdToWrite dst, DngTagCode tag, long[] offsets, long[] lengths, bool bigEndian)
    {
        int n = offsets.Length;
        var layout = new OffsetLayout();

        var entry = new TiffEntryToWrite
        {
            Tag = tag,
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
