using System.Buffers.Binary;
using DngSharp.Dng.Sdk.Codecs;
using DngSharp.Dng.Sdk.Container;
using DngSharp.Dng.Sdk.IO;
using DngSharp.Dng.Sdk.Imaging.Profile;
using DngSharp.Dng.Sdk.Pipeline;
using DngSharp.Dng.Sdk.Render;
using DngSharp.Dng.Sdk.Tests.TestImages;
using DngSharp.Dng.Sdk.Tiff;
using DngSharp.Dng.Sdk.Writer;

namespace DngSharp.Dng.Sdk.Tests.Imaging.Profile;

public class ProfileExposureTests
{
    private static TiffEntryToWrite SRational(DngTagCode tag, int num, int den)
    {
        var bytes = new byte[8];
        BinaryPrimitives.WriteInt32LittleEndian(bytes, num);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(4), den);
        return new TiffEntryToWrite { Tag = tag, Type = TiffDataType.SRational, Count = 1, Payload = bytes };
    }

    private static TiffEntryToWrite Long(DngTagCode tag, uint value) => TagBuilder.UInt32(tag, value, bigEndian: false);

    private static byte[] Dng(Action<TiffIfdToWrite>? extra = null)
    {
        var pixels = new ushort[32 * 32 * 3];
        for (int i = 0; i < pixels.Length; i++) pixels[i] = (ushort)(i % 96 * 600);
        return SyntheticDngBuilder.BuildLinearRawDng(pixels, 32, 32, planes: 3, configureIfd: (ifd, _) => extra?.Invoke(ifd));
    }

    private static (PreparedNegative Prepared, DngStream Stream) Prepare(byte[] dng)
    {
        var stream = DngMemoryStream.Wrap(dng);
        var container = DngContainer.Parse(stream);
        var registry = new CodecRegistry();
        registry.Register(new UncompressedDecoder());
        return (DngRenderer.Prepare(stream, container, registry), stream);
    }

    [Fact]
    public void Offset_and_default_black_render_are_read()
    {
        var dng = Dng(ifd =>
        {
            ifd.Entries.Add(SRational(DngTagCode.BaselineExposureOffset, 1, 2));
            ifd.Entries.Add(Long(DngTagCode.DefaultBlackRender, 1));
        });
        var (prepared, stream) = Prepare(dng);
        using (stream)
        {
            Assert.NotNull(prepared.Profile);
            Assert.Equal(0.5, prepared.Profile!.BaselineExposureOffset, 9);
            Assert.Equal(DefaultBlackRender.None, prepared.Profile.DefaultBlackRender);
        }
    }

    [Fact]
    public void Offset_renders_like_the_same_baseline_exposure()
    {
        var offset = Dng(ifd => ifd.Entries.Add(SRational(DngTagCode.BaselineExposureOffset, 1, 1)));
        var baseline = Dng(ifd => ifd.Entries.Add(SRational(DngTagCode.BaselineExposure, 1, 1)));

        var (a, sa) = Prepare(offset);
        var (b, sb) = Prepare(baseline);
        using (sa) using (sb)
        {
            Assert.Equal(DngRenderer.RenderRgb8(b, new RenderSettings()), DngRenderer.RenderRgb8(a, new RenderSettings()));
        }
    }

    [Fact]
    public void Default_black_render_none_changes_shadows()
    {
        var auto = Prepare(Dng());
        var none = Prepare(Dng(ifd => ifd.Entries.Add(Long(DngTagCode.DefaultBlackRender, 1))));
        using (auto.Stream) using (none.Stream)
        {
            var a = DngRenderer.RenderRgb8(auto.Prepared, new RenderSettings());
            var n = DngRenderer.RenderRgb8(none.Prepared, new RenderSettings());
            Assert.NotEqual(a, n);
        }
    }
}
