# TODO.md — DNG SDK .NET 10 Port

> Last updated: 2026-12-18.
> See `PORTING_PLAN.md` for phased plan and `STATUS.md` for current build/test state.
> Open work is planned in `docs/plans/2026-12-19-dngsharp-open-items.md` (earlier: `2026-12-18-remaining-work-plan.md`).

---

## ⬜ Pending (ready to start)

### Color-profile remaining items

- `lightroom-look` **[in progress; decided with the user 2026-12-19]** — The test DNG/JPEG pairs carry Lightroom
  settings native ignores. Decisions: apply crs:Exposure2012 as a render exposure (done, `210a661`); port native
  `dng_big_table` / `dng_look_table` decoding and apply the file's Look (e.g. Adobe Color: look table from Camera
  Raw's installed profiles, plus its ToneCurvePV2012) as an opt-in render setting, measured against the reference
  JPEGs; for the float HDR merges, render both ways (native exposure, and a linear pre-scale that recovers
  highlights) and compare. Other develop settings (Highlights, Shadows, Vibrance, HSL) stay out of scope.
  Done: big-table decoder (`8736c95`, `9d05a69`); look render on CPU and GPU, `-xmp-look` (`ba17949`; mean dE76
  3.65 -> 2.11 and 3.38 -> 2.07 on the two files with no other edits); `-linear-exposure` (`213950d`, renamed after review; 34.2 -> 18.7 and 24.8 -> 11.8 on the -3.27 / -2.58 EV
  HDR merges). A true gain before the camera-white clip was tried and dropped: these merges are clipped at the white level
  in the raw data, so it turns clipped green magenta (dE 30.9 / 27.1). Under discussion with the user: an alternative to
  clipping that approximates an HDR look (highlight reconstruction / soft roll-off). Open: look amount, crs:RGBTable looks, crs:ConvertToGrayscale,
  re-rendering the CPU/GPU test sets with the new options.

- `highlight-rolloff` **[done: 6442dcc + review fixes; SDR screen output chosen by the user]** — Opt-in
  `RenderSettings.RecoverHighlights` / `-recover-highlights` (CPU and GPU). Finding that changed the design: in
  IMG_0908-HDR only 3-17% of each channel is saturated in the file, but native's camera-white clip (red and blue at about
  0.59) cuts 45-73% of pixels; that is what turned skies grey-cyan. Recovery keeps unsaturated channels, gives saturated
  ones the white-balanced mean of the others (never below native's clip; native's neutral white once all saturate) and
  adds a soft shoulder after exposure. Measured on the 31 files with Exposure2012 below -1.5 (linear exposure, mean dE76
  against the reference JPEGs): 14.13 -> 9.38 (better on 31/31; native tone 24.49 -> 22.32). Areas saturated in every channel stay at native's white level, so under a large linear negative exposure they render as a flat grey band (IMG_0950-HDR horizon). Not done: HDR output (gain-map JPEG) for HDR displays.

- `lightroom-basic-sliders` **[done as an approximation: issue #26]** — `DevelopSliders` / `-xmp-develop` (opt-in; the
  default render stays native) applies exposure, look, linear exposure, highlight recovery, and the sliders Contrast,
  Highlights, Shadows, Whites, Blacks, Vibrance and Saturation. Method and coefficients are Mige's: the tone sliders
  become one curve after the profile curve (SDR profiles only), vibrance and saturation scale the look table. No kernel
  change. Measured on 86 plain SDR edits (mean dE2000 against the reference JPEGs, exposure and look on in both):
  6.93 -> 6.42, better on 50/86; the IMG_15xx-17xx and IMG_18xx-19xx shoots get worse (6.84 -> 7.50, 8.09 -> 8.73).
  A leave-one-shoot-out refit did worse (6.55 to 6.71), so Mige's coefficients stay. Most of the test set was edited in
  Lightroom's HDR mode (`crs:HDREditMode`), whose SDR export compresses highlights itself: the sliders make those worse
  (5.58 -> 7.21), the CLI prints a note, and they must not be used for fitting. Open: Lightroom's Highlights and Shadows
  are local, ours are global; the SDR rendition of HDR-mode edits. The files barely vary Contrast, Vibrance and
  Saturation, so those strengths are unverified.

- `extra-camera-profiles` **[low priority]** — `ExtraCameraProfiles` (0xC6F5) is not read. Sample
  04 renders correctly without it: native's default render uses the IFD 0 profile. Only a
  caller that asks for a non-default profile needs this. Add it when such a caller exists.

- `custom-illuminants` **[low priority]** — CalibrationIlluminantN = 255 (lsOther) with IlluminantData1–3 (DNG 1.6)
  is not read: the port puts such a light at D50 with no temperature, so a triple profile with a custom light gets
  wrong matrix weights and dual hue/sat maps, and the copier drops IlluminantData. Native derives the white and
  temperature from IlluminantData (`dng_illuminant_data`). Unlisted EXIF codes (5–8, 25+) also differ: native
  reads them as lsUnknown-like for the colour spec. Found in review of `311ba2a`.
- `four-colour-gains` **[low priority]** — `ProfileEdits.ApplyGains` scales planes 0–2 only, and with a
  ReductionMatrix the copier's AnalogBalance division is not the same as the in-memory gains. The managed
  render is 3-channel today. Found in review of `5d74f36`.
- `copier-version-floor` **[decided 2026-12-19: leave as is]** — A copy of a pre-1.4 DNG with a replaced profile keeps
  its DNGVersion unless the profile needs 1.6 or 1.7; native's writer would write at least 1.4. Renders are the same
  (native does not gate the 1.4 profile tags on the version), and raising a file below 1.1 would switch off native's
  lossless-JPEG workaround for its copied bytes. Known difference, not to be changed.
- `copier-subifd-gain-map` **[low priority]** — A legacy ProfileGainTableMap in a raw SubIFD survives a copy whose
  replacement profile writes its own map (only IFD 0 maps are dropped). Native readers prefer the IFD 0 map, so the
  render is unchanged, but native's writer would not write the old one. Found in review of `f71a10c`.
- `gpu-render-crop-offsets` **[low priority]** — `GpuRenderPipeline.Render` with an explicit `crop` reads gain-map and
  mask positions relative to the crop window, so a direct caller must fold the crop origin into `GainOffsetX/Y`
  (the CPU path uses Stage 3 coordinates). `GpuRenderBackend` never passes a crop. Found in review of `d1c1d93`.
- `cct-robertson-low-temp` **[low priority]** — `CctRobertson`'s extended low-temperature path
  is not ported. Native has it off by default. Decided 2026-12-18: add later, not now.

### Synthetic test-image fixtures (visual-artifact regression suite)

Follow-ons to the gradient (`GradientDngTests`) and circle (`CircleDngTests`) fixtures
already built in `tests/DngSharp.Dng.Sdk.Tests/TestImages/`. Grouped by what they guard against:

**Color**
- `test-primary-color-patches` — Pure primary/secondary color patch test. Grid of solid
  patches: pure R, G, B, C, M, Y, white, black, 18% gray at max/min DNG values with an
  identity `ColorMatrix1`. Detects channel-swap bugs, cross-talk, and incorrect clipping of
  saturated colors.
- `test-per-channel-gradient` — Per-channel-only gradient tests (R-only, G-only, B-only
  ramps). Three DNGs, each with a 0→max ramp in exactly one of R/G/B and the other two
  channels held at 0. Detects per-channel tone-curve/gain bugs and channel-crosstalk.
- `test-color-checker-chart` — Macbeth-style 24-patch color checker DNG. Synthetic DNG
  encoding the 24 standard ColorChecker patch reference values (via a known ColorMatrix),
  rendered and compared against expected sRGB reference values with a delta-E or
  per-channel tolerance. Broad-spectrum color-accuracy regression test.
- `test-white-balance-illuminants` — Multi-illuminant white balance test set. DNGs with
  `AsShotNeutral` set for a few reference illuminants (A/tungsten, D50, D65, fluorescent)
  rendered from a known neutral-gray raw pattern; assert rendered output stays neutral
  (R=G=B). Also add a dual/triple `ColorMatrix` (two/three illuminant calibration) DNG at
  an intermediate CCT to test the inverse-CCT linear interpolation path.

**Tone / dynamic range**
- `test-step-wedge-tone-curve` — Discrete step-wedge (11-step 0-100% gray) test. Flat gray
  patches at 0%,10%,...,100% of max value make exact per-step tone-curve output values easy
  to assert precisely, complementing the continuous gradient test.
- `test-embedded-tone-curve` — Embedded `ProfileToneCurve` DNG test. DNG with a real
  embedded `ProfileToneCurve` tag plus the step-wedge or gradient pattern. Verifies the
  embedded curve is read and applied correctly — currently untested (all existing fixtures
  omit `ProfileToneCurve` deliberately to test the fallback).
- `test-hdr-profile-dynamic-range` — `ProfileDynamicRange=1` (HDR) test image. Gradient/
  step-wedge DNG with values intentionally exceeding 1.0 in linear space, to exercise the
  HDR encode/decode function `f(x)=x(256+x)/(256(1+x))` around table lookups.
- `test-black-white-level-edge-cases` — Non-trivial `BlackLevel`/`WhiteLevel` test. DNG
  with `BlackLevel > 0` and `WhiteLevel < max`, plus `BlackLevelDeltaH/V` per-pixel offsets,
  using a known ramp so the exact linearization math can be asserted precisely.

**Mosaic / compression / opcodes** (larger effort)
- `test-bayer-cfa-pattern` — Synthetic Bayer/CFA mosaic test. A raw CFA
  (`PhotometricInterpretation=CFA`, not `LinearRaw`) DNG with a known per-cell pattern to
  verify demosaic output and correct `CFAPattern`/mosaic-order handling. Exercises the
  demosaic path, which no current LinearRaw fixture touches.
- `test-tile-boundary-gradient-jxl` — JXL-tiled sharp-discontinuity test (reproduces the
  original streak bug directly). A DNG compressed with JPEG XL with tile boundaries at
  known column positions and a sharp step-function discontinuity placed exactly at a tile
  boundary. Requires wiring the JXL encoder path into `SyntheticDngBuilder` (currently only
  uncompressed fixtures exist).
- `test-jxl-float16-decode-precision` — Regression test for the 2026-08-15 JXL/Float16
  destination-buffer precision-loss fix (see Bug fixes table below). A JXL-compressed,
  `BitsPerSample=16`/`SampleFormat=3` (Float16-declared) synthetic DNG with a shallow
  low-slope gradient region, asserting `StripReader.ReadStage1` decodes at `Float32`
  working precision (no visible flat/duplicate-column quantization runs) for
  `compression == Compression.Jxl`. Needs the JXL encoder wired into
  `SyntheticDngBuilder` — can likely share fixture-generation work with
  `test-tile-boundary-gradient-jxl` above.
- `test-vignette-gainmap-opcode` — GainMap/vignette OpcodeList test. Flat-gray DNG with an
  OpcodeList2 GainMap opcode encoding a known radial vignette-correction falloff. Assert the
  corrected output matches the expected radially-varying gain exactly at sampled radii.

---

## ⏸ Blocked

---

## ✅ Done

| ID | Title |
|---|---|
| `baseline-build-test` | Verified baseline build + tests pass before Phase 10 |
| `capture-goldens` | Captured native `-v` goldens for all 14 samples |
| `inventory-goldens` | Inventoried golden artifacts per sample |
| `golden-verbose-diff` | `GoldenVerboseDiffTests` — byte order, BigTIFF, IFD 0 shape (14/14) |
| `golden-roundtrip-diff` | `GoldenRoundTripDiffTests` — managed `-dng` self-diff (10/14) |
| `bench-harness` | `DngSharp.Dng.Sdk.Benchmarks` project + BDN switcher |
| `bench-baseline-record` | Baseline recorded in `docs/perf/phase10-baseline.md` (parse-only < 400 μs) |
| `aot-smoke-ci` | AOT publish CI on win-x64 / linux-x64 / osx-arm64 with sample smoke-run |
| `refresh-status-md` | `STATUS.md` and `PORTING_PLAN.md` reconciled |
| `jxl-libjxl-build-ci` | libjxl built + cached in CI; runtime assets placed in `DngSharp.Dng.Sdk.Jxl/runtimes/` |
| `jxl-decode-full` | `JxlDecoder.Decode` — full libjxl state-machine; partial-tile boundary; Float16 |
| `strip-tile-reader` | `StripReader.ReadStage1` — strip + tile layouts; out-of-line offset arrays |
| `linearraw-passthrough` | `Stage3Builder` LinearRaw/RGB passthrough; `CanBuild()` guard |
| `color-pipeline-wire` | `Stage3Renderer` — camera → XYZ_D50 → Bradford CAT → sRGB; baseline exposure |
| `hdr-tonemap` | `HdrToneMapper` — `ProfileToneCurve` preferred; Reinhard fallback |
| `preview-project` | `DngSharp.Dng.Sdk.Preview` (SkiaSharp 4.148) — `JpegEncoder`, `WebPEncoder` (SDR + HDR F16) |
| `cli-jpeg-webp-flags` | `-jpeg` / `-webp` / `-hdr` CLI flags in `DngSharp.Dng.Validate` |
| `milestone-a-status` | STATUS / PORTING_PLAN updated for Milestone A |
| `ifd-metadata-reader` | `LinearizationReader` + `MosaicInfoReader` (parse BlackLevel, WhiteLevel, CFAPattern, …) |
| `linearization-full` | Stage2Builder full linearisation — `BlackLevelRepeatDim` tiling, multi-plane arrays |
| `mosaic-info-usage` | `Stage3Builder.Build(stage2, photometric, mosaicInfo?)` dispatches to demosaic |
| `demosaic-bilinear` | `DemosaicBilinear` — bilinear Bayer (RGGB/GRBG/BGGR/GBRG); full-image source |
| `stage-tif-cli-flags` | `-1/-2/-3 <file.tif>` CLI flags + `StageImageWriter` |
| `bayer-golden-diff` | `GoldenBayerDiffTests` — skips when warp mismatch detected (see `SKIP.md`) |
| `asshot-neutral-cct-solver` | `DngNegative.EstimateAsShotKelvin()` — AsShotNeutral fixed-point CCT (spec 5.4.2) |
| `camera-matrix-full-wiring` | `CameraProfileReader` + `Stage3Renderer.ResolveCameraToXyzD50` + BaselineExposure; full `FM × D × inv(AB × CC)` |
| `profile-tone-curve-wire` | `ProfileToneCurve` read from IFD → `Stage3Renderer.Render()` + `HdrToneMapper.Apply()` |
| `output-color-space-flags` | `OutputColorSpace` enum (sRGB / AdobeRGB / ProPhoto / DisplayP3 / Rec.2020) + `-cs1`…`-cs2020` flags |
| `scurve-tonemap` | `HdrToneMapper.SCurve` — Hill-function S-curve default (shadow lift, mid-tone slope > 1, highlight roll-off), applied in luminance space to preserve hue; `ProfileToneCurve` still takes priority per-channel |
| `simd-kernels` | `Vector<float>` fast paths: `Stage2Builder` linearization multiply-add (single-plane, no LUT/repeat/deltas) and `Stage3Renderer` 3×3 matrix + exposure (no tone curve); scalar fallback retained for all other cases |
| `bench-simd-compare` | `SimdKernelBenchmarks` — SIMD ~2.8× faster (linearization) and ~1.56× faster (matrix transform) vs. scalar fallback; recorded in `docs/perf/phase10-simd.md` |
| `test-checkerboard-tiles` | `CheckerboardDngTests` — 4096×4096, 16px checkerboard; asserts uniform horizontal/vertical transition spacing (no duplicated/missing rows/columns) |
| `test-border-crop-margin` | `BorderCropMarginDngTests` — 2000×2000 raw with centered 1600×1600 `ActiveArea`/`DefaultCropArea`; mid-gray "poison" padding must not leak past crop, 4px border measured at all 4 edges |
| `test-orientation-tags` | `OrientationTagDngTests` — all 9 TIFF `Orientation` values (1-9); locks in current scope (tag not applied — dimensions/pixels identical across all values) |
| `test-odd-dimensions-tiny-image` | `OddDimensionsTinyImageDngTests` — 1x1, 3x3, 4x4, 7x5, 401x299; exact-dimension + monotonic-gradient assertions |
| `acr3-default-tone-curve` | Native ACR3 default tone curve and shadow ramp (`Acr3DefaultToneCurve`, `ExposureRamp`); F3 |
| `color-diff-metrics` | CIE Lab and ΔE2000 (`CieLab`); F1 |
| `render-pipeline-library` | `DngRenderer.Prepare` / `RenderLinear` / `RenderRgb8`; CLI calls the library; F2 |
| `profile-baseline-exposure-offset` | `BaselineExposureOffset` (0xC7A5) read and added to `BaselineExposure`; F4 |
| `profile-default-black-render` | `DefaultBlackRender` (0xC7A6) read; `None` zeroes the shadow ramp; F4 |
| `profile-huesat-map-encoding` | `HueSatMapEncoding` / `LookTableEncoding` read; sRGB-encoded value axis; F5 |
| `profile-look-table` | `LookTable` (0xC725/0xC726) read and applied after exposure, before tone; F6 |
| `profile-hdr-table-brackets` | HDR encode/decode brackets around HueSatMap, look table and tone curve; F7 |
| `dcp-profile-reader` | `.dcp` reader (`DcpProfileReader`), both byte orders; F8 |
| `dcp-profile-writer` | `CameraProfileWriter` and `DcpProfileWriter`; F9 |
| `dng-embed-modified-profile` | `DngCopier` relocates pixel data and replaces profile tags; `-profile` flag; F10 |
| `render-16bit-output` | 16-bit TIFF (`-16`) and PNG (`-png`) output; F11 |
| `cpu-gpu-shared-render-interface` | `IRenderBackend` with CPU and GPU backends (`RenderRgb8`, `RenderRgb16`, `RenderLinear`); GPU declines unsupported renders; F12 |
| `golden-artifacts-missing` | Goldens are local artifacts; README and `capture.ps1` corrected; F13 |
| `golden-rendered-diff` | `GoldenRenderedDiffTests` — ΔE2000 mean / p99 per sample; F13 |
| `profile-gain-table-map` | Gain table map parsed (G1), read (G2), applied in render (G3), matches native on samples 05–08 (G4) |
| `sample-03-warp-tile-window` | The warp clamps each source sample to its own tile's source area (native `dng_filter_warp::ProcessArea`), with tiles laid out as the area task lays them out, and the warp runs on the ActiveArea frame. Traced with a native build of `dng_validate` (scratch copy, MSVC, `/MT`). Stage 3 for sample 03 now matches native: 0 samples above 1/256, max 0.000024 (was 149,188 above 1/256 before the port). Render: mean ΔE 0.022, p99 0.555 (was 0.527 and 3.005). Plan Task 3. |
| `sample-12-13-unskipped` | Samples 12 and 13 pass without a skip: mean ΔE 0.318, p99 0.935, max 1.733 (3000×2000). The old "mean dE 1.49" skip reason predates the ShadowScale, camera-clip and warp fixes. Probe with the look table and HueSatMap removed in turn: removing either makes it worse (no look table: mean 1.791; no HueSatMap: 3.647), so both tables are needed and right. Plan Task 4. |
| `sample-04-unskipped` | Sample 04 passes without a skip: mean ΔE 0.003, p99 0.005, max 0.662 (1000×1000). Native renders with the IFD 0 profile ("PGTM Example"), so the `ExtraCameraProfiles` gain map is not used by the default render. No `ExtraCameraProfiles` TODO was needed. Plan Task 5. |
| `dcp-calibration-signature-writeback` | The profile keeps the ProfileCalibrationSignature text (`CalibrationSignatureText`) as well as its fingerprint, and the writer emits it, so a `.dcp` round-trips its signature. Test: `Dcp_signature_text_round_trips_through_the_writer` (failed to compile before the change). Plan Task 6. |
| `golden-stage-diff` | `GoldenStagePixelDiffTests` compares managed Stage 1, 2 and 3 with native for samples 04–14, all passing. Sample 03 is covered by `GoldenBayerDiffTests` (stage 3, exact to 0.000024). Samples 01 and 02 are excluded on purpose: their stage TIFFs are about 360 MB each. Their coverage comes from the tag-level and JXL decoder tests. Closed 2026-12-18. |
| `semantic-masks` | `SemanticMaskReader` reads every SubIFD with NewSubFileType SemanticMask: name (0xCD2E), instance ID (0xCD30), MaskSubArea (0xCD38, origin and whole-image size, native order), pixels as Float32 0..1. Unnamed masks are skipped; more than `MaxSemanticMasks` throws. `PreparedNegative.SemanticMasks` carries them. 5 tests plus a Prepare test; all pass. Not yet checked against native `dng_validate` (G10 does that). Plan Task 8 (G8). |
| `masked-rgb-table-compositing` | `MaskedRgbTablesApplier` applies the profile's RGB tables per pixel after the tone curve, as native `ProcessRGBTables`: pairing by name (first mask of a name), the unnamed background, sequential mode (background weight 1 - min(1, sum of masks)), and weighted-sum mode (`RefMaskedRGBTables32`). Masks must be on the uncropped render grid; others are skipped and reported. 8 tests pass; the full suite passes with goldens. Crop-alignment test and native check follow in G10. Plan Task 9 (G9). |
| `rgb-tables-native-check` | Three synthetic DNG 1.6 fixtures (`--golden-rgbtables`): 16 background, 17 weighted sum, 18 sequential, each with RGBTables and (17, 18) two masks on the image grid. Native reads the tables (`dng_validate -v`). Managed vs native: 16 mean ΔE 0.018 max 1.232; 17 mean 0.008 max 0.886; 18 mean 0.011 max 1.058. Without the tables the mean is 31–42 ΔE, so the tables matter. Thresholds from the plan (mean ≤ 0.5, max ≤ 2.0). `MaskedRgbTables.ToBytes` writes the tag. Plan Task 10 (G10). |
| `profile-rgb-tables` | Finished (plan Tasks 7–10, G5–G11): parser, 3D transform, background table, semantic masks, masked compositing, native check on synthetic fixtures, and writing the tag. `ProfileTablesWriteTests` round-trips the gain map and RGB tables through a `.dcp` in both byte orders; a copy with an RGB-table replacement raises DNGVersion to at least 1.6; `DngBackwardVersion` requires 1.6 for RGB tables; a copy of sample 05 without a replacement renders byte-identical. Open follow-ups: `mask-resample`, `mask-crop-alignment-test`. Plan Task 10 (G11). |
| `gpu-gain-map` | The GPU kernel applies the profile's gain table map (ProfileGainTableMap) after the HueSatMap and before exposure, as the CPU does (`ApplyGainGpu` mirrors `GainTableMapApplier`). `GpuRenderBackend` no longer declines a gain map. `Gpu_matches_cpu_with_a_gain_map`: CPU and GPU agree within 2 codes, and the map changes more than 10% of the codes. Full suite with goldens: 903 SDK, 37 GPU. Plan Task 11 (gain-map part). |
| `gpu-rgb-tables` | The GPU kernel applies masked RGB tables after the tone curve and before the output matrix. `RgbTableGpuPlan` and `MaskedRgbTablesGpuPlan` carry the same data the CPU uses, and the kernel ports `RgbTableTransform.Apply` (matrices, gamma, tetrahedral lookup, mask blend, SDR) and the sequential and weighted-sum composite. `GpuRenderBackend` no longer declines RGB tables. `Gpu_matches_cpu_with_masked_rgb_tables` (both modes) agrees with the CPU within 2 codes, and the tables change more than 10% of the codes. Full suite with goldens: 903 SDK, 39 GPU. Plan Task 11 complete. |
| `gpu-hdr-linear-output` | The GPU kernel renders HDR (overrange) profiles: values above 1 are kept, and tables with a value axis, the tone curve and the RGB tables run inside the overrange encoding, as on the CPU. `IRenderBackend.RenderLinear` returns the float image. `GpuRenderBackend` now declines only sRGB-encoded tables (and `ToneMapToSdr: false` for the 8/16-bit renders). `Gpu_linear_matches_cpu_for_an_hdr_profile`: 10 features at +1.5 and +5.5 stops, max difference 5.7e-5 (relative above 1). SDR output is bit-identical to before on the CPU accelerator and CUDA. Issue #22. |
| `compare-tool-t1` | Profile compare viewer (plan T1, `tools/ProfileCompare`): two panes (source profile and edited render), a probe readout, and an exposure-offset slider. Preview renders come from `PreviewSubsample` (1/8 default). Measured on sample 03 (60 MP): 1/8 scale after an edit 0.19 s; full render about 6.7 s. Deviation: T1 edits only the exposure offset; white balance, matrix, hue/sat and tone edits move to T2. Commits `5ba5a5b` (SDK: `ProfileEdits`, `PreviewSubsample`) and `c51332a` (tool). |
| `compare-tool-t2-exposure` | Reference and auto-fit (plan T2), first step. `POST /reference/{id}` loads a reference (SkiaSharp), scaled to the render's size if needed, and takes the same pixels as the preview. `POST /fit/{id}` runs `ProfileFit.FitExposureOffset` on the 1/8 preview and sets the exposure edit. Synthetic test: a reference at +0.5 stops is recovered to 0.4999999971 and the fitted preview matches with mean ΔE 0 (`ProfileFitTests`). On sample 03 (60 MP) the fit took 33 s. Not done: white balance, matrix, hue/sat and tone fits; patches and per-patch statistics; the reference's own alignment controls. |
| `compare-tool-real-pair` | First real-pair check (`tests/testdata`, your DNG and camera JPEG pairs). `IMG_0767-Enhanced-NR.dng` has orientation 8; its JPEG is upright. The reference is now turned by request (`degrees` 90 or 270). At 90: exposure fit 0.80, mean ΔE 4.44. At 270: exposure hits the −2 limit, ΔE 36.9. The remaining 4.4 is the camera JPEG's own processing (white balance, tone, sharpening), which an exposure-only fit cannot remove. The next fit steps (white balance, matrix, tone) are what closes it. |
| `compare-tool-white-balance` | White-balance fit (T2 second step): red and blue gains on the camera values, applied to the Stage 3 image before the render (`ProfileEdits.ApplyGains`, `ProfileFit.FitWhiteBalance`, POST `/fit-wb/{id}`). Synthetic test recovers 1.15 / 0.9 within ±0.03. On `IMG_0767` (90° reference) it moves mean ΔE from 4.44 to 4.33, gains 0.997 / 1.021: white balance is not the main residual. The matrix, tone and sharpening fits are next. |
| `compare-tool-known-issues` | Known limits of the viewer: the session lock covers a full-resolution render, so previews wait behind it; a probe during a slider drag can pair renders from different edit states; edits are ignored silently for a file with no profile. Acceptable for a single-user local tool; fix if the tool gains concurrent use. |
| `commit-88f3c3b-review-dropped` | Review follow-ups for commit `88f3c3b` (profile in and out) are dropped on the user's instruction: the round-trip test does not yet cover the tone curve or HueSat map, and the commit message's "keeps every field the render uses" overclaims. The commit itself is unchanged (history is not rewritten). |
| `out-of-gamut-bright-band` | Re-measured against native on `19_synthetic_outofgamut_red` (64×64 saturated red ramp): mean ΔE 0.009, p99 0.247, edge band 0.031, after the `13ee5c1` clip and pin. Pinned as a regression test. The original generator was scratch-only, so the exact earlier band is not reproduced. Plan Task 2. |
| `gradient-fixed-filenames-not-a-flake` | Checked: the fixed names in `GradientDngTests` (and the other fixture tests) are written to the git-ignored `tests/testdata/synthetic/` for manual inspection; no test reads them, so no race can fail a test. Left as is; not a flake. |
| `golden-parallel-exit-111-not-reproduced` | `GoldenParallelPipelineTests` run five times in a row: 3/3 passed each time. The `[ThreadStatic]` patch-list fix (`3760787`) stays. Not reproduced. |
| `golden-missing-not-listed` | Samples without a golden or source are not listed; `DNG_GOLDEN_REQUIRED=1` lists all and fails them; a clean checkout gets one "(no goldens present)" case (plan Task 1, this commit) |
| `copier-camera-gains` | `DngCopier.Copy` writes white-balance gains as AnalogBalance and AsShotNeutral divided by the gains (`141fe56`). Review fixes: `ProfileEdits.ApplyGains` is normalised to the camera white, as a written DNG renders (`5d74f36`); tags native ignores are handled as native does, and CFA in IFD 0 counts its colours (`feb1287`). Native check `GoldenCopierGainTests` (`48bf5c4`): sample 04 with gains (1.1, 1, 0.95), mean dE 0.003, p99 0.000, max 1.102; without the gains 6.196. Plan 2026-12-19 Task 1. |
| `copier-extra-camera-profiles` | The copier failed on any DNG with ExtraCameraProfiles (it read each block as a plain IFD). Each block is now copied verbatim with its pointer relocated, as native's `ParseExtended` lays it out (`d78fca1`). Found while writing Task 1's fixture. |
| `semantic-mask-memory` | Masks keep the file's sample type (UInt8, UInt16, Float32), as native; `SemanticMask.ReadRow` gives 0..1 weights with the old conversion (`d5b98fc`). An 8-bit 6000×4000 mask is held in 24 MB instead of 96 MB (from the asserted storage size). No pixel moves: RGB-table goldens unchanged. Plan 2026-12-19 Task 7 (run before Task 5). |
| `mask-resample` | `SemanticMaskResampler` ports native `ResizeSemanticMasksToMatchStage3` / `dng_resample.cpp` (bicubic, fixed-point 16-bit path and float path, edge repeat); `Prepare` resamples to the uncropped Stage 3 grid (`a6fe76b`). Native check: fixture 22 (half-resolution ramp masks) mean dE 0.012, max 1.055; fixture 23 (170×170 masks with hard edges) mean 0.013, max 1.232. Without the resample fixture 22 is mean 36.7; with the kernel constant at -0.5 the max reaches 6.1 / 4.6, with a half-pixel phase error 12.8 / 62.9, all over the 2.0 limit. Plan 2026-12-19 Task 5. |
| `gpu-rgb-tables-origin-test` | The off-origin test found a real GPU bug: the window offsets reached the kernel only with a gain map, so with RGB tables, no gain map and an ActiveArea not at (0, 0) the masks moved by the ActiveArea origin (CPU and GPU differed by up to 228 codes). Fixed: within 2 codes (`d1c1d93`). Plan 2026-12-19 Task 6. |
| `plan-2026-12-19-review-fixes` | Fixes from the independent reviews of tasks 3–7: copier version and backward version (`7bc2865`, `a47fbc4`, `f71a10c`); IFD 0 gain maps stay with the negative unless the profile writes its own (`a47fbc4`, `f71a10c`); DefaultCrop rounds halves away from zero as native (`85bc95c`); crop test checks both axes and an offset ActiveArea (`85bc95c`). |
| `mask-crop-alignment-test` | `MaskedRgbTablesCropTests`: with DefaultCrop (8, 4) 40×48, the render with a semantic mask equals that window of the uncropped render code for code (`9dbc9fd`). Passed at once (coverage gap only); forcing the crop offset to 0 fails it at the mask edge. Plan 2026-12-19 Task 4. |
| `dng-backward-version-helper` | Rewritten to native's rules (user decision 2026-12-19): `DngBackwardVersion.Compute` starts at 1.1 and rises only for opcode minimum versions, CFA layout 6+, float / transparency mask / compressed 32-bit integers, and lossy compression (native `MinBackwardVersionForCompression`); the type is kept and the flags that only raise DNGVersion are obsolete and ignored. |
| `triple-illuminant-profiles` | DNG 1.6 triple-illuminant profiles are read, rendered and written as native (`311ba2a`, review fixes after): illuminant 3 with its HueSatMap; matrices use native's colour-spec rule (single when the first two temperatures are unknown or equal; triple on ColorMatrix3); hue/sat maps blended three ways under IlluminantModel 3; the writer writes illuminant 3 only for that model and keeps light-source codes (D55 and standard light B stay distinct). Native fixture 24: mean dE 0.025. |
| `xmp-orientation-review` | XMP orientation parses the whole packet, reads top-level properties and rdf:value, sscanf-style values, 128 MB limit (`1503326`). Backward version: row interleave 1.2, Float64 1.4 (`90f2124`). |
| `orientation-xmp-fallback` | The orientation falls back to the IFD 0 XMP `tiff:Orientation` (1–8) when IFD 0 has none, as native (`a78ce19`). Native check: `21_orientation_xmp6` (XMP only) matches the tagged orientation 6, mean dE 0.009. Backward-version review fixes: JPEG XL main images, interleave, 32-bit integers, no opcode floor (`2dab738`). |
| `copier-dng-version` | A copy with a replacement profile raises DNGVersion as native's writer does: 1.7 for a gain table map, RGB tables or an HDR profile (`Uses_1_7_Features`), 1.6 for a triple illuminant (`Uses_1_6_Features`); DNGBackwardVersion is kept (`16aee71`). Replaces plan Task 3, whose premise (raise DNGBackwardVersion) did not match native. Review fixes to the white-balance reader and copier (native count and colour-plane checks, negative neutral entries, whole-file golden check): `855593b`, `34b140d`. |
| `orientation-parity` | The CLI turns its outputs upright and writes no Orientation tag, as native `dng_validate` does (`finalImage->Rotate`); `DngRenderer.RenderRgb8` stays in stored order (plan D1). `OrientedImage.Rotate` ports `dng_simple_image::Rotate` (`4a5b09e`). Native check over eight fixtures (`tests/golden/21_orientation_1..8`): mean dE 0.009, p99 0.265, sizes swapped for 5–8 as native. Review fix: `-webp -hdr` passed planar data as interleaved and was scrambled at any orientation (`ca40bcd`). Plan 2026-12-19 Task 2. |
| `white-balance-review-fixes` | Review of the copier gain work: native reads AnalogBalance, AsShotNeutral and AsShotWhiteXY of any numeric type, clears a non-positive AnalogBalance and prefers the neutral over AsShotWhiteXY; the copier (`f14cf7c`) and the reader (`9f6ba85`) now do the same, with `TiffValues.ToReal64` porting `TagValue_real64`. Copier plane count from ColorMatrix1 (`f14cf7c`). HueSatMap edge cases follow native `HueSatMapForWhite_Dual` (`07ee63e`). Benchmarks use the render's HueSatMap temperature (`53a6cc8`). The copier-gain golden now checks the copier still writes the captured file and pins mean 0.1 / p99 0.5; without the exposure factor it fails at 1.131 (`06e0361`). |
| `huesatmap-render-white` | The render blended dual-illuminant HueSatMaps at a fixed 6500 K for every file with AsShotNeutral (`EstimateAsShotKelvin` built a negative with no profiles). It now uses the temperature of the render's white, as native `HueSatMapForWhite` does (`4abdf75`). Samples 12 and 13: mean dE 0.318 → 0.022, p99 0.935 → 0.595. Found in review of `141fe56`. |
| `render-white-override` | `RenderSettings.WhiteXy` renders with a white other than the file's, as native `dng_render::SetWhiteXY`: the matrices, the HueSatMap blend and the camera white follow it on the CPU and the GPU, and the `PreparedNegative` is not changed (issue #25). Null or an invalid white is the file's; ignored without a colour matrix. `WhiteOverrideTests`, `GpuWhiteOverrideTests`. |

---

## Dependency graph (pending + blocked)

```
golden-stage-diff       ← closed (see Done)
```

---

## Bug fixes applied (not tracked as todos)

| Date | Bug | Fix |
|---|---|---|
| 2026-06-30 | `StageImageWriter` threw on Float16 Stage-1 TIFF | Upcasts Float16 → Float32 before writing |
| 2026-06-30 | `StripReader.ReadTiles` — compact vs. strided buffer → black bands | Always decode into compact scratch buffer, copy row-by-row |
| 2026-06-30 | `LinearizationReader` hard-coded `WhiteLevel=1.0` for float images | Always read the actual tag value |
| 2026-06-30 | `Stage3Renderer.ResolveCameraToXyzD50` — missing white balance diagonal | Full `FM × D × inv(AB × CC)` formula applied |
| 2026-08-15 | Left-edge streak/banding in JPEG renders of JXL-compressed, Float16-tagged DNGs (e.g. `IMG_3356-HDR.dng`, Apple ProRAW/HDR). Root cause: `StripReader.ReadStage1` derived the JXL *decode destination buffer* type straight from the file's declared `BitsPerSample=16`/`SampleFormat=3` tags (`PixelType.Float16`), so `JxlDecoder` asked libjxl to emit `Float16` directly — discarding libjxl's full float32 reconstruction precision. The resulting quantization steps (exact Float16 ULPs, verified algebraically against native's float32 Stage-1 output) created multi-pixel flat "stuck" runs wherever local raw signal slope was low (worst at the image's left edge), which gamma/tone-curve encoding then amplified into a visible band. Confirmed via `dng_validate -1`/`-3` numeric diffs: pre-fix, adjacent-column diffs in the rendered JPEG were 100% bit-identical for 8 columns; post-fix, normal per-column variation (mean diff ≈0.22) with no duplication, and Stage-1 values are bit-exact vs. native (0.0 max/mean abs diff). | `StripReader.ReadStage1` now promotes the working pixel type to `Float32` specifically when `compression == Compression.Jxl && pixelType == PixelType.Float16` — JXL is a lossy transform codec whose reconstruction is inherently float32-precision regardless of the file's declared bit depth; `Uncompressed` strips are untouched since their on-disk bytes genuinely are Float16 with no extra precision to recover. |
