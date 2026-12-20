using DngSharp.Dng.Sdk.Imaging.Profile;
using DngSharp.Dng.Sdk.Render;

namespace DngSharp.Dng.Sdk.Tests.Imaging.Profile;

/// <summary>
/// Native <c>dng_big_table</c> text form (crs:Table_&lt;digest&gt; in XMP) and <c>dng_look_table</c> streams
/// (dng_big_table.cpp: ASCIItoBinary, EncodeAsString, DecodeFromBinary, GetStream, PutStream, ComputeFingerprint).
/// </summary>
public class XmpBigTableTests
{
    private static XmpLookTable Table(int hue, int sat, int val, ProfileTableEncoding encoding = ProfileTableEncoding.Linear,
        double min = 1.0, double max = 1.0, uint flags = 0)
    {
        var data = new float[hue * sat * val * 3];
        for (int i = 0; i < data.Length; i += 3)
        {
            data[i] = (i % 17) - 8f;
            data[i + 1] = 1f + (i % 5) * 0.05f;
            data[i + 2] = 1f - (i % 7) * 0.02f;
        }
        return new XmpLookTable(new HueSatMap(hue, sat, val, data) { ValueEncoding = encoding }, min, max, flags);
    }

    private static float[] Data(HueSatMap m)
    {
        var d = new float[m.EntryCount * 3];
        m.CopyTo(d);
        return d;
    }

    [Fact]
    public void Text_digits_decode_little_endian_in_base_85()
    {
        // '1' is 1 and '0' is 0 (native kDecodeTable): "10000" is the value 1, written as 4 little-endian bytes.
        Assert.Equal(new byte[] { 1, 0, 0, 0 }, XmpBigTable.AsciiToBinary("10000"));
        // "01000" is 85.
        Assert.Equal(new byte[] { 85, 0, 0, 0 }, XmpBigTable.AsciiToBinary("01000"));
    }

    [Fact]
    public void Characters_outside_the_set_are_skipped()
    {
        Assert.Equal(XmpBigTable.AsciiToBinary("10000"), XmpBigTable.AsciiToBinary(" 1\n0 0\t0_0~"));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(257)]
    public void Text_round_trips_any_length(int length)
    {
        var bytes = new byte[length];
        new Random(length).NextBytes(bytes);
        var text = XmpBigTable.BinaryToAscii(bytes);
        Assert.Equal(bytes, XmpBigTable.AsciiToBinary(text));
    }

    [Fact]
    public void Encode_and_decode_alphabets_are_inverses()
    {
        // Every byte value 0-84 encodes to one character that decodes back to it.
        for (byte d = 0; d < 85; d++)
        {
            var text = XmpBigTable.BinaryToAscii([d, 0, 0, 0]);
            Assert.Equal(new byte[] { d, 0, 0, 0 }, XmpBigTable.AsciiToBinary(text));
        }
    }

    [Fact]
    public void Compressed_stream_needs_its_stated_size()
    {
        var payload = new byte[100];
        new Random(1).NextBytes(payload);
        var compressed = XmpBigTable.Compress(payload);
        Assert.Equal(payload, XmpBigTable.Decompress(compressed));

        var wrongSize = (byte[])compressed.Clone();
        wrongSize[0]++;
        Assert.Null(XmpBigTable.Decompress(wrongSize));
        Assert.Null(XmpBigTable.Decompress(compressed.AsSpan(0, 4)));
        Assert.Null(XmpBigTable.Decompress([5, 0, 0, 0, 1, 2, 3, 4, 5]));
        // A zlib header asking for a preset dictionary: native's uncompress fails, so no table.
        Assert.Null(XmpBigTable.Decompress([5, 0, 0, 0, 0x78, 0xBB, 0, 0, 0, 1, 1, 2, 3]));
    }

    [Theory]
    [InlineData(ProfileTableEncoding.Linear, 1.0, 1.0, 0u)]
    [InlineData(ProfileTableEncoding.Srgb, 1.0, 1.0, 0u)]
    [InlineData(ProfileTableEncoding.Srgb, 0.0, 2.0, 0u)]
    [InlineData(ProfileTableEncoding.Linear, 1.0, 1.0, 1u)]
    public void Look_table_round_trips_through_text(ProfileTableEncoding encoding, double min, double max, uint flags)
    {
        var table = Table(6, 4, 3, encoding, min, max, flags);
        var read = XmpBigTable.DecodeLookTable(XmpBigTable.EncodeLookTable(table));
        Assert.NotNull(read);
        Assert.Equal((6, 4, 3), (read!.Map.HueDivisions, read.Map.SatDivisions, read.Map.ValDivisions));
        Assert.Equal(Data(table.Map), Data(read.Map));
        Assert.Equal(encoding, read.Encoding);
        Assert.Equal(encoding, read.Map.ValueEncoding);
        Assert.Equal((min, max, flags), (read.MinAmount, read.MaxAmount, read.Flags));
        Assert.Equal(XmpBigTable.Digest(table), XmpBigTable.Digest(read));
    }

    [Fact]
    public void Version_1_stream_has_no_amounts()
    {
        var stream = XmpBigTable.LookTableStream(Table(2, 2, 1));
        Assert.Equal(1u, BitConverter.ToUInt32(stream, 4));
        Assert.Equal(20 + 2 * 2 * 3 * 4 + 4, stream.Length); // header, 4 entries of 3 floats, encoding
    }

    [Theory]
    [InlineData(0, 1, 1)]          // hue divisions below 1
    [InlineData(361, 1, 1)]        // above kMaxHueSamples
    [InlineData(36, 32, 17)]       // above kMaxTotalSamples
    public void Bad_divisions_do_not_decode(int hue, int sat, int val)
    {
        var s = new byte[20];
        BitConverter.GetBytes(1u).CopyTo(s, 4);
        BitConverter.GetBytes((uint)hue).CopyTo(s, 8);
        BitConverter.GetBytes((uint)sat).CopyTo(s, 12);
        BitConverter.GetBytes((uint)val).CopyTo(s, 16);
        Assert.Null(XmpBigTable.ReadLookTableStream(s));
    }

    [Fact]
    public void Other_table_types_versions_encodings_and_amounts_do_not_decode()
    {
        var good = XmpBigTable.LookTableStream(Table(2, 2, 1));
        Assert.NotNull(XmpBigTable.ReadLookTableStream(good));

        var type = (byte[])good.Clone(); type[0] = 1;                     // btt_RGBTable
        var version = (byte[])good.Clone(); version[4] = 3;
        var encoding = (byte[])good.Clone(); encoding[^4] = 2;
        Assert.Null(XmpBigTable.ReadLookTableStream(type));
        Assert.Null(XmpBigTable.ReadLookTableStream(version));
        Assert.Null(XmpBigTable.ReadLookTableStream(encoding));
        Assert.Null(XmpBigTable.ReadLookTableStream(good.AsSpan(0, good.Length - 6)));   // truncated

        var badAmount = XmpBigTable.LookTableStream(Table(2, 2, 1, min: 0.5, max: 2.0));
        BitConverter.GetBytes(1.5).CopyTo(badAmount, badAmount.Length - 16);           // min above 1
        Assert.Null(XmpBigTable.ReadLookTableStream(badAmount));
    }

    /// <summary>
    /// Camera Raw's installed Adobe Color profile, when present: its table decodes and its MD5 matches the digest that
    /// names it, so the port reads Adobe's tables as native does.
    /// </summary>
    private const string AdobeColorPath = @"C:\ProgramData\Adobe\CameraRaw\Settings\Adobe\Profiles\Adobe Raw\Adobe Color.xmp";

    /// <summary>A fact that is skipped (not passed) when Camera Raw's Adobe Color profile is not installed.</summary>
    private sealed class AdobeColorFactAttribute : FactAttribute
    {
        public AdobeColorFactAttribute()
        {
            if (!File.Exists(AdobeColorPath)) Skip = "Camera Raw's Adobe Color profile is not installed.";
        }
    }

    [AdobeColorFact]
    public void Installed_adobe_color_table_matches_its_digest()
    {
        const string path = AdobeColorPath;
        const string digest = "E1095149FDB39D7A057BAB208837E2E1";

        var doc = System.Xml.Linq.XDocument.Load(path);
        System.Xml.Linq.XNamespace crs = "http://ns.adobe.com/camera-raw-settings/1.0/";
        var text = doc.Descendants().Select(e => e.Attribute(crs + ("Table_" + digest))?.Value).First(v => v is not null)!;

        var table = XmpBigTable.DecodeLookTable(text);
        Assert.NotNull(table);
        Assert.Equal(digest, XmpBigTable.Digest(table!));
        // Re-serialising gives the exact stream Adobe wrote.
        Assert.Equal(XmpBigTable.Decompress(XmpBigTable.AsciiToBinary(text)), XmpBigTable.LookTableStream(table!));
        Assert.Equal((36, 16, 16, ProfileTableEncoding.Linear), (table!.Map.HueDivisions, table.Map.SatDivisions, table.Map.ValDivisions, table.Encoding));
    }
}
