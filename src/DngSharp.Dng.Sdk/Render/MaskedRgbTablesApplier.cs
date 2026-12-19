using System.Runtime.InteropServices;
using DngSharp.Dng.Sdk.Imaging;
using DngSharp.Dng.Sdk.Imaging.Profile;
using DngSharp.Dng.Sdk.Primitives;

namespace DngSharp.Dng.Sdk.Render;

/// <summary>
/// Applies a profile's masked RGB tables to linear ProPhoto pixels, after the tone curve (native
/// <c>ProcessRGBTables</c>, <c>dng_render.cpp</c>; compositing as <c>RefMaskedRGBTables32</c>,
/// <c>dng_reference.cpp</c>).
/// <para>
/// Pairing is by name (native <c>dng_masked_rgb_table_render_data::Initialize</c>, <c>dng_big_table.cpp</c>):
/// a table is applied with the first semantic mask of the same name. A named table with no mask is
/// ignored. The unnamed table is the background.
/// </para>
/// <para>
/// Sequential: each table is applied in order, each blended with its mask weight. The background
/// takes the weight the other masks leave: 1 - min(1, sum of the masks).
/// </para>
/// <para>
/// Weighted sum: each masked table is applied at full strength and weighted by its mask; the
/// background is weighted by 1 - min(1, sum of the masks); the sum is divided by the total weight.
/// </para>
/// <para>
/// Masks must be on the render grid. Native resamples a mask that is not (native
/// <c>ResizeSemanticMasksToMatchStage3</c>); that is not ported yet, so such a table is skipped and
/// its mask name is listed in <see cref="SkippedMasks"/>. Known gap: the background weight is computed
/// from the masks that are on the grid only, so with a skipped mask the background keeps weight that
/// native would give to the skipped table.
/// </para>
/// </summary>
public sealed class MaskedRgbTablesApplier
{
    private sealed class Entry
    {
        public required RgbTableTransform Transform { get; init; }

        /// <summary>Per-pixel mask weights on the render grid, or null for the background.</summary>
        public float[]? Mask { get; init; }
    }

    private readonly bool _sequential;
    private readonly DngRect _frame;
    private readonly int _width;
    private readonly int _rowOffset;
    private readonly int _colOffset;

    // Sequential: every entry in table order, the background included.
    private readonly List<Entry> _ordered = [];

    // Weighted sum: the masked entries, and the background apart.
    private readonly List<Entry> _masked = [];
    private RgbTableTransform? _background;

    /// <summary>Named tables that had no semantic mask of the same name.</summary>
    public IReadOnlyList<string> IgnoredTables { get; }

    /// <summary>Mask names that are not on the render grid, so their tables were not applied.</summary>
    public IReadOnlyList<string> SkippedMasks { get; }

    /// <summary>
    /// Builds the applier. <paramref name="masks"/> must be on the grid of <paramref name="renderFrame"/>
    /// (the Stage 3 bounds), with the same size and origin.
    /// </summary>
    /// <param name="tables">The profile's RGB tables.</param>
    /// <param name="masks">The file's semantic masks.</param>
    /// <param name="renderFrame">The grid the masks are on (for example the uncropped Stage 3 bounds).</param>
    /// <param name="rowOffset">Added to the row passed to <see cref="Apply"/>, to get a row in the frame (the
    /// frame's top is subtracted from the result). Pass -frame.T when <c>Apply</c> is given absolute rows.</param>
    /// <param name="colOffset">The column counterpart of <paramref name="rowOffset"/>.</param>
    public MaskedRgbTablesApplier(MaskedRgbTables tables, IReadOnlyList<SemanticMask> masks, DngRect renderFrame,
        int rowOffset = 0, int colOffset = 0)
    {
        ArgumentNullException.ThrowIfNull(tables);
        ArgumentNullException.ThrowIfNull(masks);

        _sequential = tables.CompositeMethod == RgbTableComposite.Sequential;
        _frame = renderFrame;
        _rowOffset = rowOffset;
        _colOffset = colOffset;
        _width = (int)renderFrame.W;

        var ignored = new List<string>();
        var skipped = new List<string>();

        // Native keeps the first mask of each name.
        var byName = new Dictionary<string, SemanticMask>(StringComparer.Ordinal);
        foreach (var mask in masks)
            byName.TryAdd(mask.Name, mask);

        foreach (var table in tables.Tables)
        {
            var transform = new RgbTableTransform(table);

            if (string.IsNullOrEmpty(table.SemanticName))
            {
                _background ??= transform;
                if (_sequential)
                    _ordered.Add(new Entry { Transform = transform, Mask = null });
                continue;
            }

            if (!byName.TryGetValue(table.SemanticName, out var mask))
            {
                ignored.Add(table.SemanticName);
                continue;
            }

            if (!OnGrid(mask))
            {
                skipped.Add(mask.Name);
                continue;
            }

            var entry = new Entry { Transform = transform, Mask = Samples(mask) };
            _masked.Add(entry);
            if (_sequential) _ordered.Add(entry);
        }

        IgnoredTables = ignored;
        SkippedMasks = skipped;
    }

    /// <summary>True when there is nothing to apply, so the pixel path can be skipped.</summary>
    public bool IsNop => _background is null && _masked.Count == 0;

    /// <summary>
    /// The same tables and masks as plain data for the GPU kernel. Sequential: every table in order.
    /// Weighted sum: the masked tables, then the background. The GPU applies them as <see cref="Apply"/> does.
    /// </summary>
    public MaskedRgbTablesGpuPlan GpuPlan()
    {
        var entries = new List<MaskedRgbTablesGpuEntry>();
        if (_sequential)
        {
            foreach (var e in _ordered)
                entries.Add(new MaskedRgbTablesGpuEntry(e.Transform.GpuPlan(), e.Mask));
        }
        else
        {
            foreach (var e in _masked)
                entries.Add(new MaskedRgbTablesGpuEntry(e.Transform.GpuPlan(), e.Mask));
            if (_background is not null)
                entries.Add(new MaskedRgbTablesGpuEntry(_background.GpuPlan(), null));
        }
        return new MaskedRgbTablesGpuPlan(_sequential, _width, (int)_frame.H, entries);
    }

    /// <summary>
    /// Applies the tables to one pixel. <paramref name="row"/> and <paramref name="col"/> are the
    /// coordinates the caller has, shifted by the offsets given to the constructor. Throws
    /// <see cref="ArgumentOutOfRangeException"/> when the shifted pixel lies outside the mask grid.
    /// </summary>
    public void Apply(ref double r, ref double g, ref double b, int row, int col, bool overrange)
    {
        if (IsNop) return;

        int localRow = row + _rowOffset - (int)_frame.T;
        int localCol = col + _colOffset - (int)_frame.L;
        if ((uint)localRow >= (uint)_frame.H || (uint)localCol >= (uint)_frame.W)
            throw new ArgumentOutOfRangeException(nameof(row), $"pixel ({row},{col}) is outside the mask grid {_frame}");
        int index = localRow * _width + localCol;

        if (_sequential)
        {
            // The background weight is what the masked tables leave.
            double maskSum = 0;
            foreach (var e in _masked) maskSum += e.Mask![index];
            double background = 1.0 - System.Math.Min(1.0, maskSum);

            foreach (var e in _ordered)
            {
                double m = e.Mask is null ? background : e.Mask[index];
                e.Transform.Apply(ref r, ref g, ref b, m, overrange);
            }
            return;
        }

        // Weighted sum.
        double mSum = 0, sr = 0, sg = 0, sb = 0;
        foreach (var e in _masked)
        {
            double m = e.Mask![index];
            mSum += m;
            if (m <= 0) continue;

            // Each table at full strength, then weighted.
            double tr = r, tg = g, tb = b;
            e.Transform.Apply(ref tr, ref tg, ref tb, 1.0, overrange);
            sr += tr * m;
            sg += tg * m;
            sb += tb * m;
        }

        double bgWeight = 1.0 - System.Math.Min(1.0, mSum);
        double br = r, bg = g, bb = b;
        _background?.Apply(ref br, ref bg, ref bb, 1.0, overrange);
        sr += br * bgWeight;
        sg += bg * bgWeight;
        sb += bb * bgWeight;

        // The total weight is at least 1: the masks sum to at least 1, or the background fills the rest.
        double norm = 1.0 / (mSum + bgWeight);
        r = sr * norm;
        g = sg * norm;
        b = sb * norm;
    }

    /// <summary>
    /// A mask is on the grid when its pixel size matches the frame. Its <see cref="SemanticMask.Origin"/>
    /// is not used: native's render path resamples a mask to the Stage 3 bounds, and it uses MaskSubArea
    /// only in proxy conversion (dng_negative.cpp).
    /// </summary>
    private bool OnGrid(SemanticMask mask) =>
        mask.Image.Bounds.W == _frame.W && mask.Image.Bounds.H == _frame.H;

    /// <summary>The mask's pixels on the render grid, row-major, clamped to 0..1.</summary>
    private float[] Samples(SemanticMask mask)
    {
        var img = mask.Image;
        var floats = MemoryMarshal.Cast<byte, float>(img.Buffer.AsByteSpan());
        int w = _width, h = (int)_frame.H;
        var result = new float[w * h];
        for (int r = (int)_frame.T; r < (int)_frame.B; r++)
            for (int c = (int)_frame.L; c < (int)_frame.R; c++)
            {
                long o = img.Buffer.OffsetBytes(r, c, 0) / sizeof(float);
                result[(r - (int)_frame.T) * w + (c - (int)_frame.L)] = float.Clamp(floats[(int)o], 0f, 1f);
            }
        return result;
    }
}
