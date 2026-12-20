using DngSharp.Dng.Sdk.Imaging.Raw;
using DngSharp.Dng.Sdk.Metadata;
using DngSharp.Dng.Sdk.Pixels;
using DngSharp.Dng.Sdk.Tiff;

namespace DngSharp.Dng.Sdk.Writer;

/// <summary>
/// The <c>DNGBackwardVersion</c> a writer should use: the oldest reader version that can decode the file's pixels
/// and opcodes. Port of the <c>dngBackwardVersion</c> block of native <c>dng_image_writer::WriteDNGWithMetadata</c>
/// (dng_image_writer.cpp) and <c>MinBackwardVersionForCompression</c> (dng_utils.cpp). It starts at 1.1 and rises
/// only for how pixels and opcodes are encoded. Features that a reader can ignore (semantic masks, RGB tables, gain
/// table maps, a third illuminant, HDR profiles, depth maps and so on) raise DNGVersion in native, never
/// DNGBackwardVersion; the inputs for those are obsolete and have no effect.
/// </summary>
public static class DngBackwardVersion
{
    private static readonly DngVersion V1_1 = new(1, 1, 0, 0);

    /// <summary>The minimum reader version for a file with the given encoding. At least 1.1.</summary>
    public static DngVersion Compute(DngBackwardVersionInputs inputs)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        var v = V1_1;

        // Opcode lists: the highest minimum version among their non-optional opcodes (OpcodeList1-3 MinVersion
        // (false)). HasOpcodes stands for lists whose opcodes are all 1.3 ones.
        if (inputs.HasOpcodes) v = Max(v, DngVersion.V1_3_0);
        if (inputs.OpcodeMinVersion is { } opcodes) v = Max(v, opcodes);

        // CFA layouts 6 and above (staggered layouts added in 1.3).
        if (inputs.CfaLayout >= 6) v = Max(v, DngVersion.V1_3_0);

        // Floating point, a transparency mask, or compressed 32-bit integers.
        if (inputs.UsesFloatPixels || inputs.HasTransparencyMask || inputs.IsCompressed32BitInteger)
            v = Max(v, DngVersion.V1_4_0);

        // A lossy-compressed image or transparency mask, by its compression. A main image compressed with lossy JPEG
        // is a lossy image too; lossless JPEG XL or deflate raise DNGVersion only.
        if (inputs.LossyCompression is { } lossy) v = Max(v, ForCompression(lossy));
        if (inputs.Compression == Compression.LossyJpeg) v = Max(v, ForCompression(Compression.LossyJpeg));
        if (inputs.LossyTransparencyMaskCompression is { } mask) v = Max(v, ForCompression(mask));

        // A column interleave factor other than 1 (DNG 1.7.1).
        if (inputs.RequiresColumnInterleaveFactor) v = Max(v, DngVersion.V1_7_1);

        return v;
    }

    /// <summary>Native <c>MinBackwardVersionForCompression</c>: lossy JPEG 1.4, JPEG XL 1.7, anything else 1.1.</summary>
    public static DngVersion ForCompression(Compression compression) => compression switch
    {
        Compression.LossyJpeg => DngVersion.V1_4_0,
        Compression.Jxl => DngVersion.V1_7_0,
        _ => V1_1,
    };

    private static DngVersion Max(DngVersion a, DngVersion b) => a >= b ? a : b;
}

/// <summary>
/// The encoding facts <see cref="DngBackwardVersion.Compute"/> needs. Build from a <see cref="Pipeline.DngNegative"/>
/// at write time.
/// </summary>
public sealed class DngBackwardVersionInputs
{
    private const string RaisesDngVersionOnly =
        "Native raises DNGVersion for this feature, not DNGBackwardVersion; DngBackwardVersion.Compute ignores it.";

    /// <summary>The main image's compression. Only lossy JPEG raises the backward version (as a lossy image).</summary>
    public Compression Compression { get; set; } = Compression.Uncompressed;

    /// <summary>Floating-point pixel data.</summary>
    public bool UsesFloatPixels { get; set; }

    /// <summary>Opcode lists whose non-optional opcodes need DNG 1.3 (the original opcodes).</summary>
    public bool HasOpcodes { get; set; }

    /// <summary>The highest <c>MinVersion (false)</c> of OpcodeList1-3, when any list is present.</summary>
    public DngVersion? OpcodeMinVersion { get; set; }

    /// <summary>The CFALayout tag value (1 = rectangular).</summary>
    public int CfaLayout { get; set; } = 1;

    /// <summary>The file has a transparency mask.</summary>
    public bool HasTransparencyMask { get; set; }

    /// <summary>32-bit integer pixel data written compressed.</summary>
    public bool IsCompressed32BitInteger { get; set; }

    /// <summary>The compression of a lossy-compressed image, when the file has one.</summary>
    public Compression? LossyCompression { get; set; }

    /// <summary>The compression of a lossy-compressed transparency mask, when the file has one.</summary>
    public Compression? LossyTransparencyMaskCompression { get; set; }

    /// <summary>A column interleave factor other than 1.</summary>
    public bool RequiresColumnInterleaveFactor { get; set; }

    [Obsolete(RaisesDngVersionOnly)] public bool IsProxy { get; set; }
    [Obsolete(RaisesDngVersionOnly)] public bool HasDepthMap { get; set; }
    [Obsolete(RaisesDngVersionOnly)] public bool HasEnhancedIfd { get; set; }
    [Obsolete(RaisesDngVersionOnly)] public bool HasSemanticMask { get; set; }
    [Obsolete(RaisesDngVersionOnly)] public int IlluminantCount { get; set; }
    [Obsolete(RaisesDngVersionOnly)] public bool HasProfileGainTableMap2 { get; set; }
    [Obsolete(RaisesDngVersionOnly)] public bool HasRgbTables { get; set; }
    [Obsolete(RaisesDngVersionOnly)] public bool HasHdrProfile { get; set; }
    [Obsolete(RaisesDngVersionOnly)] public bool HasImageStats { get; set; }
    [Obsolete(RaisesDngVersionOnly)] public bool HasImageSequenceInfo { get; set; }

    /// <summary>
    /// Build a set of inputs from a mosaic + linearization snapshot. Pure
    /// data → data helper, no side effects.
    /// </summary>
    public static DngBackwardVersionInputs FromMosaicAndPixel(
        MosaicInfo? mosaic, PixelType pixelType, Compression compression) =>
        new()
        {
            Compression = compression,
            UsesFloatPixels = pixelType.IsFloat(),
            RequiresColumnInterleaveFactor = mosaic?.RequiresDng171 == true,
        };
}
