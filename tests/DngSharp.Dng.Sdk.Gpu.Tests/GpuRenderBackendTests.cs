using DngSharp.Dng.Sdk.Pipeline;
using System.Buffers.Binary;
using DngSharp.Dng.Sdk.Imaging;
using DngSharp.Dng.Sdk.Imaging.Profile;
using DngSharp.Dng.Sdk.Math;
using DngSharp.Dng.Sdk.Metadata;
using DngSharp.Dng.Sdk.Pixels;
using DngSharp.Dng.Sdk.Primitives;
using DngSharp.Dng.Sdk.Render;
using Xunit;

namespace DngSharp.Dng.Sdk.Gpu.Tests;

public class GpuRenderBackendTests(GpuFixture gpu) : IClassFixture<GpuFixture>
{
    private const int W = 96, H = 64;

    /// <summary>A planar Stage-3 test pattern: colour ramps across the image, values in 0..1.</summary>
    private static SimpleImage Stage3()
    {
        var img = new SimpleImage(new DngRect(0, 0, H, W), 3, PixelType.Float32);
        var tile = img.GetTile(img.Bounds);
        var floats = tile.AsTypedSpan<float>();
        for (int r = 0; r < H; r++)
            for (int c = 0; c < W; c++)
            {
                floats[(int)(tile.OffsetBytes(r, c, 0) / 4)] = (float)c / (W - 1);
                floats[(int)(tile.OffsetBytes(r, c, 1) / 4)] = (float)r / (H - 1);
                floats[(int)(tile.OffsetBytes(r, c, 2) / 4)] = 0.25f + 0.5f * (float)(c * r % 7) / 6f;
            }
        img.WriteTile(tile);
        return img;
    }

    private static PreparedNegative Negative(DngCameraProfile? profile) => new()
    {
        Stage3 = Stage3(),
        Shared = new DngShared(),
        Profile = profile,
    };

    private static DngCameraProfile Profile(bool withCurve)
    {
        var p = new DngCameraProfile
        {
            ToneCurve = withCurve ? [(0.0, 0.0), (0.3, 0.45), (0.7, 0.85), (1.0, 1.0)] : null,
        };
        p.Illuminants.Add(new CalibrationIlluminant
        {
            Kelvin = 6504,
            ColorMatrix = DngMatrix.Matrix3x3(0.9, 0.05, 0.02, 0.03, 0.95, 0.04, 0.01, 0.1, 0.8),
        });
        return p;
    }


    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Gpu_matches_cpu_within_two_codes(bool withCurve)
    {
        var n = Negative(Profile(withCurve));
        var s = new RenderSettings();

        var cpu = new CpuRenderBackend().RenderRgb8(n, s);
        var dev = new GpuRenderBackend(gpu.Pipeline).RenderRgb8(n, s);

        Assert.Equal(cpu.Length, dev.Length);
        int max = 0;
        for (int i = 0; i < cpu.Length; i++)
            max = System.Math.Max(max, System.Math.Abs(cpu[i] - dev[i]));
        Assert.True(max <= 2, $"max code difference {max}");
    }

    /// <summary>
    /// A two-point gain map (horizontal gains 1 and 3) with two table entries, weights that pick
    /// between them. Little-endian ProfileGainTableMap2, as <c>GainTableMap.Parse</c> reads it.
    /// </summary>
    private static GainTableMap GainMapFixture()
    {
        var tag = new byte[80 + 4 * 4];
        var span = tag.AsSpan();
        BinaryPrimitives.WriteUInt32LittleEndian(span[0..], 1);      // PointsV
        BinaryPrimitives.WriteUInt32LittleEndian(span[4..], 2);      // PointsH
        BinaryPrimitives.WriteDoubleLittleEndian(span[8..], 1.0);    // SpacingV
        BinaryPrimitives.WriteDoubleLittleEndian(span[16..], 1.0);   // SpacingH
        BinaryPrimitives.WriteUInt32LittleEndian(span[40..], 2);     // NumTablePoints
        BinaryPrimitives.WriteSingleLittleEndian(span[44..], 0.3f);  // weights R, G, B, min, max
        BinaryPrimitives.WriteSingleLittleEndian(span[48..], 0.6f);
        BinaryPrimitives.WriteSingleLittleEndian(span[52..], 0.1f);
        BinaryPrimitives.WriteUInt32LittleEndian(span[64..], 3);     // DataType: Float32
        BinaryPrimitives.WriteSingleLittleEndian(span[68..], 1f);    // Gamma
        BinaryPrimitives.WriteSingleLittleEndian(span[72..], 1f);    // GainMin
        BinaryPrimitives.WriteSingleLittleEndian(span[76..], 4f);    // GainMax
        float[] entries = [1f, 2f, 1.5f, 3f];                        // (h0,t0) (h0,t1) (h1,t0) (h1,t1)
        for (int i = 0; i < entries.Length; i++)
            BinaryPrimitives.WriteSingleLittleEndian(span[(80 + 4 * i)..], entries[i]);
        return GainTableMap.Parse(tag, version2: true, bigEndian: false)!;
    }

    [Fact]
    public void Gpu_matches_cpu_with_a_gain_map()
    {
        var profile = Profile(withCurve: true);
        profile.SetGainMap(GainTableSource.Ifd0, GainMapFixture());
        var n = Negative(profile);
        var s = new RenderSettings();
        var gpuBackend = new GpuRenderBackend(gpu.Pipeline);

        Assert.True(gpuBackend.CanRender(n, s));

        var cpu = new CpuRenderBackend().RenderRgb8(n, s);
        var dev = gpuBackend.RenderRgb8(n, s);

        int max = 0;
        for (int i = 0; i < cpu.Length; i++)
            max = System.Math.Max(max, System.Math.Abs(cpu[i] - dev[i]));
        Assert.True(max <= 2, $"max code difference {max}");

        // Guard: the map must change the render, or the comparison above proves nothing.
        var plain = Profile(withCurve: true);
        var without = new CpuRenderBackend().RenderRgb8(Negative(plain), s);
        int changed = 0;
        for (int i = 0; i < cpu.Length; i++)
            if (System.Math.Abs(cpu[i] - without[i]) > 5) changed++;
        Assert.True(changed > cpu.Length / 10, $"gain map changed only {changed} of {cpu.Length} codes");
    }

    /// <summary>A Float32 mask on the Stage 3 grid (W x H), values from <paramref name="f"/>(row, col).</summary>
    private static SemanticMask Mask(string name, Func<int, int, float> f, int width = W, int height = H)
    {
        var img = new SimpleImage(new DngRect(0, 0, height, width), 1, PixelType.Float32);
        var tile = img.GetTile(img.Bounds);
        var floats = tile.AsTypedSpan<float>();
        for (int r = 0; r < height; r++)
            for (int c = 0; c < width; c++)
                floats[(int)(tile.OffsetBytes(r, c, 0) / 4)] = f(r, c);
        img.WriteTile(tile);
        return new SemanticMask { Name = name, Image = img };
    }

    /// <summary>Masked RGB tables: a background table and two named tables, with masks on the Stage 3 grid.</summary>
    private static DngCameraProfile RgbTablesProfile(RgbTableComposite composite, bool encoded = false)
    {
        var p = Profile(withCurve: true);
        p.RgbTables = MaskedRgbTables.Create(composite,
        [
            Constant("", 0.2, 0.4, 0.6, encoded),
            Constant("sky", 0.9, 0.1, 0.1, encoded),
            Constant("person", 0.1, 0.8, 0.2, encoded),
        ]);
        return p;
    }

    private static RgbTable Constant(string name, double r, double g, double b, bool encoded = false)
    {
        var s = new ushort[17 * 17 * 17 * 3];
        for (int i = 0; i < s.Length / 3; i++)
        {
            s[i * 3] = (ushort)System.Math.Round(r * 65535);
            s[i * 3 + 1] = (ushort)System.Math.Round(g * 65535);
            s[i * 3 + 2] = (ushort)System.Math.Round(b * 65535);
        }
        return new RgbTable(name, 17, RgbTablePixelType.UInt16, encoded ? RgbTableGamma.Srgb : RgbTableGamma.Linear, encoded ? RgbTablePrimaries.Srgb : RgbTablePrimaries.ProPhoto,
            encoded ? RgbTableGamut.Extend : RgbTableGamut.Clip, s, []);
    }

    [Theory]
    [InlineData(RgbTableComposite.WeightedSum, false)]
    [InlineData(RgbTableComposite.Sequential, false)]
    [InlineData(RgbTableComposite.WeightedSum, true)]
    [InlineData(RgbTableComposite.Sequential, true)]
    public void Gpu_matches_cpu_with_masked_rgb_tables(RgbTableComposite composite, bool encoded)
    {
        var n = Negative(RgbTablesProfile(composite, encoded));
        n = new PreparedNegative
        {
            Stage3 = n.Stage3,
            Shared = n.Shared,
            Profile = n.Profile,
            UncroppedBounds = new DngRect(0, 0, H, W),
            SemanticMasks =
            [
                Mask("sky", (r, c) => c / (float)(W - 1)),
                Mask("person", (r, c) => r / (float)(H - 1)),
            ],
        };
        var s = new RenderSettings();
        var gpuBackend = new GpuRenderBackend(gpu.Pipeline);

        Assert.True(gpuBackend.CanRender(n, s));

        var cpu = new CpuRenderBackend().RenderRgb8(n, s);
        var dev = gpuBackend.RenderRgb8(n, s);

        int max = 0;
        for (int i = 0; i < cpu.Length; i++)
            max = System.Math.Max(max, System.Math.Abs(cpu[i] - dev[i]));
        Assert.True(max <= 2, $"max code difference {max}");

        // Guard: the tables must change the render, or the comparison above proves nothing.
        var plain = Negative(Profile(withCurve: true));
        var without = new CpuRenderBackend().RenderRgb8(plain, s);
        int changed = 0;
        for (int i = 0; i < cpu.Length; i++)
            if (System.Math.Abs(cpu[i] - without[i]) > 5) changed++;
        Assert.True(changed > cpu.Length / 10, $"RGB tables changed only {changed} of {cpu.Length} codes");
    }

    // Plan 2026-12-19 Task 6 (TODO gpu-rgb-tables-origin-test): the ActiveArea does not start at (0, 0), so the
    // render's frame and the mask coordinates carry an offset. The GPU must agree with the CPU, and the CPU with
    // the same negative at origin (0, 0).
    [Theory]
    [InlineData(RgbTableComposite.WeightedSum)]
    [InlineData(RgbTableComposite.Sequential)]
    public void Gpu_matches_cpu_with_masked_rgb_tables_off_origin(RgbTableComposite composite)
    {
        const int top = 24, left = 16;
        PreparedNegative Build(int t, int l)
        {
            var n = Negative(RgbTablesProfile(composite, encoded: false));
            return new PreparedNegative
            {
                Stage3 = n.Stage3,
                Shared = n.Shared,
                Profile = n.Profile,
                UncroppedBounds = new DngRect(t, l, t + H, l + W),
                Stage3OriginX = l,
                Stage3OriginY = t,
                SemanticMasks =
                [
                    Mask("sky", (r, c) => c / (float)(W - 1)),
                    Mask("person", (r, c) => r / (float)(H - 1)),
                ],
            };
        }

        var s = new RenderSettings();
        var gpuBackend = new GpuRenderBackend(gpu.Pipeline);
        var offOrigin = Build(top, left);
        Assert.True(gpuBackend.CanRender(offOrigin, s));

        var cpu = new CpuRenderBackend().RenderRgb8(offOrigin, s);
        var dev = gpuBackend.RenderRgb8(offOrigin, s);
        int max = 0;
        for (int i = 0; i < cpu.Length; i++) max = System.Math.Max(max, System.Math.Abs(cpu[i] - dev[i]));
        Assert.True(max <= 2, $"max code difference {max}");

        // The frame offset must not move the masks: the CPU render equals the one at origin (0, 0).
        Assert.Equal(new CpuRenderBackend().RenderRgb8(Build(0, 0), s), cpu);

        // Guard: the tables change the render.
        var without = new CpuRenderBackend().RenderRgb8(Negative(Profile(withCurve: true)), s);
        int changed = 0;
        for (int i = 0; i < cpu.Length; i++) if (System.Math.Abs(cpu[i] - without[i]) > 5) changed++;
        Assert.True(changed > cpu.Length / 10, $"RGB tables changed only {changed} of {cpu.Length} codes");
    }

    // The usual real file: a DefaultCrop inside the ActiveArea, so Stage 3 (the crop) is smaller than the frame the
    // masks are on, and the window has a crop offset as well as the ActiveArea origin.
    [Theory]
    [InlineData(RgbTableComposite.WeightedSum)]
    [InlineData(RgbTableComposite.Sequential)]
    public void Gpu_matches_cpu_with_masked_rgb_tables_with_a_crop_inside_the_frame(RgbTableComposite composite)
    {
        const int top = 24, left = 16, cropX = 5, cropY = 4, frameW = W + 10, frameH = H + 8;
        var n = Negative(RgbTablesProfile(composite, encoded: false));
        var cropped = new PreparedNegative
        {
            Stage3 = n.Stage3,
            Shared = n.Shared,
            Profile = n.Profile,
            UncroppedBounds = new DngRect(top, left, top + frameH, left + frameW),
            Stage3OriginX = left,
            Stage3OriginY = top,
            CropOffsetX = cropX,
            CropOffsetY = cropY,
            SemanticMasks =
            [
                Mask("sky", (r, c) => c / (float)(frameW - 1), frameW, frameH),
                Mask("person", (r, c) => r / (float)(frameH - 1), frameW, frameH),
            ],
        };

        var s = new RenderSettings();
        var gpuBackend = new GpuRenderBackend(gpu.Pipeline);
        Assert.True(gpuBackend.CanRender(cropped, s));
        var cpu = new CpuRenderBackend().RenderRgb8(cropped, s);
        var dev = gpuBackend.RenderRgb8(cropped, s);
        int max = 0;
        for (int i = 0; i < cpu.Length; i++) max = System.Math.Max(max, System.Math.Abs(cpu[i] - dev[i]));
        Assert.True(max <= 2, $"max code difference {max}");

        // The crop offset must move the masks: a render without it differs.
        var uncroppedOffset = new PreparedNegative
        {
            Stage3 = cropped.Stage3, Shared = cropped.Shared, Profile = cropped.Profile,
            UncroppedBounds = cropped.UncroppedBounds, Stage3OriginX = left, Stage3OriginY = top,
            SemanticMasks = cropped.SemanticMasks,
        };
        Assert.NotEqual(new CpuRenderBackend().RenderRgb8(uncroppedOffset, s), cpu);
    }

    /// <summary>A 3-D table (hue x sat x val) with hue shifts, saturation and value scales that vary by entry.</summary>
    private static HueSatMap Table(int hue, int sat, int val, float strength)
    {
        var data = new float[hue * sat * val * 3];
        for (int v = 0; v < val; v++)
            for (int h = 0; h < hue; h++)
                for (int t = 0; t < sat; t++)
                {
                    int e = ((v * hue + h) * sat + t) * 3;
                    data[e] = strength * 20f * MathF.Sin(h * 1.3f + v);             // hue shift, degrees
                    data[e + 1] = 1f + strength * 0.4f * MathF.Cos(t * 0.9f + h);   // saturation scale
                    data[e + 2] = 1f + strength * 0.25f * MathF.Sin(v * 1.7f + t);  // value scale
                }
        return new HueSatMap(hue, sat, val, data);
    }

    private static int MaxDifference(byte[] a, byte[] b)
    {
        int max = 0;
        for (int i = 0; i < a.Length; i++)
            max = System.Math.Max(max, System.Math.Abs(a[i] - b[i]));
        return max;
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 1)]
    [InlineData(true, 4)]
    public void Gpu_matches_cpu_with_a_look_table(bool withHueSatMap, int valDivisions)
    {
        var profile = Profile(withCurve: true);
        profile.LookTable = Table(12, 5, valDivisions, 1f);
        if (withHueSatMap) profile.Illuminants[0].HueSatMap = Table(6, 4, 1, 0.5f);
        var n = Negative(profile);
        var s = new RenderSettings();
        var gpuBackend = new GpuRenderBackend(gpu.Pipeline);

        Assert.True(gpuBackend.CanRender(n, s));
        var cpu = new CpuRenderBackend().RenderRgb8(n, s);
        var dev = gpuBackend.RenderRgb8(n, s);
        Assert.True(MaxDifference(cpu, dev) <= 2, $"max code difference {MaxDifference(cpu, dev)}");

        // Guard: the look table must change the render, or the comparison proves nothing.
        var plain = Profile(withCurve: true);
        if (withHueSatMap) plain.Illuminants[0].HueSatMap = Table(6, 4, 1, 0.5f);
        var without = new CpuRenderBackend().RenderRgb8(Negative(plain), s);
        int changed = 0;
        for (int i = 0; i < cpu.Length; i++)
            if (System.Math.Abs(cpu[i] - without[i]) > 5) changed++;
        Assert.True(changed > cpu.Length / 10, $"look table changed only {changed} of {cpu.Length} codes");
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Gpu_matches_cpu_with_a_creative_look(bool profileLook, bool withCurve)
    {
        var profile = Profile(withCurve: true);
        if (profileLook) profile.LookTable = Table(12, 5, 1, 0.5f);
        var n = Negative(profile);
        (double, double)[]? curve = withCurve ? [(0, 0), (0.1, 0.06), (0.5, 0.5), (0.9, 0.95), (1, 1)] : null;
        var s = new RenderSettings(Look: new CreativeLook("Test", Table(8, 4, 3, 1f), curve));
        var gpuBackend = new GpuRenderBackend(gpu.Pipeline);

        Assert.True(gpuBackend.CanRender(n, s));
        var cpu = new CpuRenderBackend().RenderRgb8(n, s);
        var dev = gpuBackend.RenderRgb8(n, s);
        Assert.True(MaxDifference(cpu, dev) <= 2, $"max code difference {MaxDifference(cpu, dev)}");
        // Guard: the look must change the render.
        Assert.True(MaxDifference(cpu, new CpuRenderBackend().RenderRgb8(n, new RenderSettings())) > 5);
    }

    [Fact]
    public void Gpu_declines_an_encoded_creative_look_table()
    {
        var linear = Table(8, 4, 3, 1f);
        var data = new float[linear.EntryCount * 3];
        linear.CopyTo(data);
        var table = new HueSatMap(8, 4, 3, data) { ValueEncoding = ProfileTableEncoding.Srgb };
        var s = new RenderSettings(Look: new CreativeLook("Test", table, null));
        Assert.False(new GpuRenderBackend(gpu.Pipeline).CanRender(Negative(Profile(withCurve: true)), s));
    }

    [Fact]
    public void Gpu_matches_cpu_with_a_linear_negative_exposure()
    {
        var n = Negative(Profile(withCurve: true));
        var s = new RenderSettings(Exposure: -1.5, LinearNegativeExposure: true);
        var cpu = new CpuRenderBackend().RenderRgb8(n, s);
        var dev = new GpuRenderBackend(gpu.Pipeline).RenderRgb8(n, s);
        Assert.True(MaxDifference(cpu, dev) <= 2, $"max code difference {MaxDifference(cpu, dev)}");
        Assert.True(MaxDifference(cpu, new CpuRenderBackend().RenderRgb8(n, new RenderSettings(Exposure: -1.5))) > 5);
    }

    /// <summary>
    /// A gain map runs on ProPhoto before exposure; with recovery its result above 1 must survive to the exposure
    /// (not be clipped per channel), on the CPU and the GPU alike.
    /// </summary>
    [Fact]
    public void Recovered_highlights_survive_a_gain_map()
    {
        var profile = Profile(withCurve: true);
        profile.SetGainMap(GainTableSource.Ifd0, GainMapFixture());
        var n = Negative(profile);
        var s = new RenderSettings(Exposure: -2.0, LinearNegativeExposure: true, RecoverHighlights: true);
        var cpu = new CpuRenderBackend().RenderRgb8(n, s);
        var clipped = new CpuRenderBackend().RenderRgb8(n, s with { RecoverHighlights = false });
        Assert.True(cpu.Max() > clipped.Max() + 20, $"recovered {cpu.Max()} clipped {clipped.Max()}");
        var dev = new GpuRenderBackend(gpu.Pipeline).RenderRgb8(n, s);
        Assert.True(MaxDifference(cpu, dev) <= 2, $"max code difference {MaxDifference(cpu, dev)}");
    }

    [Theory]
    [InlineData(1.0, false)]
    [InlineData(-1.5, true)]
    public void Gpu_matches_cpu_with_recovered_highlights(double ev, bool linear)
    {
        var n = Negative(Profile(withCurve: true));
        var s = new RenderSettings(Exposure: ev, LinearNegativeExposure: linear, RecoverHighlights: true);
        var cpu = new CpuRenderBackend().RenderRgb8(n, s);
        var dev = new GpuRenderBackend(gpu.Pipeline).RenderRgb8(n, s);
        Assert.True(MaxDifference(cpu, dev) <= 2, $"max code difference {MaxDifference(cpu, dev)}");
        Assert.True(MaxDifference(cpu, new CpuRenderBackend().RenderRgb8(n, s with { RecoverHighlights = false })) > 5);
    }

    [Theory]
    [InlineData(0.58)]
    [InlineData(-0.75)]
    public void Gpu_matches_cpu_with_a_render_exposure(double ev)
    {
        var n = Negative(Profile(withCurve: true));
        var s = new RenderSettings(Exposure: ev);
        var cpu = new CpuRenderBackend().RenderRgb8(n, s);
        var dev = new GpuRenderBackend(gpu.Pipeline).RenderRgb8(n, s);
        Assert.True(MaxDifference(cpu, dev) <= 2, $"max code difference {MaxDifference(cpu, dev)}");
        Assert.NotEqual(new CpuRenderBackend().RenderRgb8(n, new RenderSettings()), cpu);
    }

    [Fact]
    public void Gpu_accepts_hdr_and_declines_an_encoded_look_table()
    {
        var gpuBackend = new GpuRenderBackend(gpu.Pipeline);
        var s = new RenderSettings();

        Assert.True(gpuBackend.CanRender(Negative(Hdr(Profile(withCurve: true))), s));

        var look = Hdr(Profile(withCurve: true));
        look.LookTable = new HueSatMap(2, 2, 1, new float[12]) { ValueEncoding = ProfileTableEncoding.Srgb };
        var encoded = Negative(look);
        Assert.False(gpuBackend.CanRender(encoded, s));
        Assert.True(new CpuRenderBackend().CanRender(encoded, s));
        Assert.Throws<NotSupportedException>(() => gpuBackend.RenderRgb8(encoded, s));
        Assert.Throws<NotSupportedException>(() => gpuBackend.RenderRgb16(encoded, s));
        Assert.Throws<NotSupportedException>(() => gpuBackend.RenderLinear(encoded, s));
    }

    /// <summary>A Float32 transparency mask on the Stage 3 grid: opaque on the left, fading to clear on the right.</summary>
    private static SimpleImage TransparencyMask()
    {
        var img = new SimpleImage(new DngRect(0, 0, H, W), 1, PixelType.Float32);
        var tile = img.GetTile(img.Bounds);
        var floats = tile.AsTypedSpan<float>();
        for (int r = 0; r < H; r++)
            for (int c = 0; c < W; c++)
                floats[(int)(tile.OffsetBytes(r, c, 0) / 4)] = c < W / 2 ? 1f : 1f - (float)(c - W / 2) / (W / 2);
        img.WriteTile(tile);
        return img;
    }

    private static int MaxDifference16(ushort[] a, ushort[] b)
    {
        Assert.Equal(a.Length, b.Length);
        int max = 0;
        for (int i = 0; i < a.Length; i++)
            max = System.Math.Max(max, System.Math.Abs(a[i] - b[i]));
        return max;
    }

    // The 8-bit tolerance of two codes, on the 16-bit scale.
    private const int Tolerance16 = 2 * 257;

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void Gpu_16_bit_matches_cpu_16_bit(bool withCurve, bool withMask)
    {
        var n = new PreparedNegative
        {
            Stage3 = Stage3(),
            Shared = new DngShared(),
            Profile = Profile(withCurve),
            Mask = withMask ? TransparencyMask() : null,
        };
        var s = new RenderSettings();

        var cpu = new CpuRenderBackend().RenderRgb16(n, s);
        var dev = new GpuRenderBackend(gpu.Pipeline).RenderRgb16(n, s);

        int max = MaxDifference16(cpu, dev);
        Assert.True(max <= Tolerance16, $"max code difference {max}");

        if (withMask)
        {
            // Guard: the mask must change the render, or the masked case proves nothing.
            var unmasked = new GpuRenderBackend(gpu.Pipeline).RenderRgb16(Negative(Profile(withCurve)), s);
            Assert.True(MaxDifference16(dev, unmasked) > 10 * Tolerance16);
        }
    }

    [Fact]
    public void Gpu_16_bit_ramp_has_more_than_256_levels()
    {
        const int rampW = 4096;
        var img = new SimpleImage(new DngRect(0, 0, 1, rampW), 3, PixelType.Float32);
        var tile = img.GetTile(img.Bounds);
        var floats = tile.AsTypedSpan<float>();
        for (int c = 0; c < rampW; c++)
            for (uint p = 0; p < 3; p++)
                floats[(int)(tile.OffsetBytes(0, c, p) / 4)] = (float)c / (rampW - 1);
        img.WriteTile(tile);
        var n = new PreparedNegative { Stage3 = img, Shared = new DngShared(), Profile = Profile(withCurve: false) };

        var rgb = new GpuRenderBackend(gpu.Pipeline).RenderRgb16(n, new RenderSettings());

        var levels = new HashSet<ushort>();
        for (int i = 1; i < rgb.Length; i += 3) levels.Add(rgb[i]);
        Assert.True(levels.Count > 256, $"only {levels.Count} distinct green values");
    }

    private static DngCameraProfile Hdr(DngCameraProfile profile)
    {
        profile.DynamicRange = ProfileDynamicRange.HighDynamicRange;
        return profile;
    }

    private static PreparedNegative MaskedNegative(DngCameraProfile profile, SimpleImage? mask = null) => new()
    {
        Stage3 = Stage3(),
        Shared = new DngShared(),
        Profile = profile,
        Mask = mask,
        UncroppedBounds = new DngRect(0, 0, H, W),
        SemanticMasks =
        [
            Mask("sky", (r, c) => c / (float)(W - 1)),
            Mask("person", (r, c) => r / (float)(H - 1)),
        ],
    };

    /// <summary>The largest difference: absolute up to 1, relative to the first image above it.</summary>
    private static double MaxLinearDifference(SimpleImage a, SimpleImage b)
    {
        Assert.Equal(a.Bounds, b.Bounds);
        var x = a.Buffer.AsTypedSpan<float>();
        var y = b.Buffer.AsTypedSpan<float>();
        Assert.Equal(x.Length, y.Length);
        double max = 0;
        for (int i = 0; i < x.Length; i++)
        {
            Assert.True(float.IsFinite(y[i]), $"value {i} is {y[i]}");
            max = System.Math.Max(max, System.Math.Abs((double)x[i] - y[i]) / System.Math.Max(1.0, System.Math.Abs((double)x[i])));
        }
        return max;
    }

    private static float Max(SimpleImage a)
    {
        float max = float.MinValue;
        foreach (float v in a.Buffer.AsTypedSpan<float>()) max = System.Math.Max(max, v);
        return max;
    }

    // An HDR profile with one feature, the same profile without it, and the creative look if that is the feature.
    private static (DngCameraProfile With, DngCameraProfile Without, CreativeLook? Look) HdrFeature(string feature)
    {
        var with = Hdr(Profile(withCurve: true));
        var without = Hdr(Profile(withCurve: true));
        CreativeLook? look = null;
        switch (feature)
        {
            case "curve": without = Hdr(Profile(withCurve: false)); break;
            case "hue-sat-map": with.Illuminants[0].HueSatMap = Table(6, 4, 3, 1f); break;
            case "hue-sat-map-2d": with.Illuminants[0].HueSatMap = Table(6, 4, 1, 1f); break;
            case "look": with.LookTable = Table(12, 5, 4, 1f); break;
            case "creative-look": look = new CreativeLook("Test", Table(8, 4, 3, 1f), [(0, 0), (0.1, 0.06), (1, 1)]); break;
            case "gain-map": with.SetGainMap(GainTableSource.Ifd0, GainMapFixture()); break;
            case "rgb-weighted": with = Hdr(RgbTablesProfile(RgbTableComposite.WeightedSum)); break;
            case "rgb-sequential": with = Hdr(RgbTablesProfile(RgbTableComposite.Sequential)); break;
            case "rgb-weighted-encoded": with = Hdr(RgbTablesProfile(RgbTableComposite.WeightedSum, encoded: true)); break;
            case "rgb-sequential-encoded": with = Hdr(RgbTablesProfile(RgbTableComposite.Sequential, encoded: true)); break;
            default: throw new ArgumentOutOfRangeException(nameof(feature));
        }
        return (with, without, look);
    }

    // 5.5 stops take values past 16, where the overrange encoding itself passes 1.
    [Theory]
    [InlineData("curve", 1.5)]
    [InlineData("hue-sat-map", 1.5)]
    [InlineData("hue-sat-map-2d", 1.5)]
    [InlineData("look", 1.5)]
    [InlineData("creative-look", 1.5)]
    [InlineData("gain-map", 1.5)]
    [InlineData("rgb-weighted", 1.5)]
    [InlineData("rgb-sequential", 1.5)]
    [InlineData("rgb-weighted-encoded", 1.5)]
    [InlineData("rgb-sequential-encoded", 1.5)]
    [InlineData("curve", 5.5)]
    [InlineData("hue-sat-map", 5.5)]
    [InlineData("hue-sat-map-2d", 5.5)]
    [InlineData("look", 5.5)]
    [InlineData("creative-look", 5.5)]
    [InlineData("gain-map", 5.5)]
    [InlineData("rgb-weighted", 5.5)]
    [InlineData("rgb-sequential", 5.5)]
    [InlineData("rgb-weighted-encoded", 5.5)]
    [InlineData("rgb-sequential-encoded", 5.5)]
    public void Gpu_linear_matches_cpu_for_an_hdr_profile(string feature, double ev)
    {
        var (with, without, look) = HdrFeature(feature);
        var n = MaskedNegative(with);
        var s = new RenderSettings(Exposure: ev, Look: look);
        var gpuBackend = new GpuRenderBackend(gpu.Pipeline);
        var cpuBackend = new CpuRenderBackend();

        Assert.True(gpuBackend.CanRender(n, s));
        var cpu = cpuBackend.RenderLinear(n, s);
        double diff = MaxLinearDifference(cpu, gpuBackend.RenderLinear(n, s));
        Assert.True(diff < 1e-3, $"max difference {diff}");

        // Guards: the render has values above 1, and the feature changes it.
        Assert.True(Max(cpu) > 1.2f, $"max value {Max(cpu)}");
        var plain = cpuBackend.RenderLinear(MaskedNegative(without), s with { Look = null });
        Assert.True(MaxLinearDifference(cpu, plain) > 0.02);

        Assert.True(MaxDifference(cpuBackend.RenderRgb8(n, s), gpuBackend.RenderRgb8(n, s)) <= 2);
        int max16 = MaxDifference16(cpuBackend.RenderRgb16(n, s), gpuBackend.RenderRgb16(n, s));
        Assert.True(max16 <= Tolerance16, $"max 16-bit code difference {max16}");
    }

    [Fact]
    public void Gpu_ignores_highlight_recovery_for_an_hdr_profile()
    {
        var n = Negative(Hdr(Profile(withCurve: true)));
        var s = new RenderSettings(Exposure: 1.0);
        var gpuBackend = new GpuRenderBackend(gpu.Pipeline);
        Assert.Equal(0, MaxLinearDifference(gpuBackend.RenderLinear(n, s), gpuBackend.RenderLinear(n, s with { RecoverHighlights = true })));
    }

    [Fact]
    public void Gpu_quantizes_an_hdr_profile_with_a_transparency_mask_as_the_cpu_does()
    {
        var n = MaskedNegative(Hdr(Profile(withCurve: true)), TransparencyMask());
        var s = new RenderSettings(Exposure: 1.0);
        int max = MaxDifference16(new CpuRenderBackend().RenderRgb16(n, s), new GpuRenderBackend(gpu.Pipeline).RenderRgb16(n, s));
        Assert.True(max <= Tolerance16, $"max code difference {max}");
    }

    [Fact]
    public void Gpu_linear_matches_cpu_for_an_sdr_profile_and_keeps_the_bounds()
    {
        var source = Stage3();
        var moved = new SimpleImage(new DngRect(24, 16, 24 + H, 16 + W), 3, PixelType.Float32);
        source.Buffer.AsTypedSpan<float>().CopyTo(moved.Buffer.AsTypedSpan<float>());
        var n = new PreparedNegative { Stage3 = moved, Shared = new DngShared(), Profile = Profile(withCurve: true) };
        var s = new RenderSettings();

        var dev = new GpuRenderBackend(gpu.Pipeline).RenderLinear(n, s);

        Assert.Equal(moved.Bounds, dev.Bounds);
        double diff = MaxLinearDifference(new CpuRenderBackend().RenderLinear(n, s), dev);
        Assert.True(diff < 2e-5, $"max difference {diff}");
    }

    [Fact]
    public void Linear_output_does_not_need_tone_map_to_sdr()
    {
        var n = Negative(Hdr(Profile(withCurve: true)));
        var s = new RenderSettings(ToneMapToSdr: false);
        var gpuBackend = new GpuRenderBackend(gpu.Pipeline);

        Assert.False(gpuBackend.CanRender(n, s));
        Assert.Throws<NotSupportedException>(() => gpuBackend.RenderRgb8(n, s));
        Assert.Throws<NotSupportedException>(() => gpuBackend.RenderRgb16(n, s));
        double diff = MaxLinearDifference(new CpuRenderBackend().RenderLinear(n, s), gpuBackend.RenderLinear(n, s));
        Assert.True(diff < 1e-3, $"max difference {diff}");
    }
}
