using DngSharp.Dng.Sdk.Imaging.Profile;

namespace DngSharp.Dng.Sdk.Render;

/// <summary>
/// A Lightroom creative look as a render option (not native: no native render code applies looks). The table runs
/// right after the profile's look table; the point curve runs after the base tone curve, on sRGB-gamma values in 0-1
/// (Lightroom draws its curves on 0-255 gamma values). Both placements are this port's choice.
/// </summary>
/// <param name="Name">The look's name, for messages.</param>
/// <param name="Table">The look table, or null when the look has none or it was not found.</param>
/// <param name="ToneCurve">Point curve in 0-1 (input, output) with increasing input, or null.</param>
/// <param name="MissingTableDigest">The digest of a look table the look names but that was not found.</param>
/// <param name="Amount">The look's amount from the XMP. Not applied: the render always uses the full look.</param>
/// <param name="Unsupported">Look parameters in the XMP that the render does not apply (e.g. RGBTable, ConvertToGrayscale).</param>
public sealed record CreativeLook(string? Name, HueSatMap? Table, (double Input, double Output)[]? ToneCurve,
    string? MissingTableDigest = null, double Amount = 1.0, IReadOnlyList<string>? Unsupported = null)
{
    /// <summary>Whether the look's curve is used in this render: not for an HDR (overrange) profile.</summary>
    public static bool CurveApplies(PreparedNegative n, RenderSettings s) => !DngRenderer.IsHdrOutput(n, s);

    /// <summary>
    /// The look in an XMP packet (<see cref="XmpLook"/>), its table taken from the packet or the first
    /// <c>.xmp</c> under <paramref name="searchDirectories"/> that holds it. Null when the packet has no look.
    /// The look's amount is not applied (the test files' Adobe Color look does not support one).
    /// </summary>
    public static CreativeLook? FromXmp(ReadOnlySpan<byte> packet, IEnumerable<string> searchDirectories)
    {
        if (XmpLook.Read(packet) is not { } look) return null;
        HueSatMap? table = null;
        string? missing = null;
        if (look.LookTableDigest is { } digest)
        {
            table = XmpLook.FindTable(digest, packet, searchDirectories)?.Map;
            if (table is null) missing = digest;
        }
        var curve = look.ToneCurve?.Select(p => (p.Input / 255.0, p.Output / 255.0)).ToArray();
        return new CreativeLook(look.Name, table, curve, missing, look.Amount, look.Unsupported);
    }

    /// <summary>The base tone curve followed by this look's curve on sRGB-gamma values, or the base when there is none.</summary>
    internal Func<double, double> ComposeTone(Func<double, double> baseTone)
    {
        if (ToneCurve is null) return baseTone;
        var spline = new SplineSolver(ToneCurve);
        return x =>
        {
            double e = Stage3Renderer.SrgbGamma(System.Math.Clamp(baseTone(x), 0.0, 1.0));
            return Stage3Renderer.SrgbLinear(System.Math.Clamp(spline.Evaluate(e), 0.0, 1.0));
        };
    }
}
