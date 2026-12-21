using System.Buffers.Binary;
using System.Text;
using DngSharp.Dng.Sdk.Errors;
using DngSharp.Dng.Sdk.Imaging.Profile;

namespace DngSharp.Dng.Sdk.Tests.Imaging.Profile;

public class MaskedRgbTablesTests
{
    /// <summary>One table: name, divisions, pixel type, codes, then samples in the given encoding.</summary>
    private static byte[] Table(string name, byte divisions, byte pixelType, byte gamma, byte primaries, byte gamut,
        byte[] samples, bool be)
    {
        var nameBytes = Encoding.ASCII.GetBytes(name);
        var b = new List<byte>();
        void U16(ushort v) { var s = new byte[2]; if (be) BinaryPrimitives.WriteUInt16BigEndian(s, v); else BinaryPrimitives.WriteUInt16LittleEndian(s, v); b.AddRange(s); }
        U16((ushort)nameBytes.Length);
        b.AddRange(nameBytes);
        b.AddRange([divisions, pixelType, gamma, primaries, gamut]);
        b.AddRange(samples);
        return b.ToArray();
    }

    private static byte[] Tag(bool draft, bool be, params byte[][] tables)
    {
        var b = new List<byte>();
        void U32(uint v) { var s = new byte[4]; if (be) BinaryPrimitives.WriteUInt32BigEndian(s, v); else BinaryPrimitives.WriteUInt32LittleEndian(s, v); b.AddRange(s); }
        U32((uint)tables.Length);
        if (!draft) U32(0);
        foreach (var t in tables) b.AddRange(t);
        return b.ToArray();
    }

    private static byte[] U16Samples(params ushort[] values)
    {
        var s = new byte[values.Length * 2];
        for (int i = 0; i < values.Length; i++) BinaryPrimitives.WriteUInt16LittleEndian(s.AsSpan(i * 2), values[i]);
        return s;
    }

    /// <summary>
    /// Native dng_masked_rgb_table reads the sample block as raw host-order values (dng_big_table.cpp
    /// 4120-4128), so float samples are little-endian whatever the file's byte order. Only the header
    /// fields follow the file's order.
    /// </summary>
    [Fact]
    public void Big_endian_file_reads_float_samples_little_endian()
    {
        var floats = new float[24];
        for (int i = 0; i < floats.Length; i++) floats[i] = 0.5f + 0.4f * MathF.Sin(i);
        var samples = new byte[floats.Length * 4];
        for (int i = 0; i < floats.Length; i++) BinaryPrimitives.WriteSingleLittleEndian(samples.AsSpan(i * 4), floats[i]);

        var t = Table("Sky", 2, pixelType: 2, gamma: 1, primaries: 0, gamut: 0, samples, be: true);
        var tables = MaskedRgbTables.Parse(Tag(false, true, t), isDraft: false, bigEndian: true);

        var table = Assert.Single(tables!.Tables);
        for (int i = 0; i < floats.Length; i++)
        {
            ushort expected = (ushort)System.Math.Clamp(System.Math.Round(65535.0 * floats[i]), 0, 65535);
            Assert.Equal(expected, table.Samples[i]);
        }
    }

    [Fact]
    public void Zero_tables_is_absent()
    {
        Assert.Null(MaskedRgbTables.Parse(Tag(false, false), isDraft: false, bigEndian: false));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Parses_u16_table_with_names_codes_and_samples(bool be)
    {
        // 2 divisions: 8 grid points x 3 values.
        var samples = U16Samples(0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20, 21, 22, 23);
        var t = Table("Sky", 2, 1, gamma: 1, primaries: 0, gamut: 0, samples, be);
        var tables = MaskedRgbTables.Parse(Tag(false, be, t), isDraft: false, bigEndian: be);

        Assert.NotNull(tables);
        Assert.Equal(RgbTableComposite.WeightedSum, tables!.CompositeMethod);
        var table = Assert.Single(tables.Tables);
        Assert.Equal("Sky", table.SemanticName);
        Assert.Equal(2, table.Divisions);
        Assert.Equal(RgbTablePixelType.UInt16, table.PixelType);
        Assert.Equal(RgbTableGamma.Srgb, table.Gamma);
        Assert.Equal(RgbTablePrimaries.Srgb, table.Primaries);
        Assert.Equal(24, table.Samples.Length);
        Assert.Equal(23, table.Samples[23]);
    }

    [Fact]
    public void Draft_layout_has_no_composite_field_and_defaults_to_weighted_sum()
    {
        var t = Table("", 2, 1, 0, 0, 0, U16Samples(new ushort[24]), be: false);
        var tables = MaskedRgbTables.Parse(Tag(true, false, t), isDraft: true, bigEndian: false);
        Assert.Equal(RgbTableComposite.WeightedSum, tables!.CompositeMethod);
        Assert.Equal("", tables.Tables[0].SemanticName);
    }

    [Fact]
    public void Sequential_composite_is_read()
    {
        var t = Table("A", 2, 1, 0, 0, 0, U16Samples(new ushort[24]), be: false);
        var bytes = new List<byte>(Tag(false, false, t));
        bytes[4] = 1; // composite method = sequential
        var tables = MaskedRgbTables.Parse(bytes.ToArray(), isDraft: false, bigEndian: false);
        Assert.Equal(RgbTableComposite.Sequential, tables!.CompositeMethod);
    }

    [Fact]
    public void Converts_u8_and_float32_samples_to_16_bit()
    {
        var u8 = Table("u8", 2, 0, 0, 0, 0, new byte[24].Select((_, i) => (byte)(i == 0 ? 255 : 0)).ToArray(), be: false);
        var u8Table = MaskedRgbTables.Parse(Tag(false, false, u8), false, false)!.Tables[0];
        Assert.Equal(65535, u8Table.Samples[0]);   // 255 * 257

        var floats = new byte[24 * 4];
        BinaryPrimitives.WriteSingleLittleEndian(floats.AsSpan(0), 1.0f);
        BinaryPrimitives.WriteSingleLittleEndian(floats.AsSpan(4), 0.5f);
        var f = Table("f", 2, 2, 0, 0, 0, floats, be: false);
        var fTable = MaskedRgbTables.Parse(Tag(false, false, f), false, false)!.Tables[0];
        Assert.Equal(65535, fTable.Samples[0]);
        Assert.Equal(32768, fTable.Samples[1]);
    }

    public static IEnumerable<object[]> Malformed()
    {
        var ok = U16Samples(new ushort[24]);
        yield return [Tag(false, false, Table("x", 1, 1, 0, 0, 0, ok, false))];                 // divisions below 2
        yield return [Tag(false, false, Table("x", 33, 1, 0, 0, 0, ok, false))];                // divisions above 32
        yield return [Tag(false, false, Table("x", 2, 3, 0, 0, 0, ok, false))];                 // pixel type 3
        yield return [Tag(false, false, Table("x", 2, 1, 5, 0, 0, ok, false))];                 // unknown gamma
        yield return [Tag(false, false, Table("x", 2, 1, 0, 5, 0, ok, false))];                 // unknown primaries
        yield return [Tag(false, false, Table("x", 2, 1, 0, 0, 0, new byte[10], false))];        // samples truncated
        yield return [new byte[] { 21, 0, 0, 0, 0, 0, 0, 0 }];                                   // too many tables
        yield return [new byte[] { 1, 0, 0, 0, 7, 0, 0, 0 }];                                    // bad composite method
    }

    [Theory]
    [MemberData(nameof(Malformed))]
    public void Rejects_malformed_tags(byte[] tag)
    {
        var ex = Assert.Throws<DngException>(() => MaskedRgbTables.Parse(tag, isDraft: false, bigEndian: false));
        Assert.Equal(DngError.BadFormat, ex.ErrorCode);
    }
}
