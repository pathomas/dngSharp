# DNGSharp Open Items Implementation Plan

> **For agentic workers:** execute with the `code-and-run` skill, one task per commit. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Close the open DNGSharp (SDK) items found while tracing the compare tool, and the pending items in `TODO.md`.

**Architecture:** Every change is in `src/DngSharp.Dng.Sdk` (plus the GPU project for one test) and follows the native SDK. The compare tool is out of scope: it lives in `H:\git\ProfileCompare` and is not touched by this plan.

**Tech Stack:** .NET 10, xUnit 2, native reference `dng_sdk_1_7_1/dng_sdk/source`, native binary `dng_sdk_1_7_1/dng_sdk/targets/win/release64_x64/dng_validate.exe`.

**Spec:** `TODO.md` (Pending section) and the trace of 2026-12-19, recorded in "Findings" below.

## Findings this plan rests on (measured 2026-12-19, `tests/testdata/IMG_0767-Enhanced-NR.dng`)

- White-balance gains change the managed render (red 1.1 vs 1.0: mean 2.2 codes, 80% of pixels over 2 codes) but not a DNG written by `DngCopier`: the native render of the gain export and of the plain export are identical (0.000 codes), and `AsShotNeutral` is unchanged in both (`0.485, 1, 0.642`). `DngCopier` replaces only the `ProfileTags` list.
- Native `dng_validate -tif` rotates the final image: `dng_validate.cpp:597` calls `finalImage->Rotate (negative->Orientation ())`. The managed CLI writes unrotated pixels plus the Orientation tag, and its comment (`src/DngSharp.Dng.Validate/Program.cs:435`, "pixels stay unrotated") is wrong. Measured: native 4000×6000, managed 6000×4000 for this file (Orientation 8). The 14 bundled samples do not show it, so no golden test caught it.
- The SDK changes the compare tool uses are in no release. The newest tag is `v0.1.8` (2026-11-27).

## Global Constraints

- Target `net10.0`; no new NuGet packages; `DngSharp.Dng.Sdk` stays AOT-safe.
- Ported behaviour comes from `dng_sdk_1_7_1/dng_sdk/source/`. Cite the native file and function on each ported method. Do not reconstruct formulas from memory.
- Each task: failing test first, smallest change, `dotnet test Dng.slnx` green (with `DNG_GOLDEN_LARGE=1 DNG_GOLDEN_REQUIRED=1` when a render changes), `TODO.md` updated, one commit, independent review. Never amend.
- A change to rendered pixels updates pinned hashes in the same commit and says why.
- Do not push, tag or open a PR. Work stays on `feature/color-profile-fidelity`.
- `tests/testdata/` is git-ignored and must not be committed. Tests that need it skip when it is absent.
- Scratch output goes to the session scratchpad.

## Decisions for the user

Not blocking. Each task proceeds on the recommendation.

- **D1. Orientation in the library.** Recommendation: the CLI outputs (`-tif`, `-jpeg`, `-png`, `-webp`) rotate, as native does; `DngRenderer.RenderRgb8` stays unrotated and a new `OrientedImage` helper does the rotation, so existing callers keep their pixels. The alternative is to rotate inside `RenderRgb8`, which changes every caller.
- **D2. Semantic mask memory.** Recommendation: keep the file's 8-bit or 16-bit samples and convert per row when compositing (Task 7). The alternative is on-demand reading, which is more code for the same peak in a render.
- **D3. Release.** A release is yours to start (`/release <version>`). Task 8 only prepares it.

## Review Focus

1. A DNG with `AsShotWhiteXY` and no `AsShotNeutral`: the gain override must still work (only `AnalogBalance` changes). Test in Task 1.
2. A DNG with no `AnalogBalance` tag: the override must add one, not multiply a missing value. Test in Task 1.
3. Orientation values 5–8 swap width and height: every writer must use the rotated size. Test in Task 2.
4. A mirrored orientation (2, 4, 5, 7) must not be treated as a plain rotation. Test in Task 2.
5. A mask smaller than the image by a non-integer factor: the resample must cover the whole Stage 3 area with no unset border. Test in Task 5.

## Execution order

```
Task 1  copier white-balance override (AnalogBalance + AsShotNeutral)
Task 2  orientation parity with native
Task 3  dng-backward-version-wiring
Task 4  mask-crop-alignment-test
Task 5  mask-resample
Task 6  gpu-rgb-tables-origin-test
Task 7  semantic-mask-memory
Task 8  release preparation (stops for the user)
Backlog cct-robertson-low-temp, extra-camera-profiles, synthetic fixtures (not tasked here)
```

Tasks 1–7 are independent of each other, except that Task 5 builds on the fixture from Task 4.

**Reordered 2026-12-19 (after Task 4):** Task 7 runs before Task 5. Native resamples a mask in its own sample
type (8- and 16-bit through the fixed-point path of `dng_resample.cpp`, Float32 through the float path), and the
managed reader converts every mask to Float32 at read time. Keeping the file's sample type first (Task 7) lets
Task 5 port the fixed-point path exactly. New order after Task 4: Task 7, Task 5, Task 6, Task 8.

---

## Task 1: Copier white-balance override

A camera-space gain `g` on the raw values is the same image as the unscaled raw with `AnalogBalance' = AnalogBalance / g` and `AsShotNeutral' = AsShotNeutral / g` (per channel): the colour model is `XYZtoCamera = AB × CC × CM`, so dividing both by `g` relabels the raw values consistently, including the white-point estimate. `AsShotWhiteXY` is device-independent and stays as it is. Changing `AsShotNeutral` alone is not equivalent, because the neutral also selects the interpolated matrices.

**Files:**
- Modify: `src/DngSharp.Dng.Sdk/Writer/DngCopier.cs`
- Modify: `src/DngSharp.Dng.Sdk/Render/ProfileEdits.cs`
- Test: `tests/DngSharp.Dng.Sdk.Tests/Writer/DngCopierTests.cs`
- Test: `tests/DngSharp.Dng.Sdk.Tests/Golden/GoldenCopierGainTests.cs` (new)

**Interfaces:**
- Produces: `DngCopier.Copy(DngStream source, DngContainer container, DngStream dest, DngCameraProfile? replaceProfile = null, DngVector? cameraGains = null)`. `cameraGains` has one value per colour plane; `null` or all ones copies the tags unchanged.
- Produces: `ProfileEdits.CameraGains(int planes)` returning `DngVector` (`RedGain, 1, …, BlueGain` at planes 0 and 2).

- [ ] **Step 1: Failing tests in `DngCopierTests`**
  - `Copy_with_gains_divides_analog_balance_and_neutral`: synthetic DNG with `AnalogBalance = (1, 1, 1)` and `AsShotNeutral = (0.5, 1, 0.6)`, gains `(1.25, 1, 0.8)`; the copy reads back `AnalogBalance = (0.8, 1, 1.25)` and `AsShotNeutral = (0.4, 1, 0.75)` within 1e-6.
  - `Copy_with_gains_adds_analog_balance_when_absent`: no `AnalogBalance` in the source; the copy has `(0.8, 1, 1.25)`.
  - `Copy_with_gains_leaves_as_shot_white_xy`: source has `AsShotWhiteXY` and no `AsShotNeutral`; the copy keeps the xy bytes and has no `AsShotNeutral`.
  - `Copy_with_unit_gains_is_byte_identical_to_copy_without`: gains `(1, 1, 1)` against `null`.
  - `Copy_with_gains_renders_as_the_gained_negative`: `RenderRgb8` of the copy against `RenderRgb8` of `ProfileEdits.ApplyGains` on the source; every code within 1.
- [ ] **Step 2:** Run them; expect compile failure on the `cameraGains` parameter.
- [ ] **Step 3:** Implement. In `BuildIfd` for IFD 0, when gains are set: skip the source `AnalogBalance` and `AsShotNeutral` entries and append rebuilt ones as RATIONAL, in the source byte order, using the rational builder `CameraProfileWriter` uses. Read the source values with `CameraProfileReader.ReadTagBytes`. Reject a gain that is not finite and positive, and a vector whose length is not the plane count, with `ArgumentException`.
- [ ] **Step 4:** Run the copier tests; expect PASS.
- [ ] **Step 5: Native check, `GoldenCopierGainTests.Native_render_of_a_gain_copy_matches_the_managed_gain_render`.** Source: sample 04 (`04_PGTM2_per_profile.dng`, 1000×1000, normal orientation). Write a copy with gains `(1.1, 1, 0.95)`, run `dng_validate -tif`, compare with the managed render of the gained negative by ΔE2000. Thresholds: mean ≤ 1.0, p99 ≤ 3.0 (the golden thresholds). Skips when the native binary or sample is absent, as the other golden tests do. Record the measured numbers in `TODO.md`.
- [ ] **Step 6:** Full suite, commit, review, `TODO.md` Done row `copier-camera-gains`.

## Task 2: Orientation parity with native

**Files:**
- Create: `src/DngSharp.Dng.Sdk/Render/OrientedImage.cs`
- Modify: `src/DngSharp.Dng.Validate/Program.cs` (the `-tif`, `-jpeg`, `-png`, `-webp` paths, and the wrong comment at line 435)
- Test: `tests/DngSharp.Dng.Sdk.Tests/Render/OrientedImageTests.cs` (new)
- Modify: `tests/DngSharp.Dng.Sdk.Tests/TestImages/OrientationTagDngTests.cs`
- Test: `tests/DngSharp.Dng.Sdk.Tests/Golden/GoldenOrientationTests.cs` (new)

**Interfaces:**
- Produces: `OrientedImage.Rotate(ReadOnlySpan<byte> pixels, int width, int height, int planes, DngOrientation orientation)` returning `(byte[] Pixels, int Width, int Height)`. Interleaved samples of any plane count. Port of `dng_image::Rotate` (`dng_image.cpp:1057`) for an interleaved buffer.

- [ ] **Step 1: Failing tests in `OrientedImageTests`.** A 3×2 image with a distinct value per pixel, one `[Theory]` case per TIFF orientation 1–8: assert the output size (2×3 for 5–8) and the full expected pixel order, written out by hand from the TIFF definition of each value. Orientation 1 returns the input unchanged.
- [ ] **Step 2:** Run; expect compile failure.
- [ ] **Step 3:** Implement from `dng_image::Rotate` and `dng_orientation` (`FlipD`, `FlipH`, `FlipV`).
- [ ] **Step 4:** Run; expect PASS.
- [ ] **Step 5: CLI.** Rotate the quantised buffer before each writer and stop writing the Orientation tag on `-tif` (the pixels are now upright, as in native). Update `OrientationTagDngTests`: `All_orientation_values_render_pixel_identical_content` stays for `DngRenderer.RenderRgb8` (unrotated, D1); add `Cli_tif_is_rotated_for_every_orientation_value` asserting the size swap for 5–8 through `DngValidateCliTests`' harness.
- [ ] **Step 6: Native check, `GoldenOrientationTests`.** Generate eight copies of the gradient fixture with Orientation 1–8 (`SyntheticImageGenerator --golden-orientation`, new option), render each with native, and require identical dimensions and mean ΔE ≤ 1.0 against the managed CLI render. Skips without the native binary.
- [ ] **Step 7:** Full suite with goldens, commit, review, `TODO.md` Done row `orientation-parity`.

## Task 3: `dng-backward-version-wiring`

**Correction (2026-12-19, after Step 1):** the premise below is wrong. Native never raises DNGBackwardVersion
for profile or metadata features; it raises DNGVersion for them (`Uses_1_6_Features`, `Uses_1_7_Features`)
and DNGBackwardVersion only for pixel and opcode encoding, which a copy keeps. Done instead: the copier raises
DNGVersion for a replacement profile as native does (`16aee71`). `DngBackwardVersion.Compute` encodes the wrong
mapping and is unused; removing or rewriting it is a decision for the user (public API). Steps 2–3 as written
were not carried out.

**Files:** Modify `src/DngSharp.Dng.Sdk/Writer/DngCopier.cs`, `src/DngSharp.Dng.Sdk/Writer/DngBackwardVersion.cs`; Test `tests/DngSharp.Dng.Sdk.Tests/Writer/DngCopierTests.cs`.

- [ ] **Step 1:** Read how native sets `DNGBackwardVersion` (`dng_image_writer.cpp`, the `dngBackwardVersion` block in `WriteDNGWithMetadata`) and list which inputs the copier can know from the source IFDs and the replacement profile.
- [ ] **Step 2: Failing test** `Copy_with_rgb_tables_sets_backward_version_1_6`: a copy with an RGB-table profile has `DNGBackwardVersion >= 1.6.0.0`; a copy without a replacement keeps the source bytes.
- [ ] **Step 3:** Build `DngBackwardVersionInputs` in the copier (`HasRgbTables` from the replacement profile, `HasSemanticMask` from the SubIFD `NewSubFileType`, the rest from the source tags), call `DngBackwardVersion.Compute`, and write the larger of the result and the source value. If Step 1 shows the copier cannot know an input, leave that input at its source-derived default and say so in the test name and the TODO row.
- [ ] **Step 4:** PASS, full suite, commit, review, TODO.

## Task 4: `mask-crop-alignment-test`

**Files:** Test `tests/DngSharp.Dng.Sdk.Tests/Render/MaskedRgbTablesCropTests.cs` (new); fixture support in `tests/DngSharp.Dng.Sdk.Tests/TestImages/SyntheticDngBuilder.cs`.

- [ ] **Step 1:** Add a builder option for `DefaultCropOrigin` / `DefaultCropSize` with a semantic mask on the uncropped grid.
- [ ] **Step 2: Test** `Cropped_render_with_masks_equals_the_crop_of_the_uncropped_render`: a 64×64 image, crop origin (8, 4), size 40×48, one mask covering the left half. The cropped render must equal the matching window of the uncropped render, code for code.
- [ ] **Step 3:** If it fails, fix the mask offset in `MaskedRgbTablesApplier` against native `ProcessRGBTables` (`dng_render.cpp`). If it passes, the gap was test coverage only; say so in the TODO row.
- [ ] **Step 4:** Full suite, commit, review, TODO.

## Task 5: `mask-resample`

**Files:** Create `src/DngSharp.Dng.Sdk/Pipeline/SemanticMaskResampler.cs`; Modify `src/DngSharp.Dng.Sdk/Render/DngRenderer.cs` (`Prepare`), `src/DngSharp.Dng.Sdk/Render/MaskedRgbTablesApplier.cs`; Test `tests/DngSharp.Dng.Sdk.Tests/Pipeline/SemanticMaskResamplerTests.cs` (new).

**Interfaces:**
- Produces: `SemanticMaskResampler.ResizeToStage3(IReadOnlyList<SemanticMask> masks, DngRect stage3Bounds)` returning `IReadOnlyList<SemanticMask>`. Port of `dng_negative::ResizeSemanticMasksToMatchStage3` (`dng_negative.cpp:7796`), which calls `dng_host::ResampleImage` (bicubic, `dng_resample.cpp`).

- [ ] **Step 1:** Read the native function and `dng_resample.cpp`. Check whether an existing managed resampler in `src` covers the bicubic fixed-point path; reuse it if so, port it if not.
- [ ] **Step 2: Failing tests:** a half-resolution mask is no longer in `SkippedMasks`; a mask already on the grid is returned unchanged (same instance); a 3:2 non-integer ratio covers the whole Stage 3 area; a constant mask stays constant within 1e-4.
- [ ] **Step 3:** Implement and call it from `Prepare` after Stage 3 is built, as native does at `dng_validate.cpp:306`.
- [ ] **Step 4: Native check:** add a half-resolution mask variant of fixture 18 (`--golden-rgbtables`), render with native, and hold the G10 thresholds (mean ΔE ≤ 0.5, max ≤ 2.0).
- [ ] **Step 5:** Full suite with goldens, commit, review, TODO.

## Task 6: `gpu-rgb-tables-origin-test`

**Files:** Test `tests/DngSharp.Dng.Sdk.Gpu.Tests/GpuRenderBackendTests.cs`.

- [ ] **Step 1: Test** `Gpu_matches_cpu_with_masked_rgb_tables_off_origin`: the fixture of `Gpu_matches_cpu_with_masked_rgb_tables` with an ActiveArea that starts at (16, 24); CPU and GPU agree within 2 codes and the tables change more than 10% of the codes.
- [ ] **Step 2:** If it fails, fix the frame offsets in the kernel plan (`MaskedRgbTablesGpuPlan`). If it passes, record that the gap was coverage only.
- [ ] **Step 3:** Full suite, commit, review, TODO.

## Task 7: `semantic-mask-memory`

**Files:** Modify `src/DngSharp.Dng.Sdk/Imaging/SemanticMask.cs`, `src/DngSharp.Dng.Sdk/Pipeline/SemanticMaskReader.cs`, `src/DngSharp.Dng.Sdk/Render/MaskedRgbTablesApplier.cs`, `src/DngSharp.Dng.Sdk.Gpu` plan code that reads mask samples; Test `tests/DngSharp.Dng.Sdk.Tests/Pipeline/SemanticMaskReaderTests.cs`.

- [ ] **Step 1: Failing test** `Eight_bit_mask_is_held_as_eight_bit`: the mask image's pixel type is `UInt8` and its byte size is width × height, not four times that. Same for 16-bit.
- [ ] **Step 2:** Keep the file's sample type in `SemanticMask`; add `SemanticMask.ReadRow(int row, Span<float> destination)` that converts to 0..1 as the reader does today, and use it in the applier and the GPU plan.
- [ ] **Step 3:** The existing mask tests and the RGB-table goldens (fixtures 16–18) must pass unchanged: no pixel may move.
- [ ] **Step 4:** Full suite with goldens, commit, review, TODO. Record the measured managed memory for a 6000×4000 mask before and after.

## Task 8: Release preparation

No code. Stops for the user.

- [ ] **Step 1:** Run the full suite with goldens and report it.
- [ ] **Step 2:** List what a release after `v0.1.8` would contain (`git log v0.1.8..HEAD --oneline`), grouped by area, in `docs/plans/remaining-work.md`.
- [ ] **Step 3:** Stop. Merging the branch, tagging and publishing are the user's actions.

## Backlog (not tasked)

- `cct-robertson-low-temp` and `extra-camera-profiles`: low priority, unchanged.
- Synthetic fixture backlog (12 items in `TODO.md`). `test-embedded-tone-curve` is worth doing first if any is picked: the DCP round-trip test does not cover the tone curve.

## Self-review

- Coverage: every Pending item in `TODO.md` has a task or is in the backlog; the two trace findings have Tasks 1 and 2; the release gap has Task 8.
- Names: `cameraGains`, `ProfileEdits.CameraGains`, `OrientedImage.Rotate`, `SemanticMaskResampler.ResizeToStage3`, `SemanticMask.ReadRow` are used consistently.
- Unverified until its task runs: that the copier can supply every `DngBackwardVersionInputs` field (Task 3 Step 1), and whether an existing managed resampler covers the bicubic path (Task 5 Step 1).
