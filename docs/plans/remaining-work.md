# Remaining work (re-evaluated 2026-12-18)

Source of truth: the commits on `feature/color-profile-fidelity` (head `d2b26b2`), the two plans in this folder, and `status.json`. Earlier notes on the dashboard were stale; this report replaces them.

## 1. Camera white-point plan: complete, with carried items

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

**Done and reviewed:** F1–F11 (each reviewed and fixed), G1–G7.

**Reviewed, findings open:**
- F12 (back-end interface, GPU) and F13 (native render diff): reviewed in the `a84bc5a` review. Findings were fixed in `c66e0d4` except the items below.
- G5 finding (big-endian float RGB-table samples): native reads these in host byte order; we read them in the file's byte order. Left as a deliberate deviation, which needs a decision: match native, or keep the spec-correct behaviour.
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
