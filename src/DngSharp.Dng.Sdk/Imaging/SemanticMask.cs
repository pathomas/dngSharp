using DngSharp.Dng.Sdk.Pixels;
using DngSharp.Dng.Sdk.Primitives;

namespace DngSharp.Dng.Sdk.Imaging;

/// <summary>
/// A semantic mask from a SubIFD with NewSubFileType <c>SemanticMask</c>: a single-plane image
/// labelled by <see cref="Name"/> (for example "sky" or "person"). Pixels stay in the file's sample type
/// (UInt8, UInt16 or Float32), as native keeps them; <see cref="ReadRow"/> gives them as 0..1.
/// <para>
/// <see cref="Origin"/> and <see cref="WholeImageArea"/> come from <c>MaskSubArea</c> (0xCD38,
/// native <c>dng_semantic_mask::CalcMaskSubArea</c>): the mask covers the rectangle at
/// <see cref="Origin"/> within an image of <see cref="WholeImageArea"/> size. When the tag is absent, or
/// does not place the mask inside that image, <see cref="Origin"/> is (0,0) and
/// <see cref="WholeImageArea"/> is null: the placement is unknown.
/// </para>
/// </summary>
public sealed class SemanticMask
{
    /// <summary>SemanticName (0xCD2E). Never empty.</summary>
    public required string Name { get; init; }

    /// <summary>SemanticInstanceID (0xCD30); empty when absent.</summary>
    public string InstanceId { get; init; } = string.Empty;

    /// <summary>The mask pixels: one plane in the file's sample type (UInt8, UInt16 or Float32).</summary>
    public required SimpleImage Image { get; init; }

    /// <summary>
    /// One row of the mask as weights in 0..1: integer samples divided by their maximum (255 or 65535), Float32
    /// samples clamped. <paramref name="row"/> is in the image's coordinates; <paramref name="destination"/> must
    /// hold exactly one value per column.
    /// </summary>
    public void ReadRow(int row, Span<float> destination)
    {
        var bounds = Image.Bounds;
        if (destination.Length != (int)bounds.W)
            throw new ArgumentException($"Destination has {destination.Length} values; the mask is {bounds.W} wide.", nameof(destination));
        if (row < bounds.T || row >= bounds.B)
            throw new ArgumentOutOfRangeException(nameof(row));

        var bytes = Image.Buffer.AsByteSpan();
        for (int c = 0; c < destination.Length; c++)
        {
            int o = (int)Image.Buffer.OffsetBytes(row, (int)bounds.L + c, 0);
            destination[c] = Image.PixelType switch
            {
                PixelType.UInt8 => bytes[o] / 255f,
                PixelType.UInt16 => System.Runtime.InteropServices.MemoryMarshal.Read<ushort>(bytes[o..]) / 65535f,
                PixelType.Float32 => float.Clamp(System.Runtime.InteropServices.MemoryMarshal.Read<float>(bytes[o..]), 0f, 1f),
                _ => throw new NotSupportedException($"Semantic mask pixel type {Image.PixelType} is not supported."),
            };
        }
    }

    /// <summary>MaskSubArea origin: top (V) and left (H) of the mask within the whole image.</summary>
    public DngPoint Origin { get; init; }

    /// <summary>MaskSubArea whole-image size as a rectangle at (0,0); null when the tag is absent.</summary>
    public DngRect? WholeImageArea { get; init; }
}
