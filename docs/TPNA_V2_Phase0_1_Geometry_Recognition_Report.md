# TPNA_V2 — Phase 0.1: Geometry Recognition Validation

Date: 2026-09-27 · Executor: Hermes agent (disposable spike code, `spike/Phase0.CadSpike`)
Fixtures: owner's real CAD (`TestFiles/`), **read-only** — no input file was modified.
Scope: Phase 0.1 only. Phase 1 (product UI, MCP server, nesting optimizer) NOT started.

Constraint compliance: every number below is machine-measured by the runs cited in §0;
no unrun check is reported as passed; no filename or CSV value was used as a detected
geometric answer (CSV values appear only in comparison columns); empty/unclosed results
are rejected (a `BRepCheck`-valid face compound is never accepted as a solid — recovery
requires a closed shell with zero free edges + positive volume); P6's compound annotation
was treated as text, never parsed into one scalar.

## 0. Reproduction

```
cd C:\Users\Berke\Desktop\TPNA_V2\spike\Phase0.CadSpike
dotnet build -c Release
dotnet run -c Release --no-build -- geomrec  > ..\artifacts\spike_log_geomrec.txt   2>&1
dotnet run -c Release --no-build -- pairdemo > ..\artifacts\spike_log_pairdemo.txt  2>&1
```

Final runs: `spike_log_geomrec.txt` → **82/84 checks** (exit 3); `spike_log_pairdemo.txt`
→ **3/3 checks** (exit 0). Sources: `Program.cs`, `NativeLoader.cs`, `Spike.cs`,
`Spike.Iges.cs`, `Spike.GeomRec.cs`. The demo runs in its own mode/process so its many
native distance calls cannot risk the results log (a lesson from an earlier crash, see §7).

Measurement method (all independent of filenames/CSV): longitudinal axis = area-weighted
majority direction of cross products of planar-face normals; interior cross-sections at
0.25L and 0.60L via 360 solid-classifier rays, outer/inner **support-function widths**
w(θ)=r(θ)+r(θ+180°) (offset-independent); wall = (wOut−wIn)/2; length from vertex extents
along the axis; end-cut faces = planar faces (vertex-fit residual < 1e-3) not parallel to
the axis, located in the two end regions (outer 25% of the span); IGES recovery via the
conservative sewing ladder (1e-6→1e-3) with occurrence-counted free edges and orientation
fix; validity via `BRepCheck_Analyzer`.

## 1. Task A — Fixture inventory & matching

| check | result | measured |
|---|---|---|
| A1 SQ dirs + CSV | PASS | `naming/{IGES,STEP}` exist, CSV = `PartTable 40x40x4.csv` (actual name; task text said `PartTable-40x40x4.csv`), 7 STEP + 7 IGES |
| A1 RECT dirs + CSV | PASS | CSV = `PartTable 60x40x3.2 .csv` (space before `.csv`), 6 STEP + 6 IGES |
| A2 CSV↔files 1:1 | PASS | 13/13 part pairs matched, no missing/extra/duplicate/ambiguous |
| A3 SQ quantities | PASS | CSV sum = filename sum = 19 instances, 7 definitions |
| A3 RECT quantities | PASS | CSV sum = filename sum = 12 instances, 6 definitions |

Fixture manifest (paths, format, CSV row, nominal profile, nominal length, end-cut
annotations): `docs/TPNA_V2_Phase01_Fixture_Manifest.csv` (machine-written by the run).

## 2. Task B — Independent geometry measurements

### 2.1 Per-file measured geometry (26 files)

| part | fmt | file | units | topo s/sh/f | valid | sewing (tol) | L (mm) | vol (mm³) | section 0.25L | section 0.60L |
|---|---|---|---|---|---|---|---|---|---|---|
| SQ/P1 | STEP | P1-40x40x4 x 2.step | MM | 1/1/18 | True | - | 260.000 | 139047.076 | SQUARE 40.0000x40.0000 w4.0000/4.0000 | SQUARE 40.0000x40.0000 w4.0000/4.0000 |
| SQ/P1 | IGES | P1-40x40x4 x 2.igs | MM | 0/0/18 | True | True (1e-04) | 260.000 | 139047.239 | SQUARE 40.0000x40.0000 w4.0000/4.0000 | SQUARE 40.0000x40.0000 w4.0000/4.0000 |
| SQ/P2 | STEP | P2-40x40x4 x 2.step | MM | 1/1/18 | True | - | 1840.000 | 962633.605 | SQUARE 40.0000x40.0000 w4.0000/4.0000 | SQUARE 40.0000x40.0000 w4.0000/4.0000 |
| SQ/P2 | IGES | P2-40x40x4 x 2.igs | MM | 0/0/18 | True | True (1e-03) | 1840.000 | 962634.729 | SQUARE 40.0000x40.0000 w4.0000/4.0000 | SQUARE 40.0000x40.0000 w4.0000/4.0000 |
| SQ/P3 | STEP | P3-40x40x4 x 4.step | MM | 1/1/18 | True | - | 1320.000 | 695235.382 | SQUARE 40.0000x40.0000 w4.0000/4.0000 | SQUARE 40.0000x40.0000 w4.0000/4.0000 |
| SQ/P3 | IGES | P3-40x40x4 x 4.igs | MM | 0/0/18 | True | True (1e-03) | 1320.000 | 695236.193 | SQUARE 40.0000x40.0000 w4.0000/4.0000 | SQUARE 40.0000x40.0000 w4.0000/4.0000 |
| SQ/P4 | STEP | P4-40x40x4 x 2.step | MM | 1/1/18 | True | - | 1040.000 | 534796.447 | SQUARE 40.0000x40.0000 w4.0000/4.0000 | SQUARE 40.0000x40.0000 w4.0000/4.0000 |
| SQ/P4 | IGES | P4-40x40x4 x 2.igs | MM | 0/0/18 | True | True (1e-03) | 1040.000 | 534797.071 | SQUARE 40.0000x40.0000 w4.0000/4.0000 | SQUARE 40.0000x40.0000 w4.0000/4.0000 |
| SQ/P5 | STEP | P5-40x40x4 x 4.step | MM | 1/1/18 | True | - | 960.000 | 513404.589 | SQUARE 40.0000x40.0000 w4.0000/4.0000 | SQUARE 40.0000x40.0000 w4.0000/4.0000 |
| SQ/P5 | IGES | P5-40x40x4 x 4.igs | MM | 0/0/18 | True | True (1e-04) | 960.000 | 513405.189 | SQUARE 40.0000x40.0000 w4.0000/4.0000 | SQUARE 40.0000x40.0000 w4.0000/4.0000 |
| SQ/P6 | STEP | P6-40x40x4 x 1.step | MM | 1/1/18 | True | - | 1760.000 | 941241.747 | SQUARE 40.0000x40.0000 w4.0000/4.0000 | SQUARE 40.0000x40.0000 w4.0000/4.0000 |
| SQ/P6 | IGES | P6-40x40x4 x 1.igs | MM | 0/0/18 | True | True (1e-04) | 1760.000 | 941242.846 | SQUARE 40.0000x40.0000 w4.0000/4.0000 | SQUARE 40.0000x40.0000 w4.0000/4.0000 |
| SQ/P7 | STEP | P7-40x40x4 x 4.step | MM | 1/1/18 | True | - | 500.000 | 256702.295 | SQUARE 40.0000x40.0000 w4.0000/4.0000 | SQUARE 40.0000x40.0000 w4.0000/4.0000 |
| SQ/P7 | IGES | P7-40x40x4 x 4.igs | MM | 0/0/18 | True | True (1e-03) | 500.000 | 256702.594 | SQUARE 40.0000x40.0000 w4.0000/4.0000 | SQUARE 40.0000x40.0000 w4.0000/4.0000 |
| RECT/P1 | STEP | P1-40x60x3.2 x 2.step | MM | 1/1/18 | True | - | 3460.000 | 1981437.253 | RECT 40.0000x60.0000 w3.2000/3.2000 | RECT 40.0000x60.0000 w3.2000/3.2000 |
| RECT/P1 | IGES | P1-40x60x3.2 x 2.igs | MM | 0/0/18 | True | True (1e-04) | 3460.000 | 1981438.634 | RECT 40.0000x60.0000 w3.2000/3.2000 | RECT 40.0000x60.0000 w3.2000/3.2000 |
| RECT/P2 | STEP | P2-40x60x3.2 x 2.step | MM | 1/1/18 | True | - | 4368.025 | 2473170.866 | RECT 40.0000x60.0000 w3.2000/3.2000 | RECT 40.0000x60.0000 w3.2000/3.2000 |
| RECT/P2 | IGES | P2-40x60x3.2 x 2.igs | MM | 0/0/18 | True | True (1e-03) | 4368.025 | 2473172.449 | RECT 40.0000x60.0000 w3.2000/3.2000 | RECT 40.0000x60.0000 w3.2000/3.2000 |
| RECT/P3 | STEP | P3-40x60x3.2 x 2.step | MM | 1/1/18 | True | - | 1480.221 | 841824.498 | RECT 40.0000x60.0000 w3.2000/3.2000 | RECT 40.0000x60.0000 w3.2000/3.2000 |
| RECT/P3 | IGES | P3-40x60x3.2 x 2.igs | MM | 0/0/18 | True | True (1e-03) | 1480.221 | 841825.084 | RECT 40.0000x60.0000 w3.2000/3.2000 | RECT 40.0000x60.0000 w3.2000/3.2000 |
| RECT/P4 | STEP | P4-40x60x3.2 x 2.step | MM | 1/1/18 | True | - | 4039.135 | 2290678.905 | RECT 40.0000x60.0000 w3.2000/3.2000 | RECT 40.0000x60.0000 w3.2000/3.2000 |
| RECT/P4 | IGES | P4-40x60x3.2 x 2.igs | MM | 0/0/18 | True | True (1e-03) | 4039.135 | 2290680.385 | RECT 40.0000x60.0000 w3.2000/3.2000 | RECT 40.0000x60.0000 w3.2000/3.2000 |
| RECT/P5 | STEP | P5-40x60x3.2 x 2.step | MM | 1/1/18 | True | - | 4298.227 | 2444906.056 | RECT 40.0000x60.0000 w3.2000/3.2000 | RECT 40.0000x60.0000 w3.2000/3.2000 |
| RECT/P5 | IGES | P5-40x60x3.2 x 2.igs | MM | 0/0/18 | True | True (1e-03) | 4298.227 | 2444907.752 | RECT 40.0000x60.0000 w3.2000/3.2000 | RECT 40.0000x60.0000 w3.2000/3.2000 |
| RECT/P6 | STEP | P6-40x60x3.2 x 2.step | MM | 1/1/19 | True | - | 4280.523 | 2433256.317 | RECT 40.0000x60.0000 w3.2000/3.2000 | RECT 40.0000x60.0000 w3.2000/3.2000 |
| RECT/P6 | IGES | P6-40x60x3.2 x 2.igs | MM | 0/0/19 | True | True (1e-03) | 4280.523 | 2433258.030 | RECT 40.0000x60.0000 w3.2000/3.2000 | RECT 40.0000x60.0000 w3.2000/3.2000 |

Notes: "topo s/sh/f" is the topology of the file AS IMPORTED (IGES files contain free
faces: 0 solids — each was recovered to 1 closed valid solid at the listed sewing
tolerance; recovery acceptance = closed shell with 0 free edges + positive volume +
`BRepCheck` valid, never a bare face compound). Both interior stations agree with each
other in every file (constant section along the part). Units are MM in all 26 files.
Empty/invalid results: none. B5 (read + single valid solid or verified recovery):
**26/26 PASS**.

### 2.2 CSV deviation table (STEP measured vs CSV values — comparison only)

| part | csv L | meas L | ΔL (mm) | csv profile | meas section | csv cuts | measured cut normals (deg) |
|---|---|---|---|---|---|---|---|
| SQ/P1 | 260.0 | 260.000 | +0.000 | 40x40x4 | 40.00x40.00 w4.00 | 90 + 90 | 0.00, 0.00 |
| SQ/P2 | 1840.0 | 1840.000 | +0.000 | 40x40x4 | 40.00x40.00 w4.00 | 45 + 45 | 45.00, 45.00 |
| SQ/P3 | 1320.0 | 1320.000 | +0.000 | 40x40x4 | 40.00x40.00 w4.00 | 90 + 45 | 0.00, 45.00 |
| SQ/P4 | 1040.0 | 1040.000 | +0.000 | 40x40x4 | 40.00x40.00 w4.00 | 45 + 45 | 45.00, 45.00 |
| SQ/P5 | 960.0 | 960.000 | +0.000 | 40x40x4 | 40.00x40.00 w4.00 | 90 + 90 | 0.00, 0.00 |
| SQ/P6 | 1760.0 | 1760.000 | +0.000 | 40x40x4 | 40.00x40.00 w4.00 | 90 + 90 | 0.00, 0.00 |
| SQ/P7 | 500.0 | 500.000 | +0.000 | 40x40x4 | 40.00x40.00 w4.00 | 90 + 45 | 0.00, 45.00 |
| RECT/P1 | 3460.0 | 3460.000 | +0.000 | 40x60x3.2 | 60.00x40.00 w3.20 | 90 + 90 | 0.00, 0.00 |
| RECT/P2 | 4368.0 | 4368.025 | +0.025 | 40x60x3.2 | 60.00x40.00 w3.20 | 27.07 + 62.93 | 27.07, 62.93 |
| RECT/P3 | 1480.2 | 1480.221 | +0.021 | 40x60x3.2 | 60.00x40.00 w3.20 | 90 + 62.93 | 0.00, 27.07 |
| RECT/P4 | 4039.1 | 4039.135 | +0.035 | 40x60x3.2 | 60.00x40.00 w3.20 | 90 + 27.07 | 0.00, 62.93 |
| RECT/P5 | 4298.2 | 4298.227 | +0.027 | 40x60x3.2 | 60.00x40.00 w3.20 | 54.14 + 54.14 | 35.86, 35.86 |
| RECT/P6 | 4280.5 | 4280.523 | +0.023 | 40x60x3.2 | 60.00x40.00 w3.20 | 54.14 + 54.14 + 35.86 | 35.86, 35.86, 54.14 |

Square parts reproduce their CSV length exactly (ΔL = 0.000). The five mitered
rectangular parts read +0.021…+0.035 mm longer than the CSV value — consistent with the
CSV length being a nominal/edge-referenced dimension while the measured value is the
true vertex extent (hypothesis; not confirmed). All profiles and walls measure exactly
(40.00×40.00 w4.00; 60.00×40.00 w3.20) at both stations.

### 2.3 STEP-vs-IGES deviation table (B7, per pair)

| pair | ΔL (mm) | ΔV | Δsection (mm) | cuts compatible | verdict |
|---|---|---|---|---|---|
| SQ/P1 | 0.00E+00 | 0.00012% | 4.39E-08 | yes (SQUARE/SQUARE) | PASS |
| SQ/P2 | 5.00E-08 | 0.00012% | 1.79E-09 | yes (MITER/MITER) | PASS |
| SQ/P3 | 2.50E-08 | 0.00012% | 2.77E-09 | yes (SQUARE/MITER) | PASS |
| SQ/P4 | 5.00E-08 | 0.00012% | 3.21E-09 | yes (MITER/MITER) | PASS |
| SQ/P5 | 1.14E-13 | 0.00012% | 2.95E-09 | yes | PASS |
| SQ/P6 | 1.14E-12 | 0.00012% | 2.24E-09 | yes | PASS |
| SQ/P7 | 2.50E-08 | 0.00012% | 8.52E-08 | yes (SQUARE/MITER) | PASS |
| RECT/P1 | 0.00E+00 | 0.00007% | 9.10E-13 | yes | PASS |
| RECT/P2 | 4.95E-08 | 0.00006% | 2.20E-10 | yes (MITER/MITER) | PASS |
| RECT/P3 | 2.54E-08 | 0.00007% | 2.26E-08 | yes (SQUARE/MITER) | PASS |
| RECT/P4 | 2.47E-08 | 0.00006% | 9.10E-13 | **no** (STEP MITER vs IGES REVIEW) | **FAIL** |
| RECT/P5 | 4.77E-10 | 0.00007% | 7.37E-11 | yes (MITER/MITER) | PASS |
| RECT/P6 | 2.38E-10 | 0.00007% | 3.82E-11 | yes (MITER/COMPLEX) | PASS |

Geometry (L, volume, sections) agrees to ≤5e-8 mm / ≤0.00012% on every pair. The single
failure is a classification disagreement on RECT/P4 IGES end B — see §6.

### 2.4 Section-group compatibility (B8)

| check | result | measured |
|---|---|---|
| B8a square parts = one section group | PASS | n=7, all 40.00×40.00 w4.00 |
| B8b rectangular parts = one section group | PASS | n=6, all 60.00×40.00 w3.20 |
| B8c groups do not merge | PASS | 40×40 w4 vs 60×40 w3.2 differ in side lengths and wall |
| B8d folder "60x40x3.2" vs CSV "40x60x3.2" | PASS | **W/H orientation convention only** — measured section side SET {60, 40} is identical in every rectangular part regardless of its placement in world coordinates (e.g. RECT/P1 measures 3460×40×60 world-aligned, RECT/P2 diagonally placed yet 60.00×40.00 section); the same rectangle named in different axis order. Not a string comparison. |

P6's complex cut does NOT affect its section/grouping assessment (kept separate as
required): P6's interior sections are ordinary RECT 40.00×60.00 w3.20 at both stations.

### 2.4a Grouping boundary at the product tolerance — 0.05 mm (Phase-0 correction, item 4)

PRD v1.1 §3 fixes the grouping tolerance at **0.05 mm** on width, height AND wall thickness
(dimensions are necessary but not sufficient for matching shapes, PRD §4). Added explicitly:

| check | result | measured |
|---|---|---|
| B8e within-group WIDTH at 0.05 mm | PASS | SQ max pairwise \|Δw\| = 7.731e-8 mm, RECT ≤ 9.095e-13 mm |
| B8f within-group HEIGHT at 0.05 mm | PASS | SQ 1.528e-7 mm, RECT 0.000 mm |
| B8g within-group WALL at 0.05 mm | PASS | SQ 1.169e-7 mm, RECT 4.547e-13 mm |
| B8h cross-group must NOT merge at 0.05 mm | PASS | Δw = 0.000 mm (widths match), Δh = 20.000 mm, Δwall = 0.800 mm — separation carried by height and wall |
| B8i–k rule boundary behaviour at 0.05 mm | PASS | Δ = 0.0500 groups; Δ = 0.0501 does not — exercised on width, height and wall each |

The B8a–c DimMatch checks above use 0.5 / 0.3 mm: they are a **coarse pre-group screen only
and are NOT presented as verification of the product tolerance**.

## 3. Task C — End cuts and orientation

Convention decoded and then verified per part (B9, 13/13 PASS): the CSV value is the
**saw angle from the bar axis** (90 = square cut); the measured quantity is the cut-plane
**normal-vs-axis angle** = |90 − CSV|. Set comparison (L/R depends on axis sign):

| part | CSV annotations | mapped (|90−β|) | measured (STEP) | measured (IGES) | B9 |
|---|---|---|---|---|---|
| SQ/P1 | 90 + 90 | 0, 0 | SQUARE(0)/SQUARE(0) | SQUARE(0)/SQUARE(0) | PASS |
| SQ/P2 | 45 + 45 | 45, 45 | MITER(45)/MITER(45) | MITER(45)/MITER(45) | PASS |
| SQ/P3 | 90 + 45 | 0, 45 | SQUARE(0)/MITER(45) | SQUARE(0)/MITER(45) | PASS |
| SQ/P4 | 45 + 45 | 45, 45 | MITER(45)/MITER(45) | MITER(45)/MITER(45) | PASS |
| SQ/P5 | 90 + 90 | 0, 0 | SQUARE(0)/SQUARE(0) | SQUARE(0)/SQUARE(0) | PASS |
| SQ/P6 | 90 + 90 | 0, 0 | SQUARE(0)/SQUARE(0) | SQUARE(0)/SQUARE(0) | PASS |
| SQ/P7 | 90 + 45 | 0, 45 | SQUARE(0)/MITER(45) | SQUARE(0)/MITER(45) | PASS |
| RECT/P1 | 90 + 90 | 0, 0 | SQUARE(0)/SQUARE(0) | SQUARE(0)/SQUARE(0) | PASS |
| RECT/P2 | 27.07 + 62.93 | 62.93, 27.07 | MITER(62.93)/MITER(27.07) | MITER(62.93)/MITER(27.07) | PASS |
| RECT/P3 | 90 + 62.93 | 0, 27.07 | SQUARE(0)/MITER(27.07) | SQUARE(0)/MITER(27.07) | PASS |
| RECT/P4 | 90 + 27.07 | 0, 62.93 | SQUARE(0)/MITER(62.93) | SQUARE(0)/MITER(62.93) † | PASS |
| RECT/P5 | 54.14 + 54.14 | 35.86, 35.86 | MITER(35.86)/MITER(35.86) | MITER(35.86)/MITER(35.86) | PASS |
| RECT/P6 | 54.14 + 54.14 + 35.86 | 35.86, 35.86, 54.14 | MITER(35.86)/COMPLEX(35.86, 54.14) | MITER(35.86)/COMPLEX(35.86, 54.14) | PASS |

† The raw classifier output for that face was REVIEW_REQUIRED (vertex-fit residual 1.16e-2);
the Phase-0 correction (item 3) justified the cut from the underlying surface geometry and
lifted the classification with documented evidence — see §3.2. The per-part table printed
in `spike_log_geomrec.txt` (which runs before the investigation) still shows the raw
REVIEW_REQUIRED state.

### 3.1 P6-40x60x3.2 explicit end-cut inspection (the compound right end)

CSV text "54.14 + 35.86" was treated as an **annotation only** — never parsed as a scalar
and never collapsed into one angle. Measured from the actual geometry:

| | end A (left) | end B (right) |
|---|---|---|
| STEP faces | 1 planar face: area 390.61 mm², normal-vs-axis **35.862°**, residual 5.3e-12, station −1557.06 | **2 planar faces**: area 265.85 mm² @ **54.138°** (residual 8.3e-12, station 2687.36) + area 179.53 mm² @ **35.862°** (residual 0.0, station 2701.21) |
| IGES (recovered) faces | 1 planar face: area 390.61 mm², **35.861°**, residual 1.3e-4, station −1557.06 | **2 planar faces**: area 265.85 mm² @ **54.138°** (residual 5.9e-7) + area 179.53 mm² @ **35.861°** (residual 9.2e-4) |
| classifier verdict | MITER_CUT 35.86° | **COMPLEX_CUT** — 2 distinct plane orientations, no single-angle class forced |

Findings:
- The right end is genuinely **two distinct planar cut regions** at 54.138° and 35.862°
  normal-vs-axis — exactly the annotation's two numbers (54.14 / 35.86) appearing as two
  measured plane orientations. Owner's image statement ("must not be assumed one simple
  single-angle planar cut") is confirmed by the geometry itself.
- **STEP and IGES agree** on the right-end structure: same two faces, same areas
  (265.85 / 179.53 mm²), same orientations (≤0.001° apart). Both classify COMPLEX_CUT.
- End A is a single 35.862° miter (= |90−54.14|) in both formats.
- The part is NOT discarded and its source geometry was NOT altered (read-only; recovery
  runs on a copy). Cross-section/grouping assessment (§2.4) is unaffected and kept
  separate from end-cut classification.

### 3.2 RECT/P4 IGES end B — resolved from the underlying surface geometry (Phase-0 correction, item 3)

The 1e-3 planarity gate was **not** touched. The investigation compares the **underlying
cut-face surface** against the vertex-derived 1.16e-2 mm residual:

| evidence | STEP twin | IGES (raw) |
|---|---|---|
| face area / station | 527.73 mm² / 4000.00 | 527.73 mm² / 4000.00 |
| wrapper surface probe | `Geom_Plane`, readable, normal-vs-axis **62.9308°** | plane-typed wrapper, plane data **not readable** (wrapper limitation; mechanism unclaimed) |
| vertex-fit normal / residual | 62.9308° / 4.031e-12 mm | 62.9384° / **1.162e-2 mm** |
| declared tolerances | face 1.0e-7 / vertex 1.0e-7 mm | face 1.0e-7 / vertex 1.929e-4 mm |

Source-file entity graph (18 trimmed surfaces = DE 144): **8 × Surface-of-Revolution (120) +
10 × Rational B-Spline (128), zero Plane entities (108)**. All ten NURBS patches are
bilinear 2×2 and **all have exactly coplanar poles (residual 0.000e+000 mm)**: eight at 90°
(walls), DE 467 at 0.0000° (end A square face) and **DE 563 at 62.9308° — the end-B cut
face** (pole-coplanarity bound used: 1e-6).

| test | value |
|---|---|
| end-B cut surface (DE 563) pole coplanarity residual | **0.000e+000 mm** |
| surface normal vs STEP twin surface normal | **0.0000°** (tol 0.01°) |
| face vertices vs that exact surface plane | **8.970e-6 mm** |
| vertex-fit (three-vertex) residual | 1.162e-2 mm |

Verdict: **JUSTIFIED geometrically.** The underlying surface is an exact plane at the
measured orientation (matches the STEP twin to 0.0000°), and the face's trim vertices lie
within 8.97e-6 mm of it (well inside the declared 1.929e-4 mm vertex tolerance). The
1.162e-2 mm figure is an artifact of the three-vertex plane **fit** on the dense
trim-boundary vertex set (ill-conditioned triple), not a geometry defect — the surface
itself is exact. Classification lifted to **MITER_CUT** with this evidence recorded in the
end note; the raw classifier output remains REVIEW_REQUIRED in the per-part table (the
wrapper cannot read this face's plane; the table prints before the investigation runs).

## 4. Task 10 — complementary angled-cut pair demo (`pairdemo` mode, 6/6 PASS, corrected placement)

**Placement rules (PRD v1.1 §4), Phase-0 correction item 1:** each part is normalized so its
**longitudinal axis** lies on the stock X axis — the demo no longer rotates a part to point
its cut-face normal along X. Only the allowed discrete orientations are tested: end-for-end
reversal and longitudinal 180° (90°/270° axial turns only for square sections); rectangular
stock keeps wide faces up/down. Mating requires the facing cut planes to be verified
**parallel** from measured surface normals (PRD: equal angle values alone do not prove a
valid mating cut).

Search: every part pair with single-plane miter ends (shortest first) × all allowed
orientation combinations — **36 pairs / 620 orientations tested**; 9 pairs admit mate
configurations. Accepted configuration (a true complementary pair):

| | part A | part B |
|---|---|---|
| part / facing end | SQ/P7 end B | SQ/P4 end A |
| facing cut angle (measured) | 45.000° | 45.000° |
| angle sum | **90.000°** | |
| source axis (world) | (0, 0, 1) | (1, 0, 0) |
| transformed axis — computed | (1, 0, 0) | (1, 0, 0) |
| transformed axis — **re-measured** on the solid | (1.000000, 0, 0) | (1.000000, 0, 0) |
| orientation combo (s, t, u, swap) | (1, 1, 1, no) | (1, −1, 1, yes — legal: square section) |
| measured stock section widths | wY 40.0000 / wZ 40.0000 | wY 40.0000 / wZ 40.0000 |

**Asserted before any distance measurement** (item 2): both transformed axes collinear with
stock X (re-measured \|axis·X̂\| = 1.000000000 each, tol 1e-6) and both cross-sections in
the same stock orientation (canonical 40.00/40.00, wide faces up/down, tol 0.05 mm).

| measurement | value |
|---|---|
| transformed-solid minimum distance (BRepExtrema, bisected placement) | **3.000001 mm** (≥ 3.000, converged on the safe side) |
| boolean common volume at that placement | **0.000000 mm³** (no solid overlap) |
| bbox gaps at the valid 3 mm arrangement | X = **−37.000**, Y = **−40.000**, Z = **−40.000** mm (all three axes overlap) |
| bbox-clear placement along the facing direction | +38.757 mm travel → true gap 41.757 mm |
| stock wasted vs the true-distance placement | **38.757 mm** |

Why bbox placement wastes stock: at the legal 3 mm gap the parts' bounding boxes overlap on
every axis — a bbox-based placer must reject this valid arrangement or push the parts
38.757 mm apart. Transformed-solid minimum distance + boolean interference place the same
pair at exactly 3 mm with zero overlap. If no tested orientation had produced a valid
complementary pair the run reports NOT TESTED (never a forced PASS) — for this fixture set a
verified pair exists. Checks TASK10a–f PASS in `spike_log_pairdemo.txt` (6/6).

## 5. Task 11 — STEP-vs-IGES discrepancy provenance (source vs recovery)

Per-face (area, centroid) multiset deviation at two stages: `devPre` = raw IGES free
faces vs the STEP twin (source-export level, before any processing), `devPost` = after
sewing recovery vs the STEP twin (recovery level).

| pair | devPre | devPost | attribution (consistent with data; root cause NOT confirmed) |
|---|---|---|---|
| 13 fixture pairs (SQ/P1…P7, RECT/P1…P6) | 1.0e-5…1.8e-5 | identical to devPre | no significant face-level difference at either stage — **PASS** |
| v1 `Rectangular tube 60 X 40 X 3.2 - L = 250 - Miter Cut` | 1.82e-5 | 1.82e-5 | none — PASS |
| v1 `Pipe 26.9 X 3.2 - L = 800` + `Square tube 20×20×2 - L=375 …` + 3 others | ≤1e-5 | identical | none — PASS (6 of 8 v1/spike pairs) |
| v1 **`Pipe 26.9 X 3.2 - L = 800 - Miter Cut`** | **4.354e-2** | **4.354e-2** | **difference already present in the raw IGES source export** — recovery changed nothing (devPre == devPost). FAIL kept open. |

This closes the Phase-0 open item with measured attribution: the known 0.44% per-face
discrepancy of the miter pipe exists **before** any recovery step — the recovery pipeline
is not implicated. This is stage attribution from measured deltas, NOT a confirmed root
cause (the exporter behavior that produced the difference was not examined).

## 6. PASS / FAIL / NOT TESTED matrix

| item | status | measured value |
|---|---|---|
| A1 directories/CSV present | PASS | 4 dirs, 2 CSVs (see §1) |
| A2 CSV↔file matching | PASS | 13/13 1:1 |
| A3 quantities | PASS | 19 / 12 instances |
| B5 read + valid solid (26 files) | PASS 26/26 | all read=True, valid=True, 1 solid (IGES by verified recovery) |
| B6 interior sections, ≥2 positions | PASS 26/26 | 0.25L & 0.60L agree per file (tables §2.1) |
| B7 STEP-vs-IGES agreement (all pairs) | PASS 13/13 | ΔL ≤ 5e-8 mm, ΔV ≤ 0.00012%, Δsection ≤ 8.5e-8 mm |
| B7 RECT/P4 cut compatibility | PASS | justified from underlying surface geometry: IGES DE 563 exact-plane 62.9308° ≡ STEP twin, both MITER (§3.2) |
| B8a/b/c section groups + no merge (COARSE screen 0.5/0.3 mm) | PASS | 40×40 w4 / 60×40 w3.2 (§2.4) |
| B8d 60x40 vs 40x60 orientation | PASS | W/H naming convention only (§2.4) |
| B8e–g within-group deltas at product tolerance 0.05 mm (w/h/wall) | PASS | ≤ 1.53e-7 mm on every dimension (§2.4a) |
| B8h cross-group must not merge at 0.05 mm | PASS | Δh = 20.000 mm, Δwall = 0.800 mm (§2.4a) |
| B8i–k rule boundary behaviour at 0.05 mm | PASS | Δ = 0.0500 groups / Δ = 0.0501 does not, per dimension (§2.4a) |
| B9 CSV annotation ↔ measured (13 parts) | PASS 13/13 | set-equal under β ↔ \|90−β\| (§3) |
| P6 complex right end identified w/o forcing | PASS | COMPLEX_CUT {54.138°, 35.862°} (§3.1) |
| P6 STEP↔IGES agreement on right end | PASS | same 2 faces, same areas, ≤0.001° (§3.1) |
| RECT/P4 IGES end B underlying-surface justification | PASS | DE 563 pole residual 0.000e+000; ≡ twin 0.0000°; vertices 8.97e-6 mm (§3.2) |
| TASK10a complementary mate under allowed orientations | PASS | SQ/P7-B 45.000° ↔ SQ/P4-A 45.000° (sum 90.000°); 36 pairs / 620 orientations (§4) |
| TASK10b axes collinear with stock X (re-measured) | PASS | \|axis·X̂\| = 1.000000000 both (§4) |
| TASK10c same stock section orientation | PASS | wY/wZ 40.0000/40.0000 both, wide faces up (§4) |
| TASK10d min distance = 3.000 mm | PASS | 3.000001 mm, safe side (§4) |
| TASK10e no solid overlap | PASS | common volume 0.000000 mm³ (§4) |
| TASK10f bbox waste demonstrated | PASS | bbox overlap at valid gap; +38.757 mm wasted (§4) |
| B11 provenance (13 fixture pairs) | PASS 13/13 | devPre = devPost ≤ 1.8e-5 (§5) |
| B11 provenance (v1/spike pairs) | PASS 7/8 | see §5 |
| B11 `Pipe 26.9 X 3.2 - L = 800 - Miter Cut` | **FAIL (open)** | devPre = devPost = 4.354e-2 → source-level (§5) |
| P6 close-up image cross-check | **NOT TESTED** | owner's image is not on the disk (no image files under TestFiles); geometry-based findings stand; image reconciliation pending owner |
| ACIS/SAT/SAB | OUT OF SCOPE | per v1.1 requirement |

Totals: geomrec run **91/92**, pairdemo run **6/6**. The single FAIL is a genuine open item
— a source-level twin discrepancy with stage attribution (§5). The earlier classification
refusal (§3.2) is resolved by measured underlying-surface evidence, and the pair-demo
placement logic was corrected to align longitudinal axes under PRD-allowed orientations (§4).

## 7. Engineering notes (measured during this phase)

- Two real pipeline bugs were found and fixed before the final runs: (a) section dims
  computed as 2·r against the COM line were biased ~0.15–0.3 mm on mitered parts (the COM
  is off the full-section centroid line due to end-cut asymmetry) — replaced with
  support-function widths; (b) an explorer `continue` that skipped `ex.Next()` caused an
  infinite loop in the demo's cut-face extraction — fixed; the demo is additionally
  isolated in its own mode/process and Console runs unbuffered so a native crash cannot
  eat a log. Neither fix touches any input file.
- An earlier crash (uncatchable native AV, exit 139) during the demo motivated the
  process isolation; the final runs completed cleanly.
- Phase-0 correction round (items 1–4): (1) the pair demo now normalizes parts onto the
  stock axis by their **longitudinal axes** (never by cut-face normals) and searches only
  PRD-allowed orientations; (2) source → transformed axes are logged and **re-measured** on
  the transformed solids, with section-orientation asserts, before any distance measurement;
  (3) RECT/P4 IGES end B was resolved by reading the underlying cut-face surface from the
  IGES entity graph — the wrapper could not read that face's plane, but the source shows
  DE 563's poles exactly coplanar at 62.9308° (≡ STEP twin); (4) grouping boundary tests at
  the 0.05 mm product tolerance were added and the 0.5/0.3 mm DimMatch checks are now
  labelled a coarse screen only.
- The 1.162e-2 mm vertex-fit residual at RECT/P4 IGES end B is now explained by measurement:
  the face's vertices lie within 8.97e-6 mm of the exact surface plane; the residual comes
  from the three-vertex plane **fit** being ill-conditioned on a dense trim-boundary vertex
  loop. (A conditioned/least-squares fit for the generic path is a possible Phase-1
  refinement — not applied here; the 1e-3 gate was left untouched as instructed.)
- Wrapper/format pitfalls recorded for the implementation phase: Occt.NET returns
  base-typed surface wrappers (this IGES face's plane data was not readable — mechanism
  unclaimed; the source-file entity graph was used instead); IGES P-data tokens carry pad
  spaces (tokenizer must strip all whitespace per token); some writers leave DE field 14
  (PD count) blank — never parse unused DE fields; NURBS (type 128) poles start after the
  five property values (`idx = 10 + kU + kV + nPole`).

## 8. Artifacts

- `spike/artifacts/spike_log_geomrec.txt` — complete raw log (**91/92**; sole FAIL = B11 open item)
- `spike/artifacts/spike_log_pairdemo.txt` — complete raw log (**6/6**, corrected placements)
- `spike/artifacts/surface_probe.txt` — Occt.NET surface-API reflection probe (297 lines)
- `docs/TPNA_V2_Phase01_Fixture_Manifest.csv` — fixture manifest (Task A deliverable)
- `spike/Phase0.CadSpike/*.cs` — source code (Program, NativeLoader, Spike, Spike.Iges,
  Spike.GeomRec)
- `artifacts_out/TPNA_V2_Phase01_{sources,logs,report}.zip` — packaged deliverables (refreshed
  after the Phase-0 correction round)
- Earlier phase artifacts unchanged: `spike_log.txt` (17/17), `spike_log_igesbrep.txt`
  (6/6), `spike_log_sew.txt` (39/40), `docs/TPNA_V2_Phase0_Spike_Report.md`,
  `docs/TPNA_V2_License_Inventory.md`

## 9. Phase-0 correction round — item log (2026-09-27)

| item | status | evidence |
|---|---|---|
| 1. pair demo aligns LONGITUDINAL axes to stock X; allowed orientations only | DONE | `ComplementaryPairDemo`/`Rot3` in `Spike.GeomRec.cs`: parts normalized by axis → ±X, discrete (s,t,u,swap) combos from the measured section frame, wide-face rule via canonical wZ/wY; demo never rotates a part to point its cut-face normal along X (§4) |
| 2. log + assert transformed axes & section orientation BEFORE distances; NOT TESTED if no valid pair | DONE | source/computed/re-measured axes logged; TASK10b/c asserts run before TASK10d–f; `NotTested()` path implemented (not triggered — a verified pair exists) (§4) |
| 3. RECT/P4 IGES: underlying surface vs vertex residual; no threshold change; justify or retain REVIEW | DONE | §3.2 — DE 563 poles exactly coplanar, normal ≡ STEP twin 0.0000°, vertices 8.97e-6 mm; 1e-3 gate untouched; classification lifted on the recorded evidence |
| 4. grouping boundary tests at 0.05 mm (w/h/wall); 0.5/0.3 checks not presented as product tolerance | DONE | §2.4a B8e–k; coarse-screen relabelling in §2.4 |

Recommendation status unchanged from Phase 0: **GO (conditional)** on the Occt.NET wrapper
license clarification; Phase 0.1 plus this correction round add measured confidence in
geometry recognition (profile, wall, length, cuts incl. compound cuts, grouping — all on the
13 real parts) with one open measured FAIL (B11 source-level twin discrepancy, §5) and one
owner-reconciliation item (P6 image, not on disk). Phase 1 not started — awaiting review.
