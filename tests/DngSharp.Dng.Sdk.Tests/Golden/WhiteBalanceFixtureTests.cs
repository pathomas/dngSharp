using System.Buffers.Binary;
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
using DngSharp.Dng.Sdk.Writer;

namespace DngSharp.Dng.Sdk.Tests.Golden;

/// <summary>
/// Native oracle for the camera white point. The fixture is a neutral grey ramp (64×64, identity
/// colour matrix, identity tone curve, SDR). Expected values are the R channel at row 10 from
/// <c>dng_validate -tif</c>, recorded 2026-12-18. Other fixtures are added in the tasks that own them.
/// </summary>
public class WhiteBalanceFixtureTests
{
    private const int W = 64, H = 64, Row = 10;

    // Native 8-bit values at these columns.
    private static readonly (int Col, int Native)[] NoWhiteTag = [(8, 98), (24, 163), (40, 204), (56, 237)];
    private static readonly (int Col, int Native)[] NeutralOnes = [(8, 93), (24, 156), (40, 196), (56, 228)];

    private static CodecRegistry BuildRegistry()
    {
        var r = new CodecRegistry();
        r.Register(new UncompressedDecoder());
        r.Register(new DeflateDecoder());
        r.Register(new LosslessJpegDecoder());
        if (JxlDecoder.IsAvailable) r.Register(new JxlDecoder());
        return r;
    }

    private static byte[] BuildGrey(bool withNeutralOnes)
    {
        var px = new ushort[W * H * 3];
        for (int y = 0; y < H; y++)
            for (int x = 0; x < W; x++)
            {
                int i = (y * W + x) * 3;
                ushort v = (ushort)(x * 900 + 300);
                px[i] = v; px[i + 1] = v; px[i + 2] = v;
            }

        return SyntheticDngBuilder.BuildLinearRawDng(px, W, H, planes: 3, configureIfd: (ifd, be) =>
        {
            if (!withNeutralOnes) return;
            // AsShotNeutral = (1, 1, 1) as RATIONAL[3] (unsigned numerator/denominator pairs).
            var payload = new byte[24];
            for (int k = 0; k < 3; k++)
            {
                var span = payload.AsSpan(k * 8);
                if (be) { BinaryPrimitives.WriteUInt32BigEndian(span, 1); BinaryPrimitives.WriteUInt32BigEndian(span[4..], 1); }
                else { BinaryPrimitives.WriteUInt32LittleEndian(span, 1); BinaryPrimitives.WriteUInt32LittleEndian(span[4..], 1); }
            }
            ifd.Entries.Add(new TiffEntryToWrite { Tag = DngTagCode.AsShotNeutral, Type = TiffDataType.Rational, Count = 3, Payload = payload });
        });
    }

    private static DngCameraProfile IdentityProfile()
    {
        var p = new DngCameraProfile { ToneCurve = [(0.0, 0.0), (1.0, 1.0)] };
        p.Illuminants.Add(new CalibrationIlluminant
        {
            Kelvin = 6504,
            ColorMatrix = DngMatrix.Matrix3x3(1, 0, 0, 0, 1, 0, 0, 0, 1),
        });
        return p;
    }

    private static byte[] Render(byte[] dng)
    {
        using var src = DngMemoryStream.Wrap(dng);
        var container = DngContainer.Parse(src);
        var copied = new MemoryStream();
        using (var dest = new DngStream(copied, container.Header.BigEndian, leaveOpen: true))
            DngCopier.Copy(src, container, dest, IdentityProfile());
        using var stream = DngMemoryStream.Wrap(copied.ToArray());
        var copiedContainer = DngContainer.Parse(stream);
        var prepared = DngRenderer.Prepare(stream, copiedContainer, BuildRegistry());
        return DngRenderer.RenderRgb8(prepared, new RenderSettings());
    }

    private static void AssertMatchesNative(byte[] dng, (int Col, int Native)[] expected)
    {
        var rgb = Render(dng);
        foreach (var (col, native) in expected)
        {
            int ours = rgb[(Row * W + col) * 3];
            Assert.True(System.Math.Abs(ours - native) <= 1,
                $"column {col}: ours {ours}, native {native} (tolerance ±1)");
        }
    }

    [Fact]
    public void Grey_without_white_tag_matches_native() => AssertMatchesNative(BuildGrey(false), NoWhiteTag);

    [Fact]
    public void Grey_with_neutral_1_1_1_matches_native() => AssertMatchesNative(BuildGrey(true), NeutralOnes);
}
