// Generates small, analytically-known synthetic DNG and TIFF fixtures for
// manual inspection / external tooling, reusing the same builders exercised
// by tests/DngSharp.Dng.Sdk.Tests/TestImages/*.cs (SyntheticDngBuilder /
// SyntheticTiffBuilder / SyntheticPixelPatterns) so output here and the test
// fixtures never drift apart.
//
// Output goes to a local synthetic/ folder (see .gitignore) since these are
// regenerable scratch fixtures, not source assets meant to be committed.
//
// Usage:
//   dotnet run --project tools/SyntheticImageGenerator
//   dotnet run --project tools/SyntheticImageGenerator -- --outdir synthetic --size 64 128
//   dotnet run --project tools/SyntheticImageGenerator -- --big-endian

using DngSharp.Dng.Sdk.Imaging.Profile;
using DngSharp.Dng.Sdk.Tests.TestImages;
using DngSharp.Dng.Sdk.Tiff;
using DngSharp.Dng.Sdk.Writer;

string outDir = "synthetic";
var sizes = new List<int>();
bool bigEndian = false;
bool goldenOpcodes = false;
bool goldenOutOfGamut = false;
bool goldenRgbTables = false;
bool goldenCopierGains = false;
bool goldenOrientation = false;
bool goldenTriple = false;

for (int i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--outdir":
            outDir = args[++i];
            break;
        case "--big-endian":
            bigEndian = true;
            break;
        case "--golden-opcodes":
            goldenOpcodes = true;
            break;
        case "--golden-outofgamut":
            goldenOutOfGamut = true;
            break;
        case "--golden-rgbtables":
            goldenRgbTables = true;
            break;
        case "--golden-copier-gains":
            goldenCopierGains = true;
            break;
        case "--golden-orientation":
            goldenOrientation = true;
            break;
        case "--golden-triple":
            goldenTriple = true;
            break;
        case "--size":
            while (i + 1 < args.Length && int.TryParse(args[i + 1], out int size))
            {
                sizes.Add(size);
                i++;
            }
            break;
        case "-h":
        case "--help":
            Console.WriteLine("Usage: SyntheticImageGenerator [--outdir <dir>] [--size <n...>] [--big-endian] [--golden-opcodes]");
            return 0;
        default:
            Console.Error.WriteLine($"Unrecognized argument: {args[i]}");
            return 1;
    }
}

if (goldenOpcodes)
{
    WriteGoldenOpcodeFixtures();
    return 0;
}

if (goldenOutOfGamut)
{
    WriteGoldenOutOfGamutFixture();
    return 0;
}

if (goldenTriple)
{
    WriteGoldenTripleIlluminantFixture();
    return 0;
}

if (goldenOrientation)
{
    WriteGoldenOrientationFixtures();
    return 0;
}

if (goldenCopierGains)
{
    WriteGoldenCopierGainsFixture();
    return 0;
}

if (goldenRgbTables)
{
    WriteGoldenRgbTablesFixtures();
    return 0;
}

if (sizes.Count == 0)
{
    sizes.AddRange([64, 256]);
}

Directory.CreateDirectory(outDir);
string suffix = bigEndian ? "_be" : "";

foreach (int size in sizes)
{
    WritePair("gradient", size, () => SyntheticPixelPatterns_GradientLeftToRight(size));
    WritePair("circle", size, () => SyntheticPixelPatterns_CenteredCircle(size));
    WritePair("checkerboard", size, () => Checkerboard(size, tile: 8));
}

return 0;

void WritePair(string name, int size, Func<ushort[]> makePixels)
{
    ushort[] pixels = makePixels();

    byte[] dng = SyntheticDngBuilder.BuildLinearRawDng(pixels, size, size, planes: 3, bigEndian);
    byte[] tiff = SyntheticTiffBuilder.BuildRgbTiff(pixels, size, size, bigEndian);

    string dngPath = Path.Combine(outDir, $"{name}_{size}{suffix}.dng");
    string tiffPath = Path.Combine(outDir, $"{name}_{size}{suffix}.tiff");
    File.WriteAllBytes(dngPath, dng);
    File.WriteAllBytes(tiffPath, tiff);
    Console.WriteLine($"wrote {dngPath} ({dng.Length} bytes)");
    Console.WriteLine($"wrote {tiffPath} ({tiff.Length} bytes)");
}

// SyntheticPixelPatterns' gradient/circle generators are `internal`, but this
// project links its source file directly (see the .csproj), so they're
// visible here as ordinary same-assembly members. Thin wrappers just give
// this top-level file stable local names to call through the lambdas above.
static ushort[] SyntheticPixelPatterns_GradientLeftToRight(int size) =>
    SyntheticPixelPatterns.GradientLeftToRight(size, size, maxValue: 65535);

static ushort[] SyntheticPixelPatterns_CenteredCircle(int size) =>
    SyntheticPixelPatterns.CenteredCircle(size, diameterFraction: 0.5, maxValue: 65535);

// Checkerboard is tool-only (not part of the current xUnit fixture set): fine
// alternating black/white tiles for tile-boundary / duplicate-row-or-column
// regression testing. R=G=B at every pixel, matching the other patterns.
static ushort[] Checkerboard(int size, int tile, ushort maxValue = 65535)
{
    var pixels = new ushort[(long)size * size * 3];
    for (int row = 0; row < size; row++)
    {
        for (int col = 0; col < size; col++)
        {
            bool on = ((col / tile) + (row / tile)) % 2 == 0;
            ushort v = on ? maxValue : (ushort)0;
            long baseIdx = ((long)row * size + col) * 3;
            pixels[baseIdx + 0] = v;
            pixels[baseIdx + 1] = v;
            pixels[baseIdx + 2] = v;
        }
    }
    return pixels;
}

// ── Golden opcode fixture generation (--golden-opcodes) ─────────────────
//
// Generates a small synthetic DNG with a FixVignetteRadial opcode embedded
// in OpcodeList2, saved under tests/golden/15_synthetic_fixvignetteradial/
// sample.dng. None of the bundled Adobe sample_files exercise lens-shading
// or per-pixel gain-map opcodes (FixVignetteRadial/WarpFisheye/
// WarpRectilinear2/GainMap), so golden coverage for those opcodes has to
// come from purpose-built synthetic fixtures instead. After regenerating
// this file, capture the native reference with (from repo root, Release
// build of dng_validate):
//
//   dng_sdk_1_7_1\dng_sdk\targets\win\release64_x64\dng_validate.exe `
//     -2 tests\golden\15_synthetic_fixvignetteradial\stage2.tif `
//     tests\golden\15_synthetic_fixvignetteradial\sample.dng
//
// See GoldenSyntheticOpcodeDiffTests for the corresponding managed-vs-native
// pixel comparison.
static void WriteGoldenOpcodeFixtures()
{
    string repoRoot = FindRepoRoot();
    string dir = Path.Combine(repoRoot, "tests", "golden", "15_synthetic_fixvignetteradial");
    Directory.CreateDirectory(dir);

    const int size = 32;
    var pixels = SyntheticPixelPatterns.GradientLeftToRight(size, size, maxValue: 65535);

    var opcodeListBytes = OpcodeListTestBuilder.Build(
        new OpcodeListTestBuilder.Entry(
            Id: 3, // FixVignetteRadial (see dng_sdk_1_7_1/.../dng_opcodes.h dng_opcode_id)
            Major: 1, Minor: 3, Patch: 0, Build: 0,
            Flags: 0,
            Body: OpcodeListTestBuilder.BuildFixVignetteRadialBody([0.3, 0.0, 0.0, 0.0, 0.0], 0.5, 0.5)));

    byte[] dng = SyntheticDngBuilder.BuildLinearRawDng(
        pixels, size, size, planes: 3, bigEndian: false,
        configureIfd: (ifd, be) =>
        {
            ifd.Entries.Add(new TiffEntryToWrite
            {
                Tag = DngTagCode.OpcodeList2,
                Type = TiffDataType.Undefined,
                Count = (uint)opcodeListBytes.Length,
                Payload = opcodeListBytes,
            });
        });

    string dngPath = Path.Combine(dir, "sample.dng");
    File.WriteAllBytes(dngPath, dng);
    Console.WriteLine($"wrote {dngPath} ({dng.Length} bytes)");
}

// ── Golden out-of-gamut fixture (--golden-outofgamut) ───────────────────
//
// A 64x64 LinearRaw DNG whose red ramps from 0 to full scale while green and blue
// stay fixed. Saturated red pushes the camera-to-ProPhoto result outside the output
// gamut, where native's clip and pin decide the green and blue output. Written to
// tests/golden/19_synthetic_outofgamut_red/sample.dng; capture the native render with
//   dng_validate -tif tests\golden\19_synthetic_outofgamut_red\rendered.tif ...\sample.dng
static void WriteGoldenOutOfGamutFixture()
{
    string repoRoot = FindRepoRoot();
    string dir = Path.Combine(repoRoot, "tests", "golden", "19_synthetic_outofgamut_red");
    Directory.CreateDirectory(dir);

    const int width = 64, height = 64;
    var pixels = new ushort[width * height * 3];
    for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            int i = (y * width + x) * 3;
            pixels[i] = (ushort)Math.Round(65535.0 * x / (width - 1)); // R ramp, saturating at the right edge
            pixels[i + 1] = 20000;                                      // G fixed
            pixels[i + 2] = 4000;                                       // B fixed
        }

    byte[] dng = SyntheticDngBuilder.BuildLinearRawDng(pixels, width, height, planes: 3, bigEndian: false);
    string dngPath = Path.Combine(dir, "sample.dng");
    File.WriteAllBytes(dngPath, dng);
    Console.WriteLine($"wrote {dngPath} ({dng.Length} bytes)");
}

// ── Golden triple-illuminant fixture (--golden-triple) ──────────────────
//
// A 96x64 LinearRaw DNG 1.6 with a triple-illuminant profile (A, D65, D50), three different colour matrices and
// three different HueSatMaps, and an AsShotNeutral that lands between the illuminants, so all three weights matter
// (native IlluminantModel 3, CalculateTripleIlluminantWeights, HueSatMapForWhite_Triple). Written to
// tests/golden/24_synthetic_triple_illuminant/sample.dng; capture native with
//   dng_validate -tif <folder>\rendered.tif <folder>\sample.dng
static void WriteGoldenTripleIlluminantFixture()
{
    string repoRoot = FindRepoRoot();
    string dir = Path.Combine(repoRoot, "tests", "golden", "24_synthetic_triple_illuminant");
    Directory.CreateDirectory(dir);

    const int width = 96, height = 64;
    var pixels = new ushort[width * height * 3];
    for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            int i = (y * width + x) * 3;
            double t = 2 * Math.PI * x / width, v = 0.15 + 0.5 * y / height;
            pixels[i] = (ushort)(65535 * v * (0.6 + 0.4 * Math.Cos(t)));
            pixels[i + 1] = (ushort)(65535 * v * (0.6 + 0.4 * Math.Cos(t - 2.1)));
            pixels[i + 2] = (ushort)(65535 * v * (0.6 + 0.4 * Math.Cos(t + 2.1)));
        }

    DngSharp.Dng.Sdk.Render.HueSatMap Map(float hue, float sat)
    {
        var data = new float[6 * 4 * 1 * 3];
        for (int i = 0; i < data.Length; i += 3) { data[i] = hue; data[i + 1] = sat; data[i + 2] = 1f; }
        return new DngSharp.Dng.Sdk.Render.HueSatMap(6, 4, 1, data);
    }

    var profile = new DngCameraProfile { Name = "Triple" };
    profile.Illuminants.Add(new CalibrationIlluminant { Kelvin = 2850, WhitePoint = DngSharp.Dng.Sdk.Color.XyCoord.StdA,
        ColorMatrix = DngSharp.Dng.Sdk.Math.DngMatrix.Matrix3x3(1.2, -0.1, -0.05, -0.2, 1.1, 0.1, 0.0, 0.1, 0.7), HueSatMap = Map(20f, 1.1f) });
    profile.Illuminants.Add(new CalibrationIlluminant { Kelvin = 6500, WhitePoint = DngSharp.Dng.Sdk.Color.XyCoord.D65,
        ColorMatrix = DngSharp.Dng.Sdk.Math.DngMatrix.Matrix3x3(0.8, 0.05, 0.0, -0.1, 1.0, 0.1, 0.05, -0.1, 1.3), HueSatMap = Map(-15f, 0.9f) });
    profile.Illuminants.Add(new CalibrationIlluminant { Kelvin = 5000, WhitePoint = DngSharp.Dng.Sdk.Color.XyCoord.D50,
        ColorMatrix = DngSharp.Dng.Sdk.Math.DngMatrix.Matrix3x3(1.0, 0.0, 0.0, 0.0, 1.0, 0.0, 0.0, 0.0, 1.0), HueSatMap = Map(5f, 1.0f) });

    byte[] dng = SyntheticDngBuilder.BuildLinearRawDng(pixels, width, height, planes: 3, bigEndian: false,
        dngVersion: [1, 6, 0, 0],
        configureIfd: (ifd, be) =>
        {
            ifd.Entries.RemoveAll(e => e.Tag is DngTagCode.ColorMatrix1 or DngTagCode.CalibrationIlluminant1);
            ifd.Entries.AddRange(CameraProfileWriter.BuildEntries(profile, be));
            ifd.Entries.Add(TagBuilder.URationalArray(DngTagCode.AsShotNeutral, [0.9, 1.0, 0.8], be));
        });
    string dngPath = Path.Combine(dir, "sample.dng");
    File.WriteAllBytes(dngPath, dng);
    Console.WriteLine($"wrote {dngPath} ({dng.Length} bytes)");
}

// ── Golden orientation fixtures (--golden-orientation) ──────────────────
//
// Eight 96x64 LinearRaw DNGs, one per TIFF Orientation value 1-8, with red following the column and blue
// the row so every flip and turn is visible. Native dng_validate turns the final image upright; the
// rendered-golden test turns the managed render the same way and compares. Written to
// tests/golden/21_orientation_<n>/sample.dng; capture native with
//   dng_validate -tif <folder>\rendered.tif <folder>\sample.dng
// for each folder.
static void WriteGoldenOrientationFixtures()
{
    string repoRoot = FindRepoRoot();
    const int width = 96, height = 64;
    var pixels = new ushort[width * height * 3];
    for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            int i = (y * width + x) * 3;
            pixels[i] = (ushort)(60000 * (x + 1) / width);
            pixels[i + 1] = 20000;
            pixels[i + 2] = (ushort)(60000 * (y + 1) / height);
        }

    for (ushort orientation = 1; orientation <= 8; orientation++)
    {
        ushort o = orientation;
        string dir = Path.Combine(repoRoot, "tests", "golden", $"21_orientation_{o}");
        Directory.CreateDirectory(dir);
        byte[] dng = SyntheticDngBuilder.BuildLinearRawDng(pixels, width, height, planes: 3, bigEndian: false,
            configureIfd: (ifd, be) => ifd.Entries.Add(TagBuilder.UInt16(DngTagCode.Orientation, o, be)));
        string dngPath = Path.Combine(dir, "sample.dng");
        File.WriteAllBytes(dngPath, dng);
        Console.WriteLine($"wrote {dngPath} ({dng.Length} bytes)");
    }

    // No Orientation tag; the embedded XMP says tiff:Orientation 6. Native falls back to the XMP value
    // (dng_xmp::SyncOrientation), so the render turns as orientation 6 does.
    {
        string dir = Path.Combine(repoRoot, "tests", "golden", "21_orientation_xmp6");
        Directory.CreateDirectory(dir);
        const string xmp = "<x:xmpmeta xmlns:x=\"adobe:ns:meta/\"><rdf:RDF xmlns:rdf=\"http://www.w3.org/1999/02/22-rdf-syntax-ns#\">"
            + "<rdf:Description rdf:about=\"\" xmlns:tiff=\"http://ns.adobe.com/tiff/1.0/\" tiff:Orientation=\"6\"/></rdf:RDF></x:xmpmeta>";
        byte[] dng = SyntheticDngBuilder.BuildLinearRawDng(pixels, width, height, planes: 3, bigEndian: false,
            configureIfd: (ifd, be) => ifd.Entries.Add(TagBuilder.Undefined(DngTagCode.XMP, System.Text.Encoding.UTF8.GetBytes(xmp))));
        string dngPath = Path.Combine(dir, "sample.dng");
        File.WriteAllBytes(dngPath, dng);
        Console.WriteLine($"wrote {dngPath} ({dng.Length} bytes)");
    }
}

// ── Golden copier-gain fixture (--golden-copier-gains) ──────────────────
//
// Sample 04 copied with DngCopier and camera gains (1.1, 1, 0.95): AnalogBalance and AsShotNeutral
// divided by the gains, pixels unchanged. GoldenCopierGainTests compares native's render of this copy
// with the managed render of sample 04 with the same gains applied to its Stage 3 image. Written to
// tests/golden/20_copier_gains/sample.dng; capture native with
//   dng_validate -tif tests\golden\20_copier_gains\rendered.tif tests\golden\20_copier_gains\sample.dng
static void WriteGoldenCopierGainsFixture()
{
    string repoRoot = FindRepoRoot();
    string source = Path.Combine(repoRoot, "dng_sdk_1_7_1", "sample_files", "04_PGTM2_per_profile.dng");
    string dir = Path.Combine(repoRoot, "tests", "golden", "20_copier_gains");
    Directory.CreateDirectory(dir);

    using var src = DngSharp.Dng.Sdk.IO.DngFileStream.OpenRead(source);
    var container = DngSharp.Dng.Sdk.Container.DngContainer.Parse(src);
    string dngPath = Path.Combine(dir, "sample.dng");
    using (var file = File.Create(dngPath))
    using (var dest = new DngSharp.Dng.Sdk.IO.DngStream(file, container.Header.BigEndian, leaveOpen: false))
        DngCopier.Copy(src, container, dest, replaceProfile: null,
            cameraGains: DngSharp.Dng.Sdk.Math.DngVector.Of(1.1, 1.0, 0.95));
    Console.WriteLine($"wrote {dngPath} ({new FileInfo(dngPath).Length} bytes)");
}

// ── Golden RGB-table fixtures (--golden-rgbtables) ──────────────────────
//
// 256x256 DNG 1.6 files with RGBTables. 16: background table only. 17: weighted sum and 18: sequential, with
// two masks on the image grid. 22: as 18 with half-resolution masks (ramps). 23: as 18 with 170x170 masks holding
// hard edges, which a wrong resample kernel or phase changes visibly. The tables are simple channel maps on a
// 17-division grid, so each change is visible per channel. Capture native with
//   dng_validate -tif <folder>\rendered.tif <folder>\sample.dng
// for each folder under tests\golden\.
static void WriteGoldenRgbTablesFixtures()
{
    string repoRoot = FindRepoRoot();
    const int size = 256;
    var dngVersion = new byte[] { 1, 6, 0, 0 };

    var pixels = new ushort[size * size * 3];
    for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
        {
            int i = (y * size + x) * 3;
            pixels[i] = (ushort)(x * 257);
            pixels[i + 1] = (ushort)(y * 257);
            pixels[i + 2] = (ushort)(((x + y) / 2) * 257);
        }

    var background = RgbGrid("", (r, g, b) => (g, b, r));       // channel rotation
    var sky = RgbGrid("sky", (r, g, b) => (r, 1 - g, b));       // invert green
    var person = RgbGrid("person", (r, g, b) => (b, r, g));     // a different rotation

    var skyMask = new byte[size * size];
    var personMask = new byte[size * size];
    for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
        {
            skyMask[y * size + x] = (byte)x;      // left to right ramp
            personMask[y * size + x] = (byte)y;   // top to bottom ramp: the two overlap in the middle
        }
    var masks = new SyntheticDngBuilder.SemanticMaskSpec[]
    {
        new("sky", null, size, size, skyMask),
        new("person", null, size, size, personMask),
    };

    void Write(string folder, byte[] dng)
    {
        string dir = Path.Combine(repoRoot, "tests", "golden", folder);
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, "sample.dng");
        File.WriteAllBytes(path, dng);
        Console.WriteLine($"wrote {path} ({dng.Length} bytes)");
    }

    Write("16_synthetic_rgbtables_background", SyntheticDngBuilder.BuildLinearRawDngWithSemanticMasks(
        size, [], rgbTables: MaskedRgbTables.Create(RgbTableComposite.WeightedSum, [background]),
        dngVersion: dngVersion, mainPixels: pixels));

    var all = new[] { background, sky, person };
    Write("17_synthetic_rgbtables_weighted", SyntheticDngBuilder.BuildLinearRawDngWithSemanticMasks(
        size, masks, rgbTables: MaskedRgbTables.Create(RgbTableComposite.WeightedSum, all),
        dngVersion: dngVersion, mainPixels: pixels));

    Write("18_synthetic_rgbtables_sequential", SyntheticDngBuilder.BuildLinearRawDngWithSemanticMasks(
        size, masks, rgbTables: MaskedRgbTables.Create(RgbTableComposite.Sequential, all),
        dngVersion: dngVersion, mainPixels: pixels));

    // 22: as 18, with the two masks at half resolution (128 x 128), so the render must resample them to the
    // Stage 3 grid as native does (ResizeSemanticMasksToMatchStage3, bicubic).
    const int half = size / 2;
    var skyHalf = new byte[half * half];
    var personHalf = new byte[half * half];
    for (int y = 0; y < half; y++)
        for (int x = 0; x < half; x++)
        {
            skyHalf[y * half + x] = (byte)(2 * x);
            personHalf[y * half + x] = (byte)(2 * y);
        }
    // 23: as 18, with 170 x 170 masks (ratio about 1.506) holding hard edges: a step at column 85 and an 11-pixel
    // checkerboard. A wrong kernel, a phase error or wrong edge repeat changes the render visibly here, where a
    // ramp (fixture 22) would not show it.
    const int odd = 170;
    var skyStep = new byte[odd * odd];
    var personChecker = new byte[odd * odd];
    for (int y = 0; y < odd; y++)
        for (int x = 0; x < odd; x++)
        {
            skyStep[y * odd + x] = x < 85 ? (byte)255 : (byte)0;
            personChecker[y * odd + x] = ((x / 11) + (y / 11)) % 2 == 0 ? (byte)255 : (byte)0;
        }
    Write("23_synthetic_rgbtables_oddmask", SyntheticDngBuilder.BuildLinearRawDngWithSemanticMasks(
        size,
        [
            new SyntheticDngBuilder.SemanticMaskSpec("sky", null, odd, odd, skyStep),
            new SyntheticDngBuilder.SemanticMaskSpec("person", null, odd, odd, personChecker),
        ],
        rgbTables: MaskedRgbTables.Create(RgbTableComposite.Sequential, all),
        dngVersion: dngVersion, mainPixels: pixels));

    Write("22_synthetic_rgbtables_halfmask", SyntheticDngBuilder.BuildLinearRawDngWithSemanticMasks(
        size,
        [
            new SyntheticDngBuilder.SemanticMaskSpec("sky", null, half, half, skyHalf),
            new SyntheticDngBuilder.SemanticMaskSpec("person", null, half, half, personHalf),
        ],
        rgbTables: MaskedRgbTables.Create(RgbTableComposite.Sequential, all),
        dngVersion: dngVersion, mainPixels: pixels));
}

// A 17-division sRGB-gamma, sRGB-primaries table whose node value is f(node position).
static RgbTable RgbGrid(string name, Func<double, double, double, (double R, double G, double B)> f)
{
    const int d = 17;
    var samples = new ushort[d * d * d * 3];
    for (int r = 0; r < d; r++)
        for (int g = 0; g < d; g++)
            for (int b = 0; b < d; b++)
            {
                var (or, og, ob) = f(r / (double)(d - 1), g / (double)(d - 1), b / (double)(d - 1));
                int i = ((r * d + g) * d + b) * 3;
                samples[i] = (ushort)Math.Round(Math.Clamp(or, 0, 1) * 65535);
                samples[i + 1] = (ushort)Math.Round(Math.Clamp(og, 0, 1) * 65535);
                samples[i + 2] = (ushort)Math.Round(Math.Clamp(ob, 0, 1) * 65535);
            }
    return new RgbTable(name, d, RgbTablePixelType.UInt16, RgbTableGamma.Srgb, RgbTablePrimaries.Srgb,
        RgbTableGamut.Clip, samples, []);
}

static string FindRepoRoot()
{
    var dir = new DirectoryInfo(AppContext.BaseDirectory);
    while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Dng.slnx")))
        dir = dir.Parent;
    return dir?.FullName ?? Directory.GetCurrentDirectory();
}
