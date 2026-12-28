using DngSharp.Dng.Sdk.Imaging;
using DngSharp.Dng.Sdk.Imaging.Profile;
using DngSharp.Dng.Sdk.Render;

namespace DngSharp.Dng.Sdk.Gpu;

/// <summary>
/// The GPU backend for <see cref="IRenderBackend"/>. Renders the prepared Stage 3 image
/// on the device with the same inputs as <see cref="DngRenderer"/>: camera matrix,
/// exposure ramp, negative-exposure darkening, the tone curve (profile, ACR3 or identity)
/// and the HueSatMap. Declines the cases the kernel does not implement yet.
/// </summary>
public sealed class GpuRenderBackend(GpuRenderPipeline pipeline) : IRenderBackend
{
    public string Name => "GPU";

    /// <summary>
    /// False for HDR (overrange) profiles and sRGB-encoded HueSatMaps or look tables. These
    /// are not on the GPU yet. Non-SDR settings are also declined.
    /// </summary>
    public bool CanRender(PreparedNegative n, RenderSettings s)
    {
        if (!s.ToneMapToSdr) return false;
        if (s.Look?.Table is { ValueEncoding: not ProfileTableEncoding.Linear }) return false;
        var profile = s.ProfileOverride ?? n.Profile;
        if (profile is null) return true;
        if (profile.DynamicRange == ProfileDynamicRange.HighDynamicRange) return false;
        if (profile.LookTable is { } look
            && (look.ValueEncoding != ProfileTableEncoding.Linear || profile.LookTableEncoding != ProfileTableEncoding.Linear)) return false;
        if (profile.HueSatMapEncoding != ProfileTableEncoding.Linear) return false;
        return true;
    }

    public byte[] RenderRgb8(PreparedNegative n, RenderSettings s) =>
        DngRenderer.Quantize8(RenderLinear(n, s), n.Mask);

    public ushort[] RenderRgb16(PreparedNegative n, RenderSettings s) =>
        DngRenderer.Quantize16(RenderLinear(n, s), n.Mask);

    private SimpleImage RenderLinear(PreparedNegative n, RenderSettings s)
    {
        if (!CanRender(n, s))
            throw new NotSupportedException("The GPU backend does not implement this render (HDR, or an sRGB-encoded HueSatMap or look table). Use the CPU backend.");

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
            RecoverHighlights: inp.RecoverHighlights);

        return pipeline.Render(n.Stage3, render);
    }
}
