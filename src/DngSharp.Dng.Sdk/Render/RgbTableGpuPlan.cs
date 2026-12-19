namespace DngSharp.Dng.Sdk.Render;

/// <summary>
/// One RGB table as plain data for a device kernel (see <see cref="RgbTableTransform.GpuPlan"/>).
/// <see cref="Samples"/> are the table's samples divided by 65535, in grid order (red outer, then
/// green, then blue), three floats per node. <see cref="Encode"/> and <see cref="Decode"/> are
/// row-major 3x3 matrices, used when the corresponding flag is set.
/// </summary>
public sealed record RgbTableGpuPlan(
    int Divisions,
    float[] Samples,
    int GammaKind,
    bool HasEncode,
    double[] Encode,
    bool HasDecode,
    double[] Decode,
    bool ExtendGamut)
{
    /// <summary>No gamma: the table works on linear values.</summary>
    public const int GammaNone = 0;
    /// <summary>sRGB encoding (<c>Stage3Renderer.SrgbGamma</c>).</summary>
    public const int GammaSrgb = 1;
    /// <summary>x^(1/1.8) and x^1.8.</summary>
    public const int GammaPower18 = 2;
    /// <summary>x^(1/2.2) and x^2.2.</summary>
    public const int GammaPower22 = 3;
    /// <summary>Rec.709 encoding (also used for Rec.2020).</summary>
    public const int GammaRec709 = 4;
}

/// <summary>
/// The masked RGB tables of a render as plain data for a device kernel (see
/// <see cref="MaskedRgbTablesApplier.GpuPlan"/>). <see cref="Entries"/> holds every table in the order
/// the composite uses: table order for sequential, and for weighted sum the masked tables followed by
/// the background. A masked entry carries its mask on the render grid (<see cref="Width"/> x
/// <see cref="Height"/>, row-major). A background entry has no mask.
/// </summary>
public sealed record MaskedRgbTablesGpuPlan(
    bool Sequential,
    int Width,
    int Height,
    IReadOnlyList<MaskedRgbTablesGpuEntry> Entries);

/// <summary>One table in a <see cref="MaskedRgbTablesGpuPlan"/>.</summary>
public sealed record MaskedRgbTablesGpuEntry(RgbTableGpuPlan Table, float[]? Mask);
