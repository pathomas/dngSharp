using System.Buffers.Binary;
using DngSharp.Dng.Sdk.Errors;

namespace DngSharp.Dng.Sdk.Imaging.Profile;

/// <summary>Sample type of a gain table map (native <c>DataType</c>).</summary>
public enum GainTableDataType : uint
{
    UInt8 = 0,
    UInt16 = 1,
    Float16 = 2,
    Float32 = 3,
}

/// <summary>
/// ProfileGainTableMap / ProfileGainTableMap2: a grid of gain tables over the image, each
/// table indexed by a weighted input level. Mirrors <c>dng_gain_table_map</c>
/// (<c>dng_gain_map.cpp</c>, <c>GetStream</c>). Samples are stored decoded to float32;
/// the original encoded bytes are kept so the tag can be written back unchanged.
/// </summary>
public sealed class GainTableMap
{
    // Native limits (dng_sdk_limits.h).
    private const float MinGainValue = 0.000244140625f; // 1 / 4096
    private const float MaxGainValue = 4096.0f;
    private const float MinGamma = 0.125f;
    private const float MaxGamma = 8.0f;

    private readonly float[] _samples;
    private readonly byte[] _rawData;
    // Byte order the raw samples were read in; ToBytes swaps them when the target differs.
    private bool _sourceBigEndian;

    private GainTableMap(
        int pointsV, int pointsH, double spacingV, double spacingH, double originV, double originH,
        int numTablePoints, float[] weights, GainTableDataType dataType, float gamma, float gainMin, float gainMax,
        float[] samples, byte[] rawData)
    {
        PointsV = pointsV;
        PointsH = pointsH;
        SpacingV = spacingV;
        SpacingH = spacingH;
        OriginV = originV;
        OriginH = originH;
        NumTablePoints = numTablePoints;
        InputWeights = weights;
        DataType = dataType;
        Gamma = gamma;
        GainMin = gainMin;
        GainMax = gainMax;
        _samples = samples;
        _rawData = rawData;
    }

    public int PointsV { get; }
    public int PointsH { get; }
    public double SpacingV { get; }
    public double SpacingH { get; }
    public double OriginV { get; }
    public double OriginH { get; }
    public int NumTablePoints { get; }

    /// <summary>MapInputWeights: five weights for R, G, B, min and max.</summary>
    public float[] InputWeights { get; }

    public GainTableDataType DataType { get; }
    public float Gamma { get; }
    public float GainMin { get; }
    public float GainMax { get; }

    /// <summary>Gain at grid point (row, col) for table entry <paramref name="table"/>.</summary>
    public float Entry(int row, int col, int table) => _samples[(row * PointsH + col) * NumTablePoints + table];

    /// <summary>
    /// Parses a gain table map tag. <paramref name="version2"/> selects ProfileGainTableMap2
    /// (80-byte header with data type, gamma and gain range); otherwise the 64-byte legacy
    /// header. Throws <see cref="DngException"/> on any malformed field, as native does.
    /// </summary>
    public static GainTableMap Parse(ReadOnlySpan<byte> tag, bool version2, bool bigEndian)
    {
        int headerBytes = version2 ? 80 : 64;
        if (tag.Length < headerBytes)
            throw Bad("ProfileGainTableMap tag is truncated.");

        uint pointsV = U32(tag, 0, bigEndian);
        uint pointsH = U32(tag, 4, bigEndian);
        double spacingV = F64(tag, 8, bigEndian);
        double spacingH = F64(tag, 16, bigEndian);
        double originV = F64(tag, 24, bigEndian);
        double originH = F64(tag, 32, bigEndian);
        uint numTablePoints = U32(tag, 40, bigEndian);

        var weights = new float[5];
        for (int i = 0; i < 5; i++)
            weights[i] = F32(tag, 44 + i * 4, bigEndian);

        GainTableDataType dataType = GainTableDataType.Float32;
        float gamma = 1f, gainMin = 1f, gainMax = 1f;
        if (version2)
        {
            uint dt = U32(tag, 64, bigEndian);
            gamma = F32(tag, 68, bigEndian);
            gainMin = F32(tag, 72, bigEndian);
            gainMax = F32(tag, 76, bigEndian);

            if (dt > 3) throw Bad("Unsupported DataType in ProfileGainTableMap2.");
            dataType = (GainTableDataType)dt;
            if (!float.IsFinite(gamma) || gamma < MinGamma || gamma > MaxGamma)
                throw Bad("Gamma out of range in ProfileGainTableMap2.");
            if (!float.IsFinite(gainMin) || gainMin < MinGainValue)
                throw Bad("GainMin out of range in ProfileGainTableMap2.");
            if (!float.IsFinite(gainMax) || gainMax > MaxGainValue)
                throw Bad("GainMax out of range in ProfileGainTableMap2.");
        }

        // A single point on an axis has no spacing or origin (native forces these).
        if (pointsV == 1) { spacingV = 1.0; originV = 0.0; }
        if (pointsH == 1) { spacingH = 1.0; originH = 0.0; }

        float sv = (float)spacingV, sh = (float)spacingH, ov = (float)originV, oh = (float)originH;
        if (pointsV < 1 || pointsH < 1 || numTablePoints < 1
            || !float.IsFinite(sv) || !float.IsFinite(sh) || sv <= 0f || sh <= 0f
            || !float.IsFinite(ov) || !float.IsFinite(oh))
            throw Bad("ProfileGainTableMap grid or spacing is invalid.");

        int bytesPerEntry = dataType switch
        {
            GainTableDataType.UInt8 => 1,
            GainTableDataType.UInt16 or GainTableDataType.Float16 => 2,
            _ => 4,
        };

        // Sample count and byte count, checked in 64 bits before any allocation.
        long samples = (long)pointsV * pointsH * numTablePoints;
        if (samples > int.MaxValue / 4)
            throw Bad("ProfileGainTableMap is too large.");
        long dataBytes = samples * bytesPerEntry;
        if ((long)headerBytes + dataBytes > tag.Length)
            throw Bad("ProfileGainTableMap table data is truncated.");

        var raw = tag.Slice(headerBytes, (int)dataBytes).ToArray();
        var values = new float[samples];
        for (long i = 0; i < samples; i++)
        {
            ReadOnlySpan<byte> at = raw.AsSpan((int)(i * bytesPerEntry), bytesPerEntry);
            float x = dataType switch
            {
                GainTableDataType.UInt8 => gainMin + (at[0] * (1f / 255f)) * (gainMax - gainMin),
                GainTableDataType.UInt16 => gainMin
                    + (U16(at, 0, bigEndian) * (1f / 65535f)) * (gainMax - gainMin),
                GainTableDataType.Float16 => (float)BitConverter.UInt16BitsToHalf(U16(at, 0, bigEndian)),
                _ => F32(at, 0, bigEndian),
            };

            // Native rejects out-of-range and NaN entries (an unset NaN compares false).
            if (x < MinGainValue || x > MaxGainValue)
                throw Bad("ProfileGainTableMap entry value out of range.");
            if (float.IsNaN(x))
                throw Bad("Invalid ProfileGainTableMap entry value.");
            values[i] = x;
        }

        var map = new GainTableMap(
            (int)pointsV, (int)pointsH, spacingV, spacingH, originV, originH, (int)numTablePoints,
            weights, dataType, gamma, gainMin, gainMax, values, raw);
        map._sourceBigEndian = bigEndian;
        return map;
    }

    /// <summary>
    /// Serialises the map: the header from these fields, then the original sample bytes.
    /// Round-trips the tag exactly when it was parsed from bytes.
    /// </summary>
    public byte[] ToBytes(bool version2, bool bigEndian)
    {
        int headerBytes = version2 ? 80 : 64;
        var bytes = new byte[headerBytes + _rawData.Length];
        var span = bytes.AsSpan();
        PutU32(span, 0, (uint)PointsV, bigEndian);
        PutU32(span, 4, (uint)PointsH, bigEndian);
        PutF64(span, 8, SpacingV, bigEndian);
        PutF64(span, 16, SpacingH, bigEndian);
        PutF64(span, 24, OriginV, bigEndian);
        PutF64(span, 32, OriginH, bigEndian);
        PutU32(span, 40, (uint)NumTablePoints, bigEndian);
        for (int i = 0; i < 5; i++)
            PutF32(span, 44 + i * 4, InputWeights[i], bigEndian);
        if (version2)
        {
            PutU32(span, 64, (uint)DataType, bigEndian);
            PutF32(span, 68, Gamma, bigEndian);
            PutF32(span, 72, GainMin, bigEndian);
            PutF32(span, 76, GainMax, bigEndian);
        }
        var raw = (byte[])_rawData.Clone();
        if (bigEndian != _sourceBigEndian) SwapSamples(raw, DataType);
        raw.CopyTo(bytes, headerBytes);
        return bytes;
    }

    /// <summary>Reverses the byte order of each sample in place. UInt8 samples are unaffected.</summary>
    private static void SwapSamples(byte[] raw, GainTableDataType dataType)
    {
        int size = dataType switch { GainTableDataType.UInt8 => 1, GainTableDataType.Float32 => 4, _ => 2 };
        if (size == 1) return;
        for (int at = 0; at + size <= raw.Length; at += size)
            Array.Reverse(raw, at, size);
    }

    private static DngException Bad(string message) => new(DngError.BadFormat, message);

    private static uint U32(ReadOnlySpan<byte> s, int at, bool be) =>
        be ? BinaryPrimitives.ReadUInt32BigEndian(s.Slice(at, 4)) : BinaryPrimitives.ReadUInt32LittleEndian(s.Slice(at, 4));

    private static ushort U16(ReadOnlySpan<byte> s, int at, bool be) =>
        be ? BinaryPrimitives.ReadUInt16BigEndian(s.Slice(at, 2)) : BinaryPrimitives.ReadUInt16LittleEndian(s.Slice(at, 2));

    private static float F32(ReadOnlySpan<byte> s, int at, bool be) =>
        be ? BinaryPrimitives.ReadSingleBigEndian(s.Slice(at, 4)) : BinaryPrimitives.ReadSingleLittleEndian(s.Slice(at, 4));

    private static double F64(ReadOnlySpan<byte> s, int at, bool be) =>
        be ? BinaryPrimitives.ReadDoubleBigEndian(s.Slice(at, 8)) : BinaryPrimitives.ReadDoubleLittleEndian(s.Slice(at, 8));

    private static void PutU32(Span<byte> s, int at, uint v, bool be)
    {
        if (be) BinaryPrimitives.WriteUInt32BigEndian(s.Slice(at, 4), v);
        else BinaryPrimitives.WriteUInt32LittleEndian(s.Slice(at, 4), v);
    }

    private static void PutF32(Span<byte> s, int at, float v, bool be)
    {
        if (be) BinaryPrimitives.WriteSingleBigEndian(s.Slice(at, 4), v);
        else BinaryPrimitives.WriteSingleLittleEndian(s.Slice(at, 4), v);
    }

    private static void PutF64(Span<byte> s, int at, double v, bool be)
    {
        if (be) BinaryPrimitives.WriteDoubleBigEndian(s.Slice(at, 8), v);
        else BinaryPrimitives.WriteDoubleLittleEndian(s.Slice(at, 8), v);
    }
}
