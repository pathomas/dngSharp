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

        // Up to two calibration illuminants (the reader reads 1 and 2).
        for (int i = 0; i < profile.Illuminants.Count && i < 2; i++)
        {
            var ill = profile.Illuminants[i];
            bool first = i == 0;
            list.Add(TagBuilder.UInt16(first ? DngTagCode.CalibrationIlluminant1 : DngTagCode.CalibrationIlluminant2,
                ExifLightSourceFromKelvin(ill.Kelvin), bigEndian));
            if (ill.ColorMatrix is { } cm)
                list.Add(Matrix(first ? DngTagCode.ColorMatrix1 : DngTagCode.ColorMatrix2, cm, bigEndian));
            if (ill.ForwardMatrix is { } fm)
                list.Add(Matrix(first ? DngTagCode.ForwardMatrix1 : DngTagCode.ForwardMatrix2, fm, bigEndian));
            if (ill.CameraCalibration is { } cc)
                list.Add(Matrix(first ? DngTagCode.CameraCalibration1 : DngTagCode.CameraCalibration2, cc, bigEndian));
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
    /// Nearest EXIF light-source code for a CCT. The reader maps the code back to a
    /// standard CCT, so a non-standard kelvin is approximated.
    /// </summary>
    private static ushort ExifLightSourceFromKelvin(double kelvin)
    {
        if (kelvin <= 0) return 0;
        (ushort Code, double K)[] table =
        [
            (0, 5000), (1, 5500), (2, 4000), (3, 2850), (17, 2856), (18, 5503),
            (19, 6774), (21, 6504), (22, 7504), (23, 5003), (24, 3200),
        ];
        var best = table[0];
        foreach (var entry in table)
            if (System.Math.Abs(entry.K - kelvin) < System.Math.Abs(best.K - kelvin)) best = entry;
        return best.Code;
    }
}
