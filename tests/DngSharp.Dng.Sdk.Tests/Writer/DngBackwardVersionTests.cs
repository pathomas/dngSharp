using DngSharp.Dng.Sdk.Imaging.Raw;
using DngSharp.Dng.Sdk.Metadata;
using DngSharp.Dng.Sdk.Pixels;
using DngSharp.Dng.Sdk.Tiff;
using DngSharp.Dng.Sdk.Writer;

namespace DngSharp.Dng.Sdk.Tests.Writer;

/// <summary>
/// <see cref="DngBackwardVersion.Compute"/> follows native's writer (dng_image_writer.cpp WriteDNGWithMetadata):
/// DNGBackwardVersion starts at 1.1 and rises only for how pixels and opcodes are encoded. Features such as
/// semantic masks, RGB tables or HDR profiles raise DNGVersion instead and do not change it.
/// </summary>
public class DngBackwardVersionTests
{
    private static readonly DngVersion V1_1 = new(1, 1, 0, 0);

    [Fact]
    public void Plain_uncompressed_needs_1_1()
    {
        Assert.Equal(V1_1, DngBackwardVersion.Compute(new DngBackwardVersionInputs()));
    }

    [Fact]
    public void Opcodes_raise_it_to_their_minimum_version()
    {
        Assert.Equal(DngVersion.V1_3_0, DngBackwardVersion.Compute(new DngBackwardVersionInputs { HasOpcodes = true }));
        Assert.Equal(DngVersion.V1_6_0, DngBackwardVersion.Compute(new DngBackwardVersionInputs { OpcodeMinVersion = DngVersion.V1_6_0 }));
    }

    [Fact]
    public void Cfa_layout_6_and_above_raises_it_to_1_3()
    {
        Assert.Equal(V1_1, DngBackwardVersion.Compute(new DngBackwardVersionInputs { CfaLayout = 5 }));
        Assert.Equal(DngVersion.V1_3_0, DngBackwardVersion.Compute(new DngBackwardVersionInputs { CfaLayout = 6 }));
    }

    [Fact]
    public void Float_transparency_or_compressed_32_bit_integers_raise_it_to_1_4()
    {
        Assert.Equal(DngVersion.V1_4_0, DngBackwardVersion.Compute(new DngBackwardVersionInputs { UsesFloatPixels = true }));
        Assert.Equal(DngVersion.V1_4_0, DngBackwardVersion.Compute(new DngBackwardVersionInputs { HasTransparencyMask = true }));
        Assert.Equal(DngVersion.V1_4_0, DngBackwardVersion.Compute(new DngBackwardVersionInputs { IsCompressed32BitInteger = true }));
    }

    [Theory]
    [InlineData(Compression.LossyJpeg, 1, 4)]  // native MinBackwardVersionForCompression (dng_utils.cpp)
    [InlineData(Compression.Jxl, 1, 7)]
    [InlineData(Compression.Deflate, 1, 1)]
    public void A_lossy_image_raises_it_by_its_compression(Compression c, byte major, byte minor)
    {
        Assert.Equal(new DngVersion(major, minor, 0, 0),
            DngBackwardVersion.Compute(new DngBackwardVersionInputs { LossyCompression = c }));
        Assert.Equal(new DngVersion(major, minor, 0, 0),
            DngBackwardVersion.Compute(new DngBackwardVersionInputs { LossyTransparencyMaskCompression = c }));
    }

    [Fact]
    public void A_main_image_compression_does_not_raise_it_unless_lossy()
    {
        // Lossless JPEG XL or deflate raises DNGVersion in native, not DNGBackwardVersion; lossy JPEG is a lossy image.
        Assert.Equal(V1_1, DngBackwardVersion.Compute(new DngBackwardVersionInputs { Compression = Compression.Jxl }));
        Assert.Equal(V1_1, DngBackwardVersion.Compute(new DngBackwardVersionInputs { Compression = Compression.Deflate }));
        Assert.Equal(DngVersion.V1_4_0, DngBackwardVersion.Compute(new DngBackwardVersionInputs { Compression = Compression.LossyJpeg }));
    }

    [Fact]
    public void Column_interleave_factor_raises_it_to_1_7_1()
    {
        var inputs = DngBackwardVersionInputs.FromMosaicAndPixel(
            new MosaicInfo { ColumnInterleaveFactor = 2 },
            PixelType.UInt16, Compression.Uncompressed);
        Assert.Equal(DngVersion.V1_7_1, DngBackwardVersion.Compute(inputs));
    }

#pragma warning disable CS0618 // the obsolete flags are what this test is about
    [Fact]
    public void Features_that_raise_only_DNGVersion_do_not_change_it()
    {
        var inputs = new DngBackwardVersionInputs
        {
            IsProxy = true,
            HasDepthMap = true,
            HasEnhancedIfd = true,
            HasSemanticMask = true,
            IlluminantCount = 3,
            HasProfileGainTableMap2 = true,
            HasRgbTables = true,
            HasHdrProfile = true,
            HasImageStats = true,
            HasImageSequenceInfo = true,
        };
        Assert.Equal(V1_1, DngBackwardVersion.Compute(inputs));
    }
#pragma warning restore CS0618

    [Fact]
    public void Highest_requirement_wins()
    {
        var inputs = new DngBackwardVersionInputs
        {
            HasOpcodes = true,
            UsesFloatPixels = true,
            LossyCompression = Compression.Jxl,
            RequiresColumnInterleaveFactor = true,
        };
        Assert.Equal(DngVersion.V1_7_1, DngBackwardVersion.Compute(inputs));
    }
}
