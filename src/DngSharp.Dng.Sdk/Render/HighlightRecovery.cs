using System.Runtime.CompilerServices;

namespace DngSharp.Dng.Sdk.Render;

/// <summary>
/// Highlight recovery (a render option, not native). Native clips each camera channel at its camera white before the
/// camera-to-ProPhoto matrix, so clipped highlights stay neutral. For a typical camera that clip cuts red and blue at
/// about 0.6 of their range, discarding colour the file still holds, and bright skies turn grey-cyan.
/// <see cref="Reconstruct"/> keeps every channel that is not saturated in the file and rebuilds only the saturated ones;
/// <see cref="Shoulder"/> then rolls values above <see cref="Knee"/> off toward white instead of clipping them.
/// </summary>
public static class HighlightRecovery
{
    /// <summary>Camera value (stage 3, 1 = the file's white level) where a channel starts to count as saturated.</summary>
    public const double ClipStart = 0.90;

    /// <summary>Camera value where a channel counts as fully saturated.</summary>
    public const double ClipFull = 0.99;

    /// <summary>Linear ProPhoto value, after exposure, where the soft shoulder starts.</summary>
    public const double Knee = 0.8;

    // Weight of the brightest white-balanced channel in the estimate, so that it stays continuous as the last
    // unsaturated channel saturates.
    private const double MaxWeight = 1e-3;

    /// <summary>How saturated a channel is, 0 to 1 (smoothstep from <see cref="ClipStart"/> to <see cref="ClipFull"/>).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double ClipWeight(double v)
    {
        if (v <= ClipStart) return 0.0;
        if (v >= ClipFull) return 1.0;
        double t = (v - ClipStart) / (ClipFull - ClipStart);
        return t * t * (3.0 - 2.0 * t);
    }

    /// <summary>
    /// Rebuild saturated channels of one camera pixel. In white-balanced units (value / camera white) a saturated channel
    /// takes the mean of the unsaturated channels: its own value is only where the file ran out, so it says nothing about
    /// the colour. That keeps a saturated green in a blue sky below the blue, keeps a saturated red (which saturates
    /// higher, at about 1.7) from turning a hazy sky purple, and makes a pixel saturated in every channel neutral.
    /// Channels that are not saturated are returned unchanged, even above the camera white.
    /// </summary>
    /// <param name="r">Camera red (stage 3).</param>
    /// <param name="g">Camera green.</param>
    /// <param name="b">Camera blue.</param>
    /// <param name="wr">Camera white, red (see <see cref="Stage3Renderer.ResolveCameraWhite"/>).</param>
    /// <param name="wg">Camera white, green.</param>
    /// <param name="wb">Camera white, blue.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Reconstruct(ref double r, ref double g, ref double b, double wr, double wg, double wb)
    {
        double tr = ClipWeight(r), tg = ClipWeight(g), tb = ClipWeight(b);
        if (tr == 0.0 && tg == 0.0 && tb == 0.0)
            return;

        double ur = r / wr, ug = g / wg, ub = b / wb;
        double qr = 1.0 - tr, qg = 1.0 - tg, qb = 1.0 - tb;
        double max = System.Math.Max(ur, System.Math.Max(ug, ub));
        double estimate = (qr * ur + qg * ug + qb * ub + MaxWeight * max) / (qr + qg + qb + MaxWeight);

        r = (ur + tr * (estimate - ur)) * wr;
        g = (ug + tg * (estimate - ug)) * wg;
        b = (ub + tb * (estimate - ub)) * wb;
    }

    /// <summary>
    /// Soft highlight shoulder on a linear RGB triple after exposure: the largest channel above <see cref="Knee"/> is
    /// compressed toward 1 (tanh), the others scale with it to keep the hue, and colours far above 1 fade to white.
    /// </summary>
    /// <param name="r">Red.</param>
    /// <param name="g">Green.</param>
    /// <param name="b">Blue.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Shoulder(ref double r, ref double g, ref double b)
    {
        double m = System.Math.Max(r, System.Math.Max(g, b));
        if (!(m > Knee))
            return;

        double s = Knee + (1.0 - Knee) * System.Math.Tanh((m - Knee) / (1.0 - Knee));
        double k = s / m;
        double w = System.Math.Clamp((m - 1.0) / 2.0, 0.0, 1.0);
        r = r * k + w * (s - r * k);
        g = g * k + w * (s - g * k);
        b = b * k + w * (s - b * k);
    }
}
