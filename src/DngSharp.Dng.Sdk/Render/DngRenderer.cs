using DngSharp.Dng.Sdk.Codecs;
using DngSharp.Dng.Sdk.Color;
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

    /// <summary>Uncropped Stage 3 bounds: the frame the gain table map is positioned over.</summary>
    public DngRect UncroppedBounds { get; init; }

    /// <summary>Offset of <see cref="Stage3"/>'s origin within <see cref="UncroppedBounds"/> (column).</summary>
    public int CropOffsetX { get; init; }

    /// <summary>Offset of <see cref="Stage3"/>'s origin within <see cref="UncroppedBounds"/> (row).</summary>
    public int CropOffsetY { get; init; }

    /// <summary>Stage 3 origin (sensor coordinates) inside the gain frame. The gain map sits at this plus the crop offset.</summary>
    public int Stage3OriginX { get; init; }

    /// <summary>Stage 3 origin (sensor coordinates) inside the gain frame, row.</summary>
    public int Stage3OriginY { get; init; }

    /// <summary>
    /// Semantic masks of the file, as read (file order, full-size mask images). Resampling to the render
    /// area happens in the masked RGB-table applier, not here.
    /// </summary>
    public IReadOnlyList<SemanticMask> SemanticMasks { get; init; } = [];

    /// <summary>Set when the file's semantic masks could not be read. The render goes on without them.</summary>
    public string? SemanticMaskWarning { get; init; }

    /// <summary>
    /// Lightroom's develop exposure (<c>crs:Exposure2012</c>, in stops) from the file's XMP, or null. Native ignores it;
    /// a caller can pass it as <see cref="RenderSettings.Exposure"/>.
    /// </summary>
    public double? XmpExposure2012 { get; init; }

    /// <summary>The file's XMP packet (IFD 0), or empty. Used to build a <see cref="CreativeLook"/>.</summary>
    public ReadOnlyMemory<byte> Xmp { get; init; }

    /// <summary>
    /// A copy of this negative with a different Stage 3 image; everything else is shared. Used by the compare
    /// tool to apply white-balance gains without re-reading the file.
    /// </summary>
    public PreparedNegative WithStage3(SimpleImage stage3) => new()
    {
        Stage3 = stage3,
        Mask = Mask,
        Profile = Profile,
        Shared = Shared,
        Orientation = Orientation,
        MaskWarning = MaskWarning,
        OutputReferred = OutputReferred,
        UncroppedBounds = UncroppedBounds,
        CropOffsetX = CropOffsetX,
        CropOffsetY = CropOffsetY,
        Stage3OriginX = Stage3OriginX,
        Stage3OriginY = Stage3OriginY,
        SemanticMasks = SemanticMasks,
        SemanticMaskWarning = SemanticMaskWarning,
        XmpExposure2012 = XmpExposure2012,
        Xmp = Xmp,
    };
}

/// <summary>Per-render options. Does not affect <see cref="PreparedNegative"/>.</summary>
/// <param name="ColorSpace">Output primaries.</param>
/// <param name="ToneMapToSdr">Intent flag for the caller. RenderRgb8 requires true. RenderLinear values do not depend on it.</param>
/// <param name="ProfileOverride">Replaces the embedded profile for this render only.</param>
/// <param name="Exposure">
/// Render exposure in stops (native <c>dng_render::SetExposure</c>), added to the total baseline exposure for the
/// exposure ramp and the negative-exposure tone. 0 is native dng_validate's render.
/// </param>
/// <param name="LinearNegativeExposure">
/// Not native: a negative total exposure darkens linearly (the ramp's white moves to 2^-exposure; no negative-exposure
/// tone), instead of native's tone, which keeps white at white. Values are still clipped at the camera white first
/// unless <paramref name="RecoverHighlights"/> is also set. False is native's render.
/// </param>
/// <param name="RecoverHighlights">
/// Not native: instead of clipping camera values at the camera white, keep every channel that is not saturated in the
/// file, rebuild saturated ones from the others, and roll highlights off softly after exposure
/// (<see cref="HighlightRecovery"/>). The shoulder also darkens unclipped values above 0.8 slightly. SDR only: ignored for
/// HDR profiles. False is native's render.
/// </param>
/// <param name="Look">A Lightroom creative look to apply (not native; see <see cref="CreativeLook"/>). Null is native's render.</param>
public sealed record RenderSettings(
    OutputColorSpace ColorSpace = OutputColorSpace.Srgb,
    bool ToneMapToSdr = true,
    DngCameraProfile? ProfileOverride = null,
    double Exposure = 0.0,
    CreativeLook? Look = null,
    bool LinearNegativeExposure = false,
    bool RecoverHighlights = false)
{
    /// <summary>
    /// The white to render with (native <c>dng_render::SetWhiteXY</c>), instead of the file's AsShotNeutral or
    /// AsShotWhiteXY: the matrices, the HueSatMap blend and the camera white all follow it. Null, or a white that is not
    /// <see cref="XyCoord.IsValid"/>, is the file's own white. Ignored without a profile that has a colour matrix. For a
    /// temperature and tint use <see cref="DngTemperature.GetXy"/>. Do not combine it with
    /// <see cref="ProfileEdits.ApplyGains"/>, which scales Stage 3 for the file's own white.
    /// </summary>
    /// <remarks>A property, not a constructor parameter, so code compiled against the constructor keeps working.</remarks>
    public XyCoord? WhiteXy { get; init; }
}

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

        // OpcodeList3 runs on the ActiveArea of the demosaiced Stage-3 image. Native's warp frame is
        // the ActiveArea: the tile grid and centre come from it (trace of dng_filter_warp on sample 03,
        // 2026-12-18). Cropping first matches native stage 3 exactly; DefaultCrop follows below.
        // ImageCrop re-bases the result to (0,0), so the crops below are taken relative to this origin.
        DngRect? warpOrigin = null;
        if (result.ActiveArea is { } warpFrame && !warpFrame.Equals(simpleStage3.Bounds))
        {
            simpleStage3 = ImageCrop.Crop(simpleStage3, warpFrame);
            warpOrigin = warpFrame;
        }
        simpleStage3 = OpcodeList3Applier.Apply(simpleStage3, result.OpcodeList3, host);
        onStep?.Invoke($"OpcodeList3 ({result.OpcodeList3?.Count ?? 0} opcodes)");

        // Crop to the "clean" rendered-image rect. DefaultCropArea is what
        // dng_render.cpp uses; fall back to ActiveArea when absent.
        var renderCropAbs = result.DefaultCropArea ?? result.ActiveArea;
        // Stage 3 is now relative to the ActiveArea origin when the warp crop ran; move the crop with it.
        var renderCrop = renderCropAbs is { } abs && warpOrigin is { } wo
            ? new DngRect(abs.T - wo.T, abs.L - wo.L, abs.B - wo.T, abs.R - wo.L)
            : renderCropAbs;
        // Native positions the gain map over the ActiveArea frame, not the full sensor.
        var uncropped = result.ActiveArea ?? simpleStage3.Bounds;
        // Absolute origin of stage 3 in raw coordinates. After the warp crop the bounds are re-based
        // to (0,0), so the origin is the ActiveArea origin instead.
        int stage3OriginX = (int)(warpOrigin?.L ?? simpleStage3.Bounds.L);
        int stage3OriginY = (int)(warpOrigin?.T ?? simpleStage3.Bounds.T);
        int cropOffsetX = 0, cropOffsetY = 0;
        string? maskWarning = null;
        if (renderCrop is { } cropRect)
        {
            cropOffsetX += (int)(cropRect.L - simpleStage3.Bounds.L);
            cropOffsetY += (int)(cropRect.T - simpleStage3.Bounds.T);
            simpleStage3 = ImageCrop.Crop(simpleStage3, cropRect);

            // Keep the mask's pixel grid aligned with Stage 3. Only valid when the
            // mask shares the raw image's (uncropped) bounds; a differently-sized
            // mask would need native's ResizeTransparencyToMatchStage3, which is
            // not ported, so it is skipped rather than risking misalignment.
            if (maskImage is { } m)
            {
                if (m.Bounds.Equals(result.Stage1.Bounds))
                    maskImage = ImageCrop.Crop(m, renderCropAbs!.Value);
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

        // No further trim: native renders the full DefaultCropArea (dng_render.cpp srcBounds), and the
        // mask is composited over it, not used to shrink the image.
        onStep?.Invoke("crop");

        // Semantic masks are optional data for the RGB-table step. A file whose masks cannot be read
        // still renders, as it did before masks were read; the reason is kept in SemanticMaskWarning.
        IReadOnlyList<SemanticMask> semanticMasks = [];
        string? semanticMaskWarning = null;
        try
        {
            semanticMasks = SemanticMaskReader.ReadAll(stream, container, registry, host);
            // Native resamples every mask to the Stage 3 bounds before rendering
            // (ResizeSemanticMasksToMatchStage3, called by dng_validate after BuildStage3). Stage 3 is the ActiveArea,
            // which is the uncropped grid the RGB-table step reads masks on.
            semanticMasks = SemanticMaskResampler.ResizeToStage3(semanticMasks, new DngRect(0, 0, (int)uncropped.H, (int)uncropped.W));
        }
        catch (DngException ex)
        {
            semanticMaskWarning = $"semantic masks not read: {ex.Message}";
        }

        return new PreparedNegative
        {
            Stage3 = simpleStage3,
            Mask = maskImage,
            Profile = WithLegacyGainMap(result.CameraProfile, container, stream),
            Shared = result.Shared,
            Orientation = ReadOrientation(container, stream),
            MaskWarning = maskWarning,
            OutputReferred = IsOutputReferred(container, stream),
            UncroppedBounds = uncropped,
            CropOffsetX = cropOffsetX,
            CropOffsetY = cropOffsetY,
            Stage3OriginX = stage3OriginX,
            Stage3OriginY = stage3OriginY,
            SemanticMasks = semanticMasks,
            SemanticMaskWarning = semanticMaskWarning,
            XmpExposure2012 = ReadXmpExposure2012(container, stream),
            Xmp = ReadXmpPacket(container, stream),
        };
    }

    /// <summary>
    /// Color transform (camera → XYZ_D50 → output space), optional HueSatMap,
    /// exposure, tone curve and optional HDR→SDR tone map. Returns Float32
    /// linear RGB.
    /// </summary>
    /// <summary>
    /// The per-render inputs for <paramref name="n"/> under <paramref name="s"/>: camera
    /// matrix, exposure, ramp, tone curve and tables. Shared by every backend.
    /// </summary>
    public static RenderInputs BuildInputs(PreparedNegative n, RenderSettings s)
    {
        ArgumentNullException.ThrowIfNull(n);
        ArgumentNullException.ThrowIfNull(s);

        var profile = s.ProfileOverride ?? n.Profile;
        var camToXyz = Stage3Renderer.ResolveCameraToXyzD50(profile, n.Shared, s.WhiteXy);

        // Total baseline exposure: the shared value plus the profile offset (native TotalBaselineExposure).
        double baselineExposure = n.Shared.BaselineExposure + (profile?.BaselineExposureOffset ?? 0.0);

        HueSatMap? hueSatMap = null;
        if (profile is { } p && p.Illuminants.Count > 0)
        {
            // Native blends the HueSatMap at the temperature of the render's white (HueSatMapForWhite with
            // spec->WhiteXY (), dng_render.cpp), not at a separately estimated as-shot temperature.
            hueSatMap = CameraColorMatrix.ResolveHueSatMap(p, Stage3Renderer.ResolveHueSatKelvin(p, n.Shared, s.WhiteXy), Stage3Renderer.ResolveWhiteXy(p, n.Shared, s.WhiteXy));
        }

        // Native supportOverrange: an HDR profile keeps values above 1 through the ramp and tone.
        bool overrange = profile?.DynamicRange == ProfileDynamicRange.HighDynamicRange;

        // Native exposure ramp with shadow recovery, then negative-exposure darkening.
        // Native: exposure = fParams.Exposure () + fBaselineExposure. The gain-map weight keeps the baseline alone.
        double exposure = s.Exposure + baselineExposure;
        // Opt-in linear negative exposure: the white point moves instead of the white-preserving negative-exposure tone.
        bool linearNegative = s.LinearNegativeExposure && exposure < 0.0;
        double white = 1.0 / System.Math.Pow(2.0, linearNegative ? exposure : System.Math.Max(0.0, exposure));
        // Output-referred files and DefaultBlackRender = None use no shadow ramp (native fShadows = 0).
        // Otherwise fShadows = 5.0, scaled by the file's ShadowScale, in units of 0.001. Native also multiplies by
        // Stage3Gain (2^BaselineExposure) because it applies that gain before the ramp; our raw-domain ramp carries the
        // same gain in its white point, so the raw-domain black point has no Stage3Gain factor.
        double shadows = n.OutputReferred || profile?.DefaultBlackRender == DefaultBlackRender.None ? 0.0 : 5.0;
        double black = System.Math.Min(shadows * n.Shared.ShadowScale * 0.001, 0.99 * white);
        // Recovered highlights pass the ramp above 1 and are rolled off by the shoulder instead.
        var ramp = new ExposureRamp(white, black, black, overrange || s.RecoverHighlights);
        var exposureTone = new ExposureTone(linearNegative ? 0.0 : exposure);

        // Tone curve: the profile curve if present; otherwise ACR3 (or identity for output-referred files).
        (double Input, double Output)[] curvePoints;
        Func<double, double> toneCurve;
        if (profile?.ToneCurve is { } tc)
        {
            curvePoints = tc;
            toneCurve = x => HdrToneMapper.EvaluateCurve(x, tc);
        }
        else if (n.OutputReferred)
        {
            curvePoints = [(0.0, 0.0), (1.0, 1.0)];
            toneCurve = x => x;
        }
        else
        {
            // ACR3 sampled at its 1025 native nodes; piecewise-linear lookup reproduces it.
            curvePoints = new (double Input, double Output)[1025];
            for (int i = 0; i < curvePoints.Length; i++)
            {
                double x = i / 1024.0;
                curvePoints[i] = (x, Acr3DefaultToneCurve.Evaluate(x));
            }
            toneCurve = Acr3DefaultToneCurve.Evaluate;
        }

        // A creative look's curve after the base tone (render option, not native). The HDR overrange tone runs in an
        // encoded domain, so the look's curve is left out there.
        if (s.Look?.ToneCurve is not null && !overrange)
        {
            toneCurve = s.Look.ComposeTone(toneCurve);
            curvePoints = new (double Input, double Output)[4097];
            for (int i = 0; i < curvePoints.Length; i++)
            {
                double x = i / 4096.0;
                curvePoints[i] = (x, toneCurve(x));
            }
        }

        // Native: the selected profile's own gain map, else the negative's (IFD 0 or Raw IFD), even with a ProfileOverride.
        var gainMap = EffectiveGainMap(n, s);
        return new RenderInputs(camToXyz, baselineExposure, hueSatMap, ramp, exposureTone,
            curvePoints, toneCurve, profile?.LookTable, overrange, n.OutputReferred,
            gainMap, n.UncroppedBounds, n.CropOffsetX + n.Stage3OriginX, n.CropOffsetY + n.Stage3OriginY,
            MaskedTables(profile, n),
            Stage3Renderer.ResolveCameraWhite(profile, n.Shared, s.WhiteXy),
            s.Look?.Table,
            s.RecoverHighlights);
    }

    /// <summary>
    /// The SDR/HDR linear render: <see cref="BuildInputs"/> then the native-order
    /// pixel pipeline (ramp, exposure tone, tone curve, look table, HSV).
    /// </summary>
    public static SimpleImage RenderLinear(PreparedNegative n, RenderSettings s, DngHost? host = null)
    {
        var inp = BuildInputs(n, s);
        return Stage3Renderer.Render(
            n.Stage3,
            inp.CameraToXyzD50,
            inp.BaselineExposure,
            toneCurve: inp.ToneCurve,
            host: host,
            colorSpace: s.ColorSpace,
            hueSatMap: inp.HueSatMap,
            ramp: inp.Ramp,
            exposureTone: inp.ExposureTone,
            nativeSdrTone: true,
            lookTable: inp.LookTable,
            overrange: inp.Overrange,
            gainMap: inp.GainMap,
            gainArea: inp.GainArea,
            gainOffsetX: inp.GainOffsetX,
            gainOffsetY: inp.GainOffsetY,
            rgbTables: inp.RgbTables,
            cameraWhite: inp.CameraWhite,
            creativeLookTable: inp.CreativeLookTable,
            recoverHighlights: inp.RecoverHighlights);
    }

    /// <summary>
    /// Whether the render's output space is linear: an HDR profile renders to linear light, as native
    /// does (dng_render.cpp substitutes a linear space for HDR profiles). SDR profiles are sRGB.
    /// </summary>
    public static bool IsHdrOutput(PreparedNegative n, RenderSettings s) =>
        (s.ProfileOverride ?? n.Profile)?.DynamicRange == ProfileDynamicRange.HighDynamicRange;

    /// <summary>
    /// 8-bit interleaved RGB with the transparency mask composited against white. SDR output is
    /// sRGB-gamma encoded; an HDR profile gives linear light clipped to 0..1, matching native.
    /// </summary>
    public static byte[] RenderRgb8(PreparedNegative n, RenderSettings s, DngHost? host = null)
    {
        if (!s.ToneMapToSdr)
            throw new ArgumentException(
                "RenderRgb8 requires ToneMapToSdr = true; HDR linear output cannot be quantized to SDR without clipping. Use RenderLinear.",
                nameof(s));
        return Quantize8(RenderLinear(n, s, host), n.Mask, host, IsHdrOutput(n, s));
    }

    /// <summary>
    /// 16-bit sRGB interleaved RGB (<c>w × h × 3</c>), transparency mask composited against
    /// white. Requires <see cref="RenderSettings.ToneMapToSdr"/> = true.
    /// </summary>
    public static ushort[] RenderRgb16(PreparedNegative n, RenderSettings s, DngHost? host = null)
    {
        if (!s.ToneMapToSdr)
            throw new ArgumentException("RenderRgb16 requires ToneMapToSdr = true.", nameof(s));
        var linear = RenderLinear(n, s, host);
        int w = (int)linear.Bounds.W, h = (int)linear.Bounds.H;
        var rgb = global::DngSharp.Dng.Sdk.Render.Quantize16.Gamma(linear, IsHdrOutput(n, s), host);
        MaskCompositor.CompositeAgainstWhite16(rgb, n.Mask, w, h);
        return rgb;
    }

    /// <summary>
    /// 16-bit quantisation of an already-rendered linear image, with the mask composited
    /// against white. Use this to produce several outputs from one <see cref="RenderLinear"/>.
    /// </summary>
    public static ushort[] Quantize16(SimpleImage linear, SimpleImage? mask, DngHost? host = null, bool linearOutput = false)
    {
        ArgumentNullException.ThrowIfNull(linear);
        int w = (int)linear.Bounds.W, h = (int)linear.Bounds.H;
        var rgb = global::DngSharp.Dng.Sdk.Render.Quantize16.Gamma(linear, linearOutput, host);
        MaskCompositor.CompositeAgainstWhite16(rgb, mask, w, h);
        return rgb;
    }

    /// <summary>
    /// Gamma-encode and quantize an already-rendered linear image to 8-bit sRGB
    /// interleaved RGB, compositing <paramref name="mask"/> against white.
    /// Use this to produce several outputs from one <see cref="RenderLinear"/>.
    /// </summary>
    public static byte[] Quantize8(SimpleImage linear, SimpleImage? mask, DngHost? host = null, bool linearOutput = false)
    {
        ArgumentNullException.ThrowIfNull(linear);
        int w = (int)linear.Bounds.W, h = (int)linear.Bounds.H;
        var rgb = new byte[w * h * 3];
        Stage3Renderer.GammaAndQuantize(linear, rgb, host, linearOutput);
        MaskCompositor.CompositeAgainstWhite(rgb, mask, w, h);
        return rgb;
    }

    private static bool IsOutputReferred(DngContainer container, DngStream stream)
    {
        if (container.TopLevelIfds.Count == 0) return false;
        var entry = container.TopLevelIfds[0].Find(DngTagCode.ColorimetricReference);
        return entry is not null && entry.GetScalarUInt(stream.BigEndian) != 0;
    }

    /// <summary>
    /// The profile's masked RGB tables applied to the render, or null when there are none to apply.
    /// The masks are taken to cover the uncropped frame (the ActiveArea). Stage 3 pixels arrive in absolute
    /// uncropped coordinates, so the offsets move them to the frame's origin. The mask origin is not used.
    /// </summary>
    private static MaskedRgbTablesApplier? MaskedTables(DngCameraProfile? profile, PreparedNegative n)
    {
        if (profile?.RgbTables is not { } tables) return null;
        var frame = n.UncroppedBounds;
        var grid = new DngRect(0, 0, (int)frame.H, (int)frame.W);
        var applier = new MaskedRgbTablesApplier(tables, n.SemanticMasks, grid, rowOffset: -frame.T, colOffset: -frame.L);
        return applier.IsNop ? null : applier;
    }

    /// <summary>
    /// Adds the legacy ProfileGainTableMap (tag 0xCD2D, found in an image IFD) to the profile.
    /// It has the lowest precedence, so an IFD 0 map set by the reader wins. A file with only
    /// the legacy map gets an empty profile to carry it. A malformed map is skipped.
    /// </summary>
    /// <summary>
    /// The gain table map a render uses: the selected profile's own map, else the negative's
    /// (IFD 0 or Raw IFD) map. Native falls back this way even when a ProfileOverride is given.
    /// </summary>
    public static GainTableMap? EffectiveGainMap(PreparedNegative n, RenderSettings s)
    {
        var profile = s.ProfileOverride ?? n.Profile;
        if (profile?.GainMap is { } own) return own;
        if (s.ProfileOverride is not null
            && n.Profile?.GainTableSource is GainTableSource.Ifd0 or GainTableSource.RawIfdLegacy)
            return n.Profile?.GainMap;
        return null;
    }

    private static DngCameraProfile? WithLegacyGainMap(DngCameraProfile? profile, DngContainer container, DngStream stream)
    {
        var entry = FindTag(container.TopLevelIfds, DngTagCode.ProfileGainTableMap);
        if (entry is null) return profile;
        try
        {
            var bytes = CameraProfileReader.ReadTagBytes(stream, entry).ToArray();
            var map = GainTableMap.Parse(bytes, version2: false, bigEndian: stream.BigEndian);
            profile ??= new DngCameraProfile();
            profile.SetGainMap(GainTableSource.RawIfdLegacy, map);
        }
        catch (DngException)
        {
        }
        return profile;
    }

    private static TiffIfdEntry? FindTag(IEnumerable<TiffIfd> ifds, DngTagCode tag)
    {
        foreach (var ifd in ifds)
        {
            if (ifd.Find(tag) is { } found) return found;
            if (FindTag(ifd.SubIfds, tag) is { } nested) return nested;
        }
        return null;
    }

    /// <summary>
    /// TIFF Orientation (1–8), as native resolves it: IFD 0's Orientation when it holds 1–8 (dng_negative.cpp sets the
    /// base orientation only then), else the embedded XMP <c>tiff:Orientation</c> when it holds 1–8
    /// (<c>dng_xmp::SyncOrientation</c> with xmpIsMaster false, <c>dng_xmp::HasOrientation</c>), else 1 (normal).
    /// </summary>
    private static uint ReadOrientation(DngContainer container, DngStream stream)
    {
        if (container.TopLevelIfds.Count == 0) return 1;
        var ifd0 = container.TopLevelIfds[0];
        if (ifd0.Find(DngTagCode.Orientation) is { } entry && entry.GetScalarUInt(stream.BigEndian) is var v and >= 1 and <= 8)
            return v;
        if (ifd0.Find(DngTagCode.XMP) is { } xmp
            && XmpOrientation(Imaging.Profile.CameraProfileReader.ReadTagBytes(stream, xmp).Span) is { } fromXmp)
            return fromXmp;
        return 1;
    }

    private static ReadOnlyMemory<byte> ReadXmpPacket(DngContainer container, DngStream stream) =>
        container.TopLevelIfds.Count > 0 && container.TopLevelIfds[0].Find(DngTagCode.XMP) is { } xmp
            ? Imaging.Profile.CameraProfileReader.ReadTagBytes(stream, xmp)
            : ReadOnlyMemory<byte>.Empty;

    private static double? ReadXmpExposure2012(DngContainer container, DngStream stream)
    {
        if (container.TopLevelIfds.Count == 0) return null;
        return container.TopLevelIfds[0].Find(DngTagCode.XMP) is { } xmp
            ? XmpExposure2012(Imaging.Profile.CameraProfileReader.ReadTagBytes(stream, xmp).Span)
            : null;
    }

    internal const string XmpCrsNamespace = "http://ns.adobe.com/camera-raw-settings/1.0/";

    /// <summary>
    /// Lightroom's <c>crs:Exposure2012</c> (stops) from an XMP packet, or null when absent, unreadable or the packet does
    /// not parse. Read like <see cref="XmpOrientation"/>: a top-level property, by namespace.
    /// </summary>
    public static double? XmpExposure2012(ReadOnlySpan<byte> packet)
    {
        var value = XmpTopLevelProperty(packet, XmpCrsNamespace, "Exposure2012")?.Trim();
        return double.TryParse(value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var ev)
            && double.IsFinite(ev) ? ev : null;
    }

    private const string XmpTiffNamespace = "http://ns.adobe.com/tiff/1.0/";
    private const string RdfNamespace = "http://www.w3.org/1999/02/22-rdf-syntax-ns#";

    /// <summary>Native refuses an XMP block larger than this (dng_negative.cpp, "XMP block too large").</summary>
    private const int MaxXmpBytes = 128 * 1024 * 1024;

    /// <summary>
    /// <c>tiff:Orientation</c> from an XMP packet when it holds 1–8, else null. The whole packet must parse, as native
    /// parses it before reading any property (a packet that does not parse is dropped, dng_metadata::SetXMP). Only a
    /// property of a top-level <c>rdf:Description</c> counts, as an attribute or a child element (a qualified value is
    /// read from <c>rdf:value</c>); the namespace decides, not the prefix. The value is read like native's
    /// <c>Get_uint32</c> (<c>sscanf ("%u")</c>).
    /// </summary>
    internal static uint? XmpOrientation(ReadOnlySpan<byte> packet) =>
        XmpTopLevelProperty(packet, XmpTiffNamespace, "Orientation") is { } value ? Orientation1To8(value) : null;

    /// <summary>
    /// The first top-level <c>rdf:Description</c> property <paramref name="ns"/>:<paramref name="name"/> (attribute,
    /// element or qualified <c>rdf:value</c>), or null when absent or when the whole packet does not parse.
    /// </summary>
    internal static string? XmpTopLevelProperty(ReadOnlySpan<byte> packet, string ns, string name)
    {
        if (packet.IsEmpty || packet.Length > MaxXmpBytes) return null;
        string? value = null;
        try
        {
            var settings = new System.Xml.XmlReaderSettings
            {
                DtdProcessing = System.Xml.DtdProcessing.Prohibit,
                XmlResolver = null,
                IgnoreComments = true,
                IgnoreProcessingInstructions = true,
            };
            using var text = new MemoryStream(packet.ToArray());
            using var reader = System.Xml.XmlReader.Create(text, settings);
            int rdfDepth = -1, descriptionDepth = -1;
            while (reader.Read())
            {
                if (reader.NodeType == System.Xml.XmlNodeType.EndElement)
                {
                    if (reader.Depth == descriptionDepth) descriptionDepth = -1;
                    else if (reader.Depth == rdfDepth) rdfDepth = -1;
                    continue;
                }
                if (reader.NodeType != System.Xml.XmlNodeType.Element) continue;

                if (reader.NamespaceURI == RdfNamespace && reader.LocalName == "RDF")
                {
                    if (!reader.IsEmptyElement) rdfDepth = reader.Depth;
                }
                else if (rdfDepth >= 0 && reader.Depth == rdfDepth + 1
                    && reader.NamespaceURI == RdfNamespace && reader.LocalName == "Description")
                {
                    value ??= reader.GetAttribute(name, ns);
                    if (!reader.IsEmptyElement) descriptionDepth = reader.Depth;
                }
                else if (descriptionDepth >= 0 && reader.Depth == descriptionDepth + 1
                    && reader.NamespaceURI == ns && reader.LocalName == name)
                {
                    string property = PropertyValue(reader);
                    value ??= property;
                }
            }
        }
        catch (System.Xml.XmlException)
        {
            return null;
        }
        return value;
    }

    /// <summary>A simple property's text, or the <c>rdf:value</c> of a qualified one. Leaves the reader on its end.</summary>
    private static string PropertyValue(System.Xml.XmlReader reader)
    {
        if (reader.IsEmptyElement) return string.Empty;
        using var sub = reader.ReadSubtree();
        sub.Read(); // the property element
        var simple = new System.Text.StringBuilder();
        string? qualified = null;
        while (sub.Read())
        {
            if (sub.Depth != 1) continue;
            if (sub.NodeType is System.Xml.XmlNodeType.Text or System.Xml.XmlNodeType.CDATA or System.Xml.XmlNodeType.SignificantWhitespace or System.Xml.XmlNodeType.Whitespace)
                simple.Append(sub.Value);
            else if (sub.NodeType == System.Xml.XmlNodeType.Element && sub.NamespaceURI == RdfNamespace && sub.LocalName == "value")
                qualified ??= sub.ReadElementContentAsString();
        }
        return qualified ?? simple.ToString();
    }

    /// <summary>Native <c>Get_uint32</c>: <c>sscanf ("%u")</c>, then accepted only when 1–8.</summary>
    private static uint? Orientation1To8(string value)
    {
        int i = 0;
        while (i < value.Length && char.IsWhiteSpace(value[i])) i++;
        bool negative = false;
        if (i < value.Length && (value[i] == '+' || value[i] == '-')) negative = value[i++] == '-';
        ulong v = 0;
        int digits = 0;
        while (i < value.Length && value[i] is >= '0' and <= '9' && v <= uint.MaxValue)
        {
            v = v * 10 + (uint)(value[i++] - '0');
            digits++;
        }
        if (digits == 0 || negative) return null; // %u of a negative number wraps far outside 1-8
        return v is >= 1 and <= 8 ? (uint)v : null;
    }
}
