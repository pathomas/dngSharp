using DngSharp.Dng.Sdk.Pixels;
using DngSharp.Dng.Sdk.Primitives;

namespace DngSharp.Dng.Sdk.Imaging;

/// <summary>
/// A semantic mask from a SubIFD with NewSubFileType <c>SemanticMask</c>: a single-plane image
/// labelled by <see cref="Name"/> (for example "sky" or "person"). Pixels are Float32 in 0..1.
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

    /// <summary>The mask pixels: one plane, Float32, 0 = none, 1 = full.</summary>
    public required SimpleImage Image { get; init; }

    /// <summary>MaskSubArea origin: top (V) and left (H) of the mask within the whole image.</summary>
    public DngPoint Origin { get; init; }

    /// <summary>MaskSubArea whole-image size as a rectangle at (0,0); null when the tag is absent.</summary>
    public DngRect? WholeImageArea { get; init; }
}
