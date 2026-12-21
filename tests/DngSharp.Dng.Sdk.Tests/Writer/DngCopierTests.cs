using DngSharp.Dng.Sdk.Codecs;
using DngSharp.Dng.Sdk.Container;
using DngSharp.Dng.Sdk.Color;
using DngSharp.Dng.Sdk.Hashing;
using DngSharp.Dng.Sdk.Imaging.Profile;
using DngSharp.Dng.Sdk.IO;
using DngSharp.Dng.Sdk.Math;
using DngSharp.Dng.Sdk.Pipeline;
using DngSharp.Dng.Sdk.Render;
using DngSharp.Dng.Sdk.Tests.TestImages;
using DngSharp.Dng.Sdk.Tiff;
using DngSharp.Dng.Sdk.Writer;

namespace DngSharp.Dng.Sdk.Tests.Writer;

public class DngCopierTests
{
    private static readonly string RepoRoot = Path.GetFullPath(Path.Combine(
        AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
    private static string SamplesDir => Path.Combine(RepoRoot, "dng_sdk_1_7_1", "sample_files");

    private static CodecRegistry Registry()
    {
        var r = new CodecRegistry();
        r.Register(new UncompressedDecoder());
        r.Register(new DeflateDecoder());
        return r;
    }

    private static byte[] Copy(byte[] dng, DngCameraProfile? replace = null)
    {
        using var src = DngMemoryStream.Wrap(dng);
        var container = DngContainer.Parse(src);
        var memory = new MemoryStream();
        using (var dest = new DngStream(memory, container.Header.BigEndian, leaveOpen: true))
            DngCopier.Copy(src, container, dest, replace);
        return memory.ToArray();
    }

    private static byte[] Stage1Bytes(byte[] dng)
    {
        using var stream = DngMemoryStream.Wrap(dng);
        var container = DngContainer.Parse(stream);
        var result = StripReader.ReadStage1(stream, container, Registry());
        return result.Stage1.GetTile(result.Stage1.Bounds).Memory.ToArray();
    }

    [Fact]
    public void Copy_preserves_stage1_pixels_single_strip()
    {
        var dng = SyntheticDngBuilder.BuildGradientLeftToRightDng(64, 64);
        Assert.Equal(Stage1Bytes(dng), Stage1Bytes(Copy(dng)));
    }

    [Fact]
    public void Copy_preserves_stage1_pixels_big_endian()
    {
        var dng = SyntheticDngBuilder.BuildGradientLeftToRightDng(40, 24, bigEndian: true);
        Assert.Equal(Stage1Bytes(dng), Stage1Bytes(Copy(dng)));
    }

    [Fact]
    public void Copy_preserves_stage1_pixels_for_multi_strip_sample()
    {
        var sample = Path.Combine(SamplesDir, "05_PGTM2_unsigned8.dng");
        if (!File.Exists(sample)) return;

        var dng = File.ReadAllBytes(sample);
        Assert.Equal(Stage1Bytes(dng), Stage1Bytes(Copy(dng)));
    }

    [Fact]
    public void Replace_profile_round_trips()
    {
        var dng = SyntheticDngBuilder.BuildGradientLeftToRightDng(64, 64);
        var replacement = new DngCameraProfile { Name = "Replaced" };
        replacement.Illuminants.Add(new CalibrationIlluminant
        {
            Kelvin = 6504,
            ColorMatrix = DngMatrix.Matrix3x3(0.5, 0, 0, 0, 1, 0, 0, 0, 1.25),
        });

        var copy = Copy(dng, replacement);
        using var stream = DngMemoryStream.Wrap(copy);
        var container = DngContainer.Parse(stream);
        var read = StripReader.ReadStage1(stream, container, Registry()).CameraProfile;

        Assert.NotNull(read);
        var m = read!.Illuminants[0].ColorMatrix!;
        Assert.Equal(0.5, m[0, 0], 4);
        Assert.Equal(1.25, m[2, 2], 4);
        Assert.Equal("Replaced", read.Name);
    }

    [Fact]
    public void Replace_profile_writes_the_calibration_signature_text()
    {
        var dng = SyntheticDngBuilder.BuildGradientLeftToRightDng(64, 64);
        var replacement = new DngCameraProfile { Name = "Signed", CalibrationSignatureText = "SIG-A" };
        replacement.Illuminants.Add(new CalibrationIlluminant
        {
            Kelvin = 6504,
            ColorMatrix = DngMatrix.Matrix3x3(0.5, 0, 0, 0, 1, 0, 0, 0, 1.25),
        });

        var copy = Copy(dng, replacement);
        using var stream = DngMemoryStream.Wrap(copy);
        var container = DngContainer.Parse(stream);
        var read = StripReader.ReadStage1(stream, container, Registry()).CameraProfile;

        Assert.NotNull(read);
        Assert.Equal("SIG-A", read!.CalibrationSignatureText);
        Assert.Equal(DngFingerprint.MD5("SIG-A"u8), read.CalibrationSignature);
    }

    [Fact]
    public void Copy_then_render_equals_profile_override()
    {
        var dng = SyntheticDngBuilder.BuildGradientLeftToRightDng(64, 64);
        var profile = new DngCameraProfile();
        profile.Illuminants.Add(new CalibrationIlluminant
        {
            // D65 as native reads it back from its EXIF code (21): 6500 K. A 6504 K profile would be
            // written as code 21 and read as 6500 K, so the two renders would use different temperatures.
            Kelvin = 6500,
            // The reader gives D65 its standard chromaticity; an in-memory profile must too, or the
            // renderer falls back to the Planckian point and the two paths differ.
            WhitePoint = XyCoord.D65,
            ColorMatrix = DngMatrix.Matrix3x3(0.5, 0, 0, 0, 1, 0, 0, 0, 1),
        });

        var viaOverride = Render(dng, new RenderSettings(ProfileOverride: profile));
        var viaCopy = Render(Copy(dng, profile), new RenderSettings());
        Assert.Equal(viaOverride, viaCopy);
    }

    [Fact]
    public void Copy_keeps_the_exif_ifd_readable()
    {
        var sample = Path.Combine(SamplesDir, "05_PGTM2_unsigned8.dng");
        if (!File.Exists(sample)) return;

        var dng = File.ReadAllBytes(sample);
        var copy = Copy(dng);
        var srcExif = ExifTags(dng);
        Assert.NotEmpty(srcExif);
        Assert.Equal(srcExif, ExifTags(copy));
    }

    /// <summary>Tags of the EXIF IFD of IFD 0 (empty when absent).</summary>
    private static List<ushort> ExifTags(byte[] file)
    {
        using var stream = DngMemoryStream.Wrap(file);
        var container = DngContainer.Parse(stream);
        var exif = container.TopLevelIfds[0].Find(DngSharp.Dng.Sdk.Tiff.DngTagCode.ExifIFD);
        if (exif is null) return [];
        var ifd = DngSharp.Dng.Sdk.Container.TiffIfd.Read(stream, container.Header.BigTiff, exif.GetScalarUInt(stream.BigEndian));
        return ifd.Entries.Select(e => (ushort)e.Tag).ToList();
    }

    // ── ExtraCameraProfiles: self-contained blocks (native dng_camera_profile_info::ParseExtended) ──

    private const uint ExtraProfilePlaceholder = 0xDEADBEEF;

    /// <summary>
    /// An extended camera profile block as native reads it: "II", magic 0x4352, the IFD offset (8) relative to
    /// the block, one ProfileName entry whose value is out of line at an offset relative to the block.
    /// </summary>
    private static byte[] ExtraProfileBlock(string name)
    {
        var text = System.Text.Encoding.ASCII.GetBytes(name + "\0");
        const int valueAt = 8 + 2 + 12 + 4;
        var b = new byte[valueAt + text.Length];
        b[0] = (byte)'I'; b[1] = (byte)'I';
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(2), 0x4352);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(4), 8);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(8), 1);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(10), (ushort)DngTagCode.ProfileName);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(12), 2); // ASCII
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(14), (uint)text.Length);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(18), valueAt);
        text.CopyTo(b, valueAt);
        return b;
    }

    /// <summary>A small DNG whose IFD 0 has one ExtraCameraProfiles pointer to a block appended at the end.</summary>
    private static byte[] DngWithExtraProfile(string name)
    {
        var pixels = SyntheticPixelPatterns.GradientLeftToRight(16, 16, 65535);
        var dng = SyntheticDngBuilder.BuildLinearRawDng(pixels, 16, 16, 3, configureIfd: (ifd, be) =>
            ifd.Entries.Add(TagBuilder.UInt32(DngTagCode.ExtraCameraProfiles, ExtraProfilePlaceholder, be)));
        int slot = IndexOfUInt32(dng, ExtraProfilePlaceholder);
        Assert.True(slot > 0, "placeholder not found");
        Assert.Equal(-1, IndexOfUInt32(dng, ExtraProfilePlaceholder, slot + 1));
        int blockAt = (dng.Length + 1) & ~1;
        var block = ExtraProfileBlock(name);
        var result = new byte[blockAt + block.Length];
        dng.CopyTo(result, 0);
        block.CopyTo(result, blockAt);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(slot), (uint)blockAt);
        return result;
    }

    private static int IndexOfUInt32(byte[] bytes, uint value, int from = 0)
    {
        for (int i = from; i + 4 <= bytes.Length; i++)
            if (System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(i)) == value) return i;
        return -1;
    }

    /// <summary>Reads ProfileName of each extra profile the way native does: from each block's own header.</summary>
    private static List<string> ExtraProfileNames(byte[] file)
    {
        using var stream = DngMemoryStream.Wrap(file);
        var container = DngContainer.Parse(stream);
        var entry = container.TopLevelIfds[0].Find(DngTagCode.ExtraCameraProfiles);
        var names = new List<string>();
        if (entry is null) return names;
        Assert.Equal(1u, entry.Count);
        long start = entry.GetScalarUInt(container.Header.BigEndian);
        var s = file.AsSpan();
        Assert.Equal((byte)'I', s[(int)start]);
        Assert.Equal(0x4352, System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(s[(int)(start + 2)..]));
        long ifd = start + System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(s[(int)(start + 4)..]);
        int count = System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(s[(int)ifd..]);
        for (int i = 0; i < count; i++)
        {
            int at = (int)ifd + 2 + i * 12;
            if (System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(s[at..]) != (ushort)DngTagCode.ProfileName) continue;
            int len = (int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(s[(at + 4)..]);
            long value = start + System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(s[(at + 8)..]);
            names.Add(System.Text.Encoding.ASCII.GetString(s.Slice((int)value, len - 1)));
        }
        return names;
    }

    [Fact]
    public void Copy_keeps_an_extra_camera_profile_block_readable()
    {
        var dng = DngWithExtraProfile("Extra Profile A");
        Assert.Equal(["Extra Profile A"], ExtraProfileNames(dng));

        var copy = Copy(dng);
        Assert.Equal(["Extra Profile A"], ExtraProfileNames(copy));
        Assert.Equal(Stage1Bytes(dng), Stage1Bytes(copy));
    }

    [Fact]
    public void Copy_of_sample_04_with_extra_camera_profiles_keeps_stage1()
    {
        var sample = Path.Combine(SamplesDir, "04_PGTM2_per_profile.dng");
        if (!File.Exists(sample)) return;

        var dng = File.ReadAllBytes(sample);
        Assert.Equal(Stage1Bytes(dng), Stage1Bytes(Copy(dng)));
    }

    // ── camera gains (white balance written as AnalogBalance and AsShotNeutral) ──

    private static byte[] CopyWithGains(byte[] dng, DngVector? gains)
    {
        using var src = DngMemoryStream.Wrap(dng);
        var container = DngContainer.Parse(src);
        var memory = new MemoryStream();
        using (var dest = new DngStream(memory, container.Header.BigEndian, leaveOpen: true))
            DngCopier.Copy(src, container, dest, replaceProfile: null, cameraGains: gains);
        return memory.ToArray();
    }

    private static DngSharp.Dng.Sdk.Metadata.DngShared SharedOf(byte[] dng)
    {
        using var stream = DngMemoryStream.Wrap(dng);
        var container = DngContainer.Parse(stream);
        return DngRenderer.Prepare(stream, container, Registry()).Shared;
    }

    /// <summary>3-plane LinearRaw, values at most 0.7 of white so a 1.25 gain stays below the clip.</summary>
    private static byte[] WhiteBalanceFixture(bool bigEndian, double[]? analogBalance, double[]? neutral, double[]? whiteXy)
    {
        const int w = 32, h = 16;
        var px = new ushort[w * h * 3];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int i = (y * w + x) * 3;
                px[i] = (ushort)(65535 * 0.7 * (x + 1) / w);
                px[i + 1] = (ushort)(65535 * 0.5 * (y + 1) / h);
                px[i + 2] = (ushort)(65535 * 0.6 * (x + y + 1) / (w + h));
            }
        return SyntheticDngBuilder.BuildLinearRawDng(px, w, h, 3, bigEndian, (ifd, be) =>
        {
            if (analogBalance is not null) ifd.Entries.Add(TagBuilder.URationalArray(DngTagCode.AnalogBalance, analogBalance, be));
            if (neutral is not null) ifd.Entries.Add(TagBuilder.URationalArray(DngTagCode.AsShotNeutral, neutral, be));
            if (whiteXy is not null) ifd.Entries.Add(TagBuilder.URationalArray(DngTagCode.AsShotWhiteXY, whiteXy, be));
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Copy_with_gains_divides_analog_balance_and_neutral(bool bigEndian)
    {
        var dng = WhiteBalanceFixture(bigEndian, [1, 1, 1], [0.5, 1, 0.6], null);
        var shared = SharedOf(CopyWithGains(dng, DngVector.Of(1.25, 1, 0.8)));

        Assert.NotNull(shared.AnalogBalance);
        Assert.Equal(0.8, shared.AnalogBalance![0], 6);
        Assert.Equal(1.0, shared.AnalogBalance[1], 6);
        Assert.Equal(1.25, shared.AnalogBalance[2], 6);
        Assert.NotNull(shared.AsShotNeutral);
        Assert.Equal(0.4, shared.AsShotNeutral![0], 6);
        Assert.Equal(1.0, shared.AsShotNeutral[1], 6);
        Assert.Equal(0.75, shared.AsShotNeutral[2], 6);
    }

    [Fact]
    public void Copy_with_gains_adds_analog_balance_when_absent()
    {
        var dng = WhiteBalanceFixture(false, null, [0.5, 1, 0.6], null);
        Assert.Null(SharedOf(dng).AnalogBalance);

        var shared = SharedOf(CopyWithGains(dng, DngVector.Of(1.25, 1, 0.8)));
        Assert.NotNull(shared.AnalogBalance);
        Assert.Equal(0.8, shared.AnalogBalance![0], 6);
        Assert.Equal(1.0, shared.AnalogBalance[1], 6);
        Assert.Equal(1.25, shared.AnalogBalance[2], 6);
    }

    [Fact]
    public void Copy_with_gains_leaves_as_shot_white_xy()
    {
        var dng = WhiteBalanceFixture(false, null, null, [0.3457, 0.3585]);
        var shared = SharedOf(CopyWithGains(dng, DngVector.Of(1.25, 1, 0.8)));

        Assert.Null(shared.AsShotNeutral);
        Assert.NotNull(shared.AsShotWhiteXy);
        Assert.Equal(0.3457, shared.AsShotWhiteXy!.Value.X, 4);
        Assert.Equal(0.3585, shared.AsShotWhiteXy.Value.Y, 4);
        Assert.Equal(0.8, shared.AnalogBalance![0], 6);
    }

    [Fact]
    public void Copy_with_unit_gains_is_byte_identical_to_copy_without()
    {
        var dng = WhiteBalanceFixture(false, [1, 1, 1], [0.5, 1, 0.6], null);
        Assert.Equal(CopyWithGains(dng, null), CopyWithGains(dng, DngVector.Of(1, 1, 1)));
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(-1.0)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void Copy_rejects_a_gain_that_is_not_finite_and_positive(double bad)
    {
        var dng = WhiteBalanceFixture(false, null, [0.5, 1, 0.6], null);
        Assert.Throws<ArgumentException>(() => CopyWithGains(dng, DngVector.Of(bad, 1, 1)));
    }

    [Fact]
    public void Copy_rejects_gains_whose_count_is_not_the_plane_count()
    {
        var dng = WhiteBalanceFixture(false, null, [0.5, 1, 0.6], null);
        Assert.Throws<ArgumentException>(() => CopyWithGains(dng, DngVector.Of(1.1, 1)));
    }

    // (1.25, 0.8): every gain above its camera-white ratio, so the exposure factor m is 1.
    // (1.25, 0.5) and (0.4, 1.3): a gain below its ratio, so m is not 1 (the white is renormalised).
    [Theory]
    [InlineData(false, 1.25, 0.8)]
    [InlineData(true, 1.25, 0.8)]
    [InlineData(false, 1.25, 0.5)]
    [InlineData(true, 0.4, 1.3)]
    public void Copy_with_gains_renders_as_the_gained_negative(bool withAnalogBalance, double red, double blue)
    {
        var dng = WhiteBalanceFixture(false, withAnalogBalance ? [0.9, 1, 1.1] : null, [0.5, 1, 0.6], null);
        var edits = new ProfileEdits(RedGain: red, BlueGain: blue);

        byte[] gained;
        using (var stream = DngMemoryStream.Wrap(dng))
        {
            var container = DngContainer.Parse(stream);
            var prepared = DngRenderer.Prepare(stream, container, Registry());
            gained = DngRenderer.RenderRgb8(edits.ApplyGains(prepared), new RenderSettings());
        }
        var viaCopy = Render(CopyWithGains(dng, edits.CameraGains(3)), new RenderSettings());

        Assert.Equal(gained.Length, viaCopy.Length);
        int worst = 0;
        for (int i = 0; i < gained.Length; i++) worst = System.Math.Max(worst, System.Math.Abs(gained[i] - viaCopy[i]));
        Assert.True(worst <= 1, $"largest code difference {worst}");
        Assert.NotEqual(Render(dng, new RenderSettings()), viaCopy); // the gains do change the render
    }

    /// <summary>IFD 0's RATIONAL values for a tag, read directly (null when absent).</summary>
    private static double[]? Rationals(byte[] file, DngTagCode tag)
    {
        using var stream = DngMemoryStream.Wrap(file);
        var container = DngContainer.Parse(stream);
        var e = container.TopLevelIfds[0].Find(tag);
        if (e is null) return null;
        Assert.Equal(TiffDataType.Rational, e.Type);
        var bytes = CameraProfileReader.ReadTagBytes(stream, e).ToArray();
        var v = new double[e.Count];
        for (int i = 0; i < v.Length; i++)
            v[i] = (double)BitConverter.ToUInt32(bytes, i * 8) / BitConverter.ToUInt32(bytes, i * 8 + 4);
        return v;
    }

    private static TiffEntryToWrite ShortArray(DngTagCode tag, ushort[] values, bool be) => TagBuilder.UInt16Array(tag, values, be);

    [Fact]
    public void Copy_with_gains_counts_the_cfa_colours_of_a_raw_image_in_ifd0()
    {
        // One sample per pixel in IFD 0 (a CFA layout), three CFA colours.
        var px = new ushort[16 * 16];
        var dng = SyntheticDngBuilder.BuildLinearRawDng(px, 16, 16, 1, configureIfd: (ifd, be) =>
            ifd.Entries.Add(TagBuilder.Bytes(DngTagCode.CFAPlaneColor, [0, 1, 2])));

        var copy = CopyWithGains(dng, DngVector.Of(1.25, 1, 0.8));
        Assert.Equal([0.8, 1.0, 1.25], Rationals(copy, DngTagCode.AnalogBalance)!.Select(v => System.Math.Round(v, 6)));
    }

    [Fact]
    public void Copy_with_gains_treats_a_non_positive_analog_balance_as_absent()
    {
        // Native SetAnalogBalance clears an AnalogBalance whose smallest entry is not positive.
        var dng = WhiteBalanceFixture(false, [1, 0, 1], [0.5, 1, 0.6], null);
        var copy = CopyWithGains(dng, DngVector.Of(1.25, 1, 0.8));
        Assert.Equal([0.8, 1.0, 1.25], Rationals(copy, DngTagCode.AnalogBalance)!.Select(v => System.Math.Round(v, 6)));
    }

    [Fact]
    public void Copy_with_gains_reads_tags_of_any_numeric_type_as_native_does()
    {
        // Native logs a warning for a type other than RATIONAL (CheckTagType) but still reads the values
        // (ParseVectorTag with TagValue_real64), so a SHORT AnalogBalance and an SRATIONAL neutral are used.
        var dng = SyntheticDngBuilder.BuildLinearRawDng(new ushort[16 * 16 * 3], 16, 16, 3, configureIfd: (ifd, be) =>
        {
            ifd.Entries.Add(ShortArray(DngTagCode.AnalogBalance, [2, 1, 2], be));
            ifd.Entries.Add(TagBuilder.SRationalArray(DngTagCode.AsShotNeutral, [0.5, 1, 0.6], be));
        });
        var copy = CopyWithGains(dng, DngVector.Of(1.25, 1, 0.8));
        Assert.Equal([1.6, 1.0, 2.5], Rationals(copy, DngTagCode.AnalogBalance)!.Select(v => System.Math.Round(v, 6)));
        Assert.Equal([0.4, 1.0, 0.75], Rationals(copy, DngTagCode.AsShotNeutral)!.Select(v => System.Math.Round(v, 6)));
    }

    [Fact]
    public void Copy_with_gains_takes_the_plane_count_from_color_matrix_1()
    {
        // Native sets the colour planes from ColorMatrix1's count / 3 (dng_shared.cpp). Without it the image is
        // monochrome: one plane, so three gains are refused.
        var dng = SyntheticDngBuilder.BuildLinearRawDng(new ushort[16 * 16 * 3], 16, 16, 3, configureIfd: (ifd, be) =>
            ifd.Entries.RemoveAll(e => e.Tag == DngTagCode.ColorMatrix1));
        Assert.Throws<ArgumentException>(() => CopyWithGains(dng, DngVector.Of(1.25, 1, 0.8)));
    }

    [Fact]
    public void Copy_with_gains_keeps_an_as_shot_neutral_native_ignores()
    {
        // Native ignores an AsShotNeutral whose count is not the colour count; the copy keeps it as it is.
        var dng = WhiteBalanceFixture(false, null, [0.5, 1], null);
        var copy = CopyWithGains(dng, DngVector.Of(1.25, 1, 0.8));
        Assert.Equal([0.5, 1.0], Rationals(copy, DngTagCode.AsShotNeutral)!.Select(v => System.Math.Round(v, 6)));
        Assert.Equal([0.8, 1.0, 1.25], Rationals(copy, DngTagCode.AnalogBalance)!.Select(v => System.Math.Round(v, 6)));
    }

    [Fact]
    public void Copy_with_gains_writes_a_neutral_with_a_negative_entry_as_signed()
    {
        // Native keeps a neutral whose largest entry is above 0 (SetCameraNeutral), negative entries included.
        var dng = SyntheticDngBuilder.BuildLinearRawDng(new ushort[16 * 16 * 3], 16, 16, 3, configureIfd: (ifd, be) =>
            ifd.Entries.Add(TagBuilder.SRationalArray(DngTagCode.AsShotNeutral, [-0.01, 1, 0.6], be)));
        var copy = CopyWithGains(dng, DngVector.Of(1.25, 1, 0.8));

        using var stream = DngMemoryStream.Wrap(copy);
        var container = DngContainer.Parse(stream);
        var e = container.TopLevelIfds[0].Find(DngTagCode.AsShotNeutral)!;
        Assert.Equal(TiffDataType.SRational, e.Type);
        var v = TiffValues.ToReal64(CameraProfileReader.ReadTagBytes(stream, e).Span, e.Type, (long)e.Count, container.Header.BigEndian)!;
        Assert.Equal([-0.008, 1.0, 0.75], v.Select(x => System.Math.Round(x, 6)));
    }

    [Fact]
    public void Copy_rejects_unit_gains_with_the_wrong_count()
    {
        var dng = WhiteBalanceFixture(false, null, [0.5, 1, 0.6], null);
        Assert.Throws<ArgumentException>(() => CopyWithGains(dng, DngVector.Of(1, 1)));
    }

    [Fact]
    public void Camera_gains_put_red_and_blue_on_planes_0_and_2()
    {
        var g = new ProfileEdits(RedGain: 1.2, BlueGain: 0.9).CameraGains(3);
        Assert.Equal(3, g.Count);
        Assert.Equal(1.2, g[0]);
        Assert.Equal(1.0, g[1]);
        Assert.Equal(0.9, g[2]);
    }

    private static byte[] Render(byte[] dng, RenderSettings settings)
    {
        using var stream = DngMemoryStream.Wrap(dng);
        var container = DngContainer.Parse(stream);
        var prepared = DngRenderer.Prepare(stream, container, Registry());
        return DngRenderer.RenderRgb8(prepared, settings);
    }
}
