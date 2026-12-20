using DngSharp.Dng.Sdk.Imaging;
using DngSharp.Dng.Sdk.Imaging.Profile;
using DngSharp.Dng.Sdk.Pixels;

namespace DngSharp.Dng.Sdk.Render;

/// <summary>
/// Adjustments applied to a copy of a camera profile before a render. The compare tool edits a profile
/// with these and renders the copy with <see cref="RenderSettings.ProfileOverride"/>; the source
/// profile is never changed. An empty set of edits gives a copy that renders exactly as the source.
/// <para>The white-balance gains multiply the red and blue camera values before the colour matrix (green
/// is the reference). They are applied to the Stage 3 image, with <see cref="ApplyGains"/>, because the
/// profile's neutral is not read by the render from a profile edit.</para>
/// </summary>
/// <param name="ExposureOffset">Added to the profile's BaselineExposureOffset (stops).</param>
/// <param name="RedGain">Multiplier on the red camera values (1 = unchanged).</param>
/// <param name="BlueGain">Multiplier on the blue camera values (1 = unchanged).</param>
public sealed record ProfileEdits(double ExposureOffset = 0.0, double RedGain = 1.0, double BlueGain = 1.0)
{
    /// <summary>True when the edits change nothing.</summary>
    public bool IsEmpty => ExposureOffset == 0.0 && RedGain == 1.0 && BlueGain == 1.0;

    /// <summary>The source profile with the profile edits (exposure) applied, as a new profile object.</summary>
    public DngCameraProfile Apply(DngCameraProfile source)
    {
        ArgumentNullException.ThrowIfNull(source);
        var edited = source.CopyForEdit();
        edited.BaselineExposureOffset = source.BaselineExposureOffset + ExposureOffset;
        return edited;
    }

    /// <summary>
    /// The negative with the white-balance gains applied to its red and blue Stage 3 planes (planes 0 and 2 of
    /// the camera-space image). Returns the same negative when both gains are 1. The source negative is not
    /// changed. Stage 3 must be Float32; the render's linear planes are.
    /// </summary>
    public PreparedNegative ApplyGains(PreparedNegative n)
    {
        ArgumentNullException.ThrowIfNull(n);
        if (RedGain == 1.0 && BlueGain == 1.0) return n;

        var source = n.Stage3;
        if (source.PixelType != PixelType.Float32 || source.Planes < 3)
            throw new NotSupportedException("White-balance gains need a Float32 image with at least three planes.");

        var copy = new SimpleImage(source.Bounds, source.Planes, source.PixelType);
        source.Buffer.AsByteSpan().CopyTo(copy.Buffer.AsByteSpan());
        var floats = copy.Buffer.AsTypedSpan<float>();
        var area = source.Bounds;
        for (int row = (int)area.T; row < (int)area.B; row++)
        for (int col = (int)area.L; col < (int)area.R; col++)
        {
            int local = (int)(copy.Buffer.OffsetBytes(row, col, 0) / sizeof(float));
            int blue = (int)(copy.Buffer.OffsetBytes(row, col, 2) / sizeof(float));
            floats[local] = (float)(floats[local] * RedGain);
            floats[blue] = (float)(floats[blue] * BlueGain);
        }
        return n.WithStage3(copy);
    }

    /// <summary>
    /// The gains as one value per camera plane (red on plane 0, blue on plane 2, every other plane 1), for
    /// writing them into a DNG with <see cref="Writer.DngCopier.Copy"/>.
    /// </summary>
    public Math.DngVector CameraGains(int planes)
    {
        if (planes < 3) throw new ArgumentOutOfRangeException(nameof(planes), "White-balance gains need at least three planes.");
        var g = new Math.DngVector(planes);
        for (int i = 0; i < planes; i++) g[i] = 1.0;
        g[0] = RedGain;
        g[2] = BlueGain;
        return g;
    }
}
