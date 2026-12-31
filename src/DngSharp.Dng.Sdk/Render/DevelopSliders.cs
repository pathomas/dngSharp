using System.Globalization;
using DngSharp.Dng.Sdk.Imaging.Profile;

namespace DngSharp.Dng.Sdk.Render;

/// <summary>
/// Lightroom's Basic-panel sliders in their own units (-100..100, 0 is no change), applied as edits of a camera
/// profile. Not native: Adobe does not publish these algorithms, so this is an approximation with coefficients fitted to
/// Lightroom exports. The tone sliders become one global curve after the profile's tone curve; Vibrance and Saturation
/// become a saturation scale in the profile's look table. Method from pathomas/Mige (issue #26). Lightroom's Highlights
/// and Shadows are local, which a global curve does not reproduce.
/// </summary>
public sealed record DevelopSliders(
    double Contrast = 0.0,
    double Highlights = 0.0,
    double Shadows = 0.0,
    double Whites = 0.0,
    double Blacks = 0.0,
    double Vibrance = 0.0,
    double Saturation = 0.0)
{
    private const int CurveSegments = 4096;
    private const int ProfileCurvePoints = 1025;
    private const int MinHueDivisions = 90;
    private const int MinSatDivisions = 16;

    /// <summary>Whether any of Contrast, Highlights, Shadows, Whites and Blacks is set.</summary>
    public bool HasTone => Unit(Contrast) != 0 || Unit(Highlights) != 0 || Unit(Shadows) != 0 || Unit(Whites) != 0 || Unit(Blacks) != 0;

    /// <summary>Whether Vibrance or Saturation is set.</summary>
    public bool HasColor => Unit(Vibrance) != 0 || Unit(Saturation) != 0;

    /// <summary>
    /// The sliders in an XMP packet (top-level <c>crs:Contrast2012</c>, <c>Highlights2012</c>, <c>Shadows2012</c>,
    /// <c>Whites2012</c>, <c>Blacks2012</c>, <c>Vibrance</c>, <c>Saturation</c>). An absent or unreadable one is 0.
    /// </summary>
    public static DevelopSliders FromXmp(ReadOnlySpan<byte> packet) => new(
        Read(packet, "Contrast2012"),
        Read(packet, "Highlights2012"),
        Read(packet, "Shadows2012"),
        Read(packet, "Whites2012"),
        Read(packet, "Blacks2012"),
        Read(packet, "Vibrance"),
        Read(packet, "Saturation"));

    /// <summary>
    /// Whether the edit in an XMP packet was made in Lightroom's HDR mode (<c>crs:HDREditMode</c> is 1). Lightroom's SDR
    /// export of such an edit compresses the highlights in a way that is not modelled here, so it does not match.
    /// </summary>
    public static bool IsHdrEdit(ReadOnlySpan<byte> packet) => Read(packet, "HDREditMode") == 1.0;

    /// <summary>
    /// Whether <see cref="Apply"/> can use the tone sliders for <paramref name="settings"/>: there must be a camera
    /// profile, and it must be SDR (an HDR profile's curve runs in another encoding).
    /// </summary>
    public static bool ToneApplies(PreparedNegative negative, RenderSettings settings)
    {
        ArgumentNullException.ThrowIfNull(negative);
        ArgumentNullException.ThrowIfNull(settings);
        return ColorApplies(negative, settings) && !DngRenderer.IsHdrOutput(negative, settings);
    }

    /// <summary>Whether <see cref="Apply"/> can use Vibrance and Saturation: there must be a camera profile.</summary>
    public static bool ColorApplies(PreparedNegative negative, RenderSettings settings)
    {
        ArgumentNullException.ThrowIfNull(negative);
        ArgumentNullException.ThrowIfNull(settings);
        return (settings.ProfileOverride ?? negative.Profile) is not null;
    }

    /// <summary>
    /// <paramref name="settings"/> with these sliders in a copy of the profile it renders with
    /// (<see cref="RenderSettings.ProfileOverride"/>, else the negative's), or unchanged when no slider that applies is set.
    /// A look in the settings still runs after the sliders. Call it once per render: a second call adds the sliders again.
    /// </summary>
    public RenderSettings Apply(PreparedNegative negative, RenderSettings settings) => ApplyWith(negative, settings, Strengths.Fitted);

    internal RenderSettings ApplyWith(PreparedNegative negative, RenderSettings settings, Strengths strengths)
    {
        bool tone = HasTone && ToneApplies(negative, settings);
        bool color = HasColor && ColorApplies(negative, settings);
        if (!tone && !color) return settings;

        var edited = (settings.ProfileOverride ?? negative.Profile)!.CopyForEdit();
        if (tone) edited.ToneCurve = ProfileCurve(DngRenderer.BuildInputs(negative, settings with { Look = null }).CurvePoints, strengths);
        if (color) edited.LookTable = ScaleSaturation(edited.LookTable, edited.LookTableEncoding, strengths);
        return settings with { ProfileOverride = edited };
    }

    /// <summary>
    /// The amounts at slider 100. Whites, Blacks, Highlights and Shadows are shifts in sRGB-gamma 0..1; Contrast is the
    /// base-2 logarithm of the slope at its pivot. These are Mige's values. Refitting them to 86 SDR exports with this
    /// renderer was tried and did worse on shoots left out of the fit (issue #26).
    /// </summary>
    internal sealed record Strengths
    {
        public double Blacks { get; init; } = 0.124612;
        public double Whites { get; init; } = 0.17029;
        public double EndPower { get; init; } = 1.02;
        public double Shadows { get; init; } = 0.0983006;
        public double ShadowsEnd { get; init; } = 0.874;
        public double Highlights { get; init; } = 0.0582406;
        public double HighlightsStart { get; init; } = 0.861;
        public double Contrast { get; init; } = 0.36068;
        public double Pivot { get; init; } = 0.798;
        public double Saturation { get; init; } = 1.0;
        public double Vibrance { get; init; } = 1.4;
        public double NegativeVibrance { get; init; } = 1.0;
        public double VibrancePower { get; init; } = 2.0;
        public double VibranceFalloff { get; init; } = 0.996;
        public double SkinProtection { get; init; } = 0.249;

        public static Strengths Fitted { get; } = new();
    }

    /// <summary>The tone sliders' curve at <paramref name="x"/>, input and output in sRGB gamma 0..1, before the monotonic pass.</summary>
    internal double Tone(double x, Strengths k)
    {
        x += k.Blacks * Unit(Blacks) * System.Math.Pow(1.0 - x, k.EndPower);
        x += k.Whites * Unit(Whites) * System.Math.Pow(System.Math.Max(x, 0.0), k.EndPower);
        x += k.Shadows * Unit(Shadows) * Bump(x, 0.0, k.ShadowsEnd);
        x += k.Highlights * Unit(Highlights) * Bump(x, k.HighlightsStart, 1.0);
        x = System.Math.Clamp(x, 0.0, 1.0);
        double slope = System.Math.Pow(2.0, k.Contrast * Unit(Contrast));
        return x < k.Pivot
            ? k.Pivot * System.Math.Pow(x / k.Pivot, slope)
            : 1.0 - (1.0 - k.Pivot) * System.Math.Pow((1.0 - x) / (1.0 - k.Pivot), slope);
    }

    /// <summary>The saturation scale at a hue (degrees) and HSV saturation (0..1).</summary>
    internal double SaturationScale(double hue, double saturation, Strengths k)
    {
        double vibrance = Unit(Vibrance);
        double amount = vibrance > 0.0 ? k.Vibrance * System.Math.Pow(vibrance, k.VibrancePower) : k.NegativeVibrance * vibrance;
        double skin = 1.0 - k.SkinProtection * Bump(hue, 15.0, 55.0);
        double overall = System.Math.Max(0.0, 1.0 + k.Saturation * Unit(Saturation));
        return overall * System.Math.Max(0.0, 1.0 + amount * System.Math.Pow(System.Math.Max(0.0, 1.0 - saturation), k.VibranceFalloff) * skin);
    }

    // The profile curve maps linear to linear and is evaluated piecewise linearly, so its points are spaced evenly in
    // gamma, where the sliders act. The base curve may be ACR3, which has no points in the profile.
    private (double Input, double Output)[] ProfileCurve((double Input, double Output)[] baseCurve, Strengths k)
    {
        var table = new double[CurveSegments + 1];
        double highest = 0.0;
        for (int i = 0; i < table.Length; i++)
            table[i] = highest = System.Math.Max(highest, Tone(i / (double)CurveSegments, k));

        var points = new (double Input, double Output)[ProfileCurvePoints];
        highest = 0.0;
        for (int i = 0; i < points.Length; i++)
        {
            double x = Stage3Renderer.SrgbLinear(i / (ProfileCurvePoints - 1.0));
            double at = Stage3Renderer.SrgbGamma(System.Math.Clamp(HdrToneMapper.EvaluateCurve(x, baseCurve), 0.0, 1.0)) * CurveSegments;
            int low = System.Math.Clamp((int)at, 0, CurveSegments - 1);
            double y = table[low] + (table[low + 1] - table[low]) * (at - low);
            highest = System.Math.Max(highest, Stage3Renderer.SrgbLinear(System.Math.Clamp(y, 0.0, 1.0)));
            points[i] = (x, highest);
        }
        return points;
    }

    // Refines the grid by whole multiples, so every node of the old table is a node of the new one.
    private HueSatMap ScaleSaturation(HueSatMap? existing, ProfileTableEncoding encoding, Strengths k)
    {
        int oldHues = existing?.HueDivisions ?? 1, oldSats = existing?.SatDivisions ?? 1, vals = existing?.ValDivisions ?? 1;
        int hues = MultipleAtLeast(oldHues, MinHueDivisions);
        int sats = oldSats < 2 ? MinSatDivisions : MultipleAtLeast(oldSats - 1, MinSatDivisions - 1) + 1;

        var old = new float[oldHues * oldSats * vals * 3];
        if (existing is not null) existing.CopyTo(old);
        else (old[1], old[2]) = (1f, 1f);

        var data = new float[hues * sats * vals * 3];
        int at = 0;
        for (int v = 0; v < vals; v++)
        for (int h = 0; h < hues; h++)
        for (int s = 0; s < sats; s++, at += 3)
        {
            double oldHue = h * (double)oldHues / hues, oldSat = s * (double)(oldSats - 1) / (sats - 1);
            int h0 = (int)oldHue, s0 = System.Math.Min((int)oldSat, System.Math.Max(0, oldSats - 2));
            int h1 = (h0 + 1) % oldHues, s1 = System.Math.Min(s0 + 1, oldSats - 1);
            double fh = oldHue - h0, fs = oldSat - s0;
            for (int c = 0; c < 3; c++)
            {
                double Old(int hue, int sat) => old[((v * oldHues + hue) * oldSats + sat) * 3 + c];
                data[at + c] = (float)((1 - fh) * ((1 - fs) * Old(h0, s0) + fs * Old(h0, s1)) + fh * ((1 - fs) * Old(h1, s0) + fs * Old(h1, s1)));
            }
            data[at + 1] *= (float)SaturationScale(360.0 * h / hues, s / (sats - 1.0), k);
        }
        return new HueSatMap(hues, sats, vals, data) { ValueEncoding = existing?.ValueEncoding ?? encoding };
    }

    private static int MultipleAtLeast(int step, int least) => step * ((least + step - 1) / step);

    private static double Unit(double slider) => double.IsFinite(slider) ? System.Math.Clamp(slider / 100.0, -1.0, 1.0) : 0.0;

    /// <summary>A smooth hill that is 0 at both ends of the range and 1 in its middle.</summary>
    private static double Bump(double x, double start, double end)
    {
        if (x <= start || x >= end) return 0.0;
        double s = System.Math.Sin(System.Math.PI * (x - start) / (end - start));
        return s * s;
    }

    private static double Read(ReadOnlySpan<byte> packet, string name) =>
        double.TryParse(DngRenderer.XmpTopLevelProperty(packet, DngRenderer.XmpCrsNamespace, name)?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
            && double.IsFinite(value) ? value : 0.0;
}
