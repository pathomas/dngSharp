using DngSharp.Dng.Sdk.Codecs;
using DngSharp.Dng.Sdk.Container;
using DngSharp.Dng.Sdk.Imaging;
using DngSharp.Dng.Sdk.Imaging.Profile;
using DngSharp.Dng.Sdk.IO;
using DngSharp.Dng.Sdk.Render;
using DngSharp.Dng.Sdk.Tests.TestImages;
using DngSharp.Dng.Sdk.Tiff;
using DngSharp.Dng.Sdk.Writer;

namespace DngSharp.Dng.Sdk.Tests.Render;

/// <summary>
/// Lightroom's creative look as an opt-in render setting. Native has no reference for this (no render code uses
/// dng_look_table), so the placement is this port's choice: the look table right after the profile's look table, and
/// the look's point curve after the base tone curve, on sRGB-gamma values (Lightroom's curves are drawn on 0-255).
/// </summary>
public class RenderLookTests
{
    private static PreparedNegative Prepare(string? xmp = null)
    {
        const int size = 8;
        var pixels = new ushort[size * size * 3];
        for (int i = 0; i < pixels.Length; i++) pixels[i] = (ushort)((i * 977 + (i % 3) * 13000) % 65536);
        var dng = SyntheticDngBuilder.BuildLinearRawDng(pixels, size, size, 3, configureIfd: (ifd, be) =>
        {
            if (xmp is not null) ifd.Entries.Add(TagBuilder.Undefined(DngTagCode.XMP, System.Text.Encoding.UTF8.GetBytes(xmp)));
        });
        using var stream = DngMemoryStream.Wrap(dng);
        var container = DngContainer.Parse(stream);
        var registry = new CodecRegistry();
        registry.Register(new UncompressedDecoder());
        return DngRenderer.Prepare(stream, container, registry);
    }

    private static HueSatMap Table(float hueShift, float satScale, float valScale)
    {
        var data = new float[6 * 4 * 2 * 3];
        for (int i = 0; i < data.Length; i += 3)
        {
            data[i] = hueShift * (1 + i % 4);
            data[i + 1] = satScale;
            data[i + 2] = valScale;
        }
        return new HueSatMap(6, 4, 2, data);
    }

    private static readonly (double, double)[] Curve255 = [(0, 0), (22, 16), (40, 35), (127, 127), (224, 230), (240, 246), (255, 255)];
    private static (double, double)[] Curve01 => Curve255.Select(p => (p.Item1 / 255.0, p.Item2 / 255.0)).ToArray();

    private static double SrgbLinear(double e) => e <= 0.04045 ? e / 12.92 : System.Math.Pow((e + 0.055) / 1.055, 2.4);

    [Fact]
    public void Look_curve_runs_after_the_base_tone_curve_on_srgb_values()
    {
        var n = Prepare();
        var baseInputs = DngRenderer.BuildInputs(n, new RenderSettings());
        var look = DngRenderer.BuildInputs(n, new RenderSettings(Look: new CreativeLook("Test", null, Curve01)));
        foreach (double x in new[] { 0.0, 0.001, 0.02, 0.1, 0.3, 0.6, 0.9, 1.0 })
        {
            // Expected from an independent natural spline, not the code under test.
            double expected = SrgbLinear(SplineSolverTests.NaturalSpline(Curve01, Stage3Renderer.SrgbGamma(baseInputs.ToneCurve(x))));
            Assert.Equal(expected, look.ToneCurve(x), 9);
            // The sampled points (used by the GPU) follow the same curve.
            Assert.Equal(expected, HdrToneMapper.EvaluateCurve(x, look.CurvePoints), 5);
        }
    }

    [Fact]
    public void Look_curve_is_left_out_for_an_hdr_profile()
    {
        var n = Prepare();
        var hdr = new DngSharp.Dng.Sdk.Imaging.Profile.DngCameraProfile { DynamicRange = ProfileDynamicRange.HighDynamicRange };
        hdr.Illuminants.Add(n.Profile!.Illuminants[0]);
        var a = DngRenderer.BuildInputs(n, new RenderSettings(ProfileOverride: hdr));
        var b = DngRenderer.BuildInputs(n, new RenderSettings(ProfileOverride: hdr, Look: new CreativeLook("Test", null, Curve01)));
        Assert.Equal(a.CurvePoints, b.CurvePoints);
        Assert.False(CreativeLook.CurveApplies(n, new RenderSettings(ProfileOverride: hdr)));
        Assert.True(CreativeLook.CurveApplies(n, new RenderSettings()));
    }

    [Fact]
    public void No_look_or_a_look_without_a_curve_keeps_the_base_tone()
    {
        var n = Prepare();
        var a = DngRenderer.BuildInputs(n, new RenderSettings());
        var b = DngRenderer.BuildInputs(n, new RenderSettings(Look: new CreativeLook("Test", Table(0, 1, 1), null)));
        Assert.Equal(a.CurvePoints, b.CurvePoints);
        Assert.Null(a.CreativeLookTable);
        Assert.NotNull(b.CreativeLookTable);
    }

    [Fact]
    public void Look_table_takes_the_profile_look_table_slot_when_alone()
    {
        var n = Prepare();
        var inp = DngRenderer.BuildInputs(n, new RenderSettings());
        var table = Table(0.5f, 1.3f, 0.8f);

        SimpleImage Render(HueSatMap? profileLook, HueSatMap? creative) => Stage3Renderer.Render(
            n.Stage3, inp.CameraToXyzD50, inp.BaselineExposure, toneCurve: inp.ToneCurve, hueSatMap: inp.HueSatMap,
            ramp: inp.Ramp, exposureTone: inp.ExposureTone, nativeSdrTone: true, lookTable: profileLook,
            creativeLookTable: creative);

        var asProfile = Render(table, null);
        var asCreative = Render(null, table);
        var none = Render(null, null);
        Assert.Equal(Pixels(asProfile), Pixels(asCreative));
        Assert.NotEqual(Pixels(none), Pixels(asCreative));

        // With both, the creative table also applies (after the profile's).
        var second = Table(1.0f, 1.0f, 1.0f);
        var both = Render(table, second);
        Assert.NotEqual(Pixels(asProfile), Pixels(both));
    }

    [Fact]
    public void Render_linear_applies_the_look_from_the_settings()
    {
        var n = Prepare();
        var plain = DngRenderer.RenderLinear(n, new RenderSettings());
        var looked = DngRenderer.RenderLinear(n, new RenderSettings(Look: new CreativeLook("Test", Table(0.5f, 1.3f, 0.8f), Curve01)));
        Assert.NotEqual(Pixels(plain), Pixels(looked));
    }

    private static float[] Pixels(SimpleImage img) => img.Buffer.AsTypedSpan<float>().ToArray();

    private static string LookXmp(string tablesAndLook) =>
        "<x:xmpmeta xmlns:x=\"adobe:ns:meta/\"><rdf:RDF xmlns:rdf=\"http://www.w3.org/1999/02/22-rdf-syntax-ns#\">" +
        "<rdf:Description rdf:about=\"\" xmlns:crs=\"http://ns.adobe.com/camera-raw-settings/1.0/\" " + tablesAndLook +
        "</rdf:Description></rdf:RDF></x:xmpmeta>";

    [Fact]
    public void Look_is_built_from_the_files_xmp()
    {
        var table = new XmpLookTable(Table(0.5f, 1.2f, 0.9f), 1.0, 1.0, 0);
        string digest = XmpBigTable.Digest(table);
        string curve = string.Concat(Curve255.Select(p => $"<rdf:li>{p.Item1}, {p.Item2}</rdf:li>"));
        var xmp = LookXmp($"crs:Table_{digest}=\"{XmpBigTable.EncodeLookTable(table)}\">" +
            $"<crs:Look><rdf:Description crs:Name=\"Adobe Color\"><crs:Parameters><rdf:Description crs:LookTable=\"{digest}\">" +
            $"<crs:ToneCurvePV2012><rdf:Seq>{curve}</rdf:Seq></crs:ToneCurvePV2012></rdf:Description></crs:Parameters></rdf:Description></crs:Look>");

        var n = Prepare(xmp);
        var look = CreativeLook.FromXmp(n.Xmp.Span, []);
        Assert.NotNull(look);
        Assert.Equal("Adobe Color", look!.Name);
        Assert.NotNull(look.Table);
        Assert.Equal(Curve01, look.ToneCurve);
        Assert.Null(look.MissingTableDigest);
    }

    [Fact]
    public void A_look_whose_table_is_not_found_keeps_its_curve_and_names_the_digest()
    {
        string digest = new('C', 32);
        var xmp = LookXmp($">" +
            $"<crs:Look><rdf:Description crs:Name=\"X\"><crs:Parameters><rdf:Description crs:LookTable=\"{digest}\">" +
            "<crs:ToneCurvePV2012><rdf:Seq><rdf:li>0, 0</rdf:li><rdf:li>128, 100</rdf:li><rdf:li>255, 255</rdf:li></rdf:Seq></crs:ToneCurvePV2012>" +
            "</rdf:Description></crs:Parameters></rdf:Description></crs:Look>");
        var look = CreativeLook.FromXmp(System.Text.Encoding.UTF8.GetBytes(xmp), [])!;
        Assert.Null(look.Table);
        Assert.Equal(digest, look.MissingTableDigest);
        Assert.NotNull(look.ToneCurve);
        Assert.Null(CreativeLook.FromXmp(System.Text.Encoding.UTF8.GetBytes(LookXmp("/>")), []));
    }

    [Fact]
    public void Cli_takes_xmp_look()
    {
        Assert.True(Cli.ParseOptions(["-xmp-look", "in.dng"]).XmpLook);
        Assert.False(Cli.ParseOptions(["in.dng"]).XmpLook);
    }
}
