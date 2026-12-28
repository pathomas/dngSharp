using DngSharp.Dng.Sdk.Pipeline;

namespace DngSharp.Dng.Sdk.Render;

/// <summary>
/// A renderer for prepared negatives. The CPU backend implements every feature; other
/// backends (GPU) decline the cases they do not implement, so callers can ask first.
/// </summary>
public interface IRenderBackend
{
    /// <summary>Short name for diagnostics.</summary>
    string Name { get; }

    /// <summary>True when this backend renders <paramref name="n"/> with <paramref name="s"/> as the CPU renderer does.</summary>
    bool CanRender(PreparedNegative n, RenderSettings s);

    /// <summary>8-bit sRGB RGB (<c>w × h × 3</c>). Throws <see cref="NotSupportedException"/> when <see cref="CanRender"/> is false.</summary>
    byte[] RenderRgb8(PreparedNegative n, RenderSettings s);

    /// <summary>16-bit sRGB RGB (<c>w × h × 3</c>). Throws <see cref="NotSupportedException"/> when <see cref="CanRender"/> is false.</summary>
    ushort[] RenderRgb16(PreparedNegative n, RenderSettings s);
}

/// <summary>The reference CPU backend: <see cref="DngRenderer"/> with every feature.</summary>
public sealed class CpuRenderBackend(DngHost? host = null) : IRenderBackend
{
    public string Name => "CPU";

    /// <summary>Always true for SDR output; HDR settings cannot be quantized.</summary>
    public bool CanRender(PreparedNegative n, RenderSettings s) => s.ToneMapToSdr;

    public byte[] RenderRgb8(PreparedNegative n, RenderSettings s)
    {
        if (!CanRender(n, s))
            throw new NotSupportedException("The CPU backend renders SDR output only through RenderRgb8.");
        return DngRenderer.RenderRgb8(n, s, host);
    }

    public ushort[] RenderRgb16(PreparedNegative n, RenderSettings s)
    {
        if (!CanRender(n, s))
            throw new NotSupportedException("The CPU backend renders SDR output only through RenderRgb16.");
        return DngRenderer.RenderRgb16(n, s, host);
    }
}
