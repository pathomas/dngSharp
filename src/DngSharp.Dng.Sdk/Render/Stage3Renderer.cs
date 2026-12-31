using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using DngSharp.Dng.Sdk.Color;
using DngSharp.Dng.Sdk.Imaging;
using DngSharp.Dng.Sdk.Imaging.Profile;
using DngSharp.Dng.Sdk.Math;
using DngSharp.Dng.Sdk.Metadata;
using DngSharp.Dng.Sdk.Pipeline;
using DngSharp.Dng.Sdk.Pixels;
using DngSharp.Dng.Sdk.Primitives;
using DngSharp.Dng.Sdk.Tasks;

namespace DngSharp.Dng.Sdk.Render;

/// <summary>Output color space for the rendered image.</summary>
public enum OutputColorSpace
{
    Srgb = 1,
    AdobeRgb = 2,
    ProPhotoRgb = 3,
    DisplayP3 = 4,
    Rec2020 = 5,
}

/// <summary>
/// Stage 3 → linear RGB color transform. Mirrors the per-pixel color
/// pipeline in <c>dng_render.cpp</c>.
///
/// <para>Input: a Stage-3 <see cref="DngImage"/> with <see cref="PixelType.Float32"/>
/// values in camera space (three interleaved planes). Values are in the range
/// [0, 1] for SDR; may exceed 1.0 for HDR profiles before tone mapping.</para>
///
/// <para>Output: a <see cref="SimpleImage"/> with <see cref="PixelType.Float32"/>
/// in a selectable <b>linear RGB output space</b> (sRGB by default). The caller
/// must apply gamma encoding and clamp/quantize for display output (see
/// <see cref="SrgbGamma"/> and <see cref="GammaAndQuantize"/>).</para>
///
/// <para>Pipeline steps:
/// <list type="number">
///   <item><b>Camera → XYZ_D50.</b> Multiply each RGB camera-space triple by
///         the <c>cameraToXyzD50</c> 3×3 forward matrix.</item>
///   <item><b>Baseline exposure.</b> Scale by <c>2^baselineExposure</c>.</item>
///   <item><b>Optional tone curve.</b> Apply per-channel 1-D lookup (monotone
///         function). If the <c>toneCurve</c> argument is null, skip.</item>
///   <item><b>XYZ_D50 → linear output RGB.</b> Bradford D50→D65 CAT is applied
///         for D65 output spaces; ProPhoto remains in D50.</item>
/// </list>
/// </para>
///
/// <para>This class deliberately omits: <c>LookTable</c>/<c>RGBTables</c>,
/// <c>ProfileGainTableMap2</c>, and the HDR encode/decode brackets around
/// HueSatMap value-channel lookups. <c>ProfileHueSatMapData</c> (HSV
/// hue/saturation/value correction) IS implemented — see <see cref="HueSatMap"/>
/// and the <c>hueSatMap</c> parameter of <see cref="Render"/>. Those
/// remaining gaps land as follow-up work in the color-pipeline hardening
/// task.</para>
/// </summary>
public static class Stage3Renderer
{
    // ── Standard color-science constants ──────────────────────────────────────

    /// <summary>
    /// XYZ_D65 → linear-sRGB (IEC 61966-2-1 / Rec.709 primaries, D65 white).
    /// </summary>
    public static readonly DngMatrix XyzD65ToLinearSrgb = DngMatrix.Matrix3x3(
         3.2404542, -1.5371385, -0.4985314,
        -0.9692660,  1.8760108,  0.0415560,
         0.0556434, -0.2040259,  1.0572252);

    /// <summary>
    /// XYZ_D65 → linear Adobe RGB (1998) (D65 white).
    /// </summary>
    public static readonly DngMatrix XyzD65ToLinearAdobeRgb = DngMatrix.Matrix3x3(
         2.0413690, -0.5649464, -0.3446944,
        -0.9692660,  1.8760108,  0.0415560,
         0.0134474, -0.1183897,  1.0154096);

    /// <summary>
    /// XYZ_D50 → linear ProPhoto RGB / ROMM RGB (D50 white).
    /// </summary>
    public static readonly DngMatrix XyzD50ToLinearProPhoto = DngMatrix.Matrix3x3(
         1.3459433, -0.2556080, -0.0511118,
        -0.5445989,  1.5081673,  0.0205351,
         0.0000000,  0.0000000,  1.2118128);

    /// <summary>
    /// XYZ_D65 → linear Display P3 (D65 white).
    /// </summary>
    public static readonly DngMatrix XyzD65ToLinearDisplayP3 = DngMatrix.Matrix3x3(
         2.4934969, -0.9313836, -0.4027107,
        -0.8294890,  1.7626641,  0.0236247,
         0.0358458, -0.0761724,  0.9568845);

    /// <summary>
    /// XYZ_D65 → linear Rec.2020 / BT.2020 (D65 white).
    /// </summary>
    public static readonly DngMatrix XyzD65ToLinearRec2020 = DngMatrix.Matrix3x3(
         1.7166511, -0.3556708, -0.2533662,
        -0.6666843,  1.6164812,  0.0157685,
         0.0176399, -0.0427706,  0.9421031);

    /// <summary>
    /// Bradford CAT D50 → D65. Pre-computed once since it's a constant.
    /// </summary>
    public static readonly DngMatrix D50ToD65Cat = Bradford.MakeAdaptationMatrix(XyCoord.D50, XyCoord.D65);

    /// <summary>
    /// Combined matrix: Camera-space → XYZ_D50 → (D50→D65 Bradford) → linear sRGB.
    /// Multiplied lazily given a specific <c>cameraToXyzD50</c>.
    /// </summary>
    public static DngMatrix CameraToLinearSrgb(DngMatrix cameraToXyzD50) =>
        XyzD65ToLinearSrgb * D50ToD65Cat * cameraToXyzD50;

    /// <summary>
    /// Combined matrix: Camera-space → XYZ_D50 → selected output RGB space.
    /// </summary>
    public static DngMatrix CameraToOutputSpace(DngMatrix cameraToXyzD50, OutputColorSpace cs)
    {
        ArgumentNullException.ThrowIfNull(cameraToXyzD50);

        return cs switch
        {
            OutputColorSpace.Srgb => XyzD65ToLinearSrgb * D50ToD65Cat * cameraToXyzD50,
            OutputColorSpace.AdobeRgb => XyzD65ToLinearAdobeRgb * D50ToD65Cat * cameraToXyzD50,
            OutputColorSpace.ProPhotoRgb => XyzD50ToLinearProPhoto * cameraToXyzD50,
            OutputColorSpace.DisplayP3 => XyzD65ToLinearDisplayP3 * D50ToD65Cat * cameraToXyzD50,
            OutputColorSpace.Rec2020 => XyzD65ToLinearRec2020 * D50ToD65Cat * cameraToXyzD50,
            _ => XyzD65ToLinearSrgb * D50ToD65Cat * cameraToXyzD50,
        };
    }

    /// <summary>
    /// Fixed matrix: linear ProPhoto RGB (D50) → selected output RGB space.
    /// Independent of the camera; the inverse of <see cref="XyzD50ToLinearProPhoto"/>
    /// composed with the same D50→D65 CAT + primaries used by
    /// <see cref="CameraToOutputSpace"/>.
    /// </summary>
    public static DngMatrix ProPhotoToOutputSpace(OutputColorSpace cs)
    {
        var proPhotoToXyzD50 = DngMatrix.Invert(XyzD50ToLinearProPhoto);
        return cs switch
        {
            OutputColorSpace.Srgb => XyzD65ToLinearSrgb * D50ToD65Cat * proPhotoToXyzD50,
            OutputColorSpace.AdobeRgb => XyzD65ToLinearAdobeRgb * D50ToD65Cat * proPhotoToXyzD50,
            OutputColorSpace.ProPhotoRgb => DngMatrix.Identity3x3(),
            OutputColorSpace.DisplayP3 => XyzD65ToLinearDisplayP3 * D50ToD65Cat * proPhotoToXyzD50,
            OutputColorSpace.Rec2020 => XyzD65ToLinearRec2020 * D50ToD65Cat * proPhotoToXyzD50,
            _ => XyzD65ToLinearSrgb * D50ToD65Cat * proPhotoToXyzD50,
        };
    }

    /// <summary>
    /// The temperature to blend a profile's HueSatMap at: the temperature of the white the render uses
    /// (<see cref="ResolveWhiteXy(DngCameraProfile?, DngShared)"/>), as native blends at <c>spec->WhiteXY ()</c> (dng_render.cpp,
    /// HueSatMapForWhite). Falls back to <see cref="EstimateAsShotKelvin"/> when the profile has no colour matrix.
    /// </summary>
    public static double ResolveHueSatKelvin(DngCameraProfile? profile, DngShared shared) =>
        ResolveHueSatKelvin(profile, shared, whiteXy: null);

    /// <summary>
    /// As <see cref="ResolveHueSatKelvin(DngCameraProfile?, DngShared)"/>, for a render with the white
    /// <paramref name="whiteXy"/> (<see cref="RenderSettings.WhiteXy"/>). Null or an invalid white is the file's own;
    /// without a colour matrix it is ignored.
    /// </summary>
    public static double ResolveHueSatKelvin(DngCameraProfile? profile, DngShared shared, XyCoord? whiteXy) =>
        ResolveWhiteXy(profile, shared, whiteXy) is { } white
            ? Color.Cct.CctRobertson.XyToTemperatureTint(white).Kelvin
            : EstimateAsShotKelvin(shared);

    /// <summary>
    /// A coarse as-shot temperature from shared metadata alone: AsShotWhiteXY converted directly, 6500 K for
    /// AsShotNeutral (no profile is available here to solve it), or 6500 K when neither is present. It is not
    /// the white the render uses; for a HueSatMap use <see cref="ResolveHueSatKelvin(DngCameraProfile?, DngShared)"/>.
    /// </summary>
    public static double EstimateAsShotKelvin(DngShared shared)
    {
        ArgumentNullException.ThrowIfNull(shared);
        var negative = new DngNegative(new DngHost()) { Shared = shared };
        return negative.EstimateAsShotKelvin() ?? 6500.0;
    }

    /// <summary>
    /// Resolve the active camera→XYZ_D50 matrix from an embedded profile and file-level shared metadata.
    ///
    /// <para>Native <c>dng_color_spec</c> with a forward matrix:
    /// <c>cameraToPCS = FM × inv(diag(refCameraWhite)) × inv(AB × CC)</c>, where
    /// <c>refCameraWhite = inv(AB × CC) × cameraWhite</c> and
    /// <c>cameraWhite = ColorMatrix(white) × XYZ(white)</c>, normalised by its largest entry and pinned to [0.001, 1].
    /// The white point is solved from <see cref="DngShared.AsShotNeutral"/> (native <c>NeutralToXY</c>),
    /// else taken from <see cref="DngShared.AsShotWhiteXy"/>.</para>
    ///
    /// <para>With no white tag the white point is D55, as native uses (dng_render.cpp). Profiles without a
    /// forward matrix use the ColorMatrix-only camera-to-PCS (native's <c>fPCStoCamera</c> branch).</para>
    /// </summary>
    public static DngMatrix ResolveCameraToXyzD50(DngCameraProfile? profile, DngShared shared) =>
        ResolveCameraToXyzD50(profile, shared, whiteXy: null);

    /// <summary>
    /// As <see cref="ResolveCameraToXyzD50(DngCameraProfile?, DngShared)"/>, for a render with the white
    /// <paramref name="whiteXy"/> (<see cref="RenderSettings.WhiteXy"/>). Null or an invalid white is the file's own;
    /// without a colour matrix it is ignored.
    /// </summary>
    public static DngMatrix ResolveCameraToXyzD50(DngCameraProfile? profile, DngShared shared, XyCoord? whiteXy)
    {
        ArgumentNullException.ThrowIfNull(shared);

        if (profile is null || profile.Illuminants.All(i => i.ColorMatrix is null))
            return DngMatrix.Identity3x3();

        var white = SelectCameraWhite(profile, shared, whiteXy);

        var fi = CameraWhitePoint.FindXyzToCamera(profile, shared, white);
        if (fi.ForwardMatrix is null)
            return CameraWhitePoint.CameraToPcsFromColorMatrix(fi.ColorMatrix, white);

        var cw = CameraWhiteFor(fi, white);

        var abcc = CameraWhitePoint.AnalogBalanceMatrix(shared) * (fi.CameraCalibration ?? DngMatrix.Identity3x3());
        var individualToReference = DngMatrix.Invert(abcc);
        var refCameraWhite = individualToReference * cw;

        return fi.ForwardMatrix * DngMatrix.Invert(refCameraWhite.AsDiagonal()) * individualToReference;
    }

    /// <summary>
    /// Camera white at the white point (native <c>fCameraWhite</c>): <c>ColorMatrix(white) × XYZ(white)</c>,
    /// normalised to max 1 and pinned to [0.001, 1].
    /// </summary>
    private static DngVector CameraWhiteFor(CameraWhitePoint.Interpolated fi, XyCoord white)
    {
        var cameraWhite = fi.ColorMatrix * white.ToXyz();
        double maxWhite = cameraWhite.MaxEntry();
        var cw = new DngVector(3);
        for (int i = 0; i < 3; i++)
            cw[i] = System.Math.Clamp(cameraWhite[i] / maxWhite, 0.001, 1.0);
        return cw;
    }

    /// <summary>
    /// The camera white the renderer clips camera values to (native <c>fCameraWhite</c>). Identity (1,1,1)
    /// when there is no colour matrix to derive it from.
    /// </summary>
    public static DngVector ResolveCameraWhite(DngCameraProfile? profile, DngShared shared) =>
        ResolveCameraWhite(profile, shared, whiteXy: null);

    /// <summary>
    /// As <see cref="ResolveCameraWhite(DngCameraProfile?, DngShared)"/>, for a render with the white
    /// <paramref name="whiteXy"/> (<see cref="RenderSettings.WhiteXy"/>). Null or an invalid white is the file's own;
    /// without a colour matrix it is ignored.
    /// </summary>
    public static DngVector ResolveCameraWhite(DngCameraProfile? profile, DngShared shared, XyCoord? whiteXy)
    {
        ArgumentNullException.ThrowIfNull(shared);
        if (profile is null || profile.Illuminants.All(i => i.ColorMatrix is null))
            return DngVector.Of(1.0, 1.0, 1.0);
        var white = SelectCameraWhite(profile, shared, whiteXy);
        return CameraWhiteFor(CameraWhitePoint.FindXyzToCamera(profile, shared, white), white);
    }

    /// <summary>
    /// The white point the render uses (native <c>dng_color_spec::WhiteXY</c> as dng_render.cpp sets it): the
    /// as-shot neutral solved to a chromaticity with AnalogBalance and CameraCalibration included, else
    /// AsShotWhiteXY, else D55. Null when the profile has no colour matrix to solve with.
    /// </summary>
    public static XyCoord? ResolveWhiteXy(DngCameraProfile? profile, DngShared shared) =>
        ResolveWhiteXy(profile, shared, whiteXy: null);

    /// <summary>
    /// As <see cref="ResolveWhiteXy(DngCameraProfile?, DngShared)"/>, for a render with the white
    /// <paramref name="whiteXy"/> (<see cref="RenderSettings.WhiteXy"/>): that white when it is valid, else the file's
    /// own. Null when the profile has no colour matrix, whatever <paramref name="whiteXy"/> is.
    /// </summary>
    public static XyCoord? ResolveWhiteXy(DngCameraProfile? profile, DngShared shared, XyCoord? whiteXy)
    {
        ArgumentNullException.ThrowIfNull(shared);
        if (profile is null || profile.Illuminants.All(i => i.ColorMatrix is null)) return null;
        return SelectCameraWhite(profile, shared, whiteXy);
    }

    /// <summary>
    /// The white point native uses (dng_render.cpp): the render's own white (<c>dng_render::SetWhiteXY</c>) when valid,
    /// else the neutral solved to a chromaticity, else AsShotWhiteXY, else D55.
    /// </summary>
    private static XyCoord SelectCameraWhite(DngCameraProfile profile, DngShared shared, XyCoord? whiteXy)
    {
        if (whiteXy is { IsValid: true } own)
            return own;
        if (shared.AsShotNeutral is { } neutral && neutral.Count == 3 && neutral.MaxEntry() > 0.0)
            return CameraWhitePoint.NeutralToXy(profile, shared, neutral);
        if (shared.AsShotWhiteXy is { } xy && xy.IsValid)
            return xy;
        return XyCoord.D55;
    }

    // ── Rendering ──────────────────────────────────────────────────────────────

    /// <summary>
    /// Transform a Stage-3 camera-space image to a linear output RGB space.
    /// </summary>
    /// <param name="stage3">Stage-3 Float32 camera-space image.</param>
    /// <param name="cameraToXyzD50">Camera→XYZ_D50 forward matrix (3×3).</param>
    /// <param name="baselineExposure">Baseline exposure in stops (0.0 = no change).
    /// Applied as <c>scale = 2^baselineExposure</c> after matrix multiply.</param>
    /// <param name="toneCurve">Optional 1-D tone curve applied in XYZ_D50 space
    /// (per-channel or single-channel; null = identity).</param>
    /// <param name="host">Optional host for tile size and cancellation.</param>
    /// <param name="colorSpace">Output color space. Defaults to sRGB.</param>
    /// <param name="hueSatMap">Optional per-camera HSV hue/saturation/value
    /// correction table (<c>ProfileHueSatMapData</c>), already interpolated
    /// for the as-shot CCT via <see cref="CameraColorMatrix.ResolveHueSatMap"/>.
    /// Applied in linear ProPhoto-RGB reference space, before exposure and
    /// tone curve — matching native pipeline ordering. Forces the scalar
    /// (non-SIMD) path when present.</param>
    /// <param name="ramp">Optional exposure ramp (native <c>dng_function_exposure_ramp</c>). When set it replaces the plain <paramref name="baselineExposure"/> scale.</param>
    /// <param name="exposureTone">Optional negative-exposure darkening applied before <paramref name="toneCurve"/> (native <c>dng_function_exposure_tone</c>).</param>
    /// <param name="lookTable">Optional look table (ProfileLookTable), applied on the native path after exposure and before the tone curve.</param>
    /// <param name="gainMap">Optional profile gain table map, applied on the native path after HSV and before exposure.</param>
    /// <param name="gainArea">Uncropped Stage 3 bounds the map is positioned over (defaults to this image's bounds).</param>
    /// <param name="gainOffsetX">Offset from this image's columns to the uncropped column (crop origin plus bounds).</param>
    /// <param name="gainOffsetY">Offset from this image's rows to the uncropped row.</param>
    /// <param name="rgbTables">Masked RGB tables (RGBTables entries, background and named), applied after the tone curve on the native path.</param>
    /// <param name="creativeLookTable">Optional creative look table (<see cref="CreativeLook"/>), applied right after <paramref name="lookTable"/>.</param>
    /// <param name="cameraWhite">Per-channel camera white: camera values are clipped to it before the camera-to-ProPhoto matrix (native). Null means no clip.</param>
    /// <param name="recoverHighlights">Not native: rebuild saturated channels instead of the camera-white clip, and a soft shoulder after exposure (<see cref="HighlightRecovery"/>). SDR native order only: ignored for HDR (overrange) and the legacy order.</param>
    /// <param name="overrange">HDR profile: keep values above 1 and apply the overrange encode/decode brackets (native supportOverrange). Implies the native order.</param>
    /// <param name="nativeSdrTone">True for SDR output in native order: the ramp replaces the plain scale and the tone curve runs on ProPhoto with the hue-preserving rule.</param>
    /// <returns>Float32 three-plane linear RGB image in the selected output space (unbounded range; caller clips).</returns>
    public static SimpleImage Render(
        DngImage stage3,
        DngMatrix cameraToXyzD50,
        double baselineExposure = 0.0,
        Func<double, double>? toneCurve = null,
        DngHost? host = null,
        OutputColorSpace colorSpace = OutputColorSpace.Srgb,
        HueSatMap? hueSatMap = null,
        ExposureRamp? ramp = null,
        ExposureTone? exposureTone = null,
        bool nativeSdrTone = false,
        HueSatMap? lookTable = null,
        bool overrange = false,
        GainTableMap? gainMap = null,
        DngRect? gainArea = null,
        int gainOffsetX = 0,
        int gainOffsetY = 0,
        MaskedRgbTablesApplier? rgbTables = null,
        DngVector? cameraWhite = null,
        HueSatMap? creativeLookTable = null,
        bool recoverHighlights = false)
    {
        ArgumentNullException.ThrowIfNull(stage3);
        ArgumentNullException.ThrowIfNull(cameraToXyzD50);

        double exposureScale = System.Math.Pow(2.0, baselineExposure);
        var output = new SimpleImage(stage3.Bounds, 3, PixelType.Float32);

        // Native SDR order (dng_render.cpp): the exposure ramp replaces the plain
        // scale, then the tone curve runs on the ProPhoto triple with the
        // hue-preserving max/min/mid rule (DoBaselineRGBTone). The legacy order
        // (HDR, and direct callers that do not opt in) applies the curve per
        // channel after the output matrix, exactly as before.
        bool native = nativeSdrTone || overrange;
        Func<double, double>? exposureFunc = null;
        Func<double, double>? toneChain = toneCurve;
        if (native)
        {
            exposureFunc = ramp is null ? null : ramp.Evaluate;
            if (exposureTone is not null)
            {
                var inner = toneCurve;
                toneChain = x =>
                {
                    double y = System.Math.Clamp(exposureTone.Evaluate(x), 0.0, 1.0);
                    return inner is null ? y : inner(y);
                };
            }
        }

        if (hueSatMap is null && !native)
        {
            var combined = CameraToOutputSpace(cameraToXyzD50, colorSpace);
            var task = new RenderTask(stage3, output, combined, exposureScale, toneCurve,
                                      host?.MaxTileEdgePixels ?? 256);
            AreaTaskRunner.Run(task, stage3.Bounds, host);
        }
        else
        {
            // Split camera→output into camera→ProPhotoRGB and a fixed
            // ProPhotoRGB→output matrix, so the HueSatMap and tone run in ProPhoto.
            var cameraToProPhoto = CameraToOutputSpace(cameraToXyzD50, OutputColorSpace.ProPhotoRgb);
            var proPhotoToOutput = ProPhotoToOutputSpace(colorSpace);
            var task = new HueSatMapRenderTask(stage3, output, cameraToProPhoto, proPhotoToOutput,
                                                hueSatMap, exposureScale, exposureFunc, toneChain,
                                                native, lookTable, creativeLookTable, overrange,
                                                gainMap, gainArea ?? stage3.Bounds, gainOffsetX, gainOffsetY,
                                                System.Math.Pow(2.0, baselineExposure), rgbTables,
                                                cameraWhite ?? DngVector.Of(1.0, 1.0, 1.0), recoverHighlights && native && !overrange, host?.MaxTileEdgePixels ?? 256);
            AreaTaskRunner.Run(task, stage3.Bounds, host);
        }

        return output;
    }

    /// <summary>
    /// Hue-preserving tone curve on an RGB triple, as native
    /// <c>RefBaselineRGBTone</c> (dng_reference.cpp): the curve is applied to the
    /// max and min channels, and the middle channel is interpolated between them
    /// by its position. Inputs are pinned to 0..1 first (SDR only).
    /// </summary>
    public static void RgbTone(ref double r, ref double g, ref double b, Func<double, double> curve)
    {
        r = Pin01(r);
        g = Pin01(g);
        b = Pin01(b);

        double mx = System.Math.Max(r, System.Math.Max(g, b));
        double mn = System.Math.Min(r, System.Math.Min(g, b));
        if (mx <= mn)
        {
            double c = curve(mx);
            r = g = b = c;
            return;
        }

        double tmx = curve(mx);
        double tmn = curve(mn);
        r = Map(r);
        g = Map(g);
        b = Map(b);

        double Map(double x) => x == mx ? tmx : x == mn ? tmn : tmn + (tmx - tmn) * (x - mn) / (mx - mn);
        static double Pin01(double x) => double.IsNaN(x) ? 0.0 : System.Math.Clamp(x, 0.0, 1.0);
    }

    // ── sRGB gamma & quantize helpers ──────────────────────────────────────────

    /// <summary>
    /// Apply the sRGB piecewise gamma transfer function to a linear value.
    /// Input range: [0, 1]; output range: [0, 1].
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double SrgbGamma(double linear)
    {
        if (linear <= 0.0031308)
            return 12.92 * linear;
        return 1.055 * System.Math.Pow(linear, 1.0 / 2.4) - 0.055;
    }

    /// <summary>Inverse of <see cref="SrgbGamma"/>: an sRGB-encoded value back to linear.</summary>
    public static double SrgbLinear(double encoded) =>
        encoded <= 0.04045 ? encoded / 12.92 : System.Math.Pow((encoded + 0.055) / 1.055, 2.4);

    /// <summary>
    /// Clamp, apply sRGB gamma, and quantize a float pixel buffer to a UInt8
    /// interleaved byte buffer suitable for JPEG / WebP encoding.
    ///
    /// <para>The input buffer is modified in-place (float values are consumed
    /// and the same backing array is reused via a typed span). The returned
    /// <see cref="Span{T}"/> is a view of <paramref name="dest"/>.</para>
    /// </summary>
    /// <param name="src">Float32 linear-sRGB SimpleImage.</param>
    /// <param name="dest">Pre-allocated byte buffer (must be width×height×3 bytes).</param>
    /// <param name="host">Optional host for cancellation and thread count.</param>
    /// <param name="linearOutput">True writes linear light clipped to 0..1 (HDR output) instead of sRGB.</param>
    /// <returns>Span over <paramref name="dest"/> filled with gamma-encoded UInt8 pixels.</returns>
    public static Span<byte> GammaAndQuantize(SimpleImage src, byte[] dest, DngHost? host = null, bool linearOutput = false)
    {
        ArgumentNullException.ThrowIfNull(src);
        ArgumentNullException.ThrowIfNull(dest);

        int total = (int)(src.Bounds.W * src.Bounds.H) * 3;
        if (dest.Length < total)
            throw new ArgumentException($"dest too small: need {total}, got {dest.Length}");

        var srcTile = src.GetTile(src.Bounds);
        int w = (int)src.Bounds.W;
        int h = (int)src.Bounds.H;
        uint planes = src.Planes;
        if (planes != 3)
            throw new ArgumentException($"GammaAndQuantize expects 3 planes, got {planes}");

        // Source storage is planar; output is interleaved RGB bytes. Walk one
        // row per iteration: for each plane read the contiguous (or strided)
        // float row and scatter to dest[(row*w+col)*3+plane]. Same per-sample
        // math as before, so output bytes are identical.
        ParallelWork.For(0, h, host?.Sniffer, host?.MaxThreads, r =>
        {
            var srcBytes = srcTile.AsByteSpan();
            int colStep = (int)srcTile.ColStep;
            int destRow = r * w * 3;
            for (uint p = 0; p < planes; p++)
            {
                int off = (int)(srcTile.OffsetBytes(src.Bounds.T + r, src.Bounds.L, p) / 4);
                var floats = MemoryMarshal.Cast<byte, float>(srcBytes);
                int d = destRow + (int)p;
                for (int c = 0; c < w; c++, d += 3)
                {
                    double v = System.Math.Clamp((double)floats[off + c * colStep], 0.0, 1.0);
                    double g = linearOutput ? v : SrgbGamma(v);
                    dest[d] = (byte)(g * 255.0 + 0.5);
                }
            }
        });
        return dest.AsSpan(0, total);
    }

    // ── Private task ───────────────────────────────────────────────────────────

    private sealed class RenderTask(
        DngImage src,
        SimpleImage dst,
        DngMatrix combined,    // camera → linear output RGB (3×3)
        double exposureScale,
        Func<double, double>? toneCurve,
        int tileEdge) : IAreaTask
    {
        public DngPoint MaxTileSize(DngPoint imageSize) => new(tileEdge, tileEdge);

        public void Process(int threadIndex, DngRect tile)
        {
            var srcTile = src.GetTile(tile);
            var dstTile = dst.GetTile(tile);
            var srcBytes = srcTile.Memory.Span;
            var dstBytes = dstTile.Memory.Span;

            int count = (int)(tile.R - tile.L);

            // Fast path: no tone curve, and both tiles are planar (ColStep==1)
            // so each plane's row is one contiguous float span — feed R/G/B
            // rows straight into <see cref="Vector{Single}"/> MADs with no
            // de-interleave buffers. Falls back to the scalar per-pixel loop
            // (below) when a tone curve is present (non-vectorizable delegate
            // per sample) or a buffer isn't planar.
            if (toneCurve is null && Vector.IsHardwareAccelerated
                && srcTile.HasContiguousRows && dstTile.HasContiguousRows)
            {
                float m00 = (float)combined[0, 0], m01 = (float)combined[0, 1], m02 = (float)combined[0, 2];
                float m10 = (float)combined[1, 0], m11 = (float)combined[1, 1], m12 = (float)combined[1, 2];
                float m20 = (float)combined[2, 0], m21 = (float)combined[2, 1], m22 = (float)combined[2, 2];
                float expF = (float)exposureScale;

                var srcF = MemoryMarshal.Cast<byte, float>(srcBytes);
                var dstF = MemoryMarshal.Cast<byte, float>(dstBytes);

                for (int row = tile.T; row < tile.B; row++)
                {
                    int sr = (int)(srcTile.OffsetBytes(row, tile.L, 0) / 4);
                    int sg = (int)(srcTile.OffsetBytes(row, tile.L, 1) / 4);
                    int sb = (int)(srcTile.OffsetBytes(row, tile.L, 2) / 4);
                    int dr = (int)(dstTile.OffsetBytes(row, tile.L, 0) / 4);
                    int dg = (int)(dstTile.OffsetBytes(row, tile.L, 1) / 4);
                    int db = (int)(dstTile.OffsetBytes(row, tile.L, 2) / 4);
                    ProcessRowSimd(
                        srcF.Slice(sr, count), srcF.Slice(sg, count), srcF.Slice(sb, count),
                        dstF.Slice(dr, count), dstF.Slice(dg, count), dstF.Slice(db, count),
                        m00, m01, m02, m10, m11, m12, m20, m21, m22, expF);
                }

                return;
            }

            // Hoist matrix cells out of the pixel loop (the indexer is a
            // bounds-checked call per access).
            double c00 = combined[0, 0], c01 = combined[0, 1], c02 = combined[0, 2];
            double c10 = combined[1, 0], c11 = combined[1, 1], c12 = combined[1, 2];
            double c20 = combined[2, 0], c21 = combined[2, 1], c22 = combined[2, 2];

            // Planar scalar path: walk each row as six contiguous float spans
            // (three in, three out) instead of computing six byte offsets per
            // pixel. Same arithmetic as the general path below.
            if (srcTile.HasContiguousRows && dstTile.HasContiguousRows)
            {
                var srcF = MemoryMarshal.Cast<byte, float>(srcBytes);
                var dstF = MemoryMarshal.Cast<byte, float>(dstBytes);

                for (int row = tile.T; row < tile.B; row++)
                {
                    var rIn = srcF.Slice((int)(srcTile.OffsetBytes(row, tile.L, 0) / 4), count);
                    var gIn = srcF.Slice((int)(srcTile.OffsetBytes(row, tile.L, 1) / 4), count);
                    var bIn = srcF.Slice((int)(srcTile.OffsetBytes(row, tile.L, 2) / 4), count);
                    var rOut = dstF.Slice((int)(dstTile.OffsetBytes(row, tile.L, 0) / 4), count);
                    var gOut = dstF.Slice((int)(dstTile.OffsetBytes(row, tile.L, 1) / 4), count);
                    var bOut = dstF.Slice((int)(dstTile.OffsetBytes(row, tile.L, 2) / 4), count);

                    for (int k = 0; k < count; k++)
                    {
                        double r = rIn[k], g = gIn[k], b = bIn[k];
                        double or = (c00 * r + c01 * g + c02 * b) * exposureScale;
                        double og = (c10 * r + c11 * g + c12 * b) * exposureScale;
                        double ob = (c20 * r + c21 * g + c22 * b) * exposureScale;
                        if (toneCurve is not null)
                        {
                            or = toneCurve(or);
                            og = toneCurve(og);
                            ob = toneCurve(ob);
                        }
                        rOut[k] = (float)or;
                        gOut[k] = (float)og;
                        bOut[k] = (float)ob;
                    }
                }

                return;
            }

            for (int row = tile.T; row < tile.B; row++)
            {
                for (int col = tile.L; col < tile.R; col++)
                {
                    // Read 3-channel camera-space pixel.
                    long off0 = srcTile.OffsetBytes(row, col, 0);
                    long off1 = srcTile.OffsetBytes(row, col, 1);
                    long off2 = srcTile.OffsetBytes(row, col, 2);

                    double r = BinaryPrimitives.ReadSingleLittleEndian(srcBytes.Slice((int)off0, 4));
                    double g = BinaryPrimitives.ReadSingleLittleEndian(srcBytes.Slice((int)off1, 4));
                    double b = BinaryPrimitives.ReadSingleLittleEndian(srcBytes.Slice((int)off2, 4));

                    // Matrix multiply: camera → linear output RGB.
                    double or = c00 * r + c01 * g + c02 * b;
                    double og = c10 * r + c11 * g + c12 * b;
                    double ob = c20 * r + c21 * g + c22 * b;

                    // Baseline exposure.
                    or *= exposureScale;
                    og *= exposureScale;
                    ob *= exposureScale;

                    // Optional tone curve (applies in XYZ_D50 space proxy — simplified).
                    if (toneCurve is not null)
                    {
                        or = toneCurve(or);
                        og = toneCurve(og);
                        ob = toneCurve(ob);
                    }

                    // Write Float32 output.
                    long doff0 = dstTile.OffsetBytes(row, col, 0);
                    long doff1 = dstTile.OffsetBytes(row, col, 1);
                    long doff2 = dstTile.OffsetBytes(row, col, 2);
                    BinaryPrimitives.WriteSingleLittleEndian(dstBytes.Slice((int)doff0, 4), (float)or);
                    BinaryPrimitives.WriteSingleLittleEndian(dstBytes.Slice((int)doff1, 4), (float)og);
                    BinaryPrimitives.WriteSingleLittleEndian(dstBytes.Slice((int)doff2, 4), (float)ob);
                }
            }
        }

        /// <summary>
        /// Vectorized 3×3 matrix multiply + exposure scale over one planar row:
        /// three contiguous input planes → three contiguous output planes.
        /// Arithmetic order matches the scalar path's float evaluation
        /// (<c>(r·m0 + g·m1 + b·m2)·exp</c>) so results are bit-identical to
        /// the previous interleaved implementation.
        /// </summary>
        private static void ProcessRowSimd(
            ReadOnlySpan<float> rIn, ReadOnlySpan<float> gIn, ReadOnlySpan<float> bIn,
            Span<float> rOut, Span<float> gOut, Span<float> bOut,
            float m00, float m01, float m02,
            float m10, float m11, float m12,
            float m20, float m21, float m22,
            float expScale)
        {
            int count = rIn.Length;
            int vw = Vector<float>.Count;

            int k = 0;
            for (; k + vw <= count; k += vw)
            {
                var rv = new Vector<float>(rIn.Slice(k, vw));
                var gv = new Vector<float>(gIn.Slice(k, vw));
                var bv = new Vector<float>(bIn.Slice(k, vw));

                ((rv * m00 + gv * m01 + bv * m02) * expScale).CopyTo(rOut.Slice(k, vw));
                ((rv * m10 + gv * m11 + bv * m12) * expScale).CopyTo(gOut.Slice(k, vw));
                ((rv * m20 + gv * m21 + bv * m22) * expScale).CopyTo(bOut.Slice(k, vw));
            }
            for (; k < count; k++)
            {
                float r = rIn[k], g = gIn[k], b = bIn[k];
                rOut[k] = (r * m00 + g * m01 + b * m02) * expScale;
                gOut[k] = (r * m10 + g * m11 + b * m12) * expScale;
                bOut[k] = (r * m20 + g * m21 + b * m22) * expScale;
            }
        }
    }

    /// <summary>
    /// Scalar render path used when a <see cref="HueSatMap"/> is present:
    /// camera → ProPhotoRGB (apply HSV table) → exposure → tone curve →
    /// output space. See <see cref="Render"/> remarks for pipeline ordering.
    /// </summary>
    private sealed class HueSatMapRenderTask(
        DngImage src,
        SimpleImage dst,
        DngMatrix cameraToProPhoto,
        DngMatrix proPhotoToOutput,
        HueSatMap? hueSatMap,
        double exposureScale,
        Func<double, double>? exposureFunc,
        Func<double, double>? toneCurve,
        bool toneInProPhoto,
        HueSatMap? lookTable,
        HueSatMap? creativeLookTable,
        bool overrange,
        GainTableMap? gainMap,
        DngRect gainArea,
        int gainOffsetX,
        int gainOffsetY,
        double gainExposure,
        MaskedRgbTablesApplier? rgbTables,
        DngVector cameraWhite,
        bool recoverHighlights,
        int tileEdge) : IAreaTask
    {
        public DngPoint MaxTileSize(DngPoint imageSize) => new(tileEdge, tileEdge);

        // Native clips each camera channel to its camera white before the camera-to-ProPhoto matrix.
        private readonly double _clipR = cameraWhite[0], _clipG = cameraWhite[1], _clipB = cameraWhite[2];

        public void Process(int threadIndex, DngRect tile)
        {
            var srcTile = src.GetTile(tile);
            var dstTile = dst.GetTile(tile);
            var srcBytes = srcTile.Memory.Span;
            var dstBytes = dstTile.Memory.Span;
            int count = (int)(tile.R - tile.L);

            // Planar fast path — see RenderTask: six contiguous row spans
            // instead of six byte offsets per pixel.
            if (srcTile.HasContiguousRows && dstTile.HasContiguousRows)
            {
                var srcF = MemoryMarshal.Cast<byte, float>(srcBytes);
                var dstF = MemoryMarshal.Cast<byte, float>(dstBytes);

                for (int row = tile.T; row < tile.B; row++)
                {
                    var rIn = srcF.Slice((int)(srcTile.OffsetBytes(row, tile.L, 0) / 4), count);
                    var gIn = srcF.Slice((int)(srcTile.OffsetBytes(row, tile.L, 1) / 4), count);
                    var bIn = srcF.Slice((int)(srcTile.OffsetBytes(row, tile.L, 2) / 4), count);
                    var rOut = dstF.Slice((int)(dstTile.OffsetBytes(row, tile.L, 0) / 4), count);
                    var gOut = dstF.Slice((int)(dstTile.OffsetBytes(row, tile.L, 1) / 4), count);
                    var bOut = dstF.Slice((int)(dstTile.OffsetBytes(row, tile.L, 2) / 4), count);

                    for (int k = 0; k < count; k++)
                    {
                        Transform(rIn[k], gIn[k], bIn[k], tile.L + k + gainOffsetX, row + gainOffsetY, out double or, out double og, out double ob);
                        rOut[k] = (float)or;
                        gOut[k] = (float)og;
                        bOut[k] = (float)ob;
                    }
                }

                return;
            }

            for (int row = tile.T; row < tile.B; row++)
            {
                for (int col = tile.L; col < tile.R; col++)
                {
                    long off0 = srcTile.OffsetBytes(row, col, 0);
                    long off1 = srcTile.OffsetBytes(row, col, 1);
                    long off2 = srcTile.OffsetBytes(row, col, 2);

                    double cr = BinaryPrimitives.ReadSingleLittleEndian(srcBytes.Slice((int)off0, 4));
                    double cg = BinaryPrimitives.ReadSingleLittleEndian(srcBytes.Slice((int)off1, 4));
                    double cb = BinaryPrimitives.ReadSingleLittleEndian(srcBytes.Slice((int)off2, 4));

                    Transform(cr, cg, cb, col + gainOffsetX, row + gainOffsetY, out double or, out double og, out double ob);

                    long doff0 = dstTile.OffsetBytes(row, col, 0);
                    long doff1 = dstTile.OffsetBytes(row, col, 1);
                    long doff2 = dstTile.OffsetBytes(row, col, 2);
                    BinaryPrimitives.WriteSingleLittleEndian(dstBytes.Slice((int)doff0, 4), (float)or);
                    BinaryPrimitives.WriteSingleLittleEndian(dstBytes.Slice((int)doff1, 4), (float)og);
                    BinaryPrimitives.WriteSingleLittleEndian(dstBytes.Slice((int)doff2, 4), (float)ob);
                }
            }
        }

        // Matrix cells hoisted once per task; the DngMatrix indexer is a
        // bounds-checked call that would otherwise run 18× per pixel.
        private readonly double _a00 = cameraToProPhoto[0, 0], _a01 = cameraToProPhoto[0, 1], _a02 = cameraToProPhoto[0, 2];
        private readonly double _a10 = cameraToProPhoto[1, 0], _a11 = cameraToProPhoto[1, 1], _a12 = cameraToProPhoto[1, 2];
        private readonly double _a20 = cameraToProPhoto[2, 0], _a21 = cameraToProPhoto[2, 1], _a22 = cameraToProPhoto[2, 2];
        private readonly double _b00 = proPhotoToOutput[0, 0], _b01 = proPhotoToOutput[0, 1], _b02 = proPhotoToOutput[0, 2];
        private readonly double _b10 = proPhotoToOutput[1, 0], _b11 = proPhotoToOutput[1, 1], _b12 = proPhotoToOutput[1, 2];
        private readonly double _b20 = proPhotoToOutput[2, 0], _b21 = proPhotoToOutput[2, 1], _b22 = proPhotoToOutput[2, 2];

        /// <summary>
        /// One camera-space pixel → output space: camera → linear ProPhoto RGB
        /// (reference space) → HSV hue/sat/value correction (spec 6.3.7) →
        /// output space → baseline exposure → optional tone curve.
        /// </summary>
        private static double PinUnit(double x) => double.IsNaN(x) ? 0.0 : System.Math.Clamp(x, 0.0, 1.0);

        private static double PinPositive(double x) => double.IsNaN(x) ? 0.0 : System.Math.Max(x, 0.0);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void Transform(double cr, double cg, double cb, int px, int py, out double or, out double og, out double ob)
        {
            // Native RefBaselineABCtoRGB: clip to camera white, convert, then pin ProPhoto to [0, 1].
            double pr, pg, pb;
            if (recoverHighlights)
            {
                // Not native: rebuild saturated channels and keep the rest, then pin only below.
                HighlightRecovery.Reconstruct(ref cr, ref cg, ref cb, _clipR, _clipG, _clipB);
                pr = PinPositive(_a00 * cr + _a01 * cg + _a02 * cb);
                pg = PinPositive(_a10 * cr + _a11 * cg + _a12 * cb);
                pb = PinPositive(_a20 * cr + _a21 * cg + _a22 * cb);
            }
            else
            {
                cr = System.Math.Min(cr, _clipR);
                cg = System.Math.Min(cg, _clipG);
                cb = System.Math.Min(cb, _clipB);
                pr = PinUnit(_a00 * cr + _a01 * cg + _a02 * cb);
                pg = PinUnit(_a10 * cr + _a11 * cg + _a12 * cb);
                pb = PinUnit(_a20 * cr + _a21 * cg + _a22 * cb);
            }

            hueSatMap?.Apply(ref pr, ref pg, ref pb, overrange);

            // Gain table map: after HSV, before exposure (native order). Native-path only.
            if (toneInProPhoto && gainMap is not null)
                GainTableMapApplier.Apply(ref pr, ref pg, ref pb, px, py, gainArea, gainExposure, gainMap, overrange || recoverHighlights);

            if (toneInProPhoto)
            {
                // Native order: exposure (ramp or scale), then the hue-preserving tone
                // on ProPhoto, then the output matrix (dng_render.cpp).
                if (exposureFunc is not null)
                {
                    pr = exposureFunc(pr);
                    pg = exposureFunc(pg);
                    pb = exposureFunc(pb);
                }
                else
                {
                    pr *= exposureScale;
                    pg *= exposureScale;
                    pb *= exposureScale;
                }

                // Recovered highlights: a soft shoulder instead of the ramp's clip at 1 (not native).
                if (recoverHighlights && !overrange)
                    HighlightRecovery.Shoulder(ref pr, ref pg, ref pb);

                // Look table after exposure and before the tone curve (dng_render.cpp).
                lookTable?.Apply(ref pr, ref pg, ref pb, overrange);
                // A creative look's table (render option, not native) right after the profile's.
                creativeLookTable?.Apply(ref pr, ref pg, ref pb, overrange);

                if (toneCurve is not null)
                {
                    if (overrange)
                    {
                        // Native DoBaselineRGBToneOverrange: pin, encode, tone in the encoded domain, decode.
                        double er = HdrEncoding.Encode(System.Math.Max(pr, 0.0));
                        double eg = HdrEncoding.Encode(System.Math.Max(pg, 0.0));
                        double eb = HdrEncoding.Encode(System.Math.Max(pb, 0.0));
                        Stage3Renderer.RgbTone(ref er, ref eg, ref eb, toneCurve);
                        pr = HdrEncoding.Decode(er);
                        pg = HdrEncoding.Decode(eg);
                        pb = HdrEncoding.Decode(eb);
                    }
                    else
                    {
                        Stage3Renderer.RgbTone(ref pr, ref pg, ref pb, toneCurve);
                    }
                }

                // Background RGB table: after the tone curve, before the output matrix (dng_render.cpp).
                rgbTables?.Apply(ref pr, ref pg, ref pb, py, px, overrange);

                or = _b00 * pr + _b01 * pg + _b02 * pb;
                og = _b10 * pr + _b11 * pg + _b12 * pb;
                ob = _b20 * pr + _b21 * pg + _b22 * pb;
            }
            else
            {
                // Legacy order (HDR and direct callers): output matrix, scale, then the
                // curve per channel in output space.
                or = _b00 * pr + _b01 * pg + _b02 * pb;
                og = _b10 * pr + _b11 * pg + _b12 * pb;
                ob = _b20 * pr + _b21 * pg + _b22 * pb;

                or *= exposureScale;
                og *= exposureScale;
                ob *= exposureScale;

                if (toneCurve is not null)
                {
                    or = toneCurve(or);
                    og = toneCurve(og);
                    ob = toneCurve(ob);
                }
            }
        }
    }
}
