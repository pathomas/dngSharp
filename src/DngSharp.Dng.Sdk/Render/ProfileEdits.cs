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
    /// The negative with the white-balance gains applied to its Stage 3 camera values. Returns the same negative
    /// when both gains are 1. The source negative is not changed. Stage 3 must be Float32; the render's linear
    /// planes are.
    /// <para>Plane i is multiplied by <c>m × g_i</c>, where g is <see cref="CameraGains"/> and
    /// <c>m = max_i(cameraWhite_i / g_i)</c> for the camera white the render uses (native <c>fCameraWhite</c>,
    /// largest entry 1). The factor m keeps the white balance free of an exposure change, as a change of the
    /// white in a DNG is: native renormalises the camera white so its largest entry is 1. It also makes this
    /// render equal to the render of a copy written with <see cref="Writer.DngCopier.Copy"/> and these gains.
    /// With green at 1 and red and blue gains at or above their camera-white ratios, m is 1.</para>
    /// </summary>
    /// <param name="n">The prepared negative.</param>
    /// <param name="profile">The profile the render uses, when it overrides the file's own; it decides the camera white.</param>
    public PreparedNegative ApplyGains(PreparedNegative n, DngCameraProfile? profile = null)
    {
        ArgumentNullException.ThrowIfNull(n);
        if (RedGain == 1.0 && BlueGain == 1.0) return n;

        var source = n.Stage3;
        if (source.PixelType != PixelType.Float32 || source.Planes < 3)
            throw new NotSupportedException("White-balance gains need a Float32 image with at least three planes.");

        var gains = CameraGains(3);
        var cameraWhite = Stage3Renderer.ResolveCameraWhite(profile ?? n.Profile, n.Shared);
        double m = 0.0;
        for (int i = 0; i < 3; i++) m = System.Math.Max(m, cameraWhite[i] / gains[i]);
        var scale = new float[3];
        for (int i = 0; i < 3; i++) scale[i] = (float)(m * gains[i]);

        var copy = new SimpleImage(source.Bounds, source.Planes, source.PixelType);
        source.Buffer.AsByteSpan().CopyTo(copy.Buffer.AsByteSpan());
        var floats = copy.Buffer.AsTypedSpan<float>();
        var area = source.Bounds;
        for (int row = (int)area.T; row < (int)area.B; row++)
        for (int col = (int)area.L; col < (int)area.R; col++)
        for (int plane = 0; plane < 3; plane++)
        {
            int at = (int)(copy.Buffer.OffsetBytes(row, col, (uint)plane) / sizeof(float));
            floats[at] *= scale[plane];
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
