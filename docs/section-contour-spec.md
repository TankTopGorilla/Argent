# Section-contour spec (Phase A) — `CreateSection` + `CopyPolylines` on real fixtures

**Date:** 2026-11-14 · **Branch:** `feat/occtsharp` @ `45efad7` · **Package:** `OcctSharp` 8.0.1-preview.85
(OCCT 8.0.1, .NET 10, Windows x64)

**Verdict: GO.** `TechnicalDrawing.CreateSection` + `CopyPolylines` reproduce every nominal tube
dimension on both STEP and IGES, with a worst error of **0.0024 mm** at the best setting and
**0.0746 mm** even at the coarsest one — a 1.3× to 40× margin under the 0.1 mm gate. The contour is
**not** delivered as loops: it arrives as a compound of bare edges, one open polyline each, and must
be chained. That chaining is phase B's real work, and it closed 100 % of loops on all six fixtures
with zero open chains.

Evidence (untracked, reproducible): `scratch/section-probe/` (`Program.cs`, `SectionCutter.cs`,
`LoopStitcher.cs`, `Math2.cs`, `Fixtures.cs`), raw output in `scratch/section-probe/out/`
(`results.csv`, `results.json`, `verdict.txt`, `full-run.log`, `edges-24.log`).
Sub-plan: `.hermes/plans/briefs/section-A-subplan.md`. This phase added **no product code**.

---

## 1. API surface used

Every signature below is quoted from `scratch/occtsharp-probe/api-dump-full.txt` (a dump of the
installed package), with its line number. Nothing here was taken from memory or from web docs.

| Call | Dump line | Dump text (verbatim) |
|---|---|---|
| Section build | 2751 | `  static Shape CreateSection(Shape shape, GpPlane plane, Boolean approximate = True)` |
| Polyline extraction | 2750 | `  static IReadOnlyList<DrawingPolyline> CopyPolylines(Shape shape, Int32 samplesPerCurve = 24)` |
| Polyline record | 823 | `  public .ctor(IReadOnlyList<GpPoint> Points, Boolean Closed)` |
| Polyline members | 824-825 | `  prop Boolean Closed { get;set; }` · `  prop IReadOnlyList<GpPoint> Points { get;set; }` |
| Section plane | 1016 | `  public .ctor(GpXyz Origin, GpXyz Normal)` |
| Plane (factory, equivalent) | 1020 | `  static GpPlane Create(GpXyz origin, GpXyz normal)` |
| Point, 3D | 43038 | `  public .ctor(Double X, Double Y, Double Z)` |
| Polyline point | 34351 | `  public .ctor(Double X, Double Y, Double Z)` |
| Shape kind | 46485 / 47255 | `  prop ShapeKind Kind { get; }` · `  Compound = 0` |
| Shape introspection | 46500 / 46526 | `  Int32 CountSubShapes(ShapeKind kind)` · `  Shape[] GetSubShapes(ShapeKind kind)` |

Product calls used unchanged (read-only in this phase):

| Call | Location |
|---|---|
| `CadImporter.TryImport(string path, out string failure, out bool parsedButNoSolid)` → `ImportedSolid?` (`.Shape`) | `src/TPNA_V2.Geometry/Cad/CadImporter.cs:76`, `:13-24` |
| `SolidMeasurement.DetectAxis(Shape solid, out double weight)` → `(double X, double Y, double Z)` unit axis | `.../Recognition/SolidMeasurement.cs:52` |
| `SolidMeasurement.Stations(Shape solid, (double X,double Y,double Z) axis)` → `(double TMin, double TMax)` | `:173` |
| `SolidMeasurement.SectionBasis(axis)` → `(U, V)`, `v = axis × u` | `:1295` |

`DetectAxis` returns a **unit** vector on both of its paths (vote normalisation and
`PrincipalDirection`), which is what makes `station = p·axis` a length in mm.

## 2. Method

1. Import with `CadImporter.TryImport` (STEP through `StepReadSession`, IGES through the sewing
   ladder; both produced exactly one valid solid — recovery `direct-solid` for the three STEP files,
   `sewn@2.0E-004` for the two IGES files).
2. Axis `a = DetectAxis(shape, out weight)`; stations `(tMin, tMax) = Stations(shape, a)`;
   section station `t = tMin + 0.5·span` (mid-span, deliberately far from any miter/cope).
3. **Plane origin.** The plane is the set `{p : p·a = t}`, so its position along the axis is what
   matters; its position *within* the plane only chooses the 2D frame origin. A point projected from
   the world origin (`t·a`) therefore cuts the correct plane but sits off the tube axis. The axis is
   the line of section centres, and every fixture here is a constant-section prism with a centrally
   symmetric profile, so the origin was derived as the **extent centre of the cut section itself**,
   refit once and checked on the following cut: residual `0.0` to `1.4E-14 mm` on all six fixtures
   (see §3). A volume-COM anchor was rejected on principle — a mitered prism's COM sits off its axis
   by `≈ a·I_xx/V`, and the probe's first attempt confirmed an anchor built from the *largest
   polyline's* centroid drifts (it walked 58 mm off before the fix).
4. `TechnicalDrawing.CreateSection(shape, plane, approximate)` for `approximate ∈ {true, false}`.
5. `TechnicalDrawing.CopyPolylines(section, samplesPerCurve)` for `samplesPerCurve ∈ {24, 64, 128}`.
6. **2D frame.** `u = Orthonormal(a)` (the same deterministic rule as
   `SolidMeasurement.Orthonormal`), `v = a × u`, so `(u, v, a)` is right-handed (`u × v = a`).
   Projection: `p₂d = ((p − origin)·u, (p − origin)·v)`. Measured out-of-plane deviation after
   projection: **≤ 3.3E-14 mm**, i.e. the section is exactly planar and the projection loses nothing.
7. **Loop reconstruction.** `CopyPolylines` returned one polyline *per section edge* (verified:
   polyline count == section edge count in all 36 runs). Loops were rebuilt by greedy
   nearest-endpoint chaining with a 1E-4 mm join tolerance, reversing edges as needed and dropping
   duplicated shared points. Result: 0 open chains and 0 unused edges in every run.
8. **Measurement.** Per loop: point count, closure gap, shoelace signed area and winding, the
   **minimum-area bounding rectangle of the convex hull** (rotation-invariant — a square tube
   rotated about its axis must still measure 45.000), and the raw u/v-aligned extents as a
   cross-check. Rank 0 = largest |area| = outer loop; rank 1 = largest remaining loop = the
   comparison "inner"; further ranks are extra loops (sigma).

## 3. Results

Section shape returned in **all 36 runs**: `ShapeKind.Compound`, `IsValid = true`,
**0 faces, 0 wires, N edges**, `N` = polylines returned.

| Fixture | recovery | axis | span (mm) | station (mm) | edges | polylines | loops |
|---|---|---|---|---|---|---|---|
| PIPE STEP | direct-solid | (0, 0, 1) | 682.000 | 0.000 | 4 | 4 | 2 |
| PIPE IGES | sewn@2.0E-004 | (0, 0, 1) | 682.000 | 0.000 | 4 | 4 | 2 |
| SQ45 STEP | direct-solid | (0, 1, 0) | 345.000 | 0.000 | 16 | 16 | 2 |
| SQ45 IGES | sewn@2.0E-004 | (0, 1, 0) | 345.000 | 0.000 | 16 | 16 | 2 |
| RECT STEP | direct-solid | (1, 0, 0) | 3460.000 | 1750.000 | 16 | 16 | 2 |
| SIGMA STEP | direct-solid | (1, 0, 0) | 445.000 | 0.000 | 255 | 255 | 6 |

Per-fixture, per-combination measurements. `Δ` = |measured − expected| in mm; expected values are
the cutting-list nominals (PIPE 32/28, SQ45 45/41, RECT 60×40 with 3.2 walls → inner 53.6×33.6,
SIGMA 45×45 envelope). Dimensions are the min-area rectangle of the hull, long side first.

| Fixture | approximate | samplesPerCurve | loops (edges) | outer w×h (mm) | inner w×h (mm) | Δ outer1 | Δ outer2 | Δ inner1 | Δ inner2 | max Δ |
|---|---|---|---|---|---|---|---|---|---|---|
| PIPE STEP | true | 24 | 2 (4) | 32.0000 × 31.9254 | 28.0000 × 27.9347 | 0.0000 | 0.0746 | 0.0000 | 0.0653 | **0.0746** |
| PIPE STEP | true | 64 | 2 (4) | 32.0000 × 31.9901 | 28.0000 × 27.9913 | 0.0000 | 0.0099 | 0.0000 | 0.0087 | **0.0099** |
| PIPE STEP | true | 128 | 2 (4) | 32.0000 × 31.9976 | 28.0000 × 27.9979 | 0.0000 | 0.0024 | 0.0000 | 0.0021 | **0.0024** |
| PIPE STEP | false | 24 | 2 (4) | 32.0000 × 31.9254 | 28.0000 × 27.9347 | 0.0000 | 0.0746 | 0.0000 | 0.0653 | **0.0746** |
| PIPE STEP | false | 64 | 2 (4) | 32.0000 × 31.9901 | 28.0000 × 27.9913 | 0.0000 | 0.0099 | 0.0000 | 0.0087 | **0.0099** |
| PIPE STEP | false | 128 | 2 (4) | 32.0000 × 31.9976 | 28.0000 × 27.9979 | 0.0000 | 0.0024 | 0.0000 | 0.0021 | **0.0024** |
| PIPE IGES | true | 24 | 2 (4) | 32.0000 × 31.9254 | 28.0000 × 27.9347 | 0.0000 | 0.0746 | 0.0000 | 0.0653 | **0.0746** |
| PIPE IGES | true | 64 | 2 (4) | 32.0000 × 31.9901 | 28.0000 × 27.9913 | 0.0000 | 0.0099 | 0.0000 | 0.0087 | **0.0099** |
| PIPE IGES | true | 128 | 2 (4) | 32.0000 × 31.9976 | 28.0000 × 27.9979 | 0.0000 | 0.0024 | 0.0000 | 0.0021 | **0.0024** |
| PIPE IGES | false | 24 | 2 (4) | 32.0000 × 31.9254 | 28.0000 × 27.9347 | 0.0000 | 0.0746 | 0.0000 | 0.0653 | **0.0746** |
| PIPE IGES | false | 64 | 2 (4) | 32.0000 × 31.9900 | 28.0000 × 27.9913 | 0.0000 | 0.0100 | 0.0000 | 0.0087 | **0.0100** |
| PIPE IGES | false | 128 | 2 (4) | 32.0000 × 31.9975 | 28.0000 × 27.9978 | 0.0000 | 0.0025 | 0.0000 | 0.0022 | **0.0025** |
| SQ45 STEP | true | 24 | 2 (16) | 45.0000 × 45.0000 | 41.0000 × 41.0000 | 0.0000 | 0.0000 | 0.0000 | 0.0000 | **0.0000** |
| SQ45 STEP | true | 64 | 2 (16) | 45.0000 × 45.0000 | 41.0000 × 41.0000 | 0.0000 | 0.0000 | 0.0000 | 0.0000 | **0.0000** |
| SQ45 STEP | true | 128 | 2 (16) | 45.0000 × 45.0000 | 41.0000 × 41.0000 | 0.0000 | 0.0000 | 0.0000 | 0.0000 | **0.0000** |
| SQ45 STEP | false | 24 | 2 (16) | 45.0000 × 45.0000 | 41.0000 × 41.0000 | 0.0000 | 0.0000 | 0.0000 | 0.0000 | **0.0000** |
| SQ45 STEP | false | 64 | 2 (16) | 45.0000 × 45.0000 | 41.0000 × 41.0000 | 0.0000 | 0.0000 | 0.0000 | 0.0000 | **0.0000** |
| SQ45 STEP | false | 128 | 2 (16) | 45.0000 × 45.0000 | 41.0000 × 41.0000 | 0.0000 | 0.0000 | 0.0000 | 0.0000 | **0.0000** |
| SQ45 IGES | true | 24 | 2 (16) | 45.0000 × 45.0000 | 41.0000 × 41.0000 | 0.0000 | 0.0000 | 0.0000 | 0.0000 | **0.0000** |
| SQ45 IGES | true | 64 | 2 (16) | 45.0000 × 45.0000 | 41.0000 × 41.0000 | 0.0000 | 0.0000 | 0.0000 | 0.0000 | **0.0000** |
| SQ45 IGES | true | 128 | 2 (16) | 45.0000 × 45.0000 | 41.0000 × 41.0000 | 0.0000 | 0.0000 | 0.0000 | 0.0000 | **0.0000** |
| SQ45 IGES | false | 24 | 2 (16) | 45.0000 × 45.0000 | 41.0000 × 41.0000 | 0.0000 | 0.0000 | 0.0000 | 0.0000 | **0.0000** |
| SQ45 IGES | false | 64 | 2 (16) | 45.0000 × 45.0000 | 41.0000 × 41.0000 | 0.0000 | 0.0000 | 0.0000 | 0.0000 | **0.0000** |
| SQ45 IGES | false | 128 | 2 (16) | 45.0000 × 45.0000 | 41.0000 × 41.0000 | 0.0000 | 0.0000 | 0.0000 | 0.0000 | **0.0000** |
| RECT STEP | true | 24 | 2 (16) | 60.0000 × 40.0000 | 53.6000 × 33.6000 | 0.0000 | 0.0000 | 0.0000 | 0.0000 | **0.0000** |
| RECT STEP | true | 64 | 2 (16) | 60.0000 × 40.0000 | 53.6000 × 33.6000 | 0.0000 | 0.0000 | 0.0000 | 0.0000 | **0.0000** |
| RECT STEP | true | 128 | 2 (16) | 60.0000 × 40.0000 | 53.6000 × 33.6000 | 0.0000 | 0.0000 | 0.0000 | 0.0000 | **0.0000** |
| RECT STEP | false | 24 | 2 (16) | 60.0000 × 40.0000 | 53.6000 × 33.6000 | 0.0000 | 0.0000 | 0.0000 | 0.0000 | **0.0000** |
| RECT STEP | false | 64 | 2 (16) | 60.0000 × 40.0000 | 53.6000 × 33.6000 | 0.0000 | 0.0000 | 0.0000 | 0.0000 | **0.0000** |
| RECT STEP | false | 128 | 2 (16) | 60.0000 × 40.0000 | 53.6000 × 33.6000 | 0.0000 | 0.0000 | 0.0000 | 0.0000 | **0.0000** |
| SIGMA STEP | true | 24 | 6 (255) | 45.0000 × 45.0000 | 13.4998 × 13.4965 | 0.0000 | 0.0000 | — | — | **0.0000** |
| SIGMA STEP | true | 64 | 6 (255) | 45.0000 × 45.0000 | 13.4998 × 13.4995 | 0.0000 | 0.0000 | — | — | **0.0000** |
| SIGMA STEP | true | 128 | 6 (255) | 45.0000 × 45.0000 | 13.4999 × 13.4998 | 0.0000 | 0.0000 | — | — | **0.0000** |
| SIGMA STEP | false | 24 | 6 (255) | 45.0000 × 45.0000 | 13.4998 × 13.4965 | 0.0000 | 0.0000 | — | — | **0.0000** |
| SIGMA STEP | false | 64 | 6 (255) | 45.0000 × 45.0000 | 13.4998 × 13.4995 | 0.0000 | 0.0000 | — | — | **0.0000** |
| SIGMA STEP | false | 128 | 6 (255) | 45.0000 × 45.0000 | 13.4999 × 13.4998 | 0.0000 | 0.0000 | — | — | **0.0000** |

SIGMA has no single "inner" wall, so its Δ columns are empty by construction: the profile is
multi-interval and the meaningful result is the **loop count (6)** and the 45.0000 × 45.0000
envelope, both reproduced exactly.

All loops in every run were **closed** (`ClosureGap ≤ 2.9E-09 mm`), **planar**
(`≤ 3.3E-14 mm` off the section plane) and **consumed every edge** (`openChains = 0`).

### Cost per section (measured, single-threaded)

| Fixture | CreateSection (`approximate: true`) | CreateSection (`approximate: false`) | CopyPolylines | 6-combo matrix incl. import |
|---|---|---|---|---|
| PIPE STEP | 2.02 – 2.53 ms | 1.84 – 1.96 ms | 0.02 – 0.06 ms | 0.1 s |
| PIPE IGES | 55.3 – 57.3 ms | 108.4 – 111.0 ms | 0.07 – 0.12 ms | 1.0 s |
| SQ45 STEP | 5.15 – 5.52 ms | 5.17 – 5.87 ms | 0.04 – 0.10 ms | 0.1 s |
| SQ45 IGES | 107.7 – 109.3 ms | 203.4 – 213.6 ms | 0.14 – 0.40 ms | 1.5 s |
| RECT STEP | 4.21 – 5.01 ms | 4.07 – 4.18 ms | 0.04 – 0.11 ms | 0.1 s |
| SIGMA STEP | 165.3 – 209.3 ms | 154.7 – 156.0 ms | 1.2 – 2.6 ms | 3.0 s |

The whole 36-cut matrix plus six imports runs in ≈ 6 s wall clock. A single section is 1.8–6 ms on
STEP and 55–213 ms on IGES/255-edge geometry — far inside the < 1 s per-fixture budget the plan
needs.

## 4. The verdict

**Best combination: `approximate = true`, `samplesPerCurve = 128` — max Δ = 0.0024 mm** across all
six fixtures (the residual is the pipe's chord sagitta on the Ø32 outer arc).

Every combination tested passes the 0.1 mm gate:

| approximate | samplesPerCurve | worst Δ (mm) | status |
|---|---|---|---|
| true | 128 | 0.0024 | PASS |
| false | 128 | 0.0025 | PASS |
| true | 64 | 0.0099 | PASS |
| false | 64 | 0.0100 | PASS |
| true | 24 | 0.0746 | PASS (only 1.3× margin) |
| false | 24 | 0.0746 | PASS (only 1.3× margin) |

`approximate = true` is both faster and (marginally) more accurate: the flag changes the result by
at most 3.8E-05 mm on any fixture, while costing ≈1.9× on IGES cut time (PIPE IGES 55–57 ms vs
108–111 ms; SQ45 IGES 108–109 ms vs 203–214 ms).

**Recommended production setting: `approximate: true`, `samplesPerCurve: 64`** — max Δ 0.0099 mm, a
10× margin under the gate, half the points of 128. Take 128 only if the Ø32 pipe's 0.0024 mm matters;
there is nothing else between them.

## 5. Surprises

These are the things the plan assumed differently. Most of them change phase B's design.

1. **`CreateSection` returns a compound of bare EDGES — never wires, never faces.** All 36 runs:
   `Kind = Compound`, `IsValid = true`, `Faces = 0`, `Wires = 0`, `Edges = 4 / 16 / 255`. The plan's
   phrasing ("returning a face rather than a wire/edge set") guessed the wrong side: there is no face
   and no wire to walk, so `section.GetSubShapes(ShapeKind.Wire)` returns nothing and any code that
   expects a face or a wire loop will silently find an empty set.

2. **`CopyPolylines` returns one polyline per EDGE, and every one is open.** Polyline count equals
   section edge count in all 36 runs (4/4, 16/16, 255/255). `DrawingPolyline.Closed` was `false` on
   every polyline inspected, including the pipe's 180° arcs, and no run ever returned a polyline
   count equal to its loop count — so **no polyline ever arrives as a finished loop**. A Ø32 pipe
   section is 4 polylines → 2 loops; a sigma section is 255 polylines → 6 loops. Loops exist only
   after chaining by endpoint identity.

3. **Chaining is the only way to a contour, and it works cleanly.** Greedy nearest-endpoint chaining
   at a 1E-4 mm tolerance closed **100 % of loops on all six fixtures with zero open chains and zero
   unused edges** (the joint gap after chaining is ≤ 2.9E-09 mm, i.e. the exported vertices match
   exactly). The 1E-4 tolerance is absorbing float noise only — it is not a modelling tolerance.

4. **`approximate` is not a coarse/fine switch in practice.** It changed no dimension by more than
   3.8E-05 mm on any fixture; it only costs time (`true` is 1.8× faster on IGES). The accuracy knob
   that matters is `samplesPerCurve`, and it affects **only curved edges** — straight edges are exact
   at every setting (SQ45/RECT/0.0000 at 24 samples).

5. **Arcs come pre-tessellated as `samplesPerCurve` short segments; there is no arc/spline output.**
   A `CopyPolylines` arc is a polyline of N points whose chord sags off the true arc — that sagitta is
   the *entire* measured error budget (pipe outer at 24 → 128 samples: 31.9254 → 31.9976). Phase B's
   θ-resampler therefore cannot recover the true arc from the polyline; it can only inherit the
   sagitta, so the sampling decision must be made here and carried through.

6. **Straight edges are format-dependent in point count.** On STEP the section's straight edges are
   `Geom_Line` curves → `CopyPolylines` yields **2 points** regardless of `samplesPerCurve`; on IGES
   the identical straight edge is a B-spline → **`samplesPerCurve` points along a straight line**
   (24 collinear points for a 37 mm flat). Same geometry, different density: at
   `samplesPerCurve = 128` the SQ45 outer loop has **513 points from STEP and 1017 from IGES**. Never
   assume uniform or format-independent sampling.

7. **Loop winding is not consistent and cannot be used to tell outer from inner.** Measured:
   PIPE loops both **CCW**, SQ45 loops both **CW**, RECT loops both **CW**, SIGMA outer **CCW** with
   its five holes **CW**. So (a) the outer loop is not reliably CCW, and (b) on PIPE/SQ45/RECT the
   inner loop has the *same* sign as the outer rather than being reversed. Orientation must be
   normalised from geometry, not read from the data.

8. **The plane origin's in-plane position is irrelevant to the cut, and the obvious anchor is wrong.**
   `GpPlane(origin, normal)` defines `{(p − origin)·n = 0}`, so any origin at the right station gives
   the *same* plane; only the 2D frame origin shifts. A volume-COM anchor is wrong for a mitered
   prism (COM sits off the axis), and an anchor taken from "the largest loop's centroid" is
   meaningless before stitching — the probe's first attempt used a polyline centroid and the refit
   walked **58 mm** off the axis. What works, and was used: extent centre of the cut section, refit
   once, residual `0.0`–`1.4E-14 mm` on all six fixtures.

9. **The fixtures are not sharp-cornered squares.** The plan's "45×45 square tube" is R4 outer / R2
   inner, so its section is **16 edges** (4 lines of 37.000 + four R4 quarter-arcs, then 4 lines of
   37.000 + four R2 quarter-arcs). RECT is R6.4 outer / R3.2 inner (flats 47.200 × 27.200 on *both*
   loops — the 3.2 wall equals the radius difference). The min-area rectangle of the hull still
   recovers 45.000/41.000 and 60.000/40.000/53.600/33.600 exactly, so the nominal dimensions survive
   the corner radii — but any classifier that assumes a 4-vertex square would not.

10. **SIGMA is 6 loops, not 2, and it is 255 edges.** Outer 45.0000 × 45.0000, plus four
    13.5 × 13.5 corner cavities at (±15.885, ±15.885) and one 11.85 × 11.82 central bore. Multi-
    interval structure is therefore *directly observable* as extra loops — no ray probe or
    `TransitionCounts` array needed. It is also the most expensive section (155–209 ms) because 255
    edges must be chained: a naive O(n²) endpoint search is 65 k comparisons, still negligible beside
    the cut, but production should index the endpoints.

11. **No exceptions, no nulls, no degenerate sections.** 36/36 cuts returned a valid compound with
    a non-empty polyline list; nothing threw on any surface type present (planes, cylinders, B-spline
    surfaces, surfaces of revolution across the STEP/IGES twins).

12. **The section is exactly planar.** Max `|(p − origin)·axis|` over every point of every run:
    **3.3E-14 mm**. The 2D projection is lossless, so a planar contour representation is not an
    approximation.

## 6. Implications for phase B

1. **`SectionContour` cannot consume `CopyPolylines` output directly.** Its input is a list of
   *edges* (open polylines, arbitrary order, arbitrary direction, 2 points to 128 points each) and its
   output must be *loops*. Stitching by endpoint identity (1E-4 mm) is a required, testable step, not
   an optimisation: it is where 100 % of the fixture accuracy is won or lost. Index the endpoints
   (spatial hash) rather than scanning, because sigma is 255 edges today and real parts will be worse.

2. **Loops arrive closed, ordered along each edge, but with no guaranteed orientation.** So the
   normalisation phase B needs is: (a) drop the duplicated closing point, (b) compute the shoelace
   signed area, (c) make the largest loop CCW, (d) classify every other loop as a hole by
   containment (point-in-polygon against the outer loop), making holes CW. Do **not** use
   `DrawingPolyline.Closed` (always false) and do **not** use winding as evidence (see surprise 7).

3. **Holes are real and must be kept, not discarded.** A tube section is outer + one hole; sigma is
   outer + five holes. The existing classified model (outer/inner width pair) maps onto "largest CCW
   loop" + "largest contained CW loop", and multi-interval becomes `loopCount > 2` — exactly the
   natural sigma verdict the plan wanted, available from geometry with no face census.

4. **Resample, don't trust the sampling.** Point density is format- and edge-type-dependent (2 points
   on a STEP line, `samplesPerCurve` on an IGES line, `samplesPerCurve` on every arc). Phase B's
   360-sample θ basis should be filled by ray-casting or interpolation against the *chained loop*,
   not by walking vertices, or STEP and IGES twins will disagree on point counts even when their
   geometry is identical. With `samplesPerCurve = 64` the geometric input is good to 0.0099 mm, i.e.
   10× tighter than the gate and the θ-resampling error will dominate — so keep the resampler's own
   error budget in mind rather than blaming `CreateSection`.

5. **Ask for `approximate: true`, `samplesPerCurve: 64`** (or 128 if the pipe's 0.0024 mm is wanted).
   `approximate: false` buys nothing and costs 1.8× on IGES. The section cost (2–6 ms STEP, 55–215 ms
   IGES) leaves the < 1 s per-fixture target intact with room for stitching and classification.

6. **The plane needs only `(axis, station)`; the origin is a frame choice.** Phase B/C can derive it
   from the extent centre of a first cut (residual 0 here) or simply from the first loop's centroid —
   but it must not assume the world origin, a COM, or a bounding-box centre lies on the stock axis.

## 7. Reproducing this

```
dotnet build scratch/section-probe/SectionProbe.csproj -c Release
dotnet run --project scratch/section-probe -c Release --no-build                     # full matrix
dotnet run --project scratch/section-probe -c Release --no-build -- --only "SQ45 STEP"
dotnet run --project scratch/section-probe -c Release --no-build -- --only "PIPE IGES" --dump-edges
```
Outputs `scratch/section-probe/out/{results.csv,results.json,verdict.txt}`. The probe is not in
`TPNA_V2.sln`, is untracked, and is disposable.

## 8. What this phase did not measure

- **Coped / mitered stations.** Only the mid-span station was cut, by design (the plan keeps the
  end/profile path untouched). The section at a cope is not a constant profile and was not probed.
- **Curved or bent stock.** Every fixture is a straight prism; the "plane perpendicular to the axis"
  assumption is untested on a bent part.
- **Section exactly at a miter plane**, degenerate (tangent) cuts, and planes that graze a face were
  not probed — none is on the phase-B path.
- **Stitching cost in isolation** (it was included in `CopyPolylines`-adjacent wall time, which stayed
  ≤ 2.6 ms; the cut dominates everywhere).
- The ray-based `ScanSection` was **not** re-run for comparison, so this doc makes no claim about the
  speed ratio versus the current path beyond "one section is 2–215 ms".
