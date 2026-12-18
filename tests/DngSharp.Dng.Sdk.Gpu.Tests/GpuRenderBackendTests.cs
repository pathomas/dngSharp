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

    [Fact]
    public void Gpu_declines_hdr_and_look_table()
    {
        var gpuBackend = new GpuRenderBackend(gpu.Pipeline);
        var s = new RenderSettings();

        var hdr = Profile(withCurve: true);
        hdr.DynamicRange = ProfileDynamicRange.HighDynamicRange;
        Assert.False(gpuBackend.CanRender(Negative(hdr), s));

        var look = Profile(withCurve: true);
        look.LookTable = new HueSatMap(2, 2, 1, new float[12]);
        Assert.False(gpuBackend.CanRender(Negative(look), s));

        Assert.True(new CpuRenderBackend().CanRender(Negative(hdr), s));
        Assert.Throws<NotSupportedException>(() => gpuBackend.RenderRgb8(Negative(hdr), s));
    }
}
