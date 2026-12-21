using System.Buffers.Binary;
using DngSharp.Dng.Sdk.Codecs;
using DngSharp.Dng.Sdk.Container;
using DngSharp.Dng.Sdk.Errors;
using DngSharp.Dng.Sdk.IO;
using DngSharp.Dng.Sdk.Math;
using DngSharp.Dng.Sdk.Pipeline;
using DngSharp.Dng.Sdk.Pixels;
using DngSharp.Dng.Sdk.Primitives;
using DngSharp.Dng.Sdk.Render;
using DngSharp.Dng.Sdk.Tests.TestImages;
using DngSharp.Dng.Sdk.Tiff;
using DngSharp.Dng.Sdk.Writer;
using DngSharp.Dng.Sdk.Imaging;

namespace DngSharp.Dng.Sdk.Tests.Render;

public class LookTableTests
{
    private static SimpleImage Pixel(double r, double g, double b)
    {
        var img = new SimpleImage(new DngRect(0, 0, 1, 1), 3, PixelType.Float32);
        var tile = img.GetTile(img.Bounds);
        var s = tile.AsTypedSpan<float>();
        s[0] = (float)r;
        s[1] = (float)g;
        s[2] = (float)b;
        img.WriteTile(tile);
        return img;
    }

    private static (double R, double G, double B) Out(SimpleImage img)
    {
        var s = img.GetTile(img.Bounds).AsTypedSpan<float>();
        return (s[0], s[1], s[2]);
    }

    // 2 hue x 2 sat x 1 val, every entry (hueShift, satScale, valScale) = (0, satScale, 1).
    private static HueSatMap Table(float satScale)
    {
        var data = new float[2 * 2 * 1 * 3];
        for (int i = 0; i < 4; i++)
        {
            data[i * 3 + 0] = 0f;
            data[i * 3 + 1] = satScale;
            data[i * 3 + 2] = 1f;
        }
        return new HueSatMap(2, 2, 1, data);
    }

    private static SimpleImage Render(SimpleImage stage3, HueSatMap? lookTable, bool native = true)
        => Stage3Renderer.Render(stage3, DngMatrix.Identity3x3(), 0.0,
            toneCurve: null, nativeSdrTone: native, lookTable: lookTable);

    [Fact]
    public void Identity_look_table_is_a_no_op()
    {
        // Positive ProPhoto values: negative values are pinned to zero before the HSV step.
        var input = Pixel(0.3, 0.3, 0.3);
        var with = Out(Render(input, Table(1f)));
        var without = Out(Render(input, null));
        Assert.Equal(without.R, with.R, 6);
        Assert.Equal(without.G, with.G, 6);
        Assert.Equal(without.B, with.B, 6);
    }

    [Fact]
    public void Zero_saturation_look_table_gives_grey()
    {
        // The identity camera is not a neutral white balance, and the ProPhoto to sRGB
        // matrix is accurate to about 1e-3, so grey is checked to that tolerance.
        var (r, g, b) = Out(Render(Pixel(0.3, 0.3, 0.3), Table(0f)));
        Assert.Equal(r, g, 2);
        Assert.Equal(r, b, 2);
    }

    [Fact]
    public void Look_table_is_ignored_on_the_legacy_order()
    {
        // Legacy order (HDR and direct callers) does not apply the look table.
        var input = Pixel(0.8, 0.2, 0.4);
        var with = Out(Render(input, Table(0f), native: false));
        var without = Out(Render(input, null, native: false));
        Assert.Equal(without.R, with.R, 9);
        Assert.Equal(without.G, with.G, 9);
    }

    [Fact]
    public void Out_of_range_input_stays_finite()
    {
        foreach (var (r, g, b) in new[] { (-0.5, 0.2, 0.3), (8.0, 0.2, 0.3), (double.NaN, 0.2, 0.3) })
        {
            var (orr, og, ob) = Out(Render(Pixel(r, g, b), Table(0.5f)));
            Assert.True(double.IsFinite(orr) && double.IsFinite(og) && double.IsFinite(ob),
                $"non-finite output for input ({r}, {g}, {b})");
        }
    }

    // ── Reader: malformed tables are rejected ──────────────────────────────────

    private static TiffEntryToWrite Dims(uint h, uint s, uint v)
    {
        var bytes = new byte[12];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, h);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), s);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(8), v);
        return new TiffEntryToWrite { Tag = DngTagCode.ProfileLookTableDims, Type = TiffDataType.Long, Count = 3, Payload = bytes };
    }

    private static TiffEntryToWrite Floats(int count)
    {
        var bytes = new byte[count * 4];
        return new TiffEntryToWrite { Tag = DngTagCode.ProfileLookTableData, Type = TiffDataType.Float, Count = (uint)count, Payload = bytes };
    }

    private static PreparedNegative Prepare(Action<TiffIfdToWrite> add)
    {
        var pixels = new ushort[16 * 16 * 3];
        Array.Fill(pixels, (ushort)30000);
        var dng = SyntheticDngBuilder.BuildLinearRawDng(pixels, 16, 16, planes: 3,
            configureIfd: (ifd, _) => add(ifd));
        var stream = DngMemoryStream.Wrap(dng);
        var container = DngContainer.Parse(stream);
        var registry = new CodecRegistry();
        registry.Register(new UncompressedDecoder());
        return DngRenderer.Prepare(stream, container, registry);
    }

    // Native skips a malformed look table and renders without one; it does not fail the file.

    [Fact]
    public void Reader_skips_dims_data_mismatch()
    {
        // 2x2x1 needs 12 floats; supply 5.
        var p = Prepare(ifd => { ifd.Entries.Add(Dims(2, 2, 1)); ifd.Entries.Add(Floats(5)); });
        Assert.Null(p.Profile!.LookTable);
    }

    [Fact]
    public void Reader_skips_oversized_dims_without_reading_data()
    {
        var p = Prepare(ifd => { ifd.Entries.Add(Dims(100, 100, 100)); ifd.Entries.Add(Floats(1)); });
        Assert.Null(p.Profile!.LookTable);
    }

    [Fact]
    public void Reader_accepts_two_value_dims_as_one_value_division()
    {
        // 2 hue x 2 sat, one value division: 2*2*3 = 12 floats.
        var bytes = new byte[8];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, 2);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), 2);
        var dims2 = new TiffEntryToWrite { Tag = DngTagCode.ProfileLookTableDims, Type = TiffDataType.Long, Count = 2, Payload = bytes };
        var p = Prepare(ifd => { ifd.Entries.Add(dims2); ifd.Entries.Add(Floats(12)); });
        Assert.NotNull(p.Profile!.LookTable);
    }

    [Fact]
    public void Reader_accepts_saturation_zero_omitted()
    {
        // 2 hue x 3 sat x 1 val: the sat-0 row is omitted, so 2*2*1*3 = 12 floats.
        var p = Prepare(ifd => { ifd.Entries.Add(Dims(2, 3, 1)); ifd.Entries.Add(Floats(12)); });
        Assert.NotNull(p.Profile!.LookTable);
    }

    [Fact]
    public void Non_finite_table_entries_become_identity()
    {
        var data = new float[2 * 2 * 1 * 3];
        for (int i = 0; i < data.Length; i++) data[i] = float.NaN;
        var bytes = new byte[data.Length * 4];
        Buffer.BlockCopy(data, 0, bytes, 0, bytes.Length);
        var entry = new TiffEntryToWrite { Tag = DngTagCode.ProfileLookTableData, Type = TiffDataType.Float, Count = (uint)data.Length, Payload = bytes };
        var p = Prepare(ifd => { ifd.Entries.Add(Dims(2, 2, 1)); ifd.Entries.Add(entry); });
        var (r, g, b) = (0.4, 0.2, 0.1);
        p.Profile!.LookTable!.Apply(ref r, ref g, ref b);
        Assert.Equal(0.4, r, 6);
        Assert.Equal(0.2, g, 6);
        Assert.Equal(0.1, b, 6);
    }

    [Fact]
    public void Infinite_input_stays_finite()
    {
        var (r, g, b) = Out(Render(Pixel(double.PositiveInfinity, 0.2, 0.3), Table(0.5f)));
        Assert.True(double.IsFinite(r) && double.IsFinite(g) && double.IsFinite(b));
    }
}
