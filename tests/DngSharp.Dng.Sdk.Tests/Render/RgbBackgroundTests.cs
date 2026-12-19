using System.Buffers.Binary;
using System.Text;
using DngSharp.Dng.Sdk.Codecs;
using DngSharp.Dng.Sdk.Container;
using DngSharp.Dng.Sdk.Imaging;
using DngSharp.Dng.Sdk.Math;
using DngSharp.Dng.Sdk.Imaging.Profile;
using DngSharp.Dng.Sdk.IO;
using DngSharp.Dng.Sdk.Pipeline;
using DngSharp.Dng.Sdk.Pixels;
using DngSharp.Dng.Sdk.Primitives;
using DngSharp.Dng.Sdk.Render;
using DngSharp.Dng.Sdk.Tests.TestImages;
using DngSharp.Dng.Sdk.Tiff;
using DngSharp.Dng.Sdk.Writer;

namespace DngSharp.Dng.Sdk.Tests.Render;

public class RgbBackgroundTests
{
    private static SimpleImage Pixel(double r, double g, double b)
    {
        var img = new SimpleImage(new DngRect(0, 0, 1, 1), 3, PixelType.Float32);
        var tile = img.GetTile(img.Bounds);
        var s = tile.AsTypedSpan<float>();
        s[0] = (float)r; s[1] = (float)g; s[2] = (float)b;
        img.WriteTile(tile);
        return img;
    }

    private static (double R, double G, double B) Out(SimpleImage img)
    {
        var s = img.GetTile(img.Bounds).AsTypedSpan<float>();
        return (s[0], s[1], s[2]);
    }

    private static RgbTable Constant(double r, double g, double b)
    {
        var s = new ushort[2 * 2 * 2 * 3];
        for (int i = 0; i < 8; i++)
        {
            s[i * 3] = (ushort)System.Math.Round(r * 65535);
            s[i * 3 + 1] = (ushort)System.Math.Round(g * 65535);
            s[i * 3 + 2] = (ushort)System.Math.Round(b * 65535);
        }
        return new RgbTable("", 2, RgbTablePixelType.UInt16, RgbTableGamma.Linear, RgbTablePrimaries.ProPhoto, RgbTableGamut.Clip, s, []);
    }

    /// <summary>An applier holding one unnamed (background) table and no masks.</summary>
    private static MaskedRgbTablesApplier BackgroundOnly(RgbTable table) =>
        new(MaskedRgbTables.Create(RgbTableComposite.WeightedSum, [table]), [], new DngRect(0, 0, 1, 1));

    // A table whose nodes hold their own (linear) positions: identity on in-range colour.
    private static RgbTable Grid(int d, string name)
    {
        var s = new ushort[d * d * d * 3];
        double node = 65535.0 / (d - 1);
        for (int r = 0; r < d; r++)
            for (int g = 0; g < d; g++)
                for (int b = 0; b < d; b++)
                {
                    int i = ((r * d + g) * d + b) * 3;
                    s[i] = (ushort)System.Math.Round(r * node);
                    s[i + 1] = (ushort)System.Math.Round(g * node);
                    s[i + 2] = (ushort)System.Math.Round(b * node);
                }
        return new RgbTable(name, d, RgbTablePixelType.UInt16, RgbTableGamma.Linear, RgbTablePrimaries.ProPhoto, RgbTableGamut.Clip, s, []);
    }

    [Fact]
    public void Constant_background_changes_the_output_and_identity_does_not()
    {
        var input = Pixel(0.5, 0.5, 0.5);
        var plain = Out(Stage3Renderer.Render(input, DngMatrix.Identity3x3(), 0.0, nativeSdrTone: true));

        var constant = Out(Stage3Renderer.Render(input, DngMatrix.Identity3x3(), 0.0, nativeSdrTone: true,
            rgbTables: BackgroundOnly(Constant(0.2, 0.4, 0.6))));
        Assert.NotEqual(plain.R, constant.R, 3);

        var identity = Out(Stage3Renderer.Render(input, DngMatrix.Identity3x3(), 0.0, nativeSdrTone: true,
            rgbTables: BackgroundOnly(Grid(2, ""))));
        Assert.Equal(plain.R, identity.R, 3);
        Assert.Equal(plain.G, identity.G, 3);
        Assert.Equal(plain.B, identity.B, 3);
    }

    [Fact]
    public void Background_table_in_the_file_is_read_into_the_profile()
    {
        // A ProPhoto background table (no mask name), 2 divisions, u16 samples, in the RGBTables tag.
        var tag = new List<byte>();
        void U32(uint v) { var s = new byte[4]; BinaryPrimitives.WriteUInt32LittleEndian(s, v); tag.AddRange(s); }
        U32(1); U32(0);                       // one table, composite = weighted sum
        tag.AddRange([0, 0]);                 // empty name (background)
        tag.AddRange([2, 1, 0, 4, 0]);        // divisions 2, u16, linear gamma, ProPhoto, clip
        for (int i = 0; i < 24; i++) tag.AddRange([0, 0]);

        var pixels = new ushort[16 * 16 * 3];
        Array.Fill(pixels, (ushort)30000);
        var dng = SyntheticDngBuilder.BuildLinearRawDng(pixels, 16, 16, planes: 3,
            configureIfd: (ifd, _) => ifd.Entries.Add(TagBuilder.Undefined(DngTagCode.RGBTables, tag.ToArray())));

        var stream = DngMemoryStream.Wrap(dng);
        var container = DngContainer.Parse(stream);
        var registry = new CodecRegistry();
        registry.Register(new UncompressedDecoder());
        var prepared = DngRenderer.Prepare(stream, container, registry);

        var tables = prepared.Profile?.RgbTables;
        Assert.NotNull(tables);
        var table = Assert.Single(tables!.Tables);
        Assert.Equal(RgbTablePrimaries.ProPhoto, table.Primaries);
        Assert.Equal(2, table.Divisions);
    }
}
