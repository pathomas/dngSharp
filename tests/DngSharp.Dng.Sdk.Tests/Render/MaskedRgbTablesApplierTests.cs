using DngSharp.Dng.Sdk.Imaging;
using DngSharp.Dng.Sdk.Imaging.Profile;
using DngSharp.Dng.Sdk.Pixels;
using DngSharp.Dng.Sdk.Primitives;
using DngSharp.Dng.Sdk.Render;
using Xunit;

namespace DngSharp.Dng.Sdk.Tests.Render;

/// <summary>
/// Compositing of masked RGB tables (native <c>ProcessRGBTables</c>, <c>dng_render.cpp</c>, and
/// <c>RefMaskedRGBTables32</c>, <c>dng_reference.cpp</c>). Constant-colour tables make the expected
/// values exact. Masks are single-plane Float32 images on the same grid as the render.
/// </summary>
public class MaskedRgbTablesApplierTests
{
    private static readonly DngRect Frame = new(0, 0, 4, 4);

    private static RgbTable Constant(string name, double r, double g, double b)
    {
        var s = new ushort[2 * 2 * 2 * 3];
        for (int i = 0; i < 8; i++)
        {
            s[i * 3] = (ushort)System.Math.Round(r * 65535);
            s[i * 3 + 1] = (ushort)System.Math.Round(g * 65535);
            s[i * 3 + 2] = (ushort)System.Math.Round(b * 65535);
        }
        return new RgbTable(name, 2, RgbTablePixelType.UInt16, RgbTableGamma.Linear, RgbTablePrimaries.ProPhoto, RgbTableGamut.Clip, s, []);
    }

    /// <summary>A Frame-sized mask with the same value everywhere.</summary>
    private static SemanticMask Mask(string name, float value, DngRect? frame = null)
    {
        var area = frame ?? Frame;
        var img = new SimpleImage(area, 1, PixelType.Float32);
        var floats = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(img.Buffer.AsByteSpan());
        floats.Fill(value);
        return new SemanticMask { Name = name, Image = img };
    }

    private static MaskedRgbTables Tables(RgbTableComposite method, params RgbTable[] tables) =>
        MaskedRgbTables.Create(method, tables);

    private static (double R, double G, double B) Run(MaskedRgbTablesApplier applier, double r, double g, double b)
    {
        applier.Apply(ref r, ref g, ref b, row: 0, col: 0, overrange: false);
        return (r, g, b);
    }

    [Fact]
    public void Weighted_sum_single_mask_blends_the_table_with_the_background()
    {
        var tables = Tables(RgbTableComposite.WeightedSum,
            Constant("", 0.2, 0.2, 0.2),       // background: grey 0.2
            Constant("sky", 1, 0, 0));         // masked: red
        var applier = new MaskedRgbTablesApplier(tables, [Mask("sky", 0.5f)], Frame);

        // mask 0.5: half the red table, half the background.
        var (r, g, b) = Run(applier, 0.4, 0.4, 0.4);
        Assert.Equal(0.5 * 1 + 0.5 * 0.2, r, 4);
        Assert.Equal(0.5 * 0 + 0.5 * 0.2, g, 4);
        Assert.Equal(0.5 * 0 + 0.5 * 0.2, b, 4);
    }

    [Fact]
    public void Weighted_sum_without_background_uses_the_source_where_unmasked()
    {
        var tables = Tables(RgbTableComposite.WeightedSum, Constant("sky", 1, 0, 0));
        var applier = new MaskedRgbTablesApplier(tables, [Mask("sky", 0.5f)], Frame);

        var (r, g, b) = Run(applier, 0.4, 0.4, 0.4);
        Assert.Equal(0.5 * 1 + 0.5 * 0.4, r, 4);   // table half, source half
        Assert.Equal(0.5 * 0.4, g, 4);
        Assert.Equal(0.5 * 0.4, b, 4);
    }

    [Fact]
    public void Weighted_sum_overlapping_masks_are_normalised()
    {
        // Two masks at 1.0 each: weights sum to 2, background weight is 0, so the result is the mean.
        var tables = Tables(RgbTableComposite.WeightedSum,
            Constant("sky", 1, 0, 0),
            Constant("person", 0, 1, 0));
        var applier = new MaskedRgbTablesApplier(tables,
            [Mask("sky", 1f), Mask("person", 1f)], Frame);

        var (r, g, b) = Run(applier, 0.4, 0.4, 0.4);
        Assert.Equal(0.5, r, 4);
        Assert.Equal(0.5, g, 4);
        Assert.Equal(0.0, b, 4);
    }

    [Fact]
    public void Sequential_applies_tables_in_table_order()
    {
        // A (red) then B (green): the second table wins where both masks are 1.
        var ab = Tables(RgbTableComposite.Sequential,
            Constant("a", 1, 0, 0),
            Constant("b", 0, 1, 0));
        var a = new MaskedRgbTablesApplier(ab, [Mask("a", 1f), Mask("b", 1f)], Frame);
        var (r1, g1, b1) = Run(a, 0.4, 0.4, 0.4);
        Assert.Equal((0.0, 1.0, 0.0), (r1, g1, b1));

        // Reversed table order gives the opposite result.
        var ba = Tables(RgbTableComposite.Sequential,
            Constant("b", 0, 1, 0),
            Constant("a", 1, 0, 0));
        var b = new MaskedRgbTablesApplier(ba, [Mask("a", 1f), Mask("b", 1f)], Frame);
        var (r2, g2, b2) = Run(b, 0.4, 0.4, 0.4);
        Assert.Equal((1.0, 0.0, 0.0), (r2, g2, b2));
    }

    [Fact]
    public void Sequential_background_takes_the_weight_left_by_the_masks()
    {
        // Background grey 0.2 with mask weight 0.5 (the sky mask at 0.5 leaves 0.5 for it).
        var tables = Tables(RgbTableComposite.Sequential,
            Constant("", 0.2, 0.2, 0.2),
            Constant("sky", 1, 0, 0));
        var applier = new MaskedRgbTablesApplier(tables, [Mask("sky", 0.5f)], Frame);

        // Step 1 (background, weight 0.5): 0.5*0.4 + 0.5*0.2 = 0.3 for every channel.
        // Step 2 (sky, weight 0.5): r = 0.5*0.3 + 0.5*1; g = b = 0.5*0.3.
        var (r, g, b) = Run(applier, 0.4, 0.4, 0.4);
        Assert.Equal(0.65, r, 4);
        Assert.Equal(0.15, g, 4);
        Assert.Equal(0.15, b, 4);
    }

    [Fact]
    public void Table_name_without_a_matching_mask_is_ignored()
    {
        var tables = Tables(RgbTableComposite.WeightedSum, Constant("person", 1, 0, 0));
        var applier = new MaskedRgbTablesApplier(tables, [Mask("sky", 1f)], Frame);

        var (r, g, b) = Run(applier, 0.4, 0.4, 0.4);
        Assert.Equal((0.4, 0.4, 0.4), (r, g, b));
        Assert.Contains("person", applier.IgnoredTables);
    }

    [Fact]
    public void Mask_on_another_grid_is_not_applied_and_is_reported()
    {
        // Half-resolution masks need resampling to the render grid (native ResizeSemanticMasksToMatchStage3).
        // That is not ported yet, so the table is left out and the mask is named in SkippedMasks.
        var tables = Tables(RgbTableComposite.WeightedSum, Constant("sky", 1, 0, 0));
        var half = Mask("sky", 1f, new DngRect(0, 0, 2, 2));
        var applier = new MaskedRgbTablesApplier(tables, [half], Frame);

        var (r, g, b) = Run(applier, 0.4, 0.4, 0.4);
        Assert.Equal((0.4, 0.4, 0.4), (r, g, b));
        Assert.Contains("sky", applier.SkippedMasks);
    }

    [Fact]
    public void Nothing_to_apply_is_a_nop()
    {
        var applier = new MaskedRgbTablesApplier(Tables(RgbTableComposite.WeightedSum), [], Frame);

        Assert.True(applier.IsNop);
    }
}
