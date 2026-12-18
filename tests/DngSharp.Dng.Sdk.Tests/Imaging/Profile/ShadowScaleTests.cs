using DngSharp.Dng.Sdk.Container;
using DngSharp.Dng.Sdk.IO;
using DngSharp.Dng.Sdk.Imaging.Profile;
using DngSharp.Dng.Sdk.Metadata;
using DngSharp.Dng.Sdk.Tests.TestImages;
using DngSharp.Dng.Sdk.Tiff;
using DngSharp.Dng.Sdk.Writer;

namespace DngSharp.Dng.Sdk.Tests.Imaging.Profile;

/// <summary>
/// ShadowScale (0xC633, RATIONAL, default 1) scales the shadow-ramp black point. Native reads it into the
/// negative (dng_shared.cpp, SetShadowScale); the renderer must use the file's value, not a constant.
/// </summary>
public class ShadowScaleTests
{
    private static DngShared SharedFor(double? scale)
    {
        var px = new ushort[16 * 16 * 3];
        var dng = SyntheticDngBuilder.BuildLinearRawDng(px, 16, 16, planes: 3, configureIfd: (ifd, be) =>
        {
            if (scale is { } s)
            {
                // RATIONAL: numerator/denominator pair.
                var payload = new byte[8];
                if (be) { System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(payload, (uint)(s * 1000)); System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(4), 1000); }
                else { System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(payload, (uint)(s * 1000)); System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(4), 1000); }
                ifd.Entries.Add(new TiffEntryToWrite { Tag = DngTagCode.ShadowScale, Type = TiffDataType.Rational, Count = 1, Payload = payload });
            }
        });
        using var stream = DngMemoryStream.Wrap(dng);
        var container = DngContainer.Parse(stream);
        var shared = new DngShared();
        CameraProfileReader.Read(stream, container.TopLevelIfds[0], container.Header.BigEndian, shared);
        return shared;
    }

    [Fact]
    public void Shadow_scale_is_read_from_the_file()
    {
        Assert.Equal(0.1, SharedFor(0.1).ShadowScale, 3);
    }

    [Fact]
    public void Shadow_scale_defaults_to_one()
    {
        Assert.Equal(1.0, SharedFor(null).ShadowScale);
    }
}
