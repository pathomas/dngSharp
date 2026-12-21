# Camera white point fix — implementation plan

> **For agentic workers:** Work step by step. Each step ends with a verification command and a commit. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Make the managed camera-to-XYZ (white balance) derivation match native `dng_color_spec` so that neutral greys and colour renders agree with `dng_validate` to within 1 code on synthetic fixtures, without regressing the golden samples.

**Architecture:** Replace the direct `1/AsShotNeutral` white-balance diagonal in `Stage3Renderer.ResolveCameraToXyzD50` with native's chain: white point from neutral (iterative `NeutralToXY`), or AsShotWhiteXY, or D55; colour matrices interpolated at that white point; camera white = normalised `ColorMatrix(white) · XYtoXYZ(white)`; forward matrix normalised by `inv(diag(refCameraWhite))`.

**Tech Stack:** C# (.NET 10), xUnit, existing `DngMatrix`, `CameraColorMatrix`, `ColorSpec`.

**Source of truth:** `dng_sdk_1_7_1/dng_sdk/source/dng_color_spec.cpp` (`SetWhiteXY` 516, `FindXYZtoCamera` 271/301/464, `NeutralToXY` 659, constructor 61–265) and `dng_render.cpp` 920–956 (white point selection).

## Findings this plan fixes

1. **Neutral used as a diagonal.** We compute `D = diag(1/neutral)`. Native derives the white point from the neutral and divides by the *camera white implied by the colour matrix at that point*. These agree only when the profile matches the neutral, so synthetic identity-matrix fixtures diverge by about 5% (grey ramp, neutral (1,1,1): native 228, ours 243 at column 56).
2. **No camera-white normalisation.** Native uses `FM · inv(diag(refCameraWhite)) · inv(AB·CC)`. We use `FM · diag(1/neutral) · inv(AB·CC)`.
3. **Unscaled fallback.** With neither neutral nor AsShotWhiteXY we return `FM` untouched. Native uses D55.
4. **Kelvin, not chromaticity.** `CameraColorMatrix.BuildCameraToXyzD50` interpolates the matrices by an estimated Kelvin (`EstimateAsShotKelvin`, default 6500). Native interpolates by the white point's chromaticity (`FindXYZtoCamera(white)`, with the temperature derived from xy).
5. **Single-matrix (ColorMatrix only) path.** Native computes `fCameraToPCS = inv(fPCStoCamera)` with a `MapWhiteMatrix` scale. We do not.

## Global constraints

- Golden samples 01–14 must not regress: the GoldenRenderedDiffTests thresholds stay (mean ΔE ≤ 1.0, p99 ≤ 3.0) and no sample moves by more than 0.1 mean ΔE without a written reason.
- Pixel-hash pins in `DngRendererTests` and `GoldenParallelPipelineTests` change only where this fix changes the output, and each re-pin is listed in the commit message with the old and new hash.
- GPU path receives the matrix from the CPU resolver, so GPU equivalence tests must still pass.
- No model identifiers in commit messages.

## Review focus (inputs most likely to break in use)

1. Files with AsShotNeutral **and** a dual-illuminant profile (real cameras) — the common case; must match native.
2. Files with AsShotWhiteXY only.
3. Files with no white tag at all (D55 default now, previously 6500).
4. Profiles with ColorMatrix only (no ForwardMatrix).
5. Neutral with a zero or negative channel (native rejects via `Pin` 0.001; we currently return FM).

---

### Task 1: Native oracle fixtures

**Files:**
- Create: `tests/DngSharp.Dng.Sdk.Tests/Golden/WhiteBalanceFixtureTests.cs`
- Native values are kept inline in the test (not a JSON file), recorded from `dng_validate` on 2026-12-18.
- Test: the same file

**Interfaces:**
- Consumes: `SyntheticDngBuilder.BuildLinearRawDng`, `DngCopier.Copy`, `DngRenderer.RenderLinear` / `Quantize8`.
- Produces: `WhiteBalanceFixtureTests` with `[Theory]` over fixtures `wb_none`, `wb_neutral_1_1_1`, `wb_neutral_real_dual`, `wb_whitexy_d65`, `wb_colormatrix_only`.

- [ ] **Step 1: Generate the fixtures and their native renders (once, not checked in as DNGs).** Use the generator from the experiment (grey ramp 64×64, identity profile, exposure 0, with and without `AsShotNeutral` (1,1,1)). Render each with `dng_validate -tif` and record column 8/24/40/56 values into the JSON. Expected values from this session: `wb_none` SDR col 56 = 237; `wb_neutral_1_1_1` SDR col 56 = 228.
- [ ] **Step 2: Write the failing test.** For each fixture, render with our pipeline and assert each recorded column is within ±1 code of native. Expected: FAIL on `wb_none` and `wb_neutral_1_1_1` today.
- [ ] **Step 3: Run and confirm the failure is the measured gap.** `dotnet test tests/DngSharp.Dng.Sdk.Tests --filter FullyQualifiedName~WhiteBalanceFixtureTests` — expect FAIL with the ~5% offsets.
- [ ] **Step 4: Commit** `Add native-oracle white balance fixtures (failing)`.

### Task 2: Port `NeutralToXY` and `FindXYZtoCamera` (white-point driven matrices)

**Files:**
- Create: `src/DngSharp.Dng.Sdk/Color/CameraWhitePoint.cs` (NeutralToXY, FindXYZtoCamera for single, dual and triple)
- Modify: `src/DngSharp.Dng.Sdk/Render/CameraColorMatrix.cs` (add `BuildForWhitePoint(profile, XyCoord white)`; keep `BuildCameraToXyzD50(profile, kelvin)` for existing callers until Task 4)
- Test: `tests/DngSharp.Dng.Sdk.Tests/Color/CameraWhitePointTests.cs`

**Interfaces:**
- Consumes: `DngCameraProfile` matrices and illuminants; `ColorSpec.InterpolationWeight`.
- Produces: `XyCoord CameraWhitePoint.NeutralToXY(DngCameraProfile profile, DngVector neutral)`; `DngMatrix CameraWhitePoint.FindXyzToCamera(DngCameraProfile profile, XyCoord white, out DngMatrix forward, out DngMatrix reduction, out DngMatrix calibration)`.

- [ ] **Step 1: Failing unit tests.** (a) `NeutralToXY` on a single-matrix profile converges within 1e-7 in ≤30 passes to the value native gives for the same input (record it from `dng_validate` or a small native test). (b) For a dual profile, `FindXyzToCamera` at D50 equals the Kelvin-based result within 1e-6 (the two agree at a calibration illuminant).
- [ ] **Step 2: Run and see them fail (missing type).**
- [ ] **Step 3: Implement.** Port the three `FindXYZtoCamera_*` branches verbatim in structure; the iteration in `NeutralToXY` uses `kMaxPasses = 30` and the `1e-7` stop. Note native's `D50_xy_coord` seed.
- [ ] **Step 4: Run the new tests; then full SDK suite (`dotnet test tests/DngSharp.Dng.Sdk.Tests`) must still pass 754+.**
- [ ] **Step 5: Commit** `Port native white-point matrix selection (NeutralToXY, FindXYZtoCamera)`.

### Task 3: Camera white and forward-matrix normalisation

**Files:**
- Modify: `src/DngSharp.Dng.Sdk/Render/Stage3Renderer.cs` (`ResolveCameraToXyzD50`)
- Create: `src/DngSharp.Dng.Sdk/Color/CameraWhite.cs` (`CameraWhite.Compute(colorMatrix, white)` = normalise by max entry, pin to [0.001, 1])
- Test: `tests/DngSharp.Dng.Sdk.Tests/Color/CameraWhiteTests.cs`

**Interfaces:**
- Consumes: Task 2's `FindXyzToCamera`, `CameraWhitePoint.NeutralToXY`.
- Produces: `DngMatrix Stage3Renderer.ResolveCameraToXyzD50(profile, shared)` now returning `FM · inv(diag(refCameraWhite)) · inv(AB·CC)` where `refCameraWhite = inv(AB·CC) · cameraWhite`.

- [ ] **Step 1: Failing unit test.** For the identity-matrix profile with neutral (1,1,1), `ResolveCameraToXyzD50` must equal the native-derived matrix (record the 9 values from native's fCameraToPCS for that case).
- [ ] **Step 2: Implement** the native formula. Delete the `wbDiag = diag(1/neutral)` line.
- [ ] **Step 3 (corrected): `wb_neutral_1_1_1` does NOT pass after this task.** Its fixture profile has a ColorMatrix and no ForwardMatrix, so it takes the ColorMatrix-only path, which is Task 5. Task 3 is verified by the golden samples (all carry forward matrices) and needs a forward-matrix fixture for an exact native check; that fixture is added with Task 6.
- [ ] **Step 4: Run the golden suite and record each sample's mean ΔE before and after.** Expected: real samples unchanged within 0.1; any larger move is a stop-and-investigate, not a re-pin.
- [ ] **Step 5: Commit** `Normalise forward matrix by the reference camera white (native CameraToPCS)`.

### Task 4: Default white point and the no-neutral path

**Files:**
- Modify: `src/DngSharp.Dng.Sdk/Render/Stage3Renderer.cs` (`EstimateAsShotKelvin`, `ResolveCameraToXyzD50` fallback)
- Test: `tests/DngSharp.Dng.Sdk.Tests/Render/WhitePointSelectionTests.cs`

**Interfaces:**
- Consumes: Task 3.
- Produces: `XyCoord Stage3Renderer.SelectWhitePoint(DngShared shared, DngCameraProfile profile)` with order: `neutral → NeutralToXY`, `AsShotWhiteXY`, else `D55 (0.33242, 0.34743)`.

- [ ] **Step 1: Failing tests.** No tags → white is D55 (not 6500 K). AsShotWhiteXY only → that chromaticity is used directly. `wb_none` fixture now expected to pass.
- [ ] **Step 2: Implement** `SelectWhitePoint`; route `ResolveCameraToXyzD50` through it; remove the unscaled `return fm` branch.
- [ ] **Step 3: Run `WhiteBalanceFixtureTests` (all rows) and the golden suite.** All fixtures must pass; golden samples within the Task 3 record.
- [ ] **Step 4: Commit** `Select the white point as native does; default D55 when no white tag`.
- [ ] **Step 5: Re-pin only where the change is intended.** Any pixel-hash pin that moves must be checked against native before updating; list old → new in the commit message.

### Task 5: ColorMatrix-only profiles

**Files:**
- Modify: `src/DngSharp.Dng.Sdk/Render/Stage3Renderer.cs`
- Test: `tests/DngSharp.Dng.Sdk.Tests/Render/ColorMatrixOnlyTests.cs`

**Interfaces:**
- Consumes: Task 2, Task 3.
- Produces: the non-forward-matrix branch: `fCameraToPCS = inv(fPCStoCamera)` with `fPCStoCamera = colorMatrix · MapWhiteMatrix(PCS→XY, white)`, scaled by `MaxEntry(fPCStoCamera · PCStoXYZ)`.

- [ ] **Step 1: Failing test** for a ColorMatrix-only fixture against native (record its columns).
- [ ] **Step 2: Implement** the branch; `MapWhiteMatrix` is a Bradford adaptation (port from `dng_color_spec` / `dng_utils`).
- [ ] **Step 3: Run tests; commit** `Port the ColorMatrix-only camera-to-PCS path`.

### Task 6: Full verification and cleanup

- [ ] **Step 1:** `dotnet test tests/DngSharp.Dng.Sdk.Tests` (754 + new), `dotnet test tests/DngSharp.Dng.Sdk.Gpu.Tests` (36 + new). Check `Failed!` lines, not only exit codes.
- [ ] **Step 2:** Compare every golden sample's mean ΔE against the Task 3 record. Write the table into the plan's result section.
- [ ] **Step 3:** Rerun the bright synthetic HDR base against native. The 4.08-code gap from the previous investigation should shrink to the overrange-only residual; if it does not, the overrange investigation is the next plan.
- [ ] **Step 4:** Update `docs/plans/status.json` and `TODO.md`; run `python docs/plans/update-status.py <counts>`.

## Risks and how the plan handles them

- **Real samples regress.** They currently match native, and they carry AsShotNeutral plus consistent profiles. The Task 3 record catches any drift before the pins move.
- **Kelvin-based interpolation used elsewhere** (look tables, HSM via `ResolveHueSatMap`). Task 2 adds the white-point path alongside and only switches the matrix caller; the HSM path keeps Kelvin until a separate step proves it.
- **GPU** uses the matrix from the CPU resolver; no kernel change is needed, but GpuStageEquivalenceTests must pass.

## Open questions for you

1. Should the D55 default replace 6500 K for untagged files? Native says D55; I recommend yes, since the goal is native parity.
2. Keep the Kelvin-based HueSatMap interpolation for now (proposed), or port the white-point version too?

## Results (2026-12-18)

**Native checks, all against dng_validate on the same DNG**

| Fixture | Before (legacy) | Now | Notes |
|---|---|---|---|
| grey ramp, no white tag | 100 vs 98 at col 8 | within ±1 | `WhiteBalanceFixtureTests`, passes |
| grey ramp, AsShotNeutral 1,1,1 | 100 vs 93 at col 8 | within ±1 | passes |
| gradient64 (synthetic) | mean 4.54 codes | mean 0.026, max 1 | re-pinned |
| circle96 (synthetic) | mean 0.54 codes | exact (0.000) | re-pinned |
| bright HDR base (values > 1) | mean 4.08, 1122 values > 3 codes | mean 0.135, 173 values > 3 codes | the earlier "overrange" gap was the white-point gain |

**Golden samples (per sample, mean ΔE; unchanged from before this series)**
05–08 0.013; 09–11 0.000; 14 0.025. 01–03 skipped (large golden); 04 skipped (per-profile map, not read); 12–13 skipped (mean ΔE 1.49, look table and HueSatMap, still open).

**Open**
- CctRobertson is not yet checked against dng_temperature.
- In-memory profiles without a WhitePoint use the Planckian point; native always has a white.
- DCP profiles do not read their own calibration signature.
- Triple-illuminant weights are only checked for file-read profiles.
- Big-endian gradient re-pin (gradient_be) is not measured against native.
- A one-off exit 111 in the parallel golden test; probably the builder race fixed in 3760787, not proven.
