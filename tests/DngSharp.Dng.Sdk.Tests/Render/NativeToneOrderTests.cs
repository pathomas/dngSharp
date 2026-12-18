using DngSharp.Dng.Sdk.Codecs;
using DngSharp.Dng.Sdk.Container;
using DngSharp.Dng.Sdk.IO;
using DngSharp.Dng.Sdk.Imaging.Profile;
using DngSharp.Dng.Sdk.Pipeline;
using DngSharp.Dng.Sdk.Render;
using DngSharp.Dng.Sdk.Tests.TestImages;

namespace DngSharp.Dng.Sdk.Tests.Render;

public class NativeToneOrderTests
{
    [Fact]
    public void RgbTone_applies_curve_to_max_and_min_and_interpolates_middle()
    {
        // Curve x^2. Max 0.8 -> 0.64, min 0.2 -> 0.04. Middle 0.4 sits at (0.4-0.2)/(0.8-0.2)
        // of the way between them: 0.04 + 0.6 * (1/3) = 0.24. Per-channel would give 0.16.
        double r = 0.8, g = 0.4, b = 0.2;
        Stage3Renderer.RgbTone(ref r, ref g, ref b, x => x * x);
        Assert.Equal(0.64, r, 9);
        Assert.Equal(0.24, g, 9);
        Assert.Equal(0.04, b, 9);
    }

    [Fact]
    public void RgbTone_identity_curve_is_a_no_op_for_in_range_values()
    {
        double r = 0.9, g = 0.3, b = 0.6;
        Stage3Renderer.RgbTone(ref r, ref g, ref b, x => x);
        Assert.Equal(0.9, r, 9);
        Assert.Equal(0.3, g, 9);
        Assert.Equal(0.6, b, 9);
    }

    [Fact]
    public void RgbTone_grey_stays_neutral_and_nan_is_finite()
    {
        double r = 0.5, g = 0.5, b = 0.5;
        Stage3Renderer.RgbTone(ref r, ref g, ref b, x => x * 0.5);
        Assert.Equal(0.25, r, 9);
        Assert.Equal(r, g, 9);
        Assert.Equal(r, b, 9);

        double nan = double.NaN, z = 0.2, w = 0.3;
        Stage3Renderer.RgbTone(ref nan, ref z, ref w, x => x);
        Assert.True(double.IsFinite(nan));
    }

    [Fact]
    public void Hdr_render_is_unchanged_by_the_native_tone_order()
    {
        // HDR output keeps the legacy order: the profile curve is applied per channel
        // after the output matrix, exactly as Stage3Renderer.Render does by default.
        var pixels = new ushort[32 * 32 * 3];
        for (int i = 0; i < pixels.Length; i++) pixels[i] = (ushort)(i % 96 * 600);
        var dng = SyntheticDngBuilder.BuildLinearRawDng(pixels, 32, 32, planes: 3);

        var stream = DngMemoryStream.Wrap(dng);
        var container = DngContainer.Parse(stream);
        var registry = new CodecRegistry();
        registry.Register(new UncompressedDecoder());
        var prepared = DngRenderer.Prepare(stream, container, registry);

        var curve = new[] { (0.0, 0.0), (0.5, 0.8), (1.0, 1.0) };
        var profile = new DngCameraProfile { ToneCurve = curve };
        profile.Illuminants.Add(new CalibrationIlluminant
        {
            Kelvin = 6500,
            ColorMatrix = DngSharp.Dng.Sdk.Math.DngMatrix.Matrix3x3(1, 0, 0, 0, 1, 0, 0, 0, 1),
        });

        var hdr = DngRenderer.RenderLinear(prepared, new RenderSettings(ToneMapToSdr: false, ProfileOverride: profile));

        var camToXyz = Stage3Renderer.ResolveCameraToXyzD50(profile, prepared.Shared);
        var legacy = Stage3Renderer.Render(prepared.Stage3, camToXyz, prepared.Shared.BaselineExposure,
            toneCurve: x => HdrToneMapper.EvaluateCurve(x, curve));

        var a = hdr.GetTile(hdr.Bounds).Memory.ToArray();
        var b = legacy.GetTile(legacy.Bounds).Memory.ToArray();
        Assert.Equal(b, a);
    }
}
