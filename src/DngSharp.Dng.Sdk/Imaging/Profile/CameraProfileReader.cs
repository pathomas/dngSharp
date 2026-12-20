using System.Buffers.Binary;
using DngSharp.Dng.Sdk;
using DngSharp.Dng.Sdk.Color;
using DngSharp.Dng.Sdk.Color.Cct;
using DngSharp.Dng.Sdk.Container;
using DngSharp.Dng.Sdk.Errors;
using DngSharp.Dng.Sdk.Hashing;
using DngSharp.Dng.Sdk.IO;
using DngSharp.Dng.Sdk.Math;
using DngSharp.Dng.Sdk.Metadata;
using DngSharp.Dng.Sdk.Render;
using DngSharp.Dng.Sdk.Tiff;

namespace DngSharp.Dng.Sdk.Imaging.Profile;

/// <summary>
/// Reads the embedded camera-profile and shared color metadata from IFD 0.
/// Mirrors the subset of <c>dng_negative::Parse</c> needed by the current
/// render path: calibration illuminants, matrices, as-shot white balance,
/// analog balance, baseline exposure, and optional tone curve.
/// </summary>
public static class CameraProfileReader
{
    public static DngCameraProfile? Read(
        DngStream stream,
        TiffIfd ifd,
        bool bigEndian,
        DngShared shared)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(ifd);
        ArgumentNullException.ThrowIfNull(shared);

        // White-balance tags, as native reads them (dng_shared.cpp ParseTag):
        // - any numeric type, read with TagValue_real64 (the CheckTagType result is not used);
        // - none of them without a known colour-plane count, ColorMatrix1's count / 3 pinned to
        //   kMaxColorPlanes (CheckColorImage);
        // - AnalogBalance and AsShotNeutral with exactly one value per plane, AsShotWhiteXY with exactly two
        //   (ParseVectorTag / CheckTagCount);
        // - AnalogBalance cleared when its smallest entry is not above 0 (SetAnalogBalance), the neutral when its
        //   largest is not (SetCameraNeutral);
        // - AsShotWhiteXY used only when there is no valid neutral (dng_negative.cpp, !HasCameraNeutral ()).
        int colorPlanes = ifd.Find(DngTagCode.ColorMatrix1) is { } cm1
            ? (int)System.Math.Min(cm1.Count / 3, (ulong)DngLimits.MaxColorPlanes)
            : 0;
        if (colorPlanes > 0)
        {
            if (ifd.Find(DngTagCode.AnalogBalance) is { } analogBalance)
            {
                var values = ReadReal64(stream, analogBalance, bigEndian);
                if (values.Length == colorPlanes && values.All(v => v > 0.0))
                    shared.AnalogBalance = ToVector(values, analogBalance.Tag);
            }

            if (ifd.Find(DngTagCode.AsShotNeutral) is { } asShotNeutral)
            {
                var values = ReadReal64(stream, asShotNeutral, bigEndian);
                if (values.Length == colorPlanes && values.Max() > 0.0)
                    shared.SetAsShotNeutral(ToVector(values, asShotNeutral.Tag));
            }

            if (ifd.Find(DngTagCode.AsShotWhiteXY) is { } asShotWhiteXy && shared.AsShotNeutral is null)
            {
                var values = ReadReal64(stream, asShotWhiteXy, bigEndian);
                if (values.Length == 2)
                    shared.SetAsShotWhiteXy(new XyCoord(values[0], values[1]));
            }
        }

        if (ifd.Find(DngTagCode.BaselineExposure) is { } baselineExposure)
            shared.BaselineExposure = ReadScalarSRationalDouble(stream, baselineExposure, bigEndian);

        if (ifd.Find(DngTagCode.ShadowScale) is { } shadowScale)
        {
            var values = ReadURationalDoubles(stream, shadowScale, bigEndian);
            if (values.Length > 0)
                shared.ShadowScale = values[0];
        }

        // Native compares these ASCII signatures as strings; an MD5 of the string compares the same.
        shared.CameraCalibrationSignature = SignatureOf(ReadAsciiTag(stream, ifd, DngTagCode.CameraCalibrationSignature));
        shared.ProfileCalibrationSignature = SignatureOf(ReadAsciiTag(stream, ifd, DngTagCode.ProfileCalibrationSignature));

        var profile = ReadProfileTags(stream, ifd, bigEndian);
        if (profile is not null)
            profile.CalibrationSignature = shared.ProfileCalibrationSignature;
        return profile;
    }

    /// <summary>An ASCII signature as a fingerprint; empty or absent is the default value.</summary>
    public static DngFingerprint SignatureOf(string? text) =>
        string.IsNullOrEmpty(text) ? default : DngFingerprint.MD5(System.Text.Encoding.ASCII.GetBytes(text));

    /// <summary>
    /// Reads the profile tags of an IFD (matrices, tone curve, tables, names). Used for
    /// embedded profiles and for standalone .dcp files; does not touch shared color state.
    /// </summary>
    public static DngCameraProfile? ReadProfileTags(DngStream stream, TiffIfd ifd, bool bigEndian)
    {
        var profile = new DngCameraProfile
        {
            ToneCurve = ifd.Find(DngTagCode.ProfileToneCurve) is { } toneCurve
                ? ReadToneCurve(stream, toneCurve, bigEndian)
                : null,
        };

        // ProfileDynamicRange (DNG 1.7): UNDEFINED, 8 bytes: version (1), range (0 SDR, 1 HDR), hint_max (float).
        if (ifd.Find(DngTagCode.ProfileDynamicRange) is { } dynRange && dynRange.Type == TiffDataType.Undefined
            && dynRange.Count == 8)
        {
            var dr = ReadAllBytes(stream, dynRange).Span;
            ushort version = bigEndian ? BinaryPrimitives.ReadUInt16BigEndian(dr) : BinaryPrimitives.ReadUInt16LittleEndian(dr);
            if (version == 1)
            {
                ushort range = bigEndian ? BinaryPrimitives.ReadUInt16BigEndian(dr[2..]) : BinaryPrimitives.ReadUInt16LittleEndian(dr[2..]);
                profile.DynamicRange = range == 1 ? ProfileDynamicRange.HighDynamicRange : ProfileDynamicRange.StandardDynamicRange;
                float hint = bigEndian ? BinaryPrimitives.ReadSingleBigEndian(dr[4..]) : BinaryPrimitives.ReadSingleLittleEndian(dr[4..]);
                if (float.IsFinite(hint) && hint > 0f) profile.HintMaxOutputValue = hint;
            }
        }
        // RGBTables (DNG 1.6). The final tag wins over the draft one. A malformed tag is skipped.
        var rgbFinal = ifd.Find(DngTagCode.RGBTables);
        var rgbDraftEntry = ifd.Find(DngTagCode.RGBTablesDraft);
        var rgbEntry = rgbFinal ?? rgbDraftEntry;
        if (rgbEntry is not null)
        {
            bool draft = rgbFinal is null;
            try
            {
                profile.RgbTables = MaskedRgbTables.Parse(ReadAllBytes(stream, rgbEntry).Span, draft, bigEndian);
            }
            catch (DngSharp.Dng.Sdk.Errors.DngException)
            {
            }
        }
        if (ifd.Find(DngTagCode.ProfileGainTableMap2) is { } pgtm2)
        {
            // A malformed map is skipped (as a malformed look table is); the render then has no gain map.
            try
            {
                var bytes = ReadAllBytes(stream, pgtm2).ToArray();
                profile.SetGainMap(GainTableSource.Ifd0, GainTableMap.Parse(bytes, version2: true, bigEndian));
            }
            catch (DngSharp.Dng.Sdk.Errors.DngException)
            {
            }
        }
        profile.Name = ReadAsciiTag(stream, ifd, DngTagCode.ProfileName) ?? string.Empty;
        profile.CalibrationSignatureText = ReadAsciiTag(stream, ifd, DngTagCode.ProfileCalibrationSignature) ?? string.Empty;
        profile.CopyrightInfo = ReadAsciiTag(stream, ifd, DngTagCode.ProfileCopyright) ?? string.Empty;
        if (ifd.Find(DngTagCode.BaselineExposureOffset) is { } bexOffset)
            profile.BaselineExposureOffset = ReadScalarSRationalDouble(stream, bexOffset, bigEndian);
        if (ifd.Find(DngTagCode.DefaultBlackRender) is { } dbr)
            profile.DefaultBlackRender = dbr.GetScalarUInt(bigEndian) == 1 ? DefaultBlackRender.None : DefaultBlackRender.Auto;
        if (ifd.Find(DngTagCode.ProfileHueSatMapEncoding) is { } hsmEnc)
            profile.HueSatMapEncoding = (ProfileTableEncoding)hsmEnc.GetScalarUInt(bigEndian);
        if (ifd.Find(DngTagCode.ProfileLookTableEncoding) is { } ltEnc)
            profile.LookTableEncoding = (ProfileTableEncoding)ltEnc.GetScalarUInt(bigEndian);
        profile.LookTable = ReadLookTable(stream, ifd, bigEndian, profile.LookTableEncoding);

        // ProfileHueSatMapDims applies to all Data1/2/3 tables in the profile.
        (int Hue, int Sat, int Val)? hsmDims = ifd.Find(DngTagCode.ProfileHueSatMapDims) is { } dimsEntry
            ? ReadHueSatMapDims(stream, dimsEntry, bigEndian)
            : null;

        if (ReadCalibration(stream, ifd, bigEndian, 1) is { } illum1)
        {
            if (hsmDims is { } d1 && ifd.Find(DngTagCode.ProfileHueSatMapData1) is { } hsm1Entry)
                illum1.HueSatMap = ReadHueSatMap(stream, hsm1Entry, bigEndian, d1, profile.HueSatMapEncoding);
            profile.Illuminants.Add(illum1);
        }

        if (ReadCalibration(stream, ifd, bigEndian, 2) is { } illum2)
        {
            if (hsmDims is { } d2 && ifd.Find(DngTagCode.ProfileHueSatMapData2) is { } hsm2Entry)
                illum2.HueSatMap = ReadHueSatMap(stream, hsm2Entry, bigEndian, d2, profile.HueSatMapEncoding);
            profile.Illuminants.Add(illum2);

            // Native IlluminantModel is 3 when illuminants 2 and 3 are both known (not lsUnknown) and each has a
            // ColorMatrix (dng_camera_profile.cpp); only then is illuminant 3 used.
            bool second = illum2.ColorMatrix is not null && ifd.Find(DngTagCode.CalibrationIlluminant2) is { } c2 && c2.GetScalarUInt(bigEndian) != 0;
            bool third = ifd.Find(DngTagCode.CalibrationIlluminant3) is { } c3 && c3.GetScalarUInt(bigEndian) != 0;
            if (second && third && ReadCalibration(stream, ifd, bigEndian, 3) is { ColorMatrix: not null } illum3)
            {
                if (hsmDims is { } d3 && ifd.Find(DngTagCode.ProfileHueSatMapData3) is { } hsm3Entry)
                    illum3.HueSatMap = ReadHueSatMap(stream, hsm3Entry, bigEndian, d3, profile.HueSatMapEncoding);
                profile.Illuminants.Add(illum3);
            }
        }

        bool hasProfileData = profile.Illuminants.Count > 0
            || (profile.ToneCurve is { Length: > 0 });

        return hasProfileData ? profile : null;
    }

    /// <summary>Reads an ASCII tag, or null when absent. Trailing NUL bytes are removed.</summary>
    public static string? ReadAsciiTag(DngStream stream, TiffIfd ifd, DngTagCode tag)
    {
        if (ifd.Find(tag) is not { } entry) return null;
        var text = System.Text.Encoding.ASCII.GetString(ReadAllBytes(stream, entry).Span);
        return text.TrimEnd('\0');
    }

    private static CalibrationIlluminant? ReadCalibration(
        DngStream stream,
        TiffIfd ifd,
        bool bigEndian,
        int index)
    {
        var (illuminantTag, colorTag, forwardTag, calibrationTag) = index switch
        {
            1 => (DngTagCode.CalibrationIlluminant1, DngTagCode.ColorMatrix1, DngTagCode.ForwardMatrix1, DngTagCode.CameraCalibration1),
            2 => (DngTagCode.CalibrationIlluminant2, DngTagCode.ColorMatrix2, DngTagCode.ForwardMatrix2, DngTagCode.CameraCalibration2),
            _ => (DngTagCode.CalibrationIlluminant3, DngTagCode.ColorMatrix3, DngTagCode.ForwardMatrix3, DngTagCode.CameraCalibration3),
        };

        // Native: an absent LightSource is lsUnknown (0 K), not a default temperature.
        uint lightCode = ifd.Find(illuminantTag) is { } illuminantEntry
            ? illuminantEntry.GetScalarUInt(bigEndian)
            : 0u;
        NativeIlluminants.TryGet(lightCode, out double resolvedKelvin, out XyCoord whitePoint);

        var colorMatrix = ReadColorLikeMatrix(stream, ifd.Find(colorTag), bigEndian);
        var forwardMatrix = ReadColorLikeMatrix(stream, ifd.Find(forwardTag), bigEndian);
        var cameraCalibration = ReadSquareMatrix(stream, ifd.Find(calibrationTag), bigEndian);

        // An illuminant without a ColorMatrix or ForwardMatrix cannot calibrate
        // anything (CameraCalibration alone is not enough). Treat it as absent so
        // the render falls back to the identity transform instead of throwing.
        if (colorMatrix is null && forwardMatrix is null)
            return null;

        return new CalibrationIlluminant
        {
            Kelvin = resolvedKelvin,
            WhitePoint = whitePoint,
            ColorMatrix = colorMatrix,
            ForwardMatrix = forwardMatrix,
            CameraCalibration = cameraCalibration,
        };
    }

    private static DngMatrix? ReadColorLikeMatrix(DngStream stream, TiffIfdEntry? entry, bool bigEndian)
    {
        if (entry is null) return null;

        var flat = ReadSRationalDoubles(stream, entry, bigEndian);
        if (flat.Length == 0) return null;
        if (flat.Length % 3 != 0)
            DngThrow.BadFormat($"Tag {entry.Tag}: expected 3×N matrix payload, got {flat.Length} values");

        int cols = flat.Length / 3;
        if (cols <= 0 || cols > DngLimits.MaxColorPlanes)
            DngThrow.BadFormat($"Tag {entry.Tag}: unsupported matrix width {cols}");

        return ToMatrix(flat, 3, cols);
    }

    private static DngMatrix? ReadSquareMatrix(DngStream stream, TiffIfdEntry? entry, bool bigEndian)
    {
        if (entry is null) return null;

        var flat = ReadSRationalDoubles(stream, entry, bigEndian);
        if (flat.Length == 0) return null;

        int size = (int)System.Math.Sqrt(flat.Length);
        if (size * size != flat.Length)
            DngThrow.BadFormat($"Tag {entry.Tag}: expected square matrix payload, got {flat.Length} values");
        if (size <= 0 || size > DngLimits.MaxColorPlanes)
            DngThrow.BadFormat($"Tag {entry.Tag}: unsupported matrix size {size}×{size}");

        return ToMatrix(flat, size, size);
    }

    private static DngMatrix ToMatrix(double[] flat, int rows, int cols)
    {
        var matrix = new DngMatrix(rows, cols);
        for (int row = 0; row < rows; row++)
            for (int col = 0; col < cols; col++)
                matrix[row, col] = flat[row * cols + col];
        return matrix;
    }

    private static DngVector ToVector(double[] values, DngTagCode tag)
    {
        if (values.Length > DngLimits.MaxColorPlanes)
            DngThrow.BadFormat($"Tag {tag}: expected <= {DngLimits.MaxColorPlanes} values, got {values.Length}");

        var vector = new DngVector(values.Length);
        for (int i = 0; i < values.Length; i++)
            vector[i] = values[i];
        return vector;
    }

    private static (double Input, double Output)[]? ReadToneCurve(
        DngStream stream,
        TiffIfdEntry entry,
        bool bigEndian)
    {
        if (entry.Type != TiffDataType.Float) return null;

        var bytes = ReadAllBytes(stream, entry);
        if ((bytes.Length % 4) != 0)
            return null;

        int valueCount = bytes.Length / 4;
        if (valueCount < 4 || (valueCount % 2) != 0)
            return null;

        var points = new (double Input, double Output)[valueCount / 2];
        var span = bytes.Span;

        for (int i = 0; i < points.Length; i++)
        {
            int offset = i * 8;
            float input = bigEndian
                ? BinaryPrimitives.ReadSingleBigEndian(span.Slice(offset, 4))
                : BinaryPrimitives.ReadSingleLittleEndian(span.Slice(offset, 4));
            float output = bigEndian
                ? BinaryPrimitives.ReadSingleBigEndian(span.Slice(offset + 4, 4))
                : BinaryPrimitives.ReadSingleLittleEndian(span.Slice(offset + 4, 4));
            points[i] = (input, output);
        }

        return points;
    }

    /// <summary>A numeric tag's values whatever its type (native <c>TagValue_real64</c>); empty when not numeric.</summary>
    private static double[] ReadReal64(DngStream stream, TiffIfdEntry entry, bool bigEndian) =>
        TiffValues.ToReal64(ReadAllBytes(stream, entry).Span, entry.Type, (long)entry.Count, bigEndian) ?? [];

    private static double[] ReadURationalDoubles(DngStream stream, TiffIfdEntry entry, bool bigEndian)
    {
        if (entry.Type != TiffDataType.Rational) return [];

        var bytes = ReadAllBytes(stream, entry);
        int count = bytes.Length / 8;
        var values = new double[count];
        var span = bytes.Span;

        for (int i = 0; i < count; i++)
        {
            uint numerator = bigEndian
                ? BinaryPrimitives.ReadUInt32BigEndian(span[(i * 8)..])
                : BinaryPrimitives.ReadUInt32LittleEndian(span[(i * 8)..]);
            uint denominator = bigEndian
                ? BinaryPrimitives.ReadUInt32BigEndian(span[(i * 8 + 4)..])
                : BinaryPrimitives.ReadUInt32LittleEndian(span[(i * 8 + 4)..]);
            values[i] = denominator != 0 ? (double)numerator / denominator : 0.0;
        }

        return values;
    }

    private static double[] ReadSRationalDoubles(DngStream stream, TiffIfdEntry entry, bool bigEndian)
    {
        if (entry.Type != TiffDataType.SRational) return [];

        var bytes = ReadAllBytes(stream, entry);
        int count = bytes.Length / 8;
        var values = new double[count];
        var span = bytes.Span;

        for (int i = 0; i < count; i++)
        {
            int numerator = bigEndian
                ? BinaryPrimitives.ReadInt32BigEndian(span[(i * 8)..])
                : BinaryPrimitives.ReadInt32LittleEndian(span[(i * 8)..]);
            int denominator = bigEndian
                ? BinaryPrimitives.ReadInt32BigEndian(span[(i * 8 + 4)..])
                : BinaryPrimitives.ReadInt32LittleEndian(span[(i * 8 + 4)..]);
            values[i] = denominator != 0 ? (double)numerator / denominator : 0.0;
        }

        return values;
    }

    private static double[] ReadFloatDoubles(DngStream stream, TiffIfdEntry entry, bool bigEndian)
    {
        if (entry.Type != TiffDataType.Float) return [];

        var bytes = ReadAllBytes(stream, entry);
        int count = bytes.Length / 4;
        var values = new double[count];
        var span = bytes.Span;

        for (int i = 0; i < count; i++)
            values[i] = bigEndian
                ? BinaryPrimitives.ReadSingleBigEndian(span[(i * 4)..])
                : BinaryPrimitives.ReadSingleLittleEndian(span[(i * 4)..]);

        return values;
    }

    // Sanity cap on samples read from a profile table. Native has no limit for these
    // tags; this only bounds memory use on malformed files.
    private const long TableMaxSamples = 1L << 22;

    /// <summary>
    /// Builds a hue/sat or look table from its dims and data. As native does, a table that
    /// does not match its dims is skipped (null), not an error. The data count is checked
    /// before anything is read. Full tables (hue*sat*val*3 values) and tables with sat 0
    /// omitted (hue*(sat-1)*val*3 values) are accepted; omitted sat-0 entries are identity.
    /// Non-finite entries are replaced by identity.
    /// </summary>
    private static HueSatMap? ReadTable(
        DngStream stream,
        TiffIfdEntry dataEntry,
        bool bigEndian,
        (int Hue, int Sat, int Val) dims,
        ProfileTableEncoding encoding)
    {
        if (dataEntry.Type != TiffDataType.Float) return null;

        var (h, s, v) = dims;
        // Per-axis cap first, so the product below cannot overflow.
        if (h > 4096 || s > 4096 || v > 4096) return null;
        long samples = (long)h * s * v;
        if (samples > TableMaxSamples) return null;

        long full = samples * 3;
        long omitted = (long)h * (s - 1) * v * 3;
        long count = (long)dataEntry.Count;
        bool omitSat0 = s > 1 && count == omitted && count != full;
        if (count != full && !omitSat0) return null;

        var doubles = ReadFloatDoubles(stream, dataEntry, bigEndian);
        if (doubles.Length != count) return null;

        var floats = new float[full];
        if (!omitSat0)
        {
            for (int i = 0; i < floats.Length; i++)
                floats[i] = Known((float)doubles[i], i % 3);
        }
        else
        {
            int src = 0;
            for (int vi = 0; vi < v; vi++)
                for (int hi = 0; hi < h; hi++)
                    for (int si = 0; si < s; si++)
                    {
                        int dst = ((vi * h + hi) * s + si) * 3;
                        if (si == 0)
                        {
                            floats[dst] = 0f;
                            floats[dst + 1] = 1f;
                            floats[dst + 2] = 1f;
                            continue;
                        }
                        for (int c = 0; c < 3; c++)
                            floats[dst + c] = Known((float)doubles[src + c], c);
                        src += 3;
                    }
        }

        return new HueSatMap(h, s, v, floats) { ValueEncoding = encoding };

        // Identity for a non-finite entry: hue shift 0, sat scale 1, val scale 1.
        static float Known(float x, int component) =>
            float.IsFinite(x) ? x : (component == 0 ? 0f : 1f);
    }

    private static HueSatMap? ReadLookTable(DngStream stream, TiffIfd ifd, bool bigEndian, ProfileTableEncoding encoding)
    {
        if (ifd.Find(DngTagCode.ProfileLookTableDims) is not { } dimsEntry
            || ifd.Find(DngTagCode.ProfileLookTableData) is not { } dataEntry)
            return null;

        if (ReadHueSatMapDims(stream, dimsEntry, bigEndian) is not { } dims) return null;
        return ReadTable(stream, dataEntry, bigEndian, dims, encoding);
    }

    /// <summary>
    /// ProfileHueSatMapDims / ProfileLookTableDims: 2 or 3 Longs (HueDivisions,
    /// SatDivisions[, ValDivisions]). With 2 values there is one value division (native).
    /// </summary>
    private static (int Hue, int Sat, int Val)? ReadHueSatMapDims(DngStream stream, TiffIfdEntry entry, bool bigEndian)
    {
        if (entry.Type != TiffDataType.Long || entry.Count is not (2 or 3)) return null;

        var bytes = ReadAllBytes(stream, entry).ToArray();
        if ((ulong)bytes.Length < entry.Count * 4) return null;

        int U(int i)
        {
            uint raw = bigEndian
                ? BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(i * 4, 4))
                : BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(i * 4, 4));
            return raw > int.MaxValue ? -1 : (int)raw;
        }

        int hue = U(0);
        int sat = U(1);
        int val = entry.Count == 3 ? U(2) : 1;

        if (hue <= 0 || sat <= 0 || val <= 0) return null;
        return (hue, sat, val);
    }

    private static HueSatMap? ReadHueSatMap(
        DngStream stream,
        TiffIfdEntry entry,
        bool bigEndian,
        (int Hue, int Sat, int Val) dims,
        ProfileTableEncoding encoding)
        => ReadTable(stream, entry, bigEndian, dims, encoding);

    private static double ReadScalarSRationalDouble(DngStream stream, TiffIfdEntry entry, bool bigEndian)
    {
        var values = ReadSRationalDoubles(stream, entry, bigEndian);
        return values.Length > 0 ? values[0] : 0.0;
    }

    /// <summary>The bytes of an entry (inline or out of line), empty when malformed.</summary>
    public static ReadOnlyMemory<byte> ReadTagBytes(DngStream stream, TiffIfdEntry entry) => ReadAllBytes(stream, entry);

    private static ReadOnlyMemory<byte> ReadAllBytes(DngStream stream, TiffIfdEntry entry)
    {
        if (entry.IsInline)
        {
            int length = (int)System.Math.Min(entry.PayloadSize, (ulong)entry.InlineValue.Length);
            return entry.InlineValue[..length];
        }

        // A value that runs past the end of the file is malformed: report it as empty before allocating.
        if (entry.PayloadSize > int.MaxValue || entry.ValueOffset < 0
            || (ulong)entry.ValueOffset + entry.PayloadSize > (ulong)stream.Length)
            return ReadOnlyMemory<byte>.Empty;

        var buffer = new byte[(int)entry.PayloadSize];
        long saved = stream.Position;
        try
        {
            stream.Position = entry.ValueOffset;
            stream.ReadExactly(buffer);
        }
        finally
        {
            stream.Position = saved;
        }

        return buffer;
    }

}
