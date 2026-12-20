using DngSharp.Dng.Sdk.Codecs;
using DngSharp.Dng.Sdk.Container;
using DngSharp.Dng.Sdk.IO;
using DngSharp.Dng.Sdk.Metadata;
using DngSharp.Dng.Sdk.Render;
using DngSharp.Dng.Sdk.Tests.TestImages;
using DngSharp.Dng.Sdk.Tiff;
using DngSharp.Dng.Sdk.Writer;

namespace DngSharp.Dng.Sdk.Tests.Imaging;

/// <summary>
/// AnalogBalance, AsShotNeutral and AsShotWhiteXY are read as native reads them: any numeric type
/// (dng_shared.cpp ParseTag with TagValue_real64), an AnalogBalance with an entry not above 0 cleared
/// (dng_negative.cpp SetAnalogBalance), and the neutral before AsShotWhiteXY when both are present
/// (dng_negative.cpp: SetCameraWhiteXY only when there is no camera neutral).
/// </summary>
public class WhiteBalanceTagReadTests
{
    private static DngShared Read(Action<TiffIfdToWrite, bool> tags)
    {
        var dng = SyntheticDngBuilder.BuildLinearRawDng(new ushort[8 * 8 * 3], 8, 8, 3, configureIfd: tags);
        using var stream = DngMemoryStream.Wrap(dng);
        var container = DngContainer.Parse(stream);
        var registry = new CodecRegistry();
        registry.Register(new UncompressedDecoder());
        return DngRenderer.Prepare(stream, container, registry).Shared;
    }

    [Fact]
    public void A_short_analog_balance_is_read()
    {
        var shared = Read((ifd, be) => ifd.Entries.Add(TagBuilder.UInt16Array(DngTagCode.AnalogBalance, [2, 1, 2], be)));
        Assert.NotNull(shared.AnalogBalance);
        Assert.Equal([2.0, 1.0, 2.0], shared.AnalogBalance!.AsSpan().ToArray());
    }

    [Fact]
    public void A_signed_rational_neutral_is_read()
    {
        var shared = Read((ifd, be) => ifd.Entries.Add(TagBuilder.SRationalArray(DngTagCode.AsShotNeutral, [0.5, 1, 0.6], be)));
        Assert.NotNull(shared.AsShotNeutral);
        Assert.Equal(0.6, shared.AsShotNeutral![2], 5);
    }

    [Fact]
    public void An_analog_balance_with_an_entry_not_above_zero_is_cleared()
    {
        var shared = Read((ifd, be) => ifd.Entries.Add(TagBuilder.URationalArray(DngTagCode.AnalogBalance, [1, 0, 1], be)));
        Assert.Null(shared.AnalogBalance);
    }

    [Fact]
    public void The_neutral_wins_when_both_white_tags_are_present()
    {
        var shared = Read((ifd, be) =>
        {
            ifd.Entries.Add(TagBuilder.URationalArray(DngTagCode.AsShotNeutral, [0.5, 1, 0.6], be));
            ifd.Entries.Add(TagBuilder.URationalArray(DngTagCode.AsShotWhiteXY, [0.3457, 0.3585], be));
        });
        Assert.NotNull(shared.AsShotNeutral);
        Assert.Equal(0.5, shared.AsShotNeutral![0], 5);
    }
}
