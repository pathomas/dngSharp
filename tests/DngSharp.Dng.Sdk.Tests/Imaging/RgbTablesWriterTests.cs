using DngSharp.Dng.Sdk.Imaging.Profile;
using Xunit;

namespace DngSharp.Dng.Sdk.Tests.Imaging;

/// <summary>
/// <c>MaskedRgbTables.ToBytes</c> writes the final RGBTables layout that <c>Parse</c> reads
/// (numTables, compositeMethod, then per table: name, divisions, pixel type, gamma, primaries,
/// gamut and the samples). Samples are little-endian, as native reads them.
/// </summary>
public class RgbTablesWriterTests
{
    private static RgbTable Table(string name, int divisions, RgbTablePixelType pt)
    {
        int count = divisions * divisions * divisions * 3;
        var samples = new ushort[count];
        for (int i = 0; i < count; i++)
            samples[i] = (ushort)(i * 65535 / (count - 1));
        return new RgbTable(name, divisions, pt, RgbTableGamma.Srgb, RgbTablePrimaries.Srgb, RgbTableGamut.Extend,
            samples, []);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Round_trips_through_parse(bool bigEndian)
    {
        var original = MaskedRgbTables.Create(RgbTableComposite.Sequential,
        [
            Table("", 3, RgbTablePixelType.UInt16),
            Table("sky", 2, RgbTablePixelType.UInt16),
        ]);

        var read = MaskedRgbTables.Parse(original.ToBytes(bigEndian), isDraft: false, bigEndian)!;

        Assert.Equal(RgbTableComposite.Sequential, read.CompositeMethod);
        Assert.Equal(2, read.Tables.Count);
        Assert.Equal("sky", read.Tables[1].SemanticName);
        Assert.Equal(original.Tables[0].Samples, read.Tables[0].Samples);
        Assert.Equal(original.Tables[1].Samples, read.Tables[1].Samples);
        Assert.Equal(RgbTableGamma.Srgb, read.Tables[0].Gamma);
        Assert.Equal(RgbTableGamut.Extend, read.Tables[0].Gamut);
    }

    [Fact]
    public void Writes_the_composite_method_and_the_table_count_first()
    {
        var bytes = MaskedRgbTables.Create(RgbTableComposite.WeightedSum, [Table("", 2, RgbTablePixelType.UInt16)]).ToBytes(bigEndian: false);

        Assert.Equal(1u, BitConverter.ToUInt32(bytes, 0));   // numTables
        Assert.Equal(0u, BitConverter.ToUInt32(bytes, 4));   // WeightedSum
    }

    [Fact]
    public void Eight_bit_tables_round_trip_to_the_same_eight_bit_values()
    {
        var samples = new ushort[2 * 2 * 2 * 3];
        for (int i = 0; i < samples.Length; i++) samples[i] = (ushort)((i % 256) * 257);
        var table = new RgbTable("", 2, RgbTablePixelType.UInt8, RgbTableGamma.Linear, RgbTablePrimaries.ProPhoto,
            RgbTableGamut.Clip, samples, []);

        var read = MaskedRgbTables.Parse(MaskedRgbTables.Create(RgbTableComposite.WeightedSum, [table]).ToBytes(false), false, false)!;

        Assert.Equal(samples, read.Tables[0].Samples);
    }
}
