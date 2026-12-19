using DngSharp.Dng.Sdk.Imaging;
using DngSharp.Dng.Sdk.Primitives;
using DngSharp.Dng.Sdk.Pixels;

namespace DngSharp.Dng.Sdk.Render;

/// <summary>
/// A preview negative: every k-th pixel of the Stage 3 image, the masks and the grid positions scaled to
/// match. Rendering it costs about 1/k² of a full render. The colour pipeline is per pixel, so the preview
/// shows the full render's colour at the sampled pixels. The gain map and the mask grid are scaled the
/// same way, so their positions line up; masks are sampled, not filtered.
/// </summary>
public static class PreviewSubsample
{
    /// <summary>The preview of <paramref name="n"/> at 1/<paramref name="k"/> scale. Returns the same negative for k = 1.</summary>
    public static PreparedNegative Subsample(PreparedNegative n, int k)
    {
        ArgumentNullException.ThrowIfNull(n);
        if (k < 1) throw new ArgumentOutOfRangeException(nameof(k), "scale must be 1 or more");
        if (k == 1) return n;

        return new PreparedNegative
        {
            Stage3 = Sample(n.Stage3, k),
            Mask = n.Mask is null ? null : Sample(n.Mask, k),
            Profile = n.Profile,
            Shared = n.Shared,
            Orientation = n.Orientation,
            MaskWarning = n.MaskWarning,
            OutputReferred = n.OutputReferred,
            UncroppedBounds = ScaleRect(n.UncroppedBounds, k),
            // The renderer adds the two offsets, so only their sum matters: keep the sum at the coarse position of the full sum.
            CropOffsetX = (n.CropOffsetX + n.Stage3OriginX) / k - n.Stage3OriginX / k,
            CropOffsetY = (n.CropOffsetY + n.Stage3OriginY) / k - n.Stage3OriginY / k,
            Stage3OriginX = n.Stage3OriginX / k,
            Stage3OriginY = n.Stage3OriginY / k,
            SemanticMasks = n.SemanticMasks.Select(m => new SemanticMask
            {
                Name = m.Name,
                InstanceId = m.InstanceId,
                Image = Sample(m.Image, k),
                Origin = new DngPoint(m.Origin.V / k, m.Origin.H / k),
                WholeImageArea = m.WholeImageArea is { } w ? ScaleRect(w, k) : null,
            }).ToList(),
            SemanticMaskWarning = n.SemanticMaskWarning,
        };
    }

    /// <summary>Every k-th pixel of <paramref name="src"/>, with the first pixel at the origin of the result.</summary>
    private static SimpleImage Sample(SimpleImage src, int k)
    {
        int srcH = (int)src.Bounds.H, srcW = (int)src.Bounds.W;
        int h = (srcH + k - 1) / k, w = (srcW + k - 1) / k;
        var dst = new SimpleImage(new DngRect(0, 0, h, w), src.Planes, src.PixelType);

        int size = src.Buffer.PixelSize;
        var from = src.Buffer.AsByteSpan();
        var to = dst.Buffer.AsByteSpan();
        int top = src.Bounds.T, left = src.Bounds.L;

        for (int y = 0; y < h; y++)
        {
            int sy = top + System.Math.Min(y * k, srcH - 1);
            for (int x = 0; x < w; x++)
            {
                int sx = left + System.Math.Min(x * k, srcW - 1);
                for (uint p = 0; p < src.Planes; p++)
                {
                    int s = (int)src.Buffer.OffsetBytes(sy, sx, p);
                    int d = (int)dst.Buffer.OffsetBytes(y, x, p);
                    from.Slice(s, size).CopyTo(to.Slice(d, size));
                }
            }
        }
        return dst;
    }

    /// <summary>A rectangle on the k-times coarser grid: the origin rounds down; the size rounds up, as the subsampled images do.</summary>
    private static DngRect ScaleRect(DngRect r, int k) =>
        new(r.T / k, r.L / k, r.T / k + (r.B - r.T + k - 1) / k, r.L / k + (r.R - r.L + k - 1) / k);
}
