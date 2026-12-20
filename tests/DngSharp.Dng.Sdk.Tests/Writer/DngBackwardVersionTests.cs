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

    [Theory]
    [InlineData(Compression.Jxl, 1, 7)]         // native writes JPEG XL only through the lossy-image slot, lossless too
    [InlineData(Compression.LossyJpeg, 1, 4)]
    [InlineData(Compression.Deflate, 1, 1)]
    [InlineData(Compression.Jpeg, 1, 1)]
    [InlineData(Compression.Uncompressed, 1, 1)]
    public void The_main_image_compression_raises_it_as_native(Compression c, byte major, byte minor)
    {
        Assert.Equal(new DngVersion(major, minor, 0, 0),
            DngBackwardVersion.Compute(new DngBackwardVersionInputs { Compression = c }));
    }

    [Fact]
    public void A_column_interleave_raises_it_to_1_7_1_and_a_row_interleave_to_1_2()
    {
        // Native raises to 1.7.1 for the lossy image's column interleave factor. RowInterleaveFactor is a DNG 1.2 tag,
        // and native's only path that writes it raises the backward version to 1.2.
        var column = DngBackwardVersionInputs.FromMosaicAndPixel(new MosaicInfo { ColumnInterleaveFactor = 2 }, PixelType.UInt16, Compression.Jxl);
        var row = DngBackwardVersionInputs.FromMosaicAndPixel(new MosaicInfo { RowInterleaveFactor = 2 }, PixelType.UInt16, Compression.Jpeg);
        Assert.Equal(DngVersion.V1_7_1, DngBackwardVersion.Compute(column));
        Assert.Equal(new DngVersion(1, 2, 0, 0), DngBackwardVersion.Compute(row));
    }

    [Fact]
    public void FromMosaicAndPixel_sets_compressed_32_bit_integers_and_native_float_types()
    {
        // Native: isCompressed32BitInteger is ttLong written compressed; floating point is ttFloat or ttHalfFloat.
        Assert.Equal(DngVersion.V1_4_0, DngBackwardVersion.Compute(DngBackwardVersionInputs.FromMosaicAndPixel(null, PixelType.UInt32, Compression.Deflate)));
        Assert.Equal(V1_1, DngBackwardVersion.Compute(DngBackwardVersionInputs.FromMosaicAndPixel(null, PixelType.UInt32, Compression.Uncompressed)));
        Assert.Equal(DngVersion.V1_4_0, DngBackwardVersion.Compute(DngBackwardVersionInputs.FromMosaicAndPixel(null, PixelType.Float16, Compression.Deflate)));
        // Float64 is not a native raw type, but floating-point samples (SampleFormat 3) need a 1.4 reader.
        Assert.Equal(DngVersion.V1_4_0, DngBackwardVersion.Compute(DngBackwardVersionInputs.FromMosaicAndPixel(null, PixelType.Float64, Compression.Uncompressed)));
    }

    [Fact]
    public void An_opcode_list_of_only_optional_opcodes_does_not_raise_it()
    {
        Assert.Equal(V1_1, DngBackwardVersion.Compute(new DngBackwardVersionInputs { OpcodeMinVersion = new DngVersion(0, 0, 0, 0) }));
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
