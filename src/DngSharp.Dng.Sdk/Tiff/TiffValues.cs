using System.Buffers.Binary;

namespace DngSharp.Dng.Sdk.Tiff;

/// <summary>Conversions of TIFF tag payloads, as native <c>dng_stream</c> reads them.</summary>
public static class TiffValues
{
    /// <summary>
    /// The first <paramref name="count"/> values of a numeric tag as doubles, whatever its type. Port of native
    /// <c>dng_stream::TagValue_real64</c> (dng_stream.cpp): integers convert directly, a rational with a zero
    /// denominator is 0. Null for a type that is not numeric, or a payload too short for the count.
    /// </summary>
    public static double[]? ToReal64(ReadOnlySpan<byte> payload, TiffDataType type, long count, bool bigEndian)
    {
        uint size = type.Size();
        bool numeric = type is TiffDataType.Byte or TiffDataType.Short or TiffDataType.Long or TiffDataType.Ifd
            or TiffDataType.Long8 or TiffDataType.Ifd8 or TiffDataType.SByte or TiffDataType.SShort or TiffDataType.SLong
            or TiffDataType.SLong8 or TiffDataType.Rational or TiffDataType.SRational or TiffDataType.Float or TiffDataType.Double;
        if (!numeric || count < 0 || count * size > payload.Length) return null;

        var values = new double[count];
        for (int i = 0; i < count; i++)
        {
            var s = payload.Slice(i * (int)size, (int)size);
            values[i] = type switch
            {
                TiffDataType.Byte => s[0],
                TiffDataType.SByte => (sbyte)s[0],
                TiffDataType.Short => bigEndian ? BinaryPrimitives.ReadUInt16BigEndian(s) : BinaryPrimitives.ReadUInt16LittleEndian(s),
                TiffDataType.SShort => bigEndian ? BinaryPrimitives.ReadInt16BigEndian(s) : BinaryPrimitives.ReadInt16LittleEndian(s),
                TiffDataType.Long or TiffDataType.Ifd => bigEndian ? BinaryPrimitives.ReadUInt32BigEndian(s) : BinaryPrimitives.ReadUInt32LittleEndian(s),
                TiffDataType.SLong => bigEndian ? BinaryPrimitives.ReadInt32BigEndian(s) : BinaryPrimitives.ReadInt32LittleEndian(s),
                TiffDataType.Long8 or TiffDataType.Ifd8 => bigEndian ? BinaryPrimitives.ReadUInt64BigEndian(s) : BinaryPrimitives.ReadUInt64LittleEndian(s),
                TiffDataType.SLong8 => bigEndian ? BinaryPrimitives.ReadInt64BigEndian(s) : BinaryPrimitives.ReadInt64LittleEndian(s),
                TiffDataType.Rational => Ratio(
                    bigEndian ? BinaryPrimitives.ReadUInt32BigEndian(s) : BinaryPrimitives.ReadUInt32LittleEndian(s),
                    bigEndian ? BinaryPrimitives.ReadUInt32BigEndian(s[4..]) : BinaryPrimitives.ReadUInt32LittleEndian(s[4..])),
                TiffDataType.SRational => Ratio(
                    bigEndian ? BinaryPrimitives.ReadInt32BigEndian(s) : BinaryPrimitives.ReadInt32LittleEndian(s),
                    bigEndian ? BinaryPrimitives.ReadInt32BigEndian(s[4..]) : BinaryPrimitives.ReadInt32LittleEndian(s[4..])),
                TiffDataType.Float => bigEndian ? BinaryPrimitives.ReadSingleBigEndian(s) : BinaryPrimitives.ReadSingleLittleEndian(s),
                _ => bigEndian ? BinaryPrimitives.ReadDoubleBigEndian(s) : BinaryPrimitives.ReadDoubleLittleEndian(s),
            };
        }
        return values;
    }

    private static double Ratio(double n, double d) => d == 0 ? 0.0 : n / d;
}
