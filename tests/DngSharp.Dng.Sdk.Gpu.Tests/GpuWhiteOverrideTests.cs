using DngSharp.Dng.Sdk.Color;
using DngSharp.Dng.Sdk.Imaging;
using DngSharp.Dng.Sdk.Imaging.Profile;
using DngSharp.Dng.Sdk.Math;
using DngSharp.Dng.Sdk.Metadata;
using DngSharp.Dng.Sdk.Pixels;
using DngSharp.Dng.Sdk.Primitives;
using DngSharp.Dng.Sdk.Render;
using Xunit;

namespace DngSharp.Dng.Sdk.Gpu.Tests;

public class GpuWhiteOverrideTests(GpuFixture gpu) : IClassFixture<GpuFixture>
{
    [Fact]
    public void Gpu_matches_cpu_with_a_white_override()
    {
        var n = Negative();
        var s = new RenderSettings { WhiteXy = new XyCoord(0.4369, 0.4041) };
        var backend = new GpuRenderBackend(gpu.Pipeline);
        Assert.True(backend.CanRender(n, s));

        var cpu = new CpuRenderBackend().RenderRgb8(n, s);
        var dev = backend.RenderRgb8(n, s);

        Assert.True(LargestDifference(cpu, dev) <= 2, $"max code difference {LargestDifference(cpu, dev)}");
        Assert.True(LargestDifference(backend.RenderRgb8(n, new RenderSettings()), dev) > 10);
    }

    [Fact]
    public void Gpu_matches_cpu_with_develop_sliders()
    {
        var n = Negative();
        var s = new DevelopSliders(20, -60, 50, 30, -20, 40, 10).Apply(n, new RenderSettings());
        var backend = new GpuRenderBackend(gpu.Pipeline);
        Assert.True(backend.CanRender(n, s));

        var cpu = new CpuRenderBackend().RenderRgb8(n, s);
        var dev = backend.RenderRgb8(n, s);

        Assert.True(LargestDifference(cpu, dev) <= 2, $"max code difference {LargestDifference(cpu, dev)}");
        Assert.True(LargestDifference(backend.RenderRgb8(n, new RenderSettings()), dev) > 10);
    }

    private static PreparedNegative Negative()
    {
        const int w = 96, h = 64;
        var img = new SimpleImage(new DngRect(0, 0, h, w), 3, PixelType.Float32);
        var tile = img.GetTile(img.Bounds);
        var floats = tile.AsTypedSpan<float>();
        for (int r = 0; r < h; r++)
            for (int c = 0; c < w; c++)
            {
                floats[(int)(tile.OffsetBytes(r, c, 0) / 4)] = (float)c / (w - 1);
                floats[(int)(tile.OffsetBytes(r, c, 1) / 4)] = (float)r / (h - 1);
                floats[(int)(tile.OffsetBytes(r, c, 2) / 4)] = 0.25f + 0.5f * (c * r % 7) / 6f;
            }
        img.WriteTile(tile);

        var profile = new DngCameraProfile();
        profile.Illuminants.Add(new CalibrationIlluminant
        {
            Kelvin = 2856, WhitePoint = XyCoord.StdA, HueSatMap = Map(30f),
            ColorMatrix = DngMatrix.Matrix3x3(0.95, -0.25, -0.05, -0.35, 1.2, 0.15, 0.0, 0.1, 0.6),
        });
        profile.Illuminants.Add(new CalibrationIlluminant
        {
            Kelvin = 6504, WhitePoint = XyCoord.D65, HueSatMap = Map(0f),
            ColorMatrix = DngMatrix.Matrix3x3(0.8, -0.15, -0.1, -0.45, 1.3, 0.1, -0.05, 0.15, 0.7),
        });
        var shared = new DngShared();
        shared.SetAsShotNeutral(DngVector.Of(0.55, 1.0, 0.68));
        return new PreparedNegative { Stage3 = img, Shared = shared, Profile = profile };
    }

    private static HueSatMap Map(float hueShift)
    {
        var data = new float[6 * 2 * 1 * 3];
        for (int i = 0; i < data.Length; i += 3)
        {
            data[i] = hueShift;
            data[i + 1] = 1f;
            data[i + 2] = 1f;
        }
        return new HueSatMap(6, 2, 1, data);
    }

    private static int LargestDifference(byte[] a, byte[] b)
    {
        Assert.Equal(a.Length, b.Length);
        int worst = 0;
        for (int i = 0; i < a.Length; i++) worst = System.Math.Max(worst, System.Math.Abs(a[i] - b[i]));
        return worst;
    }
}
