using System.Buffers.Binary;
using DngSharp.Dng.Sdk.Tiff;

namespace DngSharp.Dng.Sdk.Tests.Tiff;

/// <summary>
/// <see cref="TiffValues.ToReal64"/> converts any numeric TIFF type to doubles, as native
/// <c>dng_stream::TagValue_real64</c> does (dng_stream.cpp).
/// </summary>
public class TiffValuesTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Converts_every_numeric_type(bool bigEndian)
    {
        Assert.Equal([200.0, 7.0], R([200, 7], TiffDataType.Byte, 2, bigEndian));
        Assert.Equal([-2.0], R([0xFE], TiffDataType.SByte, 1, bigEndian));
        Assert.Equal([65535.0], R(U16(65535, bigEndian), TiffDataType.Short, 1, bigEndian));
        Assert.Equal([-3.0], R(U16(unchecked((ushort)-3), bigEndian), TiffDataType.SShort, 1, bigEndian));
        Assert.Equal([4000000000.0], R(U32(4000000000u, bigEndian), TiffDataType.Long, 1, bigEndian));
        Assert.Equal([-5.0], R(U32(unchecked((uint)-5), bigEndian), TiffDataType.SLong, 1, bigEndian));
        Assert.Equal([0.25], R([.. U32(1, bigEndian), .. U32(4, bigEndian)], TiffDataType.Rational, 1, bigEndian));
        Assert.Equal([-0.5], R([.. U32(unchecked((uint)-1), bigEndian), .. U32(2, bigEndian)], TiffDataType.SRational, 1, bigEndian));
        Assert.Equal([1.5], R(F32(1.5f, bigEndian), TiffDataType.Float, 1, bigEndian));
        Assert.Equal([0.1], R(F64(0.1, bigEndian), TiffDataType.Double, 1, bigEndian));
        Assert.Equal([7.0], R(U32(7, bigEndian), TiffDataType.Ifd, 1, bigEndian));
        Assert.Equal([5000000000.0], R(U64(5000000000UL, bigEndian), TiffDataType.Long8, 1, bigEndian));
        Assert.Equal([5000000000.0], R(U64(5000000000UL, bigEndian), TiffDataType.Ifd8, 1, bigEndian));
        Assert.Equal([-9.0], R(U64(unchecked((ulong)-9L), bigEndian), TiffDataType.SLong8, 1, bigEndian));
    }

    private static byte[] U64(ulong v, bool be) { var b = new byte[8]; if (be) BinaryPrimitives.WriteUInt64BigEndian(b, v); else BinaryPrimitives.WriteUInt64LittleEndian(b, v); return b; }

    [Fact]
    public void A_zero_denominator_gives_zero()
    {
        Assert.Equal([0.0], R([.. U32(3, false), .. U32(0, false)], TiffDataType.Rational, 1, false));
        Assert.Equal([0.0], R([.. U32(3, false), .. U32(0, false)], TiffDataType.SRational, 1, false));
    }

    [Fact]
    public void A_non_numeric_type_or_short_payload_gives_null()
    {
        Assert.Null(TiffValues.ToReal64("ab"u8.ToArray(), TiffDataType.Ascii, 2, false));
        Assert.Null(TiffValues.ToReal64([1, 2], TiffDataType.Long, 1, false));
    }

    private static double[] R(ReadOnlySpan<byte> payload, TiffDataType type, long count, bool bigEndian) =>
        TiffValues.ToReal64(payload, type, count, bigEndian) ?? throw new Xunit.Sdk.XunitException("null");

    private static byte[] U16(ushort v, bool be) { var b = new byte[2]; if (be) BinaryPrimitives.WriteUInt16BigEndian(b, v); else BinaryPrimitives.WriteUInt16LittleEndian(b, v); return b; }
    private static byte[] U32(uint v, bool be) { var b = new byte[4]; if (be) BinaryPrimitives.WriteUInt32BigEndian(b, v); else BinaryPrimitives.WriteUInt32LittleEndian(b, v); return b; }
    private static byte[] F32(float v, bool be) { var b = new byte[4]; if (be) BinaryPrimitives.WriteSingleBigEndian(b, v); else BinaryPrimitives.WriteSingleLittleEndian(b, v); return b; }
    private static byte[] F64(double v, bool be) { var b = new byte[8]; if (be) BinaryPrimitives.WriteDoubleBigEndian(b, v); else BinaryPrimitives.WriteDoubleLittleEndian(b, v); return b; }
}
