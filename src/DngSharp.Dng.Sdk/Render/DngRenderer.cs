using DngSharp.Dng.Sdk.Codecs;
using DngSharp.Dng.Sdk.Container;
using DngSharp.Dng.Sdk.Errors;
using DngSharp.Dng.Sdk.Imaging;
using DngSharp.Dng.Sdk.Imaging.Profile;
using DngSharp.Dng.Sdk.IO;
using DngSharp.Dng.Sdk.Metadata;
using DngSharp.Dng.Sdk.Pipeline;
using DngSharp.Dng.Sdk.Primitives;
using DngSharp.Dng.Sdk.Tiff;

namespace DngSharp.Dng.Sdk.Render;

/// <summary>
/// The decoded, cropped, opcode-processed Stage 3 image of one DNG, plus the
/// metadata needed to render it. Produced once by
/// <see cref="DngRenderer.Prepare"/> and reusable for any number of
/// <see cref="RenderSettings"/>.
/// </summary>
public sealed class PreparedNegative
{
    /// <summary>Cropped Stage 3 image (linear, camera-space planes).</summary>
    public required SimpleImage Stage3 { get; init; }

    /// <summary>Transparency mask aligned to <see cref="Stage3"/>, or null.</summary>
    public SimpleImage? Mask { get; init; }

    /// <summary>Camera profile embedded in the file, or null.</summary>
    public DngCameraProfile? Profile { get; init; }

    /// <summary>Shared color metadata (as-shot neutral, baseline exposure, …).</summary>
    public required DngShared Shared { get; init; }

    /// <summary>TIFF Orientation (1–8) from IFD 0; 1 when absent.</summary>
    public uint Orientation { get; init; } = 1;

    /// <summary>
    /// Set when the file has a transparency mask that could not be applied
    /// (for example a size mismatch). Null when the mask was used or absent.
    /// </summary>
    public string? MaskWarning { get; init; }

    /// <summary>
    /// True when the file is output-referred (ColorimetricReference is set). Native then
    /// uses no shadow ramp and an identity default tone curve.
    /// </summary>
    public bool OutputReferred { get; init; }
}

/// <summary>Per-render options. Does not affect <see cref="PreparedNegative"/>.</summary>
/// <param name="ColorSpace">Output primaries.</param>
/// <param name="ToneMapToSdr">Run the HDR→SDR tone map. False keeps linear HDR output.</param>
/// <param name="ProfileOverride">Replaces the embedded profile for this render only.</param>
public sealed record RenderSettings(
    OutputColorSpace ColorSpace = OutputColorSpace.Srgb,
    bool ToneMapToSdr = true,
    DngCameraProfile? ProfileOverride = null);

/// <summary>
/// The DNG → RGB render chain. <see cref="Prepare"/> does the slow decode,
/// opcode and crop work once; <see cref="RenderLinear"/> and
/// <see cref="RenderRgb8"/> are repeatable and can take a different profile
/// each time.
/// </summary>
public static class DngRenderer
{
    /// <summary>
    /// Decode Stage 1, run opcode lists 1–3, linearize, demosaic and crop.
    /// </summary>
    /// <param name="stream">Open DNG stream.</param>
    /// <param name="container">Parsed container for <paramref name="stream"/>.</param>
    /// <param name="registry">Codecs for compressed strips and tiles.</param>
    /// <param name="host">Optional host for threads and allocation.</param>
    /// <param name="onStep">Optional callback with a short label after each stage (for timing output).</param>
    /// <exception cref="DngException">The photometric interpretation or mosaic is not supported yet.</exception>
    public static PreparedNegative Prepare(
        DngStream stream,
        DngContainer container,
        CodecRegistry registry,
        DngHost? host = null,
        Action<string>? onStep = null)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(container);
        ArgumentNullException.ThrowIfNull(registry);
        host ??= new DngHost();

        // 1. Decode → Stage 1 (also reads linearization + mosaic from IFD).
        var result = StripReader.ReadStage1(stream, container, registry, host);
        onStep?.Invoke("read Stage 1");
        var photometric = result.Photometric;

        // OpcodeList1 runs on the raw, unlinearized Stage-1 image, per
        // dng_negative::ReadStage1Image.
        var stage1Image = OpcodeList1Applier.Apply(result.Stage1, result.OpcodeList1, host);
        onStep?.Invoke($"OpcodeList1 ({result.OpcodeList1?.Count ?? 0} opcodes)");

        // Transparency mask (if any), composited later. Native reads it alongside
        // the main image (dng_validate.cpp "Transparency mask read time").
        var maskImage = StripReader.ReadMaskImage(stream, container, registry, host);
        onStep?.Invoke("read transparency mask");

        if (!Stage3Builder.CanBuild(photometric, result.Mosaic))
            throw new DngException(DngError.NotYetImplemented,
                $"Render not yet supported for photometric={photometric}. "
                + "Supported today: LinearRaw, RGB, and Bayer CFA (bilinear demosaic). "
                + "Other CFA types require Milestone B follow-up.");

        // 2. Stage 2: linearize using IFD-read parameters.
        var stage2 = Stage2Builder.Build(stage1Image, result.Linearization, host);
        onStep?.Invoke("linearize Stage 2");

        // OpcodeList2 runs on the linearized Stage-2 image, per dng_negative::BuildStage2Image.
        stage2 = OpcodeList2Applier.Apply(stage2, result.OpcodeList2, host);
        onStep?.Invoke($"OpcodeList2 ({result.OpcodeList2?.Count ?? 0} opcodes)");

        // 3. Stage 3: passthrough for LinearRaw/RGB; bilinear demosaic for CFA.
        var stage3 = Stage3Builder.Build(stage2, photometric, result.Mosaic, host);
        onStep?.Invoke("demosaic Stage 3");

        if (stage3 is not SimpleImage simpleStage3)
            throw new DngException(DngError.Unknown, "Stage3 is not a SimpleImage — unexpected image type");

        // OpcodeList3 runs on the demosaiced Stage-3 image, per dng_negative::BuildStage3Image.
        simpleStage3 = OpcodeList3Applier.Apply(simpleStage3, result.OpcodeList3, host);
        onStep?.Invoke($"OpcodeList3 ({result.OpcodeList3?.Count ?? 0} opcodes)");

        // Crop to the "clean" rendered-image rect. DefaultCropArea is what
        // dng_render.cpp uses; fall back to ActiveArea when absent.
        var renderCrop = result.DefaultCropArea ?? result.ActiveArea;
        string? maskWarning = null;
        if (renderCrop is { } cropRect)
        {
            simpleStage3 = ImageCrop.Crop(simpleStage3, cropRect);

            // Keep the mask's pixel grid aligned with Stage 3. Only valid when the
            // mask shares the raw image's (uncropped) bounds; a differently-sized
            // mask would need native's ResizeTransparencyToMatchStage3, which is
            // not ported, so it is skipped rather than risking misalignment.
            if (maskImage is { } m)
            {
                if (m.Bounds.Equals(result.Stage1.Bounds))
                    maskImage = ImageCrop.Crop(m, cropRect);
                else
                {
                    maskImage = null;
                    maskWarning = $"transparency mask size {m.Bounds.W}x{m.Bounds.H} != "
                        + $"raw {result.Stage1.Bounds.W}x{result.Stage1.Bounds.H}: resize not supported, mask ignored";
                }
            }
        }

        // The bounds check must hold even when there is no crop rect: a
        // differently-sized mask would otherwise drive the opaque-rect crop
        // below in the wrong coordinate space.
        if (renderCrop is null && maskImage is { } unc && !unc.Bounds.Equals(result.Stage1.Bounds))
        {
            maskImage = null;
            maskWarning = $"transparency mask size {unc.Bounds.W}x{unc.Bounds.H} != "
                + $"raw {result.Stage1.Bounds.W}x{result.Stage1.Bounds.H}: resize not supported, mask ignored";
        }

        // Trim transparent fringe: keep the tightest rect that still contains
        // fully opaque mask pixels, and crop Stage 3 and the mask to it.
        if (maskImage is { } alignedMask)
        {
            var opaqueRect = TransparencyMaskCrop.FindFullyOpaqueRect(alignedMask);
            if (opaqueRect is { } box && !box.Equals(alignedMask.Bounds))
            {
                simpleStage3 = ImageCrop.Crop(simpleStage3, box);
                maskImage = ImageCrop.Crop(alignedMask, box);
            }
        }
        onStep?.Invoke("crop");

        return new PreparedNegative
        {
            Stage3 = simpleStage3,
            Mask = maskImage,
            Profile = result.CameraProfile,
            Shared = result.Shared,
            Orientation = ReadOrientation(container, stream),
            MaskWarning = maskWarning,
            OutputReferred = IsOutputReferred(container, stream),
        };
    }

    /// <summary>
    /// Color transform (camera → XYZ_D50 → output space), optional HueSatMap,
    /// exposure, tone curve and optional HDR→SDR tone map. Returns Float32
    /// linear RGB.
    /// </summary>
    public static SimpleImage RenderLinear(PreparedNegative n, RenderSettings s, DngHost? host = null)
    {
        ArgumentNullException.ThrowIfNull(n);
        ArgumentNullException.ThrowIfNull(s);

        var profile = s.ProfileOverride ?? n.Profile;

        var camToXyz = Stage3Renderer.ResolveCameraToXyzD50(profile, n.Shared);
        // Total baseline exposure: the shared value plus the profile offset
        // (native TotalBaselineExposure).
        double baselineExposure = n.Shared.BaselineExposure + (profile?.BaselineExposureOffset ?? 0.0);

        HueSatMap? hueSatMap = null;
        if (profile is { } p && p.Illuminants.Count > 0)
        {
            double asShotKelvin = Stage3Renderer.EstimateAsShotKelvin(n.Shared);
            hueSatMap = CameraColorMatrix.ResolveHueSatMap(p, asShotKelvin);
        }

        if (!s.ToneMapToSdr)
        {
            // HDR output: exposure scale and the profile tone curve only; values
            // above 1.0 are kept.
            var profileCurve = profile?.ToneCurve is { } htc
                ? (Func<double, double>)(x => HdrToneMapper.EvaluateCurve(x, htc))
                : null;
            return Stage3Renderer.Render(n.Stage3, camToXyz, baselineExposure,
                toneCurve: profileCurve, host: host, colorSpace: s.ColorSpace, hueSatMap: hueSatMap);
        }

        // SDR output, native dng_render order: exposure ramp (with shadow
        // recovery), negative-exposure darkening, then the tone curve. The tone
        // curve is the profile's ProfileToneCurve if present, otherwise Adobe's
        // default ACR3 curve (dng_tone_curve_acr3_default).
        bool supportOverrange = profile?.DynamicRange == ProfileDynamicRange.HighDynamicRange;
        double exposure = baselineExposure;   // user exposure is 0 in this render
        double white = 1.0 / System.Math.Pow(2.0, System.Math.Max(0.0, exposure));
        // fShadows = 5.0 scaled by ShadowScale (1.0) and Stage3Gain (1.0), in
        // units of 0.001 (native dng_render::Render). The black point is capped
        // below white.
        // DefaultBlackRender = None turns the shadow ramp off (native fShadows = 0).
        double shadows = n.OutputReferred || profile?.DefaultBlackRender == DefaultBlackRender.None ? 0.0 : 5.0;
        double black = System.Math.Min(shadows * 1.0 * 1.0 * 0.001, 0.99 * white);
        var ramp = new ExposureRamp(white, black, black, supportOverrange);
        var exposureTone = new ExposureTone(exposure);

        // Native: output-referred files start from an identity curve; a profile curve
        // overrides either default.
        Func<double, double> toneCurve = profile?.ToneCurve is { } tc
            ? (x => HdrToneMapper.EvaluateCurve(x, tc))
            : n.OutputReferred ? (x => x) : Acr3DefaultToneCurve.Evaluate;

        return Stage3Renderer.Render(
            n.Stage3,
            camToXyz,
            baselineExposure,
            toneCurve: toneCurve,
            host: host,
            colorSpace: s.ColorSpace,
            hueSatMap: hueSatMap,
            ramp: ramp,
            exposureTone: exposureTone,
            nativeSdrTone: true,
            lookTable: profile?.LookTable);
    }

    /// <summary>
    /// SDR 8-bit sRGB-gamma interleaved RGB (<c>w × h × 3</c>), with the
    /// transparency mask composited against white.
    /// </summary>
    public static byte[] RenderRgb8(PreparedNegative n, RenderSettings s, DngHost? host = null)
    {
        if (!s.ToneMapToSdr)
            throw new ArgumentException(
                "RenderRgb8 requires ToneMapToSdr = true; HDR linear output cannot be quantized to SDR without clipping. Use RenderLinear.",
                nameof(s));
        return Quantize8(RenderLinear(n, s, host), n.Mask, host);
    }

    /// <summary>
    /// Gamma-encode and quantize an already-rendered linear image to 8-bit sRGB
    /// interleaved RGB, compositing <paramref name="mask"/> against white.
    /// Use this to produce several outputs from one <see cref="RenderLinear"/>.
    /// </summary>
    public static byte[] Quantize8(SimpleImage linear, SimpleImage? mask, DngHost? host = null)
    {
        ArgumentNullException.ThrowIfNull(linear);
        int w = (int)linear.Bounds.W, h = (int)linear.Bounds.H;
        var rgb = new byte[w * h * 3];
        Stage3Renderer.GammaAndQuantize(linear, rgb, host);
        MaskCompositor.CompositeAgainstWhite(rgb, mask, w, h);
        return rgb;
    }

    private static bool IsOutputReferred(DngContainer container, DngStream stream)
    {
        if (container.TopLevelIfds.Count == 0) return false;
        var entry = container.TopLevelIfds[0].Find(DngTagCode.ColorimetricReference);
        return entry is not null && entry.GetScalarUInt(stream.BigEndian) != 0;
    }

    /// <summary>TIFF Orientation (1–8) from IFD 0, or 1 (normal) if absent.</summary>
    private static uint ReadOrientation(DngContainer container, DngStream stream)
    {
        if (container.TopLevelIfds.Count == 0) return 1;
        var entry = container.TopLevelIfds[0].Find(DngTagCode.Orientation);
        if (entry is null) return 1;
        uint v = entry.GetScalarUInt(stream.BigEndian);
        return v is >= 1 and <= 8 ? v : 1;
    }
}
