using DngSharp.Dng.Sdk.Codecs;
using DngSharp.Dng.Sdk.Container;
using DngSharp.Dng.Sdk.IO;
using DngSharp.Dng.Sdk.Render;
using DngSharp.Dng.Sdk.Tests.TestImages;
using DngSharp.Dng.Sdk.Tiff;
using DngSharp.Dng.Sdk.Writer;

namespace DngSharp.Dng.Sdk.Tests.Render;

/// <summary>
/// Native <c>dng_render::SetExposure</c>: a render exposure added to the total baseline exposure for the exposure ramp
/// and the negative-exposure tone (<c>exposure = fParams.Exposure () + fBaselineExposure</c>, dng_render.cpp). The
/// gain-map weight keeps the baseline exposure alone. The test renders take it from Lightroom's crs:Exposure2012.
/// </summary>
public class RenderExposureTests
{
    private const string CrsNamespace = "http://ns.adobe.com/camera-raw-settings/1.0/";

    private static PreparedNegative Prepare(string? xmp = null)
    {
        var dng = SyntheticDngBuilder.BuildLinearRawDng(new ushort[8 * 8 * 3], 8, 8, 3, configureIfd: (ifd, be) =>
        {
            if (xmp is not null) ifd.Entries.Add(TagBuilder.Undefined(DngTagCode.XMP, System.Text.Encoding.UTF8.GetBytes(xmp)));
        });
        using var stream = DngMemoryStream.Wrap(dng);
        var container = DngContainer.Parse(stream);
        var registry = new CodecRegistry();
        registry.Register(new UncompressedDecoder());
        return DngRenderer.Prepare(stream, container, registry);
    }

    private static string CrsXmp(string exposure) =>
        "<x:xmpmeta xmlns:x=\"adobe:ns:meta/\"><rdf:RDF xmlns:rdf=\"http://www.w3.org/1999/02/22-rdf-syntax-ns#\">" +
        $"<rdf:Description rdf:about=\"\" xmlns:crs=\"{CrsNamespace}\" crs:ProcessVersion=\"15.4\" crs:Exposure2012=\"{exposure}\"/>" +
        "</rdf:RDF></x:xmpmeta>";

    [Theory]
    [InlineData(1.0)]
    [InlineData(-1.0)]
    [InlineData(0.58)]
    public void Render_exposure_adds_to_the_baseline_exposure_for_ramp_and_tone(double ev)
    {
        var withSetting = Prepare();
        var raised = Prepare();
        raised.Shared.BaselineExposure += ev;

        var a = DngRenderer.BuildInputs(withSetting, new RenderSettings(Exposure: ev));
        var b = DngRenderer.BuildInputs(raised, new RenderSettings());
        Assert.Equal(b.Ramp.Slope, a.Ramp.Slope, 12);
        Assert.Equal(b.Ramp.Black, a.Ramp.Black, 12);
        Assert.Equal(b.ExposureTone.IsNop, a.ExposureTone.IsNop);
        Assert.Equal(b.ExposureTone.Slope, a.ExposureTone.Slope, 12);

        // The gain-map weight (native pow (2, fBaselineExposure)) does not include the render exposure.
        Assert.Equal(withSetting.Shared.BaselineExposure, a.BaselineExposure, 12);
    }

    [Fact]
    public void Zero_exposure_changes_nothing()
    {
        var n = Prepare();
        var a = DngRenderer.BuildInputs(n, new RenderSettings());
        var b = DngRenderer.BuildInputs(n, new RenderSettings(Exposure: 0.0));
        Assert.Equal(a.Ramp.Slope, b.Ramp.Slope);
        Assert.Equal(a.ExposureTone.Slope, b.ExposureTone.Slope);
    }

    [Theory]
    [InlineData("+0.58", 0.58)]
    [InlineData("-1.25", -1.25)]
    [InlineData("0", 0.0)]
    public void Xmp_exposure_2012_is_read(string value, double expected)
    {
        var e = DngRenderer.XmpExposure2012(System.Text.Encoding.UTF8.GetBytes(CrsXmp(value)));
        Assert.NotNull(e);
        Assert.Equal(expected, e!.Value, 12);
    }

    [Fact]
    public void Xmp_exposure_2012_as_an_element_is_read()
    {
        var xmp = "<x:xmpmeta xmlns:x=\"adobe:ns:meta/\"><rdf:RDF xmlns:rdf=\"http://www.w3.org/1999/02/22-rdf-syntax-ns#\">" +
                  $"<rdf:Description rdf:about=\"\" xmlns:c=\"{CrsNamespace}\"><c:Exposure2012>-0.40</c:Exposure2012></rdf:Description>" +
                  "</rdf:RDF></x:xmpmeta>";
        Assert.Equal(-0.40, DngRenderer.XmpExposure2012(System.Text.Encoding.UTF8.GetBytes(xmp))!.Value, 12);
    }

    [Theory]
    [InlineData("")]
    [InlineData("abc")]
    public void Unreadable_exposure_is_null(string value) =>
        Assert.Null(DngRenderer.XmpExposure2012(System.Text.Encoding.UTF8.GetBytes(CrsXmp(value))));

    [Fact]
    public void Missing_or_broken_xmp_gives_no_exposure()
    {
        Assert.Null(Prepare().XmpExposure2012);
        Assert.Null(Prepare(CrsXmp("+1.0").Replace("</x:xmpmeta>", "")).XmpExposure2012);
    }

    [Fact]
    public void Prepare_reads_the_files_exposure_2012()
    {
        Assert.Equal(0.58, Prepare(CrsXmp("+0.58")).XmpExposure2012!.Value, 12);
    }

    /// <summary>
    /// Opt-in (not native): a negative exposure as a linear gain before the ramp, so values above white in a float
    /// (HDR merge) negative come back under it instead of clipping first. The ramp's white becomes 2^-exposure and the
    /// negative-exposure tone is off.
    /// </summary>
    [Theory]
    [InlineData(-1.0)]
    [InlineData(-3.27)]
    public void Scale_before_clipping_moves_the_ramp_white_for_a_negative_exposure(double ev)
    {
        var n = Prepare();
        var native = DngRenderer.BuildInputs(n, new RenderSettings(Exposure: ev));
        var scaled = DngRenderer.BuildInputs(n, new RenderSettings(Exposure: ev, ScaleBeforeClipping: true));

        Assert.False(native.ExposureTone.IsNop);
        Assert.True(scaled.ExposureTone.IsNop);
        double white = System.Math.Pow(2.0, -(ev + n.Shared.BaselineExposure));
        Assert.Equal(1.0 / (white - scaled.Ramp.Black), scaled.Ramp.Slope, 9);
        Assert.Equal(native.Ramp.Black, scaled.Ramp.Black, 12);
        Assert.True(scaled.Ramp.Slope < native.Ramp.Slope);
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(0.58)]
    public void Scale_before_clipping_changes_nothing_without_a_negative_exposure(double ev)
    {
        var n = Prepare();
        var native = DngRenderer.BuildInputs(n, new RenderSettings(Exposure: ev));
        var scaled = DngRenderer.BuildInputs(n, new RenderSettings(Exposure: ev, ScaleBeforeClipping: true));
        Assert.Equal(native.Ramp.Slope, scaled.Ramp.Slope);
        Assert.Equal(native.ExposureTone.IsNop, scaled.ExposureTone.IsNop);
    }

    [Fact]
    public void Scale_before_clipping_keeps_highlights_above_white()
    {
        var n = Prepare();
        var scaled = DngRenderer.BuildInputs(n, new RenderSettings(Exposure: -2.0, ScaleBeforeClipping: true));
        var native = DngRenderer.BuildInputs(n, new RenderSettings(Exposure: -2.0));
        // A value at twice the white point: native clips it to the same output as white; the scaled ramp does not.
        double w = System.Math.Pow(2.0, -n.Shared.BaselineExposure);
        Assert.Equal(native.Ramp.Evaluate(w), native.Ramp.Evaluate(2 * w), 9);
        Assert.True(scaled.Ramp.Evaluate(2 * w) > scaled.Ramp.Evaluate(w) + 0.1);
    }

    [Fact]
    public void Cli_takes_an_exposure_or_the_xmp_exposure()
    {
        var fixedEv = Cli.ParseOptions(["-exposure", "-0.5", "in.dng"]);
        Assert.Equal(-0.5, fixedEv.Exposure, 12);
        Assert.False(fixedEv.XmpExposure);

        var fromXmp = Cli.ParseOptions(["-xmp-exposure", "in.dng"]);
        Assert.True(fromXmp.XmpExposure);
        Assert.Equal(0.0, fromXmp.Exposure);
        Assert.False(fromXmp.ScaleBeforeClipping);
        Assert.True(Cli.ParseOptions(["-scale-before-clipping", "in.dng"]).ScaleBeforeClipping);
    }
}
