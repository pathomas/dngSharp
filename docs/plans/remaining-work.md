# Remaining work (re-evaluated 2026-12-18)

Source of truth: the commits on `feature/color-profile-fidelity`, the plans in this folder, and `status.json`. Earlier notes on the dashboard were stale; this report replaces them.

**Updated 2026-12-18 (plan Task 1).** Corrections: the native SDK is present (`dng_validate.exe` is built); sample 02 is fixed (`13ee5c1`, see §5), so it is not the top open item; ShadowScale is read; the GPU backend declines gain maps and RGB tables (`CanRender`). The golden discovery change means a missing golden is no longer listed, rather than reported Passed; `DNG_GOLDEN_REQUIRED=1` lists and fails it. The open work is planned in `docs/plans/2026-12-18-remaining-work-plan.md`.

## 1. Camera white-point plan: complete, with carried items (status 2026-12-18, later)

Done since the first report:
- **CctRobertson vs native dng_temperature**: matches native exactly on 51 temperature/tint inputs (1000–20000 K) and 15 chromaticities (`6001afa`, `048ed59`). Oracle in `tools/cct-oracle`. The low-temperature extension is not ported; it is off by default in native.
- **DCP calibration signature**: `DcpProfileReader` now reads the profile's own signature (`7ea3981`). Writer still cannot write it back (the profile keeps only the MD5).
- **Triple-illuminant weights**: checked against native on a three-illuminant DNG. In-gamut columns agree to 0.01 codes, which would not hold if the blended matrix were wrong. The bright columns differ (see section 2, out-of-gamut).
- **In-memory profiles without WhitePoint**: decided, not changed. A bare Kelvin has no standard chromaticity in native either; file-read profiles always get the standard white. The Planckian fallback stays for in-memory profiles only.

Still open from this section:
- gradient_be (big-endian synthetic): **measured**, mean 0.017, max 1 against native, the same as its little-endian twin (see the byte-order commit).


W1–W6 are done. Native checks pass for the two white-balance fixtures and the bright HDR base; golden samples are unchanged. These items are open:

| Item | Why it matters | Size |
|---|---|---|
| Check `CctRobertson` against native `dng_temperature` | The dual-illuminant blend and the triple weights both depend on it. Not checked, so the dual blend is unverified beyond invariant tests. | small |
| In-memory profiles without `WhitePoint` use the Planckian point | Native always has a white point. Affects only profiles built in memory, not files. | small |
| DCP profiles do not read their own calibration signature | `DcpProfileReader` leaves the signature empty, so a DCP is always treated as matching. Native compares the DCP's own tag. | small |
| Triple-illuminant weights only tested through file-read profiles | Invariant tests cover the triple blend; no native check. | small |
| Big-endian gradient re-pin not measured against native | `gradient_be` was re-pinned without a native comparison. | small |
| Process: W2 review fixes and W5 share commit `42ee90a` | Done; noted for the record. | none |

## 2. Combined colour-profile plan

**New finding (out-of-gamut, all paths):** on a synthetic DNG with saturated red, native keeps green at 140 where we clip to 0 (x = 63, y = 55, bright band mean 3.2 codes). The same happens with a single illuminant, so it is not the triple blend. Needs a native check of the ProPhoto-to-output clip before the output matrix.


**Done and reviewed:** F1–F11 (each reviewed and fixed), G1–G7.

**Reviewed, findings open:**
- F12 (back-end interface, GPU) and F13 (native render diff): reviewed in the `a84bc5a` review. Findings were fixed in `c66e0d4` except the items below.
- G5 finding (big-endian float RGB-table samples): **resolved in `a983949`**. Float samples are little-endian in every file, as native reads them (dng_big_table.cpp:4120-4128). Native and ours agree (mean 0.013, max 1) on a big-endian float table. A deliberate deviation from the file's byte order.
- F13 golden test: a missing golden still reports **Passed** by default. `DNG_GOLDEN_REQUIRED=1` makes it fail, but nothing sets that in CI. Needs a decision on how CI should run it.

**Not started:**
- **G8** semantic masks: no sample has them; needs a synthetic DNG with mask sub-IFDs and a reader.
- **G9** masked compositing: depends on G8.
- **G10** native check of RGB tables on synthetic fixtures: depends on G8 and needs native renders of those fixtures.
- **G11** write both tags: `MaskedRgbTables.ToBytes` is not written.
- **T1–T4** profile compare tool (viewer, reference matching, native renderer in the tool, profile in and out). Phase 0 items were covered by F1–F3.

**Known gaps in the render:**
- GPU kernel does not apply the gain map or RGB tables; the backend declines those renders, so they fall back to CPU.
- Samples 12–13 (mean ΔE 1.49): look table (36×8×16) and HueSatMap (90×30). Not diagnosed. Both are still skipped in the golden tests.
- Sample 04 skipped: per-profile gain map in ExtraCameraProfiles, not read.
- ShadowScale and Stage3Gain are fixed at 1.0.

## 3. Housekeeping

- `TODO.md` has not been updated for the completed items.
- `GradientDngTests` writes fixed file names; a known flake source.
- `GoldenParallelPipelineTests` exit 111 (one occurrence): probably the shared patch-list race fixed in `3760787`. Not proven; keep watching.
- `status.json` open list has been corrected to match this report.

## Recommended order

1. Close the small white-point items (CctRobertson check first, since it affects the blend).
2. Decide the two open policy questions: the big-endian RGB-table byte order, and how CI runs the golden tests.
3. Samples 12–13 (look table and HueSatMap), since they are the largest measured gap in the golden set.
4. G8 → G9 → G10 → G11, then the GPU gap for gain map and RGB tables.
5. T1–T4 last; they depend on the render being settled.

## 4. Full-suite run with golden tests forced on (2026-12-18)

Run with `DNG_GOLDEN_LARGE=1 DNG_GOLDEN_REQUIRED=1` after building libjxl with VS 2026 (`d9db21b`):

- **SDK: 848 passed, 2 failed.** GPU: 36 passed.
- **Sample 02 (JPEG-XL linear float):** size fixed in `085a26f` (4667 x 7000 now matches native). Colour fails: mean dE 9.5, p99 19.8. The top rows clip out-of-gamut values to 0 where native does not (ours R 1.4 vs native 33 in rows 0-1000; a third of values clipped). This is the same out-of-gamut family as the synthetic bright-band finding. **Top open item.**
- **Sample 03 (JPEG-XL Bayer):** mean dE 0.527, p99 3.005 against a threshold of 3.0, max 47.9. Marginal miss, not yet investigated.
- The mask on sample 02 is opaque everywhere (alpha about 1), so it is not the cause.

## 5. Out-of-gamut and shadows (2026-12-18, later)

Corrections and results from the native trace:

- **Sample 02 was not out-of-gamut.** Its top-band error came from the shadow-ramp black point. The file sets ShadowScale 0.1; we hard-coded 1.0, which crushed the shadows ten times too hard. Fixed in `13ee5c1`. Sample 02 now passes its golden thresholds.
- **Native's camera clip and ProPhoto pin** (RefBaselineABCtoRGB: clip each camera channel to the camera white, convert, pin ProPhoto to [0, 1]) were missing on both CPU and GPU. Added in `13ee5c1`. Measured effect: the synthetic gradient improves (mean |diff| 0.026 -> 0.021); sample 02 barely moves.
- **Sample 03 (Bayer)** is the remaining golden failure (p99 3.005 vs 3.0). Its worst pixels are dark (stage-3 values 0.01 to 0.13) with large hue differences (for example, native green 135 where we have 66). The golden for the stage-3 image is not present, so `GoldenBayerDiffTests` skips silently. A native stage-3 reference is being generated to check whether the demosaic differs.

### Sample 03 (Bayer): diagnosis so far

- **The Bayer stage-3 test is not a skip.** `GoldenBayerDiffTests` runs with the native `stage3.tif` (generated with `dng_validate -3`, 9600 x 6376, ActiveArea frame) and passes. The render output is the DefaultCrop (9504 x 6336 at origin 32, 20), so the render pixels and the stage-3 pixels differ by that offset. The earlier note that it skipped silently was wrong.
- **Alignment is correct**: a zero offset gives the best match (mean dE 0.59 in a test patch; any shift is worse).
- **The error is in green, in stage 3.** At aligned coordinates, red and blue agree to within 0.0005; green differs by up to a factor of two (native 0.0795, ours 0.0368; opposite signs at other pixels).
- **Sparse and localised**: about 0.05% of green samples differ by more than 0.01 (27,890 of 60M). They are not at tile edges and not in the image edge rows or columns, and they cluster in certain row and column bands.
- **Not yet isolated.** Candidates: the WarpRectilinear opcode (OpcodeList3, 184 opcodes, applied after demosaic and resampling each pixel), or a value-dependent step in the green demosaic. Native's bilinear kernel is a fixed kernel with no edge decisions, so the demosaic formula alone should not produce sparse outliers; the warp is the more likely cause.
- **Next**: compare our stage-3 image with and without OpcodeList3 at the 27,890 failing green samples, then check the warp's green sampling against native.

### Sample 03: OpcodeList3 ruled out

Stage 3 rendered with and without OpcodeList3, compared to native stage 3 in the ActiveArea frame (9600 x 6376):

- Green samples above 0.01 difference: **36,436 with** the opcode, **39,567 without**.
- Removing the opcode fixes only 3 samples and breaks 3,134 more. The warp is needed, and the green errors are not caused by it.
- Mean green difference: 0.000027 with, 0.000028 without.

Remaining candidates: the green interpolation in the demosaic, or the stage-2 linearization with per-channel black levels (BlackLevelRepeatDim 2x2). Next step: check the stage-2 values at the failing green sites against native.

### Sample 03: stage 2 and the warp checked

- **Stage 2 (linearized mosaic) matches native exactly**: 0 of 61.2M samples differ by more than one 16-bit code (the largest difference is 0.5 code, which is rounding). Linearization, black levels and CFA layout are right.
- **The warp does not touch green.** Native's WarpRectilinear has identity coefficients for plane 1 (green) and distortion only on red and blue. So native's green is the pure demosaic output.
- **Our demosaic green is a plain bilinear average** (the four orthogonal greens for a red or blue site). At the worst site, (4806, 699), that gives 0.0680 from native's raw neighbourhood; native's green is 0.0895, and our green is the raw centre sample (0.1345). Neither matches, so native's green kernel is not a plain 4-neighbour average at these sites.
- **Next step**: port native's dng_bilinear_kernel weights (dng_mosaic_info.cpp: LinearWeight1 and the pattern tables) and compare the green weights for this site's phase.

### gradient_be measured

Big-endian 40 x 24 gradient, against `dng_validate -tif`: mean |diff| 0.017, max 1. Its little-endian twin gives the same result, and the two byte orders produce identical output in both renderers.

### Sample 03: green sites, demosaic and warp (follow-up)

Corrects the previous note. Native's green is warped too, so "green is unwarped" was wrong.

- **Native keeps the raw sample at 99.54% of green sites** (30,464,144 of 30,604,800). Our demosaic keeps it at every green site. So the difference is native changing green at about 0.39% of green sites (118,396).
- **The changed sites do not form a fixed blend** with the diagonal green neighbours. The ratio (native - raw) / (diagonal average - raw) has p10 -0.09, median 0.81, p90 1.94. A sub-pixel displacement would give a stable ratio, so this is not a simple displacement.
- **They are not at the file's tile edges** (tiles 1280 x 1440). Along the top rows they recur every ~506 columns, which matches no tile size in the file.
- **Likely location**: the WarpRectilinear resample, applied to green with its identity coefficients but still resampled (possibly with a sub-pixel centre offset). Not confirmed.
- **Next experiment**: evaluate our warp on the green plane with a resample at zero displacement, and check whether that reproduces native's changed values at the 118,396 sites.

### Sample 03 green: warp ruled out; native copies a neighbour at some sites (2026-12-18)

- **The warp is an exact identity for green.** Native's WarpRectilinear coefficients for plane 1 are kr0 = 1 and all other terms 0 (plane 0 has kr0 = 0.9997854, plane 2 has 0.9998828). Our warp at zero displacement leaves green unchanged at every site, so it cannot produce native's 118,396 changed green sites.
- **A fit of native's changed green to our demosaiced 5x5 neighbourhood is ill-conditioned** (coefficients up to +-4.7) and tells us nothing.
- **34% of the changed green sites equal a raw sample within 2e-4 somewhere in their 5x5 neighbourhood** (chance would be a few per cent). The most common offset is (-1, -1), then (0, -2), (1, -1), (-2, -2). This points to native using a single neighbour's value for green at these sites, a degenerate bilinear kernel, rather than an average.
- **Native's bilinear kernel** (dng_mosaic_info.cpp) gives a green site weight 1 on itself, so a site becomes a neighbour copy only if the kernel is built with the wrong phase or an empty map at that site. Not yet confirmed.
- **Next**: instrument native's bilinear kernel (dng_bilinear_pattern::Calculate and the kernel application) for one changed site, such as (4806, 699), to see which entries it uses. That needs a debug build of the SDK.

**Superseded (see the next section):** the bilinear-kernel hypothesis is not the cause. The row profiles below show the changed values come from the warp's tile-edge clamp.

### Sample 03 green: the copy is native's warp tile edge (2026-12-18, latest)

- **Native copies the left neighbour at some tile edges.** At (5059, 2), (5565, 2) and (4806, 699), native's stage-3 green equals our demosaiced green at x-1, exactly. Across the image, 51.6% of the 118,661 changed green sites (our demosaic vs native) equal our demosaic at x-1. Nearly all of the changed sites in the largest group sit at column residue 252 mod 253.
- **The 253 period is the tile width.** Native's area task splits the 9600-column active area into ceil(9600/256) = 38 tiles, each ceil(9600/38) = 253 wide. The tile's last column (residue 252) is the one that copies. Column 9597, the last tile's clamp at the image edge, gives the residue-236 group (about 3,100 sites).
- **The mechanism is in `dng_filter_warp::ProcessArea`** (dng_lens_correction.cpp, around line 1476). The source column is clamped to `hMax = srcArea.r - wCount - 1`. `srcArea` comes from `SrcArea` (the mapped tile boundary, padded by the radius of 2, +1, clipped to the source bounds). For an identity plane, the last column of a tile has `srcArea.r = x + 3`, so the sample clamps to x-1. `fWeights.Offset()` is 1 - radius = -1, which is consistent.
- **The probe that shows it works**: copying the left neighbour at those columns, hard-coded, in our render lowers sample 03's p99 from 3.005 to 2.995 (mean unchanged at 0.527). So the p99 failure is this copy. This is a measurement, not a fix.
- **Port attempts, both reverted (not committed)**:
  - Per-tile horizontal clamp, tiles laid over the full 10240 x 7168 stage 3: render p99 3.235, mean 0.548.
  - Tiles laid over the requested area (ActiveArea for the stage-3 golden, DefaultCropArea for the render), horizontal clamp only: stage-3 green mismatches at residue 252 drop from about 58k to 42,664, but 53,632 new mismatches appear at rows with y % 256 = 255, and the render p99 is 3.165.
- **Not explained yet**: 42k of the residue-252 sites still differ, and native's rows at y % 256 = 255 do not match a simple row copy (at (5058, 255), native is 0.1922 against 0.2162 for row 254). The tile-layout rule for rows and the right/bottom edges is unresolved.
- **Blocker and next step** (superseded, see the next section): the exact per-pixel source column and weights native uses at a changed site. Settling it needed a traced run of `dng_filter_warp::ProcessArea`.

### Sample 03 closed: the warp tile window (2026-12-18, plan Task 3)

- **Trace.** A traced `dng_validate -3` (scratch copy of the native SDK, built with the MSVC toolchain, `/MT`) printed `sPos`, `sInt`, `sFct`, `srcArea`, `dstArea` at the failing sites. Output is byte-identical to the repo's native `stage3.tif`.
- **The rule.** Each destination tile has its own source window: `srcArea` is the tile boundary mapped over all planes, padded by the radius (2), plus one on the far side, clipped to the image. A source sample is clipped to `[srcArea.l, srcArea.r - 5]`. The last column of a tile (5059 in tile 19, 4807..5059) therefore reads column 5058, the left neighbour. Tiles come from the area task: `ceil(extent/256)` tiles, each `ceil(extent/count)` wide. For the ActiveArea 9600 x 6376: 253 x 256.
- **The frame.** The warp runs on the ActiveArea, not the full stage 3. Tile grid and centre come from it. Applying it to the full 10240 x 7168 frame gave 256-wide tiles and made things worse (180,714 samples above 1/256, against 149,188 before the port).
- **Result.** Stage 3 for sample 03 has 0 samples above 1/256 (max 0.000024). Render: mean dE 0.022, p99 0.555 (was 0.527 and 3.005). The rows at y % 256 = 255 and the right and bottom edges are covered by the same rule; the exact match shows no residue.
- **Code.** `LensWarpFilter` (`TileExtent`, `NativeSourceArea`, per-tile windows), `DngRenderer.Prepare` (crop to ActiveArea before the warp, translate the DefaultCrop), `GoldenBayerDiffTests` (order and pinned thresholds), `LensWarpTileEdgeTests` (new).
- **Caveat.** The copy assertion in `LensWarpTileEdgeTests` was not seen failing on the old filter: the old code has no `TileExtent`, so the file does not compile against it. The golden comparison is the check that the port changed the output.

## 6. What a release after v0.1.8 would contain (prepared 2026-12-19, plan 2026-12-19 Task 8)

`git log v0.1.8..HEAD`: 142 commits on `feature/color-profile-fidelity`, not pushed and not merged. Full suite with
`DNG_GOLDEN_LARGE=1 DNG_GOLDEN_REQUIRED=1`: 1021 SDK tests and 43 GPU tests pass. Every bundled sample matches native
`dng_validate -tif` within mean dE 0.025 and p99 0.605.

**Rendering parity with native**
- Render chain as a public library (`DngRenderer`); CIE Lab and CIEDE2000; ACR3 default tone curve and exposure ramp;
  BaselineExposureOffset, DefaultBlackRender, HueSatMap encoding, look table, HDR overrange brackets, HDR to linear.
- Native white-point selection (FindXYZtoCamera, NeutralToXY, ColorMatrix-only path, D55 default), camera clip, ProPhoto pin.
- HueSatMap blended at the render's white, as native (samples 12 and 13: mean dE 0.318 to 0.022), with native's
  dual-illuminant edge cases. White-balance tags read as native does (any numeric type, count and plane checks).
- Warp per-tile source clamp on the ActiveArea (sample 03 Stage 3 exact). Full default crop; DefaultCrop rounding as native.
- Gain table map and masked RGB tables, semantic masks (kept in the file's sample type, resampled to Stage 3 as native).

**Profiles and DNG writing**
- Read `.dcp` files; write camera profiles and `.dcp` files; copy a DNG with an embedded replacement profile.
- `DngCopier`: white-balance gains as AnalogBalance and AsShotNeutral; ExtraCameraProfiles copied as blocks (copies of
  such files failed before); DNGVersion raised as native for the replacement profile; the effective
  DNGBackwardVersion kept; IFD 0 gain maps kept with the negative.

**Output**
- 16-bit TIFF and PNG. All CLI outputs turned upright as native (`-tif` without an Orientation tag). `-webp -hdr` fixed
  (it was scrambled at any orientation).

**GPU**
- Render backend interface; GPU gain map and masked RGB tables; masks placed right with an offset ActiveArea.

**Compare-tool helpers in the SDK**
- `ProfileEdits` (exposure, white-balance gains), `PreviewSubsample`, `ProfileFit`. The compare tool itself moved to its
  own project and is not in this repository.

**Behaviour changes for existing callers (release notes)**
- CLI outputs are now turned upright and `-tif` has no Orientation tag (before: stored order plus the tag).
- `SemanticMask.Image` is in the file's sample type, not always Float32; read weights with `SemanticMask.ReadRow`.
- `ProfileEdits.ApplyGains` normalises the gains to the camera white (exposure-neutral, as a written DNG renders).
- A copy with an RGB-table, gain-map or HDR profile says DNGVersion 1.7 (before: 1.6 for RGB tables only).
- Renders of files with dual-illuminant HueSatMaps and AsShotNeutral change (now match native).
- `DngBackwardVersion.Compute` follows native: it starts at 1.1 and rises only for pixel and opcode encoding
  (JPEG XL main image 1.7, lossy JPEG 1.4, float / 32-bit integer / transparency 1.4, CFA layout 6+ 1.3, column
  interleave 1.7.1). The flags for masks, RGB tables, HDR and other DNG 1.5–1.7 features are obsolete and ignored.
  `DngOpcodeList.MinVersion` no longer has a 1.3 floor.
- A file with no IFD 0 Orientation but an XMP `tiff:Orientation` now renders turned, as native.

**Open before or after a release** (TODO.md): `triple-illuminant-profiles`, `four-colour-gains`, `cct-robertson-low-temp`, `extra-camera-profiles`, synthetic fixtures.

Merging, tagging and publishing are the user's actions (`/release <version>`).
