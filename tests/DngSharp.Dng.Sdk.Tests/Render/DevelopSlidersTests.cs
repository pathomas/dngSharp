using DngSharp.Dng.Sdk.Codecs;
using DngSharp.Dng.Sdk.Container;
using DngSharp.Dng.Sdk.Imaging.Profile;
using DngSharp.Dng.Sdk.IO;
using DngSharp.Dng.Sdk.Render;
using DngSharp.Dng.Sdk.Tests.TestImages;
using DngSharp.Dng.Sdk.Tiff;
using DngSharp.Dng.Sdk.Writer;

namespace DngSharp.Dng.Sdk.Tests.Render;

/// <summary>Lightroom's Basic-panel sliders as edits of a profile copy (issue #26; not native).</summary>
public class DevelopSlidersTests
{
    private static byte[] Xmp(string attributes, string body = "") => System.Text.Encoding.UTF8.GetBytes(
        "<x:xmpmeta xmlns:x=\"adobe:ns:meta/\"><rdf:RDF xmlns:rdf=\"http://www.w3.org/1999/02/22-rdf-syntax-ns#\">" +
        $"<rdf:Description rdf:about=\"\" xmlns:crs=\"http://ns.adobe.com/camera-raw-settings/1.0/\" {attributes}>{body}" +
        "</rdf:Description></rdf:RDF></x:xmpmeta>");

    private static PreparedNegative Prepare()
    {
        const int size = 8;
        var pixels = new ushort[size * size * 3];
        for (int i = 0; i < pixels.Length; i++) pixels[i] = (ushort)((i * 977 + (i % 3) * 13000) % 65536);
        using var stream = DngMemoryStream.Wrap(SyntheticDngBuilder.BuildLinearRawDng(pixels, size, size, 3));
        var registry = new CodecRegistry();
        registry.Register(new UncompressedDecoder());
        return DngRenderer.Prepare(stream, DngContainer.Parse(stream), registry);
    }

    private static DngCameraProfile With(PreparedNegative n, HueSatMap? look = null, ProfileDynamicRange range = ProfileDynamicRange.StandardDynamicRange)
    {
        var profile = n.Profile!.CopyForEdit();
        profile.LookTable = look;
        profile.DynamicRange = range;
        return profile;
    }

    // The slider's effect in sRGB gamma: what the edited curve gives where the base curve gives `gray`.
    private static double Tone(PreparedNegative n, DevelopSliders sliders, double gray)
    {
        var settings = new RenderSettings();
        var before = DngRenderer.BuildInputs(n, settings).ToneCurve;
        var after = DngRenderer.BuildInputs(n, sliders.Apply(n, settings)).ToneCurve;
        double low = 0, high = 1;
        for (int i = 0; i < 60; i++)
        {
            double mid = (low + high) / 2;
            if (Stage3Renderer.SrgbGamma(before(mid)) < gray) low = mid; else high = mid;
        }
        return Stage3Renderer.SrgbGamma(after(low));
    }

    [Fact]
    public void Sliders_are_read_from_attributes_and_elements_and_bad_ones_are_zero()
    {
        var packet = Xmp("crs:Contrast2012=\"+7\" crs:Highlights2012=\"-63\" crs:Whites2012=\"lots\" crs:Vibrance=\"15\" crs:HDREditMode=\"1\"",
            "<crs:Shadows2012>+57</crs:Shadows2012><crs:Blacks2012>NaN</crs:Blacks2012>");
        Assert.Equal(new DevelopSliders(Contrast: 7, Highlights: -63, Shadows: 57, Vibrance: 15), DevelopSliders.FromXmp(packet));
        Assert.True(DevelopSliders.IsHdrEdit(packet));
        Assert.Equal(new DevelopSliders(), DevelopSliders.FromXmp([]));
        Assert.False(DevelopSliders.IsHdrEdit(Xmp("crs:HDREditMode=\"0\"")));
    }

    [Fact]
    public void Zero_sliders_and_a_file_without_a_profile_leave_the_settings_alone()
    {
        var n = Prepare();
        var settings = new RenderSettings(Exposure: 1);
        Assert.Same(settings, new DevelopSliders().Apply(n, settings));
        var bare = new PreparedNegative { Stage3 = n.Stage3, Shared = n.Shared };
        Assert.Same(settings, new DevelopSliders(Shadows: 50, Vibrance: 50).Apply(bare, settings));
    }

    [Fact]
    public void Sliders_edit_a_copy_of_the_profile_in_use()
    {
        var n = Prepare();
        var chosen = With(n);
        var curve = chosen.ToneCurve;
        var result = new DevelopSliders(Shadows: 50, Saturation: 50).Apply(n, new RenderSettings(ProfileOverride: chosen));
        Assert.NotSame(chosen, result.ProfileOverride);
        Assert.Same(curve, chosen.ToneCurve);
        Assert.Null(chosen.LookTable);
        Assert.NotNull(result.ProfileOverride!.LookTable);
    }

    // Hand-computed from the published formula: shift = strength * slider * weight(gray), in sRGB gamma.
    [Theory]
    [InlineData("Shadows", 50, 0.437, 0.437 + 0.0983006 * 0.5)]        // the middle of the 0-0.874 hill
    [InlineData("Highlights", -100, 0.9305, 0.9305 - 0.0582406)]       // the middle of the 0.861-1 hill
    [InlineData("Highlights", -100, 0.5, 0.5)]                         // outside it
    [InlineData("Blacks", 100, 0.0, 0.124612)]
    [InlineData("Whites", -100, 1.0, 1 - 0.17029)]
    [InlineData("Contrast", 100, 0.798, 0.798)]                        // its pivot
    [InlineData("Contrast", 100, 0.399, 0.32799)]                      // 0.798 * 0.5^(2^0.36068)
    [InlineData("Blacks", 500, 0.0, 0.124612)]                         // out of range is clamped to 100
    public void Tone_sliders_shift_the_base_curve_as_published(string slider, double value, double gray, double expected)
    {
        var sliders = slider switch
        {
            "Shadows" => new DevelopSliders(Shadows: value),
            "Highlights" => new DevelopSliders(Highlights: value),
            "Blacks" => new DevelopSliders(Blacks: value),
            "Whites" => new DevelopSliders(Whites: value),
            _ => new DevelopSliders(Contrast: value),
        };
        Assert.Equal(expected, Tone(Prepare(), sliders, gray), 3);
    }

    [Fact]
    public void Extreme_sliders_keep_the_curve_rising()
    {
        var n = Prepare();
        foreach (int sign in new[] { 1, -1 })
        {
            var result = new DevelopSliders(100 * sign, -100, 100, -100 * sign, 100 * sign).Apply(n, new RenderSettings());
            var curve = result.ProfileOverride!.ToneCurve!;
            for (int i = 1; i < curve.Length; i++)
            {
                Assert.True(curve[i].Input > curve[i - 1].Input);
                Assert.True(curve[i].Output >= curve[i - 1].Output);
            }
            Assert.InRange(curve[^1].Output, 0.0, 1.0);
        }
    }

    [Fact]
    public void A_look_curve_runs_after_the_sliders()
    {
        var n = Prepare();
        var look = new CreativeLook("Test", null, [(0, 0), (0.5, 0.3), (1, 1)]);
        var sliders = new DevelopSliders(Shadows: 80);
        var plain = DngRenderer.BuildInputs(n, sliders.Apply(n, new RenderSettings())).ToneCurve;
        var looked = DngRenderer.BuildInputs(n, sliders.Apply(n, new RenderSettings(Look: look))).ToneCurve;
        foreach (double x in new[] { 0.02, 0.1, 0.4 })
        {
            double expected = SplineSolverTests.NaturalSpline([(0, 0), (0.5, 0.3), (1, 1)], Stage3Renderer.SrgbGamma(plain(x)));
            Assert.Equal(expected, Stage3Renderer.SrgbGamma(looked(x)), 6);
        }
    }

    [Fact]
    public void An_hdr_profile_takes_the_color_sliders_only()
    {
        var n = Prepare();
        var hdr = With(n, range: ProfileDynamicRange.HighDynamicRange);
        var settings = new RenderSettings(ProfileOverride: hdr);
        Assert.False(DevelopSliders.ToneApplies(n, settings));
        Assert.True(DevelopSliders.ColorApplies(n, settings));
        Assert.Same(settings, new DevelopSliders(Shadows: 50).Apply(n, settings));
        var result = new DevelopSliders(Shadows: 50, Saturation: 20).Apply(n, settings).ProfileOverride!;
        Assert.Same(hdr.ToneCurve, result.ToneCurve);
        Assert.NotNull(result.LookTable);
    }

    [Fact]
    public void Saturation_scales_the_look_table_and_keeps_its_nodes()
    {
        const int hues = 6, sats = 4, vals = 2;
        var data = new float[hues * sats * vals * 3];
        for (int i = 0; i < data.Length; i += 3) (data[i], data[i + 1], data[i + 2]) = (i % 7, 0.8f + i % 5 * 0.1f, 0.9f + i % 4 * 0.05f);
        var n = Prepare();
        var settings = new RenderSettings(ProfileOverride: With(n, new HueSatMap(hues, sats, vals, data)));
        var map = new DevelopSliders(Saturation: -40).Apply(n, settings).ProfileOverride!.LookTable!;
        var got = new float[map.HueDivisions * map.SatDivisions * map.ValDivisions * 3];
        map.CopyTo(got);

        int perHue = map.HueDivisions / hues, perSat = (map.SatDivisions - 1) / (sats - 1);
        for (int v = 0; v < vals; v++)
        for (int h = 0; h < hues; h++)
        for (int s = 0; s < sats; s++)
        {
            int from = ((v * hues + h) * sats + s) * 3, to = ((v * map.HueDivisions + h * perHue) * map.SatDivisions + s * perSat) * 3;
            Assert.Equal(data[from], got[to], 5);
            Assert.Equal(data[from + 1] * 0.6f, got[to + 1], 5);
            Assert.Equal(data[from + 2], got[to + 2], 5);
        }
    }

    [Fact]
    public void Vibrance_favors_weak_colors_and_spares_skin()
    {
        var n = Prepare();
        var map = new DevelopSliders(Vibrance: 100).Apply(n, new RenderSettings(ProfileOverride: With(n))).ProfileOverride!.LookTable!;
        var got = new float[map.HueDivisions * map.SatDivisions * map.ValDivisions * 3];
        map.CopyTo(got);
        float Scale(double hue, int sat) => got[((int)(hue / 360 * map.HueDivisions) * map.SatDivisions + sat) * 3 + 1];
        Assert.Equal(2.4f, Scale(200, 0), 4);
        Assert.Equal(1f, Scale(200, map.SatDivisions - 1), 4);
        Assert.True(Scale(200, 5) > Scale(200, 10));
        Assert.True(Scale(36, 5) < Scale(200, 5));
    }

    [Fact]
    public void Cli_xmp_develop_turns_on_the_whole_lightroom_edit()
    {
        var on = Cli.ParseOptions(["-xmp-develop", "in.dng"]);
        Assert.True(on.XmpDevelop && on.XmpExposure && on.XmpLook && on.LinearNegativeExposure && on.RecoverHighlights);
        Assert.False(Cli.ParseOptions(["-xmp-exposure", "-xmp-look", "in.dng"]).XmpDevelop);
    }
}
