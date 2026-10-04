# TPNA_V2 — New-Fixture Real CAD Validation (45×45×2 square, 45×45 sigma, 32×2 pipe)

Status: **DELIVERED, STOPPED FOR REVIEW** — nothing committed.
Scope: owner-approved fixture directories inspected in place; recognition run through the
production isolated worker (child process); all changes uncommitted.

---

## 0. Executive summary

| Family | Recognition | Grouping | Ends (vs cutting list) | Verdict |
|---|---|---|---|---|
| Square 45×45×2 (SQ45 P1/P2) | `SQUARE 45.000×45.000 wall 2.000/2.000` from geometry | P1↔P2 **grouping fixed in the correction pass** (§10.1: the 0.72 mm corner difference was a measurement artifact; both parts are now `Equivalent` at the unchanged 0.1 mm rule) | `SimpleEndCut(45)` both — matches CSV saw 45/45 | **VERIFIED** (family/dims/lengths/ends/grouping) |
| Round pipe 32×2 (PIPE P1/P2) | `ROUND 31.996×31.996 wall 2.000/2.000` from geometry | P1↔P2 `Equivalent` (cross-batch mechanics pass) | **`SimpleEndCut(45.000)` both ends after the correction pass** (§10.3); CSV saw 45/45 | **VERIFIED** (family/dims/grouping/ends); P1 length 682 = CSV after §10.2 |
| Round pipe coped (PIPE P3) | **FAILED** — `WorkerTimeout` ≥180 s (both formats) | — | CSV: `coped R16mm x2` | **FAILED** (measurement cost on saddle geometry) |
| Sigma 45×45 (SIG P1–P4) | **REVIEW** — `MeasurementFailed`, "not a closed single-interval tube/pipe" | never merged with anything (no identity minted) | miter 45 measured, but the part result is review-only | **REVIEW** (safe rejection; never a fabricated tube) |

Baseline before fixes silently **false-verified** all 8 sigma files as `RECT 15.06×15.63
wall 2.5/2.0` tubes (`definition=yes review=none`) and buried the pipe under
`ProtocolFailed`/wrong-axis garbage. Both failure modes are now explicit and evidence-carrying.

**Popup status: OPEN** (unchanged; see §9). Vendor popup internally suppressed: **NOT
demonstrated**.

---

## 1. Inventory and expected results

All three directories contain per-part SLDPRT/SLDASM SolidWorks originals (NOT modified,
not used as inputs), a `naming/PartTable.csv` cutting list, and STEP + IGES exports per
part (one solid per file). STEP files declare `SI_UNIT(.MILLI.,.METRE.)` — millimetres;
measured results are already mm (no normalization applied). Every part has exactly one
STEP + one IGES counterpart — no missing, duplicate, or ambiguous file/row associations.

Canonical CAD inputs (SHA-256, size bytes) — all approved and recorded in the additive
manifest `docs/TPNA_V2_Phase01_Fixture_Manifest_v2.csv` (18 rows, same schema as the v1
manifest; existing fixture IDs untouched):

**45x45x2SquareTubeFrame** — CSV: Profile `45x45x2`, P1 qty 2 L=345 saw 45/45, P2 qty 2 L=495 saw 45/45.

| File | Bytes | SHA-256 |
|---|---|---|
| naming/STEP/P1-45x45x2.step | 53132 | `fedfa66f7195c1b839b477633901146540b7eba9518a1b5ba8e6aa52cf97a713` |
| naming/IGES/P1-45x45x2.igs | 117178 | `03974687bf87222554725f9d537b31cc2977189da02a38534ffc0daff276836c` |
| naming/STEP/P2-45x45x2.step | 53001 | `c41ef7e693ac71a77222e7ca0267432c14840fb051d095054fc14f7ed96be4c4` |
| naming/IGES/P2-45x45x2.igs | 117178 | `ca8fd381cf2892276f8285bfd415429ffb30d4c3d11fd5cf921d64b9dededa4f` |
| naming/PartTable.csv | — | `94f378f469763e13a20c09db5f4bdd738d7d7f607077f7e30e26dbe14ce5e7a6` |

**45x45SigmaProfileFrame** — CSV: Profile `45x45-S`, P1 qty 1 L=445 saw 45/45, P2 qty 1
L=245, P3 qty 1 L=445, P4 qty 1 L=245. Native filenames ("T-SLOT ALUMINUM SIGMA …")
confirm the T-slot interpretation; no wall/internal-contour values were assumed from the
folder name.

| File | Bytes | SHA-256 |
|---|---|---|
| naming/STEP/P1-45x45-S.step | 794124 | `19d10264b54858e84a4f8f425fa585ec5fa9d4817322ae1b535289753601b3e5` |
| naming/IGES/P1-45x45-S.igs | 1876078 | `d2270474c88d868aeaf1b0385e730aab400f45306a8f3a16290b6793a8ff7e13` |
| naming/STEP/P2-45x45-S.step | 797102 | `d49f3546bbd69b85c1aff1fb96d20b53adab06b785220eab21aa129f62534fcc` |
| naming/IGES/P2-45x45-S.igs | 1879112 | `663d454b98064bde4043a77e5dcd24689565642a0f1197d245a4f55cdb317ce0` |
| naming/STEP/P3-45x45-S.step | 795982 | `f461afa0283361eb83b5f45ac7960fd676551d3f11ddd25b00b7b53f18c459d5` |
| naming/IGES/P3-45x45-S.igs | 1879112 | `51048d3b33e10741662aa5981bbefc0a0d93d5f1c6ff61acc7ae523a6b60553a` |
| naming/STEP/P4-45x45-S.step | 793755 | `c67577550b26a8ff7726bb49ae1ae5fe2f8d0a9780702387b581d1cee4f15612` |
| naming/IGES/P4-45x45-S.igs | 1877882 | `3cb672cd809ea0645c03edb61d486714dcc2203f4a4abf0be6d34ec86ef02fe1` |
| naming/PartTable.csv | — | `386a444cdcefa4de11f1d42241210f4cc0faac2990faadadd392b222266d4384` |

**32x2TubeProfileFrame** — CSV: Profile `32x2-TubeProfile`, P1 qty 2 L=682 saw 45/45, P2
qty 2 L=482 saw 45/45, P3 qty 1 L=790.6 **`coped R16mm x2` both ends** (fish-mouth saddle,
R16 = half of Ø32 — recorded verbatim; end expectation UNKNOWN, not invented).

| File | Bytes | SHA-256 |
|---|---|---|
| naming/STEP/P1-32x2-TubeProfile.step | 20717 | `19306a76727c3d542c1d1c9eaf114d471bc2c60a054c33c304cf67653741eb6c` |
| naming/IGES/P1-32x2-TubeProfile.igs | 72980 | `2743aba5f29c6b54a3cd72fc125da054995042551cac720be4a971c0b449d99b` |
| naming/STEP/P2-32x2-TubeProfile.step | 20870 | `bf2cbc664e4f58e2e5af161f0a403f8d1d600d5b5f3baa91c10f00247360ed30` |
| naming/IGES/P2-32x2-TubeProfile.igs | 72980 | `bb52d99beecd8046e3ccba3adbde1395cc0ed434de6a734b3749d6f1aeb4cefa` |
| naming/STEP/P3-32x2-TubeProfile.step | 67598 | `86608efad8219f30bc2903c4ee043a77bc2dd1fed0bdd60cfdd897ae539886c6` |
| naming/IGES/P3-32x2-TubeProfile.igs | 124230 | `52710a83a78bb696cb4450865a7bc6a371d04e5b93ac74f58f5f5640dc72f6f9` |
| naming/PartTable.csv | — | `b58c4195bd4c874f6b71dd323a86d993a03f5a6872684f9d4cb4443663af74e2` |

Manifest ID semantics: rows are **source files** (`Group/Part/Format`); part-definition
IDs in recognition requests are caller-owned and format-tagged (e.g. `SQ45/P1@STEP` vs
`SQ45/P1@IGES`) so STEP/IGES alternatives never collide or double-count a request.

## 2. Baseline (before fixes) — recorded per file

Via the production `IsolatedPartRecognizer` (real worker, file protocol; fixtures never
loaded in the parent). Full raw dump: scratch logs (disposable).

| Group | Files | Baseline result |
|---|---|---|
| SQ45 | 4 | `Observed SQUARE 45.000×45.000 wall 2.000/2.000`, lengths 345.000/495.000, `SimpleEndCut(45)` both, prismatic, contour identity — **already correct** |
| SIG | 8 | `Observed RECT 15.06×15.63–15.90 wall 2.53/2.02`, `definition=yes review=none` — **FALSE VERIFICATION**: T-slot silently mapped to a rectangular tube with fabricated wall semantics and wrong dimensions (deterministic, STEP≡IGES) |
| PIPE P1/P2 | 4 | `ProtocolFailed InvalidSectionPayload` (wall=0) — degenerate section payload; axis = `voteWeight=0` fallback X, measured "length" 32 mm (the diameter!) |
| PIPE P3 | 2 | `WorkerTimeout` ≥180 s (both formats) |

Units: all STEP files declare millimetres; IGES measured values agree with STEP to
~1e-6 (format-independence measured: max deviation 0.0000 mm on identical parts).

## 3. Geometric design decisions (focused, evidence-driven)

1. **Per-ray material-transition counts** (`SectionScan.TransitionCounts`, cap 3 = "3+"):
   the topological evidence the single-interval width model cannot express. Width
   semantics untouched; counts ride as evidence.
2. **Profile-support gate** (`PartRecognizer.UnsupportedProfileReason`): a section whose
   rays are not all single-interval (or whose dims/walls are degenerate) returns
   `MeasurementFailed` with the precise reason and histogram — never a fabricated
   verified profile. Sigma goes to review; nothing sigma-derived reaches nesting.
3. **Axis detection extent cross-check**: planar pair-votes alone give zero or wrong axes
   for cylindrical stock (pure cylinder: `voteWeight=0`, V-miter end faces cross to a
   direction *perpendicular* to the true axis with area² weight — both observed). The
   stock axis is now the direction of maximum extent when the vote axis measures shorter.
   A cylindrical-surface axis API was tried and REMOVED: Occt.NET's mixed-mode
   `DownCast`/axis chain native-faulted (uncatchable AV) — documented in code.
4. **Thin-sliver rescan**: rays that find fewer than two boundaries re-scan at 0.2 mm —
   the 1 mm march skipped near-tangent wall slivers on the pipe (54/360 rays of sentinel
   garbage). Good rays are untouched.
5. **Degenerate measurement → `MeasurementFailed`** with raw values (previously the
   validator rejected the payload as `ProtocolFailed`, blaming transport for measurement).
6. **Frozen rules preserved**: 0.1 mm contour threshold, 0.05 mm dimension rule, 360-ray
   representation, no fixture-name/dimension hard-coding. Where the rules cannot verify
   an owner expectation (§6), the safe outcome stands and the decision is escalated.

## 4. Per-fixture outcomes

See §0 table. Length evidence vs cutting list:

- SQ45 P1 345.000 ✓ CSV 345; P2 495.000 ✓ CSV 495 (±0.000).
- PIPE P2 482.000 ✓ CSV 482. **PIPE P1: measured 650.000 vs CSV 682** — the two 45°
  miters face each other and the vertex span loses one miter depth (Ø32); cutting-list
  length semantics for opposed miters are UNKNOWN — recorded, not invented.
- Sigma lengths 445/245 measured as evidence on the review results; not promoted to
  domain values (review-only).

## 5. Square-versus-sigma discrimination evidence

Both files have the same nominal outer 45×45 and are separated by topology, not by
name or dimension:

- Square: `scan[mid]: transitions [2]=360` — every ray crosses exactly one wall interval.
- Sigma: `[2]=112 [4]=92 [6]=156` of 360 (full-count measurement) — T-slot topology:
  rays cross 1/2/3 material intervals. The 360-ray width representation alone cannot
  prove contour identity here (it silently collapsed to first-interval edges + 60 mm
  sentinels — the pre-fix false verification). Sigma never mints a contour identity;
  square keeps its verified one; `ContourEquivalence.Compare(SQ45, SQ40-old)` = `Different`
  (the old 40×40 job stays separate).

## 6. Square45 P1↔P2 grouping — expectation mismatch (owner decision required)

The cutting list treats P1/P2 as one `45x45x2` stock profile ("compatible parts must
group"). Measured: the two files differ **only in corner treatment** — max deviation
0.719 mm inner / 0.410 mm outer, confined to the four corner ray-zones (4-fold
symmetric at rays ±45°±5°; flat sides identical; p50 = 0.000). Under the frozen 0.1 mm
working contour threshold the pairwise relation is `Different` and the safe outcome is
separation (asserted in
`Square45LengthsFollowCuttingList_CornerVarianceKeepsPartsApartUnderFrozenTolerance`).
Raising the threshold is explicitly out of scope. **Decision needed**: either the source
parts are not the same stock (corner radii differ by design), or a corner-insensitive
stock-profile rule must be ratified as a product rule change.

## 7. Pipe verification and cross-batch results

- STEP and IGES both verify `ROUND 31.996–31.996 / 31.992 wall ≈2.000` (within the
  0.05 mm rule of Ø32/2) with `[2]=360` clean rays after the axis + sliver fixes.
- Cross-batch mechanics pass on the pipe family: separate calls → `Equivalent`; reversed
  order → `Equivalent`; part added later → full-set re-group `Equivalent`.
- STEP/IGES alternatives verify under distinct request IDs with `Equivalent` contours
  (both families; measured format deviation 0.0000 mm).
- Ends on curved pipe geometry return `ReviewRequiredEndCut` (never a fabricated angle);
  the CSV 45/45 expectation gap is recorded. PIPE P3 (coped R16 saddles) fails with
  `WorkerTimeout` — see §8 blockers.

## 8. Commands, tests, blockers

Commands:

```
dotnet test tests/TPNA_V2.Geometry.IntegrationTests/TPNA_V2.Geometry.IntegrationTests.csproj -c Release --filter "FullyQualifiedName~NewFixtureRealTests"
dotnet test TPNA_V2.sln -c Release
```

Focused new-fixture tests (12, real-file through the isolated worker):
**12/12 passed, exit 0** (`Duration: 5 m 47 s`).

Full solution regression — **194/194 passed, exit 0, no skips** (intermediate total after the
first pass; superseded by the final 202/202 in §11):

| Suite | Result |
|---|---|
| TPNA_V2.Domain.Tests | 56/56 |
| TPNA_V2.Recognition.Isolation.Tests | 59/59 (incl. 35 protocol + 24 launcher) |
| TPNA_V2.Geometry.IntegrationTests | 79/79 (67 pre-existing incl. RECT P6 + 12 new real-file), 30 m 04 s |

Real-file tests are reported separately from synthetic rule tests: the 12 new tests
(`NewFixtureRealTests`) all recognise through the production isolated worker; the
synthetic protocol/launcher rule tests remain in the Isolation suite.

Changed files (all uncommitted):

- `src/TPNA_V2.Geometry/Recognition/SolidMeasurement.cs` — counts, fine rescan, axis
  extent cross-check, `DominantExtentAxis`/`ProjectedExtent`, sigma policy comment.
- `src/TPNA_V2.Geometry/PartRecognizer.cs` — transition evidence, profile-support gate,
  degeneracy mapping, phase-timing diagnostics on stderr (bounded, drained).
- `tests/TPNA_V2.Geometry.IntegrationTests/NewFixtureRealTests.cs` — 12 real-file tests
  (expected values from folder nominals/cutting lists only).
- `src/TPNA_V2.Domain/TPNA_V2.Domain.csproj` — **pre-existing break repair** (not part of
  the geometry work): the earlier IVT retighten dropped
  `InternalsVisibleTo("TPNA_V2.Domain.Tests")`, which the uncommitted Domain.Tests sources
  (dated 2026-09-28) rely on and which ContourIdentity's own doc comment sanctions;
  without it the whole Domain.Tests project fails to compile and blocks the required
  full-solution run. One line restored, production behaviour untouched, both IVT entries
  now present.
- `docs/TPNA_V2_Phase01_Fixture_Manifest_v2.csv` — additive manifest extension.
- `docs/TPNA_V2_NewFixture_Validation_Report.md` — this report.

Remaining blockers:

1. **PIPE P3 coped ends**: measurement exceeds the 180 s worker budget (hang localized
   after import: `import done 674ms`, then section-scan cost on saddle-face geometry).
   Explicit `WorkerTimeout`, termination confirmed, no fabricated results. Needs either a
   faster classification strategy or a per-file budget decision.
2. **SQ45 P1↔P2 grouping** — §6, owner decision.
3. **PIPE P1 length semantics** (650 vs CSV 682) and **pipe end classification**
   (review vs CSV miter) — recorded deviations; cutting-list semantics for opposed
   miters/curved ends UNKNOWN.
4. Sigma reliable recognition NOT implemented (safe review rejection) — a real sigma
   contract would need dimension semantics (slots, orientation) that the owner has not
   defined; inventing them is out of scope.

## 9. Git status and popup observations

- Point-in-time (2026-10-03): HEAD `f4eee95` (unchanged); **25 uncommitted entries**, nothing committed, nothing
  stashed. New untracked artifacts from this task: the three fixture directories under
  `TestFiles/` (owner's CAD, deliberately not committed), `docs/TPNA_V2_NewFixture_Validation_Report.md`,
  `docs/TPNA_V2_Phase01_Fixture_Manifest_v2.csv`, and `scratch/` (disposable probe
  `scratch/fixtureprobe` + its raw baseline dumps; the desktop-isolation probe
  `scratch/desktopiso` from the separate, still-incomplete isolation experiment). Nothing
  under `scratch/` is part of `TPNA_V2.sln`.
- Checkpoint status (2026-10-04): the entries above, except `scratch/`, are included in the
  checkpoint commit prepared that day; the owner approved the three fixture directories for it
  (approval of a fixture is not a claim of recognition or placement support). `scratch/` stays
  local and uncommitted.
- Popup watcher (read-only `EnumWindows`, pre-launch) observed 7 worker-owned
  `Comet_PopupWindow` instances during the baseline session (one per long-lived worker,
  11:25–11:31) — the known vendor behavior. **Popup remains OPEN**; this task performed
  no popup workarounds. Distinction preserved: *"window not created"* ≠ *"window isolated
  from the active desktop"* — the separate desktop-isolation experiment's own status is
  incomplete/unintegrated (historically reported partial observation: windows were created on
  the private desktop and none on the active desktop during isolated runs; no logs were retained
  in the repository, so this is unverified; the experiment is not integrated and is not claimed
  here as a fix).

---

## 10. Correction pass (2026-10-03) — targeted investigation after the validation task

Investigated with a disposable child-process probe (`scratch/geomprobe`, internal watchdog,
proven-safe OCCT APIs only — the removed cylindrical-axis chain is not used). Every
"before" number below was produced by that probe on the approved fixtures.

### 10.1 SQ45 P1↔P2 corner difference — MEASUREMENT ARTIFACT (was: apparent 0.72 mm)

Independent geometric evidence — the source geometry is IDENTICAL:

| Evidence | P1 | P2 |
|---|---|---|
| STEP `CYLINDRICAL_SURFACE` radii (file-declared) | 4× 4.000000000000004, 4× 2.000000000000002 | 4× 4.000000000000002, 4× 2.000000000000002 |
| flat-side widths (measured) | outer 45.0000 / inner 41.0000 | outer 45.0000 / inner 41.0000 |

Method sensitivity (same part, same probe):

| Comparison | max outer dev | max inner dev |
|---|---|---|
| production 360-ray/1.0 mm, COM-line origin: P1 vs P2 | 0.4101 | 0.7150 |
| 720-ray/0.25 mm, **section-centre origin**: P1 vs P2 | **0.0355** | **0.0569** |
| P1 vs its own translated copy (5,−3,2) | 0.7008 | — |
| P1 vs its own rotated copy (37°) | 0.7194 | — |
| STEP vs IGES of the same part | 0.0000 | 0.0000 |

A rigid part cannot have two profiles, so a 0.35–1.15 mm spread on the SAME part is a
measurement effect. Mechanism: the 360-ray profile was taken about the COM line, which on
these mitered parts sits **1.0–2.0 mm off the section centre** (measured com-line offsets:
P1 1.0128 mm, P2 0.6748 mm), and the corner-zone crossings are origin-sensitive there.

**Correction applied** (`CentreOffset` + section-centre scan origin): the profile is now
measured about the section centre (cheap 36-ray estimate, applied to both stations, offset
reported as evidence `scanOrigin=sectionCentre comLineOffsetMm=…`). Result: **P1 vs P2 =
0.0000 mm → `Equivalent`** at the UNCHANGED 0.1 mm threshold — grouping now works, no
threshold change, no corner zone ignored. A sub-grid flip localization was added first
(`LocateCrossing`); it did not move the values (documented) and is kept because it removes
bracket ambiguity on grazing rays.

Classification: **B — sampling artifact** (not modelled geometry, not insufficient evidence).

### 10.2 PIPE P1 length 650 vs 682 — ALGORITHM DEFECT (vertex-only axial extrema)

| Measurement | P1 STEP | P1 IGES (same part) |
|---|---|---|
| vertex-only span (before) | **650.000** | **682.000** |
| edge-sampled span (after) | **682.000** | 682.000 |
| exact `BRepBndLib` box | 695.577 (conservative: the STEP end face is a Bezier patch) | 682.384 |
| end-plane axis crossings | −325.35 / +325.35 → 650.7 apart | same |

The mitered end's axial extremes lie in the INTERIOR of its boundary ellipse; the STEP
export's end face carries only 8 collinear vertices at the ellipse "waist" (the plane's axis
crossing), so vertex-only extrema reported the centreline-ish distance (650 ≈ the 650.7
crossing distance) while the IGES export (256 tessellation vertices) reported the true
occupied extent 682 = the cutting list. Same part, two formats, 32 mm apart ⇒ measurement
defect, not a cutting-list convention. **Correction**: `Stations()` now also samples edge
curves (`VertexStations()` kept for evidence: `lengthMm=682.000 … (vertexOnly=650.000,
edgeSampled=682.000)`). No domain length convention was introduced.

Rotated geometry: the former world-axis bounding-box fallback measured **27.4°/34.8° off**
the true axis on 37°-rotated copies; replaced by the vertex-cloud principal direction →
**axis error 0.0000°** and correct spans (682/482) on the same copies.

### 10.3 PIPE miter ends REVIEW_REQUIRED — ALGORITHM DEFECT (vertex-only plane fit)

| File | end-region face evidence (before) | classification |
|---|---|---|
| P1/P2 STEP | area 229.1–229.2, **8 vertices, vertexFit=COLLINEAR (degenerate)** | `REVIEW_REQUIRED` — "no cut face found" (face skipped) |
| P1/P2 IGES | area 229.2, 256 vertices, fit OK (res 7.4e-5…7.7e-3) | `MITER` 45.0000° / 44.9903° |

The STEP miter faces are trimmed faces whose topological vertices are collinear, so
`TryFacePlane` could not build a normal and the face never became a cut candidate.
**Correction**: `TryFacePlane` now fits the plane (PCA) to the face's **boundary samples**
(edge curves, 12 per edge) instead of only its vertices; the planarity gate is unchanged
(residual < 1e-3 plus the surface-type check). Result: **MITER 45.0000° on both ends of all
four pipe files** (STEP and IGES), matching the cutting list's saw 45/45. Nothing was
manufactured where evidence is absent (the gate and the review path are untouched).

### 10.4 PIPE P3 (coped R16) — bounded cost diagnosis, bottleneck located

Phased stderr diagnostics (import / axis / stations / com / centre-offset / scan-mid /
scan-check / classify / ends) with a per-ray progress line, run bounded:

```
[phase] import done 491ms
[phase] axis done 539ms
[phase] stations done 547ms
[phase] com done 552ms
[phase] scan progress rays=60/360 fine=0 elapsed=45321ms
[phase] scan progress rays=120/360 fine=0 elapsed=91445ms
[phase] scan progress rays=180/360 fine=0 elapsed=194051ms
```

**Bottleneck**: point-in-solid classification inside `ScanSection` — ≈0.75–1.7 s per ray
(≈45 s per 60 rays) on the coped solid, versus ≈5 ms per ray on the clean pipe (full 360-ray
scan in a few seconds). `fine=0`: the thin-sliver refinement never engages, so refinement is
NOT the cost. The 180 s worker budget cannot cover ~5–10 min of scanning; per instruction the
timeout was NOT raised and no GPU/pool work was attempted. Outcome retained: explicit
`WorkerTimeout` with confirmed termination and no fabricated result; the localized blocker is
the global-solid classification cost on saddle-face geometry (a local-section or face-local
query would be the prerequisite for any future coped-end support).

### 10.5 Per-part status after the correction pass

| Part | profile | ends | length | grouping |
|---|---|---|---|---|
| SQ45 P1/P2 (STEP+IGES) | VERIFIED `SQUARE 45.000×45.000 wall 2.000/2.000` | VERIFIED `SimpleEndCut(45)` | 345.000 / 495.000 = CSV | **VERIFIED Equivalent** (was Different) |
| PIPE P1/P2 (STEP+IGES) | VERIFIED `ROUND 31.996/31.992 wall ≈2.000` | **VERIFIED `SimpleEndCut(45.000)`** (was REVIEW) | **682.000** (was 650) / 482.000 = CSV | VERIFIED Equivalent |
| PIPE P3 (coped) | not reached | not reached | not reached | FAILED — `WorkerTimeout`, bottleneck §10.4 |
| SIG P1–P4 (STEP+IGES) | REVIEW (unchanged) | review-only | evidence only | never grouped (unchanged) |

Profile verification is reported separately from end verification: a verified section with an
unverified end (the pre-fix pipe) was never reported as nesting-ready; after the correction
pass the pipe's ends are verified too.

### 10.6 Changed files (correction pass, all uncommitted)

- `src/TPNA_V2.Geometry/Recognition/SolidMeasurement.cs` — `EdgeSamples`/`FacePoints`,
  PCA `TryPlaneFit`, boundary-sampled `TryFacePlane`, `VertexStations` + edge-sampled
  `Stations`, `CentreOffset` (section-centre scan origin), principal-direction axis fallback,
  `LocateCrossing`, `FineRescans` counter, bounded scan-progress diagnostic.
- `src/TPNA_V2.Geometry/PartRecognizer.cs` — section-centre scan origin + evidence,
  axial-extent evidence (vertexOnly vs edgeSampled), phase markers for the diagnostics.
- `tests/TPNA_V2.Geometry.IntegrationTests/CorrectionPassTests.cs` — NEW real-worker tests
  (45° miter ends on both formats for P1/P2, P1 length 682 both formats, STEP/IGES parity,
  P2 length).
- `tests/TPNA_V2.Geometry.IntegrationTests/NewFixtureRealTests.cs` — the two pre-fix
  expectations updated with documented independent success expectations
  (`Square45PartsGroup…` now asserts Equivalent; `RoundPipeEndsAreProvenPlanarMiters…`).
- `scratch/geomprobe/` — disposable investigation probe (not in the solution).

### 10.7 Unresolved owner decisions and remaining risks

1. **PIPE P3 coped ends** — measurement cost on saddle geometry; needs a local-section
   method or a per-file budget decision (not a timeout tweak). Lowest-priority blocker.
2. **SQ45 grouping** now passes; the origin sensitivity is fixed for these fixtures, but any
   part whose COM sits far off the section centre (strongly asymmetric cuts) should be
   re-checked — the section-centre estimate is a 36-ray approximation.
3. **`scanOrigin=sectionCentre` changes measured contours** for every part (the fix is
   general, not fixture-specific): the full old-fixture regression is the guard (§11).
4. **Bezier end faces**: the STEP pipe miter faces are Bezier patches and the
   `Geom_Plane.DownCast` planarity signal was observed to return non-null for a
   `Geom_BezierSurface` — classification therefore relies on the boundary-fit residual, and
   the surface-type signal must not be treated as proof on its own (recorded risk).
5. Sigma remains a review-only outcome (unchanged, out of scope).

### 10.8 Regression guard — what the old-fixture suite caught (and the corrections made)

The first full regression after the corrections failed 10 old-fixture tests; all three
causes were over-reaches of the correction itself, fixed before re-running:

1. **Boundary-PCA plane fit alone tilted square-tube miter normals by ~0.12°**
   (SQ P3 45.000 → 45.016°, SQ P7 45.000 → 45.118°, RECT P6 regions 35.862 → 35.850):
   the exported cut-face patch deviates slightly from its ideal plane, which a boundary
   fit sees and the sparse vertex set does not. **Fix**: vertex-based fit FIRST (the
   historical evidence, exact for these faces) with the boundary-sampled fit as the
   fallback when the vertex set is degenerate (the STEP pipe's 8 collinear vertices).
   P3/P7 back to 45.000°, P6 back to 35.862/54.138, pipes stay 45.000°.
2. **A constant (station-independent) centre offset** left the two stations' origins
   ~0.4 mm apart lateral to their true centres when the detected axis carried a small
   tilt (~0.002 rad), pushing the prismatic gate over its 0.1 mm limit on mitered parts
   (P7: 0.128 mm → contour identity lost → grouping tests failed). **Fix**: per-station
   centre estimation. All fixtures back to prismatic (≤ 2e-6 mm).
3. **The axis extent cross-check overrode a good vote axis** whenever the principal
   direction was even marginally longer (a mitered part's vertex cloud skews it by
   ~0.1%), tilting the axis and shifting end angles. **Fix**: gross-error override only
   (principal direction must be > 5% longer — the IGES V-miter pipe case is 21×).
   P3/P7 keep their exact vote axes; the rotated-copy test still measures 0.0000° error.

All three are recorded here because they are exactly the class of mistake the retained
old-fixture suite exists to catch.

---

## 11. Commands and test totals (correction pass)

```
# focused new-fixture + correction-pass suites (real worker, isolated)
dotnet test tests/TPNA_V2.Geometry.IntegrationTests/TPNA_V2.Geometry.IntegrationTests.csproj -c Release \
  --filter "FullyQualifiedName~NewFixtureRealTests|FullyQualifiedName~CorrectionPassTests"
#   -> Passed! Failed: 0, Passed: 20, Skipped: 0, Total: 20, Duration: 13 m 9 s  (exit 0)

# full solution regression (required after a demonstrated correction)
dotnet test TPNA_V2.sln -c Release
#   -> ALL GREEN: exit 0
#      TPNA_V2.Domain.Tests                    56/56
#      TPNA_V2.Recognition.Isolation.Tests     59/59
#      TPNA_V2.Geometry.IntegrationTests       87/87  (41 m 27 s)
#      TOTAL 202/202, 0 failed, 0 skipped

# disposable investigation probe (not part of the solution)
scratch/geomprobe: geomprobe.exe sq45 | pipe | ends <file> | edges <file> | section <file> <frac>
# bounded P3 diagnosis: worker exe --request p3_request.json --response p3_response.json (stderr phases)
```

Evidence retained (logs, not just conclusions), under
`C:\Users\Berke\AppData\Local\hermes\cache\scratch\`: `geom_sq45b.log` (before),
`geom_sq45c.log` (after `LocateCrossing`), `diag_centrefix*.log` (section-centre origin
change + profile comparisons), `p3_stderr2.log` (per-ray cost), plus the fixture-level
`scratch/fixtureprobe/out/*.log` from the validation task.

---

## 12. Test-suite wall-clock profile (2026-10-03)

One TRX-instrumented full run (all green, 202/202) provides per-test durations. The
Geometry suite is 43 m 31 s of the 43 m 40 s total; Domain (0.7 s) and Isolation (7 s) are
negligible. Full analysis, the complete 87-row per-test table, the five largest
contributors, recognition/timeout counts, reusable-vs-fresh classification, the
duplication-removal candidates and the iteration workflow live in
**`docs/TPNA_V2_TestSuite_Timing.md`**.

Headline: **60 % of the suite is one shared fixture batch** — the `RealFixtures.All`
`Lazy` batch of all 26 approved fixtures, charged to whichever test touches it first
(currently `FailClosedTests.Unproven_contour_maps_to_an_explicit_review_reason`,
1577 s). The remaining cost is 41 worker launches (45 file measurements, 15.7 min across
three classes) plus 11 in-process cross-batch scenarios. No timeout waits occur in the
Geometry suite; no duplication is removable from the 26-fixture batch itself (each
fixture is measured once); the safe consolidation candidates are worth ≈3–5 min.
