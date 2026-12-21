using System.Buffers.Binary;
using DngSharp.Dng.Sdk.Errors;
using DngSharp.Dng.Sdk.Imaging.Profile;

namespace DngSharp.Dng.Sdk.Tests.Imaging.Profile;

public class GainTableMapTests
{
    /// <summary>Builds a gain table map tag: header, then the samples as given (raw bytes).</summary>
    private static byte[] Tag(
        bool version2, bool be, uint pointsV, uint pointsH, double spacingV, double spacingH,
        double originV, double originH, uint tablePoints, uint dataType, float gamma, float gainMin, float gainMax,
        byte[] samples)
    {
        int header = version2 ? 80 : 64;
        var b = new byte[header + samples.Length];
        void U32(int at, uint v) { if (be) BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(at), v); else BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(at), v); }
        void F32(int at, float v) { if (be) BinaryPrimitives.WriteSingleBigEndian(b.AsSpan(at), v); else BinaryPrimitives.WriteSingleLittleEndian(b.AsSpan(at), v); }
        void F64(int at, double v) { if (be) BinaryPrimitives.WriteDoubleBigEndian(b.AsSpan(at), v); else BinaryPrimitives.WriteDoubleLittleEndian(b.AsSpan(at), v); }
        U32(0, pointsV); U32(4, pointsH);
        F64(8, spacingV); F64(16, spacingH); F64(24, originV); F64(32, originH);
        U32(40, tablePoints);
        for (int i = 0; i < 5; i++) F32(44 + i * 4, 1f);
        if (version2)
        {
            U32(64, dataType); F32(68, gamma); F32(72, gainMin); F32(76, gainMax);
        }
        samples.CopyTo(b, header);
        return b;
    }

    private static byte[] F32Samples(params float[] values)
    {
        var b = new byte[values.Length * 4];
        for (int i = 0; i < values.Length; i++) BinaryPrimitives.WriteSingleLittleEndian(b.AsSpan(i * 4), values[i]);
        return b;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Parses_float32_grid_with_its_layout(bool be)
    {
        // 1 row x 2 columns x 2 table points.
        var samples = be
            ? F32BigEndian(1.0f, 2.0f, 3.0f, 4.0f)
            : F32Samples(1.0f, 2.0f, 3.0f, 4.0f);
        var tag = Tag(version2: true, be, pointsV: 1, pointsH: 2, spacingV: 9, spacingH: 0.5, originV: 9, originH: 0.0,
            tablePoints: 2, dataType: 3, gamma: 1.5f, gainMin: 1f, gainMax: 1f, samples);

        var map = GainTableMap.Parse(tag, version2: true, be);

        Assert.Equal(1, map.PointsV);
        Assert.Equal(2, map.PointsH);
        Assert.Equal(2, map.NumTablePoints);
        Assert.Equal(GainTableDataType.Float32, map.DataType);
        Assert.Equal(1.5f, map.Gamma);
        Assert.Equal(2.0f, map.Entry(0, 0, 1));
        Assert.Equal(3.0f, map.Entry(0, 1, 0));
        Assert.Equal(4.0f, map.Entry(0, 1, 1));
    }

    private static byte[] F32BigEndian(params float[] values)
    {
        var b = new byte[values.Length * 4];
        for (int i = 0; i < values.Length; i++) BinaryPrimitives.WriteSingleBigEndian(b.AsSpan(i * 4), values[i]);
        return b;
    }

    [Fact]
    public void Single_point_axis_forces_spacing_and_origin()
    {
        var tag = Tag(version2: true, be: false, pointsV: 1, pointsH: 1, spacingV: 5, spacingH: 7, originV: 3, originH: 4,
            tablePoints: 1, dataType: 3, gamma: 1f, gainMin: 1f, gainMax: 1f, F32Samples(2f));
        var map = GainTableMap.Parse(tag, version2: true, bigEndian: false);
        Assert.Equal(1.0, map.SpacingV);
        Assert.Equal(0.0, map.OriginV);
        Assert.Equal(1.0, map.SpacingH);
        Assert.Equal(0.0, map.OriginH);
    }

    [Fact]
    public void Decodes_uint8_samples_between_gain_min_and_max()
    {
        // gain = min + (raw / 255) * (max - min): 0 -> 1.0, 255 -> 3.0, 51 -> 1.4.
        var tag = Tag(version2: true, be: false, pointsV: 1, pointsH: 3, spacingV: 1, spacingH: 1, originV: 0, originH: 0,
            tablePoints: 1, dataType: 0, gamma: 1f, gainMin: 1f, gainMax: 3f, [0, 255, 51]);
        var map = GainTableMap.Parse(tag, version2: true, bigEndian: false);
        Assert.Equal(1.0f, map.Entry(0, 0, 0), 5);
        Assert.Equal(3.0f, map.Entry(0, 1, 0), 5);
        Assert.Equal(1.4f, map.Entry(0, 2, 0), 5);
    }

    [Fact]
    public void Decodes_float16_samples()
    {
        var samples = new byte[2];
        BinaryPrimitives.WriteUInt16LittleEndian(samples, BitConverter.HalfToUInt16Bits((Half)1.5f));
        var tag = Tag(version2: true, be: false, pointsV: 1, pointsH: 1, spacingV: 1, spacingH: 1, originV: 0, originH: 0,
            tablePoints: 1, dataType: 2, gamma: 1f, gainMin: 1f, gainMax: 1f, samples);
        Assert.Equal(1.5f, GainTableMap.Parse(tag, version2: true, bigEndian: false).Entry(0, 0, 0));
    }

    [Fact]
    public void Version1_header_has_no_type_fields()
    {
        var tag = Tag(version2: false, be: false, pointsV: 1, pointsH: 1, spacingV: 1, spacingH: 1, originV: 0, originH: 0,
            tablePoints: 1, dataType: 0, gamma: 1f, gainMin: 1f, gainMax: 1f, F32Samples(1.25f));
        var map = GainTableMap.Parse(tag, version2: false, bigEndian: false);
        Assert.Equal(GainTableDataType.Float32, map.DataType);
        Assert.Equal(1.25f, map.Entry(0, 0, 0));
    }

    [Theory]
    [InlineData("truncated")]
    [InlineData("zero points")]
    [InlineData("zero spacing")]
    [InlineData("gamma too small")]
    [InlineData("data type 4")]
    [InlineData("gain max too large")]
    [InlineData("data shorter than the grid")]
    [InlineData("sample out of range")]
    [InlineData("sample NaN")]
    public void Rejects_malformed_tags(string kind)
    {
        byte[] tag = kind switch
        {
            "truncated" => new byte[40],
            "zero points" => Tag(true, false, 0, 1, 1, 1, 0, 0, 1, 3, 1f, 1f, 1f, F32Samples(1f)),
            "zero spacing" => Tag(true, false, 2, 1, 0, 1, 0, 0, 1, 3, 1f, 1f, 1f, F32Samples(1f, 1f)),
            "gamma too small" => Tag(true, false, 1, 1, 1, 1, 0, 0, 1, 3, 0.1f, 1f, 1f, F32Samples(1f)),
            "data type 4" => Tag(true, false, 1, 1, 1, 1, 0, 0, 1, 4, 1f, 1f, 1f, F32Samples(1f)),
            "gain max too large" => Tag(true, false, 1, 1, 1, 1, 0, 0, 1, 3, 1f, 1f, 5000f, F32Samples(1f)),
            "data shorter than the grid" => Tag(true, false, 2, 2, 1, 1, 0, 0, 2, 3, 1f, 1f, 1f, F32Samples(1f)),
            "sample out of range" => Tag(true, false, 1, 1, 1, 1, 0, 0, 1, 3, 1f, 1f, 1f, F32Samples(1e9f)),
            "sample NaN" => Tag(true, false, 1, 1, 1, 1, 0, 0, 1, 3, 1f, 1f, 1f, F32Samples(float.NaN)),
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };

        var ex = Assert.Throws<DngException>(() => GainTableMap.Parse(tag, version2: true, bigEndian: false));
        Assert.Equal(DngError.BadFormat, ex.ErrorCode);
    }

    [Fact]
    public void Serialises_back_to_the_same_bytes()
    {
        var tag = Tag(true, false, 1, 2, 1, 1, 0, 0, 2, 0, 1.25f, 1f, 2f, [10, 20, 30, 40]);
        var map = GainTableMap.Parse(tag, version2: true, bigEndian: false);
        Assert.Equal(tag, map.ToBytes(version2: true, bigEndian: false));
    }
}
