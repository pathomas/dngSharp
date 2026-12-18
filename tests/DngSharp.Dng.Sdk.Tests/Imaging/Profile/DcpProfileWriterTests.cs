using DngSharp.Dng.Sdk.Imaging.Profile;
using DngSharp.Dng.Sdk.IO;
using DngSharp.Dng.Sdk.Math;
using DngSharp.Dng.Sdk.Render;

namespace DngSharp.Dng.Sdk.Tests.Imaging.Profile;

public class DcpProfileWriterTests
{
    private static DngCameraProfile FullProfile()
    {
        var profile = new DngCameraProfile
        {
            Name = "Round Trip",
            CopyrightInfo = "test",
            BaselineExposureOffset = 0.5,
            DefaultBlackRender = DefaultBlackRender.None,
            HueSatMapEncoding = ProfileTableEncoding.Srgb,
            LookTableEncoding = ProfileTableEncoding.Linear,
            ToneCurve = [(0.0, 0.0), (0.25, 0.4), (1.0, 1.0)],
        };

        var hsm = new HueSatMap(2, 2, 2, Floats(2 * 2 * 2, seed: 1)) { ValueEncoding = ProfileTableEncoding.Srgb };
        profile.Illuminants.Add(new CalibrationIlluminant
        {
            Kelvin = 6504,
            ColorMatrix = DngMatrix.Matrix3x3(0.8, 0.1, 0.05, 0.02, 0.9, 0.04, 0.01, 0.12, 0.85),
            ForwardMatrix = DngMatrix.Matrix3x3(0.7, 0.2, 0.05, 0.1, 0.8, 0.1, 0.0, 0.1, 0.9),
            HueSatMap = hsm,
        });
        profile.Illuminants.Add(new CalibrationIlluminant
        {
            Kelvin = 3200,
            ColorMatrix = DngMatrix.Matrix3x3(0.6, 0.2, 0.2, 0.1, 0.7, 0.2, 0.0, 0.2, 0.8),
        });

        profile.LookTable = new HueSatMap(2, 2, 2, Floats(2 * 2 * 2, seed: 7)) { ValueEncoding = ProfileTableEncoding.Linear };
        return profile;
    }

    // Deterministic sample values: hue shifts, sat and value scales in a plausible range.
    private static float[] Floats(int entries, int seed)
    {
        var data = new float[entries * 3];
        for (int i = 0; i < entries; i++)
        {
            data[i * 3] = (float)System.Math.Sin(i + seed) * 5f;
            data[i * 3 + 1] = 1f + 0.05f * (float)System.Math.Cos(i + seed);
            data[i * 3 + 2] = 1f + 0.03f * (float)System.Math.Sin(2 * i + seed);
        }
        return data;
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
    public void Full_profile_round_trips(bool bigEndian)
    {
        var original = FullProfile();
        var read = RoundTrip(original, bigEndian);

        Assert.Equal(original.Name, read.Name);
        Assert.Equal(original.CopyrightInfo, read.CopyrightInfo);
        Assert.Equal(original.BaselineExposureOffset, read.BaselineExposureOffset, 4);
        Assert.Equal(DefaultBlackRender.None, read.DefaultBlackRender);
        Assert.Equal(ProfileTableEncoding.Srgb, read.HueSatMapEncoding);
        Assert.Equal(ProfileTableEncoding.Linear, read.LookTableEncoding);

        Assert.Equal(original.ToneCurve!.Length, read.ToneCurve!.Length);
        for (int i = 0; i < original.ToneCurve.Length; i++)
        {
            Assert.Equal(original.ToneCurve[i].Input, read.ToneCurve[i].Input, 6);
            Assert.Equal(original.ToneCurve[i].Output, read.ToneCurve[i].Output, 6);
        }

        Assert.Equal(2, read.Illuminants.Count);
        AssertMatrix(original.Illuminants[0].ColorMatrix!, read.Illuminants[0].ColorMatrix!);
        AssertMatrix(original.Illuminants[0].ForwardMatrix!, read.Illuminants[0].ForwardMatrix!);
        AssertMatrix(original.Illuminants[1].ColorMatrix!, read.Illuminants[1].ColorMatrix!);

        AssertTable(original.Illuminants[0].HueSatMap!, read.Illuminants[0].HueSatMap!);
        AssertTable(original.LookTable!, read.LookTable!);
    }

    [Fact]
    public void Minimal_profile_round_trips()
    {
        var original = new DngCameraProfile();
        original.Illuminants.Add(new CalibrationIlluminant
        {
            Kelvin = 6504,
            ColorMatrix = DngMatrix.Matrix3x3(1, 0, 0, 0, 1, 0, 0, 0, 1),
        });

        var read = RoundTrip(original, bigEndian: false);
        Assert.Single(read.Illuminants);
        AssertMatrix(original.Illuminants[0].ColorMatrix!, read.Illuminants[0].ColorMatrix!);
        Assert.Null(read.LookTable);
        Assert.Null(read.ToneCurve);
        Assert.Equal(0.0, read.BaselineExposureOffset);
        Assert.Equal(DefaultBlackRender.Auto, read.DefaultBlackRender);
    }

    private static void AssertMatrix(DngMatrix a, DngMatrix b)
    {
        Assert.Equal(a.Rows, b.Rows);
        Assert.Equal(a.Cols, b.Cols);
        for (int r = 0; r < a.Rows; r++)
            for (int c = 0; c < a.Cols; c++)
                Assert.Equal(a[r, c], b[r, c], 4);
    }

    private static void AssertTable(HueSatMap a, HueSatMap b)
    {
        Assert.Equal(a.HueDivisions, b.HueDivisions);
        Assert.Equal(a.SatDivisions, b.SatDivisions);
        Assert.Equal(a.ValDivisions, b.ValDivisions);
        var fa = new float[a.EntryCount * 3];
        var fb = new float[b.EntryCount * 3];
        a.CopyTo(fa);
        b.CopyTo(fb);
        Assert.Equal(fa, fb);
    }
}
