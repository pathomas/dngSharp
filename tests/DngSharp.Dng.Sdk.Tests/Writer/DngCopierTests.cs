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

    private static byte[] Render(byte[] dng, RenderSettings settings)
    {
        using var stream = DngMemoryStream.Wrap(dng);
        var container = DngContainer.Parse(stream);
        var prepared = DngRenderer.Prepare(stream, container, Registry());
        return DngRenderer.RenderRgb8(prepared, settings);
    }
}
