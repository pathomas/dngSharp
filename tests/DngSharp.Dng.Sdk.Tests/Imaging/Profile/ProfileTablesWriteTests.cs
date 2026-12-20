using System.Buffers.Binary;
using DngSharp.Dng.Sdk.Codecs;
using DngSharp.Dng.Sdk.Container;
using DngSharp.Dng.Sdk.Imaging.Profile;
using DngSharp.Dng.Sdk.IO;
using DngSharp.Dng.Sdk.Pipeline;
using DngSharp.Dng.Sdk.Render;
using DngSharp.Dng.Sdk.Tests.TestImages;
using DngSharp.Dng.Sdk.Tiff;
using DngSharp.Dng.Sdk.Writer;
using Xunit;

namespace DngSharp.Dng.Sdk.Tests.Imaging.Profile;

/// <summary>
/// G11: a profile's gain table map (ProfileGainTableMap2) and RGB tables (RGBTables) are written to
/// a .dcp and read back. The writer emits what the reader reads, in either byte order.
/// </summary>
public class ProfileTablesWriteTests
{
    /// <summary>A two-point Float32 gain map (gains 1 and 3), as in GainMapActiveAreaOriginTests.</summary>
    private static GainTableMap GainMap(bool bigEndian)
    {
        var tag = new byte[80 + 2 * 4];
        var span = tag.AsSpan();
        if (bigEndian)
        {
            BinaryPrimitives.WriteUInt32BigEndian(span[0..], 1);
            BinaryPrimitives.WriteUInt32BigEndian(span[4..], 2);
            BinaryPrimitives.WriteDoubleBigEndian(span[8..], 1.0);
            BinaryPrimitives.WriteDoubleBigEndian(span[16..], 1.0);
            BinaryPrimitives.WriteUInt32BigEndian(span[40..], 1);
            BinaryPrimitives.WriteUInt32BigEndian(span[64..], 3);
            BinaryPrimitives.WriteSingleBigEndian(span[68..], 1f);
            BinaryPrimitives.WriteSingleBigEndian(span[72..], 1f);
            BinaryPrimitives.WriteSingleBigEndian(span[76..], 4f);
            BinaryPrimitives.WriteSingleBigEndian(span[80..], 1f);
            BinaryPrimitives.WriteSingleBigEndian(span[84..], 3f);
        }
        else
        {
            BinaryPrimitives.WriteUInt32LittleEndian(span[0..], 1);
            BinaryPrimitives.WriteUInt32LittleEndian(span[4..], 2);
            BinaryPrimitives.WriteDoubleLittleEndian(span[8..], 1.0);
            BinaryPrimitives.WriteDoubleLittleEndian(span[16..], 1.0);
            BinaryPrimitives.WriteUInt32LittleEndian(span[40..], 1);
            BinaryPrimitives.WriteUInt32LittleEndian(span[64..], 3);
            BinaryPrimitives.WriteSingleLittleEndian(span[68..], 1f);
            BinaryPrimitives.WriteSingleLittleEndian(span[72..], 1f);
            BinaryPrimitives.WriteSingleLittleEndian(span[76..], 4f);
            BinaryPrimitives.WriteSingleLittleEndian(span[80..], 1f);
            BinaryPrimitives.WriteSingleLittleEndian(span[84..], 3f);
        }
        return GainTableMap.Parse(tag, version2: true, bigEndian)!;
    }

    private static RgbTable Table(string name)
    {
        var s = new ushort[2 * 2 * 2 * 3];
        for (int i = 0; i < s.Length; i++) s[i] = (ushort)(i * 1000);
        return new RgbTable(name, 2, RgbTablePixelType.UInt16, RgbTableGamma.Srgb, RgbTablePrimaries.Srgb,
            RgbTableGamut.Clip, s, []);
    }

    private static DngCameraProfile Profile(bool bigEndian)
    {
        var profile = new DngCameraProfile { Name = "Tables" };
        profile.Illuminants.Add(new CalibrationIlluminant
        {
            Kelvin = 6504,
            ColorMatrix = DngSharp.Dng.Sdk.Math.DngMatrix.Matrix3x3(0.5, 0, 0, 0, 1, 0, 0, 0, 1.25),
        });
        profile.SetGainMap(GainTableSource.CameraProfileIfd, GainMap(bigEndian));
        profile.RgbTables = MaskedRgbTables.Create(RgbTableComposite.Sequential, [Table(""), Table("sky")]);
        return profile;
    }

    private static DngCameraProfile RoundTrip(DngCameraProfile profile, bool bigEndian)
    {
        var memory = new MemoryStream();
        using (var ds = new DngStream(memory, bigEndian, leaveOpen: true))
            DcpProfileWriter.Write(ds, profile, bigEndian);
        return DcpProfileReader.Read(DngMemoryStream.Wrap(memory.ToArray()));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Gain_map_and_rgb_tables_round_trip_through_a_dcp(bool bigEndian)
    {
        var read = RoundTrip(Profile(bigEndian), bigEndian);

        Assert.NotNull(read.GainMap);
        Assert.Equal(2, read.GainMap!.PointsH);
        Assert.Equal(1f, read.GainMap.Entry(0, 0, 0));
        Assert.Equal(3f, read.GainMap.Entry(0, 1, 0));

        Assert.NotNull(read.RgbTables);
        Assert.Equal(RgbTableComposite.Sequential, read.RgbTables!.CompositeMethod);
        Assert.Equal(2, read.RgbTables.Tables.Count);
        Assert.Equal("sky", read.RgbTables.Tables[1].SemanticName);
        Assert.Equal(Table("").Samples, read.RgbTables.Tables[0].Samples);
    }

    [Fact]
    public void A_profile_without_the_tables_writes_neither_tag()
    {
        var profile = new DngCameraProfile { Name = "Plain" };
        profile.Illuminants.Add(new CalibrationIlluminant
        {
            Kelvin = 6504,
            ColorMatrix = DngSharp.Dng.Sdk.Math.DngMatrix.Matrix3x3(1, 0, 0, 0, 1, 0, 0, 0, 1),
        });

        var read = RoundTrip(profile, bigEndian: false);

        Assert.Null(read.GainMap);
        Assert.Null(read.RgbTables);
    }

    [Fact]
    public void Copy_with_rgb_tables_raises_a_version_1_4_file_to_1_7()
    {
        var dng = SyntheticDngBuilder.BuildGradientLeftToRightDng(64, 64);
        var profile = Profile(bigEndian: false);

        var copy = Copy(dng, profile);
        using var stream = DngMemoryStream.Wrap(copy);
        var container = DngContainer.Parse(stream);
        var version = container.TopLevelIfds[0].Find(DngTagCode.DNGVersion)!;
        var bytes = CameraProfileReader.ReadTagBytes(stream, version).Span;

        // Native: a profile with RGB tables (or a gain table map, or HDR) uses 1.7 features
        // (dng_camera_profile::Uses_1_7_Features), and the writer raises DNGVersion to 1.7.
        Assert.Equal(new byte[] { 1, 7, 0, 0 }, bytes.ToArray());
        Assert.NotNull(StripReader.ReadStage1(stream, container, Registry()).CameraProfile?.RgbTables);
    }

    [Theory]
    [InlineData(1, 5, 1, 7)]   // below 1.7: raised
    [InlineData(1, 6, 1, 7)]   // 1.6 is not enough for a profile with 1.7 features: raised
    [InlineData(1, 7, 1, 7)]   // exactly 1.7: kept
    public void Copy_with_rgb_tables_sets_the_version_boundary_correctly(byte major, byte minor, byte outMajor, byte outMinor)
    {
        var dng = SyntheticDngBuilder.BuildLinearRawDng(new ushort[64 * 64 * 3], 64, 64, planes: 3,
            dngVersion: new[] { major, minor, (byte)0, (byte)0 });

        var copy = Copy(dng, Profile(bigEndian: false));
        using var stream = DngMemoryStream.Wrap(copy);
        var container = DngContainer.Parse(stream);
        var bytes = CameraProfileReader.ReadTagBytes(stream, container.TopLevelIfds[0].Find(DngTagCode.DNGVersion)!).Span;

        Assert.Equal(new[] { outMajor, outMinor, (byte)0, (byte)0 }, bytes.ToArray());
    }

    [Fact]
    public void Copy_with_rgb_tables_keeps_a_newer_version()
    {
        var dng = SyntheticDngBuilder.BuildLinearRawDng(new ushort[64 * 64 * 3], 64, 64, planes: 3,
            dngVersion: new byte[] { 1, 7, 1, 0 });

        var copy = Copy(dng, Profile(bigEndian: false));
        Assert.Equal(new byte[] { 1, 7, 1, 0 }, VersionOf(copy));
    }

    private static byte[] VersionOf(byte[] file)
    {
        using var stream = DngMemoryStream.Wrap(file);
        var container = DngContainer.Parse(stream);
        return CameraProfileReader.ReadTagBytes(stream, container.TopLevelIfds[0].Find(DngTagCode.DNGVersion)!).ToArray();
    }

    private static DngCameraProfile PlainProfile(int illuminants = 1)
    {
        var profile = new DngCameraProfile { Name = "Plain" };
        double[] kelvins = [2856, 6504, 4000];
        for (int i = 0; i < illuminants; i++)
            profile.Illuminants.Add(new CalibrationIlluminant
            {
                Kelvin = kelvins[i],
                ColorMatrix = DngSharp.Dng.Sdk.Math.DngMatrix.Matrix3x3(1, 0, 0, 0, 1, 0, 0, 0, 1),
            });
        return profile;
    }

    // Native DNGVersion rules for a written profile (dng_image_writer.cpp WriteDNGWithMetadata):
    // Uses_1_7_Features (gain table map, RGB tables, HDR) -> 1.7; Uses_1_6_Features (triple illuminant) -> 1.6;
    // otherwise the version is not raised for the profile.
    [Fact]
    public void Copy_with_a_gain_table_map_profile_raises_to_1_7()
    {
        var profile = PlainProfile();
        profile.SetGainMap(GainTableSource.CameraProfileIfd, GainMap(bigEndian: false));
        Assert.Equal(new byte[] { 1, 7, 0, 0 }, VersionOf(Copy(SyntheticDngBuilder.BuildGradientLeftToRightDng(16, 16), profile)));
    }

    [Fact]
    public void Copy_with_an_hdr_profile_raises_to_1_7()
    {
        var profile = PlainProfile();
        profile.DynamicRange = ProfileDynamicRange.HighDynamicRange;
        Assert.Equal(new byte[] { 1, 7, 0, 0 }, VersionOf(Copy(SyntheticDngBuilder.BuildGradientLeftToRightDng(16, 16), profile)));
    }

    [Fact]
    public void Copy_with_rgb_tables_only_raises_to_1_7()
    {
        var profile = PlainProfile();
        profile.RgbTables = MaskedRgbTables.Create(RgbTableComposite.Sequential, [Table(""), Table("sky")]);
        Assert.Equal(new byte[] { 1, 7, 0, 0 }, VersionOf(Copy(SyntheticDngBuilder.BuildGradientLeftToRightDng(16, 16), profile)));
    }

    [Fact]
    public void Copy_with_three_illuminants_keeps_the_version_while_only_two_are_written()
    {
        // CameraProfileWriter writes illuminants 1 and 2 only (TODO triple-illuminant-profiles), so the copy is
        // not a triple-illuminant file and native would not raise its version for it.
        Assert.Equal(new byte[] { 1, 4, 0, 0 }, VersionOf(Copy(SyntheticDngBuilder.BuildGradientLeftToRightDng(16, 16), PlainProfile(3))));
    }

    [Fact]
    public void Copy_with_a_legacy_gain_map_keeps_the_version()
    {
        // A legacy (Raw IFD, 0xCD2D) gain map is not written by CameraProfileWriter, so it needs no 1.7.
        var profile = PlainProfile();
        profile.SetGainMap(GainTableSource.RawIfdLegacy, GainMap(bigEndian: false));
        Assert.Equal(new byte[] { 1, 4, 0, 0 }, VersionOf(Copy(SyntheticDngBuilder.BuildGradientLeftToRightDng(16, 16), profile)));
    }

    [Fact]
    public void Copy_with_a_replacement_profile_keeps_the_legacy_gain_table_map()
    {
        // The legacy ProfileGainTableMap (0xCD2D, DNG 1.6) belongs to the negative in native
        // (negative.HasProfileGainTableMap ()), not to the profile, so replacing the profile must not remove it.
        var payload = Enumerable.Range(0, 88).Select(i => (byte)i).ToArray();
        var dng = SyntheticDngBuilder.BuildLinearRawDng(new ushort[16 * 16 * 3], 16, 16, planes: 3,
            dngVersion: [1, 6, 0, 0],
            configureIfd: (ifd, be) => ifd.Entries.Add(TagBuilder.Undefined(DngTagCode.ProfileGainTableMap, payload)));

        var copy = Copy(dng, PlainProfile());
        using var stream = DngMemoryStream.Wrap(copy);
        var container = DngContainer.Parse(stream);
        var e = container.TopLevelIfds[0].Find(DngTagCode.ProfileGainTableMap);
        Assert.NotNull(e);
        Assert.Equal(payload, CameraProfileReader.ReadTagBytes(stream, e!).ToArray());
    }

    private static List<TiffIfdEntry> Ifd0Entries(byte[] file, DngTagCode tag)
    {
        using var stream = DngMemoryStream.Wrap(file);
        var container = DngContainer.Parse(stream);
        return container.TopLevelIfds[0].Entries.Where(e => e.Tag == tag).ToList();
    }

    [Fact]
    public void A_profile_gain_map_replaces_the_source_ifd0_maps()
    {
        // Native writes the negative's map only when the main profile wrote none (dng_image_writer.cpp,
        // !mainProfileDidWritePGTMtoMainIFD), so a copy with a profile gain map has one map: the profile's.
        var dng = SyntheticDngBuilder.BuildLinearRawDng(new ushort[16 * 16 * 3], 16, 16, planes: 3,
            dngVersion: [1, 7, 0, 0],
            configureIfd: (ifd, be) => ifd.Entries.Add(TagBuilder.Undefined(DngTagCode.ProfileGainTableMap, new byte[88])));
        var profile = PlainProfile();
        profile.SetGainMap(GainTableSource.CameraProfileIfd, GainMap(bigEndian: false));

        var copy = Copy(dng, profile);
        Assert.Empty(Ifd0Entries(copy, DngTagCode.ProfileGainTableMap));
        Assert.Single(Ifd0Entries(copy, DngTagCode.ProfileGainTableMap2));
    }

    [Fact]
    public void Without_a_profile_gain_map_the_source_ifd0_pgtm2_is_kept()
    {
        // A ProfileGainTableMap2 in IFD 0 is the negative's map in native (dng_negative.cpp), like 0xCD2D.
        var payload = GainMap(bigEndian: false).ToBytes(version2: true, bigEndian: false);
        var dng = SyntheticDngBuilder.BuildLinearRawDng(new ushort[16 * 16 * 3], 16, 16, planes: 3,
            dngVersion: [1, 7, 0, 0],
            configureIfd: (ifd, be) => ifd.Entries.Add(TagBuilder.Undefined(DngTagCode.ProfileGainTableMap2, payload)));

        var copy = Copy(dng, PlainProfile());
        var kept = Ifd0Entries(copy, DngTagCode.ProfileGainTableMap2);
        Assert.Single(kept);
        using var stream = DngMemoryStream.Wrap(copy);
        Assert.Equal(payload, CameraProfileReader.ReadTagBytes(stream, kept[0]).ToArray());
    }

    [Fact]
    public void Raising_the_version_writes_a_backward_version_above_the_source_version_as_its_effective_value()
    {
        // Native clamps a DNGBackwardVersion above DNGVersion down to DNGVersion (dng_shared.cpp): a 1.4 file with
        // backward 1.5 is effectively 1.4, and the copy must keep 1.4 when it raises DNGVersion.
        var dng = SyntheticDngBuilder.BuildLinearRawDng(new ushort[16 * 16 * 3], 16, 16, planes: 3,
            dngVersion: [1, 4, 0, 0],
            configureIfd: (ifd, be) =>
            {
                ifd.Entries.RemoveAll(e => e.Tag == DngTagCode.DNGBackwardVersion);
                ifd.Entries.Add(TagBuilder.Bytes(DngTagCode.DNGBackwardVersion, [1, 5, 0, 0]));
            });
        var copy = Copy(dng, Profile(bigEndian: false));

        var entries = Ifd0Entries(copy, DngTagCode.DNGBackwardVersion);
        Assert.Single(entries);
        using var stream = DngMemoryStream.Wrap(copy);
        Assert.Equal(new byte[] { 1, 4, 0, 0 }, CameraProfileReader.ReadTagBytes(stream, entries[0]).ToArray());
    }

    [Fact]
    public void A_source_version_below_1_0_clamps_the_backward_version_at_1_0()
    {
        // Native raises a DNGVersion below 1.0 to 1.0 first, then clamps DNGBackwardVersion to it (dng_shared.cpp).
        var dng = SyntheticDngBuilder.BuildLinearRawDng(new ushort[16 * 16 * 3], 16, 16, planes: 3,
            dngVersion: [0, 9, 0, 0],
            configureIfd: (ifd, be) =>
            {
                ifd.Entries.RemoveAll(e => e.Tag == DngTagCode.DNGBackwardVersion);
                ifd.Entries.Add(TagBuilder.Bytes(DngTagCode.DNGBackwardVersion, [1, 5, 0, 0]));
            });
        var copy = Copy(dng, Profile(bigEndian: false));

        var entries = Ifd0Entries(copy, DngTagCode.DNGBackwardVersion);
        Assert.Single(entries);
        using var stream = DngMemoryStream.Wrap(copy);
        Assert.Equal(new byte[] { 1, 0, 0, 0 }, CameraProfileReader.ReadTagBytes(stream, entries[0]).ToArray());
    }

    [Fact]
    public void Raising_the_version_replaces_a_zero_backward_version()
    {
        // Native reads DNGBackwardVersion 0.0.0.0 as absent (dng_shared.cpp: fDNGBackwardVersion == 0 takes the default).
        var dng = SyntheticDngBuilder.BuildLinearRawDng(new ushort[16 * 16 * 3], 16, 16, planes: 3,
            dngVersion: [1, 4, 0, 0],
            configureIfd: (ifd, be) =>
            {
                ifd.Entries.RemoveAll(e => e.Tag == DngTagCode.DNGBackwardVersion);
                ifd.Entries.Add(TagBuilder.Bytes(DngTagCode.DNGBackwardVersion, [0, 0, 0, 0]));
            });
        var copy = Copy(dng, Profile(bigEndian: false));

        using var stream = DngMemoryStream.Wrap(copy);
        var container = DngContainer.Parse(stream);
        var entries = container.TopLevelIfds[0].Entries.Where(x => x.Tag == DngTagCode.DNGBackwardVersion).ToList();
        Assert.Single(entries);
        Assert.Equal(new byte[] { 1, 4, 0, 0 }, CameraProfileReader.ReadTagBytes(stream, entries[0]).ToArray());
    }

    [Fact]
    public void Raising_the_version_keeps_the_effective_backward_version_when_the_tag_is_absent()
    {
        // Native reads a missing DNGBackwardVersion as DNGVersion & 0xFFFF0000 (dng_shared.cpp). Raising DNGVersion
        // alone would raise it too; the copy writes the source's effective backward version explicitly.
        var dng = SyntheticDngBuilder.BuildLinearRawDng(new ushort[16 * 16 * 3], 16, 16, planes: 3,
            dngVersion: [1, 4, 0, 0],
            configureIfd: (ifd, be) => ifd.Entries.RemoveAll(e => e.Tag == DngTagCode.DNGBackwardVersion));
        var copy = Copy(dng, Profile(bigEndian: false));

        Assert.Equal(new byte[] { 1, 7, 0, 0 }, VersionOf(copy));
        using var stream = DngMemoryStream.Wrap(copy);
        var container = DngContainer.Parse(stream);
        var backward = container.TopLevelIfds[0].Find(DngTagCode.DNGBackwardVersion);
        Assert.NotNull(backward);
        Assert.Equal(new byte[] { 1, 4, 0, 0 }, CameraProfileReader.ReadTagBytes(stream, backward!).ToArray());
    }

    [Fact]
    public void Copy_with_a_plain_profile_keeps_the_version()
    {
        Assert.Equal(new byte[] { 1, 4, 0, 0 }, VersionOf(Copy(SyntheticDngBuilder.BuildGradientLeftToRightDng(16, 16), PlainProfile(2))));
    }

    [Fact]
    public void Copy_of_sample_05_renders_identically_without_a_replacement()
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        var sample = Path.Combine(root, "dng_sdk_1_7_1", "sample_files", "05_PGTM2_unsigned8.dng");
        if (!File.Exists(sample)) return;

        var original = File.ReadAllBytes(sample);
        var copy = Copy(original, replace: null);

        Assert.Equal(Render(original), Render(copy));
    }

    private static byte[] Render(byte[] dng)
    {
        using var stream = DngMemoryStream.Wrap(dng);
        var container = DngContainer.Parse(stream);
        var prepared = DngRenderer.Prepare(stream, container, Registry());
        return DngRenderer.RenderRgb8(prepared, new RenderSettings());
    }

    private static CodecRegistry Registry()
    {
        var r = new CodecRegistry();
        r.Register(new DngSharp.Dng.Sdk.Codecs.UncompressedDecoder());
        r.Register(new DngSharp.Dng.Sdk.Codecs.DeflateDecoder());
        return r;
    }

    private static byte[] Copy(byte[] dng, DngCameraProfile? replace)
    {
        using var src = DngMemoryStream.Wrap(dng);
        var container = DngContainer.Parse(src);
        var memory = new MemoryStream();
        using (var dest = new DngStream(memory, container.Header.BigEndian, leaveOpen: true))
            DngCopier.Copy(src, container, dest, replace);
        return memory.ToArray();
    }
}
