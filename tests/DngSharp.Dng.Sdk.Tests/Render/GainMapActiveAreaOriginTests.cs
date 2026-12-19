using System.Buffers.Binary;
using DngSharp.Dng.Sdk.Codecs;
using DngSharp.Dng.Sdk.Container;
using DngSharp.Dng.Sdk.IO;
using DngSharp.Dng.Sdk.Pipeline;
using DngSharp.Dng.Sdk.Render;
using DngSharp.Dng.Sdk.Tests.TestImages;
using DngSharp.Dng.Sdk.Tiff;
using DngSharp.Dng.Sdk.Writer;
using Xunit;

namespace DngSharp.Dng.Sdk.Tests.Render;

/// <summary>
/// A gain table map is positioned over the ActiveArea. When the ActiveArea does not start at (0,0),
/// the render must place the map on the ActiveArea, not shift it by the ActiveArea origin. The same
/// content rendered with the ActiveArea at the origin and at (200,200) must match exactly.
/// </summary>
public class GainMapActiveAreaOriginTests
{
    private const int Inner = 200;
    private const ushort Gray = 20000;

    [Fact]
    public void Gain_map_is_positioned_on_the_active_area_not_the_sensor()
    {
        // A: raw frame equals the ActiveArea, origin (0,0).
        var atOrigin = BuildDng(raw: Inner, margin: 0);
        // B: same ActiveArea content, offset to (200,200) inside a larger raw frame.
        var offset = BuildDng(raw: Inner + 200, margin: 200);

        var a = Render(atOrigin);
        var b = Render(offset);

        Assert.Equal(a.Length, b.Length);
        Assert.Equal(a, b);

        // The map is not flat, so the comparison is meaningful: the left and right edges differ.
        Assert.NotEqual(a[0], a[(Inner - 1) * 3]);
    }

    private static byte[] BuildDng(int raw, int margin)
    {
        var pixels = new ushort[raw * raw * 3];
        for (int i = 0; i < pixels.Length; i++) pixels[i] = Gray;

        return SyntheticDngBuilder.BuildLinearRawDng(pixels, raw, raw, planes: 3, bigEndian: false,
            configureIfd: (ifd, be) =>
            {
                uint m = (uint)margin;
                ifd.Entries.Add(TagBuilder.UInt32Array(DngTagCode.ActiveArea,
                    [m, m, m + Inner, m + Inner], be));
                ifd.Entries.Add(TagBuilder.UInt32Array(DngTagCode.DefaultCropOrigin, [0u, 0u], be));
                ifd.Entries.Add(TagBuilder.UInt32Array(DngTagCode.DefaultCropSize, [(uint)Inner, (uint)Inner], be));

                var tag = BuildGainTableMap2();
                ifd.Entries.Add(new TiffEntryToWrite
                {
                    Tag = DngTagCode.ProfileGainTableMap2,
                    Type = TiffDataType.Undefined,
                    Count = (uint)tag.Length,
                    Payload = tag,
                });
            });
    }

    /// <summary>
    /// One vertical point and two horizontal points with gains 1 and 3, one table entry each.
    /// Header layout as read by <c>GainTableMap.Parse</c> for ProfileGainTableMap2, little-endian.
    /// </summary>
    private static byte[] BuildGainTableMap2()
    {
        var b = new byte[80 + 2 * 4];
        var span = b.AsSpan();
        BinaryPrimitives.WriteUInt32LittleEndian(span[0..], 1);            // PointsV
        BinaryPrimitives.WriteUInt32LittleEndian(span[4..], 2);            // PointsH
        BinaryPrimitives.WriteDoubleLittleEndian(span[8..], 1.0);          // SpacingV
        BinaryPrimitives.WriteDoubleLittleEndian(span[16..], 1.0);         // SpacingH
        BinaryPrimitives.WriteDoubleLittleEndian(span[24..], 0.0);         // OriginV
        BinaryPrimitives.WriteDoubleLittleEndian(span[32..], 0.0);         // OriginH
        BinaryPrimitives.WriteUInt32LittleEndian(span[40..], 1);           // NumTablePoints
        // Five weights at 44..63 stay zero (one table point: no selection).
        BinaryPrimitives.WriteUInt32LittleEndian(span[64..], 3);           // DataType: Float32
        BinaryPrimitives.WriteSingleLittleEndian(span[68..], 1f);          // Gamma
        BinaryPrimitives.WriteSingleLittleEndian(span[72..], 1f);          // GainMin
        BinaryPrimitives.WriteSingleLittleEndian(span[76..], 4f);          // GainMax
        BinaryPrimitives.WriteSingleLittleEndian(span[80..], 1f);          // left gain
        BinaryPrimitives.WriteSingleLittleEndian(span[84..], 3f);          // right gain
        return b;
    }

    private static byte[] Render(byte[] dng)
    {
        var path = Path.Combine(Path.GetTempPath(), $"gainmap_origin_{Guid.NewGuid():N}.dng");
        File.WriteAllBytes(path, dng);
        try
        {
            using var stream = DngFileStream.OpenRead(path);
            var container = DngContainer.Parse(stream);
            var registry = new CodecRegistry();
            registry.Register(new UncompressedDecoder());
            var prepared = DngRenderer.Prepare(stream, container, registry);
            return DngRenderer.RenderRgb8(prepared, new RenderSettings());
        }
        finally
        {
            File.Delete(path);
        }
    }
}
