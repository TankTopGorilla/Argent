# OcctSharp migration — branch status (session stopped 2026-11-14)

**Branch:** `feat/occtsharp` — **master is untouched** at `a6f8511` (the working Occt.NET build).
**Plan:** `.hermes/plans/2026-11-10_231600-occtsharp-migration.md`
**API map:** `docs/occtsharp-api-map.md` · **skills:** `occtsharp-binding`, `tube-nesting`

## Commits

| Commit | Purpose |
|---|---|
| `124bcdf` | P0 — feasibility + API map (docs only) |
| `19efe54` | P1 — solution retargeted to .NET 10 (14 csproj + `global.json`) |
| `a523993` | P2 step 0 — committed inch and two-solid fixtures |
| `0d058bc` | P2 — test worker path resolved at `net10.0-windows` |
| `7f1b3c7` | P2 — Geometry + worker + import tests ported to OcctSharp |
| `0fe5d33` | Resume — worker resolved at `net10.0-windows` (test + fix) |
| `bfdcec3` | Resume — plane points in millimetres; bounded multi-interval sigma probe |

`git diff a6f8511..HEAD` = 40 files, +2751/−949. Tracked tree clean.

## Verified on the branch

- `dotnet build TPNA_V2.sln -c Release` → **Build succeeded, 0 errors**.
- `TPNA_V2.Geometry.ImportTests` → **9/9**.
- P1 45° miter profile test → **1/1** (profiles `0…32` / `−32…0`, span 682.000).
- P3 coped pipe test → **1/1** (axis `(0, 0.569, 0.822)`, extent 790.569, no ray scan).
- `ExportWorkerRealTests` → **4/4** (SQ, P1 miter, P3 cope, failed-stock).
- `rg "Occt.NET|NativeLoader" src tests` → **comments only** (dependency-rule notes and one
  historical 7.9 note); no code or package reference.

## Resume fixes (2026-11-12)

- **Square/rect parametric regression fixed.** `ParametricSection.MidEvaluation` unit-normalized
  the evaluated POINT as well as the normal, so every plane offset became a unit-vector dot
  product (0.36 instead of 20.000). The square tube then failed `TryPlaneBody` and fell back to
  the 360-ray scan (29 s/part). Removing the point normalization restores
  `sectionSource=parametric`; the 19-part SQ job nests in **1.7 s** and `plan.json` is
  byte-identical to the Occt.NET baseline (`6ee485e3…`).
- **Sigma bounded.** A 24-ray multi-interval probe rejects a section as soon as one ray shows
  more than two material transitions (a single-interval tube cannot). Sigma now fails with
  `section is not a closed single-interval tube` in **~45 s** instead of timing out at 240 s;
  all **6/6** `ParametricPipeTests` pass.
- **Worker path.** `WorkerPathResolver` finds the `net10.0-windows` worker;
  `WorkerPathResolverTests` pins it.

## Ray-fallback stalls (2026-11-13, second pass)

The full CAD gate kept ballooning past 45 minutes. Two independent causes, both in the
360-ray fallback where a call costs **up to 450 ms/ray** (so one scan = 160–240 s):

| Cause | Evidence | Fix |
|---|---|---|
| **Sigma** (T-slot) | 257 faces / 151 cylinders; scan took 190–240 s to conclude "not a tube" | Face-count topology screen (`MaxSectionFaces = 64`) refuses it in **~1 s** with `cannot be laser cut`. Supported fixtures are 6–18 faces. |
| **IGES rejected by the parametric reader** | Surface types are not portable: the same Ø32 pipe is `Cylinder`+`Plane` as STEP and `SurfaceOfRevolution`+`BSplineSurface` as IGES — identical normals, identical length | The face census now classifies by **measurement**: plane by enum or flat fit (0.05 mm residual); cylinder by radial-normal axis + perpendicular distance to that axis line (`InspectRadius` casts to `Geom_Circle` and throws on a revolution surface) |

Results: **IGES pipe 240 s → 260 ms**, `ROUND`, length `682.000` — identical to STEP.
Sigma refused in ~1 s. `ExtentIdentityTests` 5/5, `ParametricPipeTests` 6/6 (11 tests in **5 s**).

**Remaining gap (this is what still makes the full gate long):** IGES **square/rect** fixtures
(18 faces, flat sides as `BSplineSurface`, corners as revolution bands) are still rejected by the
parametric reader and fall into the ray scan — measured at **28–95 s in `centre-offset` alone**,
then a full 360-ray sweep. Fix direction: let `TryPlaneBody`/`TryRoundBody` consume the
geometry-classified census instead of requiring enum cylinders, and treat the corner fillets as
non-body. Until then, run IGES-related classes separately and prefer STEP fixtures for acceptance.

## Cope end profiles (2026-11-13)

**Defect:** a cope end is a saddle stitched from **Cylinder** patches, not a plane. The recogniser
plane-fitted those patches, which put the cut plane ~11.5 mm inside the material at both ends of
P3. The end profiles therefore claimed 23 mm of phantom material
(`span + maxR − minL = 813.587` vs the measured `790.569`), the nester reserved clearance that
could not be paid, and the **whole 32×2 job aborted** with
`'P3-32x2-TubeProfile#1' starts at 0.000 mm … before the start clearance`.

**Fix** (both halves driven by the true surface type, never a plane fit):

| Half | Before | After |
|---|---|---|
| Admission | only plane-fittable near-end faces admitted → **1 of 3** cope patches | a face localised at an end is a cut candidate even when it cannot be plane-fitted → **3 of 3** |
| Measurement | profile solved against the fitted plane → `A min=-11.509`, `B max=+11.509` | profile **sampled from the patch surfaces**, binned by θ → `ProfileKind=BOUNDARY`, `A min=0.0000`, `B max=0.0000` |

Results: derived extent **790.5694 = measured span exactly**; the 32×2 job nests
**5 parts on 1 stock in ~1.9 s** (was an abort); `ExtentIdentityTests` **5/5**;
`ParametricPipeTests` **6/6**; SQ `plan.json` still byte-identical (`6ee485e3…`).

**New invariant test** (`tests/TPNA_V2.Geometry.IntegrationTests/ExtentIdentityTests.cs`):
`span + maxR − minL` must equal the edge-sampled span for every part, and a saw-trimmed end must
never report material outside its datum (`L ≥ ~0`, `R ≤ ~0`). This is the cheapest test that
separates a real profile from a fitted plane on a non-planar end.

**Sigma is out of scope by product decision:** a sigma profile cannot be laser cut, so it is not a
supported family. The bounded multi-interval rejection stays (it fails closed with a named reason),
but no fixture acceptance depends on it.

## Section-by-contour recognition (A7), phases A–E — 2026-11-14

The ray fallback is gone from every measured path. This is the change that took the full CAD gate
from **45+ minutes to 63 seconds**.

**What it is.** `TechnicalDrawing.CreateSection` cuts the solid with a plane perpendicular to the
stock axis at mid-span; `CopyPolylines` turns the cut into polylines; `SectionContourMath` stitches
them into loops by endpoint identity, normalises winding from signed area and containment, and
resamples into the same 360-sample θ basis the ray scan uses. `ContourSectionReader.TryClassify`
then maps the loops onto the existing `ParametricSection` contract: ROUND / SQUARE / RECT / and
**multi-interval by loop count** (>2 loops = a section the single-wall tube model cannot represent).

**Where it sits in the recogniser's order** (`PartRecognizer.Observe`):

```
import
  → face census          ParametricSectionReader.TryRead          ~1–15 ms    [first, unchanged]
  → CONTOUR              ContourSectionReader.TryRead/TryClassify 6–1900 ms   [new, second]
  → face-count screen    faces > MaxSectionFaces (64)             µs          [unchanged, third]
  → ray fallback         DetectAxis / CentreOffset / ScanSection  seconds–minutes [unchanged, last]
```

The census keeps first refusal deliberately: it is the established, heavily-tested STEP path and
costs 1–15 ms, so every STEP fixture keeps its exact measured numbers and its `sectionSource=parametric`
/ `faces=` / `method=parametricBodyCoverage` evidence byte-for-byte. The cut is confined to parts the
census cannot read and to parts the ray fallback would spend minutes on.

**Measured (`32f249e`, Release, worker rebuilt first).**

| What | Before | After |
|---|---|---|
| Full `Geometry.IntegrationTests` | 45+ min | **63 s** — 115 total, 114 passed, 1 known pre-existing failure |
| IGES 45×45×2 nest (1 stock, 4 parts) | 28–95 s *per station* in `centre-offset`, then a 360-ray sweep | **1.42 s end-to-end**, `stocks=1 unplaced=0 blocked=0 review=0`, 28.1 % |
| IGES Ø32 pipe recognition | 240 s | 260 ms (`ROUND`, `682.000`, identical to its STEP twin) |
| Sigma refusal (257 faces) | 190–240 s | ~1 s (face-count screen; the cut's own verdict is 6 loops in 0.6–1.9 s) |
| SQ `plan.json` | `6ee485e3…` | `6ee485e3…` **byte-identical** |

Slowest single test in the gate: 12.9 s
(`ExportWorkerRealTests.The_worker_exports_two_placements_into_one_step_stock`) — so a future
regression is measurable against a known number.

**A second cause worth recording (`b992c9c`).** Beyond the contour work, the IGES square/rect census
failures had their own root cause: the flat-fit fallback in `ClassifySurface` (reached only for IGES,
whose saw-cut planes arrive as `BSplineSurface`) canonicalised the fitted **normal** but stored the
offset computed from the **unflipped** normal. Because `Canonical()` flips a normal whose dominant
component is negative, `(n, d)` then described a different plane, and `TryPlaneSection` read a span
containing the part's axial *length* instead of the wall — four approved IGES 40×40×4 fixtures
measured **2036 × 4636 mm**. Fixed inside `TryFlatFit`, before `d` is computed. Consequence for the
contour path: it is now taken **less** often than when it was written.

**What was retired: nothing, and the audit says why.** A disposable probe (`scratch/phase-e-probe`,
untracked, since deleted) replayed `Observe`'s ladder over all **44** fixture files
(`TestFiles/*/naming/{STEP,IGES}`), forcing both cheap readers on every part:

| First stage that ends the part | Files |
|---|---:|
| 1 — face census accepts | **36** (all four IGES groups included) |
| 2 — contour accepts | **0** |
| 3 — face-count screen (257 > 64) | **8** (sigma, both formats) |
| 4 — `HasMultipleMaterialIntervals` reached | **0** |

- `MaxSectionFaces` — **reachable, and now responsible for 8 of 44 fixture files.** Keep.
- `SolidMeasurement.HasMultipleMaterialIntervals` — **reachable in principle** (a ≤64-face part that
  both cheap readers refuse falls straight into it), **reached by no current fixture**. It is the last
  cheap refusal before 2 × 360-ray sweeps at up to 450 ms/ray, so it is a guard rail for unseen
  input, not dead code. Keep.
- `ContourSectionReader.Approximate` / `SamplesPerCurve` — both used at the call site. Keep.
- `sectionSource=contour` / `method=sectionCut` / `censusReason` evidence tokens — still emitted,
  still accurate; **unobserved in production** until some part reaches stage 2 (none does today).
  Their wording is unchanged and remains correct for the first part that gets there.

Where both readers accept, they agree: worst census-vs-contour delta **6.6E-03 mm** on the round
pipe (31.9934 vs 32.0000 — inside the 0.05 mm dimension screen) and **≤2.8E-14 mm** on every
square/rect.

**What remains unverified (do not over-read this section).**

- ~~**The contour accept branch has no committed test.**~~ **CLOSED (2026-11-14, `09cacbc`).**
  Phase E's audit found nothing in `tests/` called `ContourSectionReader.TryRead` on a real solid —
  `ContourSectionReaderTests` exercises `TryClassify` against hand-built contours only, and the
  integration test that once pinned `sectionSource=contour` was relaxed in `2f30ce7`. The CAD half was
  proved solely by a disposable scratch probe. `ContourSectionTryReadTests` now pins it permanently:
  six cases over real STEP **and** IGES solids (round pipe, square tube with R4/R2 fillets,
  rectangular with unequal axes, and sigma refused by loop count), with the cut required to agree with
  the face census within 0.02 mm. **Mutation-checked** — degrading `SamplesPerCurve` 64 → 4 makes the
  Ø32 pipe classify as `RectangularTube` and two cases fail, so the tests are not vacuous.
- **The contour path is now rarely taken.** After `b992c9c` fixed the IGES flat-fit offset the census
  accepts 36 of 44 fixture files at the first stage; the contour cut accepts **0**. It is a live
  safety net with no current customer. That is the right shape for a fallback, but it means any future
  regression in the cut will be found by `ContourSectionTryReadTests` rather than by a production job.
- **Coped and mitered stations were never section-probed.** The cut is taken at mid-span,
  deliberately away from the outer 25 % of the span where miter/cope live, so the contour path says
  nothing about end geometry. PIPE's cope still goes through the end classifier, unchanged.
- **Shapes nobody has measured.** All conclusions above are over five fixtures (pipe, square 40,
  square 45, rect 60×40, sigma). A hexagon, an oval, an open section or a multi-cavity extrusion has
  never been through either reader; the loop-count and corner-radius rules are calibrated on the
  fixtures listed and nothing else.
- **`HasMultipleMaterialIntervals` is reached by no fixture** (0 of 44). Kept deliberately: it is the
  last cheap refusal before two 360-ray sweeps at up to 450 ms/ray, and it guards input nobody has
  seen. "Unreachable by the current fixtures" is not "dead code".
- **One stale comment.** `ContourSectionIntegrationTests.cs:255` still says "phase E removes the
  screen that follows it". Phase E kept the screen — see `MaxSectionFaces` above. Left in place
  because editing a test comment in a cleanup phase buys nothing; fix it when that file next changes.

**Superseded:** the "Remaining gap" note in *Ray-fallback stalls* above (IGES square/rect rejected by
the parametric reader and falling into the ray scan) and the *Not done* item 1 below. The IGES
square/rect gap is closed and the full Geometry gate is now a 63-second run, not a 45-minute one.

## Not done / known broken on this branch

1. **Full Geometry suite — DONE 2026-11-14** (`32f249e`): `Failed! - Failed: 1, Passed: 114,
   Skipped: 0, Total: 115, Duration: 1 m` in **63 s** wall clock. The one failure is
   `IsolatedWorkerRealTests.ProseJunkStepIsHandledInsideTheChildProcessOnly` (expects
   `WorkerCrashed`, gets `LoadFailed`) — reproduced with phase D's changes stashed, so it predates
   this work; its assertion was deliberately not weakened. Fast suites on the same commit: Domain
   **153**, Import **50**, CLI **52**, Isolation **68**, Desktop **37**, all green.
2. **P8 acceptance not run yet:** `bash tools/publish-desktop.sh`, temp-copy `--selftest` /
   `--smoke`, and the four fixtures through the published app. PIPE's stock must re-read as
   5 solids with zero pairwise common volume.
3. **Merge/tag pending** until 1 and 2 pass; `master` stays at `a6f8511`.

## Findings to carry into the remaining phases

- **Cylinder axis point:** `p − r·n` is only on the axis for an outward normal; an inward band lands
  `2r` away. Use the circumcentre of three `EvaluateFace` points (implemented).
- **No vertex-point accessor:** `vertex.GetBoundingBox()` midpoint reproduces P1's vertex-only 650.000.
- **No 12-coefficient transform setter:** the frame is decomposed to axis + angle for
  `ShapeTransform`; verified through `ToGpTrsf().Value(r,c)` before transforming.
- **`SurfaceType == Plane` is a behaviour change:** the 7.9 `DownCast` treated every cut face as
  planar. The port keeps the fit-based admission and carries the true surface type + residual as
  evidence; P3's cope must stay `Observed`, not `REVIEW_REQUIRED`.
- **Classifier cost:** ~0.12 ms/call on a bored solid (P0 measured 0.02 on a box), so a full 360-ray
  scan is 15–60 s. Round pipes take the parametric path, so current gates pass; budget for it in P3/P6.
- **IGES ladder:** `2e-4 → 5e-4 → 1e-3`, accept only `closed && valid && |V| > 1`.
- **Disposal:** `ImportedSolid`/`ExportPartOutcome` own roots and dispose once; the intermediate
  pre-centring `Transformed()` handle is currently not disposed (ownership unverified — one handle per
  placement).

## Resume order

1. ~~Read the full Geometry gate result~~ — **DONE 2026-11-14**: 115/114/1 in 63 s (see *Not done* 1).
2. `bash tools/publish-desktop.sh`; copy `publish/` to `%TEMP%` and run `--selftest`, `--smoke` on
   SQ, then the four fixtures; check PIPE's 5 solids. **Still open** — the desktop/publish path has
   not been re-run since the .NET 10 retarget and the contour work.
3. ~~Re-run fast suites~~ — **DONE 2026-11-14**: Domain 153, Import 50, CLI 52, Isolation 68,
   Desktop 37, all green.
4. Promote the phase E reachability probe into the suite as a real `ContourSectionReader.TryRead`
   agreement test — the contour accept branch currently has no committed coverage (see *What remains
   unverified*).
5. Tag the branch (`v0.6-occtsharp`), then do NOT merge to `master` until 2 is green.
