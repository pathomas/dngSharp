using System.Security.Cryptography;
using DngSharp.Dng.Sdk.Codecs;
using DngSharp.Dng.Sdk.Codecs.LosslessJpeg;
using DngSharp.Dng.Sdk.Container;
using DngSharp.Dng.Sdk.IO;
using DngSharp.Dng.Sdk.Imaging.Profile;
using DngSharp.Dng.Sdk.Jxl;
using DngSharp.Dng.Sdk.Math;
using DngSharp.Dng.Sdk.Pipeline;
using DngSharp.Dng.Sdk.Render;
using DngSharp.Dng.Sdk.Tests.TestImages;
using DngSharp.Dng.Sdk.Tiff;

namespace DngSharp.Dng.Sdk.Tests.Render;

public class DngRendererTests
{
    private static CodecRegistry BuildRegistry()
    {
        var r = new CodecRegistry();
        r.Register(new UncompressedDecoder());
        r.Register(new DeflateDecoder());
        r.Register(new LosslessJpegDecoder());
        if (JxlDecoder.IsAvailable) r.Register(new JxlDecoder());
        return r;
    }

    private static byte[] Render(byte[] dng, RenderSettings? settings = null)
    {
        using var stream = DngMemoryStream.Wrap(dng);
        var container = DngContainer.Parse(stream);
        var prepared = DngRenderer.Prepare(stream, container, BuildRegistry());
        return DngRenderer.RenderRgb8(prepared, settings ?? new RenderSettings());
    }

    private static string Sha256Hex(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    // Pixel-strip hashes of the TIFFs written by the CLI (`-tif`) for these exact
    // fixtures, captured before DngRenderer existed. The refactor must not change them.
    [Fact]
    public void RenderRgb8_gradient64_matches_pre_refactor_cli_pixels()
    {
        var dng = SyntheticDngBuilder.BuildGradientLeftToRightDng(64, 64);
        Assert.Equal("1caeb02864d0c1bfe8d4add19fae79fdf7a620a87fd25197032d3711e0890e69", Sha256Hex(Render(dng)));
    }

    [Fact]
    public void RenderRgb8_circle96_matches_pre_refactor_cli_pixels()
    {
        var dng = SyntheticDngBuilder.BuildCenteredCircleDng(96);
        Assert.Equal("381e208035ed96ae590e850ea897952a9a6701406a2fc946f45eff0e1c90b7b9", Sha256Hex(Render(dng)));
    }

    [Fact]
    public void RenderRgb8_big_endian_gradient_matches_pre_refactor_cli_pixels()
    {
        var dng = SyntheticDngBuilder.BuildGradientLeftToRightDng(40, 24, bigEndian: true);
        Assert.Equal("8050ea452fb4832d49e18e1332cdccf40da32455664ec386b62c44f6eac92d86", Sha256Hex(Render(dng)));
    }

    [Fact]
    public void Render_is_repeatable_on_one_prepared_negative()
    {
        var dng = SyntheticDngBuilder.BuildGradientLeftToRightDng(64, 64);
        using var stream = DngMemoryStream.Wrap(dng);
        var container = DngContainer.Parse(stream);
        var prepared = DngRenderer.Prepare(stream, container, BuildRegistry());

        var first = DngRenderer.RenderRgb8(prepared, new RenderSettings());
        var second = DngRenderer.RenderRgb8(prepared, new RenderSettings());
        Assert.Equal(first, second);
    }

    [Fact]
    public void ProfileOverride_changes_output()
    {
        var dng = SyntheticDngBuilder.BuildGradientLeftToRightDng(64, 64);
        var baseline = Render(dng);

        // Same negative, but the embedded profile's red channel is halved for this render.
        var profile = new DngCameraProfile();
        profile.Illuminants.Add(new CalibrationIlluminant
        {
            Kelvin = 6500,
            ColorMatrix = DngMatrix.Matrix3x3(0.5, 0, 0, 0, 1, 0, 0, 0, 1),
        });

        var overridden = Render(dng, new RenderSettings(ProfileOverride: profile));
        Assert.NotEqual(baseline, overridden);
    }

    [Fact]
    public void Quantize8_of_one_linear_render_equals_RenderRgb8()
    {
        var dng = SyntheticDngBuilder.BuildGradientLeftToRightDng(64, 64);
        using var stream = DngMemoryStream.Wrap(dng);
        var container = DngContainer.Parse(stream);
        var prepared = DngRenderer.Prepare(stream, container, BuildRegistry());
        var settings = new RenderSettings();

        var linear = DngRenderer.RenderLinear(prepared, settings);
        Assert.Equal(DngRenderer.RenderRgb8(prepared, settings), DngRenderer.Quantize8(linear, prepared.Mask));
    }

    [Fact]
    public void RenderRgb8_rejects_hdr_settings()
    {
        var dng = SyntheticDngBuilder.BuildGradientLeftToRightDng(64, 64);
        using var stream = DngMemoryStream.Wrap(dng);
        var container = DngContainer.Parse(stream);
        var prepared = DngRenderer.Prepare(stream, container, BuildRegistry());

        Assert.Throws<ArgumentException>(() =>
            DngRenderer.RenderRgb8(prepared, new RenderSettings(ToneMapToSdr: false)));
    }

    [Fact]
    public void No_profile_renders()
    {
        var pixels = new ushort[16 * 16 * 3];
        Array.Fill(pixels, (ushort)30000);
        var dng = SyntheticDngBuilder.BuildLinearRawDng(pixels, 16, 16, planes: 3, configureIfd: (ifd, _) =>
            ifd.Entries.RemoveAll(e => e.Tag == DngTagCode.ColorMatrix1));

        var rgb = Render(dng);
        Assert.Equal(16 * 16 * 3, rgb.Length);
    }
}
