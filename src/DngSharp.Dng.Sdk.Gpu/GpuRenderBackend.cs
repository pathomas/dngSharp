using DngSharp.Dng.Sdk.Imaging;
using DngSharp.Dng.Sdk.Imaging.Profile;
using DngSharp.Dng.Sdk.Render;

namespace DngSharp.Dng.Sdk.Gpu;

/// <summary>
/// The GPU backend for <see cref="IRenderBackend"/>. Renders the prepared Stage 3 image
/// on the device with the same inputs as <see cref="DngRenderer"/>: camera matrix,
/// exposure ramp, negative-exposure darkening, the tone curve (profile, ACR3 or identity),
/// the HueSatMap, look tables, gain table map and RGB tables, for SDR and HDR (overrange)
/// profiles. Declines the cases the kernel does not implement yet.
/// </summary>
public sealed class GpuRenderBackend(GpuRenderPipeline pipeline) : IRenderBackend
{
    public string Name => "GPU";

    /// <summary>
    /// False for sRGB-encoded HueSatMaps or look tables, which are not on the GPU yet, and for
    /// <see cref="RenderSettings.ToneMapToSdr"/> = false, which cannot be quantized.
    /// </summary>
    public bool CanRender(PreparedNegative n, RenderSettings s) => s.ToneMapToSdr && TablesSupported(n, s);

    private static bool TablesSupported(PreparedNegative n, RenderSettings s)
    {
        if (s.Look?.Table is { ValueEncoding: not ProfileTableEncoding.Linear }) return false;
        var profile = s.ProfileOverride ?? n.Profile;
        if (profile is null) return true;
        if (profile.LookTable is { } look
            && (look.ValueEncoding != ProfileTableEncoding.Linear || profile.LookTableEncoding != ProfileTableEncoding.Linear)) return false;
        if (profile.HueSatMapEncoding != ProfileTableEncoding.Linear) return false;
        return true;
    }

    public byte[] RenderRgb8(PreparedNegative n, RenderSettings s) =>
        DngRenderer.Quantize8(RenderQuantizable(n, s), n.Mask, linearOutput: DngRenderer.IsHdrOutput(n, s));

    public ushort[] RenderRgb16(PreparedNegative n, RenderSettings s) =>
        DngRenderer.Quantize16(RenderQuantizable(n, s), n.Mask, linearOutput: DngRenderer.IsHdrOutput(n, s));

    private SimpleImage RenderQuantizable(PreparedNegative n, RenderSettings s) => s.ToneMapToSdr
        ? RenderLinear(n, s)
        : throw new NotSupportedException("RenderRgb8 and RenderRgb16 require ToneMapToSdr = true. Use RenderLinear.");

    /// <inheritdoc/>
    /// <remarks>
    /// Allocates the same device memory as <see cref="RenderRgb8"/> and <see cref="RenderRgb16"/>: Stage 3, a float
    /// RGB image of the same size, and the profile's tables. Those two quantize this image on the host.
    /// </remarks>
    public SimpleImage RenderLinear(PreparedNegative n, RenderSettings s)
    {
        if (!TablesSupported(n, s))
            throw new NotSupportedException("The GPU backend does not implement this render (an sRGB-encoded HueSatMap or look table). Use the CPU backend.");

        var inp = DngRenderer.BuildInputs(n, s);
        var render = new GpuRenderParams(
            inp.CameraToXyzD50,
            inp.BaselineExposure,
            s.ColorSpace,
            inp.HueSatMap,
            inp.CurvePoints,
            ToneMapToSdr: true,
            NativeSdrTone: true,
            Ramp: inp.Ramp,
            ExposureTone: inp.ExposureTone,
            CameraWhite: inp.CameraWhite,
            GainMap: inp.GainMap,
            GainFrame: inp.GainArea,
            GainOffsetX: inp.GainOffsetX,
            GainOffsetY: inp.GainOffsetY,
            RgbTables: inp.RgbTables?.GpuPlan(),
            LookTable: inp.LookTable,
            CreativeLookTable: inp.CreativeLookTable,
            RecoverHighlights: inp.RecoverHighlights)
        {
            Overrange = inp.Overrange,
        };

        return pipeline.RenderWithBounds(n.Stage3, render);
    }
}
