using DngSharp.Dng.Sdk.Imaging.Profile;

namespace DngSharp.Dng.Sdk.Render;

/// <summary>
/// Adjustments applied to a copy of a camera profile before a render. The compare tool edits a profile
/// with these and renders the copy with <see cref="RenderSettings.ProfileOverride"/>; the source
/// profile is never changed. An empty set of edits gives a copy that renders exactly as the source.
/// </summary>
/// <param name="ExposureOffset">Added to the profile's BaselineExposureOffset (stops).</param>
public sealed record ProfileEdits(double ExposureOffset = 0.0)
{
    /// <summary>True when the edits change nothing.</summary>
    public bool IsEmpty => ExposureOffset == 0.0;

    /// <summary>The source profile with these edits applied, as a new profile object.</summary>
    public DngCameraProfile Apply(DngCameraProfile source)
    {
        ArgumentNullException.ThrowIfNull(source);
        var edited = source.CopyForEdit();
        edited.BaselineExposureOffset = source.BaselineExposureOffset + ExposureOffset;
        return edited;
    }
}
