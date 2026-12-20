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

        // Up to three calibration illuminants (DNG 1.6 adds the third).
        for (int i = 0; i < profile.Illuminants.Count && i < 3; i++)
        {
            var ill = profile.Illuminants[i];
            var (lightTag, cmTag, fmTag, ccTag) = i switch
            {
                0 => (DngTagCode.CalibrationIlluminant1, DngTagCode.ColorMatrix1, DngTagCode.ForwardMatrix1, DngTagCode.CameraCalibration1),
                1 => (DngTagCode.CalibrationIlluminant2, DngTagCode.ColorMatrix2, DngTagCode.ForwardMatrix2, DngTagCode.CameraCalibration2),
                _ => (DngTagCode.CalibrationIlluminant3, DngTagCode.ColorMatrix3, DngTagCode.ForwardMatrix3, DngTagCode.CameraCalibration3),
            };
            list.Add(TagBuilder.UInt16(lightTag, ExifLightSourceFromKelvin(ill.Kelvin), bigEndian));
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
            if (profile.Illuminants.Count > 2 && profile.Illuminants[2].HueSatMap is { } hsm3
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
    /// Nearest EXIF light-source code for a CCT. The reader maps the code back to a
    /// standard CCT, so a non-standard kelvin is approximated.
    /// </summary>
    /// <summary>
    /// The EXIF light source whose native temperature (<see cref="Color.NativeIlluminants"/>, as native reads the code
    /// back) is nearest <paramref name="kelvin"/>; 0 (unknown) only for a temperature not above 0. Standard illuminants
    /// come first, so a tie picks A, D65, D50, D55 or D75 before a fluorescent or weather code.
    /// </summary>
    private static ushort ExifLightSourceFromKelvin(double kelvin)
    {
        if (kelvin <= 0) return 0;
        ushort[] codes = [17, 21, 23, 20, 22, 24, 2, 12, 13, 15, 16];
        ushort best = codes[0];
        double bestDistance = double.MaxValue;
        foreach (var code in codes)
        {
            Color.NativeIlluminants.TryGet(code, out double k, out _);
            double d = System.Math.Abs(k - kelvin);
            if (d < bestDistance) (best, bestDistance) = (code, d);
        }
        return best;
    }
}
