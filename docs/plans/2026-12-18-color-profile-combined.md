# Color Profile Work — Combined Implementation Plan

> **For agentic workers:** Work the tasks in the order given under "Execution order". After each task: run `dotnet test Dng.slnx`, commit, then have the commit code-reviewed and fix what the review finds before starting the next task. Steps use checkbox (`- [ ]`) syntax for tracking.

Date: 2026-12-18. This file replaces the three separate plans written the same day
(color-profile fidelity, RGB tables + gain table map, profile compare tool).

**Goal:** Render DNGs through a public SDK API with full camera-profile support, measure the
result against native `dng_validate` and against a supplied reference image, and provide a
tool that shows original and adjusted renders side by side for tuning color profiles.

**Task labels:** `F1`–`F13` are the color-profile fidelity tasks (Part 1), `G1`–`G11` the
gain-table-map and RGB-table tasks (Part 2), `T1`–`T4` the compare-tool phases (Part 3).

## Execution order

```
F1  F2  F3  F4  F5  F6  F7  F8  F9  F10  F11  F12  F13
G1  G2  G3  G4      (gain table map)
G5  G6  G7  G8  G9  G10   (RGB tables)
G11
T1  T2  T3  T4
```

The native SDK (`dng_sdk_1_7_1/`, with `dng_validate.exe` built) is present, so no task is
blocked. Tool Phase 0 in Part 3 is already covered by F1–F3.

---

# Part 1 — Color-profile fidelity (F1–F13)

**Architecture:** The render chain moves out of the CLI into `DngRenderer` (slow `Prepare`, fast repeatable `Render`). Profile features (default tone curve, look table, encodings, exposure offset, black render, HDR brackets) are added to `DngCameraProfile` + `Stage3Renderer` on the CPU path only; a small back-end interface lets the GPU path decline what it cannot do. Profile I/O (`.dcp` read/write, embedding into a DNG) and ΔE metrics sit beside the existing profile and color code.

**Tech Stack:** .NET 10, C#, xUnit, SkiaSharp (Preview project only), ILGPU (Gpu project only).

**Spec:** `TODO.md` section "Color-profile fidelity gaps (found 2026-12-18 …)". Consumer of this work: Part 3 of this file.

### Global Constraints

- Target `net10.0`; no new NuGet packages; everything in `DngSharp.Dng.Sdk` stays AOT-safe (no reflection, no dynamic code).
- Tasks marked **[native]** port from Adobe DNG SDK 1.7.1 source. It must be present at `dng_sdk_1_7_1/` in the repo root (git-ignored, never committed). **It is not on this machine today** — those tasks cannot start until it is. Do not reconstruct native tables or formulas from memory.
- Native file references are `dng_sdk_1_7_1/dng_sdk/source/<file>`.
- Tests: xUnit, in `tests/DngSharp.Dng.Sdk.Tests/<area>/` mirroring the source folder. Run one class with `dotnet test tests/DngSharp.Dng.Sdk.Tests --filter FullyQualifiedName~<ClassName>`; run everything with `dotnet test Dng.slnx`.
- Every task ends with `dotnet test Dng.slnx` green, the matching `TODO.md` entry moved to the Done table, and one commit.
- Any change to rendered pixels changes pinned hashes (`GoldenParallelPipelineTests`, Task F2's pin test). Update them in the same commit and say why in the message.
- GPU kernels are not extended in this plan. New profile features are CPU-only.

### Out of scope (separate plan)

`profile-rgb-tables` and `profile-gain-table-map`. Each is its own subsystem (new table types, new render stages, DNG 1.6/1.7 semantics) and both need the native source to scope. Plan them once Tasks F1-F13 are done and the SDK source is available.

### Review Focus

1. **Malformed table dimensions** — `hue×sat×val` not matching the data count, zero or huge dims, in a DNG or `.dcp`: expect `DngException`, never an out-of-range read or a giant allocation. Tests in Tasks F6 and F8.
2. **No profile / one illuminant / no forward matrix** — `DngRenderer` must still render. Test in Task F2.
3. **Out-of-range pixel values** — negatives, values above 1.0, NaN through the default tone curve and look table: output finite, never NaN. Tests in Tasks F3 and F6.
4. **Big-endian files** — `.dcp` and DNG in `MM` byte order round-trip the same as `II`. Tests in Tasks F8-F10.
5. **Embedding a profile must not touch pixel data** — strips, tiles and SubIFD images come back byte-identical. Test in Task F10.

### File map

| File | Responsibility |
|---|---|
| `src/DngSharp.Dng.Sdk/Color/CieLab.cs` (new) | Lab conversion, ΔE2000 |
| `src/DngSharp.Dng.Sdk/Render/DngRenderer.cs` (new) | `Prepare` / `Render*`; the only place the stage chain is wired |
| `src/DngSharp.Dng.Sdk/Render/MaskCompositor.cs` (new) | mask composite moved from the CLI |
| `src/DngSharp.Dng.Sdk/Render/Acr3DefaultToneCurve.cs`, `ExposureRamp.cs` (new) | native default curve and shadow ramp |
| `src/DngSharp.Dng.Sdk/Render/IRenderBackend.cs`, `CpuRenderBackend.cs` (new) | back-end seam |
| `src/DngSharp.Dng.Sdk.Gpu/GpuRenderBackend.cs` (new) | GPU implementation of the seam |
| `src/DngSharp.Dng.Sdk/Imaging/Profile/DcpProfileReader.cs`, `DcpProfileWriter.cs`, `CameraProfileWriter.cs` (new) | profile I/O |
| `src/DngSharp.Dng.Sdk/Writer/DngCopier.cs` (new) | DNG copy with pixel relocation and profile replacement |
| `src/DngSharp.Dng.Sdk.Preview/PngEncoder.cs` (new) | 8-bit PNG |
| `DngCameraProfile.cs`, `CameraProfileReader.cs`, `HueSatMap.cs`, `Stage3Renderer.cs`, `HdrToneMapper.cs`, `TiffWriter.cs`, `Validate/Program.cs` (modify) | as each task states |

---

## Task F1: ΔE metrics (`color-diff-metrics`)

**Files:** Create `src/DngSharp.Dng.Sdk/Color/CieLab.cs`; Test `tests/DngSharp.Dng.Sdk.Tests/Color/CieLabTests.cs`

**Interfaces — Produces:**
```csharp
namespace DngSharp.Dng.Sdk.Color;
public readonly record struct Lab(double L, double A, double B);
public static class CieLab
{
    public static Lab FromSrgb8(byte r, byte g, byte b);          // D65 white
    public static Lab FromXyz(double x, double y, double z, XyCoord white);
    public static double DeltaE2000(Lab a, Lab b);
}
```

- [ ] **Step 1: Write failing tests**
```csharp
[Fact] public void White_is_L100() { var l = CieLab.FromSrgb8(255,255,255);
    Assert.Equal(100.0, l.L, 2); Assert.Equal(0.0, l.A, 2); Assert.Equal(0.0, l.B, 2); }
[Fact] public void Srgb_red() { var l = CieLab.FromSrgb8(255,0,0);
    Assert.Equal(53.24, l.L, 1); Assert.Equal(80.09, l.A, 1); Assert.Equal(67.20, l.B, 1); }
[Theory]
[InlineData(50.0, 2.6772, -79.7751, 50.0, 0.0, -82.7485, 2.0425)]
[InlineData(50.0, 2.5, 0.0, 50.0, 0.0, -2.5, 4.3065)]
public void DeltaE2000_matches_Sharma(double l1,double a1,double b1,double l2,double a2,double b2,double e)
    => Assert.Equal(e, CieLab.DeltaE2000(new(l1,a1,b1), new(l2,a2,b2)), 4);
[Fact] public void DeltaE_is_symmetric_and_zero_on_identity() { /* dE(a,a)==0; dE(a,b)==dE(b,a) */ }
```
Add the remaining rows of the Sharma/Wu/Dalal 34-pair table from the published paper data if it is to hand; the two above are the minimum.
- [ ] **Step 2:** Run `--filter FullyQualifiedName~CieLabTests` → FAIL (type missing).
- [ ] **Step 3:** Implement. sRGB decode reuses the inverse of `Stage3Renderer.SrgbGamma`; ΔE2000 with kL=kC=kH=1.
- [ ] **Step 4:** Run → PASS. **Step 5:** Commit `Add CIE Lab and deltaE2000`.

## Task F2: Render library (`render-pipeline-library`)

**Files:** Create `Render/DngRenderer.cs`, `Render/MaskCompositor.cs`; Modify `src/DngSharp.Dng.Validate/Program.cs` (`RenderAndSave`, `CompositeMaskAgainstWhite`, `ReadOrientation`); Test `tests/DngSharp.Dng.Sdk.Tests/Render/DngRendererTests.cs`

**Interfaces — Produces:**
```csharp
namespace DngSharp.Dng.Sdk.Render;
public sealed class PreparedNegative
{
    public required SimpleImage Stage3 { get; init; }      // cropped, opcodes applied
    public SimpleImage? Mask { get; init; }                // cropped to match, or null
    public DngCameraProfile? Profile { get; init; }        // as embedded
    public required DngShared Shared { get; init; }
    public uint Orientation { get; init; }
}
public sealed record RenderSettings(
    OutputColorSpace ColorSpace = OutputColorSpace.Srgb,
    bool ToneMapToSdr = true,
    DngCameraProfile? ProfileOverride = null);             // replaces Profile when set
public static class DngRenderer
{
    public static PreparedNegative Prepare(DngStream stream, DngContainer container,
        CodecRegistry registry, DngHost? host = null, Action<string>? onStep = null);
    public static SimpleImage RenderLinear(PreparedNegative n, RenderSettings s, DngHost? host = null);
    public static byte[] RenderRgb8(PreparedNegative n, RenderSettings s, DngHost? host = null); // W*H*3, mask composited
}
public static class MaskCompositor
{ public static void CompositeAgainstWhite(byte[] rgb, SimpleImage? mask, int w, int h); }
```
`Prepare` is lines 436-537 of today's `RenderAndSave`; `RenderLinear` is lines 541-570; `onStep` receives the labels the CLI's `StepTimer.Lap` uses today.

- [ ] **Step 1: Pin current behaviour.** In `DngRendererTests`, for `SyntheticDngBuilder.BuildGradientLeftToRightDng`, `BuildCenteredCircleDng` and `BuildBorderCropDng` (default arguments), run the CLI in-process with `-tif <temp>` and assert the SHA-256 of the TIFF file equals a constant. Run once to capture the three constants, paste them in, run again → PASS on unmodified code.
- [ ] **Step 2: Write failing tests**
```csharp
[Fact] public void RenderRgb8_matches_cli_tif_pixels()  // decode the CLI TIFF with GoldenTiffReader, compare bytes to RenderRgb8
[Fact] public void Render_is_repeatable()               // two RenderRgb8 calls on one PreparedNegative are byte-equal
[Fact] public void ProfileOverride_changes_output()     // override with ColorMatrix scaled ×0.5 on the R row → bytes differ
[Fact] public void No_profile_renders()                 // DNG built without ColorMatrix1 via configureIfd → no throw, W*H*3 bytes
```
- [ ] **Step 3:** Run → FAIL (types missing).
- [ ] **Step 4:** Implement by moving code, not rewriting it. `Program.RenderAndSave` becomes: build registry → `Prepare` → `RenderLinear` → encode. Delete the moved private helpers from `Program.cs`.
- [ ] **Step 5:** Run `dotnet test Dng.slnx` → PASS, including Step 1's pins unchanged.
- [ ] **Step 6:** Commit `Extract render chain into DngRenderer`.

## Task F3: ACR3 default tone curve **[native]** (`acr3-default-tone-curve`)

**Files:** Create `Render/Acr3DefaultToneCurve.cs`, `Render/ExposureRamp.cs`; Modify `Render/DngRenderer.cs`, `Render/HdrToneMapper.cs`; Test `Render/Acr3DefaultToneCurveTests.cs`, `Render/ExposureRampTests.cs`, `TestImages/GradientDngTests.cs`

**Interfaces — Produces:**
```csharp
public static class Acr3DefaultToneCurve
{ public static double Evaluate(double x); public static double EvaluateInverse(double y); }
public sealed class ExposureRamp(double white, double black, double minBlack)
{ public double Evaluate(double x); }
```
Sources: `dng_render.cpp` — `dng_tone_curve_acr3_default::Evaluate` (the 256-entry `kTable`, ~lines 208-484), `EvaluateInverse` (~488+), `dng_function_exposure_ramp` (constructor and `Evaluate`), and the white/black computation in `dng_render_task::Start` (~1058) and `dng_render::Render` (~2169-2198, `fShadows = 5.0`, zeroed for output-referred negatives).

- [ ] **Step 1: Write failing tests**
```csharp
[Fact] public void Endpoints() { Assert.Equal(0.0, Acr3DefaultToneCurve.Evaluate(0), 6); Assert.Equal(1.0, Acr3DefaultToneCurve.Evaluate(1), 6); }
[Fact] public void Monotonic_over_1024_samples()
[Fact] public void Clamps_out_of_range() { /* Evaluate(-1)==Evaluate(0); Evaluate(2)==Evaluate(1); Evaluate(NaN) is not NaN */ }
[Theory] /* x = i/255 for i in {16, 64, 128, 192, 240}: expected = kTable[i] copied from the native source */
public void Matches_native_table(int i, double expected)
[Fact] public void Inverse_round_trips() { /* |EvaluateInverse(Evaluate(x)) - x| < 1e-4 for x in 0.05..0.95 */ }
[Fact] public void ExposureRamp_matches_native_at_black_white_and_midpoint() // expected values computed by hand from the native formula, in the test
```
- [ ] **Step 2:** Run → FAIL.
- [ ] **Step 3:** Port both classes verbatim (table values, interpolation, the ramp's quadratic knee).
- [ ] **Step 4:** Wire in `DngRenderer.RenderLinear`: when the active profile has no `ToneCurve`, the curve is `x => Acr3DefaultToneCurve.Evaluate(x)`; the exposure function is `ExposureRamp` with white/black computed as native does, shadows = 5.0. Remove the `HdrToneMapper.SCurve` fallback from this path and the `ToneMapToSdr` gating of the default curve. Keep `SCurve` public (tests use it).
- [ ] **Step 5:** Remove the `Skip` from `GradientDngTests.Gradient_left_edge_lifts_to_near_native_brightness`. Run → PASS.
- [ ] **Step 6:** Re-capture the Task F2 pins and `GoldenParallelPipelineTests` hashes; `dotnet test Dng.slnx` → PASS.
- [ ] **Step 7:** Commit `Port ACR3 default tone curve and shadow ramp`.

## Task F4: Exposure offset and black render (`profile-baseline-exposure-offset`, `profile-default-black-render`)

**Files:** Modify `Imaging/Profile/DngCameraProfile.cs`, `ProfileEnums.cs`, `CameraProfileReader.cs`, `Render/DngRenderer.cs`; Test `Imaging/CameraProfileReaderTests.cs` (create if absent), `Render/DngRendererTests.cs`

**Interfaces — Produces:**
```csharp
public enum DefaultBlackRender : uint { Auto = 0, None = 1 }
// on DngCameraProfile:
public double BaselineExposureOffset { get; set; }                       // tag 0xC7A5, SRATIONAL, default 0
public DefaultBlackRender DefaultBlackRender { get; set; }               // tag 0xC7A6, LONG, default Auto
```
Rules: total exposure = `Shared.BaselineExposure + profile.BaselineExposureOffset`; `DefaultBlackRender.None` sets shadows to 0 in Task F3's ramp.

- [ ] **Step 1: Failing tests** — reader returns `0.5` / `None` from a DNG with those tags added through `configureIfd`; a render with offset `+1.0` equals a render of the same DNG with `BaselineExposure` raised by 1.0 (byte-equal); with `None`, the darkest gradient column renders darker than with `Auto`.
- [ ] **Step 2:** Run → FAIL. **Step 3:** Implement. **Step 4:** Run → PASS. **Step 5:** Commit.

## Task F5: Table value encoding (`profile-huesat-map-encoding`)

**Files:** Modify `Render/HueSatMap.cs`, `DngCameraProfile.cs`, `CameraProfileReader.cs`; Test `Render/HueSatMapTests.cs`

**Interfaces — Produces:**
```csharp
public enum ProfileTableEncoding : uint { Linear = 0, Srgb = 1 }
// HueSatMap: public ProfileTableEncoding ValueEncoding { get; init; }   // preserved by Interpolate (both inputs must agree, else DngException)
// DngCameraProfile: public ProfileTableEncoding HueSatMapEncoding { get; set; }  (0xC7A3)
//                   public ProfileTableEncoding LookTableEncoding { get; set; }  (0xC7A4)
```
Rule (matches `RefBaselineHueSatMap` in `dng_reference.cpp`): with `Srgb` and `ValDivisions > 1`, the value-axis index uses sRGB-encoded V, and the value scale is applied in the encoded domain: `v = decode(clamp01(encode(v) * valScale))`. With `ValDivisions == 1` the encoding has no effect.

- [ ] **Step 1: Failing tests** — a map with 1 hue, 2 sat and 3 value divisions whose `ValScale` differs per value slice: at V = 0.2 the `Srgb` map selects a different interpolation position than `Linear` (assert the two outputs differ and each equals a hand-computed expected value); a `ValDivisions == 1` map gives identical output under both encodings; `Interpolate` of mismatched encodings throws.
- [ ] **Step 2-5:** Run FAIL → implement → PASS → commit.

## Task F6: Look table (`profile-look-table`)

**Files:** Modify `DngCameraProfile.cs`, `CameraProfileReader.cs`, `Render/Stage3Renderer.cs`, `Render/DngRenderer.cs`; Test `Render/Stage3RendererTests.cs`, `Imaging/CameraProfileReaderTests.cs`

**Interfaces — Produces:**
```csharp
// DngCameraProfile: public HueSatMap? LookTable { get; set; }   // tags 0xC725 dims, 0xC726 data; ValueEncoding = LookTableEncoding
// Stage3Renderer.Render gains a trailing parameter:  HueSatMap? lookTable = null
```
Order per pixel (native `dng_render_task::ProcessArea`): camera → ProPhoto → HueSatMap → exposure → **LookTable** → tone curve → output space. A non-null `lookTable` forces the scalar path, as `hueSatMap` does today.

- [ ] **Step 1: Failing tests**
```csharp
[Fact] public void Identity_look_table_is_noop()        // all (0,1,1) entries → equal to render without it, within 1e-6
[Fact] public void Zero_saturation_look_table_gives_gray() // SatScale 0 → R==G==B for a saturated input
[Fact] public void Look_table_runs_after_exposure()     // value-dependent table + exposure +1 → equals hand-computed, differs from before-exposure order
[Fact] public void Reader_rejects_dims_data_mismatch()  // dims 2,2,1 with 3 floats → DngException
[Fact] public void Reader_rejects_oversized_dims()      // dims product > DngLimits → DngException before allocating
[Fact] public void Out_of_range_input_stays_finite()    // -0.5, 8.0, NaN → no NaN in output
```
- [ ] **Step 2-5:** Run FAIL → implement (reader reuses `ReadHueSatMap`) → PASS → commit.

## Task F7: HDR brackets around tables **[native]** (`profile-hdr-table-brackets`)

**Files:** Modify `Render/Stage3Renderer.cs`, `Render/DngRenderer.cs`; Test `Render/Stage3RendererTests.cs`

**Interfaces — Produces:** `Stage3Renderer.Render` gains `bool hdrTables = false`. `DngRenderer` passes `true` when the active profile's `DynamicRange == HighDynamicRange`.

Rule: when `hdrTables`, each of HueSatMap, LookTable and tone curve is evaluated as `HdrEncoding.Decode(f(HdrEncoding.Encode(x)))` per channel. Before implementing, confirm against `dng_render.cpp` which stages native brackets and whether it brackets them together or separately; follow native and note the line numbers in the code comment.

- [ ] **Step 1: Failing tests** — identity tables with input 4.0 return 4.0 ±1e-5 with `hdrTables`; a halving tone curve with input 4.0 returns `Decode(0.5 * Encode(4.0))`; `hdrTables: false` leaves today's output unchanged (byte-equal on the gradient fixture).
- [ ] **Step 2-5:** Run FAIL → implement → PASS → commit.

## Task F8: `.dcp` reader (`dcp-profile-reader`)

**Files:** Create `Imaging/Profile/DcpProfileReader.cs`; Modify `CameraProfileReader.cs` (split out the tag reading); Test `Imaging/DcpProfileReaderTests.cs`

**Interfaces — Produces:**
```csharp
public static class DcpProfileReader { public static DngCameraProfile Read(DngStream stream); }
// CameraProfileReader gains:
public static DngCameraProfile? ReadProfileTags(DngStream stream, TiffIfd ifd, bool bigEndian);  // no DngShared side effects
```
Format: byte order `II`/`MM`, then magic `0x4352` (where TIFF has 42), then a 4-byte offset to one IFD holding the profile tags. Also read `ProfileName` (0xC6F8), `ProfileCopyright` (0xC6FE), `ProfileEmbedPolicy` (0xC6FD), `ProfileCalibrationSignature` (0xC6F4). `Read` throws `DngException` on a wrong magic or a missing `ColorMatrix1`.

- [ ] **Step 1: Failing tests** — hand-built minimal `.dcp` bytes (helper in the test file) in both byte orders → name, two illuminants, matrices, 2×2×1 hue/sat map, tone curve all read back; magic 42 → throws; truncated file → throws; dims/data mismatch → throws.
- [ ] **Step 2-5:** Run FAIL → implement (`CameraProfileReader.Read` now calls `ReadProfileTags`) → PASS → commit.

## Task F9: Profile writer and `.dcp` writer (`dcp-profile-writer`)

**Files:** Create `Imaging/Profile/CameraProfileWriter.cs`, `DcpProfileWriter.cs`; Modify `Writer/TiffWriter.cs`; Test `Imaging/DcpProfileWriterTests.cs`

**Interfaces — Produces:**
```csharp
public static class CameraProfileWriter
{ public static List<TiffEntryToWrite> BuildEntries(DngCameraProfile profile, bool bigEndian); }
public static class DcpProfileWriter
{ public static void Write(DngStream stream, DngCameraProfile profile, string uniqueCameraModel, bool bigEndian = false); }
// TiffWriter: public TiffWriter(bool bigEndian = false, ushort magic = 42)
// TagBuilder: SRationalArray(DngTagCode, ReadOnlySpan<double>, bool bigEndian, int denominator = 10000)
//             FloatArray(DngTagCode, ReadOnlySpan<float>, bool bigEndian)
```
`BuildEntries` emits every profile tag the reader understands after Tasks F4-F8, and nothing for null/default members.

- [ ] **Step 1: Failing tests** — write → `DcpProfileReader.Read` → equal: matrices within 1e-4, hue/sat and look-table floats exact, tone curve exact, encodings, offset, black render, name; both byte orders; a profile with no optional members writes and reads back.
- [ ] **Step 2-5:** Run FAIL → implement → PASS → commit.

## Task F10: Embed a profile in a DNG (`dng-embed-modified-profile`)

**Files:** Create `Writer/DngCopier.cs`; Modify `Validate/Program.cs` (`RoundTripDng`, `BuildIfdToWrite`, options, help); Test `Writer/DngCopierTests.cs`; check `Golden/GoldenRoundTripDiffTests.cs`

**Interfaces — Produces:**
```csharp
public static class DngCopier
{
    public static void Copy(DngStream source, DngContainer container, DngStream dest,
                            DngCameraProfile? replaceProfile = null);
}
```
Today's `-dng` drops `StripOffsets`/`TileOffsets`, so its output has no pixel data and native cannot render it. `Copy` relocates every strip and tile as a `DeferredBlob` and writes the offsets. With `replaceProfile`, all profile tags are removed from IFD 0 and replaced by `CameraProfileWriter.BuildEntries`. CLI: `-dng` uses `DngCopier`; new `-profile <file.dcp>` applies an external profile to renders and to `-dng` output.

- [ ] **Step 1: Failing tests**
```csharp
[Fact] public void Copy_preserves_stage1_pixels()        // gradient + 4096 checkerboard fixtures: ReadStage1 bytes equal before/after
[Fact] public void Copy_preserves_subifd_images()        // fixture with a SubIFD image
[Fact] public void Copy_big_endian()
[Fact] public void ReplaceProfile_round_trips()          // edited ColorMatrix + added tone curve read back; old-only tags gone
[Fact] public void Copy_then_render_equals_override()    // RenderRgb8(copy with profile P) == RenderRgb8(original, ProfileOverride: P)
```
- [ ] **Step 2-4:** Run FAIL → implement → PASS. Update `GoldenRoundTripDiffTests` expectations if the offset tags now appear.
- [ ] **Step 5:** Commit `Add DngCopier with pixel relocation and profile replacement`.

## Task F11: 16-bit and PNG output (`render-16bit-output`)

**Files:** Modify `Render/Stage3Renderer.cs`, `Render/DngRenderer.cs`, `Validate/Program.cs`; Create `src/DngSharp.Dng.Sdk.Preview/PngEncoder.cs`; Test `Render/Stage3RendererTests.cs`, a Preview encoder test beside the existing ones

**Interfaces — Produces:**
```csharp
// Stage3Renderer: public static Span<ushort> GammaAndQuantize16(SimpleImage src, ushort[] dest, DngHost? host = null);
// DngRenderer:    public static ushort[] RenderRgb16(PreparedNegative n, RenderSettings s, DngHost? host = null);
// Preview:        public static class PngEncoder { public static byte[] Encode(ReadOnlySpan<byte> rgb8, int width, int height); }
```
CLI: `-16` makes `-tif` write 16-bit (as `dng_validate -16`); `-png <file>` writes 8-bit PNG. `-16` with `-jpeg`/`-webp`/`-png` is an error.

- [ ] **Step 1: Failing tests** — `GammaAndQuantize16` of 0 / 1.0 / 0.5-linear gives 0 / 65535 / `round(SrgbGamma(0.5)*65535)`; `RenderRgb16 >> 8` is within 1 of `RenderRgb8` on the gradient fixture; PNG decodes (SkiaSharp) to the same bytes it was given; `-16 -jpeg` exits non-zero.
- [ ] **Step 2-5:** Run FAIL → implement → PASS → commit.

## Task F12: Back-end interface (`cpu-gpu-shared-render-interface`)

**Files:** Create `Render/IRenderBackend.cs`, `Render/CpuRenderBackend.cs`, `src/DngSharp.Dng.Sdk.Gpu/GpuRenderBackend.cs`; Test `tests/DngSharp.Dng.Sdk.Gpu.Tests/RenderBackendTests.cs`

**Interfaces — Produces:**
```csharp
public interface IRenderBackend
{
    string Name { get; }
    bool CanRender(PreparedNegative n, RenderSettings s);
    byte[] RenderRgb8(PreparedNegative n, RenderSettings s);
}
public sealed class CpuRenderBackend(DngHost? host = null) : IRenderBackend      // delegates to DngRenderer; CanRender always true
public sealed class GpuRenderBackend(GpuRenderPipeline pipeline) : IRenderBackend
```
`GpuRenderBackend.CanRender` is false when the active profile has a look table, `Srgb` table encoding, a non-zero exposure offset, `DefaultBlackRender.None`, an HDR dynamic range, or no tone curve (the GPU path has no ACR3 curve). `RenderRgb8` throws `NotSupportedException` when `CanRender` is false.

- [ ] **Step 1: Failing tests** — gradient fixture with an explicit linear tone curve: CPU and GPU outputs differ by at most 1 code value per sample; a profile with a look table → GPU `CanRender` false and `RenderRgb8` throws; CPU `CanRender` true for every case.
- [ ] **Step 2-5:** Run FAIL → implement → PASS → commit.

## Task F13: Reference render diff (`golden-artifacts-missing`, `golden-rendered-diff`)

**Files:** Modify `tests/golden/README.md`, `tests/golden/SKIP.md`, `tests/golden/capture.ps1`; Create `tests/DngSharp.Dng.Sdk.Tests/Golden/GoldenRenderedDiffTests.cs`

Decision (mine; say if you want otherwise): goldens are **not** committed, because they derive from Adobe's sample files and binary. The README is corrected to say they are local artifacts, and tests skip when they are absent, as the other golden tests already do. `capture.ps1` takes the SDK root from `$env:DNG_SDK_ROOT`, defaulting to `dng_sdk_1_7_1`.

- [ ] **Step 1: Write the test** — for each `tests/golden/<sample>/rendered.tif` with its source DNG present: `DngRenderer.RenderRgb8` vs the golden via `GoldenTiffReader`; compute mean, 99th-percentile and max ΔE2000 over all pixels (`CieLab`); assert same dimensions, mean ≤ 1.0, p99 ≤ 3.0. Print the three numbers per sample. Samples listed in `SKIP.md` with a reason are skipped.
- [ ] **Step 2:** Run with no goldens present → all cases report skipped, none fail.
- [ ] **Step 3 [native]:** With the SDK present, run `capture.ps1`, run the test, and for each failing sample either fix the cause or add it to `SKIP.md` naming the unimplemented feature (for example RGB tables, gain table map, warp).
- [ ] **Step 4:** Update README; commit.

---

### Order and dependencies

```
1 ─────────────────────────────┐
2 ── 3[native] ── 4 ── 5 ── 6 ── 7[native] ── 12 ── 13
              └── 8 ── 9 ── 10
2 ── 11
```
The native SDK is present, so the tasks run in label order F1 to F13.

---

# Part 2 — Gain table map and RGB tables (G1–G11)

**Architecture:** Each feature gets a parsed model class beside `DngCameraProfile`, a row-level applier in `Render/`, and one new optional parameter on `Stage3Renderer.Render`. The gain table map runs before exposure; RGB tables run after the tone curve; both operate in linear ProPhoto (RIMM), CPU only. RGB tables additionally need the DNG's semantic masks, which the port indexes but does not yet read.

**Tech Stack:** .NET 10, C#, xUnit. Native reference: `dng_sdk_1_7_1/` (present, with `dng_validate.exe` built at `dng_sdk/targets/win/release64_x64/`).

**Spec:** `TODO.md` items `profile-gain-table-map` and `profile-rgb-tables`; DNG spec 1.7.1 (`dng_sdk_1_7_1/DNG_Spec_1_7_1_0.pdf`), tags ProfileGainTableMap, ProfileGainTableMap2, RGBTables, SemanticName, MaskSubArea.


### Global Constraints

- Target `net10.0`; no new NuGet packages; SDK code stays AOT-safe.
- Port from the native source; do not reconstruct formulas from memory. Native paths below are relative to `dng_sdk_1_7_1/dng_sdk/source/`. Cite the native file and function in a comment on each ported method.
- Tag payloads are read in the file's byte order (native reads them straight from the IFD stream).
- Tests in `tests/DngSharp.Dng.Sdk.Tests/<area>/`. Tests that need `dng_sdk_1_7_1/` or `dng_validate.exe` skip when it is absent, the way existing golden tests do; CI never has it.
- Limits, verbatim from native: gain `[1/4096, 4096]` (`kProfileGainTableMap_MinGainValue` / `MaxGainValue`), gamma `[0.125, 8.0]`, RGB table divisions `[2, 32]`, at most 20 RGB tables, pixel type `0..2`.
- Every task ends with `dotnet test Dng.slnx` green and one commit. A change to rendered pixels updates pinned hashes in the same commit.
- GPU kernels are not extended. `GpuRenderBackend.CanRender` returns false when the active profile has a gain table map or RGB tables (add to Task G3 and Task G8).

### Not in this plan

- `ExtraCameraProfiles` (0xC6F5) and choosing among several embedded profiles. Sample `04_PGTM2_per_profile.dng` keeps a per-profile map there; this plan covers the maps in IFD 0, the raw IFD and a `.dcp`. See Task G4 Step 3.
- 1D RGB tables and the XMP "big table" encodings in `dng_big_table.cpp`; the `RGBTables` tag holds 3D tables only.

### Review Focus

1. **A tag whose header lies about its size** — points or divisions implying more data than the tag holds, or products that overflow 32 bits: `DngException` before any allocation. Tasks G1 and G5.
2. **Cropped images** — the gain map is positioned relative to the *uncropped* Stage 3 bounds, but the port crops before rendering. A map applied to a cropped image must land where native puts it. Task G3.
3. **Non-finite values** — NaN/∞ pixels, weights or header floats: output stays finite; bad headers are rejected. Tasks G1, G3, G6.
4. **Tables naming a mask the file does not have** are silently ignored (native behaviour); two unnamed (background) tables is an error. Tasks G5 and G9.
5. **Semantic mask at a different resolution or sub-area than the image** — resampled to the render area, not indexed 1:1. Task G8.

### File map

| File | Responsibility |
|---|---|
| `src/DngSharp.Dng.Sdk/Imaging/Profile/GainTableMap.cs` (new) | model, parse, serialize |
| `src/DngSharp.Dng.Sdk/Render/GainTableMapApplier.cs` (new) | per-row gain application |
| `src/DngSharp.Dng.Sdk/Imaging/Profile/RgbTable.cs`, `MaskedRgbTables.cs` (new) | model, parse, serialize |
| `src/DngSharp.Dng.Sdk/Render/RgbTableTransform.cs` (new) | one table: encode → 3D lookup → decode |
| `src/DngSharp.Dng.Sdk/Render/MaskedRgbTablesApplier.cs` (new) | pair tables with masks; weighted-sum / sequential compositing |
| `src/DngSharp.Dng.Sdk/Pipeline/SemanticMaskReader.cs`, `Imaging/SemanticMask.cs` (new) | read named masks |
| `DngCameraProfile.cs`, `CameraProfileReader.cs`, `StripReader.cs`, `StripReaderResult.cs`, `Stage3Renderer.cs`, `DngRenderer.cs`, `CameraProfileWriter.cs`, `DngBackwardVersion.cs`, `GpuRenderBackend.cs` (modify) | as each task states |
| `tools/SyntheticImageGenerator/Program.cs` (modify) | `--golden-rgbtables` fixtures |

---

### Part A — Profile gain table map

## Task G1: Model and parser

**Files:** Create `Imaging/Profile/GainTableMap.cs`; Test `Imaging/GainTableMapTests.cs`

**Interfaces — Produces:**
```csharp
namespace DngSharp.Dng.Sdk.Imaging.Profile;
public enum GainTableDataType : uint { UInt8 = 0, UInt16 = 1, Float16 = 2, Float32 = 3 }
public sealed class GainTableMap
{
    public int PointsV { get; }  public int PointsH { get; }
    public double SpacingV { get; }  public double SpacingH { get; }
    public double OriginV { get; }  public double OriginH { get; }
    public int NumTablePoints { get; }
    public ReadOnlySpan<float> InputWeights { get; }          // 5 values
    public GainTableDataType DataType { get; }                // Float32 for version-1 tags
    public float Gamma { get; }  public float GainMin { get; }  public float GainMax { get; }
    public float Entry(int row, int col, int table);          // decoded gain
    public static GainTableMap Parse(ReadOnlySpan<byte> tag, bool version2, bool bigEndian);
    public byte[] ToBytes(bool version2, bool bigEndian);     // re-emits the original integer samples when unchanged
}
```
Port from `dng_gain_map.cpp`: `dng_gain_table_map::GetStream` (line 865; header 64 bytes for v1, 80 for v2; field order v, h points → v, h spacing → v, h origin → table points → 5 weights → dataType, gamma, gainMin, gainMax; integer-sample decoding in the loop from line 1079) and `PutStream` (~line 690). Rules to keep: `PointsV == 1` forces spacing 1 / origin 0 on that axis (same for H); reject points < 1, non-finite or non-positive spacing (checked after narrowing to `float`), non-finite origin, table points < 1, data type > 3, gamma or gains outside the Global Constraints ranges, and a tag shorter than header + data (size computed with overflow checks).

- [ ] **Step 1: Write failing tests** (a `BuildTag(...)` helper in the test file writes header + samples)
```csharp
[Theory] [InlineData(false)] [InlineData(true)]
public void Parses_v2_float32(bool bigEndian)     // 2×3 points, 4 table points: every field and Entry(r,c,t) round-trips
[Fact] public void Parses_v1_defaults()           // 64-byte header → DataType Float32, Gamma 1, GainMin/Max 1
[Theory] [InlineData(GainTableDataType.UInt8)] [InlineData(GainTableDataType.UInt16)] [InlineData(GainTableDataType.Float16)]
public void Decodes_sample_types(GainTableDataType t)  // UInt8 sample 0 → GainMin, 255 → GainMax; UInt16 0/65535 likewise; Float16 1.5 exact
[Fact] public void Single_point_axis_forces_spacing_and_origin()
[Theory] /* truncated header; data shorter than points imply; points 0; spacing 0, NaN; gamma 0.1, 9, NaN; gainMin 0; gainMax 5000; dataType 4; points 65536×65536×16 */
public void Rejects_bad_tag(byte[] tag, bool v2) => Assert.Throws<DngException>(() => GainTableMap.Parse(tag, v2, false));
[Fact] public void ToBytes_round_trips_all_types() // Parse(ToBytes(x)) equals x; UInt8 input is byte-identical
```
- [ ] **Step 2:** Run `--filter FullyQualifiedName~GainTableMapTests` → FAIL. **Step 3:** Implement. **Step 4:** Run → PASS. **Step 5:** Commit.

## Task G2: Read the tags

**Files:** Modify `Imaging/Profile/DngCameraProfile.cs`, `CameraProfileReader.cs`, `Pipeline/StripReader.cs`; Test `Imaging/CameraProfileReaderTests.cs`, `Golden/GoldenGainTableMapTests.cs` (new)

**Interfaces — Produces:**
```csharp
// DngCameraProfile — replaces the byte[] payload API:
public GainTableMap? GainTableMap { get; }
public GainTableSource GainTableSource { get; }                       // unchanged enum
public void SetGainTable(GainTableSource source, GainTableMap? map);  // same precedence rule: CameraProfileIfd > Ifd0 > RawIfdLegacy
```
Sources: `ProfileGainTableMap2` (0xCD40) in IFD 0 → `Ifd0`; the same tag read through `CameraProfileReader.ReadProfileTags` from a `.dcp` → `CameraProfileIfd`; `ProfileGainTableMap` (0xCD2D) in the raw IFD → `RawIfdLegacy`, read where `StripReader.ReadStage1` already has the raw IFD. When there is no profile object, create one to hold the map.

- [ ] **Step 1: Failing tests** — a synthetic DNG with only the raw-IFD tag yields `RawIfdLegacy`; with both tags, the IFD 0 map wins (assert on a distinguishing `Gamma`); for samples `04`…`08` (skip if absent) the map parses and `DataType` is, for 05/06/07/08, `UInt8`/`UInt16`/`Float16`/`Float32`; update `DngCameraProfile` tests that used the old `ReadOnlySpan<byte>` API.
- [ ] **Step 2-5:** Run FAIL → implement → PASS → commit.

## Task G3: Apply during render

**Files:** Create `Render/GainTableMapApplier.cs`; Modify `Render/Stage3Renderer.cs`, `Render/DngRenderer.cs`, `src/DngSharp.Dng.Sdk.Gpu/GpuRenderBackend.cs`; Test `Render/GainTableMapApplierTests.cs`, `Render/DngRendererTests.cs`

**Interfaces — Produces:**
```csharp
public static class GainTableMapApplier
{
    // row/left are in uncropped Stage-3 pixel coordinates; imageArea is the uncropped Stage-3 bounds.
    public static void ApplyRow(Span<float> r, Span<float> g, Span<float> b, int row, int left,
        DngRect imageArea, float exposureWeightGain, GainTableMap map, bool supportOverrange);
}
// PreparedNegative gains:  public DngRect UncroppedBounds { get; init; }   public DngPoint CropOrigin { get; init; }
// Stage3Renderer.Render gains:  GainTableMap? gainTableMap = null, DngRect? gainMapImageArea = null, DngPoint gainMapOffset = default
```
Port `RefBaselineProfileGainTableMap` (`dng_reference.cpp` line 3263) exactly, including the half-pixel offset, the five-term weight (R, G, B, min, max), `weight *= exposureWeightGain`, the finite check, gamma, `weightScaled = weight * tableSize`, and the trilinear blend. Position in the per-pixel order (`dng_render.cpp` ~1929): after HueSatMap, **before** exposure. `exposureWeightGain = 2^(total baseline exposure)` where total is what `dng_render.cpp` line 1024 computes (`TotalBaselineExposure` minus the term on that line — read it and match). `supportOverrange` is true for HDR profiles, false otherwise (clamps to [0,1]).

Cropping: native applies the map over the uncropped Stage 3 bounds. `DngRenderer.Prepare` records the pre-crop bounds and the crop origin (accumulated over the default-crop and mask-crop steps); `RenderLinear` passes them so pixel (x, y) of the cropped image samples the map at (x + CropOrigin.H, y + CropOrigin.V) within `UncroppedBounds`.

- [ ] **Step 1: Failing tests**
```csharp
[Fact] public void Uniform_gain_scales_rgb()            // all entries 2.0 → output = 2 × input (overrange on)
[Fact] public void Clamps_without_overrange()           // gain 4 on 0.5 → 1.0
[Fact] public void Horizontal_ramp_interpolates()       // 1×2 points gains 1 and 3: at the centre column of a 100-wide image gain ≈ 2.0 ±0.02, endpoints 1 and 3
[Fact] public void Table_axis_selects_by_weight()       // 2 table points (1, 2), weights (0,0,0,0,1): pixel max 0 → gain 1; max ≥ 1 → gain 2
[Fact] public void Exposure_gain_scales_weight()        // same pixel, exposureWeightGain 2 vs 1 → different table position
[Fact] public void Gamma_applies_to_weight()
[Fact] public void NaN_pixel_gives_finite_output()
[Fact] public void Crop_offset_matches_uncropped()      // render a bordered fixture cropped vs uncropped: the shared region is equal within 1e-6
[Fact] public void Null_map_is_noop()                   // Render(..., gainTableMap: null) byte-equal to before
```
- [ ] **Step 2-4:** Run FAIL → implement (a non-null map forces the scalar path) → PASS. `GpuRenderBackend.CanRender` returns false when `GainTableMap` is non-null; add that assertion to `RenderBackendTests`.
- [ ] **Step 5:** Commit.

## Task G4: Match native on the PGTM samples

**Files:** Modify `tests/golden/SKIP.md`; Test `Golden/GoldenRenderedDiffTests.cs`

- [ ] **Step 1:** Run `tests/golden/capture.ps1`, then `GoldenRenderedDiffTests` for `05`…`08`. Expected: mean ΔE ≤ 1.0, p99 ≤ 3.0.
- [ ] **Step 2:** For any sample over the threshold, diff stage by stage (`dng_validate -3` vs the port's Stage 3 first, to separate a gain-map error from an upstream one) and fix. Remove passing samples from `SKIP.md`.
- [ ] **Step 3:** Sample `04`: run native with `-v` and confirm which profile and which map it renders with. If it uses the IFD 0 map, `04` must pass like the others. If it uses a map from `ExtraCameraProfiles`, leave `04` in `SKIP.md` with the reason "per-profile map in ExtraCameraProfiles — not read" and add an `extra-camera-profiles` item to `TODO.md`.
- [ ] **Step 4:** Commit.

---

### Part B — RGB tables

## Task G5: Model and parser

**Files:** Create `Imaging/Profile/RgbTable.cs`, `Imaging/Profile/MaskedRgbTables.cs`; Test `Imaging/MaskedRgbTablesTests.cs`

**Interfaces — Produces:**
```csharp
public enum RgbTablePixelType : byte { UInt8 = 0, UInt16 = 1, Float32 = 2 }
public enum RgbTableGamma    { Linear, Srgb, Gamma18, Gamma22, Rec2020 }
public enum RgbTablePrimaries{ Srgb, AdobeRgb, ProPhoto, DisplayP3, Rec2020 }
public enum RgbTableGamut    { Clip, Extend }
public enum RgbTableComposite : uint { WeightedSum = 0, Sequential = 1 }
public sealed class RgbTable
{
    public string SemanticName { get; }                 // empty = background table
    public int Divisions { get; }                       // 2..32
    public RgbTablePixelType PixelType { get; }
    public RgbTableGamma Gamma { get; }  public RgbTablePrimaries Primaries { get; }  public RgbTableGamut Gamut { get; }
    public ReadOnlySpan<ushort> Samples { get; }        // Divisions³ × 3, order r (outer), g, b (inner); 65535 = 1.0
}
public sealed class MaskedRgbTables
{
    public RgbTableComposite CompositeMethod { get; }
    public IReadOnlyList<RgbTable> Tables { get; }
    public static MaskedRgbTables? Parse(ReadOnlySpan<byte> tag, bool isDraft, bool bigEndian);   // null when numTables == 0
    public byte[] ToBytes(bool bigEndian);              // final (non-draft) layout; original sample bytes re-emitted
}
```
Port `dng_masked_rgb_tables::GetStream` (`dng_big_table.cpp` line 4963), `dng_masked_rgb_table::GetStream` (line 4038, including the three sample conversions: u8 ×257, u16 copy, float ×65535 with the clamp/round it uses), the `Check*` functions (line 3924 on), the value→enum mappers (`GammaValueToEnum`, `ColorPrimariesValueToEnum`, `GamutValueToEnum` — copy the numeric codes from there, do not assume they equal the enum order), and both `Validate` methods (at most one empty-name table; the primaries/gamut rule at `dng_big_table.h` line 723). Layout: `numTables` u32; `compositeMethod` u32 (absent when `isDraft`); per table: name length u16, name bytes, then one byte each for divisions, pixel type, gamma, primaries, gamut, then samples. Every read is bounds-checked against the tag end.

- [ ] **Step 1: Failing tests**
```csharp
[Fact] public void Zero_tables_is_null()
[Theory] [InlineData(false)] [InlineData(true)] public void Parses_two_tables(bool bigEndian)   // names, enums, composite method, first/last sample
[Fact] public void Draft_layout_has_no_composite_field()          // defaults to WeightedSum
[Theory] /* u8 255 → 65535; u16 passthrough; float 1.0 → 65535, 0.5 → 32768 (or native's rounding), 2.0 and -1 and NaN → per native */
public void Converts_sample_types(...)
[Theory] /* 21 tables; composite 2; divisions 1 and 33; pixel type 3; unknown gamma/primaries/gamut code; name length past tag end; samples truncated; two empty names; primaries≠ProPhoto with gamut Extend */
public void Rejects_bad_tag(byte[] tag) => Assert.Throws<DngException>(...)
[Fact] public void ToBytes_round_trips()                           // byte-identical for a non-draft input
```
- [ ] **Step 2-5:** Run FAIL → implement → PASS → commit.

## Task G6: One table's transform

**Files:** Create `Render/RgbTableTransform.cs`; Test `Render/RgbTableTransformTests.cs`

**Interfaces — Produces:**
```csharp
public sealed class RgbTableTransform
{
    public RgbTableTransform(RgbTable table);
    // In place, linear ProPhoto. mask empty = apply fully; otherwise per-pixel 0..1 blend weight.
    public void Apply(Span<float> r, Span<float> g, Span<float> b, ReadOnlySpan<float> mask, bool supportOverrange);
}
```
Port `dng_rgb_to_rgb_table_data` — constructor (`dng_big_table.cpp` line 5122: ProPhoto↔table-primaries matrices, the gamma encode/decode function per `Gamma`; note `Rec2020` uses the Rec.709 encode function) and `Process_32` (line 5314) — together with `RefRGBtoRGBTable3D` (`dng_reference.cpp` line 3471). Follow native for the interpolation scheme, gamut `Clip` vs `Extend`, overrange handling and how the mask blends; do not substitute a different interpolation. Reuse `Stage3Renderer`'s existing color-space matrices where they are numerically the same as native's `MatrixToPCS`/`MatrixFromPCS` products; otherwise build them the native way.

- [ ] **Step 1: Failing tests**
```csharp
[Theory] /* every Gamma × Primaries with gamut Clip, divisions 17 */
public void Identity_table_is_noop(RgbTableGamma g, RgbTablePrimaries p)   // node value = node position → |out − in| < 2e-4 for in-gamut inputs
[Fact] public void Constant_table_maps_everything_to_that_color()
[Fact] public void Mask_zero_leaves_input_and_mask_one_applies_fully()     // and 0.5 gives the midpoint
[Fact] public void Clip_gamut_clamps_out_of_range_input()
[Fact] public void Extend_gamut_passes_overrange_per_native()              // expected value computed by hand from the native formula
[Fact] public void NaN_input_gives_finite_output()
```
- [ ] **Step 2-5:** Run FAIL → implement → PASS → commit.

## Task G7: Background table end to end

**Files:** Modify `DngCameraProfile.cs`, `CameraProfileReader.cs`, `Render/Stage3Renderer.cs`, `Render/DngRenderer.cs`, `GpuRenderBackend.cs`; Create `Render/MaskedRgbTablesApplier.cs`; Test `Render/DngRendererTests.cs`, `Imaging/CameraProfileReaderTests.cs`

**Interfaces — Produces:**
```csharp
// DngCameraProfile:  public MaskedRgbTables? RgbTables { get; set; }     // tags 0xCD3F (final) and 0xCD3B (draft); final wins if both
public sealed class MaskedRgbTablesApplier
{
    public MaskedRgbTablesApplier(MaskedRgbTables tables, IReadOnlyList<SemanticMask> masks);   // SemanticMask from Task G8; pass [] here
    public bool IsNop { get; }
    public void ApplyRow(Span<float> r, Span<float> g, Span<float> b, int row, int left, bool supportOverrange);
}
// Stage3Renderer.Render gains:  MaskedRgbTablesApplier? rgbTables = null
```
Order (`dng_render.cpp` ~2027): after the tone curve, before conversion to the output space. This task implements the background-only branch of `ProcessRGBTables` (`dng_render.cpp` line 1216): with no usable masked tables, apply the unnamed table to every pixel; named tables are ignored. `IsNop` is true when there is neither a background table nor a matched masked table, and `DngRenderer` then passes null.

- [ ] **Step 1: Failing tests** — reader returns two tables from a DNG carrying the tag; a gradient fixture with an identity background table renders byte-equal to no table; with a constant-gray table every pixel is that gray; with only a named table and no masks the render equals no table; GPU `CanRender` is false when `RgbTables` is set.
- [ ] **Step 2-5:** Run FAIL → implement → PASS → commit.

## Task G8: Semantic masks

**Files:** Create `Imaging/SemanticMask.cs`, `Pipeline/SemanticMaskReader.cs`; Modify `Render/DngRenderer.cs`; Test `Pipeline/SemanticMaskReaderTests.cs`

**Interfaces — Produces:**
```csharp
public sealed class SemanticMask
{
    public required string Name { get; init; }           // SemanticName 0xCD2E
    public string InstanceId { get; init; } = "";        // SemanticInstanceID 0xCD30
    public required SimpleImage Image { get; init; }     // single plane, normalised to Float32 0..1
    public DngRect? SubArea { get; init; }               // MaskSubArea 0xCD38
}
public static class SemanticMaskReader
{ public static IReadOnlyList<SemanticMask> ReadAll(DngStream stream, DngContainer container, CodecRegistry registry, DngHost? host = null); }
// PreparedNegative gains:  public IReadOnlyList<SemanticMask> SemanticMasks { get; init; } = [];
```
Read every IFD in `DngContainer.SemanticMaskIndices` (decode pixels the way `StripReader.ReadMaskImage` does). For the meaning of `MaskSubArea` and how a mask smaller than the image is mapped onto the render area, port the mask preparation in `dng_render_task::ProcessArea` (`dng_render.cpp` lines 1594-1780) and the semantic-mask parsing in `dng_negative.cpp`. `PreparedNegative` stores masks as read; resampling to the render area happens in Task G9's applier, which is given `UncroppedBounds` and `CropOrigin` (from Part A Task G3).

- [ ] **Step 1: Failing tests** — a synthetic DNG with two semantic-mask SubIFDs ("sky", "person") at half the image resolution reads back two masks with names, sizes, and known pixel values (0, 0.5, 1 → 0.0, 0.5 ±1/255, 1.0); a DNG with none returns an empty list; a mask IFD without `SemanticName` is skipped; more than `DngLimits.MaxSemanticMasks` throws.
- [ ] **Step 2-5:** Run FAIL → implement (extend `SyntheticDngBuilder` with an optional list of mask SubIFDs) → PASS → commit.

## Task G9: Masked compositing

**Files:** Modify `Render/MaskedRgbTablesApplier.cs`, `Render/DngRenderer.cs`; Test `Render/MaskedRgbTablesApplierTests.cs`

**Interfaces — Consumes:** `RgbTableTransform.Apply`, `SemanticMask`, `PreparedNegative.SemanticMasks/UncroppedBounds/CropOrigin`. **Produces:** the full behaviour behind `MaskedRgbTablesApplier` (signature from Task G7, plus constructor parameters `DngRect uncroppedBounds, DngPoint cropOrigin`).

Port: table↔mask pairing from `dng_masked_rgb_table_render_data::Initialize` (`dng_big_table.cpp` line 4439 — match by name; unmatched named tables dropped; in sequential mode the background table takes its place in table order with an empty mask); `ProcessRGBTables` (`dng_render.cpp` line 1216 — sequential: each table in order, in place, blended by its mask; weighted sum: each masked table applied to a copy of the source, background applied in place, then composited); and the compositing arithmetic in `RefMaskedRGBTables32` (`dng_reference.cpp` line 4052), including what happens where mask weights sum to less or more than 1 and when there is no background table.

- [ ] **Step 1: Failing tests** (constant-color tables make expected values exact)
```csharp
[Fact] public void WeightedSum_single_mask_blends_with_background()   // mask 0 → background color; 1 → table color; 0.5 → per native formula
[Fact] public void WeightedSum_no_background_uses_source_where_unmasked()
[Fact] public void WeightedSum_overlapping_masks_follow_native_normalisation()   // two masks both 1.0 at a pixel
[Fact] public void Sequential_applies_in_table_order()                // A then B ≠ B then A on an overlapping region
[Fact] public void Sequential_background_runs_at_its_index()
[Fact] public void Unmatched_table_name_is_ignored()
[Fact] public void Half_resolution_mask_is_resampled()                // mask edge lands at the scaled position, not at half the image
[Fact] public void Crop_offset_keeps_mask_aligned()                   // cropped vs uncropped render agree on the shared region
```
- [ ] **Step 2-5:** Run FAIL → implement → PASS → commit.

## Task G10: Match native on synthetic fixtures

No bundled sample file contains `RGBTables`, so native agreement needs generated files.

**Files:** Modify `tools/SyntheticImageGenerator/Program.cs`, `tests/golden/README.md`, `tests/golden/capture.ps1`; Create `tests/DngSharp.Dng.Sdk.Tests/Golden/GoldenRgbTablesDiffTests.cs`

- [ ] **Step 1:** Add `--golden-rgbtables` (mirroring the existing `--golden-opcodes`): writes, under `tests/golden/`, `16_synthetic_rgbtables_background/`, `17_synthetic_rgbtables_weighted/`, `18_synthetic_rgbtables_sequential/`, each a `sample.dng` — a 256×256 color-ramp LinearRaw DNG, DNG version 1.6, with a non-identity table (hue rotation; sRGB gamma, sRGB primaries, 17 divisions) and, for 17/18, two half-resolution semantic masks with an overlapping region. Uses `MaskedRgbTables.ToBytes`.
- [ ] **Step 2:** Extend `capture.ps1` to run `dng_validate -tif rendered.tif` on those folders.
- [ ] **Step 3:** `GoldenRgbTablesDiffTests`: for each folder with `rendered.tif` present, compare with `DngRenderer.RenderRgb8` — mean ΔE ≤ 0.5, max ≤ 2.0 (tighter than photo samples because the image is synthetic and smooth). Skip when absent.
- [ ] **Step 4:** Run with the native binary. If native rejects a fixture, the fixture is wrong: fix the generator until `dng_validate -v` prints the tables. Fix any port mismatch stage by stage.
- [ ] **Step 5:** Commit generator, script, test and README (not the generated files).

---

### Part C — Writing

## Task G11: Emit both tags

**Files:** Modify `Imaging/Profile/CameraProfileWriter.cs`, `Writer/DngBackwardVersion.cs`, `Writer/DngCopier.cs`; Test `Imaging/DcpProfileWriterTests.cs`, `Writer/DngCopierTests.cs`, `Writer/DngBackwardVersionTests.cs`

Rules: `CameraProfileWriter.BuildEntries` emits `ProfileGainTableMap2` (0xCD40, UNDEFINED, `ToBytes(version2: true)`) when `GainTableMap` is set and its source is not `RawIfdLegacy`, and `RGBTables` (0xCD3F, UNDEFINED) when `RgbTables` is set. `DngCopier` with `replaceProfile` leaves a raw-IFD `ProfileGainTableMap` and all semantic-mask IFDs untouched. `DngBackwardVersion`: RGB tables require 1.6.0.0 (add `HasRgbTables`); `HasProfileGainTableMap2` already requires 1.7.0.0.

- [ ] **Step 1: Failing tests** — `.dcp` write → read returns equal maps and tables (all gain data types, both byte orders); `DngCopier` with a profile carrying both: re-read profile equal, `RenderRgb8` of the copy equals `RenderRgb8` of the original with `ProfileOverride`; copying sample `05` (skip if absent) without a replacement keeps its render byte-identical; backward-version test for `HasRgbTables`.
- [ ] **Step 2-5:** Run FAIL → implement → PASS → commit. Move both `TODO.md` items to Done.

---

### Order

```
A:  1 ── 2 ── 3 ── 4
B:  5 ── 6 ── 7 ── 8 ── 9 ── 10        (9 uses UncroppedBounds/CropOrigin from A3)
C:  11  (after 4 and 10)
```
Parts A and B are independent up to Task G9. Part A is the smaller and has real sample files to check against, so do it first.

---

# Part 3 — Profile compare tool (T1–T4)

### What it is for

Adjust a camera color profile and see, at the same time, the original and the modified
render from two renderers, so the port's color can be tuned and checked. Optionally, a
reference image is supplied and the profile is adjusted (by hand or automatically) until
the render matches it.

### Assumptions to confirm

1. **The two renderers** are Adobe's native `dng_validate` (C++ DNG SDK 1.7.1) and this
   C# port. If the pair is instead the port's CPU and GPU paths, only Phase 3 changes.
2. **Reference images** arrive as ordinary 8- or 16-bit sRGB JPEG/TIFF/PNG files of the
   same scene as the DNG, possibly at a different size or crop.
3. Windows-first, single user, run locally. Not shipped in the NuGet package.

### What you see

```
+-----------------------------+---------------------------------------------+
| Profile                     |            original         modified        |
|  source: embedded | .dcp    |  native  [ dng_validate ] [ dng_validate ]  |
|  White balance  temp / tint |  C#      [ dngSharp     ] [ dngSharp     ]  |
|  Exposure offset            |  ref     [ reference image, if supplied  ]  |
|  Color matrix 1/2 (3x3)     |                                             |
|  Forward matrix 1/2 (3x3)   |  view: side-by-side | split | diff | blink   |
|  Hue/sat map: global hue,   |  probe: x,y  RGB + Lab per pane, dE vs ref  |
|    sat, value scale; per-   |  patches: click to add sample regions       |
|    hue-band tweaks          |                                             |
|  Tone curve: points         |  stats: mean / max / p99 dE (C# vs native,  |
|  [Auto-fit to reference]    |         C# vs ref), per patch and overall   |
|  [Reset] [Save .dcp] [Save  |                                             |
|   JSON] [Refresh native]    |                                             |
+-----------------------------+---------------------------------------------+
```

- Zoom and pan are linked across every pane.
- Edits re-render the C# "modified" pane immediately (preview resolution while dragging,
  full resolution on release).
- Native "modified" is slower (a temp DNG is written and `dng_validate` runs), so it
  refreshes on a button or after edits settle.
- Session state (DNG path, reference path, edits, patches) saves to a JSON file and can be
  reopened.

### How it gets built

A new project `tools/ProfileCompare` (ASP.NET Core minimal API on localhost + a single
static HTML/JS page). Reasons: the repo has no UI framework, the browser gives image
zoom/pan, sliders and a curve editor for free, and it runs on all three CI platforms.
Rejected: a desktop UI framework (new heavy dependency, slower to build) and a
command-line contact-sheet generator (no live adjustment, which is the whole point).

Server endpoints (sketch):

| Endpoint | Purpose |
|---|---|
| `POST /session` | open DNG (+ optional reference, `.dcp`), run the slow prepare step once |
| `GET /profile` / `PUT /profile` | read / replace the working profile edits |
| `GET /render/{renderer}/{variant}?scale=` | PNG of native or C#, original or modified |
| `GET /diff?a=&b=&mode=` | per-pixel dE heat map between two panes |
| `GET /probe?x=&y=` and `POST /patches` | values and dE at a point / over sample regions |
| `POST /fit` | auto-fit the profile to the reference over the patches |
| `POST /export?format=dcp\|json\|dng` | save the tuned profile |

### Phases

Each phase ends with something runnable. Tests are written first where there is behaviour
to test.

### (done by F1–F3) Phase 0 — SDK prerequisites (TODO items marked **[tool]**)

1. `render-pipeline-library`: extract `RenderAndSave` into a public `DngRenderer` with a
   slow `Prepare` and a fast `Render(prepared, profileOverride, options)`. Guard with a
   test that the CLI's output for the synthetic fixtures is byte-identical before/after.
2. `color-diff-metrics`: sRGB → Lab, dE2000, with tests against published reference pairs.
3. `acr3-default-tone-curve`: already planned in `TODO.md`; do it here so native and C#
   agree in shadows before any tuning starts. Un-skips the gradient test.

Done when: `dotnet test` is green and `DngSharp.Dng.Validate` renders through the library.

### Task T1 — Viewer, C# only

1. Scaffold `tools/ProfileCompare`, add to `Dng.slnx`.
2. Session open, prepared-image cache, `GET /render/csharp/original`.
3. Page with two linked panes (C# original / C# modified), probe readout.
4. Profile edit model: a list of edits layered over the source profile (white balance,
   exposure offset, matrix deltas, hue/sat global scales, tone-curve points), applied to a
   copy of `DngCameraProfile` before each render. Unit-test that an empty edit list
   reproduces the original render exactly.
5. Controls panel wired to `PUT /profile`; preview-scale render while dragging.

Done when: moving a slider visibly changes the C# modified pane within ~200 ms on a
24 MP DNG at preview scale.

### Task T2 — Reference image and matching

1. Load a reference image (SkiaSharp decode), show it as a third row.
2. Alignment: scale to the render's size; manual offset/crop controls for mismatched
   framing. (Automatic registration is out of scope for the first version.)
3. Patches: click-drag rectangles; store mean Lab per patch per pane.
4. Stats: per-patch and overall dE of C# modified vs reference; dE heat-map view.
5. Auto-fit: least-squares solve over the patches, in this order, each optional —
   exposure offset and white balance; a 3x3 correction folded into the forward matrix;
   per-hue-band hue/sat adjustments; tone-curve points from the patches' luminance.
   Test with a synthetic case: render a DNG with a known perturbed profile, use that as the
   reference, and assert the fit recovers it to within a dE tolerance.

Done when: given a reference rendered from a known perturbed profile, auto-fit brings
mean dE below 1.

### Task T3 — Native renderer

1. Setting for the `dng_validate.exe` path (env var / config / command-line flag); the tool
   works without it and hides the native row.
2. Native original: run `dng_validate -tif` on the source DNG, cache by file hash.
3. `dng-embed-modified-profile` + native modified: write a temp DNG with the edited
   profile embedded, run `dng_validate`, cache by profile hash. Runs off the request
   thread; the pane shows a "stale" badge until it finishes.
4. Full 2x2 (+ reference) grid; stats add C# vs native for both original and modified —
   the modified-pair dE is the number that says whether the port tracks native under the
   adjustment.

Done when: all four panes show for a sample DNG and the stats table is populated.

### Task T4 — Profile in/out (the SDK side is F8–F10; this phase is the tool UI for it)

1. `dcp-profile-reader`: load an external `.dcp` as the starting profile.
2. `dcp-profile-writer`: save the tuned profile as `.dcp`; also JSON (edits only) and a
   DNG with the profile embedded.
3. Round-trip test: write → read → render is identical.

### Later (not in this plan)

`profile-look-table`, `profile-huesat-map-encoding`, `profile-rgb-tables`,
`profile-gain-table-map`, 16-bit output, and a CPU/GPU pane pair. The tool should show a
warning banner when the loaded profile contains a feature the port ignores (for example a
look table), since native and C# cannot match in that case.

### Risks

- **Native cannot be redistributed.** The tool must degrade cleanly when `dng_validate`
  is absent, and CI must not depend on it.
- **Fitting to an arbitrary reference is under-determined.** A reference produced by
  another raw developer includes that program's tone curve, look and local adjustments.
  The fit can match patches but not necessarily the whole image; the stats make this
  visible rather than hiding it.
- **Unimplemented profile features** (look table and the rest) make native and C#
  disagree for reasons no adjustment can fix. Hence the warning banner.
- **Render speed.** Full-resolution CPU renders may be too slow for dragging; mitigated by
  preview-scale renders and, if needed, the existing GPU path.
