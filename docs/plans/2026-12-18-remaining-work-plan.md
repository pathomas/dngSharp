# Remaining Work Implementation Plan

> **For agentic workers:** Execute with the `code-and-run` loop used for the earlier plans: failing test first, smallest change, affected tests then `dotnet test Dng.slnx`, one commit per task with the attribution line, an independent reviewer per commit, verified findings fixed in separate commits, then the TODO and status dashboard updated. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Close every open item in `docs/plans/remaining-work.md` that can be closed without a user decision, make the one failing golden pass (sample 03), finish the render gaps (samples 12–13, gain-map and RGB-table GPU parity, masks), finish the RGB-table subsystem (G8–G11), and build the profile compare tool (T1–T4).

**Architecture:** No new architecture. Changes stay in the existing seams: `LensWarpFilter` and `OpcodeList3Applier` for the warp, `Stage3Renderer` and `DngRenderer` for render, `CameraProfileReader`/`CameraProfileWriter` for profile I/O, and a new `tools/ProfileCompare` project for the tool (as in the combined plan, Part 3).

**Tech Stack:** .NET 10, C#, xUnit, ILGPU (Gpu project), SkiaSharp (Preview project), ASP.NET Core minimal API for the tool. Native reference: `dng_sdk_1_7_1/` with `dng_validate.exe` at `dng_sdk/targets/win/release64_x64/`.

**Spec:** `docs/plans/remaining-work.md` (the current to-do report, source of truth for what is open), `docs/plans/2026-12-18-color-profile-combined.md` (tasks F1–F13, G1–G11, T1–T4 and their rules; those rules still apply), and `docs/plans/2026-12-18-camera-white-fix.md` (complete).

## Corrections to the existing notes

These were checked against the repo on 2026-12-18 before writing this plan. The first task fixes the documents.

- **Native SDK is present.** The combined plan's Global Constraints say it is "not on this machine today". It is: `dng_validate.exe` is built. Remove that sentence.
- **Sample 02 is fixed** (`13ee5c1`, ShadowScale). It is not an open item, though `remaining-work.md` §4 still lists it as "top open item".
- **`ShadowScale` is read** (`DngRenderer.cs:243`). The "fixed at 1.0" note in `remaining-work.md` §2 is out of date for ShadowScale. Stage3Gain is still described in a comment; Task 2 verifies it.
- **GPU gain map and RGB tables are declined**, not rendered wrongly. `GpuRenderBackend.CanRender` returns false for both (`GpuRenderBackend.cs:27-28`). The gap is parity, which is a decision (D3 below), not a bug.
- **`TODO.md` is stale** (last updated 2026-08-15). It lists items as Pending that are done: `acr3-default-tone-curve`, `profile-look-table`, `profile-huesat-map-encoding`, `profile-baseline-exposure-offset`, `profile-default-black-render`, `profile-hdr-table-brackets`, `profile-rgb-tables`, `profile-gain-table-map`, `dcp-profile-reader`, `dcp-profile-writer`, `dng-embed-modified-profile`, `golden-artifacts-missing`, `golden-rendered-diff`, `color-diff-metrics`.
- **Big-endian float RGB-table byte order is decided** (`a983949`): float samples are little-endian, as native reads them. It is not an open decision.
- **`status.json` head and counts are stale** (head `2a59a07`, SDK 856 / GPU 36). Refresh them in Task 1.

## Global Constraints

- Target `net10.0`; no new NuGet packages; `DngSharp.Dng.Sdk` stays AOT-safe (no reflection, no dynamic code).
- Ported behaviour is taken from `dng_sdk_1_7_1/dng_sdk/source/`. Cite the native file and function in a comment on each ported method. Do not reconstruct tables or formulas from memory.
- Every task ends with `dotnet test Dng.slnx` green (or the golden status it states), the matching TODO entry moved to Done, and one commit. Commits use the attribution line the session specifies. Never amend; add new commits.
- Any change to rendered pixels updates pinned hashes in the same commit and says why in the message.
- Golden tests need local golden artifacts and the native binary. They skip when absent. Run them with `DNG_GOLDEN_LARGE=1` for samples 01–03 and with `DNG_GOLDEN_REQUIRED=1` when a result must be reported, not skipped.
- Scratch output goes to the session scratchpad, never the repo.
- Do not commit to `main`. Do not push. Work stays on `feature/color-profile-fidelity`.
- Report measured numbers from native comparisons, not expectations.

## Decisions for the user

These are not blocking. Each task below proceeds on the recommendation, and the decision is recorded when the user answers.

- **D1. How CI runs the golden tests.** Goldens are local artifacts (not committed, not in CI). `GoldenRenderedDiffTests` reports a missing golden as skipped only when `DNG_GOLDEN_REQUIRED` is unset, and `remaining-work.md` §2 says a missing golden still reports Passed. Recommendation: keep the local-artifact policy, make the missing-golden case report as Skipped, and leave CI unchanged. Task 1 records the choice.
**Answers (2026-12-18):** D1 as recommended (listed-only discovery, done in Task 1). Trace build approved (VS 2026). D2: skip sample 03 with its measured reason. D3: implement gain map and RGB tables on GPU (Task 11 is in scope). D4: add the CCT low-temperature port as a low-priority TODO; do not port now.

- **D2. Sample 03 if the trace does not settle the rule** (Task 3). Recommendation: keep the 3.0 threshold; if no port is valid after the trace, record sample 03 in `tests/golden/SKIP.md` with the measured reason. Changing the threshold is the user's call.
- **D3. GPU parity for gain map and RGB tables.** Recommendation: keep declining them on GPU (current behaviour) and document it. Extending the GPU kernel is a separate, larger task.
- **D4. CctRobertson low-temperature extension.** Native has it off by default. Recommendation: do not port; document that the extended path is not ported.

## Execution order

```
Task 1  housekeeping and dashboard
Task 2  out-of-gamut and bright-band re-measure  (independent of 3, runs first: cheap)
Task 3  sample 03 warp tile edge  (blocked on a native trace; see Task 3 Step 1)
Task 4  samples 12-13 look table and HueSatMap
Task 5  sample 04 ExtraCameraProfiles decision
Task 6  white-point remainders (DCP signature write-back; CctRobertson note)
Task 7  G8 semantic masks
Task 8  G9 masked compositing
Task 9  G10 native check on synthetic RGB-table fixtures
Task 10 G11 write both tags
Task 11 GPU gain map and RGB tables  (only if D3 says extend)
Task 12 T1 viewer, C# only
Task 13 T2 reference image and auto-fit
Task 14 T3 native renderer in the tool
Task 15 T4 profile in and out
```

Tasks 2 and 3 are independent. If Task 3 is blocked, carry on with Task 4 and record the block in `remaining-work.md`.

**Reordered 2026-12-18 (after Tasks 1–6 were done):** housekeeping first (close `golden-stage-diff`, closed, see TODO Done). Then the RGB tables (Tasks 7–10), then GPU gain map and RGB tables (Task 11), then the compare tool T1–T2 (Tasks 12–13), then T4 (profile in and out, the smaller piece), then T3 (native renderer in the tool, Task 14), then the CCT low-temperature port (low priority), then `ExtraCameraProfiles` (low priority, in TODO).
---

## Task 1: Housekeeping and the dashboard

**Files:** Modify `TODO.md`, `docs/plans/status.json` (via `python docs/plans/update-status.py`), `docs/plans/remaining-work.md`, `docs/plans/2026-12-18-color-profile-combined.md` (Global Constraints line only); Test `tests/DngSharp.Dng.Sdk.Tests/Golden/GoldenRenderedDiffTests.cs`

- [ ] **Step 1: Baseline.** Run `dotnet test Dng.slnx` and `DNG_GOLDEN_LARGE=1 DNG_GOLDEN_REQUIRED=1 dotnet test Dng.slnx`. Record pass/fail counts and the sample 03 p99 in the scratchpad.
- [ ] **Step 2: Failing test for D1.** In `GoldenRenderedDiffTests`, assert that a missing golden with `DNG_GOLDEN_REQUIRED` unset is reported as skipped, not passed. Run it; expect FAIL if it currently reports Passed.
- [ ] **Step 3: Implement** the reporting change for D1 and rerun. Expect PASS.
- [ ] **Step 4: Fix `TODO.md`.** Move every item listed in "Corrections" above to Done with its commit. Replace the header date and the "See" lines. The four "Gaps in the remaining-work plan" items at the top of Pending stay open here; their work is in Task 3 (the row and edge rules, and the trace approval) and Steps 4a–4b below.
- [ ] **Step 4a: Gradient flake.** Give `GradientDngTests` unique temp file names per run (`gradient-dng-fixed-filenames`). Commit separately.
- [ ] **Step 4b: Exit 111.** Reproduce `GoldenParallelPipelineTests` under repeated runs (`golden-parallel-exit-111`); confirm the shared patch-list fix in `3760787` or fix it. Commit separately.
- [ ] **Step 5: Fix the corrections** in `remaining-work.md` and the combined plan's Global Constraints.
- [ ] **Step 6: Refresh `status.json`** with the head, the baseline counts from Step 1, and the open list.
- [ ] **Step 7: Verify** `dotnet test Dng.slnx` green. Commit `Refresh TODO and status; report missing goldens as skipped`.
- [ ] **Step 8: Review** the commit with a fresh reviewer, fix verified findings in separate commits.

**Done when:** TODO.md, status.json and remaining-work.md agree with each other and with `git log`.

## Task 2: Out-of-gamut and bright-band re-measure

The `13ee5c1` commit added native's camera clip and ProPhoto pin. `remaining-work.md` §2 reports the synthetic bright band (mean 3.2 codes) before that commit. It has not been re-measured since.

**Files:** Test `tests/DngSharp.Dng.Sdk.Tests/Render/OutOfGamutNativeTests.cs` (new, skips without native)

- [ ] **Step 1: Measure.** Re-run the synthetic saturated-red DNG (the generator used in `remaining-work.md` §2) through native `dng_validate -tif` and through `DngRenderer.RenderRgb8`. Record mean and p99 ΔE over the bright band (x = 63, y = 55 region).
- [ ] **Step 2: Failing test.** Pin the measured value as a golden-style assertion: mean ΔE ≤ the measured value after the fix (start with the measured value plus 0.1 as the threshold, so the test fails only if it gets worse).
- [ ] **Step 3: Decide.** If the band now matches (mean ΔE < 1.0), record it as resolved, add the test as a regression guard, and move on. If not, diff the clip stage by stage (`dng_validate -2`/`-3` and our stages), find the first stage that differs, and fix it in a new commit.
- [ ] **Step 4: Verify** and commit the test (and the fix, if any) separately. Review.

**Done when:** the synthetic bright band has a native measurement in the report and a regression test, with no unexplained difference above 1.0 mean ΔE.

## Task 3: Sample 03 warp tile edge

Sample 03 is the only failing golden (p99 3.005 against 3.0; mean 0.527; max 47.9). `remaining-work.md` §"Sample 03 green: the copy is native's warp tile edge" records the mechanism and two failed ports. The port is blocked on the exact per-pixel rule.

**Files:** Modify `src/DngSharp.Dng.Sdk/Imaging/Opcodes/LensWarpFilter.cs`, `src/DngSharp.Dng.Sdk/Pipeline/OpcodeList3Applier.cs`; Test `tests/DngSharp.Dng.Sdk.Tests/Imaging/Opcodes/LensWarpTileEdgeTests.cs` (new; the earlier file was deleted and must be recreated)

- [ ] **Step 1: Trace native.** Build a traced `dng_validate` (or a small harness linking `dng_sdk_1_7_1/dng_sdk/source`) with MSVC from VS 2026, the toolchain already approved for libjxl. Add prints to `dng_filter_warp::ProcessArea` (`dng_lens_correction.cpp`, around line 1476) for the tile containing (5059, 2) and (5058, 255) in ActiveArea coordinates: print `srcArea`, `sInt`, `sFct`, tile origin and tile size. Write the output to the scratchpad. Keep the trace out of the native source tree that is tracked. If the build needs anything beyond VS 2026 (an install, a new SDK), stop and ask before continuing.
- [ ] **Step 2: Derive the rule from the trace**, not from the earlier hypotheses. Write the rule in the report as a formula with the traced numbers next to it.
- [ ] **Step 3: Failing test.** `LensWarpTileEdgeTests` pins the traced values (source column and weights at (5059, 2) and (5058, 255)) and the copy at residue 252. Run: expect FAIL for the expected reason.
- [ ] **Step 4: Implement** the rule in `LensWarpFilter` with tile geometry taken from the requested area, as native does. Keep the existing warp tests green.
- [ ] **Step 5: Verify.** Run `GoldenBayerDiffTests` (stage 3, ActiveArea frame): green mismatches at residue 252 and at rows with y % 256 = 255 must go to zero, or the remaining count must be explained in the report. Then `GoldenRenderedDiffTests` for sample 03: p99 ≤ 3.0 and mean ≤ 1.0. Record the numbers.
- [ ] **Step 6: If the port does not validate** (the trace does not settle the rule, or p99 gets worse), revert the port, keep the report, and apply decision D2: record sample 03 in `tests/golden/SKIP.md` with the measured reason. Do not change the threshold.
- [ ] **Step 7:** Commit the trace-derived test first (it can fail), then the port, then the pin changes. Update `remaining-work.md`. Review.

**Done when:** sample 03 passes its golden thresholds, or it is skipped with a measured reason under D2.

## Task 4: Samples 12–13 (look table and HueSatMap)

Mean ΔE 1.49 against the 1.0 threshold. Both samples are skipped in the golden tests. Look table 36×8×16, HueSatMap 90×30. F5 and F6 implemented the features; the remaining error is unexplained.

**Files:** Modify `Render/Stage3Renderer.cs` or `Render/HueSatMap.cs` (depending on the cause); Test `tests/DngSharp.Dng.Sdk.Tests/Golden/GoldenRenderedDiffTests.cs`, `Render/HueSatMapTests.cs`

- [ ] **Step 1: Isolate.** Render samples 12 and 13 with the look table disabled, then with the HueSatMap disabled (in the scratchpad, not the repo). Compare each variant with native `rendered.tif`. The variant with the smaller mean ΔE shows which table is responsible.
- [ ] **Step 2: Stage by stage.** Check stage 3 (`dng_validate -3`) first. If stage 3 already differs, the cause is upstream of the tables and this task changes scope. Record that and stop.
- [ ] **Step 3: Failing test** for the isolated cause: a hand-computed table lookup at a point where the current output differs from native's (take the native value from the stage-3 TIFF).
- [ ] **Step 4: Implement** the fix. Check hue wrap and the ValDivisions edge handling against `dng_reference.cpp` (`RefBaselineHueSatMap`, `RefBaselineLookTable`).
- [ ] **Step 5: Verify.** Remove 12 and 13 from `SKIP.md` only if both pass (mean ΔE ≤ 1.0, p99 ≤ 3.0). Otherwise keep them skipped with the measured reason. Pin changes in the same commit.
- [ ] **Step 6:** Commit, review, update `TODO.md` and `remaining-work.md`.

**Done when:** samples 12 and 13 pass, or each remains skipped with a measured, specific reason.

## Task 5: Sample 04 (ExtraCameraProfiles)

Sample 04 uses a per-profile gain map in `ExtraCameraProfiles` (0xC6F5), which is not read.

**Files:** Modify `tests/golden/SKIP.md`, `TODO.md`; Test `tests/DngSharp.Dng.Sdk.Tests/Golden/GoldenGainTableMapTests.cs`

- [ ] **Step 1:** Run `dng_validate -v` on sample 04 and record which profile and which map native renders with (the G4 Step 3 check).
- [ ] **Step 2:** If it uses the IFD 0 map, the sample must pass like 05–08: write a failing test and fix. If it uses an `ExtraCameraProfiles` map, add an `extra-camera-profiles` item to `TODO.md` with the native line that shows it, and keep 04 skipped with the reason "per-profile map in ExtraCameraProfiles — not read".
- [ ] **Step 3:** Commit, review.

**Done when:** sample 04 either passes or has a TODO item with the native evidence.

## Task 6: White-point remainders

- [ ] **Step 1: DCP signature write-back.** `DcpProfileWriter` cannot write the calibration signature back: `DngCameraProfile` keeps only the MD5. Failing test: write a `.dcp` whose signature was read from a file; re-read; the signature equals the original string. Fix by storing the signature string on the profile (read path already reads it, `7ea3981`). Commit, review.
- [ ] **Step 2: CctRobertson low-temperature path (D4).** Document in the code and `remaining-work.md` that the extended path is not ported because native has it off by default. No code change. Commit with the doc change.

**Done when:** the DCP round-trip test passes and both items are closed in the report.

## Task 7: G8 semantic masks

Per combined plan Task G8, with its interfaces (`SemanticMask`, `SemanticMaskReader`, `PreparedNegative.SemanticMasks`).

**Files:** Create `src/DngSharp.Dng.Sdk/Imaging/SemanticMask.cs`, `src/DngSharp.Dng.Sdk/Pipeline/SemanticMaskReader.cs`; Modify `Render/DngRenderer.cs`; Test `tests/DngSharp.Dng.Sdk.Tests/Pipeline/SemanticMaskReaderTests.cs`

- [ ] **Step 1: Failing tests** as in combined plan G8 Step 1 (two half-resolution masks "sky" and "person", values 0 / 0.5 / 1, empty list when none, skip without SemanticName, `MaxSemanticMasks` exceeded throws).
- [ ] **Step 2:** Run, expect FAIL. **Step 3:** Port the mask preparation rules from `dng_render.cpp` (`dng_render_task::ProcessArea`, lines 1594–1780) and parsing from `dng_negative.cpp`. Extend `SyntheticDngBuilder` with optional mask SubIFDs.
- [ ] **Step 4:** PASS, full suite, commit, review.

**Done when:** masks are read, tested, and resampling to the render area is deferred to Task 8 as the plan says.

## Task 8: G9 masked compositing

Per combined plan G9.

**Files:** Modify `Render/MaskedRgbTablesApplier.cs`, `Render/DngRenderer.cs`; Test `tests/DngSharp.Dng.Sdk.Tests/Render/MaskedRgbTablesApplierTests.cs`

- [ ] **Step 1:** Write the eight failing tests from combined plan G9 (weighted sum with a single mask, no background, overlapping masks, sequential order, background index, unmatched name, half-resolution resample, crop alignment), constant-colour tables so expected values are exact.
- [ ] **Step 2–4:** FAIL → implement from `dng_big_table.cpp:4439` (pairing), `dng_render.cpp:1216` (`ProcessRGBTables`) and `dng_reference.cpp:4052` (`RefMaskedRGBTables32`) → PASS → full suite → commit → review.

**Done when:** all eight tests pass and the weighted-sum normalisation matches `RefMaskedRGBTables32`.

## Task 9: G10 native check on synthetic RGB-table fixtures

Per combined plan G10. Fixtures `16_`, `17_`, `18_` under `tests/golden/`, generated by `SyntheticImageGenerator --golden-rgbtables`.

**Files:** Modify `tools/SyntheticImageGenerator/Program.cs`, `tests/golden/README.md`, `tests/golden/capture.ps1`; Test `tests/DngSharp.Dng.Sdk.Tests/Golden/GoldenRgbTablesDiffTests.cs`

- [ ] **Step 1–2:** Add `--golden-rgbtables`, extend `capture.ps1`.
- [ ] **Step 3:** Run native on each fixture. If native rejects one, the generator is wrong: fix it until `dng_validate -v` prints the tables. Record what native printed.
- [ ] **Step 4:** Run `GoldenRgbTablesDiffTests` (mean ΔE ≤ 0.5, max ≤ 2.0). Fix any port mismatch stage by stage.
- [ ] **Step 5:** Commit generator, script, test and README (not the generated files). Review.

**Done when:** the three fixtures render in native and the port matches within the stated thresholds, or each mismatch is measured and fixed.

## Task 10: G11 write both tags

Per combined plan G11. `ProfileGainTableMap2` (0xCD40) when the source is not `RawIfdLegacy`; `RGBTables` (0xCD3F) when set. `DngBackwardVersion` requires 1.6.0.0 for RGB tables.

**Files:** Modify `Imaging/Profile/CameraProfileWriter.cs`, `Writer/DngBackwardVersion.cs`, `Writer/DngCopier.cs`; Test `tests/DngSharp.Dng.Sdk.Tests/Imaging/DcpProfileWriterTests.cs`, `Writer/DngCopierTests.cs`, `Writer/DngBackwardVersionTests.cs`

- [ ] **Step 1–2:** Failing tests from combined plan G11 Step 1 (both byte orders, all gain data types, copy of sample 05 byte-identical render if present, backward version). FAIL.
- [ ] **Step 3–4:** Implement → PASS → full suite → commit → review. Move G11 and the two write items to Done.

**Done when:** `.dcp` and DNG round-trip both tags, and the copy of sample 05 renders byte-identical to the original.

## Task 11: GPU gain map and RGB tables (only if D3 says extend)

D3 answer: implement. This task is in scope.

**Files:** Modify `src/DngSharp.Dng.Sdk.Gpu/GpuRenderBackend.cs` and the ILGPU kernel; Test `tests/DngSharp.Dng.Sdk.Gpu.Tests/RenderBackendTests.cs`

- [ ] **Step 1:** Failing test: a gradient fixture with a gain map: CPU and GPU agree within 1 code value per sample. Same for an RGB table.
- [ ] **Step 2–4:** FAIL → implement → PASS → full suite → commit → review. `CanRender` then returns true for these cases.

## Tasks 12–15: Profile compare tool (T1–T4)

Per the combined plan, Part 3. These tasks depend only on the SDK tasks already done (F1–F3 for the tool phase 0, F8–F10 for in/out) and do not wait on Tasks 2–11 except where a render feature is shown. Each task follows the same loop: failing test where there is behaviour, implement, `dotnet test Dng.slnx`, commit, review.

- **Task 12 (T1):** scaffold `tools/ProfileCompare` (add to `Dng.slnx`), session open, prepared-image cache, `GET /render/csharp/original`, two linked panes, profile edit model with the empty-edit-list identity test, preview-scale rendering while dragging. Done when a slider change updates the modified pane within about 200 ms on a 24 MP DNG at preview scale (measured).
- **Task 13 (T2):** reference image load, scale and offset alignment, patches, dE statistics, auto-fit. Done when the synthetic perturbed-profile test brings mean dE below 1.
- **Task 14 (T3):** native renderer in the tool (path setting, cached `dng_validate -tif` on the original, temp DNG with the edited profile for the modified pane). The tool works without native and hides the native row. Done when all four panes show and the stats table is populated.
- **Task 15 (T4):** load and save `.dcp`, JSON edits, DNG with embedded profile; round-trip test: write → read → render identical. Done when the round-trip test passes.

## Done criteria for the whole plan

- `dotnet test Dng.slnx` green, with `DNG_GOLDEN_LARGE=1 DNG_GOLDEN_REQUIRED=1` run and reported. Each sample either passes its golden thresholds or is in `tests/golden/SKIP.md` with a measured reason.
- `TODO.md`, `status.json` and `remaining-work.md` agree with `git log`.
- Every decision (D1–D4) is recorded with the user's answer.
- Nothing pushed, nothing merged to `main`.

## Self-review

- Spec coverage: every open item in `remaining-work.md` §1–§5 and every unchecked G/T item in the combined plan has a task or a decision. The items closed in earlier commits are listed in "Corrections" so they are not planned again.
- Type consistency: `SemanticMask`, `SemanticMaskReader`, `MaskedRgbTablesApplier`, `LensWarpFilter`, `CanRender` names match the code paths cited above.
- Scope: this plan does not change the golden thresholds (D2 and D1 keep the user's decision).
