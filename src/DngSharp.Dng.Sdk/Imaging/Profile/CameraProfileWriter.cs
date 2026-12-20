using System.Buffers.Binary;
using DngSharp.Dng.Sdk.Math;
using DngSharp.Dng.Sdk.Render;
using DngSharp.Dng.Sdk.Tiff;
using DngSharp.Dng.Sdk.Writer;

namespace DngSharp.Dng.Sdk.Imaging.Profile;

/// <summary>
/// Serialises a <see cref="DngCameraProfile"/> into the profile tags that
/// <see cref="CameraProfileReader"/> reads. Used for standalone .dcp files and
/// for embedding an edited profile in a DNG. Members that are null or at their
/// default value write nothing.
/// </summary>
public static class CameraProfileWriter
{
    // Denominator for SRATIONAL matrix values (1e-5 resolution).
    private const int Denominator = 100000;

    /// <summary>Builds the profile tag entries. Entries are not sorted; the caller orders them.</summary>
    public static List<TiffEntryToWrite> BuildEntries(DngCameraProfile profile, bool bigEndian)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var list = new List<TiffEntryToWrite>();

        if (!string.IsNullOrEmpty(profile.Name))
            list.Add(TagBuilder.Ascii(DngTagCode.ProfileName, profile.Name));
        if (!string.IsNullOrEmpty(profile.CopyrightInfo))
            list.Add(TagBuilder.Ascii(DngTagCode.ProfileCopyright, profile.CopyrightInfo));
        if (!string.IsNullOrEmpty(profile.CalibrationSignatureText))
            list.Add(TagBuilder.Ascii(DngTagCode.ProfileCalibrationSignature, profile.CalibrationSignatureText));

        // Up to three calibration illuminants. The third (DNG 1.6) only under the triple-illuminant model, as native
        // writes it (dng_image_writer.cpp).
        int illuminantCount = System.Math.Min(profile.Illuminants.Count, profile.UsesTripleIlluminantModel ? 3 : 2);
        for (int i = 0; i < illuminantCount; i++)
        {
            var ill = profile.Illuminants[i];
            var (lightTag, cmTag, fmTag, ccTag) = i switch
            {
                0 => (DngTagCode.CalibrationIlluminant1, DngTagCode.ColorMatrix1, DngTagCode.ForwardMatrix1, DngTagCode.CameraCalibration1),
                1 => (DngTagCode.CalibrationIlluminant2, DngTagCode.ColorMatrix2, DngTagCode.ForwardMatrix2, DngTagCode.CameraCalibration2),
                _ => (DngTagCode.CalibrationIlluminant3, DngTagCode.ColorMatrix3, DngTagCode.ForwardMatrix3, DngTagCode.CameraCalibration3),
            };
            list.Add(TagBuilder.UInt16(lightTag, ExifLightSource(ill), bigEndian));
            if (ill.ColorMatrix is { } cm)
                list.Add(Matrix(cmTag, cm, bigEndian));
            if (ill.ForwardMatrix is { } fm)
                list.Add(Matrix(fmTag, fm, bigEndian));
            if (ill.CameraCalibration is { } cc)
                list.Add(Matrix(ccTag, cc, bigEndian));
        }

        // Hue/sat tables. One set of dims is shared by both illuminants' data tags.
        var hsm = profile.Illuminants.Count > 0 ? profile.Illuminants[0].HueSatMap : null;
        if (hsm is not null)
        {
            list.Add(Dims(DngTagCode.ProfileHueSatMapDims, hsm, bigEndian));
            list.Add(TableData(DngTagCode.ProfileHueSatMapData1, hsm, bigEndian));
            if (profile.Illuminants.Count > 1 && profile.Illuminants[1].HueSatMap is { } hsm2
                && SameDims(hsm, hsm2))
                list.Add(TableData(DngTagCode.ProfileHueSatMapData2, hsm2, bigEndian));
            if (illuminantCount > 2 && profile.Illuminants[2].HueSatMap is { } hsm3
                && SameDims(hsm, hsm3))
                list.Add(TableData(DngTagCode.ProfileHueSatMapData3, hsm3, bigEndian));
        }
        if (profile.HueSatMapEncoding != ProfileTableEncoding.Linear && hsm is not null)
            list.Add(TagBuilder.UInt32(DngTagCode.ProfileHueSatMapEncoding, (uint)profile.HueSatMapEncoding, bigEndian));

        if (profile.LookTable is { } look)
        {
            list.Add(Dims(DngTagCode.ProfileLookTableDims, look, bigEndian));
            list.Add(TableData(DngTagCode.ProfileLookTableData, look, bigEndian));
            if (profile.LookTableEncoding != ProfileTableEncoding.Linear)
                list.Add(TagBuilder.UInt32(DngTagCode.ProfileLookTableEncoding, (uint)profile.LookTableEncoding, bigEndian));
        }

        if (profile.ToneCurve is { Length: > 0 } curve)
        {
            var pairs = new float[curve.Length * 2];
            for (int i = 0; i < curve.Length; i++)
            {
                pairs[i * 2] = (float)curve[i].Input;
                pairs[i * 2 + 1] = (float)curve[i].Output;
            }
            list.Add(TagBuilder.FloatArray(DngTagCode.ProfileToneCurve, pairs, bigEndian));
        }

        if (profile.BaselineExposureOffset != 0.0)
            list.Add(TagBuilder.SRationalArray(DngTagCode.BaselineExposureOffset, [profile.BaselineExposureOffset], bigEndian, Denominator));
        if (profile.GainMap is { } gainMap && profile.GainTableSource != GainTableSource.RawIfdLegacy)
            list.Add(TagBuilder.Undefined(DngTagCode.ProfileGainTableMap2, gainMap.ToBytes(version2: true, bigEndian)));
        if (profile.RgbTables is { } rgbTables)
            list.Add(TagBuilder.Undefined(DngTagCode.RGBTables, rgbTables.ToBytes(bigEndian)));
        if (profile.DynamicRange != ProfileDynamicRange.StandardDynamicRange)
            list.Add(DynamicRangeEntry(profile, bigEndian));
        if (profile.DefaultBlackRender != DefaultBlackRender.Auto)
            list.Add(TagBuilder.UInt32(DngTagCode.DefaultBlackRender, (uint)profile.DefaultBlackRender, bigEndian));

        return list;
    }

    /// <summary>ProfileDynamicRange: UNDEFINED, 8 bytes: version 1, range, hint_max (float), in the file byte order.</summary>
    private static TiffEntryToWrite DynamicRangeEntry(DngCameraProfile profile, bool bigEndian)
    {
        var bytes = new byte[8];
        if (bigEndian)
        {
            BinaryPrimitives.WriteUInt16BigEndian(bytes, 1);
            BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(2), (ushort)profile.DynamicRange);
            BinaryPrimitives.WriteSingleBigEndian(bytes.AsSpan(4), profile.HintMaxOutputValue);
        }
        else
        {
            BinaryPrimitives.WriteUInt16LittleEndian(bytes, 1);
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(2), (ushort)profile.DynamicRange);
            BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(4), profile.HintMaxOutputValue);
        }
        return TagBuilder.Undefined(DngTagCode.ProfileDynamicRange, bytes);
    }

    private static TiffEntryToWrite Matrix(DngTagCode tag, DngMatrix m, bool bigEndian)
    {
        var values = new double[m.Rows * m.Cols];
        for (int r = 0; r < m.Rows; r++)
            for (int c = 0; c < m.Cols; c++)
                values[r * m.Cols + c] = m[r, c];
        return TagBuilder.SRationalArray(tag, values, bigEndian, Denominator);
    }

    private static TiffEntryToWrite Dims(DngTagCode tag, HueSatMap map, bool bigEndian)
        => TagBuilder.UInt32Array(tag, [(uint)map.HueDivisions, (uint)map.SatDivisions, (uint)map.ValDivisions], bigEndian);

    private static TiffEntryToWrite TableData(DngTagCode tag, HueSatMap map, bool bigEndian)
    {
        var floats = new float[map.EntryCount * 3];
        map.CopyTo(floats);
        return TagBuilder.FloatArray(tag, floats, bigEndian);
    }

    private static bool SameDims(HueSatMap a, HueSatMap b) =>
        a.HueDivisions == b.HueDivisions && a.SatDivisions == b.SatDivisions && a.ValDivisions == b.ValDivisions;

    /// <summary>
    /// The EXIF light-source code to write. The code as read is kept when native reads it back to the same temperature
    /// and white point. Otherwise a code whose temperature and white point both match is used (so D55 and standard
    /// light B, both 5500 K, stay distinct), and failing that the nearest temperature, standard illuminants first. 0
    /// (unknown) only for a temperature not above 0.
    /// </summary>
    private static ushort ExifLightSource(CalibrationIlluminant ill)
    {
        if (ill.LightSource is { } read && read <= ushort.MaxValue
            && Matches((ushort)read, ill)) return (ushort)read;
        if (ill.Kelvin <= 0) return 0;
        // Standard illuminants first, so 5500 K at D55 is D55 (20), not Daylight (1), which reads back the same.
        ushort[] codes = [17, 21, 23, 20, 22, 24, 2, 12, 13, 15, 16];
        foreach (var code in codes)
            if (Matches(code, ill)) return code;
        for (ushort code = 1; code <= 24; code++)
            if (Matches(code, ill)) return code;
        ushort best = codes[0];
        double bestDistance = double.MaxValue;
        foreach (var code in codes)
        {
            Color.NativeIlluminants.TryGet(code, out double k, out _);
            double d = System.Math.Abs(k - ill.Kelvin);
            if (d < bestDistance) (best, bestDistance) = (code, d);
        }
        return best;
    }

    /// <summary>A known code (not lsOther) that native reads back to this illuminant's temperature and white point.</summary>
    private static bool Matches(ushort code, CalibrationIlluminant ill)
    {
        if (code == 0 || !Color.NativeIlluminants.TryGet(code, out double k, out var xy)) return false;
        return System.Math.Abs(k - ill.Kelvin) < 0.5
            && System.Math.Abs(xy.X - ill.WhitePoint.X) < 1e-4 && System.Math.Abs(xy.Y - ill.WhitePoint.Y) < 1e-4;
    }
}
