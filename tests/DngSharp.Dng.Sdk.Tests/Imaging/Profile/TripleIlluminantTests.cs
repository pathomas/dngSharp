using DngSharp.Dng.Sdk.Codecs;
using DngSharp.Dng.Sdk.Color;
using DngSharp.Dng.Sdk.Container;
using DngSharp.Dng.Sdk.Imaging.Profile;
using DngSharp.Dng.Sdk.IO;
using DngSharp.Dng.Sdk.Math;
using DngSharp.Dng.Sdk.Pipeline;
using DngSharp.Dng.Sdk.Render;
using DngSharp.Dng.Sdk.Tests.TestImages;
using DngSharp.Dng.Sdk.Tiff;
using DngSharp.Dng.Sdk.Writer;

namespace DngSharp.Dng.Sdk.Tests.Imaging.Profile;

/// <summary>
/// TODO <c>triple-illuminant-profiles</c>: DNG 1.6 triple-illuminant profiles. Native uses the triple model when
/// illuminants 2 and 3 are both known and have a colour matrix (<c>dng_camera_profile::IlluminantModel</c>), and blends
/// three HueSatMaps by the white's position (<c>HueSatMapForWhite_Triple</c>, <c>CalculateTripleIlluminantWeights</c>,
/// <c>dng_hue_sat_map::Interpolate</c> with three maps).
/// </summary>
public class TripleIlluminantTests
{
    private static CodecRegistry Registry()
    {
        var r = new CodecRegistry();
        r.Register(new UncompressedDecoder());
        return r;
    }

    private static HueSatMap Map(float hueShift, float satScale = 1f)
    {
        var data = new float[6 * 2 * 1 * 3];
        for (int i = 0; i < data.Length; i += 3) { data[i] = hueShift; data[i + 1] = satScale; data[i + 2] = 1f; }
        return new HueSatMap(6, 2, 1, data);
    }

    private static DngCameraProfile Triple(HueSatMap? m1, HueSatMap? m2, HueSatMap? m3)
    {
        var p = new DngCameraProfile { Name = "triple" };
        p.Illuminants.Add(new CalibrationIlluminant { Kelvin = 2856, WhitePoint = XyCoord.StdA, ColorMatrix = DngMatrix.Matrix3x3(1.1, 0, 0, 0, 1, 0, 0, 0, 0.8), HueSatMap = m1 });
        p.Illuminants.Add(new CalibrationIlluminant { Kelvin = 6500, WhitePoint = XyCoord.D65, ColorMatrix = DngMatrix.Matrix3x3(0.9, 0, 0, 0, 1, 0, 0, 0, 1.2), HueSatMap = m2 });
        p.Illuminants.Add(new CalibrationIlluminant { Kelvin = 5000, WhitePoint = XyCoord.D50, ColorMatrix = DngMatrix.Identity3x3(), HueSatMap = m3 });
        return p;
    }

    private static DngCameraProfile ReadBack(DngCameraProfile profile)
    {
        var dng = SyntheticDngBuilder.BuildLinearRawDng(new ushort[8 * 8 * 3], 8, 8, 3, dngVersion: [1, 6, 0, 0], configureIfd: (ifd, be) =>
        {
            ifd.Entries.RemoveAll(e => e.Tag is DngTagCode.ColorMatrix1 or DngTagCode.CalibrationIlluminant1);
            ifd.Entries.AddRange(CameraProfileWriter.BuildEntries(profile, be));
        });
        using var stream = DngMemoryStream.Wrap(dng);
        var container = DngContainer.Parse(stream);
        return StripReader.ReadStage1(stream, container, Registry()).CameraProfile!;
    }

    [Fact]
    public void A_triple_profile_round_trips_with_three_illuminants_and_maps()
    {
        var read = ReadBack(Triple(Map(10f), Map(-10f), Map(25f)));
        Assert.Equal(3, read.Illuminants.Count);
        // Native reads the codes back as A 2850 K, D65 6500 K and D50 5000 K (NativeIlluminants).
        Assert.Equal([2850.0, 6500.0, 5000.0], read.Illuminants.Select(i => i.Kelvin));
        Assert.Equal(0.8, read.Illuminants[0].ColorMatrix![2, 2], 4);
        Assert.Equal(1.2, read.Illuminants[1].ColorMatrix![2, 2], 4);
        Assert.All(read.Illuminants, i => Assert.NotNull(i.HueSatMap));
    }

    private static DngCameraProfile ReadEntries(IEnumerable<TiffEntryToWrite> entries)
    {
        var dng = SyntheticDngBuilder.BuildLinearRawDng(new ushort[8 * 8 * 3], 8, 8, 3, dngVersion: [1, 6, 0, 0], configureIfd: (ifd, be) =>
        {
            ifd.Entries.RemoveAll(e => e.Tag is DngTagCode.ColorMatrix1 or DngTagCode.CalibrationIlluminant1);
            ifd.Entries.AddRange(entries);
        });
        using var stream = DngMemoryStream.Wrap(dng);
        var container = DngContainer.Parse(stream);
        return StripReader.ReadStage1(stream, container, Registry()).CameraProfile!;
    }

    [Fact]
    public void Matrices_use_one_illuminant_when_the_first_two_temperatures_are_equal()
    {
        // Native dng_color_spec: T1 == T2 means the single-illuminant model, even with ColorMatrix3.
        // Standard light C (19) and D65 (21) are both 6500 K but have different white points.
        var p = new DngCameraProfile();
        p.Illuminants.Add(new CalibrationIlluminant { Kelvin = 6500, LightSource = 19, WhitePoint = new XyCoord(0.310061, 0.316150), ColorMatrix = DngMatrix.Matrix3x3(1.1, 0, 0, 0, 1, 0, 0, 0, 0.8) });
        p.Illuminants.Add(new CalibrationIlluminant { Kelvin = 6500, LightSource = 21, WhitePoint = XyCoord.D65, ColorMatrix = DngMatrix.Matrix3x3(0.9, 0, 0, 0, 1, 0, 0, 0, 1.2) });
        p.Illuminants.Add(new CalibrationIlluminant { Kelvin = 2850, LightSource = 17, WhitePoint = XyCoord.StdA, ColorMatrix = DngMatrix.Identity3x3() });
        var m = CameraWhitePoint.FindXyzToCamera(p, new DngSharp.Dng.Sdk.Metadata.DngShared(), XyCoord.D55).ColorMatrix;
        Assert.Equal(1.1, m[0, 0], 9);
        Assert.Equal(0.8, m[2, 2], 9);
    }

    [Fact]
    public void Color_matrix_3_without_calibration_illuminant_3_gives_triple_matrices_and_dual_maps()
    {
        // Native: dng_color_spec uses the triple matrices on ColorMatrix3 alone (light 3 unknown: white D50), while
        // IlluminantModel stays 2 for the hue/sat maps because illuminant 3 is unknown.
        var entries = CameraProfileWriter.BuildEntries(Triple(Map(30f), Map(-20f), Map(5f)), false)
            .Where(e => e.Tag != DngTagCode.CalibrationIlluminant3).ToList();
        var read = ReadEntries(entries);
        Assert.Equal(3, read.Illuminants.Count);
        Assert.Equal(0u, read.Illuminants[2].LightSource);

        var white = new XyCoord(0.36, 0.37);
        var shared = new DngSharp.Dng.Sdk.Metadata.DngShared();
        var dualOnly = new DngCameraProfile();
        dualOnly.Illuminants.Add(read.Illuminants[0]);
        dualOnly.Illuminants.Add(read.Illuminants[1]);
        Assert.NotEqual(CameraWhitePoint.FindXyzToCamera(dualOnly, shared, white).ColorMatrix[0, 0],
            CameraWhitePoint.FindXyzToCamera(read, shared, white).ColorMatrix[0, 0], 6);

        double kelvin = DngSharp.Dng.Sdk.Color.Cct.CctRobertson.XyToTemperatureTint(white).Kelvin;
        var maps = CameraColorMatrix.ResolveHueSatMap(read, kelvin, white)!;
        var dualMaps = CameraColorMatrix.ResolveHueSatMap(dualOnly, kelvin, white)!;
        var a = new float[maps.EntryCount * 3];
        var b = new float[dualMaps.EntryCount * 3];
        maps.CopyTo(a);
        dualMaps.CopyTo(b);
        Assert.Equal(b, a);
    }

    [Fact]
    public void The_writer_writes_illuminant_3_only_for_the_triple_model()
    {
        // Native writes the third illuminant only when IlluminantModel is 3 (dng_image_writer.cpp).
        var p = Triple(null, null, null);
        p.Illuminants[2].LightSource = 0;
        p.Illuminants[2].Kelvin = 0;
        var entries = CameraProfileWriter.BuildEntries(p, false);
        Assert.DoesNotContain(entries, e => e.Tag is DngTagCode.ColorMatrix3 or DngTagCode.CalibrationIlluminant3);
    }

    [Fact]
    public void Light_source_codes_round_trip_even_when_temperatures_match()
    {
        // D55 (20) and standard light B (18) are both 5500 K; a temperature-only mapping would write both as one code,
        // which native rejects for a triple profile (the three illuminants must be distinct).
        var p = new DngCameraProfile { Name = "codes" };
        p.Illuminants.Add(new CalibrationIlluminant { Kelvin = 5500, LightSource = 20, WhitePoint = XyCoord.D55, ColorMatrix = DngMatrix.Matrix3x3(1.1, 0, 0, 0, 1, 0, 0, 0, 0.8) });
        p.Illuminants.Add(new CalibrationIlluminant { Kelvin = 5500, LightSource = 18, WhitePoint = new XyCoord(0.348483, 0.351747), ColorMatrix = DngMatrix.Matrix3x3(0.9, 0, 0, 0, 1, 0, 0, 0, 1.2) });
        p.Illuminants.Add(new CalibrationIlluminant { Kelvin = 2850, LightSource = 17, WhitePoint = XyCoord.StdA, ColorMatrix = DngMatrix.Identity3x3() });
        var read = ReadBack(p);
        Assert.Equal(new uint?[] { 20, 18, 17 }, read.Illuminants.Select(i => i.LightSource));

        // A profile built in memory (no code) is matched on temperature and white point.
        foreach (var ill in p.Illuminants) ill.LightSource = null;
        Assert.Equal(new uint?[] { 20, 18, 17 }, ReadBack(p).Illuminants.Select(i => i.LightSource));
    }

    [Fact]
    public void A_third_illuminant_is_ignored_without_a_second()
    {
        // Port leniency: native rejects a profile with ColorMatrix3 but no ColorMatrix2 (dng_camera_profile IsValid);
        // the port keeps the file usable with its first illuminant.
        var dng = SyntheticDngBuilder.BuildLinearRawDng(new ushort[8 * 8 * 3], 8, 8, 3, dngVersion: [1, 6, 0, 0], configureIfd: (ifd, be) =>
        {
            ifd.Entries.Add(TagBuilder.UInt16(DngTagCode.CalibrationIlluminant3, 23, be));
            ifd.Entries.Add(TagBuilder.SRationalArray(DngTagCode.ColorMatrix3, [1, 0, 0, 0, 1, 0, 0, 0, 1], be));
        });
        using var stream = DngMemoryStream.Wrap(dng);
        var container = DngContainer.Parse(stream);
        Assert.Single(StripReader.ReadStage1(stream, container, Registry()).CameraProfile!.Illuminants);
    }

    [Fact]
    public void Three_way_interpolate_uses_native_float_weights()
    {
        var m = HueSatMap.Interpolate(Map(10f, 1.2f), Map(-20f, 0.8f), Map(40f, 1.0f), 0.2, 0.3);
        float w1 = 0.2f, w2 = 0.3f, w3 = 1.0f - (w1 + w2);
        var deltas = new float[m.EntryCount * 3];
        m.CopyTo(deltas);
        Assert.Equal(w1 * 10f + w2 * -20f + w3 * 40f, deltas[0]);
        Assert.Equal(w1 * 1.2f + w2 * 0.8f + w3 * 1.0f, deltas[1]);

        // A weight of 1 returns that table.
        var only2 = HueSatMap.Interpolate(Map(10f), Map(-20f), Map(40f), 0.0, 1.0);
        only2.CopyTo(deltas);
        Assert.Equal(-20f, deltas[0]);
    }

    [Fact]
    public void A_triple_hue_sat_map_is_blended_by_native_triple_weights()
    {
        var px = new ushort[48 * 16 * 3];
        for (int y = 0; y < 16; y++)
            for (int x = 0; x < 48; x++)
            {
                int i = (y * 48 + x) * 3;
                double t = 2 * System.Math.PI * x / 48, v = 0.2 + 0.4 * y / 16;
                px[i] = (ushort)(65535 * v * (0.6 + 0.4 * System.Math.Cos(t)));
                px[i + 1] = (ushort)(65535 * v * (0.6 + 0.4 * System.Math.Cos(t - 2.1)));
                px[i + 2] = (ushort)(65535 * v * (0.6 + 0.4 * System.Math.Cos(t + 2.1)));
            }
        var dng = SyntheticDngBuilder.BuildLinearRawDng(px, 48, 16, 3, configureIfd: (ifd, be) =>
            ifd.Entries.Add(TagBuilder.URationalArray(DngTagCode.AsShotNeutral, [1.0, 1.0, 0.75], be)));

        using var stream = DngMemoryStream.Wrap(dng);
        var container = DngContainer.Parse(stream);
        var prepared = DngRenderer.Prepare(stream, container, Registry());

        var (m1, m2, m3) = (Map(30f), Map(-20f), Map(5f));
        var triple = Triple(m1, m2, m3);
        var rendered = DngRenderer.RenderRgb8(prepared, new RenderSettings(ProfileOverride: triple));

        var white = Stage3Renderer.ResolveWhiteXy(triple, prepared.Shared)!.Value;
        var (w1, w2, _) = CameraWhitePoint.TripleIlluminantWeights(white, triple.Illuminants[0], triple.Illuminants[1], triple.Illuminants[2]);
        var blended = HueSatMap.Interpolate(m1, m2, m3, w1, w2);
        var expectedProfile = Triple(blended, blended, blended);
        var expected = DngRenderer.RenderRgb8(prepared, new RenderSettings(ProfileOverride: expectedProfile));

        int worst = 0;
        for (int i = 0; i < expected.Length; i++) worst = System.Math.Max(worst, System.Math.Abs(expected[i] - rendered[i]));
        Assert.True(worst <= 1, $"largest code difference {worst} (weights {w1:F3}, {w2:F3})");

        // The blend matters: table 1 alone gives a different render.
        var only1 = DngRenderer.RenderRgb8(prepared, new RenderSettings(ProfileOverride: Triple(m1, m1, m1)));
        Assert.NotEqual(only1, rendered);
    }

    [Fact]
    public void A_copy_with_a_triple_profile_says_dng_1_6()
    {
        var dng = SyntheticDngBuilder.BuildGradientLeftToRightDng(16, 16);
        using var src = DngMemoryStream.Wrap(dng);
        var container = DngContainer.Parse(src);
        var memory = new MemoryStream();
        using (var dest = new DngStream(memory, container.Header.BigEndian, leaveOpen: true))
            DngCopier.Copy(src, container, dest, Triple(null, null, null));
        using var stream = DngMemoryStream.Wrap(memory.ToArray());
        var copy = DngContainer.Parse(stream);
        Assert.Equal(new byte[] { 1, 6, 0, 0 },
            CameraProfileReader.ReadTagBytes(stream, copy.TopLevelIfds[0].Find(DngTagCode.DNGVersion)!).ToArray());
    }
}
