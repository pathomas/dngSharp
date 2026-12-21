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
    /// Opt-in (not native): a negative exposure darkens linearly. The ramp's white becomes 2^-exposure and the
    /// negative-exposure tone, which keeps white at white, is off.
    /// </summary>
    [Theory]
    [InlineData(-1.0)]
    [InlineData(-3.27)]
    public void Linear_negative_exposure_moves_the_ramp_white(double ev)
    {
        var n = Prepare();
        var native = DngRenderer.BuildInputs(n, new RenderSettings(Exposure: ev));
        var linear = DngRenderer.BuildInputs(n, new RenderSettings(Exposure: ev, LinearNegativeExposure: true));

        Assert.False(native.ExposureTone.IsNop);
        Assert.True(linear.ExposureTone.IsNop);
        double white = System.Math.Pow(2.0, -(ev + n.Shared.BaselineExposure));
        Assert.Equal(1.0 / (white - linear.Ramp.Black), linear.Ramp.Slope, 9);
        Assert.Equal(native.Ramp.Black, linear.Ramp.Black, 12);
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(0.58)]
    public void Linear_negative_exposure_changes_nothing_without_a_negative_exposure(double ev)
    {
        var n = Prepare();
        var native = DngRenderer.BuildInputs(n, new RenderSettings(Exposure: ev));
        var linear = DngRenderer.BuildInputs(n, new RenderSettings(Exposure: ev, LinearNegativeExposure: true));
        Assert.Equal(native.Ramp.Slope, linear.Ramp.Slope);
        Assert.Equal(native.Ramp.Black, linear.Ramp.Black);
        Assert.Equal(native.ExposureTone.IsNop, linear.ExposureTone.IsNop);
    }

    /// <summary>
    /// Full render of white (1.0) and of values above it (3.0): native's tone keeps white near white; the linear mode
    /// darkens it, and both clip above-white values to the same output as white (camera-white clip, as native).
    /// </summary>
    [Fact]
    public void Linear_negative_exposure_darkens_white_and_still_clips_above_it()
    {
        var n = Prepare();
        var img = new DngSharp.Dng.Sdk.Imaging.SimpleImage(n.Stage3.Bounds, 3u, DngSharp.Dng.Sdk.Pixels.PixelType.Float32);
        var tile = img.GetTile(img.Bounds);
        var f = tile.AsTypedSpan<float>();
        for (int r = 0; r < (int)img.Bounds.H; r++)
            for (int c = 0; c < (int)img.Bounds.W; c++)
                for (uint p = 0; p < 3; p++)
                    f[(int)(tile.OffsetBytes(r, c, p) / 4)] = c == 1 ? 3.0f : 1.0f;
        img.WriteTile(tile);
        var bright = n.WithStage3(img);

        static float At(DngSharp.Dng.Sdk.Imaging.SimpleImage o, int c)
        {
            var t = o.GetTile(o.Bounds);
            return t.AsTypedSpan<float>()[(int)(t.OffsetBytes(0, c, 1) / 4)];
        }
        var native = DngRenderer.RenderLinear(bright, new RenderSettings(Exposure: -2.0));
        var linear = DngRenderer.RenderLinear(bright, new RenderSettings(Exposure: -2.0, LinearNegativeExposure: true));
        Assert.True(At(native, 0) > 0.9f, $"native white {At(native, 0)}");
        Assert.True(At(linear, 0) < 0.6f, $"linear white {At(linear, 0)}");
        Assert.Equal(At(native, 0), At(native, 1), 6);
        Assert.Equal(At(linear, 0), At(linear, 1), 6);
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
        Assert.False(fromXmp.LinearNegativeExposure);
        Assert.True(Cli.ParseOptions(["-linear-exposure", "in.dng"]).LinearNegativeExposure);
    }
}
